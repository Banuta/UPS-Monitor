using UpsMonitor.Core.Model;

namespace UpsMonitor.Core.Engine;

public sealed record ShutdownInfo
{
    public bool Pending { get; init; }
    public DateTimeOffset? Deadline { get; init; }
    public string? Reason { get; init; }
    public bool CancelledByUser { get; init; }
    public bool DryRun { get; init; }

    public static readonly ShutdownInfo None = new();
}

/// <summary>Full monitor state sent to user interfaces.</summary>
public sealed record MonitorSnapshot
{
    public DateTimeOffset Time { get; init; } = DateTimeOffset.Now;
    public IReadOnlyList<UpsState> Ups { get; init; } = [];
    /// <summary>Possible UPS devices that are being identified or could not be recognized.</summary>
    public IReadOnlyList<UnknownDevice> UnknownDevices { get; init; } = [];
    /// <summary>True when USB plug/unplug notifications are active (otherwise only periodic scanning).</summary>
    public bool HotplugActive { get; init; }
    public ShutdownInfo Shutdown { get; init; } = ShutdownInfo.None;
}

public enum UpsEventKind
{
    Info,
    Connected,
    Disconnected,
    NoResponse,
    PowerRestored,
    PowerFailed,
    BatteryLow,
    UpsFault,
    ShutdownScheduled,
    ShutdownCancelled,
    ShutdownExecuted,
}

public sealed record UpsEvent(DateTimeOffset Time, string? UpsId, UpsEventKind Kind, string Message);
