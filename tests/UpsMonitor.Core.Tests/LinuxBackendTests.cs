using UpsMonitor.Core.Drivers;
using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Hid.Linux;
using UpsMonitor.Core.Transport;

namespace UpsMonitor.Core.Tests;

/// <summary>Linux backend: report descriptors, sysfs enumeration and the USB requests sent to the chips.</summary>
public class LinuxBackendTests
{
    // Vendor-defined 64-byte in/out interface without report IDs (Richcomm / Cypress UART bridge layout).
    private static readonly byte[] VendorBridge =
    [
        0x06, 0x00, 0xFF, 0x09, 0x01, 0xA1, 0x01,
        0x15, 0x00, 0x26, 0xFF, 0x00, 0x75, 0x08,
        0x95, 0x40, 0x09, 0x01, 0x81, 0x02,
        0x95, 0x40, 0x09, 0x01, 0x91, 0x02,
        0xC0,
    ];

    // Minimal HID Power Device: UPS › PowerSummary with feature report 1 (voltage, charge) and input report 2 (flags).
    private static readonly byte[] PowerDevice =
    [
        0x05, 0x84, 0x09, 0x04, 0xA1, 0x01,             // Usage Page Power Device, Usage UPS, Collection Application
        0x09, 0x24, 0xA1, 0x00,                         //   Usage PowerSummary, Collection Physical
        0x85, 0x01,                                     //     Report ID 1
        0x75, 0x10, 0x95, 0x01, 0x15, 0x00, 0x27, 0xFF, 0xFF, 0x00, 0x00,
        0x55, 0x05,                                     //     Unit Exponent 5 → voltage in 10^-2 V
        0x09, 0x30, 0xB1, 0x02,                         //     Usage Voltage, Feature (Data,Var,Abs)
        0x05, 0x85, 0x55, 0x00, 0x75, 0x08, 0x26, 0xFF, 0x00,
        0x09, 0x66, 0xB1, 0x02,                         //     Battery page: RemainingCapacity, Feature
        0x85, 0x02, 0x75, 0x01, 0x95, 0x02, 0x15, 0x00, 0x25, 0x01,
        0x09, 0xD0, 0x09, 0x45, 0x81, 0x02,             //     Report 2: ACPresent, Discharging (1 bit each), Input
        0x75, 0x06, 0x95, 0x01, 0x81, 0x03,             //     padding
        0xC0, 0xC0,
    ];

    [Fact]
    public void Descriptor_vendor_bridge_has_windows_report_lengths()
    {
        var d = HidReportDescriptor.Parse(VendorBridge);
        Assert.Equal(0xFF00, d.UsagePage);
        Assert.Equal(0x01, d.Usage);
        Assert.False(d.UsesReportIds);
        // Windows: 64 data bytes + 1 report-ID byte – what the Richcomm detection expects (>= 65).
        Assert.Equal(65, d.ReportLength(HidReportDescriptor.ReportKind.Input));
        Assert.Equal(65, d.ReportLength(HidReportDescriptor.ReportKind.Output));
        Assert.Equal(0, d.ReportLength(HidReportDescriptor.ReportKind.Feature));
    }

    [Fact]
    public void Descriptor_power_device_layout_and_values()
    {
        var d = HidReportDescriptor.Parse(PowerDevice);
        Assert.Equal(0x84, d.UsagePage);
        Assert.Equal(0x04, d.Usage);
        Assert.True(d.UsesReportIds);
        Assert.Equal(4, d.ReportLength(HidReportDescriptor.ReportKind.Feature, 1));   // id + 16 bit + 8 bit
        Assert.Equal(2, d.ReportLength(HidReportDescriptor.ReportKind.Input, 2));

        var layout = HidPdcLayout.Build(d);
        Assert.True(layout.LooksLikeUps);
        var keys = layout.Fields.Select(f => f.Key).ToList();
        Assert.Contains("bat.voltage", keys);    // Voltage inside PowerSummary
        Assert.Contains("charge", keys);
        Assert.Contains("ac_present", keys);
        Assert.Contains("discharging", keys);

        byte[] feature = [0x01, 0xB0, 0x04, 0x5A];    // 0x04B0 = 1200 → 12.00 V with exponent 5 (10^-2); charge 90 %
        var volt = layout.Fields.First(f => f.Key == "bat.voltage");
        var v = layout.Read(volt, feature)!;
        Assert.Equal(1200, v.Raw);
        Assert.Equal(12.0, HidPowerDeviceDriver.ScaleRaw(v.Raw, v.UnitExponent, HidPowerDeviceDriver.Quantity.BatteryVoltage), 2);
        Assert.Equal(90, layout.Read(layout.Fields.First(f => f.Key == "charge"), feature)!.Raw);

        byte[] input = [0x02, 0b10];                  // ACPresent = 0, Discharging = 1 → on battery
        Assert.Equal(0, layout.Read(layout.Fields.First(f => f.Key == "ac_present"), input)!.Raw);
        Assert.Equal(1, layout.Read(layout.Fields.First(f => f.Key == "discharging"), input)!.Raw);
    }

