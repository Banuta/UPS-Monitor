namespace UpsMonitor.Core;

/// <summary>Where configuration and data live.</summary>
public static class AppPaths
{
    /// <summary>Windows: named pipe "UpsMonitor.v1". Linux: Unix socket created by the systemd service.</summary>
    public static string PipeName => OperatingSystem.IsWindows() ? "UpsMonitor.v1" : LinuxSocketPath;

    public const string LinuxSocketPath = "/run/upsmonitor/upsmonitor.sock";
    public const string ServiceName = "UpsMonitor";

    /// <summary>Shared data folder used by the service: %ProgramData%\UpsMonitor on Windows, /var/lib/upsmonitor on Linux.</summary>
    public static string ServiceDataDir => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "UpsMonitor")
        : "/var/lib/upsmonitor";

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
