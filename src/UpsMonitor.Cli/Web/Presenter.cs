using System.Globalization;
using UpsMonitor.Core.Engine;
using UpsMonitor.Core.Model;

namespace UpsMonitor.Cli.Web;

/// <summary>
/// Turns the engine state into what the window shows: same texts, colors and rules as the Windows window
/// (UpsMonitor.Tray: Ui.Describe, UpsView), so both platforms read the same.
/// </summary>
internal static class Presenter
{
    // The Linux build runs in invariant-globalization mode (no ICU needed): Romanian number style set by hand.
    private static readonly CultureInfo Ro = RomanianNumbers();

    private static CultureInfo RomanianNumbers()
    {
        var c = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        c.NumberFormat.NumberDecimalSeparator = ",";
        c.NumberFormat.NumberGroupSeparator = ".";
        return CultureInfo.ReadOnly(c);
    }
    private const string Unavailable = "indisponibil";

    public const string Green = "#1F9D55", Orange = "#D9480F", Red = "#C92A2A", Purple = "#862E9C", Gray = "#68727D", Amber = "#C28A00";

    public sealed record Tile(string Caption, string Value, string Unit, string Note, bool Dim, string Accent);
    public sealed record Command(string Id, string Title, string Text, string Button, bool Risky);
    public sealed record Detail(string Name, string Value);

    public sealed record UpsView(
        string Id, string Name, string Color, string Status, string Detail, string LastReading, string Since,
        int? BatteryPercent, string BatteryNote, string BatteryColor,
        string FlowMode, string FlowInput, string FlowOutput, string FlowBattery,
        bool HasData, IReadOnlyList<string> Alarms, string AlarmText,
        IReadOnlyList<Tile> Tiles, IReadOnlyList<Command> Commands, string? BeeperState,
        IReadOnlyList<Detail> Details,
        long? SampleTime, double? InputVoltage, double? OutputVoltage, double? ChargePercent, double? BatteryVoltage);

    public sealed record UnknownView(string VidPid, string Product, string Status, IReadOnlyList<string> Attempts, string? Report);
    public sealed record ShutdownView(bool Pending, string? Deadline, int? SecondsLeft, string? Reason, bool CancelledByUser, bool DryRun);
    public sealed record EventView(string Time, string Kind, string Color, string Message);

    public sealed record View(string Time, string Version, string Overall, string OverallColor, bool Hotplug,
        IReadOnlyList<UpsView> Ups, IReadOnlyList<UnknownView> Unknown, ShutdownView Shutdown, IReadOnlyList<EventView> Events);

    public static View Build(MonitorSnapshot s, IReadOnlyList<UpsEvent> events)
    {
        var now = DateTimeOffset.Now;
        var (overall, overallColor) = OverallOf(s);
        return new View(
            s.Time.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", Ro),
            typeof(Presenter).Assembly.GetName().Version?.ToString(3) ?? "",
            overall, overallColor, s.HotplugActive,
            s.Ups.Select(u => Ups(u, now)).ToList(),
            s.UnknownDevices.Select(d => new UnknownView(d.VidPid, d.Product ?? "", d.Status == "identifying" ? "se identifică…" : "nerecunoscut", d.Attempts, d.ReportPath)).ToList(),
            new ShutdownView(s.Shutdown.Pending, s.Shutdown.Deadline?.ToLocalTime().ToString("HH:mm:ss", Ro),
                s.Shutdown.Deadline is { } dl ? (int)Math.Max(0, Math.Ceiling((dl - now).TotalSeconds)) : null,
                s.Shutdown.Reason, s.Shutdown.CancelledByUser, s.Shutdown.DryRun),
            events.OrderByDescending(e => e.Time).Take(100).Select(e => new EventView(
                e.Time.ToLocalTime().ToString("dd.MM HH:mm:ss", Ro), e.Kind.ToString(), EventColor(e.Kind), e.Message)).ToList());
    }