    [Theory]
    [InlineData(0x05u, 1, 5)]
    [InlineData(0x0Eu, 1, -2)]     // 4-bit two's complement nibble (HID spec)
    [InlineData(0xFEu, 1, -2)]     // full signed byte (seen on some devices)
    public void Unit_exponent_both_encodings(uint raw, int size, int expected) =>
        Assert.Equal(expected, HidReportDescriptor.UnitExponentOf(raw, size));

    [Fact]
    public void Signed_values_are_sign_extended()
    {
        var f = new HidReportDescriptor.Field(HidReportDescriptor.ReportKind.Feature, 0, 0, 8, 1, false, true, -128, 127, 0, 0,
            [(0x84, 0x36)], []);
        Assert.Equal(-5, HidReportDescriptor.ReadElement(f, [0x00, 0xFB]));
    }

    [Fact]
    public void String_requests_use_the_vendor_language_ids()
    {
        // Q1 = index 3 with 0x0409; BL = index 0xF3, which the vendor (and Windows) send with 0x0408.
        Assert.Equal(((byte)0x03, (ushort)0x0409), LinuxHidDevice.StringRequest(StringDescriptorTransport.WireIndex(0x03)));
        Assert.Equal(((byte)0xF3, (ushort)0x0408), LinuxHidDevice.StringRequest(StringDescriptorTransport.WireIndex(0xF3)));
        Assert.Equal(((byte)0xF4, (ushort)0x0408), LinuxHidDevice.StringRequest(StringDescriptorTransport.WireIndex(0xF4)));
    }

    [Fact]
    public void String_descriptor_header_is_removed_like_on_windows()
    {
        var text = "(230.0 230.0 230.0 012 50.0 13.6 25.0 00001001";
        var utf16 = System.Text.Encoding.Unicode.GetBytes(text);
        var wire = new byte[102];
        wire[0] = (byte)(utf16.Length + 2);
        wire[1] = 0x03;
        utf16.CopyTo(wire, 2);
        var buffer = LinuxHidDevice.StripStringHeader(wire, utf16.Length + 2, StringDescriptorTransport.BufferBytes)!;
        Assert.Equal(StringDescriptorTransport.BufferBytes, buffer.Length);
        Assert.Equal(text, StringDescriptorTransport.Decode(buffer));
        Assert.Null(LinuxHidDevice.StripStringHeader([0x04, 0x02, 0, 0], 4, 100));   // not a string descriptor
    }

    [Fact]
    public void Ioctl_numbers_match_the_kernel_headers()
    {
        Assert.Equal((nuint)0xC0094807, LinuxNative.HidIocGFeature(9));
        Assert.Equal((nuint)0xC009480A, LinuxNative.HidIocGInput(9));
        Assert.Equal(IntPtr.Size == 8 ? (nuint)0xC0185500 : 0xC0105500, LinuxNative.UsbDevFsControl);
    }

