using UpsMonitor.Core.Battery;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Core.Tests;

public class BatteryEstimatorTests
{
    private static readonly BatteryProfile Lead = new();

    [Fact]
    public void FloatVoltageOnMainsIsFull()
    {
        var e = BatteryEstimator.Estimate(13.6, onBattery: false, 12.0, Lead);
        Assert.Equal(new BatteryEstimate(100, BatteryMode.Float), e);
    }

    [Fact]
    public void ChargingIsCorrectedForChargerVoltage()
    {
        var e = BatteryEstimator.Estimate(13.0, onBattery: false, 12.0, Lead);
        Assert.Equal(BatteryMode.Charging, e.Mode);
        Assert.InRange(e.Percent, 80, 90);
    }

    [Theory]
    [InlineData(12.72, 100)]
    [InlineData(10.5, 0)]
    [InlineData(9.0, 0)]
    [InlineData(14.5, 100)]
    public void DischargeClampsToRange(double volts, int expected) =>
        Assert.Equal(expected, BatteryEstimator.Estimate(volts, onBattery: true, 12.0, Lead).Percent);

    [Fact]
    public void DischargeIsMonotonic()
    {
        var previous = 101;
        for (var v = 13.0; v >= 10.0; v -= 0.1)
        {
            var p = BatteryEstimator.Estimate(v, true, 12.0, Lead).Percent;
            Assert.True(p <= previous);
            previous = p;
        }
    }

    [Fact]
    public void SupportsPerCellReporting()
    {
        // 2.27 V/cell on mains = float
        Assert.Equal(BatteryMode.Float, BatteryEstimator.Estimate(2.27, false, 12.0, Lead).Mode);
    }

    [Fact]
    public void TwentyFourVoltBattery()
    {
        Assert.Equal(100, BatteryEstimator.Estimate(27.2, false, 24.0, Lead).Percent);
        Assert.Equal(0, BatteryEstimator.Estimate(21.0, true, 24.0, Lead).Percent);
    }

    [Fact]
    public void UsesProfileNominalWhenUpsDoesNotReportIt()
    {
        var e = BatteryEstimator.Estimate(27.2, false, null, Lead with { NominalVoltage = 24.0 });
        Assert.Equal(BatteryMode.Float, e.Mode);
    }

    [Fact]
    public void ZeroVoltageIsUnknown() =>
        Assert.Equal(BatteryMode.Unknown, BatteryEstimator.Estimate(0, true, 12.0, Lead).Mode);
}
