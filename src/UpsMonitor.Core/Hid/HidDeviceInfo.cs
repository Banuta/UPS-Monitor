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
    int OutputReportLength)
{
    public string VidPid => $"{VendorId:X4}:{ProductId:X4}";

    public bool Matches(ushort vendorId, ushort productId) => VendorId == vendorId && ProductId == productId;

    public override string ToString() =>
        $"{VidPid} \"{Manufacturer}\" \"{Product}\" page=0x{UsagePage:X4} in={InputReportLength} out={OutputReportLength}";
}
