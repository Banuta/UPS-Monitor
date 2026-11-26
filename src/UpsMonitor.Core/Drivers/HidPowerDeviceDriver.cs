using System.Runtime.InteropServices;
using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Core.Drivers;

/// <summary>
/// Standard USB "HID Power Device" UPS (usage pages 0x84 Power Device / 0x85 Battery System):
/// APC, Eaton/MGE, CyberPower, Tripp Lite, Belkin, Vertiv, PowerCOM and many others.
/// Reads values through the generic Windows HID driver. Read-only: no output/feature report is ever written.
/// </summary>
public sealed class HidPowerDeviceDriver : IUpsDriver
{
    public const string Id = "hid-power-device";

    // Power Device page (0x84)
    internal const ushort PagePower = 0x84;
    internal const ushort UsageBattery = 0x12, UsageInput = 0x1A, UsageOutput = 0x1C, UsagePowerSummary = 0x24;
    internal const ushort UsageVoltage = 0x30, UsageFrequency = 0x32, UsagePercentLoad = 0x35, UsageTemperature = 0x36;
    internal const ushort UsageConfigVoltage = 0x40, UsageConfigFrequency = 0x42, UsageConfigApparentPower = 0x43;
    internal const ushort UsageOverload = 0x65, UsageShutdownImminent = 0x69;
    // Battery System page (0x85)
    internal const ushort PageBattery = 0x85;
    internal const ushort UsageBelowRemainingCapacityLimit = 0x42, UsageCharging = 0x44, UsageDischarging = 0x45;
    internal const ushort UsageNeedReplacement = 0x4B, UsageRelativeStateOfCharge = 0x64, UsageAbsoluteStateOfCharge = 0x65;
    internal const ushort UsageRemainingCapacity = 0x66, UsageRunTimeToEmpty = 0x68, UsageACPresent = 0xD0;

    private readonly HidDeviceInfo _info;
    private readonly ModelProfile _profile;
    private HidDevice? _device;
    private IntPtr _preparsed;
    private HidPdcLayout? _layout;
    private int _failures;

    public HidPowerDeviceDriver(HidDeviceInfo info, ModelProfile profile)
    {
        _info = info;
        _profile = profile;
    }

    public string DriverId => Id;

    public Exception? Fault => _failures >= 10 ? new IOException("HID Power Device does not answer") : null;

    public Task ConnectAsync(CancellationToken ct)
    {
        _device = HidDevice.Open(_info);
        if (!Native.HidD_GetPreparsedData(_device.Handle, out _preparsed))
            throw new IOException("Cannot read the HID report descriptor");
        _layout = HidPdcLayout.Build(_preparsed);
        if (!_layout.LooksLikeUps)
            throw new NotSupportedException("HID device does not expose UPS battery/power usages");
        return Task.CompletedTask;
    }

    public Task<UpsRating?> ReadRatingAsync(CancellationToken ct) => Task.Run(() =>
    {
        var v = ReadValues(includeConfig: true);
        if (v.Count == 0) return null;
        var nominalV = Scale(v, "in.config_voltage", Quantity.LineVoltage) ?? Scale(v, "out.config_voltage", Quantity.LineVoltage) ?? 0;
        var batteryV = Scale(v, "bat.config_voltage", Quantity.BatteryVoltage) ?? 0;
        var hz = Scale(v, "in.config_frequency", Quantity.Frequency) ?? Scale(v, "out.config_frequency", Quantity.Frequency) ?? 0;
        return nominalV == 0 && batteryV == 0 && hz == 0 ? null : new UpsRating(nominalV, 0, batteryV, hz);
    }, ct);

