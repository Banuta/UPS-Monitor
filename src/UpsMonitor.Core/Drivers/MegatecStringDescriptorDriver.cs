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

    public async Task<UpsReading?> ReadStatusAsync(CancellationToken ct)
    {
        var text = await Transport.QueryAsync("Q1", Timeout, ct).ConfigureAwait(false);
        return text is null ? null : MegatecParser.ParseQ1Lenient(text);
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
