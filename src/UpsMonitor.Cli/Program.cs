using System.Globalization;
using System.Text;
using UpsMonitor.Core;
using UpsMonitor.Core.Detection;
using UpsMonitor.Core.Drivers;
using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;

// upsmon scan            – lists HID devices and classifies them (sends nothing to any device)
// upsmon scan --probe    – also reads rating + status from UPS devices (read-only queries)
// upsmon scan --all      – also lists devices that are not UPS
// upsmon detect          – runs automatic identification on every UPS candidate (read-only)
// upsmon report [dir]    – saves a diagnostic report (JSON) for every UPS candidate
Console.OutputEncoding = Encoding.UTF8;
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;

static string V(double? v, string fmt, string unit) => v is { } x ? x.ToString(fmt, CultureInfo.InvariantCulture) + " " + unit : "indisponibil";

static void PrintReading(UpsReading x)
{
    if (x.IsAllZero)
    {
        Console.WriteLine("    stare: UPS-UL NU TRIMITE DATE – interfața USB răspunde, dar primește doar zerouri (UPS oprit sau legătură internă întreruptă)");
        return;
    }
    Console.WriteLine($"    rețea {(x.InputVoltageReliable ? V(x.InputVoltage, "0.0", "V") : "indisponibil (câmp corupt)")}, ieșire {V(x.OutputVoltage, "0.0", "V")}, " +
                      $"sarcină {V(x.LoadPercent, "0", "%")}, {V(x.Frequency, "0.0", "Hz")}, baterie {V(x.BatteryVoltage, "0.00", "V")}" +
                      (x.BatteryCellVoltage is { } cell ? $" (din {cell:0.00} V/celulă × {x.BatteryCells})" : "") +
                      $", temp {V(x.Temperature, "0.0", "°C")}");
    var alarms = x.Alarms();
    Console.WriteLine($"    stare: {(x.OnBattery ? "PE BATERIE" : "în priză")}; alarme: {(alarms.Count == 0 ? "niciuna" : string.Join(", ", alarms))}; brut={x.StatusBits}" +
                      (x.BatteryChargePercent is { } c ? $"; încărcare raportată {c:0}%" : "; încărcare: indisponibilă") +
                      (x.RuntimeSeconds is { } rt ? $"; autonomie {rt / 60} min" : "; autonomie: indisponibilă"));
}

var command = args.FirstOrDefault()?.ToLowerInvariant();
var drivers = DriverRegistry.CreateDefault();

if (command is "detect")
{
    // Runs automatic identification on every UPS candidate, ignoring the catalog (read-only queries).
    var detector = new AutoDetector(drivers);
    var candidates = HidEnumerator.Enumerate().Where(AutoDetector.IsCandidate).ToList();
    Console.WriteLine($"Candidați UPS: {candidates.Count}");
    foreach (var d in candidates)
    {
        Console.WriteLine($"\nUSB {d.VidPid} \"{d.Product}\" serie \"{d.SerialNumber}\" (page 0x{d.UsagePage:X4})");
        var r = await detector.DetectAsync(d, CancellationToken.None);
        foreach (var a in r.Attempts) Console.WriteLine($"  încercare: {a}");
        if (r.Profile is null) { Console.WriteLine("  ! neidentificat – rulează „upsmon report” pentru raportul de diagnostic"); continue; }
        Console.WriteLine($"  → {r.Profile.DisplayName} | driver {r.Profile.Driver} | baterie {r.Profile.Battery.NominalVoltage:0} V");
        Console.WriteLine($"    {r.Profile.Notes}");
        if (r.Reading is { } x) PrintReading(x);
    }
    return 0;
}

if (command is "report")
{
    var dir = args.Length > 1 ? args[1] : Path.Combine(Environment.CurrentDirectory, "ups-diagnostic");
    var detector = new AutoDetector(drivers);
    var candidates = HidEnumerator.Enumerate().Where(AutoDetector.IsCandidate).ToList();
    Console.WriteLine($"Candidați UPS: {candidates.Count}. Rapoartele se salvează în {dir}");
    foreach (var d in candidates)
    {
        var r = await detector.DetectAsync(d, CancellationToken.None);
        var path = DiagnosticReport.Save(DiagnosticReport.Collect(d, r.Attempts), dir);
        Console.WriteLine($"  {d.VidPid} \"{d.Product}\": {(r.Profile is null ? "nerecunoscut" : "protocol " + r.Profile.Driver)} → {path ?? "eroare la salvare"}");
    }
    return 0;
}

if (command is "watch")
{
    // Polls every recognised UPS with its driver for N seconds (read-only), printing each reading.
    var seconds = args.Length > 1 && int.TryParse(args[1], out var s) ? s : 60;
    var store = ProfileStore.Load(AppPaths.ModelsOverrideFile(AppPaths.UserDataDir), AppPaths.LearnedModelsFile(AppPaths.UserDataDir));
    var targets = new DeviceScanner(store, drivers).Scan().Where(r => r.Profile is not null).ToList();
    if (targets.Count == 0) { Console.WriteLine("Niciun UPS recunoscut."); return 1; }
    var end = DateTimeOffset.Now.AddSeconds(seconds);
    foreach (var t in targets)
    {
        Console.WriteLine($"USB {t.Device.VidPid} \"{t.Device.Product}\" → profil {t.Profile!.Id}, driver {t.Profile.Driver}");
        await using var drv = drivers.Find(t.Profile.Driver)!.Create(t.Device, t.Profile);
        await drv.ConnectAsync(CancellationToken.None);
        var f = await drv.ReadRatingAsync(CancellationToken.None);
        Console.WriteLine(f is { } rr ? $"  nominal: {rr.Voltage:0} V, {rr.Current:0.#} A, baterie {rr.BatteryVoltage:0.##} V, {rr.Frequency:0} Hz" : "  nominal: indisponibil");
        string? last = null; int n = 0, fresh = 0;
        while (DateTimeOffset.Now < end)
        {
            var x = await drv.ReadStatusAsync(CancellationToken.None);
            n++;
            var key = x is null ? null : $"{x.InputVoltage} {x.OutputVoltage} {x.Frequency} {x.BatteryVoltage} {x.Temperature} {x.StatusBits}";
            if (key is not null && key != last) fresh++;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {(x is null ? "fără date: " + drv.LastProblem : key != last ? "nou" : "același")}");
            if (x is not null) PrintReading(x);
            if (key is not null) last = key;
            await Task.Delay(t.Profile.PollIntervalMs);
        }
        Console.WriteLine($"  {n} citiri, {fresh} cu valori noi");
    }
    return 0;
}

