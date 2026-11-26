namespace UpsMonitor.Core.Model;

/// <summary>
/// One status reading from a UPS. Every measured value is nullable: null means the UPS/driver does not provide it
/// (shown as "indisponibilă"); values are never invented.
/// </summary>
public sealed record UpsReading
{
    public DateTimeOffset Time { get; init; } = DateTimeOffset.Now;
    public double? InputVoltage { get; init; }
    public double? InputFaultVoltage { get; init; }
    public double? OutputVoltage { get; init; }
    public int? LoadPercent { get; init; }
    public double? Frequency { get; init; }
    public double? BatteryVoltage { get; init; }
    public double? Temperature { get; init; }

    /// <summary>
    /// Set when the UPS reports the battery voltage per cell (e.g. 1.99 V): the value as sent by the UPS.
    /// <see cref="BatteryVoltage"/> then holds the whole-battery voltage computed as cell voltage × <see cref="BatteryCells"/>.
    /// </summary>
    public double? BatteryCellVoltage { get; init; }

    /// <summary>Number of lead-acid cells used for the per-cell conversion (nominal battery voltage / 2 V).</summary>
    public int? BatteryCells { get; init; }

    /// <summary>False when the UPS interface corrupted the input-voltage field (the value is then null).</summary>
    public bool InputVoltageReliable { get; init; } = true;

    /// <summary>Charge reported by the UPS itself (HID Power Device, Voltronic, SNMP…); null = not reported.</summary>
    public double? BatteryChargePercent { get; init; }

    /// <summary>Remaining runtime reported by the UPS; null = not reported.</summary>
    public int? RuntimeSeconds { get; init; }

    public bool BatteryNeedsReplacement { get; init; }
    public bool Overload { get; init; }

    public bool OnBattery { get; init; }
    public bool BatteryLow { get; init; }
    public bool AvrActive { get; init; }
    public bool UpsFault { get; init; }
    public bool LineInteractive { get; init; }
    public bool TestInProgress { get; init; }
    public bool ShutdownActive { get; init; }
    public bool BeeperOn { get; init; }

    /// <summary>Raw status as sent by the UPS (Megatec b7..b0, or a HID flag summary).</summary>
    public string StatusBits { get; init; } = "";

    /// <summary>True when the UPS answers but reports nothing but zeros (switched off, only the USB chip is powered).</summary>
    public bool IsAllZero =>
        (InputVoltage ?? 0) == 0 && (OutputVoltage ?? 0) == 0 && (BatteryVoltage ?? 0) == 0 && (Frequency ?? 0) == 0
        && BatteryChargePercent is null && StatusBits.Trim('0').Length == 0;

    /// <summary>
    /// Operating mode from the Megatec status bits. Bit 5 means "bypass" on an on-line UPS (bit 3 = 0) and
    /// "boost/buck (AVR) active" on a line-interactive one (bit 3 = 1).
    /// </summary>
    public UpsWorkMode WorkMode =>
        IsAllZero ? UpsWorkMode.Off
        : UpsFault ? UpsWorkMode.Fault
        : TestInProgress ? UpsWorkMode.Test
        : OnBattery ? UpsWorkMode.Battery
        : AvrActive && !LineInteractive ? UpsWorkMode.Bypass
        : AvrActive ? UpsWorkMode.Avr
        : UpsWorkMode.Mains;

    /// <summary>Active alarms, in Romanian, for display and logs.</summary>
    public IReadOnlyList<string> Alarms()
    {
        var list = new List<string>();
        if (UpsFault) list.Add("defect UPS");
        if (WorkMode == UpsWorkMode.Bypass) list.Add("UPS pe ocolire (bypass) – consumatorii nu sunt protejați de invertor");
        if (OnBattery) list.Add("rețea căzută – pe baterie");
        if (BatteryLow) list.Add("baterie descărcată");
        if (Overload) list.Add("suprasarcină");
        if (BatteryNeedsReplacement) list.Add("baterie de înlocuit");
        if (ShutdownActive) list.Add("oprire UPS programată");
        if (TestInProgress) list.Add("test baterie în desfășurare");
        return list;
    }
}

/// <summary>How the UPS is supplying the load right now.</summary>
public enum UpsWorkMode
{
    /// <summary>Mains → rectifier → inverter (on-line) or mains directly (line-interactive): normal.</summary>
    Mains,
    /// <summary>Load supplied from the battery through the inverter.</summary>
    Battery,
    /// <summary>On-line UPS passing mains straight to the load, inverter bypassed (no conditioning).</summary>
    Bypass,
    /// <summary>Line-interactive UPS correcting the mains voltage (boost/buck).</summary>
    Avr,
    /// <summary>Battery test running.</summary>
    Test,
    Fault,
    Off,
}

/// <summary>Nominal values of a UPS (Megatec F or HID config values). 0 = not reported.</summary>
public sealed record UpsRating(double Voltage, double Current, double BatteryVoltage, double Frequency);

