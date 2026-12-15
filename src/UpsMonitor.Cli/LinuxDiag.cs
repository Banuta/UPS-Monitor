using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using UpsMonitor.Core;
using UpsMonitor.Core.Detection;
using UpsMonitor.Core.Drivers;
using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Hid.Linux;

namespace UpsMonitor.Cli;

/// <summary>
/// "upsmonitor diag": everything needed to understand why a Linux PC does not see a UPS, in one archive the client
/// can send by e-mail. Read-only: lists USB devices and drivers, looks for programs that hold the UPS (NUT…),
/// checks permissions, and (unless the service is running or --fara-ups) asks each UPS candidate the safe read queries.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
internal static class LinuxDiag
{
    /// <summary>Programs that take the UPS USB interface for themselves (NUT drivers, apcupsd…).</summary>
    internal static readonly string[] ConflictingProcesses =
    [
        "usbhid-ups", "blazer_usb", "nutdrv_qx", "richcomm_usb", "tripplite_usb", "bcmxcp_usb", "riello_usb",
        "upsdrvctl", "upsd", "upsmon", "apcupsd", "powerpanel", "pwrstatd", "upsBackground", "upssmartview", "upsSmartServer",
    ];

    public static async Task<int> RunAsync(string[] args)
    {
        var noProbe = args.Contains("--fara-ups") || args.Contains("--no-probe");
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var outDir = Path.Combine(args.Skip(1).FirstOrDefault(a => !a.StartsWith("--")) ?? Environment.CurrentDirectory, $"upsmonitor-diag-{stamp}");
        Directory.CreateDirectory(outDir);
        var sb = new StringBuilder();
        void W(string line = "") { sb.AppendLine(line); Console.WriteLine(line); }

        W($"UPS Monitor – diagnostic Linux – {DateTime.Now:dd.MM.yyyy HH:mm:ss}");
        W($"Versiune program: {typeof(Program).Assembly.GetName().Version}");
        W($"Sistem: {OsName()} | kernel {Read("/proc/sys/kernel/osrelease")} | {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}");
        var root = Environment.UserName == "root";
        W($"Utilizator: {Environment.UserName}{(root ? "" : "  (NU este root: unele verificări pot eșua – rulați cu sudo)")}");
        W();

        // 1. USB devices and the kernel driver bound to each interface
        W("== 1. Dispozitive USB ==");
        var usbRoot = "/sys/bus/usb/devices";
        var upsLike = new List<string>();
        if (Directory.Exists(usbRoot))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(usbRoot).OrderBy(x => x))
            {
                var dir = LinuxPath.RealPath(entry) ?? entry;
                var vid = Read(Path.Combine(dir, "idVendor"));
                if (vid is null) continue;
                var pid = Read(Path.Combine(dir, "idProduct"));
                var product = Read(Path.Combine(dir, "product"));
                var maker = Read(Path.Combine(dir, "manufacturer"));
                if (Read(Path.Combine(dir, "bDeviceClass")) == "09") continue;   // hubs
                var vidNum = Convert.ToUInt16(vid, 16);
                var known = DeviceScanner.UpsVendors.GetValueOrDefault(vidNum);
                var mark = known is not null || IsUpsText(product) || IsUpsText(maker) ? "  <== posibil UPS" : "";
                if (mark.Length > 0) upsLike.Add($"{vid}:{pid}");
                W($"{Path.GetFileName(entry)}  {vid}:{pid}  \"{maker}\" \"{product}\"{mark}");
                if (known is not null) W($"    furnizor interfață: {known}");
                foreach (var itf in Directory.EnumerateDirectories(dir).Where(d => File.Exists(Path.Combine(d, "bInterfaceClass"))).OrderBy(x => x))
                {
                    var cls = Read(Path.Combine(itf, "bInterfaceClass"));
                    var driverLink = Path.Combine(itf, "driver");
                    var driver = Directory.Exists(driverLink) ? Path.GetFileName(LinuxPath.RealPath(driverLink)) : null;
                    var hidraw = Directory.Exists(itf)
                        ? Directory.EnumerateDirectories(itf, "hidraw*", SearchOption.AllDirectories).Select(Path.GetFileName).Where(n => n != "hidraw").ToList()
                        : [];
                    W($"    interfață {Path.GetFileName(itf)} clasa {cls}{(cls == "03" ? " (HID)" : "")}: driver {driver ?? "NICIUNUL"}" +
                      (hidraw.Count > 0 ? $", noduri {string.Join(", ", hidraw.Select(h => "/dev/" + h))}" : ""));
                    if (cls == "03" && driver is null && mark.Length > 0)
                        W("    !!! interfața HID a UPS-ului nu are driver de kernel: de obicei NUT (sau alt program) a preluat-o.");
                }
            }
        }
        else W("(sysfs indisponibil)");
        if (upsLike.Count == 0) W("!!! Niciun dispozitiv USB care să pară UPS. Verificați cablul USB (unele UPS-uri au cablu doar pentru serial RS232).");
        W();

        // 2. HID interfaces as UPS Monitor sees them, and their permissions
        W("== 2. Interfețe HID văzute de UPS Monitor ==");
        var devices = LinuxHidEnumerator.Enumerate();
        foreach (var d in devices)
        {
            var mode = File.Exists(d.Path) || LinuxHidEnumerator.IsUsbfsPath(d.Path) ? Permissions(d.Path) : "?";
            W($"{d.Path}  {d.VidPid}  \"{d.Manufacturer}\" \"{d.Product}\"  page 0x{d.UsagePage:X4}  in/out/feature {d.InputReportLength}/{d.OutputReportLength}/{d.FeatureReportLength}  drepturi {mode}" +
              (AutoDetector.IsCandidate(d) ? "  <== candidat UPS" : ""));
            if (LinuxHidEnumerator.IsUsbfsPath(d.Path))
                W("    (fără nod hidraw: doar interogările prin texte USB sunt posibile; opriți programul care a preluat interfața)");
        }
        if (devices.Count == 0) W("(niciuna)");
        W();

        // 3. Programs that hold UPS interfaces
        W("== 3. Programe care pot bloca UPS-ul ==");
        var running = RunningProcesses().Where(p => p.Pid != Environment.ProcessId && ConflictingProcesses.Contains(p.Name)).ToList();
        foreach (var p in running) W($"!!! rulează {p.Name} (pid {p.Pid})");
        foreach (var unit in new[] { "nut-server", "nut-monitor", "nut-driver.target", "nut-driver-enumerator", "nut-driver@*", "apcupsd" })
        {
            var state = Run("systemctl", "is-active", unit).Trim();
            if (state is "active" or "activating") W($"!!! serviciul {unit} este activ");
        }
        if (File.Exists("/etc/nut/ups.conf"))
        {
            W("Configurație NUT găsită (/etc/nut/ups.conf):");
            foreach (var line in File.ReadAllLines("/etc/nut/ups.conf").Where(l => l.TrimStart().Length > 0 && !l.TrimStart().StartsWith('#')))
                W("    " + line.Trim());
        }
        if (running.Count > 0)
            W("Recomandare: opriți NUT înainte de UPS Monitor: sudo systemctl disable --now nut-server nut-monitor nut-driver.target");
        else W("niciun program concurent găsit");
        W();

        // 4. UPS Monitor service
        W("== 4. Serviciul UPS Monitor ==");
        var serviceRunning = await ServiceCommands.IsServiceRunningAsync();
        W($"systemctl is-active upsmonitor: {Run("systemctl", "is-active", "upsmonitor").Trim()}");
        W($"socket {AppPaths.LinuxSocketPath}: {(serviceRunning ? "răspunde" : "nu răspunde")}");
        W();

        // 5. Read-only queries to each candidate
        W("== 5. Interogări de citire ==");
        if (serviceRunning)
        {
            W("Serviciul rulează: UPS-urile nu sunt interogate direct (ar deranja serviciul). Starea din serviciu:");
            var status = new StringWriter();
            var old = Console.Out;
            Console.SetOut(status);
            try { await ServiceCommands.StatusAsync(false); } finally { Console.SetOut(old); }
            W(status.ToString());
        }
        else if (noProbe) W("omise (--fara-ups)");
        else
        {
            var drivers = DriverRegistry.CreateDefault();
            foreach (var d in devices.Where(AutoDetector.IsCandidate))
            {
                W($"{d.Path} {d.VidPid} \"{d.Product}\":");
                var r = await new AutoDetector(drivers).DetectAsync(d, CancellationToken.None);
                foreach (var a in r.Attempts) W($"    încercare: {a}");
                W(r.Profile is null ? "    REZULTAT: nu răspunde la niciun protocol cunoscut"
                    : $"    REZULTAT: {r.Profile.DisplayName}, protocol {r.Profile.Driver}" +
                      (r.Reading is { } x ? $", rețea {x.InputVoltage} V, ieșire {x.OutputVoltage} V, baterie {x.BatteryVoltage} V, {(x.OnBattery ? "PE BATERIE" : "în priză")}" : ""));
                var path = DiagnosticReport.Save(DiagnosticReport.Collect(d, r.Attempts), outDir);
                if (path is not null) W($"    raport: {Path.GetFileName(path)}");
            }
            if (!devices.Any(AutoDetector.IsCandidate)) W("niciun candidat UPS");
        }
        W();

        // 6. Kernel messages about USB/HID (last ones)
        W("== 6. Mesaje kernel (USB/HID) ==");
        var dmesg = Run("dmesg");
        foreach (var line in dmesg.Split('\n').Where(l => l.Contains("usb", StringComparison.OrdinalIgnoreCase) || l.Contains("hid", StringComparison.OrdinalIgnoreCase)).TakeLast(40))
            W(line);
        if (dmesg.Length == 0) W("(indisponibile – rulați cu sudo)");

        await File.WriteAllTextAsync(Path.Combine(outDir, "diagnostic.txt"), sb.ToString(), new UTF8Encoding(false));
        var archive = outDir + ".tar.gz";
        await using (var fs = File.Create(archive))
        await using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
            await TarFile.CreateFromDirectoryAsync(outDir, gz, includeBaseDirectory: true);
        Console.WriteLine();
        Console.WriteLine($"Gata. Trimiteți acest fișier către TED Electric: {archive}");
        return 0;
    }

    private static bool IsUpsText(string? s) =>
        s is not null && (s.Contains("UPS", StringComparison.OrdinalIgnoreCase) || s.Contains("MEC0003", StringComparison.OrdinalIgnoreCase));

    private static string OsName()
    {
        var text = Read("/etc/os-release") ?? "";
        var line = text.Split('\n').FirstOrDefault(l => l.StartsWith("PRETTY_NAME="));
        return line?["PRETTY_NAME=".Length..].Trim('"') ?? System.Runtime.InteropServices.RuntimeInformation.OSDescription;
    }

    private static string Permissions(string path)
    {
        try
        {
            var mode = File.GetUnixFileMode(path);
            var bits = Convert.ToString((int)mode, 8).PadLeft(4, '0');
            return bits + (LinuxAccess.CanReadWrite(path) ? " (acces citire/scriere: DA)" : " (acces citire/scriere: NU)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "?"; }
    }

    internal static IEnumerable<(int Pid, string Name)> RunningProcesses()
    {
        if (!Directory.Exists("/proc")) yield break;
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir), out var pid)) continue;
            var comm = Read(Path.Combine(dir, "comm"));
            if (comm is not null) yield return (pid, comm);
        }
    }

    private static string? Read(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string Run(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return output;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return ""; }
    }
}