if (command is not "scan")
{
    Console.WriteLine("Utilizare:");
    Console.WriteLine("  upsmon scan            detectează UPS-urile conectate (nu trimite nimic)");
    Console.WriteLine("  upsmon scan --probe    citește și valorile (doar interogări de citire)");
    Console.WriteLine("  upsmon scan --all      arată și dispozitivele care nu sunt UPS");
    Console.WriteLine("  upsmon detect          identificare automată pe fiecare candidat UPS (doar citire)");
    Console.WriteLine("  upsmon report [dir]    salvează raport de diagnostic JSON pentru fiecare candidat UPS");
    return 1;
}

var probe = args.Contains("--probe", StringComparer.OrdinalIgnoreCase);
var all = args.Contains("--all", StringComparer.OrdinalIgnoreCase);

var dataDir = File.Exists(AppPaths.ModelsOverrideFile(AppPaths.ServiceDataDir)) || File.Exists(AppPaths.LearnedModelsFile(AppPaths.ServiceDataDir))
    ? AppPaths.ServiceDataDir
    : AppPaths.UserDataDir;
var profiles = ProfileStore.Load(AppPaths.ModelsOverrideFile(dataDir), AppPaths.LearnedModelsFile(dataDir));
var scanner = new DeviceScanner(profiles, drivers);
var results = scanner.Scan();

var shown = results.Where(r => all || r.Kind != DetectionKind.Other).ToList();
Console.WriteLine($"Dispozitive HID: {results.Count}, afișate: {shown.Count}  (catalog: {profiles.Models.Count} modele, din {dataDir})");
Console.WriteLine();

foreach (var r in shown)
{
    var d = r.Device;
    var kind = r.Kind switch
    {
        DetectionKind.KnownModel => "MODEL CUNOSCUT",
        DetectionKind.GenericHidPowerDevice => "HID POWER DEVICE",
        DetectionKind.ProbableUps => "PROBABIL UPS (fără profil)",
        _ => "alt dispozitiv",
    };
    Console.WriteLine($"[{kind}] USB {d.VidPid}  produs=\"{d.Product}\"  producător=\"{d.Manufacturer}\"  serie=\"{d.SerialNumber}\"");
    Console.WriteLine($"    usage page 0x{d.UsagePage:X4}, usage 0x{d.Usage:X4}, rapoarte in/out/feature = {d.InputReportLength}/{d.OutputReportLength}/{d.FeatureReportLength}");
    Console.WriteLine($"    ID Windows: {d.InstanceId}");
    if (r.Profile is not null) Console.WriteLine($"    profil: {r.Profile.Id} → driver {r.Profile.Driver}");
    if (!string.IsNullOrEmpty(r.Note)) Console.WriteLine($"    {r.Note}");

    if (probe && r.Profile is null && AutoDetector.IsCandidate(r.Device))
    {
        var auto = await new AutoDetector(drivers).DetectAsync(r.Device, CancellationToken.None);
        foreach (var a in auto.Attempts) Console.WriteLine($"    încercare: {a}");
        Console.WriteLine(auto.Profile is null
            ? "    ! nu răspunde la niciun protocol cunoscut – rulează „upsmon report”"
            : $"    → detectat automat: {auto.Profile.DisplayName}, driver {auto.Profile.Driver}, baterie {auto.Profile.Battery.NominalVoltage:0} V");
        if (auto.Reading is { } ar) PrintReading(ar);
    }

    if (probe && r.Profile is not null)
    {
        var p = await scanner.ProbeAsync(r, CancellationToken.None, UpsMonitor.Core.Engine.MonitorSettings.LoadOrCreate(AppPaths.SettingsFile(dataDir)));
        if (p.DisplayName is not null) Console.WriteLine($"    identificat ca: {p.DisplayName}");
        if (p.Fingerprint is not null) Console.WriteLine($"    amprentă placă: {p.Fingerprint}");
        Console.WriteLine(p.Rating is { } f
            ? $"    nominal: {f.Voltage:0} V, {f.Current:0.#} A, baterie {f.BatteryVoltage:0.##} V, {f.Frequency:0} Hz" +
              (r.Profile.RatingIsGeneric ? "  (raportate de placă – generice, nu identifică modelul)" : "")
            : "    nominal: indisponibil");
        if (p.Reading is { } x) PrintReading(x);
        if (p.Error is not null) Console.WriteLine($"    ! {p.Error}");
    }
    Console.WriteLine();
}

if (shown.Count == 0) Console.WriteLine("Niciun UPS detectat. Verifică cablul USB sau rulează cu --all.");
return 0;