    public Task<UpsReading?> ReadStatusAsync(CancellationToken ct) => Task.Run(() =>
    {
        var v = ReadValues(includeConfig: false);
        if (v.Count == 0)
        {
            _failures++;
            return (UpsReading?)null;
        }
        _failures = 0;

        bool Flag(string key) => v.TryGetValue(key, out var x) && x.Raw != 0;
        var hasAc = v.ContainsKey("ac_present");
        var onBattery = hasAc ? !Flag("ac_present") : Flag("discharging");

        double? charge = null;
        if (v.TryGetValue("charge", out var c))
        {
            charge = c.Raw;
            if (v.TryGetValue("full_capacity", out var full) && full.Raw > 0 && c.Raw > 100) charge = 100.0 * c.Raw / full.Raw;
            charge = Math.Clamp(charge.Value, 0, 100);
        }

        return (UpsReading?)new UpsReading
        {
            Time = DateTimeOffset.Now,
            // Only values the UPS actually exposes are filled; the rest stay null ("indisponibilă").
            InputVoltage = Scale(v, "in.voltage", Quantity.LineVoltage),
            OutputVoltage = Scale(v, "out.voltage", Quantity.LineVoltage),
            Frequency = Scale(v, "in.frequency", Quantity.Frequency) ?? Scale(v, "out.frequency", Quantity.Frequency),
            LoadPercent = Scale(v, "load", Quantity.Percent) is { } load ? (int)Math.Round(load) : null,
            BatteryVoltage = Scale(v, "bat.voltage", Quantity.BatteryVoltage),
            Temperature = Scale(v, "temperature", Quantity.Temperature),
            BatteryChargePercent = charge,
            RuntimeSeconds = v.TryGetValue("runtime", out var rt) ? (int)rt.Raw : null,
            OnBattery = onBattery,
            BatteryLow = Flag("below_limit") || Flag("shutdown_imminent"),
            BatteryNeedsReplacement = Flag("need_replacement"),
            Overload = Flag("overload"),
            StatusBits = $"AC={(hasAc ? (Flag("ac_present") ? 1 : 0) : -1)} DIS={(Flag("discharging") ? 1 : 0)} CHG={(Flag("charging") ? 1 : 0)} LOW={(Flag("below_limit") ? 1 : 0)}",
        };
    }, ct);

    internal enum Quantity { LineVoltage, BatteryVoltage, Frequency, Percent, Temperature }

    /// <summary>
    /// Converts a raw HID value to physical units. Devices use the HID unit exponent inconsistently,
    /// so the exponent-based value is tried first and plausible ranges decide between alternatives.
    /// </summary>
    internal static double? Scale(IReadOnlyDictionary<string, HidPdcLayout.Value> values, string key, Quantity q)
    {
        if (!values.TryGetValue(key, out var v)) return null;
        return ScaleRaw(v.Raw, v.UnitExponent, q);
    }

    internal static double ScaleRaw(long raw, int unitExponent, Quantity q)
    {
        if (raw == 0) return 0;
        if (q == Quantity.Temperature)
        {
            // Kelvin (often ×10) or Celsius
            double t = raw;
            if (t > 1000) t /= 10;
            return t > 200 ? Math.Round(t - 273.15, 1) : t;
        }
        var (min, max) = q switch
        {
            Quantity.LineVoltage => (40.0, 500.0),
            Quantity.BatteryVoltage => (1.0, 500.0),
            Quantity.Frequency => (40.0, 70.0),
            _ => (0.0, 150.0),
        };
        var candidates = new List<double>();
        if (q is Quantity.LineVoltage or Quantity.BatteryVoltage) candidates.Add(raw * Math.Pow(10, unitExponent - 7));
        candidates.AddRange([raw, raw / 10.0, raw / 100.0]);
        foreach (var c in candidates)
            if (c >= min && c <= max) return Math.Round(c, 2);
        return raw;
    }

    private Dictionary<string, HidPdcLayout.Value> ReadValues(bool includeConfig)
    {
        var result = new Dictionary<string, HidPdcLayout.Value>();
        if (_device is null || _layout is null) return result;
        foreach (var group in _layout.Fields.Where(f => includeConfig || !f.Key.Contains("config")).GroupBy(f => (f.ReportType, f.ReportId)))
        {
            var length = group.Key.ReportType == Native.HIDP_REPORT_TYPE.Feature ? _layout.FeatureLength : _layout.InputLength;
            if (length <= 0) continue;
            var report = group.Key.ReportType == Native.HIDP_REPORT_TYPE.Feature
                ? _device.GetFeature(group.Key.ReportId, length)
                : _device.GetInputReport(group.Key.ReportId, length);
            if (report is null) continue;
            foreach (var f in group)
            {
                if (result.ContainsKey(f.Key)) continue;
                var value = _layout.Read(f, report);
                if (value is not null) result[f.Key] = value;
            }
        }
        return result;
    }

