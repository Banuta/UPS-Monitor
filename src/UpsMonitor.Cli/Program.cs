using System.Globalization;
using System.Text;
using UpsMonitor.Core;
using UpsMonitor.Core.Detection;
using UpsMonitor.Core.Drivers;
using UpsMonitor.Core.Profiles;

// upsmon scan          – lists HID devices and classifies them (sends nothing to any device)
// upsmon scan --probe  – also reads rating + status from UPS devices that have a profile (read-only queries)
// upsmon scan --all    – also lists devices that are not UPS
Console.OutputEncoding = Encoding.UTF8;
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;

var command = args.FirstOrDefault()?.ToLowerInvariant();
if (command is "detect")
{
    // Runs automatic identification on every UPS candidate, ignoring the catalog (read-only queries).
    var detector = new AutoDetector(DriverRegistry.CreateDefault());
    var candidates = UpsMonitor.Core.Hid.HidEnumerator.Enumerate().Where(AutoDetector.IsCandidate).ToList();
    Console.WriteLine($"Candidați UPS: {candidates.Count}");
    foreach (var d in candidates)
    {
        Console.WriteLine($"\nUSB {d.VidPid} \"{d.Product}\" (page 0x{d.UsagePage:X4})");
        var r = await detector.DetectAsync(d, CancellationToken.None);
        foreach (var a in r.Attempts) Console.WriteLine($"  încercare: {a}");
        if (r.Profile is null) { Console.WriteLine("  ! neidentificat"); continue; }
        Console.WriteLine($"  → {r.Profile.DisplayName} | driver {r.Profile.Driver} | baterie {r.Profile.Battery.NominalVoltage:0} V");
        Console.WriteLine($"    {r.Profile.Notes}");
        if (r.Reading is { } x)
            Console.WriteLine($"    Q1: ieșire {x.OutputVoltage:0.0} V, baterie {x.BatteryVoltage:0.00} V, biți {x.StatusBits}");
    }
    return 0;
}
if (command is not "scan")
{
    Console.WriteLine("Utilizare:");
    Console.WriteLine("  upsmon scan            detectează UPS-urile conectate (nu trimite nimic)");
    Console.WriteLine("  upsmon scan --probe    citește și valorile (doar interogări de citire)");
    Console.WriteLine("  upsmon scan --all      arată și dispozitivele care nu sunt UPS");
    return 1;
}

var probe = args.Contains("--probe", StringComparer.OrdinalIgnoreCase);
var all = args.Contains("--all", StringComparer.OrdinalIgnoreCase);

var dataDir = File.Exists(AppPaths.ModelsOverrideFile(AppPaths.ServiceDataDir)) || File.Exists(AppPaths.LearnedModelsFile(AppPaths.ServiceDataDir))
    ? AppPaths.ServiceDataDir
    : AppPaths.UserDataDir;
var profiles = ProfileStore.Load(AppPaths.ModelsOverrideFile(dataDir), AppPaths.LearnedModelsFile(dataDir));
var scanner = new DeviceScanner(profiles, DriverRegistry.CreateDefault());
var results = scanner.Scan();

var shown = results.Where(r => all || r.Kind != DetectionKind.Other).ToList();
Console.WriteLine($"Dispozitive HID: {results.Count}, afișate: {shown.Count}  (catalog: {profiles.Models.Count} modele)");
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
    Console.WriteLine($"[{kind}] USB {d.VidPid}  produs=\"{d.Product}\"  producător=\"{d.Manufacturer}\"");
    Console.WriteLine($"    usage page 0x{d.UsagePage:X4}, usage 0x{d.Usage:X4}, rapoarte in/out = {d.InputReportLength}/{d.OutputReportLength}");
    if (r.Profile is not null) Console.WriteLine($"    profil: {r.Profile.Id} → driver {r.Profile.Driver}");
    if (!string.IsNullOrEmpty(r.Note)) Console.WriteLine($"    {r.Note}");

    if (probe && r.Profile is null && AutoDetector.IsCandidate(r.Device))
    {
        var auto = await new AutoDetector(DriverRegistry.CreateDefault()).DetectAsync(r.Device, CancellationToken.None);
        foreach (var a in auto.Attempts) Console.WriteLine($"    încercare: {a}");
        Console.WriteLine(auto.Profile is null
            ? "    ! nu răspunde la niciun protocol cunoscut"
            : $"    → detectat automat: {auto.Profile.DisplayName}, driver {auto.Profile.Driver}, baterie {auto.Profile.Battery.NominalVoltage:0} V");
    }

    if (probe && r.Profile is not null)
    {
        var p = await scanner.ProbeAsync(r, CancellationToken.None);
        if (p.Rating is { } f)
            Console.WriteLine($"    nominal: {f.Voltage:0} V, {f.Current:0} A, baterie {f.BatteryVoltage:0.##} V, {f.Frequency:0} Hz");
        if (p.Reading is { InputVoltage: 0, OutputVoltage: 0, BatteryVoltage: 0, Frequency: 0, BatteryChargePercent: null } z
            && z.StatusBits.Trim('0').Length == 0)
        {
            Console.WriteLine("    stare: UPS OPRIT – interfața USB răspunde, dar UPS-ul trimite doar zerouri");
        }
        else if (p.Reading is { } x)
        {
            Console.WriteLine($"    rețea {x.InputVoltage:0.0} V{(x.InputVoltageReliable ? "" : " (necitibil)")}, ieșire {x.OutputVoltage:0.0} V, " +
                              $"sarcină {x.LoadPercent}%, {x.Frequency:0.0} Hz, baterie {x.BatteryVoltage:0.00} V, temp {x.Temperature:0.0}");
            Console.WriteLine($"    stare: {(x.OnBattery ? "PE BATERIE" : "în priză")}{(x.BatteryLow ? ", BATERIE DESCĂRCATĂ" : "")}" +
                              $"{(x.UpsFault ? ", DEFECT" : "")}  biți={x.StatusBits}" +
                              (x.BatteryChargePercent is { } c ? $"  încărcare raportată {c:0}%" : "") +
                              (x.RuntimeSeconds is { } rt ? $"  autonomie {rt / 60} min" : ""));
        }
        if (p.Error is not null) Console.WriteLine($"    ! {p.Error}");
    }
    Console.WriteLine();
}

if (shown.Count == 0) Console.WriteLine("Niciun UPS detectat. Verifică cablul USB sau rulează cu --all.");
return 0;
