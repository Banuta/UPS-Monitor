using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;
using UpsMonitor.Core.Protocol;
using UpsMonitor.Core.Transport;

namespace UpsMonitor.Core.Drivers;

/// <summary>Megatec protocol over the Richcomm USB-HID to UART bridge.</summary>
public sealed class MegatecRichcommHidDriver : IUpsDriver
{
    public const string Id = "megatec-richcomm-hid";

    private readonly HidDeviceInfo _info;
    private readonly ModelProfile _profile;
    private RichcommHidUart? _uart;
    private MegatecClient? _client;

    public MegatecRichcommHidDriver(HidDeviceInfo info, ModelProfile profile)
    {
        _info = info;
        _profile = profile;
    }

    public string DriverId => Id;

    public Exception? Fault => _uart?.Fault;

    private TimeSpan ReplyTimeout => TimeSpan.FromMilliseconds(_profile.ReplyTimeoutMs);

    public async Task ConnectAsync(CancellationToken ct)
    {
        var device = HidDevice.Open(_info);
        _uart = new RichcommHidUart(device);
        _uart.Start();
        await _uart.SetBaudAsync(_profile.BaudRate, ct).ConfigureAwait(false);
        await Task.Delay(200, ct).ConfigureAwait(false);
        _client = new MegatecClient(_uart);
    }

    public Task<UpsRating?> ReadRatingAsync(CancellationToken ct) =>
        Client.QueryRatingAsync(ReplyTimeout, ct);

    public Task<UpsReading?> ReadStatusAsync(CancellationToken ct) =>
        Client.QueryStatusAsync(ReplyTimeout, ct);

    public Task<string?> ReadInfoAsync(CancellationToken ct) =>
        Client.QueryInfoAsync(ReplyTimeout, ct);

    private MegatecClient Client => _client ?? throw new InvalidOperationException("Driver not connected");

    public async ValueTask DisposeAsync()
    {
        if (_uart is not null) await _uart.DisposeAsync().ConfigureAwait(false);
        _uart = null;
        _client = null;
    }
}

public sealed class MegatecRichcommHidDriverFactory : IUpsDriverFactory
{
    public string DriverId => MegatecRichcommHidDriver.Id;

    public IUpsDriver Create(HidDeviceInfo device, ModelProfile profile) => new MegatecRichcommHidDriver(device, profile);
}