    public ValueTask DisposeAsync()
    {
        if (_preparsed != IntPtr.Zero) Native.HidD_FreePreparsedData(_preparsed);
        _preparsed = IntPtr.Zero;
        _device?.Dispose();
        _device = null;
        return ValueTask.CompletedTask;
    }
}

/// <summary>Where each UPS quantity lives in a HID Power Device report descriptor.</summary>
internal sealed class HidPdcLayout
{
    public sealed record Field(string Key, Native.HIDP_REPORT_TYPE ReportType, byte ReportId, ushort Page, ushort Usage,
        ushort LinkCollection, bool IsButton, int UnitExponent);

    public sealed record Value(long Raw, int UnitExponent);

    private readonly IntPtr _preparsed;
    public List<Field> Fields { get; } = [];
    public int FeatureLength { get; private init; }
    public int InputLength { get; private init; }
    public bool LooksLikeUps => Fields.Any(f => f.Key is "charge" or "ac_present" or "discharging" or "bat.voltage" or "in.voltage");

    private HidPdcLayout(IntPtr preparsed) => _preparsed = preparsed;

    public static HidPdcLayout Build(IntPtr preparsed)
    {
        Native.HidP_GetCaps(preparsed, out var caps);
        var layout = new HidPdcLayout(preparsed)
        {
            FeatureLength = caps.FeatureReportByteLength,
            InputLength = caps.InputReportByteLength,
        };

        uint nodeCount = caps.NumberLinkCollectionNodes;
        var nodes = new Native.HIDP_LINK_COLLECTION_NODE[Math.Max(1, (int)nodeCount)];
        if (nodeCount > 0) Native.HidP_GetLinkCollectionNodes(nodes, ref nodeCount, preparsed);

        // Collection chain usages (Power Device page) from a link collection up to the root.
        HashSet<ushort> Chain(ushort lc)
        {
            var set = new HashSet<ushort>();
            for (var i = (int)lc; i >= 0 && i < nodes.Length; )
            {
                if (nodes[i].LinkUsagePage == HidPowerDeviceDriver.PagePower) set.Add(nodes[i].LinkUsage);
                if (i == 0) break;
                i = nodes[i].Parent;
            }
            return set;
        }

        foreach (var type in new[] { Native.HIDP_REPORT_TYPE.Feature, Native.HIDP_REPORT_TYPE.Input })
        {
            var valueCount = type == Native.HIDP_REPORT_TYPE.Feature ? caps.NumberFeatureValueCaps : caps.NumberInputValueCaps;
            if (valueCount > 0)
            {
                var vc = new Native.HIDP_VALUE_CAPS[valueCount];
                Native.HidP_GetValueCaps(type, vc, ref valueCount, preparsed);
                for (var i = 0; i < valueCount; i++)
                {
                    if (vc[i].IsRange) continue;
                    var exp = (int)(vc[i].UnitsExp & 0xF);
                    if (exp > 7) exp -= 16;
                    var key = Classify(vc[i].UsagePage, vc[i].UsageMin, Chain(vc[i].LinkCollection));
                    if (key is not null) layout.Add(new Field(key, type, vc[i].ReportID, vc[i].UsagePage, vc[i].UsageMin, vc[i].LinkCollection, false, exp));
                }
            }

            var buttonCount = type == Native.HIDP_REPORT_TYPE.Feature ? caps.NumberFeatureButtonCaps : caps.NumberInputButtonCaps;
            if (buttonCount > 0)
            {
                var bc = new Native.HIDP_BUTTON_CAPS[buttonCount];
                Native.HidP_GetButtonCaps(type, bc, ref buttonCount, preparsed);
                for (var i = 0; i < buttonCount; i++)
                {
                    var from = bc[i].UsageMin;
                    var to = bc[i].IsRange ? bc[i].UsageMax : bc[i].UsageMin;
                    for (var u = from; u <= to && u >= from; u++)
                    {
                        var key = Classify(bc[i].UsagePage, u, Chain(bc[i].LinkCollection));
                        if (key is not null) layout.Add(new Field(key, type, bc[i].ReportID, bc[i].UsagePage, u, bc[i].LinkCollection, true, 0));
                    }
                }
            }
        }
        return layout;
    }

