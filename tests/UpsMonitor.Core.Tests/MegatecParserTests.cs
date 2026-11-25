using UpsMonitor.Core.Protocol;

namespace UpsMonitor.Core.Tests;

public class MegatecParserTests
{
    [Fact]
    public void ParsesRealQ1OnMains()
    {
        // captured from the real UPS
        var r = MegatecParser.ParseQ1("(232.0 000.0 231.0 000 50.0 13.6 30.8 00001001");
        Assert.NotNull(r);
        Assert.Equal(232.0, r.InputVoltage);
        Assert.Equal(231.0, r.OutputVoltage);
        Assert.Equal(0, r.LoadPercent);
        Assert.Equal(50.0, r.Frequency);
        Assert.Equal(13.6, r.BatteryVoltage);
        Assert.Equal(30.8, r.Temperature);
        Assert.False(r.OnBattery);
        Assert.False(r.BatteryLow);
        Assert.True(r.LineInteractive);
        Assert.True(r.BeeperOn);
    }

    [Fact]
    public void ParsesRealQ1OnBattery()
    {
        var r = MegatecParser.ParseQ1("(000.0 000.0 233.0 001 00.0 12.3 30.8 10001001");
        Assert.NotNull(r);
        Assert.True(r.OnBattery);
        Assert.Equal(12.3, r.BatteryVoltage);
        Assert.Equal(0.0, r.InputVoltage);
    }

    [Fact]
    public void ParsesBatteryLowAndFaultBits()
    {
        var r = MegatecParser.ParseQ1("(000.0 000.0 220.0 045 50.0 10.6 25.0 11010000");
        Assert.NotNull(r);
        Assert.True(r.OnBattery);
        Assert.True(r.BatteryLow);
        Assert.True(r.UpsFault);
        Assert.False(r.AvrActive);
    }

    [Theory]
    [InlineData("")]
    [InlineData("NAK")]
    [InlineData("#220.0 003 12.00 50.0")]
    [InlineData("(232.0 000.0 231.0")]
    public void RejectsInvalidQ1(string line) => Assert.Null(MegatecParser.ParseQ1(line));

    [Fact]
    public void ParsesRealRating()
    {
        var f = MegatecParser.ParseF("#220.0 003 12.00 50.0");
        Assert.NotNull(f);
        Assert.Equal(220.0, f.Voltage);
        Assert.Equal(3.0, f.Current);
        Assert.Equal(12.0, f.BatteryVoltage);
        Assert.Equal(50.0, f.Frequency);
    }

    [Fact]
    public void AllZeroRatingFromSwitchedOffUpsIsIgnored() =>
        Assert.Null(MegatecParser.ParseF("#000.0 0.0 00.00 00.0"));

    [Fact]
    public void ParsingIsCultureInvariant()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ro-RO");
            Assert.Equal(13.6, MegatecParser.ParseQ1("(232.0 000.0 231.0 000 50.0 13.6 30.8 00001001")!.BatteryVoltage);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }
}
