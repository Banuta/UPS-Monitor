using UpsMonitor.Core.Battery;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;
using UpsMonitor.Core.Protocol;

namespace UpsMonitor.Core.Tests;

public class BatteryVoltageTests
{
    private static readonly BatteryProfile Twelve = new() { NominalVoltage = 12 };

    [Fact]
    public void PerCellVoltageIsConvertedToWholeBattery()
    {
        // real MEC0003 reply at 13:39: 1.99 V per cell, on battery
        var raw = MegatecParser.ParseQ1Lenient("Ì\u000400.0 000.0 230.2 000 00.0 1.99 24.0 10000001")!;
        var r = BatteryEstimator.NormalizeBatteryVoltage(raw, null, Twelve);
        Assert.Equal(1.99, r.BatteryCellVoltage);
        Assert.Equal(6, r.BatteryCells);
        Assert.Equal(11.94, r.BatteryVoltage);
    }

    [Fact]
    public void MecReplyWithFourCorruptedCharactersOnMains()
    {
        // real MEC0003 reply at 13:40 (on mains): bytes 2A 04 09 CC overwrite "(XXX" of the input voltage
        var r = MegatecParser.ParseQ1Lenient("*\u0004\tÌ.4 000.0 229.8 000 49.9 2.06 26.0 00000001")!;
        Assert.NotNull(r);
        Assert.Null(r.InputVoltage);
        Assert.False(r.InputVoltageReliable);
        Assert.False(r.OnBattery);
        Assert.Equal(49.9, r.Frequency);
        Assert.Equal(229.8, r.OutputVoltage);
        Assert.Equal(12.36, BatteryEstimator.NormalizeBatteryVoltage(r, null, Twelve).BatteryVoltage);
    }

    [Fact]
    public void MecTwoBatteriesComeFromThePerDeviceSetting()
    {
        // The MEC0003 chip cannot report its nominal battery voltage, so it is NOT assumed for every MEC0003 UPS:
        var mec = ProfileStore.Load().Models.Single(m => m.Id == "mec0003-usb");
        Assert.Equal(12, mec.Battery.NominalVoltage);
        // the tested unit has 2 x 12 V, configured for that device only
        var unit = Engine.UpsSession.ApplyOverride(mec, new Engine.DeviceOverride { Id = "00010000-FE181B", BatteryNominalVoltage = 24 });
        Assert.Equal(24, unit.Battery.NominalVoltage);
        var r = BatteryEstimator.NormalizeBatteryVoltage(new UpsReading { BatteryVoltage = 2.06 }, null, unit.Battery);
        Assert.Equal(12, r.BatteryCells);
        Assert.Equal(24.72, r.BatteryVoltage);
    }

    [Theory]
    // the chip shares one buffer: reading string 2 / I before Q1 overwrites the end of the Q1 reply
    [InlineData("*\u0004\tÌ.4 000.0 229.8 000 49.9 2.06 26.0 0 No  No ")]
    [InlineData("*\u0004\tÌ.4 000.0 229.8 000 49.9 2.0 No  No  No  No ")]
    public void ContaminatedRepliesAreRejected(string reply) =>
        Assert.Null(MegatecParser.ParseQ1Lenient(reply));

    [Fact]
    public void RatingDecidesTheNumberOfCells()
    {
        var r = BatteryEstimator.NormalizeBatteryVoltage(new UpsReading { BatteryVoltage = 2.25 }, 24, Twelve);
        Assert.Equal(12, r.BatteryCells);
        Assert.Equal(27.0, r.BatteryVoltage);
    }

    [Theory]
    [InlineData(13.6)]   // 650 VA Richcomm on mains: already whole-battery voltage
    [InlineData(11.8)]
    [InlineData(27.2)]
    public void WholeBatteryVoltageIsLeftUnchanged(double v)
    {
        var r = BatteryEstimator.NormalizeBatteryVoltage(new UpsReading { BatteryVoltage = v }, 12, Twelve);
        Assert.Equal(v, r.BatteryVoltage);
        Assert.Null(r.BatteryCellVoltage);
    }

    [Fact]
    public void ZeroOrMissingIsLeftUnchanged()
    {
        Assert.Null(BatteryEstimator.NormalizeBatteryVoltage(new UpsReading(), 12, Twelve).BatteryVoltage);
        Assert.Equal(0, BatteryEstimator.NormalizeBatteryVoltage(new UpsReading { BatteryVoltage = 0 }, 12, Twelve).BatteryVoltage);
    }

    [Fact]
    public void PercentFromConvertedVoltageMatchesPerCellPercent()
    {
        var r = BatteryEstimator.NormalizeBatteryVoltage(new UpsReading { BatteryVoltage = 1.99, OnBattery = true }, null, Twelve);
        Assert.Equal(BatteryEstimator.Estimate(1.99, true, 12, Twelve).Percent,
                     BatteryEstimator.Estimate(r.BatteryVoltage!.Value, true, 12, Twelve).Percent);
    }
}