    private static (string, string) OverallOf(MonitorSnapshot s)
    {
        if (s.Ups.Count == 0) return ("Niciun UPS conectat", Gray);
        if (s.Ups.Any(u => u.Power == PowerState.BatteryLow)) return ("Baterie descărcată", Red);
        if (s.Ups.Any(u => u.Power == PowerState.UpsFault)) return ("Defect UPS", Purple);
        if (s.Ups.Any(u => u.Power == PowerState.OnBattery)) return ("Pe baterie", Orange);
        if (s.Ups.Any(u => u.Connection != ConnectionState.Connected || u.Power == PowerState.Unknown)) return ("Fără date de la UPS", Gray);
        return ("În priză", Green);
    }

    private static string EventColor(UpsEventKind k) => k switch
    {
        UpsEventKind.PowerFailed or UpsEventKind.ShutdownScheduled => Orange,
        UpsEventKind.BatteryLow or UpsEventKind.ShutdownExecuted => Red,
        UpsEventKind.UpsFault => Purple,
        UpsEventKind.PowerRestored or UpsEventKind.Connected or UpsEventKind.ShutdownCancelled => Green,
        UpsEventKind.Disconnected or UpsEventKind.NoResponse => Gray,
        _ => "#0096D1",
    };

    public static (string Color, string Title, string Detail) Describe(UpsState u) => u.Connection switch
    {
        ConnectionState.Disconnected => (Gray, "UPS DECONECTAT", "Cablul USB al UPS-ului nu mai este detectat"),
        ConnectionState.Connecting when u.Reading is null => (Gray, "SE CONECTEAZĂ", "Pornesc comunicarea cu UPS-ul…"),
        ConnectionState.NoResponse => (Gray, "UPS NU TRIMITE DATE",
            (u.LastError is { Length: > 0 } why ? char.ToUpper(why[0]) + why[1..] + ". " : "") +
            (u.Reading is null ? "Nu există valori de afișat." : "Valorile afișate sunt ultimele primite.")),
        _ => u.Power switch
        {
            PowerState.Online => (Green, "ÎN PRIZĂ", "Alimentare normală de la rețea"),
            PowerState.OnBattery => (Orange, "PE BATERIE", "Curent picat – UPS-ul alimentează de pe acumulator"),
            PowerState.BatteryLow => (Red, "BATERIE DESCĂRCATĂ", "UPS-ul se va opri în curând – salvează lucrul"),
            PowerState.UpsFault => (Purple, "DEFECT UPS", "UPS-ul raportează o defecțiune"),
            PowerState.UpsOff => (Gray, "UPS-UL NU TRIMITE DATE", "Interfața USB răspunde, dar primește doar zerouri de la UPS: UPS oprit sau legătura internă cu placa UPS-ului întreruptă"),
            _ => (Gray, "AȘTEPT DATE", u.LastError is { Length: > 0 } e ? "Problemă: " + e : "Interoghez UPS-ul…"),
        },
    };

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{t.Minutes}m {t.Seconds:00}s" : $"{Math.Max(0, t.Seconds)}s";

