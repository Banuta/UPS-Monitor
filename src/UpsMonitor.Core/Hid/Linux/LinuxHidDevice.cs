using System.Runtime.InteropServices;

namespace UpsMonitor.Core.Hid.Linux;

/// <summary>
/// One HID interface on Linux.
///  • Reports go through /dev/hidrawN. Linux leaves out the report-ID byte when the device has no numbered reports;
///    it is added back here so the drivers see exactly the Windows layout (byte 0 = report ID).
///  • USB string descriptors (the "MEC0003" protocol) are read with a control transfer on /dev/bus/usb/BBB/DDD.
///    This does not need the interface: it works while the kernel's usbhid driver (or even NUT) holds it.
///    Language ID as Windows sends it for HidD_GetIndexedString: 0x0409, or 0x0408 for indices the vendor
///    software passes as negative numbers (see StringDescriptorTransport.WireIndex).
/// </summary>
internal sealed unsafe class LinuxHidDevice : IDisposable
{
    private readonly HidDeviceInfo _info;
    private readonly string? _usbfsNode;
    private readonly bool _prependReportId;
    private int _fd = -1;
    private int _usbFd = -1;
    private readonly object _usbLock = new();
    private volatile bool _disposed;

    public string? LastError { get; private set; }

    private LinuxHidDevice(HidDeviceInfo info, int fd, string? usbfsNode, bool prependReportId)
    {
        _info = info;
        _fd = fd;
        _usbfsNode = usbfsNode;
        _prependReportId = prependReportId;
    }

    public static LinuxHidDevice Open(HidDeviceInfo info)
    {
        if (LinuxHidEnumerator.IsUsbfsPath(info.Path))
        {
            // No hidraw node: strings only (reports would need the interface, which another driver holds).
            return new LinuxHidDevice(info, -1, info.Path, false);
        }

        var fd = LinuxNative.Open(info.Path, LinuxNative.O_RDWR | LinuxNative.O_NONBLOCK | LinuxNative.O_CLOEXEC);
        if (fd < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            throw new IOException($"Nu pot deschide {info.Path} ({info.VidPid}): {LinuxNative.ErrorText(errno)}");
        }
        var hidDir = LinuxHidEnumerator.HidDirOf(info.Path);
        var descriptor = hidDir is null ? null : LinuxHidEnumerator.ReadBytes(Path.Combine(hidDir, "report_descriptor"));
        var usesIds = descriptor is not null && HidReportDescriptor.Parse(descriptor).UsesReportIds;
        return new LinuxHidDevice(info, fd, LinuxHidEnumerator.UsbfsNodeOf(info.Path), !usesIds);
    }

    private int ReportFd => _fd >= 0 ? _fd
        : throw new NotSupportedException("Interfața HID a acestui UPS este ocupată de alt program sau driver (de ex. NUT): " +
                                          "sunt disponibile doar interogările prin texte USB.");