    private void Add(Field f)
    {
        // First occurrence wins (Feature reports are scanned before Input reports).
        if (Fields.Any(x => x.Key == f.Key)) return;
        Fields.Add(f);
    }

    /// <summary>Maps a usage (and the collections it sits in) to a UPS quantity key.</summary>
    internal static string? Classify(ushort page, ushort usage, HashSet<ushort> chain)
    {
        bool inBattery = chain.Contains(HidPowerDeviceDriver.UsageBattery) || chain.Contains(HidPowerDeviceDriver.UsagePowerSummary);
        bool inInput = chain.Contains(HidPowerDeviceDriver.UsageInput);
        bool inOutput = chain.Contains(HidPowerDeviceDriver.UsageOutput);

        if (page == HidPowerDeviceDriver.PageBattery)
        {
            return usage switch
            {
                HidPowerDeviceDriver.UsageRemainingCapacity => "charge",
                HidPowerDeviceDriver.UsageRelativeStateOfCharge or HidPowerDeviceDriver.UsageAbsoluteStateOfCharge => "charge",
                0x67 => "full_capacity",
                HidPowerDeviceDriver.UsageRunTimeToEmpty => "runtime",
                HidPowerDeviceDriver.UsageACPresent => "ac_present",
                HidPowerDeviceDriver.UsageCharging => "charging",
                HidPowerDeviceDriver.UsageDischarging => "discharging",
                HidPowerDeviceDriver.UsageBelowRemainingCapacityLimit => "below_limit",
                HidPowerDeviceDriver.UsageNeedReplacement => "need_replacement",
                _ => null,
            };
        }
        if (page != HidPowerDeviceDriver.PagePower) return null;
        return usage switch
        {
            HidPowerDeviceDriver.UsageVoltage when inInput => "in.voltage",
            HidPowerDeviceDriver.UsageVoltage when inOutput => "out.voltage",
            HidPowerDeviceDriver.UsageVoltage when inBattery => "bat.voltage",
            HidPowerDeviceDriver.UsageFrequency when inInput => "in.frequency",
            HidPowerDeviceDriver.UsageFrequency when inOutput => "out.frequency",
            HidPowerDeviceDriver.UsagePercentLoad => "load",
            HidPowerDeviceDriver.UsageTemperature => "temperature",
            HidPowerDeviceDriver.UsageConfigVoltage when inInput => "in.config_voltage",
            HidPowerDeviceDriver.UsageConfigVoltage when inOutput => "out.config_voltage",
            HidPowerDeviceDriver.UsageConfigVoltage when inBattery => "bat.config_voltage",
            HidPowerDeviceDriver.UsageConfigFrequency when inInput => "in.config_frequency",
            HidPowerDeviceDriver.UsageConfigFrequency when inOutput => "out.config_frequency",
            HidPowerDeviceDriver.UsageOverload => "overload",
            HidPowerDeviceDriver.UsageShutdownImminent => "shutdown_imminent",
            _ => null,
        };
    }

    public Value? Read(Field f, byte[] report)
    {
        if (f.IsButton)
        {
            uint count = 64;
            var usages = new ushort[count];
            var st = Native.HidP_GetUsages(f.ReportType, f.Page, f.LinkCollection, usages, ref count, _preparsed, report, (uint)report.Length);
            if (st != Native.HIDP_STATUS_SUCCESS) return null;
            return new Value(usages.Take((int)count).Contains(f.Usage) ? 1 : 0, 0);
        }
        var status = Native.HidP_GetUsageValue(f.ReportType, f.Page, f.LinkCollection, f.Usage, out var raw, _preparsed, report, (uint)report.Length);
        return status == Native.HIDP_STATUS_SUCCESS ? new Value(raw, f.UnitExponent) : null;
    }
}

public sealed class HidPowerDeviceDriverFactory : IUpsDriverFactory
{
    public string DriverId => HidPowerDeviceDriver.Id;

    public IUpsDriver Create(HidDeviceInfo device, ModelProfile profile) => new HidPowerDeviceDriver(device, profile);
}
