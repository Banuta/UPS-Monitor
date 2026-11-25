namespace UpsMonitor.Tray;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\UpsMonitor.Tray", out var isFirst);
        if (!isFirst) return;   // already running in this session

        ApplicationConfiguration.Initialize();
        var showWindow = !args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);
        Application.Run(new TrayAppContext(showWindow));
    }
}
