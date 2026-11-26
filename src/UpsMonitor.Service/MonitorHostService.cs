using UpsMonitor.Core;
using UpsMonitor.Core.Drivers;
using UpsMonitor.Core.Engine;
using UpsMonitor.Core.Ipc;
using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Service;

/// <summary>Runs the monitor engine as a Windows service and serves its state to tray apps.</summary>
public sealed class MonitorHostService(ILogger<MonitorHostService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var dataDir = AppPaths.ServiceDataDir;
        Directory.CreateDirectory(dataDir);

        var settings = MonitorSettings.LoadOrCreate(AppPaths.SettingsFile(dataDir));
        var profiles = ProfileStore.Load(AppPaths.ModelsOverrideFile(dataDir), AppPaths.LearnedModelsFile(dataDir));
        var journal = new FileJournal(AppPaths.JournalDir(dataDir));

        await using var engine = new MonitorEngine(profiles, DriverRegistry.CreateDefault(), settings,
            new WindowsShutdownExecutor(), journal, diagnosticsDir: AppPaths.DiagnosticsDir(dataDir));
        engine.EventRaised += e => log.LogInformation("{Kind}: {Message}", e.Kind, e.Message);
        engine.Start();
        log.LogInformation("UPS Monitor started. Data folder: {Dir}. Models: {Count}", dataDir, profiles.Models.Count);

        var server = new PipeServer(engine);
        try
        {
            await server.RunAsync(stoppingToken);
        }
        catch (OperationCanceledException) { }
    }
}
