using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Core.Battery;

/// <summary>Estimates lead-acid state of charge from the measured battery voltage.</summary>
public static class BatteryEstimator
{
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