    [Fact]
    public void Enumerates_hidraw_and_usb_devices_without_hidraw_from_sysfs()
    {
        if (OperatingSystem.IsWindows()) return;   // symbolic links + realpath: Linux only
        var root = Directory.CreateTempSubdirectory("upsmon-sysfs").FullName;
        try
        {
            var sys = Path.Combine(root, "sys");
            // Richcomm on 1-1, with its HID device and hidraw0, as the kernel lays it out
            var usb1 = Dir(sys, "devices/pci0000:00/usb1/1-1");
            File.WriteAllText(Path.Combine(usb1, "busnum"), "1\n");
            File.WriteAllText(Path.Combine(usb1, "devnum"), "4\n");
            File.WriteAllText(Path.Combine(usb1, "idVendor"), "0925\n");
            File.WriteAllText(Path.Combine(usb1, "idProduct"), "1234\n");
            File.WriteAllText(Path.Combine(usb1, "product"), "UPS USB MON V1.4\n");
            File.WriteAllText(Path.Combine(usb1, "bcdDevice"), "0100\n");
            var itf1 = Dir(usb1, "1-1:1.0");
            File.WriteAllText(Path.Combine(itf1, "bInterfaceClass"), "03\n");
            var hid = Dir(itf1, "0003:0925:1234.0001");
            File.WriteAllText(Path.Combine(hid, "uevent"), "DRIVER=hid-generic\nHID_ID=0003:00000925:00001234\nHID_NAME=UPS USB MON V1.4\nHID_UNIQ=\n");
            File.WriteAllBytes(Path.Combine(hid, "report_descriptor"), VendorBridge);
            var node = Dir(hid, "hidraw/hidraw0");
            File.CreateSymbolicLink(Path.Combine(node, "device"), "../../../0003:0925:1234.0001");
            Directory.CreateDirectory(Path.Combine(sys, "class/hidraw"));
            File.CreateSymbolicLink(Path.Combine(sys, "class/hidraw/hidraw0"), "../../devices/pci0000:00/usb1/1-1/1-1:1.0/0003:0925:1234.0001/hidraw/hidraw0");

            // MEC0003 on 1-2 whose HID interface was taken by another program: no hidraw node
            var usb2 = Dir(sys, "devices/pci0000:00/usb1/1-2");
            File.WriteAllText(Path.Combine(usb2, "busnum"), "1\n");
            File.WriteAllText(Path.Combine(usb2, "devnum"), "5\n");
            File.WriteAllText(Path.Combine(usb2, "idVendor"), "0001\n");
            File.WriteAllText(Path.Combine(usb2, "idProduct"), "0000\n");
            File.WriteAllText(Path.Combine(usb2, "product"), "MEC0003\n");
            File.WriteAllText(Path.Combine(Dir(usb2, "1-2:1.0"), "bInterfaceClass"), "03\n");
            Directory.CreateDirectory(Path.Combine(sys, "bus/usb/devices"));
            File.CreateSymbolicLink(Path.Combine(sys, "bus/usb/devices/1-1"), "../../../devices/pci0000:00/usb1/1-1");
            File.CreateSymbolicLink(Path.Combine(sys, "bus/usb/devices/1-2"), "../../../devices/pci0000:00/usb1/1-2");

            var list = LinuxHidEnumerator.Enumerate(sys, "/dev");
            Assert.Equal(2, list.Count);

            var rc = list[0];
            Assert.Equal("/dev/hidraw0", rc.Path);
            Assert.Equal("0925:1234", rc.VidPid);
            Assert.Equal("UPS USB MON V1.4", rc.Product);
            Assert.Null(rc.SerialNumber);
            Assert.Equal(0xFF00, rc.UsagePage);
            Assert.Equal(65, rc.OutputReportLength);
            Assert.Equal((ushort)0x0100, rc.VersionNumber);
            Assert.Equal("/dev/bus/usb/001/004", LinuxHidEnumerator.UsbfsNodeOf(rc.Path, sys, "/dev"));
            Assert.Contains(MegatecRichcommHidDriver.Id, Detection.AutoDetector.PlanAttempts(rc));

            var mec = list[1];
            Assert.Equal("/dev/bus/usb/001/005", mec.Path);
            Assert.True(LinuxHidEnumerator.IsUsbfsPath(mec.Path));
            Assert.Equal("MEC0003", mec.Product);
            // Matched by VID:PID + product → the string-descriptor driver, which needs no hidraw node.
            var profiles = Profiles.ProfileStore.Load(Path.Combine(root, "none.json"), Path.Combine(root, "none2.json"));
            Assert.Equal(MegatecStringDescriptorDriver.Id, profiles.Find(mec)!.Driver);
            Assert.Equal(MegatecRichcommHidDriver.Id, profiles.Find(rc)!.Driver);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static string Dir(string root, string relative)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(path);
        return path;
    }
}
