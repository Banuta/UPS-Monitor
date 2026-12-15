namespace UpsMonitor.Core.Hid;

/// <summary>Static description of a HID interface present on the system.</summary>
public sealed record HidDeviceInfo(
    string Path,
    ushort VendorId,
    ushort ProductId,
    string? Manufacturer,
    string? Product,
    ushort UsagePage,
    ushort Usage,
    int InputReportLength,
    int OutputReportLength,
    string? SerialNumber = null,
    int FeatureReportLength = 0,
    ushort VersionNumber = 0)
{
    public string VidPid => $"{VendorId:X4}:{ProductId:X4}";

    public bool Matches(ushort vendorId, ushort productId) => VendorId == vendorId && ProductId == productId;

    /// <summary>
    /// Windows device instance ID derived from the interface path,
    /// e.g. \\?\hid#vid_0001&amp;pid_0000#7&amp;2095a1&amp;0&amp;0000#{guid} → HID\VID_0001&amp;PID_0000\7&amp;2095A1&amp;0&amp;0000.
    /// </summary>
    public string InstanceId
    {
        get
        {
            if (Path.StartsWith('/')) return Path;   // Linux: /dev/hidrawN or /dev/bus/usb/BBB/DDD
            var p = Path.StartsWith(@"\\?\", StringComparison.Ordinal) ? Path[4..] : Path;
            var brace = p.LastIndexOf("#{", StringComparison.Ordinal);
            if (brace > 0) p = p[..brace];
            return p.Replace('#', '\\').ToUpperInvariant();
        }
    }

    public override string ToString() =>
        $"{VidPid} \"{Manufacturer}\" \"{Product}\" serial=\"{SerialNumber}\" page=0x{UsagePage:X4} in={InputReportLength} out={OutputReportLength} feature={FeatureReportLength}";
}
