using System.ComponentModel;
using Microsoft.Win32.SafeHandles;

namespace UpsMonitor.Core.Hid;

/// <summary>An opened HID interface with asynchronous report I/O (Windows: hid.dll; Linux: hidraw + usbfs).</summary>
public sealed class HidDevice : IDisposable
{
    private readonly SafeFileHandle? _handle;
    private readonly FileStream? _stream;
    private readonly Linux.LinuxHidDevice? _linux;

    public HidDeviceInfo Info { get; }

    private HidDevice(HidDeviceInfo info, SafeFileHandle handle)
    {
        Info = info;
        _handle = handle;
        _stream = new FileStream(handle, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);
    }

    private HidDevice(HidDeviceInfo info, Linux.LinuxHidDevice linux)
    {
        Info = info;
        _linux = linux;
    }

    /// <summary>Why the last string/feature request failed (Linux only; null on Windows).</summary>
    public string? LastError => _linux?.LastError;

    public static HidDevice Open(HidDeviceInfo info)
    {
        if (!OperatingSystem.IsWindows()) return new HidDevice(info, Linux.LinuxHidDevice.Open(info));
        var handle = Native.CreateFile(info.Path, Native.GENERIC_READ | Native.GENERIC_WRITE,
            Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING,
            Native.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, $"Cannot open HID device {info.VidPid}");
        }
        return new HidDevice(info, handle);
    }

    /// <summary>Writes one output report. <paramref name="report"/> must include the report ID byte.</summary>
    public async Task WriteReportAsync(byte[] report, CancellationToken ct)
    {
        if (report.Length != Info.OutputReportLength)
            throw new ArgumentException($"Report must be {Info.OutputReportLength} bytes", nameof(report));
        if (_linux is not null) await _linux.WriteReportAsync(report, ct).ConfigureAwait(false);
        else await _stream!.WriteAsync(report, ct).ConfigureAwait(false);
    }

    /// <summary>Reads one input report (including the report ID byte).</summary>
    public async Task<byte[]> ReadReportAsync(CancellationToken ct)
    {
        if (_linux is not null) return await _linux.ReadReportAsync(ct).ConfigureAwait(false);
        var buffer = new byte[Info.InputReportLength];
        var read = await _stream!.ReadAsync(buffer, ct).ConfigureAwait(false);
        if (read <= 0) throw new IOException("HID device returned no data (disconnected?)");
        return read == buffer.Length ? buffer : buffer[..read];
    }

    /// <summary>The raw handle, for HidD_* control requests (string descriptors, feature reports).</summary>
    internal SafeFileHandle Handle => _handle ?? throw new PlatformNotSupportedException("Windows HID handle");

    /// <summary>Reads a USB string descriptor (GET_DESCRIPTOR) as raw UTF-16LE bytes, header already removed by Windows.</summary>
    public byte[]? GetIndexedString(int index, int bufferBytes = 102)
    {
        if (_linux is not null) return _linux.GetIndexedString(index, bufferBytes);
        var buffer = new byte[bufferBytes];
        return Native.HidD_GetIndexedString(_handle!, index, buffer, buffer.Length) ? buffer : null;
    }

    public byte[]? GetFeature(byte reportId, int length)
    {
        if (_linux is not null) return _linux.GetFeature(reportId, length);
        var buffer = new byte[length];
        buffer[0] = reportId;
        return Native.HidD_GetFeature(_handle!, buffer, buffer.Length) ? buffer : null;
    }

    public byte[]? GetInputReport(byte reportId, int length)
    {
        if (_linux is not null) return _linux.GetInputReport(reportId, length);
        var buffer = new byte[length];
        buffer[0] = reportId;
        return Native.HidD_GetInputReport(_handle!, buffer, buffer.Length) ? buffer : null;
    }

    public void Dispose()
    {
        _linux?.Dispose();
        _stream?.Dispose();
        _handle?.Dispose();
    }
}
