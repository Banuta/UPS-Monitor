using System.Text;
using UpsMonitor.Core.Hid;

namespace UpsMonitor.Core.Transport;

/// <summary>
/// "String descriptor" USB UPS interface (seen as 0001:0000, product "MEC0003", and similar):
/// each Megatec command is mapped to a USB string-descriptor index, and the UPS returns the reply as that string.
/// Works through the generic Windows HID driver (HidD_GetIndexedString), no driver install needed.
/// Only read-only queries are mapped. Indices used for control (beeper, cancel, shutdown, test) are not exposed.
/// </summary>
public sealed class StringDescriptorTransport : IDisposable
{
    /// <summary>Read-only queries only.</summary>
    public static readonly IReadOnlyDictionary<string, int> QueryIndex = new Dictionary<string, int>
    {
        ["Q1"] = 0x03,   // status
        ["F"] = 0x0D,    // rating
        ["I"] = 0x0C,    // vendor info
    };

    /// <summary>Buffer size used by the vendor client; larger requests can lock some of these chips.</summary>
    public const int BufferBytes = 102;

    private readonly HidDevice _device;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public StringDescriptorTransport(HidDevice device) => _device = device;

    public int ConsecutiveFailures { get; private set; }

    /// <summary>Sends a read-only query and returns the reply text (null on failure/timeout).</summary>
    public async Task<string?> QueryAsync(string command, TimeSpan timeout, CancellationToken ct)
    {
        if (!QueryIndex.TryGetValue(command, out var index))
            throw new ArgumentException($"'{command}' is not an allowed read-only query", nameof(command));

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // HidD_GetIndexedString is synchronous; run it off-thread and bound it with a timeout.
            var call = Task.Run(() => _device.GetIndexedString(index, BufferBytes), CancellationToken.None);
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
