using UpsMonitor.Core.Protocol;
using UpsMonitor.Core.Transport;

namespace UpsMonitor.Core.Tests;

/// <summary>
/// Command table of the vendor software upsSmartView (libusb_mega.dll, static analysis):
/// read queries 1002-1006 = string indices 0x03, 0x0C, 0x0D, 0xF3, 0xF4; control = 0x04, 0x05, 0x06, 0x07, 0x0B, 0x10, 0x18.
/// </summary>
public class VendorTableTests
{
    private static readonly int[] VendorReadIndices = [0x03, 0x0C, 0x0D, 0xF3, 0xF4];   // 0xF4 answers "UPS No Ack" on MEC0003
    private static readonly int[] VendorControlIndices = [0x04, 0x05, 0x06, 0x07, 0x0B, 0x10, 0x18];

    [Fact]
    public void OnlyVendorReadQueriesAreUsed()
    {
        var used = StringDescriptorTransport.QueryIndex.Values.ToHashSet();
        Assert.Subset(VendorReadIndices.ToHashSet(), used);
        Assert.Empty(used.Intersect(VendorControlIndices));
    }

    [Fact]
    public void ControlCommandsMatchTheUsbCaptureAndAreSeparateFromQueries()
    {
        // captured 25.11.2026 while the vendor buttons were pressed: Buzzer 0x07, Cancel task 0x0B, Battery test 10s 0x04
        Assert.Equal(0x07, StringDescriptorTransport.ControlIndex[UpsMonitor.Core.Model.UpsCommand.BeeperToggle]);
        Assert.Equal(0x0B, StringDescriptorTransport.ControlIndex[UpsMonitor.Core.Model.UpsCommand.CancelTask]);
        Assert.Equal(0x04, StringDescriptorTransport.ControlIndex[UpsMonitor.Core.Model.UpsCommand.BatteryTest10s]);
        // captured 26.11.2026 (twice): Battery maintain 0x05 → UPS on battery until Cancel task
        Assert.Equal(0x05, StringDescriptorTransport.ControlIndex[UpsMonitor.Core.Model.UpsCommand.BatteryMaintenance]);
        Assert.Subset(VendorControlIndices.ToHashSet(), StringDescriptorTransport.ControlIndex.Values.ToHashSet());
        Assert.Empty(StringDescriptorTransport.QueryIndex.Values.Intersect(StringDescriptorTransport.ControlIndex.Values));
        // shutdown (0x18) had no effect on the tested UPS and is not offered; startup was never captured
        Assert.DoesNotContain(0x18, StringDescriptorTransport.ControlIndex.Values);
        Assert.Equal(4, StringDescriptorTransport.ControlIndex.Count);
    }

    [Theory]
    [InlineData(0x03, 0x03)]
    [InlineData(0x0C, 0x0C)]
    [InlineData(0x0D, 0x0D)]
    [InlineData(0xF3, unchecked((int)0xFFFFFFF3))]   // vendor's signed char → Windows sends langid 0x0408 (USB capture)
    [InlineData(0xF4, unchecked((int)0xFFFFFFF4))]
    public void HighIndicesAreSignExtendedLikeTheVendor(int index, int wire) =>
        Assert.Equal(wire, StringDescriptorTransport.WireIndex(index));

    [Theory]
    [InlineData("BL045", 45)]
    [InlineData("BL050\r", 50)]
    [InlineData("BL100", 100)]
    [InlineData("BL000", 0)]
    public void ParsesBatteryLevel(string reply, int expected) => Assert.Equal(expected, MegatecParser.ParseBL(reply));

    [Theory]
    [InlineData(null)]
    [InlineData("UPS No Ack")]
    [InlineData("BL")]
    [InlineData("BL150")]
    [InlineData("(232.4 000.0 230.0 000 50.0 2.11 26.0 00000001")]
    public void RejectsInvalidBatteryLevel(string? reply) => Assert.Null(MegatecParser.ParseBL(reply));

    [Theory]
    [InlineData("00000001", UpsMonitor.Core.Model.UpsWorkMode.Mains)]    // on-line UPS, normal (MEC0003 real reply)
    [InlineData("00100000", UpsMonitor.Core.Model.UpsWorkMode.Bypass)]   // b5 on an on-line UPS (b3 = 0) = bypass
    [InlineData("00101000", UpsMonitor.Core.Model.UpsWorkMode.Avr)]      // b5 on a line-interactive UPS = AVR boost/buck
    [InlineData("10000000", UpsMonitor.Core.Model.UpsWorkMode.Battery)]
    [InlineData("10000100", UpsMonitor.Core.Model.UpsWorkMode.Test)]
    [InlineData("00010000", UpsMonitor.Core.Model.UpsWorkMode.Fault)]
    public void WorkModeFromStatusBits(string bits, UpsMonitor.Core.Model.UpsWorkMode expected)
    {
        var r = MegatecParser.ParseQ1Lenient($"(232.4 000.0 230.0 000 50.0 2.19 26.0 {bits}")!;
        Assert.Equal(expected, r.WorkMode);
    }

    [Fact]
    public void FreshQ1AfterVendorCycleIsComplete()
    {
        // real reply at 14:47 with the BL→Q1 cycle: no corrupted characters, input voltage readable
        var r = MegatecParser.ParseQ1Lenient("(232.4 000.0 230.0 000 50.0 2.11 26.0 00000001")!;
        Assert.True(r.InputVoltageReliable);
        Assert.Equal(232.4, r.InputVoltage);
        Assert.False(r.OnBattery);
    }
}
