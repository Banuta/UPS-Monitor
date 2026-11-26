using System.Text.Json;
using UpsMonitor.Core.Engine;

namespace UpsMonitor.Core.Ipc;

/// <summary>
/// One JSON line exchanged over the named pipe between the service and the tray app.
/// Server → client: "snapshot", "event", "events". Client → server: "cancelShutdown", "getEvents".
/// </summary>
public sealed record IpcMessage
{
    public string Type { get; init; } = "";
    public MonitorSnapshot? Snapshot { get; init; }
    public UpsEvent? Event { get; init; }
    public List<UpsEvent>? Events { get; init; }
    /// <summary>"command" / "commandResult": which UPS, which command, a request id to match the answer.</summary>
    public string? UpsId { get; init; }
    public Model.UpsCommand? Command { get; init; }
    public string? RequestId { get; init; }
    public Model.UpsCommandResult? Result { get; init; }

    public static class Types
    {
        public const string Command = "command";
        public const string CommandResult = "commandResult";
        public const string Snapshot = "snapshot";
        public const string Event = "event";
        public const string Events = "events";
        public const string CancelShutdown = "cancelShutdown";
        public const string GetEvents = "getEvents";
    }

    public string ToLine() => JsonSerializer.Serialize(this, Profiles.ProfileCatalog.JsonOptions).Replace("\r", "").Replace("\n", "");

    public static IpcMessage? FromLine(string line)
    {
        try { return JsonSerializer.Deserialize<IpcMessage>(line, Profiles.ProfileCatalog.JsonOptions); }
        catch (JsonException) { return null; }
    }
}
