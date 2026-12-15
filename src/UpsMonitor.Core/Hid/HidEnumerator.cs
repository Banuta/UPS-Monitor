using System.Runtime.InteropServices;
using System.Text;

namespace UpsMonitor.Core.Hid;

/// <summary>Lists the HID interfaces that are currently present.</summary>
public static class HidEnumerator
{
    public static IReadOnlyList<HidDeviceInfo> Enumerate()
    {
        if (!OperatingSystem.IsWindows()) return Linux.LinuxHidEnumerator.Enumerate();
        var result = new List<HidDeviceInfo>();
        foreach (var path in EnumeratePaths())
        {
            var info = TryDescribe(path);
            if (info is not null) result.Add(info);
        }
        return result;
    }

    internal static IEnumerable<string> EnumeratePaths()
    {
        Native.HidD_GetHidGuid(out var hidGuid);
        var set = Native.SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero,
            Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) yield break;
        try
        {
            for (uint i = 0; ; i++)
            {
                var data = new Native.SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<Native.SP_DEVICE_INTERFACE_DATA>() };
                if (!Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref data)) yield break;

                Native.SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out var required, IntPtr.Zero);
                if (required == 0) continue;
                var buffer = Marshal.AllocHGlobal((int)required);
                try
                {
                    // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W: 8 on x64, 6 on x86
                    Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
                    if (Native.SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, required, out _, IntPtr.Zero))
                    {
                        var path = Marshal.PtrToStringUni(buffer + 4);
                        if (!string.IsNullOrEmpty(path)) yield return path;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }
        finally
        {
            Native.SetupDiDestroyDeviceInfoList(set);
        }
    }

    /// <summary>Opens the interface without read/write access just to read its identity and report sizes.</summary>
    public static HidDeviceInfo? TryDescribe(string path)
    {
        using var handle = Native.CreateFile(path, 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
            IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid) return null;

        var attributes = new Native.HIDD_ATTRIBUTES { Size = Marshal.SizeOf<Native.HIDD_ATTRIBUTES>() };
        if (!Native.HidD_GetAttributes(handle, ref attributes)) return null;

        ushort usagePage = 0, usage = 0;
        int inLen = 0, outLen = 0, featureLen = 0;
        if (Native.HidD_GetPreparsedData(handle, out var preparsed))
        {
            try
            {
                if (Native.HidP_GetCaps(preparsed, out var caps) == Native.HIDP_STATUS_SUCCESS)
                {
                    usagePage = caps.UsagePage;
                    usage = caps.Usage;
                    inLen = caps.InputReportByteLength;
                    outLen = caps.OutputReportByteLength;
                    featureLen = caps.FeatureReportByteLength;
                }
            }
            finally
            {
                Native.HidD_FreePreparsedData(preparsed);
            }
        }

        return new HidDeviceInfo(path, attributes.VendorID, attributes.ProductID,
            ReadString(handle, Native.HidD_GetManufacturerString),
            ReadString(handle, Native.HidD_GetProductString),
            usagePage, usage, inLen, outLen,
            ReadString(handle, Native.HidD_GetSerialNumberString),
            featureLen, attributes.VersionNumber);
    }

    private delegate bool StringGetter(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte[] buffer, int length);

    private static string? ReadString(Microsoft.Win32.SafeHandles.SafeFileHandle handle, StringGetter getter)
    {
        var buffer = new byte[512];
        if (!getter(handle, buffer, buffer.Length)) return null;
        var text = Encoding.Unicode.GetString(buffer);
        var end = text.IndexOf('\0');
        text = end >= 0 ? text[..end] : text;
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }
}
