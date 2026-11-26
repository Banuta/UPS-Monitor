namespace UpsMonitor.Core;

/// <summary>Where configuration and data live.</summary>
public static class AppPaths
{
    public const string PipeName = "UpsMonitor.v1";
    public const string ServiceName = "UpsMonitor";

    /// <summary>Shared data folder used by the Windows service: %ProgramData%\UpsMonitor.</summary>
    public static string ServiceDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "UpsMonitor");

    /// <summary>Per-user data folder used when the tray app runs the monitor itself: %LocalAppData%\UpsMonitor.</summary>
    public static string UserDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UpsMonitor");

    public static string SettingsFile(string dataDir) => Path.Combine(dataDir, "settings.json");
    public static string ModelsOverrideFile(string dataDir) => Path.Combine(dataDir, "ups_models.json");
    /// <summary>Models created automatically when an unknown UPS was plugged in.</summary>
    public static string LearnedModelsFile(string dataDir) => Path.Combine(dataDir, "ups_models.learned.json");
    public static string JournalDir(string dataDir) => Path.Combine(dataDir, "logs");
    /// <summary>Diagnostic reports for unrecognized devices (one JSON per device and time).</summary>
    public static string DiagnosticsDir(string dataDir) => Path.Combine(dataDir, "logs", "diagnostics");
}
