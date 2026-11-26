using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;
using UpsMonitor.Core.Protocol;
using UpsMonitor.Core.Transport;

namespace UpsMonitor.Core.Drivers;

/// <summary>Megatec protocol over USB string descriptors (0001:0000 "MEC0003" and similar chips).</summary>
public sealed class MegatecStringDescriptorDriver : IUpsDriver
{
    public const string Id = "megatec-usb-string";

    private readonly HidDeviceInfo _info;
    private readonly ModelProfile _profile;
    private StringDescriptorTransport? _transport;

    public MegatecStringDescriptorDriver(HidDeviceInfo info, ModelProfile profile)
    {
        _info = info;
        _profile = profile;
    }

    public string DriverId => Id;

    /// <summary>Many consecutive failures usually mean the device was unplugged; let the session reconnect.</summary>
    public Exception? Fault => _transport is { ConsecutiveFailures: >= 10 } ? new IOException("UPS does not answer string requests") : null;

    private TimeSpan Timeout => TimeSpan.FromMilliseconds(_profile.ReplyTimeoutMs);

    public Task ConnectAsync(CancellationToken ct)
    {
        _transport = new StringDescriptorTransport(HidDevice.Open(_info));
        return Task.CompletedTask;
    }

    public async Task<UpsRating?> ReadRatingAsync(CancellationToken ct)
    {
        var text = await Transport.QueryAsync("F", Timeout, ct).ConfigureAwait(false);
        if (text is null) return null;
        var i = text.IndexOf('#');
        return i < 0 ? null : MegatecParser.ParseF(text[i..]);
    }

    public async Task<string?> ReadInfoAsync(CancellationToken ct)
    {
        var text = await Transport.QueryAsync("I", Timeout, ct).ConfigureAwait(false);
        return ParseInfoReply(text);
    }

    private static string? ParseInfoReply(string? text)
    {
        var i = text?.IndexOf('#') ?? -1;
        if (i < 0) return null;
        var candidate = text![i..];
        return MegatecParser.ParseF(candidate) is null && MegatecParser.ParseI(candidate)?.Firmware is not null ? candidate : null;
    }

    public string? LastProblem { get; private set; }

    private int? _blCandidate;
    private int? _blConfirmed;

    /// <summary>
    /// One polling cycle, exactly as the vendor service upsSmartServer does it (captured on the USB bus):
    /// Q1 → I → F → BL → 0xF4, one request per second (the transport enforces the spacing). Sending only Q1/BL, or BL
    /// with the wrong language id, left the chip returning a frozen Q1 buffer; with this cycle every Q1 was fresh.
    /// </summary>
    public async Task<UpsReading?> ReadStatusAsync(CancellationToken ct)
    {
        var text = await Transport.QueryAsync("Q1", Timeout, ct).ConfigureAwait(false);
        await Transport.QueryAsync("I", Timeout, ct).ConfigureAwait(false);
        await Transport.QueryAsync("F", Timeout, ct).ConfigureAwait(false);
        var blText = await Transport.QueryAsync("BL", Timeout, ct).ConfigureAwait(false);
        await Transport.QueryAsync("F4", Timeout, ct).ConfigureAwait(false);

        if (blText is not null && !blText.Contains(StringDescriptorTransport.NoAck, StringComparison.OrdinalIgnoreCase)
            && MegatecParser.ParseBL(blText) is { } bl)
        {
            // The first answer after (re)connecting can be stale ("BL000"): trust a value once seen twice in a row.
            if (bl == _blCandidate) _blConfirmed = bl;
            _blCandidate = bl;
        }

        if (text is null)
        {
            LastProblem = "interfața USB nu a răspuns la interogarea de stare";
            return null;
        }
        if (text.Contains(StringDescriptorTransport.NoAck, StringComparison.OrdinalIgnoreCase))
        {
            LastProblem = "cipul USB raportează „UPS No Ack”: placa UPS-ului nu răspunde la interogarea de stare";
            return null;
        }
        var reading = MegatecParser.ParseQ1Lenient(text);
        if (reading is null)
        {
            LastProblem = $"răspuns incomplet de la cip (se reia la ciclul următor): {text}";
            return null;
        }
        if (reading.IsAllZero)
        {
            // The chip answers zeros until it has data from the UPS board (right after connecting, or if the board is off).
            LastProblem = "interfața USB trimite doar zerouri (nu are încă date de la placa UPS-ului)";
            return null;
        }
        LastProblem = null;
        return _blConfirmed is { } pct ? reading with { BatteryChargePercent = pct } : reading;
    }

    public IReadOnlyList<UpsCommand> SupportedCommands { get; } = [.. StringDescriptorTransport.ControlIndex.Keys];

    public async Task<UpsCommandResult> SendCommandAsync(UpsCommand command, CancellationToken ct)
    {
        if (!StringDescriptorTransport.ControlIndex.ContainsKey(command))
            return new UpsCommandResult(false, "Comanda nu este disponibilă pentru această interfață.");
        var reply = await Transport.SendControlAsync(command, Timeout, ct).ConfigureAwait(false);
        // Megatec control commands have no reply: the chip then answers with its generic text "UPS No Ack" even though
        // the command was executed (verified: the 10 s test and maintenance started). Delivery is what we can confirm.
        if (reply is null)
            return new UpsCommandResult(false, "Interfața USB nu a răspuns – comanda probabil nu a ajuns la UPS.");
        return new UpsCommandResult(true, reply.Contains(StringDescriptorTransport.NoAck, StringComparison.OrdinalIgnoreCase)
            ? "Comandă trimisă și primită de interfața USB (UPS-ul nu trimite confirmare pentru comenzi; urmărește starea afișată)."
            : $"Comandă trimisă (răspuns: {reply.Trim()}).");
    }

    private StringDescriptorTransport Transport => _transport ?? throw new InvalidOperationException("Driver not connected");

    public ValueTask DisposeAsync()
    {
        _transport?.Dispose();
        _transport = null;
        return ValueTask.CompletedTask;
    }
}

public sealed class MegatecStringDescriptorDriverFactory : IUpsDriverFactory
{
    public string DriverId => MegatecStringDescriptorDriver.Id;

    public IUpsDriver Create(HidDeviceInfo device, ModelProfile profile) => new MegatecStringDescriptorDriver(device, profile);
}
