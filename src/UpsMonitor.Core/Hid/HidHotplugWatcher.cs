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

    /// <summary>Arguments: true = arrival, false = removal; the device interface path when Windows provides it.</summary>
    public event Action<bool, string?>? Changed;

    public bool IsActive => _handle != IntPtr.Zero;

    public HidHotplugWatcher()
    {
        _callback = OnNotification;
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

    public void Dispose()
    {
        if (_handle != IntPtr.Zero)
        {
            Native.CM_Unregister_Notification(_handle);
            _handle = IntPtr.Zero;
        }
    }
}
