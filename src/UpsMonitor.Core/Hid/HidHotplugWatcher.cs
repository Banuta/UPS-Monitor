using System.Runtime.InteropServices;

namespace UpsMonitor.Core.Hid;

/// <summary>
/// Raises <see cref="Changed"/> as soon as a HID interface is plugged in or removed, using the Windows
/// Plug and Play notification API (works in a Windows service, no window needed).
/// </summary>
public sealed class HidHotplugWatcher : IDisposable
{
    private readonly Native.CM_NOTIFY_CALLBACK _callback;   // kept alive while registered
    private IntPtr _handle;
    private readonly List<FileSystemWatcher> _linuxWatchers = [];

    /// <summary>Arguments: true = arrival, false = removal; the device interface path when Windows provides it.</summary>
    public event Action<bool, string?>? Changed;

    public bool IsActive => _handle != IntPtr.Zero || _linuxWatchers.Count > 0;

    public HidHotplugWatcher()
    {
        _callback = OnNotification;
        if (!OperatingSystem.IsWindows())
        {
            // Linux: udev creates/removes /dev/hidrawN and /dev/bus/usb/BBB/DDD at once; inotify reports it.
            Watch("/dev", "hidraw*", false);
            Watch("/dev/bus/usb", "*", true);
            return;
        }
        Native.HidD_GetHidGuid(out var hidGuid);
        var filter = new Native.CM_NOTIFY_FILTER
        {
            cbSize = 416,
            FilterType = Native.CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE,
            ClassGuid = hidGuid,
        };
        if (Native.CM_Register_Notification(ref filter, IntPtr.Zero, _callback, out var handle) == Native.CR_SUCCESS)
            _handle = handle;
    }

    private int OnNotification(IntPtr hNotify, IntPtr context, int action, IntPtr eventData, int eventDataSize)
    {
        if (action is Native.CM_NOTIFY_ACTION_DEVICEINTERFACEARRIVAL or Native.CM_NOTIFY_ACTION_DEVICEINTERFACEREMOVAL)
        {
            string? path = null;
            // CM_NOTIFY_EVENT_DATA: FilterType(4) Reserved(4) ClassGuid(16) SymbolicLink[ANYSIZE]
            if (eventData != IntPtr.Zero && eventDataSize > 24)
                path = Marshal.PtrToStringUni(eventData + 24);
            var arrival = action == Native.CM_NOTIFY_ACTION_DEVICEINTERFACEARRIVAL;
            // Never block or unregister inside the callback: hand the work to the thread pool.
            ThreadPool.QueueUserWorkItem(_ => Changed?.Invoke(arrival, path));
        }
        return 0;   // ERROR_SUCCESS
    }

    private void Watch(string dir, string filter, bool recursive)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            var w = new FileSystemWatcher(dir, filter) { IncludeSubdirectories = recursive, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
            w.Created += (_, e) => ThreadPool.QueueUserWorkItem(_ => Changed?.Invoke(true, e.FullPath));
            w.Deleted += (_, e) => ThreadPool.QueueUserWorkItem(_ => Changed?.Invoke(false, e.FullPath));
            w.EnableRaisingEvents = true;
            _linuxWatchers.Add(w);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            // No notifications: the engine falls back to its periodic scan.
        }
    }

    public void Dispose()
    {
        foreach (var w in _linuxWatchers) w.Dispose();
        _linuxWatchers.Clear();
        if (_handle != IntPtr.Zero)
        {
            Native.CM_Unregister_Notification(_handle);
            _handle = IntPtr.Zero;
        }
    }
}
