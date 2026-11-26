using System.Text.Json;
using System.Text.Json.Serialization;

namespace UpsMonitor.Core.Profiles;

/// <summary>USB identity a profile applies to.</summary>
public sealed record UsbMatch
{
    /// <summary>Hex, e.g. "0665".</summary>
    public string Vid { get; init; } = "";
    /// <summary>Hex, e.g. "5161".</summary>
    public string Pid { get; init; } = "";
    /// <summary>Optional USB product string (case-insensitive), e.g. "MEC0003", for chips that share a VID:PID.</summary>
    public string? Product { get; init; }

    public bool Matches(ushort vid, ushort pid) =>
        Convert.ToUInt16(Vid, 16) == vid && Convert.ToUInt16(Pid, 16) == pid;

    public bool Matches(Hid.HidDeviceInfo d) =>
        Matches(d.VendorId, d.ProductId) &&
        (Product is null || string.Equals(Product, d.Product?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>Battery chemistry thresholds, in volts per cell (lead-acid defaults).</summary>
public sealed record BatteryProfile
{
    /// <summary>Used when the UPS does not report its nominal battery voltage.</summary>
    public double NominalVoltage { get; init; } = 12.0;
    public double CellEmpty { get; init; } = 1.75;
    public double CellFull { get; init; } = 2.12;
    /// <summary>On mains, at or above this the charger is in float (battery full).</summary>
    public double CellFloat { get; init; } = 2.20;
    /// <summary>How much the charger raises the per-cell voltage while charging.</summary>
    public double CellChargeOffset { get; init; } = 0.10;
}

/// <summary>Describes one UPS model / family: how to talk to it and how to interpret its values.</summary>
public sealed record ModelProfile
{
    public string Id { get; init; } = "";
    public string DisplayName { get; init; } = "";
    /// <summary>Driver id, e.g. "megatec-richcomm-hid".</summary>
    public string Driver { get; init; } = "";
    public List<UsbMatch> Usb { get; init; } = [];
    /// <summary>
    /// Generic profiles: match any HID device whose top-level usage page is in this list
    /// (e.g. 132 = 0x84 Power Device, 133 = 0x85 Battery System). Used only when no USB entry matches.
    /// </summary>
    public List<int> HidUsagePages { get; init; } = [];
    public int BaudRate { get; init; } = 2400;
    public int PollIntervalMs { get; init; } = 1000;
    public int ReplyTimeoutMs { get; init; } = 3000;
    public BatteryProfile Battery { get; init; } = new();
    /// <summary>False when the UPS reports a fixed/meaningless load value.</summary>
    public bool LoadMeasured { get; init; } = true;
    /// <summary>False when the UPS reports a fixed/meaningless temperature.</summary>
    public bool TemperatureMeasured { get; init; } = true;

    /// <summary>
    /// For interfaces that cache the last UPS answer (e.g. MEC0003): if the reply has not changed at all for this many
    /// seconds, the data is treated as stale ("înghețate"). 0 = disabled (real UPS values normally fluctuate).
    /// </summary>
    public int FrozenAfterSeconds { get; init; }
    public string? Notes { get; init; }

    /// <summary>
    /// Model variant: many UPS models share the same USB interface chip (same VID:PID), so the chip alone does not
    /// identify the model. A profile with <see cref="Rating"/> is a variant: it is applied only after the UPS reported
    /// its nominal values and they match. It inherits connection settings from the interface profile.
    /// </summary>
    public RatingMatch? Rating { get; init; }

    /// <summary>
    /// Interface (family) profile: identifies the USB chip only. The displayed name is then built from what the UPS
    /// reports (e.g. nominal VA and battery voltage), never assumed from the chip.
    /// </summary>
    public bool IsInterfaceProfile { get; init; }

    /// <summary>
    /// The nominal CURRENT reported by the board does not match the model's power (Richcomm: a 1100 VA UPS reports
    /// 3 A, a 3100 VA UPS reports 5 A). The VA is then never derived from it and it does not select a model variant.
    /// The nominal battery voltage from the same reply was correct on both units (12 V / 24 V) and is still used.
    /// </summary>
    public bool RatingIsGeneric { get; init; }

    public bool Matches(ushort vid, ushort pid) => Usb.Any(u => u.Matches(vid, pid));
}

/// <summary>Nominal values a model variant must report (Megatec F). Null fields are not checked.</summary>
public sealed record RatingMatch
{
    public double? Voltage { get; init; }
    public double? Current { get; init; }
    public double? BatteryVoltage { get; init; }
    public double? Frequency { get; init; }

    public bool Matches(Model.UpsRating r) =>
        Near(Voltage, r.Voltage, 5) && Near(Current, r.Current, 0.05) && Near(BatteryVoltage, r.BatteryVoltage, 0.5) && Near(Frequency, r.Frequency, 1);

    private static bool Near(double? expected, double actual, double tolerance) =>
        expected is null || Math.Abs(expected.Value - actual) <= tolerance;

    /// <summary>Number of conditions set (more = more specific).</summary>
    public int Specificity => new[] { Voltage, Current, BatteryVoltage, Frequency }.Count(x => x is not null);
}

public sealed record ProfileCatalog
{
    public int Version { get; init; } = 1;
    public List<ModelProfile> Models { get; init; } = [];

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
}