    private static UpsView Ups(UpsState s, DateTimeOffset now)
    {
        var r = s.Reading;
        var hasData = r is not null && s.Power != PowerState.UpsOff;
        var (color, title, detail) = Describe(s);
        var mode = hasData ? r!.WorkMode : (UpsWorkMode?)null;
        if (mode == UpsWorkMode.Bypass && s.Connection == ConnectionState.Connected)
            (color, title, detail) = (Amber, "OCOLIRE (BYPASS)", "Consumatorii primesc direct rețeaua – invertorul UPS-ului este ocolit");

        string V(double? v, string fmt) => hasData && v is { } x ? x.ToString(fmt, Ro) : "–";
        string Pair(double? v, double? f) => hasData && v is { } x ? $"{x.ToString("0.0", Ro)} V" + (f is { } hz ? $" · {hz.ToString("0.0", Ro)} Hz" : "") : "–";

        int? pct = null; string battNote = Unavailable, battColor = Gray;
        if (hasData && s.Battery is { Mode: not BatteryMode.Unknown } b)
        {
            pct = b.Percent;
            battColor = b.Percent >= 50 ? Green : b.Percent >= 20 ? Orange : Red;
            battNote = (b.Measured ? "raportat de UPS" : "estimat din tensiune") + " · " + ModeText(b.Mode);
        }

        var alarms = hasData ? r!.Alarms() : [];
        var alarmText = !hasData ? "Alarme: indisponibile (nu există date de la UPS)"
            : alarms.Count == 0 ? "Nicio alarmă activă" : string.Join("   •   ", alarms);

        var tiles = new List<Tile>
        {
            new("Tensiune rețea", hasData && r!.InputVoltageReliable == false ? Unavailable : V(r?.InputVoltage, "0.0"), "V",
                hasData && r!.InputVoltageReliable == false ? "câmp corupt de interfața USB" : "intrare UPS", !hasData, "#0096D1"),
            new("Tensiune ieșire", V(r?.OutputVoltage, "0.0"), "V", "spre consumatori", !hasData, Green),
            new("Frecvență", V(r?.Frequency, "0.0"), "Hz", "rețea / ieșire", !hasData, "#363435"),
            new("Sarcină", !s.LoadMeasured && hasData ? Unavailable : hasData && r!.LoadPercent is { } load ? load.ToString(Ro) : "–",
                !s.LoadMeasured ? "" : "%", !s.LoadMeasured ? "valoare fixă la acest model" : "din puterea nominală", !hasData || !s.LoadMeasured, "#00AFF0"),
            new("Temperatură", !s.TemperatureMeasured && hasData ? Unavailable : V(r?.Temperature, "0"), !s.TemperatureMeasured ? "" : "°C",
                !s.TemperatureMeasured ? "valoare fixă la acest model" : "interior UPS", !hasData || !s.TemperatureMeasured, Orange),
            new("Tensiune acumulator", V(r?.BatteryVoltage, "0.0"), "V",
                hasData && r!.BatteryCellVoltage is { } cell && r.BatteryCells is { } cells ? $"{cell.ToString("0.00", Ro)} V pe celulă × {cells} celule" : "tot acumulatorul",
                !hasData, Green),
        };

        var commands = (s.Connection == ConnectionState.Connected ? s.Commands : []).Select(CommandInfo).ToList();
        string? beeper = hasData && r!.StatusBits.Length == 8 ? (r.BeeperOn ? "on" : "off") : null;

        return new UpsView(s.Id, s.DisplayName, color, title, detail,
            s.LastReadingTime is { } t ? $"Ultima citire {t.ToLocalTime():HH:mm:ss}" : "Fără citiri încă",
            $"În această stare de {Duration(now - s.StateSince)}",
            pct, battNote, battColor,
            mode?.ToString() ?? "None",
            hasData && r!.InputVoltageReliable == false ? "indisponibilă" : Pair(r?.InputVoltage, mode == UpsWorkMode.Battery ? null : r?.Frequency),
            Pair(r?.OutputVoltage, r?.Frequency) + (hasData && s.LoadMeasured && r!.LoadPercent is { } lp ? $" · sarcină {lp} %" : ""),
            hasData && r!.BatteryVoltage is { } bv ? $"{bv.ToString("0.0", Ro)} V" + (s.Battery is { } bb ? $" · {bb.Percent} %" : "") : "–",
            hasData, alarms, alarmText, tiles, commands, beeper, Details(s, hasData, mode, now),
            hasData && s.LastReadingTime is { } st ? st.ToUnixTimeMilliseconds() : null,
            hasData && r!.InputVoltageReliable ? r.InputVoltage : null,
            hasData ? r!.OutputVoltage : null,
            hasData ? s.Battery?.Percent : null,
            hasData ? r!.BatteryVoltage : null);
    }

    private static string ModeText(BatteryMode m) => m switch
    {
        BatteryMode.Float => "plin – întreținere",
        BatteryMode.Charging => "se încarcă",
        BatteryMode.Discharging => "se descarcă",
        _ => "",
    };

    private static string WorkModeText(UpsWorkMode? m) => m switch
    {
        UpsWorkMode.Mains => "Rețea (normal)",
        UpsWorkMode.Avr => "Rețea – stabilizator AVR activ",
        UpsWorkMode.Battery => "Baterie",
        UpsWorkMode.Test => "Test baterie",
        UpsWorkMode.Bypass => "Ocolire (bypass)",
        UpsWorkMode.Fault => "Defect",
        UpsWorkMode.Off => "UPS-ul nu trimite date",
        _ => Unavailable,
    };

