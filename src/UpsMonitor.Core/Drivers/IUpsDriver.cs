using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Core.Drivers;

/// <summary>Talks to one UPS. Drivers expose read-only operations; control commands are a separate, explicit feature.</summary>
public interface IUpsDriver : IAsyncDisposable
{
    string DriverId { get; }

    /// <summary>Opens the device and prepares the link (e.g. UART speed).</summary>
    Task ConnectAsync(CancellationToken ct);

    Task<UpsRating?> ReadRatingAsync(CancellationToken ct);

    /// <summary>Returns null when the UPS did not answer in time.</summary>
    Task<UpsReading?> ReadStatusAsync(CancellationToken ct);

    /// <summary>Non-null when the link failed (device unplugged / I/O error); the session must reconnect.</summary>
    Exception? Fault { get; }
}

public interface IUpsDriverFactory
{
    string DriverId { get; }
    IUpsDriver Create(HidDeviceInfo device, ModelProfile profile);
}

public sealed class DriverRegistry
{
    private readonly Dictionary<string, IUpsDriverFactory> _factories = new(StringComparer.OrdinalIgnoreCase);

    public DriverRegistry Add(IUpsDriverFactory factory)
    {
        _factories[factory.DriverId] = factory;
        return this;
    }

    public IUpsDriverFactory? Find(string driverId) => _factories.GetValueOrDefault(driverId);

    public static DriverRegistry CreateDefault() => new DriverRegistry()
        .Add(new MegatecRichcommHidDriverFactory())
        .Add(new MegatecStringDescriptorDriverFactory())
        .Add(new HidPowerDeviceDriverFactory());
}