public enum BatteryMode
{
    Unknown,
    /// <summary>On mains, charger in float: battery full.</summary>
    Float,
    /// <summary>On mains, charging.</summary>
    Charging,
    /// <summary>On battery, under load.</summary>
    Discharging,
}

/// <param name="Measured">True when the percent comes from the UPS itself, false when estimated from voltage.</param>
public sealed record BatteryEstimate(int Percent, BatteryMode Mode, bool Measured = false);

public enum PowerState
{
    Unknown,
    Online,
    OnBattery,
    BatteryLow,
    UpsFault,
    /// <summary>The USB interface answers but the UPS itself reports all zeros (switched off / battery exhausted).</summary>
    UpsOff,
}

public enum ConnectionState
{
    Searching,
    Connecting,
    Connected,
    NoResponse,
    Disconnected,
}

public enum Recognition
{
    /// <summary>Model in the built-in or company catalog, matched by its USB identity.</summary>
    Recognized,
    /// <summary>Protocol works, but the model is not confirmed (generic profile or profile learned automatically).</summary>
    Partial,
}

/// <summary>Everything known about one UPS at a given moment (sent to the UI).</summary>
public sealed record UpsState
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public string ProfileId { get; init; } = "";
    public string DriverId { get; init; } = "";
    public string VidPid { get; init; } = "";
    public string? Product { get; init; }
    public string? Manufacturer { get; init; }
    public string? SerialNumber { get; init; }
    public Recognition Recognition { get; init; }
    public string RecognitionNote { get; init; } = "";
    public ConnectionState Connection { get; init; }
    public PowerState Power { get; init; }
    public UpsReading? Reading { get; init; }
    public UpsRating? Rating { get; init; }
    public BatteryEstimate? Battery { get; init; }
    public DateTimeOffset? LastReadingTime { get; init; }
    public DateTimeOffset StateSince { get; init; } = DateTimeOffset.Now;
    /// <summary>Start of the current on-battery period (null while on mains).</summary>
    public DateTimeOffset? OnBatterySince { get; init; }
    public bool LoadMeasured { get; init; } = true;
    public bool TemperatureMeasured { get; init; } = true;
    /// <summary>The nominal current/VA from this board does not match the model's real power.</summary>
    public bool RatingIsGeneric { get; init; }
    /// <summary>Firmware version reported by the board ("I"), e.g. "V3.65".</summary>
    public string? Firmware { get; init; }
    /// <summary>Board fingerprint (VID:PID, firmware, nominal values, serial) used to match per-UPS settings.</summary>
    public string? Fingerprint { get; init; }
    /// <summary>How the per-UPS settings were matched (or why not).</summary>
    public string? SettingsMatch { get; init; }
    /// <summary>Nominal battery voltage used for the calculations, and where it came from.</summary>
    public double? BatteryNominalVoltage { get; init; }
    public string? BatteryNominalSource { get; init; }
    /// <summary>Last communication error, if any (for diagnostics).</summary>
    public string? LastError { get; init; }
    /// <summary>Commands this UPS's driver can send (verified on the hardware); empty = read-only.</summary>
    public IReadOnlyList<UpsCommand> Commands { get; init; } = [];
}

/// <summary>
/// Commands that change the UPS state. Sent only on an explicit user action, after a confirmation dialog.
/// Only commands whose USB form was captured from the vendor software AND observed working on the UPS are offered.
/// </summary>
public enum UpsCommand
{
    /// <summary>Turns the UPS beeper on/off (toggle).</summary>
    BeeperToggle,
    /// <summary>10-second battery test: the UPS runs on battery for ~10 s, then returns to mains.</summary>
    BatteryTest10s,
    /// <summary>Cancels a running battery test / pending task.</summary>
    CancelTask,
    /// <summary>Battery maintenance (long discharge on battery until cancelled or the battery is low).</summary>
    BatteryMaintenance,
}

/// <summary>Outcome of a command: whether it was delivered and the interface's reply.</summary>
public sealed record UpsCommandResult(bool Sent, string Message);

/// <summary>A device that may be a UPS but is not (yet) supported, shown so the user knows it was seen.</summary>
public sealed record UnknownDevice
{
    public required string Path { get; init; }
    public required string VidPid { get; init; }
    public string? Product { get; init; }
    public string? Manufacturer { get; init; }
    public string? SerialNumber { get; init; }
    public ushort UsagePage { get; init; }
    public string InstanceId { get; init; } = "";
    /// <summary>"identifying" while auto-detection runs, "unrecognized" when no protocol answered.</summary>
    public string Status { get; init; } = "identifying";
    public IReadOnlyList<string> Attempts { get; init; } = [];
    /// <summary>Diagnostic report saved for adding support later (JSON file).</summary>
    public string? ReportPath { get; init; }
    public DateTimeOffset Since { get; init; } = DateTimeOffset.Now;
}