    private static List<Detail> Details(UpsState s, bool hasData, UpsWorkMode? mode, DateTimeOffset now)
    {
        var r = s.Reading;
        var alarms = hasData ? r!.Alarms() : [];
        return
        [
            new("Regim de funcționare", WorkModeText(mode) + (hasData && r!.StatusBits.Length > 0 ? $"   (biți de stare {r.StatusBits})" : "")),
            new("Alarme active", !hasData ? Unavailable : alarms.Count == 0 ? "niciuna" : string.Join(", ", alarms)),
            new("Baterie nominală", s.BatteryNominalVoltage is { } bn ? $"{bn.ToString("0.##", Ro)} V ({s.BatteryNominalSource})" : Unavailable),
            new("Celule acumulator", s.BatteryNominalVoltage is { } nv && nv >= 2
                ? $"{(int)Math.Round(nv / 2)} celule = {(int)Math.Round(nv / 12)} × baterie de 12 V (calculat din tensiunea nominală; UPS-ul nu trimite numărul de celule)"
                : Unavailable),
            new("Tensiune acumulator", hasData && r!.BatteryVoltage is { } bv
                ? $"{bv.ToString("0.00", Ro)} V" + (r.BatteryCellVoltage is { } cell && r.BatteryCells is { } cells ? $" (UPS-ul raportează {cell.ToString("0.00", Ro)} V pe celulă × {cells})" : "")
                : Unavailable),
            new("Valori nominale raportate", s.Rating is { } f
                ? $"{f.Voltage:0} V · {f.Current:0.#} A · baterie {f.BatteryVoltage:0.##} V · {f.Frequency:0} Hz" + (s.RatingIsGeneric ? " (curentul nu identifică modelul)" : "")
                : Unavailable),
            new("Producător / model", string.Join(" · ", new[] { s.Manufacturer, s.Product }.Where(x => !string.IsNullOrWhiteSpace(x))) is { Length: > 0 } pm ? pm : Unavailable),
            new("Număr de serie", string.IsNullOrWhiteSpace(s.SerialNumber) ? Unavailable : s.SerialNumber!),
            new("Firmware placă", s.Firmware ?? Unavailable),
            new("Amprentă placă", s.Fingerprint ?? "se citește…"),
            new("Setări per UPS", s.SettingsMatch ?? "–"),
            new("Recunoaștere", s.RecognitionNote),
            new("Dispozitiv", $"USB {s.VidPid} · driver {s.DriverId} · profil {s.ProfileId}"),
            new("În starea actuală de", Duration(now - s.StateSince)),
            new("Ultima citire", s.LastReadingTime is { } t ? t.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", Ro) : "–"),
            new("Ultima eroare", s.LastError ?? "–"),
        ];
    }

    public static Command CommandInfo(UpsCommand c) => c switch
    {
        UpsCommand.BeeperToggle => new(c.ToString(), "Avertizor sonor",
            "Bipurile pe care le face UPS-ul (de exemplu când trece pe baterie). Comanda le comută: dacă sunt pornite le oprește, dacă sunt oprite le pornește.",
            "Comută avertizorul", false),
        UpsCommand.BatteryTest10s => new(c.ToString(), "Test baterie 10 secunde",
            "UPS-ul trece pe baterie aproximativ 10 secunde, apoi revine automat pe rețea. Dacă bateria e slabă, aparatele legate se pot opri.",
            "Pornește testul", true),
        UpsCommand.BatteryMaintenance => new(c.ToString(), "Întreținere baterie",
            "UPS-ul trece pe baterie și o descarcă până când apeși „Anulează” sau până când bateria scade. Durează mult.",
            "Pornește întreținerea", true),
        UpsCommand.CancelTask => new(c.ToString(), "Anulează testul / întreținerea", "Oprește testul de baterie sau întreținerea în curs.", "Anulează", false),
        _ => new(c.ToString(), c.ToString(), "", "Trimite", false),
    };
}