    public Task WriteReportAsync(byte[] report, CancellationToken ct) => Task.Run(() =>
    {
        var fd = ReportFd;
        var deadline = Environment.TickCount64 + 2000;
        fixed (byte* p = report)
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var n = LinuxNative.Write(fd, p, (nuint)report.Length);
                if (n >= 0) return;
                var errno = Marshal.GetLastPInvokeError();
                if (errno is not (LinuxNative.EAGAIN or LinuxNative.EINTR))
                    throw new IOException($"Scriere eșuată pe {_info.Path}: {LinuxNative.ErrorText(errno)}");
                if (Environment.TickCount64 > deadline) throw new TimeoutException("Interfața USB nu acceptă date");
                WaitFor(fd, LinuxNative.POLLOUT, 100);
            }
        }
    }, ct);

    public Task<byte[]> ReadReportAsync(CancellationToken ct) => Task.Run(() =>
    {
        var fd = ReportFd;
        var length = Math.Max(_info.InputReportLength, 2);
        var buffer = new byte[length + 1];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (_disposed) throw new ObjectDisposedException(nameof(LinuxHidDevice));
            var ready = WaitFor(fd, LinuxNative.POLLIN, 200);
            if (!ready) continue;
            nint n;
            fixed (byte* p = buffer)
            {
                // Without numbered reports the data has no ID byte: read it after a 0 so byte 0 = report ID, as on Windows.
                n = _prependReportId ? LinuxNative.Read(fd, p + 1, (nuint)(buffer.Length - 1)) : LinuxNative.Read(fd, p, (nuint)buffer.Length);
            }
            if (n < 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                if (errno is LinuxNative.EAGAIN or LinuxNative.EINTR) continue;
                throw new IOException($"Citire eșuată pe {_info.Path}: {LinuxNative.ErrorText(errno)}");
            }
            if (n == 0) throw new IOException("HID device returned no data (disconnected?)");
            var total = (int)n + (_prependReportId ? 1 : 0);
            buffer[0] = _prependReportId ? (byte)0 : buffer[0];
            var result = new byte[Math.Max(total, _info.InputReportLength)];
            Array.Copy(buffer, result, Math.Min(total, result.Length));
            return result;
        }
    }, ct);

    /// <returns>false on timeout; throws when the device is gone.</returns>
    private static bool WaitFor(int fd, short events, int timeoutMs)
    {
        var pfd = new LinuxNative.PollFd { fd = fd, events = events };
        var r = LinuxNative.Poll(&pfd, 1, timeoutMs);
        if (r < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            if (errno == LinuxNative.EINTR) return false;
            throw new IOException($"poll: {LinuxNative.ErrorText(errno)}");
        }
        if (r == 0) return false;
        if ((pfd.revents & (LinuxNative.POLLHUP | LinuxNative.POLLERR | LinuxNative.POLLNVAL)) != 0 && (pfd.revents & events) == 0)
            throw new IOException("Dispozitivul HID a fost deconectat");
        return true;
    }

    public byte[]? GetFeature(byte reportId, int length) => GetReport(LinuxNative.HidIocGFeature(length), reportId, length);

    public byte[]? GetInputReport(byte reportId, int length) => GetReport(LinuxNative.HidIocGInput(length), reportId, length);

    private byte[]? GetReport(nuint request, byte reportId, int length)
    {
        if (_fd < 0 || length <= 0) return null;
        var buffer = new byte[length];
        buffer[0] = reportId;
        int r;
        fixed (byte* p = buffer) r = LinuxNative.Ioctl(_fd, request, p);
        if (r < 0)
        {
            LastError = LinuxNative.ErrorText(Marshal.GetLastPInvokeError());
            return null;
        }
        return buffer;
    }

    /// <summary>
    /// GET_DESCRIPTOR(string) like Windows' HidD_GetIndexedString: returns <paramref name="bufferBytes"/> bytes of UTF-16LE text
    /// (descriptor header removed), or null. A negative index is the vendor's sign-extended byte: sent with langid 0x0408.
    /// </summary>
    public byte[]? GetIndexedString(int index, int bufferBytes)
    {
        var (stringIndex, langId) = StringRequest(index);
        var wLength = (ushort)Math.Min(bufferBytes + 2, 255);
        var data = new byte[wLength];
        lock (_usbLock)
        {
            if (_usbFd < 0)
            {
                if (_usbfsNode is null) { LastError = "nodul USB al dispozitivului nu a fost găsit"; return null; }
                _usbFd = LinuxNative.Open(_usbfsNode, LinuxNative.O_RDWR | LinuxNative.O_CLOEXEC);
                if (_usbFd < 0)
                {
                    LastError = $"{_usbfsNode}: {LinuxNative.ErrorText(Marshal.GetLastPInvokeError())}";
                    return null;
                }
            }
            int n;
            fixed (byte* p = data)
            {
                var ctrl = new LinuxNative.UsbCtrlTransfer
                {
                    bRequestType = 0x80,              // device-to-host, standard, device
                    bRequest = 0x06,                  // GET_DESCRIPTOR
                    wValue = (ushort)(0x0300 | stringIndex),
                    wIndex = langId,
                    wLength = wLength,
                    timeout = 1000,
                    data = (IntPtr)p,
                };
                n = LinuxNative.Ioctl(_usbFd, LinuxNative.UsbDevFsControl, &ctrl);
            }
            if (n < 0)
            {
                LastError = LinuxNative.ErrorText(Marshal.GetLastPInvokeError());
                return null;
            }
            return StripStringHeader(data, n, bufferBytes);
        }
    }

    internal static (byte Index, ushort LangId) StringRequest(int index) =>
        index < 0 ? ((byte)(index & 0xFF), (ushort)0x0408) : ((byte)index, (ushort)0x0409);

    /// <summary>A string descriptor is [bLength, 0x03, UTF-16LE…]; Windows hands back only the text part.</summary>
    internal static byte[]? StripStringHeader(byte[] data, int received, int bufferBytes)
    {
        if (received < 2 || data[1] != 0x03) return null;
        var length = Math.Min(Math.Min(received, data[0] == 0 ? received : data[0]), data.Length) - 2;
        var result = new byte[bufferBytes];
        Array.Copy(data, 2, result, 0, Math.Clamp(length, 0, bufferBytes));
        return result;
    }

    public void Dispose()
    {
        _disposed = true;
        var fd = Interlocked.Exchange(ref _fd, -1);
        if (fd >= 0) LinuxNative.Close(fd);
        lock (_usbLock)
        {
            if (_usbFd >= 0) LinuxNative.Close(_usbFd);
            _usbFd = -1;
        }
    }
}
