using System.Text;
using UpsMonitor.Core.Hid;

namespace UpsMonitor.Core.Transport;

/// <summary>
/// "String descriptor" USB UPS interface (seen as 0001:0000, product "MEC0003", and similar):
/// each Megatec command is mapped to a USB string-descriptor index, and the UPS returns the reply as that string.
/// Works through the generic Windows HID driver (HidD_GetIndexedString), no driver install needed.
///
/// The index table and request format are those of the vendor software upsSmartView (libusb_mega_Client.dll),
/// confirmed by a USB capture (Windows ETW, Microsoft-Windows-USB-UCX) of the working vendor service:
///   Q1 0x03, I 0x0C, F 0x0D            → GET_DESCRIPTOR(string, index, langid 0x0409, wLength 102)
///   BL 0xF3, 0xF4                       → GET_DESCRIPTOR(string, index, langid 0x0408, wLength 102)
/// The vendor passes the index as a signed byte, so 0xF3 becomes 0xFFFFFFF3 for HidD_GetIndexedString and the
/// Windows HID class sends it with language id 0x0408. The MEC0003 chip treats "0xF3 @ 0x0409" differently:
/// sending it that way (what this app did before) left the chip returning the same frozen Q1 buffer for minutes.
/// With the exact vendor requests, one request per second, every Q1 was fresh (tested alone on the chip).
/// Only read-only queries are mapped here; the vendor's control indices are never sent from this class.
/// </summary>
public sealed class StringDescriptorTransport : IDisposable
{
    /// <summary>Read-only queries only (string index as the vendor table stores it).</summary>
    public static readonly IReadOnlyDictionary<string, int> QueryIndex = new Dictionary<string, int>
    {
        ["Q1"] = 0x03,   // status (vendor id 1002)
        ["I"] = 0x0C,    // vendor info / firmware (1003), e.g. "#                           V32"
        ["F"] = 0x0D,    // rating (1004), e.g. "#230.0 004 024.0 50.0"
        ["BL"] = 0xF3,   // battery level in % reported by the UPS, "BL059" (1005)
        ["F4"] = 0xF4,   // vendor query 1006; "UPS No Ack" on MEC0003 – sent only to keep the vendor's exact cycle
    };

    /// <summary>
    /// State-changing commands, captured on the USB bus while the user pressed the vendor's buttons (25.11.2026) and
    /// observed on the UPS (the battery test switched it to battery for ~12 s). Sent only through
    /// <see cref="SendControlAsync"/>, which the UI calls after a confirmation dialog. Langid 0x0409 (index &lt; 0x80).
    /// Not mapped: startup, shutdown (0x18, no effect on the tested UPS), battery group/count (no USB command).
    /// </summary>
    public static readonly IReadOnlyDictionary<Model.UpsCommand, int> ControlIndex = new Dictionary<Model.UpsCommand, int>
    {
        [Model.UpsCommand.BeeperToggle] = 0x07,     // vendor "Buzzer: Turn on"
        [Model.UpsCommand.BatteryTest10s] = 0x04,   // vendor "Battery test 10s"
        [Model.UpsCommand.BatteryMaintenance] = 0x05, // vendor "Battery maintain" (UPS went on battery, twice, 26.11.2026)
        [Model.UpsCommand.CancelTask] = 0x0B,       // vendor "Cancel task"
        // Not offered: vendor "Shutdown stop output" sends 0x18, but the tested UPS ignored it (twice);
        // "Set battery group/count" send nothing to the UPS (kept by the vendor software only).
    };

    /// <summary>The chip's answer to a command the UPS does not support (e.g. vendor query 0xF4 on MEC0003, string 2).</summary>
    public const string NoAck = "UPS No Ack";

    /// <summary>Buffer handed to HidD_GetIndexedString by the vendor (wLength on the wire = 102).</summary>
    public const int BufferBytes = 100;

    /// <summary>Time between two requests, as the vendor service does it (one request per second).</summary>
    public static readonly TimeSpan MinSpacing = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Index value handed to HidD_GetIndexedString: indices ≥ 0x80 are sign-extended like the vendor's signed char,
    /// which makes Windows send them with language id 0x0408 (0x0409 + 0xFFFF, truncated) – the form the chip expects.
    /// </summary>
    public static int WireIndex(int index) => index >= 0x80 ? (sbyte)(byte)index : index;

    private readonly HidDevice _device;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private DateTimeOffset _lastRequest = DateTimeOffset.MinValue;

    public StringDescriptorTransport(HidDevice device) => _device = device;

    public int ConsecutiveFailures { get; private set; }

    /// <summary>Sends a read-only query and returns the reply text (null on failure/timeout).</summary>
    public async Task<string?> QueryAsync(string command, TimeSpan timeout, CancellationToken ct)
    {
        if (!QueryIndex.TryGetValue(command, out var index))
            throw new ArgumentException($"'{command}' is not an allowed read-only query", nameof(command));
        return await RequestAsync(index, timeout, ct).ConfigureAwait(false);
    }

    /// <summary>Sends a state-changing command (explicit user action only). Returns the chip's reply text.</summary>
    public async Task<string?> SendControlAsync(Model.UpsCommand command, TimeSpan timeout, CancellationToken ct)
    {
        if (!ControlIndex.TryGetValue(command, out var index))
            throw new ArgumentException($"'{command}' is not a known command for this interface", nameof(command));
        return await RequestAsync(index, timeout, ct).ConfigureAwait(false);
    }

    private async Task<string?> RequestAsync(int index, TimeSpan timeout, CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var wait = MinSpacing - (DateTimeOffset.Now - _lastRequest);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
            _lastRequest = DateTimeOffset.Now;

            // HidD_GetIndexedString is synchronous; run it off-thread and bound it with a timeout.
            var call = Task.Run(() => _device.GetIndexedString(WireIndex(index), BufferBytes), CancellationToken.None);
            var finished = await Task.WhenAny(call, Task.Delay(timeout, ct)).ConfigureAwait(false);
            if (finished != call)
            {
                ConsecutiveFailures++;
                return null;
            }
            var raw = await call.ConfigureAwait(false);
            var text = raw is null ? null : Decode(raw);
            ConsecutiveFailures = string.IsNullOrEmpty(text) ? ConsecutiveFailures + 1 : 0;
            return string.IsNullOrEmpty(text) ? null : text;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>UTF-16LE → text, stopping at NUL; trailing CR removed.</summary>
    internal static string Decode(byte[] raw)
    {
        var sb = new StringBuilder(raw.Length / 2);
        for (var i = 0; i + 1 < raw.Length; i += 2)
        {
            var ch = (char)(raw[i] | (raw[i + 1] << 8));
            if (ch == '\0') break;
            sb.Append(ch);
        }
        return sb.ToString().TrimEnd('\r', '\n');
    }

    public void Dispose()
    {
        _device.Dispose();
        _lock.Dispose();
    }
}
