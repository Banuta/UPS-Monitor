using System.IO.Pipes;
using System.Text;
using UpsMonitor.Core.Engine;

namespace UpsMonitor.Core.Ipc;

/// <summary>Connects to the UPS Monitor service and receives its state.</summary>
public sealed class PipeClient : IAsyncDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly StreamWriter _writer;
    private readonly StreamReader _reader;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private Task? _readLoop;

    private PipeClient(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
        _writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        _reader = new StreamReader(pipe, Encoding.UTF8);
    }

    public event Action<MonitorSnapshot>? SnapshotReceived;
    public event Action<UpsEvent>? EventReceived;
    public event Action<IReadOnlyList<UpsEvent>>? EventsReceived;
    public event Action? Disconnected;

    /// <summary>Returns null if the service is not running.</summary>
    public static async Task<PipeClient?> TryConnectAsync(TimeSpan timeout, CancellationToken ct)
    {
        var pipe = new NamedPipeClientStream(".", AppPaths.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync((int)timeout.TotalMilliseconds, ct).ConfigureAwait(false);
            return new PipeClient(pipe);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            return null;
        }
    }

    public void Start() => _readLoop ??= Task.Run(ReadLoopAsync);

    public Task CancelShutdownAsync() => SendAsync(new IpcMessage { Type = IpcMessage.Types.CancelShutdown });

    public Task RequestEventsAsync() => SendAsync(new IpcMessage { Type = IpcMessage.Types.GetEvents });

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<Model.UpsCommandResult>> _pending = new();

    /// <summary>Asks the service to send a command the user confirmed; waits for its result.</summary>
    public async Task<Model.UpsCommandResult> SendCommandAsync(string upsId, Model.UpsCommand command, TimeSpan timeout)
    {
        var id = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<Model.UpsCommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await SendAsync(new IpcMessage { Type = IpcMessage.Types.Command, UpsId = upsId, Command = command, RequestId = id }).ConfigureAwait(false);
            var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout)).ConfigureAwait(false);
            return done == tcs.Task ? tcs.Task.Result : new Model.UpsCommandResult(false, "Serviciul nu a răspuns la timp.");
        }
        finally { _pending.TryRemove(id, out _); }
    }

    private async Task SendAsync(IpcMessage message)
    {
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _writer.WriteLineAsync(message.ToLine()).ConfigureAwait(false);
        }
        catch (IOException) { }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var line = await _reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                if (line is null) break;
                var msg = IpcMessage.FromLine(line);
                switch (msg?.Type)
                {
                    case IpcMessage.Types.Snapshot when msg.Snapshot is not null:
                        SnapshotReceived?.Invoke(msg.Snapshot);
                        break;
                    case IpcMessage.Types.Event when msg.Event is not null:
                        EventReceived?.Invoke(msg.Event);
                        break;
                    case IpcMessage.Types.Events when msg.Events is not null:
                        EventsReceived?.Invoke(msg.Events);
                        break;
                    case IpcMessage.Types.CommandResult when msg.RequestId is not null && msg.Result is not null:
                        if (_pending.TryGetValue(msg.RequestId, out var tcs)) tcs.TrySetResult(msg.Result);
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        if (!_cts.IsCancellationRequested) Disconnected?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        await _pipe.DisposeAsync().ConfigureAwait(false);
        if (_readLoop is not null)
        {
            try { await _readLoop.ConfigureAwait(false); } catch { }
        }
        _cts.Dispose();
        _writeLock.Dispose();
    }
}
