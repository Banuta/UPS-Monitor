using System.Text.Json;

namespace UpsMonitor.Core.Engine;

public enum ShutdownAction
{
    Shutdown,
    Hibernate,
}

/// <summary>When to turn the PC off while running on UPS battery.</summary>
public sealed record ShutdownPolicy
{
    public bool Enabled { get; init; } = true;

    /// <summary>Shut down after this many minutes on battery (0 = do not use this rule).</summary>
    public int OnBatteryMinutes { get; init; } = 5;

    /// <summary>Shut down when the estimated charge on battery drops below this percent (0 = do not use this rule).</summary>
    public int BatteryPercentBelow { get; init; } = 30;

    /// <summary>Shut down when the UPS signals "battery low".</summary>
    public bool OnBatteryLowSignal { get; init; } = true;

    /// <summary>Countdown shown to the user before the action runs; cancelled automatically if mains returns.</summary>
    public int WarningSeconds { get; init; } = 60;

    public ShutdownAction Action { get; init; } = ShutdownAction.Shutdown;

    /// <summary>Close applications that block the shutdown (unsaved work is lost, but the PC turns off before the battery runs out).</summary>
    public bool ForceCloseApplications { get; init; } = true;

    /// <summary>Test mode: everything runs, but the PC is not actually turned off.</summary>
    public bool DryRun { get; init; }
}

public sealed record MonitorSettings
{
    public int DiscoveryIntervalMs { get; init; } = 3000;

    /// <summary>No reading for this long = "UPS not responding".</summary>
    public int StaleSeconds { get; init; } = 30;

    /// <summary>How often a history sample is stored per UPS.</summary>
    public int HistoryIntervalSeconds { get; init; } = 60;

    /// <summary>Identify unknown UPS devices automatically when they are plugged in (read-only queries only).</summary>
    public bool AutoDetectUnknownDevices { get; init; } = true;

    public ShutdownPolicy Shutdown { get; init; } = new();

    public static MonitorSettings LoadOrCreate(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<MonitorSettings>(File.ReadAllText(path), Profiles.ProfileCatalog.JsonOptions) ?? new();
        }
        catch (JsonException)
        {
            // fall through to defaults; a corrupt file must never stop UPS monitoring
            return new MonitorSettings();
        }

        var defaults = new MonitorSettings();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(defaults, Profiles.ProfileCatalog.JsonOptions));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return defaults;
    }
}
