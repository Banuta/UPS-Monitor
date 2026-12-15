using System.Runtime.InteropServices;

namespace UpsMonitor.Core.Hid.Linux;

/// <summary>libc calls used for /dev/hidraw* and /dev/bus/usb/* (no extra library needed: no libusb, no hidapi).</summary>
internal static unsafe class LinuxNative
{
    public const int O_RDONLY = 0, O_RDWR = 2, O_NONBLOCK = 0x800, O_CLOEXEC = 0x80000;
    public const short POLLIN = 0x1, POLLOUT = 0x4, POLLERR = 0x8, POLLHUP = 0x10, POLLNVAL = 0x20;
    public const int EINTR = 4, EAGAIN = 11, EACCES = 13, EPERM = 1, ENOENT = 2, ENODEV = 19, EBUSY = 16;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int fd;
        public short events;
        public short revents;
    }

    /// <summary>struct usbdevfs_ctrltransfer (24 bytes on 64-bit, 16 on 32-bit: the pointer is naturally aligned).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct UsbCtrlTransfer
    {
        public byte bRequestType;
        public byte bRequest;
        public ushort wValue;
        public ushort wIndex;
        public ushort wLength;
        public uint timeout;   // ms
        public IntPtr data;
    }

    [DllImport("libc", SetLastError = true, EntryPoint = "open")]
    public static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", SetLastError = true, EntryPoint = "close")]
    public static extern int Close(int fd);

    [DllImport("libc", SetLastError = true, EntryPoint = "read")]
    public static extern nint Read(int fd, byte* buffer, nuint count);

    [DllImport("libc", SetLastError = true, EntryPoint = "write")]
    public static extern nint Write(int fd, byte* buffer, nuint count);

    [DllImport("libc", SetLastError = true, EntryPoint = "poll")]
    public static extern int Poll(PollFd* fds, nuint nfds, int timeoutMs);

    [DllImport("libc", SetLastError = true, EntryPoint = "ioctl")]
    public static extern int Ioctl(int fd, nuint request, void* arg);

    // ---- ioctl numbers (asm-generic layout, used by x86, x86-64, ARM and ARM64) ----
    private const uint IOC_WRITE = 1, IOC_READ = 2;

    private static nuint Ioc(uint dir, uint type, uint nr, uint size) =>
        (nuint)((dir << 30) | (size << 16) | (type << 8) | nr);

    /// <summary>HIDIOCGFEATURE(len): read a feature report; buffer[0] = report ID (0 when the device has none).</summary>
    public static nuint HidIocGFeature(int length) => Ioc(IOC_WRITE | IOC_READ, 'H', 0x07, (uint)length);

    /// <summary>HIDIOCGINPUT(len): read an input report on request (kernel 5.11+).</summary>
    public static nuint HidIocGInput(int length) => Ioc(IOC_WRITE | IOC_READ, 'H', 0x0A, (uint)length);

    /// <summary>USBDEVFS_CONTROL: a control transfer on endpoint 0.</summary>
    public static nuint UsbDevFsControl => Ioc(IOC_WRITE | IOC_READ, 'U', 0, (uint)sizeof(UsbCtrlTransfer));

    public static string ErrorText(int errno) => errno switch
    {
        EACCES or EPERM => "acces refuzat (rulați ca root / prin serviciu, sau instalați regulile udev din pachet)",
        ENOENT => "dispozitivul nu mai există",
        ENODEV => "dispozitivul a fost deconectat",
        EBUSY => "dispozitivul este folosit de alt program (de ex. NUT)",
        _ => $"eroare sistem {errno} ({Marshal.GetPInvokeErrorMessage(errno)})",
    };
}

public static class LinuxPath
{
    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true, EntryPoint = "realpath")]
    private static extern IntPtr RealPathNative([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string path, IntPtr resolved);

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "free")]
    private static extern void Free(IntPtr p);

    /// <summary>Canonical path with every symbolic link resolved (sysfs is made of links), or null.</summary>
    public static string? RealPath(string path)
    {
        var p = RealPathNative(path, IntPtr.Zero);
        if (p == IntPtr.Zero) return null;
        try { return System.Runtime.InteropServices.Marshal.PtrToStringUTF8(p); }
        finally { Free(p); }
    }
}

public static class LinuxAccess
{
    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true, EntryPoint = "access")]
    private static extern int AccessNative([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string path, int mode);

    /// <summary>True when the current user may open the device node for reading and writing.</summary>
    public static bool CanReadWrite(string path) => AccessNative(path, 4 | 2) == 0;
}
