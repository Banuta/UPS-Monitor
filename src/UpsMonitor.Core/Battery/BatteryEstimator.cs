using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Core.Battery;

/// <summary>Estimates lead-acid state of charge from the measured battery voltage.</summary>
public static class BatteryEstimator
{
    /// <summary>
    /// Some UPS (e.g. MEC0003) report the battery voltage per cell (≈1.7–2.3 V). Converts it to the whole-battery
    /// voltage using the nominal battery voltage (rating, else profile): cells = nominal / 2 V.
    /// The original per-cell value is kept in <see cref="UpsReading.BatteryCellVoltage"/>.
    /// </summary>
    public static UpsReading NormalizeBatteryVoltage(UpsReading r, double? ratedBatteryVoltage, BatteryProfile profile)
    {
        if (r.BatteryVoltage is not { } v || v <= 0 || v >= 3.0 || r.BatteryCellVoltage is not null) return r;
        var nominal = ratedBatteryVoltage is > 0 ? ratedBatteryVoltage.Value : profile.NominalVoltage;
        var cells = Math.Max(1, (int)Math.Round(nominal / 2.0));
        return r with { BatteryCellVoltage = v, BatteryCells = cells, BatteryVoltage = Math.Round(v * cells, 2) };
    }

    public static BatteryEstimate Estimate(double batteryVoltage, bool onBattery, double? nominalVoltage, BatteryProfile profile)
    {
        if (batteryVoltage <= 0 || double.IsNaN(batteryVoltage))
            return new BatteryEstimate(0, BatteryMode.Unknown);

        var nominal = nominalVoltage is > 0 ? nominalVoltage.Value : profile.NominalVoltage;
        var cells = Math.Max(1, (int)Math.Round(nominal / 2.0));
        // Some UPS report volts per cell (e.g. 2.27), others the whole battery (e.g. 13.6).
        var perCell = batteryVoltage < 3.0 ? batteryVoltage : batteryVoltage / cells;

        BatteryMode mode;
        if (!onBattery)
        {
            if (perCell >= profile.CellFloat) return new BatteryEstimate(100, BatteryMode.Float);
            perCell -= profile.CellChargeOffset;
            mode = BatteryMode.Charging;
        }
        else
        {
            mode = BatteryMode.Discharging;
        }

        var span = profile.CellFull - profile.CellEmpty;
        var pct = span <= 0 ? 0 : (perCell - profile.CellEmpty) / span * 100.0;
        return new BatteryEstimate((int)Math.Clamp(Math.Round(pct), 0, 100), mode);
    }
}
