using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Channels;
using UpsMonitor.Core.Engine;

namespace UpsMonitor.Core.Ipc;

/// <summary>
/// Publishes the engine state to local clients (tray apps of any logged-on user) over a named pipe.
/// Clients may request the event list, cancel a pending shutdown, and send a UPS command the user confirmed.
/// </summary>
public sealed class PipeServer
{
    private readonly MonitorEngine _engine;

    public PipeServer(MonitorEngine engine) => _engine = engine;

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = CreatePipe();
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            _ = Task.Run(() => ServeClientAsync(pipe, ct), ct);
        }
    }

    private static NamedPipeServerStream CreatePipe()
    {
        if (OperatingSystem.IsWindows())
            return NamedPipeServerStreamAcl.Create(AppPaths.PipeName, PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous,
                0, 0, CreateSecurity());

        // Linux: a Unix socket at an absolute path. Same access as on Windows: every local user may connect
        // (read the state, cancel a pending shutdown, send a command they confirmed).
        var pipe = new NamedPipeServerStream(AppPaths.PipeName, PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        try
        {
            File.SetUnixFileMode(AppPaths.PipeName, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return pipe;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static PipeSecurity CreateSecurity()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }

    private async Task ServeClientAsync(NamedPipeServerStream pipe, CancellationToken serverCt)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
        var outbox = Channel.CreateBounded<IpcMessage>(new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropOldest });
        void OnSnapshot(MonitorSnapshot s) => outbox.Writer.TryWrite(new IpcMessage { Type = IpcMessage.Types.Snapshot, Snapshot = s });
        void OnEvent(UpsEvent e) => outbox.Writer.TryWrite(new IpcMessage { Type = IpcMessage.Types.Event, Event = e });

        _engine.SnapshotChanged += OnSnapshot;
        _engine.EventRaised += OnEvent;
        try
        {
            await using (pipe)
            {
                var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                var reader = new StreamReader(pipe, Encoding.UTF8);

                outbox.Writer.TryWrite(new IpcMessage { Type = IpcMessage.Types.Snapshot, Snapshot = _engine.Snapshot });
                outbox.Writer.TryWrite(new IpcMessage { Type = IpcMessage.Types.Events, Events = _engine.RecentEvents(200).ToList() });

                var readTask = Task.Run(async () =>
                {
                    while (!cts.IsCancellationRequested)
                    {
                        var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
                        if (line is null) break;
                        var msg = IpcMessage.FromLine(line);
                        switch (msg?.Type)
                        {
                            case IpcMessage.Types.CancelShutdown:
                                _engine.CancelShutdown();
                                break;
                            case IpcMessage.Types.Command when msg.UpsId is not null && msg.Command is { } command:
                                // Confirmed by the user in the tray app; the engine journals it.
                                var request = msg;
                                _ = Task.Run(async () =>
                                {
                                    Model.UpsCommandResult result;
                                    try { result = await _engine.ExecuteCommandAsync(request.UpsId!, command, cts.Token).ConfigureAwait(false); }
                                    catch (OperationCanceledException) { return; }   // client disconnected
                                    catch (Exception ex) { result = new Model.UpsCommandResult(false, ex.Message); }
                                    outbox.Writer.TryWrite(new IpcMessage { Type = IpcMessage.Types.CommandResult, RequestId = request.RequestId, Result = result });
                                }, CancellationToken.None);
                                break;
                            case IpcMessage.Types.GetEvents:
                                outbox.Writer.TryWrite(new IpcMessage { Type = IpcMessage.Types.Events, Events = _engine.RecentEvents(200).ToList() });
                                break;
                        }
                    }
                    cts.Cancel();
                }, cts.Token);

                try
                {
                    await foreach (var msg in outbox.Reader.ReadAllAsync(cts.Token).ConfigureAwait(false))
                        await writer.WriteLineAsync(msg.ToLine().AsMemory(), cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (IOException) { }

                cts.Cancel();
                try { await readTask.ConfigureAwait(false); } catch { }
            }
        }
        finally
        {
            _engine.SnapshotChanged -= OnSnapshot;
            _engine.EventRaised -= OnEvent;
        }
    }
}
