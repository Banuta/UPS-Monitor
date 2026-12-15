using System.Globalization;
using UpsMonitor.Core.Engine;
using UpsMonitor.Core.Model;

namespace UpsMonitor.Cli;

/// <summary>Text output shared by the commands (Romanian, like the rest of the application).</summary>
internal static class Output
{
    public static string V(double? v, string fmt, string unit) =>
        v is { } x ? x.ToString(fmt, CultureInfo.InvariantCulture) + " " + unit : "indisponibil";

    public static void PrintReading(UpsReading x)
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

    public static string Power(PowerState p) => p switch
    {
        PowerState.Online => "ÎN PRIZĂ (rețea)",
        PowerState.OnBattery => "PE BATERIE",
        PowerState.BatteryLow => "BATERIE DESCĂRCATĂ",
        PowerState.UpsFault => "DEFECT UPS",
        PowerState.UpsOff => "UPS OPRIT (interfața USB trimite doar zerouri)",
        _ => "necunoscută",
    };

    public static string Connection(ConnectionState c) => c switch
    {
        ConnectionState.Connected => "conectat",
        ConnectionState.Connecting => "se conectează",
        ConnectionState.NoResponse => "NU RĂSPUNDE",
        _ => "se caută",
    };

    public static string CommandName(UpsCommand c) => c switch
    {
        UpsCommand.BeeperToggle => "beeper (avertizor pornit/oprit)",
        UpsCommand.BatteryTest10s => "test (test baterie 10 s)",
        UpsCommand.BatteryMaintenance => "intretinere (descărcare de întreținere a bateriei)",
        UpsCommand.CancelTask => "anulare (oprește testul / întreținerea)",
        _ => c.ToString(),
    };

    public static void PrintSnapshot(MonitorSnapshot s)
    {
        Console.WriteLine($"UPS Monitor – {s.Time:dd.MM.yyyy HH:mm:ss}  ({s.Ups.Count} UPS{(s.HotplugActive ? ", detectare USB instantă activă" : "")})");
        if (s.Shutdown.Pending)
            Console.WriteLine($"!!! OPRIREA PC-ULUI PROGRAMATĂ la {s.Shutdown.Deadline:HH:mm:ss}: {s.Shutdown.Reason}{(s.Shutdown.DryRun ? " (mod test – nu se oprește)" : "")}" +
                              "\n    Anulare: upsmonitor cancel-shutdown");
        else if (s.Shutdown.CancelledByUser)
            Console.WriteLine("Oprirea PC-ului a fost anulată de utilizator (până la revenirea curentului).");

        var n = 0;
        foreach (var u in s.Ups)
        {
            n++;
            Console.WriteLine();
            Console.WriteLine($"[{n}] {u.DisplayName}");
            Console.WriteLine($"    id {u.Id} | USB {u.VidPid} | {Connection(u.Connection)} | {u.RecognitionNote}");
            Console.WriteLine($"    alimentare: {Power(u.Power)}" +
                              (u.OnBatterySince is { } since ? $" de la {since:HH:mm:ss}" : "") +
                              (u.Battery is { } b ? $" | baterie {b.Percent}%{(b.Measured ? "" : " (estimat din tensiune)")} {BatteryMode(b.Mode)}" : ""));
            if (u.Reading is { } r) PrintReading(r);
            if (u.Rating is { } f)
                Console.WriteLine($"    nominal: {f.Voltage:0} V, {f.Current:0.#} A, baterie {f.BatteryVoltage:0.##} V, {f.Frequency:0} Hz{(u.RatingIsGeneric ? " (generice)" : "")}");
            if (u.LastReadingTime is { } t) Console.WriteLine($"    ultima citire: {t:HH:mm:ss}");
            if (!string.IsNullOrEmpty(u.LastError)) Console.WriteLine($"    problemă: {u.LastError}");
            if (u.Commands.Count > 0) Console.WriteLine($"    comenzi: {string.Join(", ", u.Commands.Select(CommandName))}");
        }
        foreach (var d in s.UnknownDevices)
        {
            Console.WriteLine();
            Console.WriteLine($"[?] USB {d.VidPid} \"{d.Product}\" – {(d.Status == "identifying" ? "se identifică…" : "NERECUNOSCUT")}");
            foreach (var a in d.Attempts) Console.WriteLine($"    încercare: {a}");
            if (d.ReportPath is not null) Console.WriteLine($"    raport diagnostic: {d.ReportPath}");
        }
        if (s.Ups.Count == 0 && s.UnknownDevices.Count == 0)
            Console.WriteLine("\nNiciun UPS conectat. Verificați cablul USB; pentru detalii rulați: sudo upsmonitor diag");
    }

    private static string BatteryMode(BatteryMode m) => m switch
    {
        Core.Model.BatteryMode.Float => "(plină, întreținere)",
        Core.Model.BatteryMode.Charging => "(se încarcă)",
        Core.Model.BatteryMode.Discharging => "(se descarcă)",
        _ => "",
    };
}
