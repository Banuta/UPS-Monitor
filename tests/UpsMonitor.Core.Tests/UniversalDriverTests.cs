using UpsMonitor.Core.Detection;
using UpsMonitor.Core.Drivers;
using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Profiles;
using UpsMonitor.Core.Protocol;
using UpsMonitor.Core.Transport;

namespace UpsMonitor.Core.Tests;

public class UniversalDriverTests
{
    private static HidDeviceInfo Dev(ushort vid, ushort pid, string? product = null, ushort page = 0xFF00) =>
        new($@"\\?\hid#vid_{vid:x4}&pid_{pid:x4}#test", vid, pid, null, product, page, 1, 65, 65);

    [Fact]
    public void MecReplyWithCorruptedPrefixIsParsed()
    {
        // exact bytes captured from the MEC0003 UPS (UTF-16LE, first two characters overwritten by the chip)
        byte[] raw = [0xCC, 0x00, 0x04, 0x00, .. System.Text.Encoding.Unicode.GetBytes("00.0 000.0 230.0 000 00.0 1.94 21.0 10000001\r"), 0, 0];
        var text = StringDescriptorTransport.Decode(raw);
        var r = MegatecParser.ParseQ1Lenient(text);
        Assert.NotNull(r);
        Assert.Equal(230.0, r.OutputVoltage);
        Assert.Equal(1.94, r.BatteryVoltage);
        Assert.Equal(21.0, r.Temperature);
        Assert.True(r.OnBattery);
        Assert.False(r.InputVoltageReliable);   // the hundreds digit of the input voltage was lost
    }

    [Fact]
    public void LenientParserKeepsIntactReplies()
    {
        var r = MegatecParser.ParseQ1Lenient("(232.0 000.0 231.0 000 50.0 13.6 30.8 00001001");
        Assert.NotNull(r);
        Assert.Equal(232.0, r.InputVoltage);
        Assert.True(r.InputVoltageReliable);
    }

    [Fact]
    public void StringTransportExposesOnlyReadOnlyQueries()
    {
        // BL = 0xF3 (battery %) and F4 = 0xF4 are read queries of the vendor table (upsSmartView, USB capture)
        Assert.Equal(["BL", "F", "F4", "I", "Q1"], StringDescriptorTransport.QueryIndex.Keys.Order());
        // control indices are absent: vendor table 0x04/0x05/0x06/0x07/0x0B/0x10/0x18, NUT cancel 0x0A, and the NUT
        // shutdown formula (16·n or 16·n+8, i.e. multiples of 8 from 0x10). 0xF3 (BL) is a vendor READ query.
        Assert.DoesNotContain(StringDescriptorTransport.QueryIndex.Values,
            i => i is 0x04 or 0x05 or 0x06 or 0x07 or 0x0A or 0x0B or 0x10 or 0x18 || (i >= 0x10 && i % 8 == 0));
    }

    [Fact]
    public void CatalogPicksSpecificThenGenericProfiles()
    {
        var store = ProfileStore.Load();
        Assert.Equal("mec0003-usb", store.Find(Dev(0x0001, 0x0000, "MEC0003", page: 0x0086))!.Id);
        Assert.Equal("generic-usb-string-megatec", store.Find(Dev(0x0001, 0x0000, "OTHER"))!.Id);
        Assert.Equal("richcomm-usb", store.Find(Dev(0x0665, 0x5161))!.Id);
        Assert.Equal("generic-hid-power-device", store.Find(Dev(0x051D, 0x0002, "Back-UPS", page: 0x0084))!.Id);
        Assert.Null(store.Find(Dev(0x046D, 0xC092, "G102", page: 0x0001)));
    }

    [Fact]
    public void ScannerClassifiesDevices()
    {
        var scanner = new DeviceScanner(ProfileStore.Load(), DriverRegistry.CreateDefault());
        var results = scanner.Scan([
            Dev(0x0001, 0x0000, "MEC0003", 0x0086),
            Dev(0x051D, 0x0002, "Back-UPS", 0x0084),
            Dev(0x0764, 0x0501, "CP1500", 0x00FF),
            Dev(0x046D, 0xC092, "G102", 0x0001),
        ]);
        Assert.Equal(DetectionKind.KnownModel, results.Single(r => r.Device.VendorId == 0x0001).Kind);
        Assert.Equal(DetectionKind.GenericHidPowerDevice, results.Single(r => r.Device.VendorId == 0x051D).Kind);
        Assert.Equal(DetectionKind.ProbableUps, results.Single(r => r.Device.VendorId == 0x0764).Kind);
        Assert.Equal(DetectionKind.Other, results.Single(r => r.Device.VendorId == 0x046D).Kind);
    }

    [Fact]
    public void EveryCatalogDriverExists()
    {
        var registry = DriverRegistry.CreateDefault();
        foreach (var m in ProfileStore.Load().Models)
            Assert.NotNull(registry.Find(m.Driver));
    }

    [Theory]
    [InlineData(230, 7, 230.0)]         // exponent 7 = volts
    [InlineData(2300, 6, 230.0)]        // decivolts
    [InlineData(230, 0, 230.0)]         // bad exponent, raw value is plausible
    [InlineData(2300, 0, 230.0)]        // bad exponent, raw ×10
    public void HidLineVoltageScaling(long raw, int exp, double expected) =>
        Assert.Equal(expected, HidPowerDeviceDriver.ScaleRaw(raw, exp, HidPowerDeviceDriver.Quantity.LineVoltage));

    [Theory]
    [InlineData(2981, 25.0)]   // deci-kelvin
    [InlineData(298, 24.9)]    // kelvin
    [InlineData(31, 31.0)]     // celsius
    public void HidTemperatureScaling(long raw, double expected) =>
        Assert.Equal(expected, HidPowerDeviceDriver.ScaleRaw(raw, 0, HidPowerDeviceDriver.Quantity.Temperature), 1);

    [Fact]
    public void HidUsageClassificationUsesCollections()
    {
        Assert.Equal("in.voltage", HidPdcLayout.Classify(0x84, 0x30, [0x1A]));
        Assert.Equal("out.voltage", HidPdcLayout.Classify(0x84, 0x30, [0x1C]));
        Assert.Equal("bat.voltage", HidPdcLayout.Classify(0x84, 0x30, [0x12]));
        Assert.Equal("charge", HidPdcLayout.Classify(0x85, 0x66, [0x24]));
        Assert.Equal("ac_present", HidPdcLayout.Classify(0x85, 0xD0, [0x24]));
        Assert.Equal("runtime", HidPdcLayout.Classify(0x85, 0x68, [0x24]));
        Assert.Null(HidPdcLayout.Classify(0x01, 0x30, []));   // generic desktop X axis, not a UPS value
    }
}
