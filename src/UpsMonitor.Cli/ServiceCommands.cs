using System.Runtime.InteropServices;
using UpsMonitor.Core;
using UpsMonitor.Core.Drivers;
using UpsMonitor.Core.Engine;
using UpsMonitor.Core.Ipc;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Cli;

/// <summary>The background service (Linux: run by systemd) and the commands that talk to it.</summary>
internal static class ServiceCommands
{
    /// <summary>Runs the monitor until SIGTERM/SIGINT: same engine, rules and journal as the Windows service.</summary>
    public static async Task<int> RunDaemonAsync()
    {
        if (!OperatingSystem.IsWindows() && Environment.UserName != "root")
            Console.Error.WriteLine("Atenție: serviciul trebuie să ruleze ca root (acces la USB și oprirea PC-ului). Porniți-l cu: sudo systemctl start upsmonitor");

        var dataDir = AppPaths.ServiceDataDir;
        Directory.CreateDirectory(dataDir);
        var settings = MonitorSettings.LoadOrCreate(AppPaths.SettingsFile(dataDir));
        var profiles = ProfileStore.Load(AppPaths.ModelsOverrideFile(dataDir), AppPaths.LearnedModelsFile(dataDir));
        var journal = new FileJournal(AppPaths.JournalDir(dataDir));
        IShutdownExecutor executor = OperatingSystem.IsWindows() ? new WindowsShutdownExecutor() : new LinuxShutdownExecutor();

        using var cts = new CancellationTokenSource();
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; cts.Cancel(); });
        using var intr = PosixSignalRegistration.Create(PosixSignal.SIGINT, c => { c.Cancel = true; cts.Cancel(); });

        if (!OperatingSystem.IsWindows())
        {
            // systemd creates /run/upsmonitor (RuntimeDirectory=); a socket left by a crash would block the new one.
            Directory.CreateDirectory(Path.GetDirectoryName(AppPaths.LinuxSocketPath)!);
            try { File.Delete(AppPaths.LinuxSocketPath); } catch (IOException) { }
        }

        await using var engine = new MonitorEngine(profiles, DriverRegistry.CreateDefault(), settings, executor, journal,
            diagnosticsDir: AppPaths.DiagnosticsDir(dataDir));
        engine.EventRaised += e =>
        {
            Console.WriteLine($"{e.Kind}: {e.Message}");   // → journalctl -u upsmonitor
            if (!OperatingSystem.IsWindows() && e.Kind is UpsEventKind.ShutdownScheduled or UpsEventKind.ShutdownCancelled)
                LinuxShutdownExecutor.Broadcast("UPS Monitor: " + e.Message);
        };
        engine.Start();
        Console.WriteLine($"UPS Monitor {typeof(Program).Assembly.GetName().Version} pornit. Date: {dataDir}. Modele în catalog: {profiles.Models.Count}. " +
                          $"Oprire PC: {(settings.Shutdown.Enabled ? $"după {settings.Shutdown.OnBatteryMinutes} min pe baterie sau sub {settings.Shutdown.BatteryPercentBelow}%" : "dezactivată")}" +
                          (settings.Shutdown.DryRun ? " (MOD TEST: nu oprește)" : ""));
        try
        {
            // Linux: the window is a page served by the service (127.0.0.1 only), next to the pipe the commands use.
            var web = OperatingSystem.IsWindows() ? Task.CompletedTask : new Web.WebServer(engine).RunAsync(cts.Token);
            await new PipeServer(engine).RunAsync(cts.Token);
            await web;
        }
        catch (OperationCanceledException) { }
        Console.WriteLine("UPS Monitor oprit.");
        return 0;
    }

    /// <summary>Opens the window (the service's local page) in an app-style browser window, else the default browser.</summary>
    public static async Task<int> GuiAsync()
    {
        var url = Web.WebServer.Url;
        if (!await IsServiceRunningAsync())
        {
            Console.Error.WriteLine("Serviciul UPS Monitor nu rulează, deci fereastra nu are de unde lua datele.");
            Console.Error.WriteLine("Porniți-l cu: sudo systemctl enable --now upsmonitor   (jurnal: journalctl -u upsmonitor)");
            TryOpen("xdg-open", url);   // the page itself explains that the service does not answer
            return 1;
        }
        // Chromium-family browsers show the page as its own window (no tabs or address bar), like a desktop app.
        foreach (var b in new[] { "chromium", "chromium-browser", "google-chrome", "google-chrome-stable", "brave-browser", "microsoft-edge" })
            if (TryOpen(b, $"--app={url}", "--new-window")) { Console.WriteLine($"UPS Monitor: {url}"); return 0; }
        foreach (var b in new[] { "xdg-open", "firefox", "sensible-browser", "x-www-browser" })
            if (TryOpen(b, url)) { Console.WriteLine($"UPS Monitor: {url}"); return 0; }
        Console.WriteLine($"Deschideți în browser adresa: {url}");
        return 0;
    }

    private static bool TryOpen(string program, params string[] args)
    {
        var path = (Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin").Split(':')
            .Select(d => Path.Combine(d, program)).FirstOrDefault(File.Exists);
        if (path is null) return false;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi);
            return p is not null;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    public static async Task<PipeClient?> ConnectAsync()
    {
        var client = await PipeClient.TryConnectAsync(TimeSpan.FromSeconds(2), CancellationToken.None);
        if (client is null)
        {
            Console.Error.WriteLine("Serviciul UPS Monitor nu rulează.");
            if (!OperatingSystem.IsWindows())
                Console.Error.WriteLine("Porniți-l cu: sudo systemctl enable --now upsmonitor   (jurnal: journalctl -u upsmonitor)");
        }
        return client;
    }

    /// <summary>True when the service is running: commands that talk to the UPS directly must not run in parallel with it.</summary>
    public static async Task<bool> IsServiceRunningAsync()
    {
        await using var c = await PipeClient.TryConnectAsync(TimeSpan.FromMilliseconds(500), CancellationToken.None);
        return c is not null;
    }

    public static async Task<int> StatusAsync(bool watch)
    {
        await using var client = await ConnectAsync();
        if (client is null) return 2;
        var first = new TaskCompletionSource<MonitorSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        MonitorSnapshot? latest = null;
        client.SnapshotReceived += s => { latest = s; first.TrySetResult(s); };
        client.EventReceived += e => { if (watch) Console.WriteLine($"[{e.Time:HH:mm:ss}] {e.Message}"); };
        client.Start();
        if (await Task.WhenAny(first.Task, Task.Delay(5000)) != first.Task)
        {
            Console.Error.WriteLine("Serviciul nu a trimis starea la timp.");
            return 2;
        }
        // The first snapshot may come before the first reading: give the service a moment if a UPS is still connecting.
        if (first.Task.Result.Ups.Any(u => u.Reading is null)) await Task.Delay(3000);
        if (!watch)
        {
            Output.PrintSnapshot(latest!);
            return latest!.Ups.Any(u => u.Power is PowerState.OnBattery or PowerState.BatteryLow) ? 1 : 0;
        }
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        while (!cts.IsCancellationRequested)
        {
            if (!Console.IsOutputRedirected) Console.Clear();
            Output.PrintSnapshot(latest!);
            Console.WriteLine("\n(Ctrl+C pentru ieșire)");
            try { await Task.Delay(3000, cts.Token); } catch (OperationCanceledException) { }
        }
        return 0;
    }

    public static async Task<int> CancelShutdownAsync()
    {
        await using var client = await ConnectAsync();
        if (client is null) return 2;
        client.Start();
        await client.CancelShutdownAsync();
        await Task.Delay(300);
        Console.WriteLine("Cererea de anulare a fost trimisă. Oprirea rămâne anulată până revine curentul.");
        return 0;
    }

    public static async Task<int> CommandAsync(string[] args)
    {
        // upsmonitor command [nr|id] <beeper|test|intretinere|anulare> [--da]
        var words = args.Skip(1).Where(a => !a.StartsWith("--")).ToList();
        var yes = args.Contains("--da") || args.Contains("--yes");
        if (words.Count == 0 || ParseCommand(words[^1]) is not { } command)
        {
            Console.WriteLine("Utilizare: upsmonitor command [nr|id UPS] beeper|test|intretinere|anulare [--da]");
            return 1;
        }
        await using var client = await ConnectAsync();
        if (client is null) return 2;
        var snap = new TaskCompletionSource<MonitorSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.SnapshotReceived += s => snap.TrySetResult(s);
        client.Start();
        if (await Task.WhenAny(snap.Task, Task.Delay(5000)) != snap.Task) { Console.Error.WriteLine("Serviciul nu răspunde."); return 2; }
        var ups = snap.Task.Result.Ups;
        UpsState? target = words.Count > 1
            ? int.TryParse(words[0], out var nr) && nr >= 1 && nr <= ups.Count ? ups[nr - 1]
              : ups.FirstOrDefault(u => string.Equals(u.Id, words[0], StringComparison.OrdinalIgnoreCase))
            : ups.Count == 1 ? ups[0] : null;
        if (target is null)
        {
            Console.Error.WriteLine(ups.Count == 0 ? "Niciun UPS conectat." : "Alegeți UPS-ul (numărul din „upsmonitor status”): upsmonitor command 1 test");
            return 1;
        }
        if (!target.Commands.Contains(command))
        {
            Console.Error.WriteLine($"{target.DisplayName}: comanda „{Output.CommandName(command)}” nu este disponibilă pentru acest tip de UPS.");
            return 1;
        }
        if (!yes)
        {
            Console.Write($"Trimit către {target.DisplayName} comanda: {Output.CommandName(command)}. Confirmați? (da/nu): ");
            var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
            if (answer is not ("da" or "d" or "yes" or "y")) { Console.WriteLine("Anulat."); return 1; }
        }
        var result = await client.SendCommandAsync(target.Id, command, TimeSpan.FromSeconds(20));
        Console.WriteLine(result.Message);
        return result.Sent ? 0 : 1;
    }

    private static UpsCommand? ParseCommand(string s) => s.ToLowerInvariant() switch
    {
        "beeper" or "avertizor" or "buzzer" => UpsCommand.BeeperToggle,
        "test" or "test10" => UpsCommand.BatteryTest10s,
        "intretinere" or "întreținere" or "maintenance" => UpsCommand.BatteryMaintenance,
        "anulare" or "cancel" => UpsCommand.CancelTask,
        _ => null,
    };
}
