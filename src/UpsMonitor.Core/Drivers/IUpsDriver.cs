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

    /// <summary>Identification text of the UPS board (Megatec "I": company, model, firmware). Null if not supported.</summary>
    Task<string?> ReadInfoAsync(CancellationToken ct) => Task.FromResult<string?>(null);

    /// <summary>Returns null when the UPS did not answer in time.</summary>
    Task<UpsReading?> ReadStatusAsync(CancellationToken ct);

    /// <summary>Non-null when the link failed (device unplugged / I/O error); the session must reconnect.</summary>
    Exception? Fault { get; }

    /// <summary>Explanation reported by the interface itself when the last status read returned no data (diagnostics).</summary>
    string? LastProblem => null;

    /// <summary>Commands this driver can send. Empty by default: drivers are read-only unless verified on hardware.</summary>
    IReadOnlyList<UpsCommand> SupportedCommands => [];

    /// <summary>Sends a state-changing command. Callers must have the user's explicit confirmation.</summary>
    Task<UpsCommandResult> SendCommandAsync(UpsCommand command, CancellationToken ct) =>
        Task.FromResult(new UpsCommandResult(false, "Comanda nu este disponibilă pentru acest tip de UPS."));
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
