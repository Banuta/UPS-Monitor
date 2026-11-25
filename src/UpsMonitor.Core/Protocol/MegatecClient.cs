using System.Text;
using System.Threading.Channels;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Transport;

namespace UpsMonitor.Core.Protocol;

/// <summary>
/// Megatec request/response client over a byte transport.
/// Only read-only queries are exposed (Q1, F, I). Control commands are intentionally not available here.
/// </summary>
public sealed class MegatecClient
{
    private readonly ChannelReader<byte[]> _input;
    private readonly Func<ReadOnlyMemory<byte>, CancellationToken, Task> _send;
    private readonly StringBuilder _line = new();
    private readonly Queue<string> _pendingLines = new();
    private readonly SemaphoreSlim _lock = new(1, 1);

    public MegatecClient(ChannelReader<byte[]> input, Func<ReadOnlyMemory<byte>, CancellationToken, Task> send)
    {
        _input = input;
        _send = send;
    }

    public MegatecClient(RichcommHidUart uart) : this(uart.Received, uart.SendAsync) { }

    public async Task<UpsReading?> QueryStatusAsync(TimeSpan timeout, CancellationToken ct)
    {
        var line = await QueryAsync("Q1\r", '(', timeout, ct).ConfigureAwait(false);
        return line is null ? null : MegatecParser.ParseQ1(line);
    }

    public async Task<UpsRating?> QueryRatingAsync(TimeSpan timeout, CancellationToken ct)
    {
        var line = await QueryAsync("F\r", '#', timeout, ct).ConfigureAwait(false);
        return line is null ? null : MegatecParser.ParseF(line);
    }

    public Task<string?> QueryInfoAsync(TimeSpan timeout, CancellationToken ct) =>
        QueryAsync("I\r", '#', timeout, ct);

    /// <summary>Sends a query and waits for the first reply line that starts with <paramref name="prefix"/>.</summary>
    internal async Task<string?> QueryAsync(string command, char prefix, TimeSpan timeout, CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            DrainStale();
            await _send(Encoding.ASCII.GetBytes(command), ct).ConfigureAwait(false);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            try
            {
                while (true)
                {
                    while (_pendingLines.Count > 0)
                    {
                        var candidate = _pendingLines.Dequeue();
                        var idx = candidate.IndexOf(prefix);
                        if (idx >= 0) return candidate[idx..];
                    }
                    var chunk = await _input.ReadAsync(cts.Token).ConfigureAwait(false);
                    Feed(chunk);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return null;   // timeout
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Drops replies to earlier queries that arrived late, so they are not mistaken for this one.</summary>
    private void DrainStale()
    {
        while (_input.TryRead(out var chunk)) Feed(chunk);
        _pendingLines.Clear();
        _line.Clear();
    }

    private void Feed(byte[] chunk)
    {
        foreach (var b in chunk)
        {
            if (b == '\r')
            {
                var text = _line.ToString().Trim();
                _line.Clear();
                if (text.Length > 0) _pendingLines.Enqueue(text);
            }
            else if (b >= 0x20 && b < 0x7F)
            {
                if (_line.Length < 256) _line.Append((char)b);
            }
        }
    }
}
