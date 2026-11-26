using UpsMonitor.Core;
using UpsMonitor.Core.Drivers;
using UpsMonitor.Core.Engine;
using UpsMonitor.Core.Ipc;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Tray;

/// <summary>Where the tray app gets its data: the Windows service (preferred) or an in-process engine.</summary>
internal interface IMonitorSource : IAsyncDisposable
{
    string ModeDescription { get; }
    string DataDirectory { get; }
    event Action<MonitorSnapshot>? SnapshotReceived;
    event Action<UpsEvent>? EventReceived;
    event Action<IReadOnlyList<UpsEvent>>? EventsReceived;
    event Action? Lost;
    void Start();
    Task CancelShutdownAsync();
    /// <summary>Sends a UPS command the user has already confirmed.</summary>
    Task<UpsCommandResult> SendCommandAsync(string upsId, UpsCommand command);
}

internal sealed class ServiceMonitorSource(PipeClient client) : IMonitorSource
{
    public string ModeDescription => "Conectat la serviciul Windows UPS Monitor";
    public string DataDirectory => AppPaths.ServiceDataDir;

    public event Action<MonitorSnapshot>? SnapshotReceived { add => client.SnapshotReceived += value; remove => client.SnapshotReceived -= value; }
    public event Action<UpsEvent>? EventReceived { add => client.EventReceived += value; remove => client.EventReceived -= value; }
    public event Action<IReadOnlyList<UpsEvent>>? EventsReceived { add => client.EventsReceived += value; remove => client.EventsReceived -= value; }
    public event Action? Lost { add => client.Disconnected += value; remove => client.Disconnected -= value; }

    public void Start() => client.Start();
    public Task CancelShutdownAsync() => client.CancelShutdownAsync();
    public Task<UpsCommandResult> SendCommandAsync(string upsId, UpsCommand command) => client.SendCommandAsync(upsId, command, TimeSpan.FromSeconds(15));
    public ValueTask DisposeAsync() => client.DisposeAsync();
}

/// <summary>Runs the monitor inside the tray app (no service installed). Monitoring stops when the user logs off.</summary>
internal sealed class EmbeddedMonitorSource : IMonitorSource
{
    private readonly MonitorEngine _engine;

    public EmbeddedMonitorSource()
    {
        DataDirectory = AppPaths.UserDataDir;
        Directory.CreateDirectory(DataDirectory);
        var settings = MonitorSettings.LoadOrCreate(AppPaths.SettingsFile(DataDirectory));
        var profiles = ProfileStore.Load(AppPaths.ModelsOverrideFile(DataDirectory), AppPaths.LearnedModelsFile(DataDirectory));
        _engine = new MonitorEngine(profiles, DriverRegistry.CreateDefault(), settings,
            new WindowsShutdownExecutor(), new FileJournal(AppPaths.JournalDir(DataDirectory)),
            diagnosticsDir: AppPaths.DiagnosticsDir(DataDirectory));
    }

    public string ModeDescription => "Mod local (serviciul Windows nu este instalat)";
    public string DataDirectory { get; }

    public event Action<MonitorSnapshot>? SnapshotReceived { add => _engine.SnapshotChanged += value; remove => _engine.SnapshotChanged -= value; }
    public event Action<UpsEvent>? EventReceived { add => _engine.EventRaised += value; remove => _engine.EventRaised -= value; }
    public event Action<IReadOnlyList<UpsEvent>>? EventsReceived;
    public event Action? Lost { add { } remove { } }

    public void Start()
    {
        EventsReceived?.Invoke(_engine.RecentEvents(200));
        _engine.Start();
    }

    public Task CancelShutdownAsync()
    {
        _engine.CancelShutdown();
        return Task.CompletedTask;
    }

    public Task<UpsCommandResult> SendCommandAsync(string upsId, UpsCommand command) =>
        _engine.ExecuteCommandAsync(upsId, command, CancellationToken.None);

    public ValueTask DisposeAsync() => _engine.DisposeAsync();
}
