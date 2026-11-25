namespace UpsMonitor.Core.Model;

/// <summary>One status reading from a UPS (Megatec Q1 or equivalent).</summary>
public sealed record UpsReading
{
    public DateTimeOffset Time { get; init; } = DateTimeOffset.Now;
    public double InputVoltage { get; init; }
    public double InputFaultVoltage { get; init; }
    public double OutputVoltage { get; init; }
    public int LoadPercent { get; init; }
    public double Frequency { get; init; }
    public double BatteryVoltage { get; init; }
    public double Temperature { get; init; }

    /// <summary>False when the UPS interface corrupted the input-voltage field (value not trustworthy).</summary>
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

    /// <summary>Raw status bits as sent by the UPS (b7..b0).</summary>
    public string StatusBits { get; init; } = "";
}

/// <summary>Nominal values of a UPS (Megatec F).</summary>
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

/// <summary>Everything known about one UPS at a given moment (sent to the UI).</summary>
public sealed record UpsState
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public string ProfileId { get; init; } = "";
    public string DriverId { get; init; } = "";
    public string VidPid { get; init; } = "";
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
}
