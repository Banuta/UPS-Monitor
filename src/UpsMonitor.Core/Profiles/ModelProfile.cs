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
    public string? Notes { get; init; }

    public bool Matches(ushort vid, ushort pid) => Usb.Any(u => u.Matches(vid, pid));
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
