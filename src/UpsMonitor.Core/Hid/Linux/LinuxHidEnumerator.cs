using System.Globalization;
using UpsMonitor.Core.Detection;

namespace UpsMonitor.Core.Hid.Linux;

/// <summary>
/// Lists HID interfaces on Linux from sysfs (no root needed: sysfs is world-readable).
/// Two kinds of entries:
///  • /dev/hidrawN – normal case: the kernel's usbhid driver owns the interface (report I/O + USB strings);
///  • /dev/bus/usb/BBB/DDD – a USB device of a known UPS-interface vendor whose HID interface has no hidraw node,
///    usually because another program (NUT) detached the kernel driver. Only USB string requests work then,
///    which is all the "MEC0003"-type interfaces need.
/// </summary>
public static class LinuxHidEnumerator
{
    public static IReadOnlyList<HidDeviceInfo> Enumerate(string sysRoot = "/sys", string devRoot = "/dev")
    {
        var result = new List<HidDeviceInfo>();
        var usbWithHidraw = new HashSet<string>(StringComparer.Ordinal);

        var hidrawClass = Path.Combine(sysRoot, "class", "hidraw");
        if (Directory.Exists(hidrawClass))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(hidrawClass).OrderBy(NaturalKey))
            {
                try
                {
                    var info = DescribeHidraw(entry, devRoot, out var usbDir);
                    if (info is null) continue;
                    result.Add(info);
                    if (usbDir is not null) usbWithHidraw.Add(usbDir);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        var usbDevices = Path.Combine(sysRoot, "bus", "usb", "devices");
        if (Directory.Exists(usbDevices))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(usbDevices).OrderBy(NaturalKey))
            {
                try
                {
                    var dir = LinuxPath.RealPath(entry) ?? entry;
                    if (usbWithHidraw.Contains(dir) || !File.Exists(Path.Combine(dir, "idVendor"))) continue;
                    var vid = Hex(ReadText(Path.Combine(dir, "idVendor")));
                    var pid = Hex(ReadText(Path.Combine(dir, "idProduct")));
                    if (vid is null || pid is null || !DeviceScanner.UpsVendors.ContainsKey(vid.Value)) continue;
                    if (!HasHidInterface(dir)) continue;
                    var node = UsbfsNode(dir, devRoot);
                    if (node is null) continue;
                    result.Add(new HidDeviceInfo(node, vid.Value, pid.Value,
                        ReadText(Path.Combine(dir, "manufacturer")), ReadText(Path.Combine(dir, "product")),
                        0, 0, 0, 0, ReadText(Path.Combine(dir, "serial")), 0,
                        Hex(ReadText(Path.Combine(dir, "bcdDevice"))) ?? 0));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return result;
    }

    /// <summary>True for a path this backend produced for a USB device without hidraw node (strings only).</summary>
    public static bool IsUsbfsPath(string path) => path.Contains("/bus/usb/", StringComparison.Ordinal);

    internal static HidDeviceInfo? DescribeHidraw(string classEntry, string devRoot, out string? usbDir)
    {
        usbDir = null;
        var name = Path.GetFileName(classEntry);
        var hidDir = LinuxPath.RealPath(Path.Combine(classEntry, "device"));
        if (hidDir is null) return null;

        // uevent of the HID device: HID_ID=0003:00000925:00001234, HID_NAME=..., HID_UNIQ=serial
        var uevent = ParseUevent(ReadText(Path.Combine(hidDir, "uevent")));
        if (!uevent.TryGetValue("HID_ID", out var hidId)) return null;
        var parts = hidId.Split(':');
        if (parts.Length != 3) return null;
        var bus = Hex(parts[0]) ?? 0;
        var vid = (ushort)(uint.Parse(parts[1], NumberStyles.HexNumber) & 0xFFFF);
        var pid = (ushort)(uint.Parse(parts[2], NumberStyles.HexNumber) & 0xFFFF);

        var descriptorBytes = ReadBytes(Path.Combine(hidDir, "report_descriptor"));
        var rd = HidReportDescriptor.Parse(descriptorBytes ?? []);

        string? manufacturer = null, product = null, serial = null;
        ushort version = 0;
        if (bus == 0x0003)   // USB: strings come from the USB device two levels up (…/1-1/1-1:1.0/0003:VID:PID.N)
        {
            usbDir = FindUsbDeviceDir(hidDir);
            if (usbDir is not null)
            {
                manufacturer = ReadText(Path.Combine(usbDir, "manufacturer"));
                product = ReadText(Path.Combine(usbDir, "product"));
                serial = ReadText(Path.Combine(usbDir, "serial"));
                version = Hex(ReadText(Path.Combine(usbDir, "bcdDevice"))) ?? 0;
            }
        }
        product ??= uevent.GetValueOrDefault("HID_NAME");
        if (string.IsNullOrWhiteSpace(serial)) serial = uevent.GetValueOrDefault("HID_UNIQ");

        return new HidDeviceInfo(Path.Combine(devRoot, name), vid, pid,
            Blank(manufacturer), Blank(product), rd.UsagePage, rd.Usage,
            rd.ReportLength(HidReportDescriptor.ReportKind.Input),
            rd.ReportLength(HidReportDescriptor.ReportKind.Output),
            Blank(serial),
            rd.ReportLength(HidReportDescriptor.ReportKind.Feature),
            version);
    }

    /// <summary>sysfs directory of the HID device behind /dev/hidrawN (holds report_descriptor and uevent).</summary>
    public static string? HidDirOf(string hidrawPath, string sysRoot = "/sys") =>
        LinuxPath.RealPath(Path.Combine(sysRoot, "class", "hidraw", Path.GetFileName(hidrawPath), "device"));

    /// <summary>usbfs node (/dev/bus/usb/BBB/DDD) of the USB device behind a hidraw node, for control transfers.</summary>
    public static string? UsbfsNodeOf(string hidrawPath, string sysRoot = "/sys", string devRoot = "/dev")
    {
        if (IsUsbfsPath(hidrawPath)) return hidrawPath;
        var hidDir = HidDirOf(hidrawPath, sysRoot);
        var usbDir = hidDir is null ? null : FindUsbDeviceDir(hidDir);
        return usbDir is null ? null : UsbfsNode(usbDir, devRoot);
    }

    internal static string? FindUsbDeviceDir(string hidDir)
    {
        var dir = Path.GetDirectoryName(hidDir);
        for (var i = 0; i < 4 && dir is not null; i++, dir = Path.GetDirectoryName(dir))
            if (File.Exists(Path.Combine(dir, "busnum")) && File.Exists(Path.Combine(dir, "devnum"))) return dir;
        return null;
    }

    private static string? UsbfsNode(string usbDir, string devRoot)
    {
        if (!int.TryParse(ReadText(Path.Combine(usbDir, "busnum")), out var busnum)) return null;
        if (!int.TryParse(ReadText(Path.Combine(usbDir, "devnum")), out var devnum)) return null;
        return Path.Combine(devRoot, "bus", "usb", busnum.ToString("D3"), devnum.ToString("D3"));
    }

    private static bool HasHidInterface(string usbDir)
    {
        foreach (var sub in Directory.EnumerateDirectories(usbDir))
        {
            var cls = ReadText(Path.Combine(sub, "bInterfaceClass"));
            if (cls is not null && Hex(cls) == 0x03) return true;
        }
        return false;
    }

    internal static Dictionary<string, string> ParseUevent(string? text)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (text is null) return map;
        foreach (var line in text.Split('\n'))
        {
            var eq = line.IndexOf('=');
            if (eq > 0) map[line[..eq]] = line[(eq + 1)..].Trim();
        }
        return map;
    }

    private static ushort? Hex(string? s) =>
        s is not null && uint.TryParse(s.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? (ushort)(v & 0xFFFF) : null;

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    internal static string? ReadText(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Reads a whole file until end of file. Not File.ReadAllBytes: sysfs binary attributes such as report_descriptor
    /// announce a fixed size (4096) but return fewer bytes, which File.ReadAllBytes treats as an error.
    /// </summary>
    internal static byte[]? ReadBytes(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 1, FileOptions.None);
            using var ms = new MemoryStream();
            var buffer = new byte[4096];
            int n;
            while ((n = fs.Read(buffer, 0, buffer.Length)) > 0) ms.Write(buffer, 0, n);
            return ms.ToArray();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>hidraw2 before hidraw10.</summary>
    private static string NaturalKey(string path)
    {
        var name = Path.GetFileName(path);
        var digits = new string(name.Reverse().TakeWhile(char.IsDigit).Reverse().ToArray());
        return name[..^digits.Length] + digits.PadLeft(6, '0');
    }
}
