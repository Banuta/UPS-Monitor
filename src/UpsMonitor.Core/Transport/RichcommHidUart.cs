using System.Security.Cryptography;
using System.Threading.Channels;
using UpsMonitor.Core.Hid;

namespace UpsMonitor.Core.Transport;

/// <summary>
/// USB-HID to UART bridge used by Richcomm UPS interfaces (seen as 0925:1234 and 0665:5161).
/// Report layout after the report-ID byte (see docs/PROTOCOL.md):
///   OUT 0x80, 500000/baud      set UART speed
///   OUT 0xA0|len, data...      send len (&lt;= 32) bytes on the UART
///   IN  0x80|len(+0x40), data  bytes received on the UART (len = b0 &amp; 0x3F)
/// Unused output bytes are filled with random data: the bridge ignores a report identical to the previous one.
/// </summary>
public sealed class RichcommHidUart : IAsyncDisposable
{
    public const int MaxChunk = 32;

    private readonly HidDevice _device;
    private readonly Channel<byte[]> _received = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private Task? _readLoop;

    public RichcommHidUart(HidDevice device) => _device = device;

    /// <summary>Set when the read loop stopped because of an I/O error (device unplugged or wedged).</summary>
    public Exception? Fault { get; private set; }

    /// <summary>UART byte chunks received from the UPS.</summary>
    public ChannelReader<byte[]> Received => _received.Reader;

    public void Start() => _readLoop ??= Task.Run(ReadLoopAsync);

    public Task SetBaudAsync(int baud, CancellationToken ct) =>
        WriteFramedAsync([0x80, (byte)Math.Clamp(500000 / baud, 1, 255)], ct);

    public async Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        for (var offset = 0; offset < data.Length; offset += MaxChunk)
        {
            var chunk = data.Slice(offset, Math.Min(MaxChunk, data.Length - offset));
            var payload = new byte[1 + chunk.Length];
            payload[0] = (byte)(0xA0 | chunk.Length);
            chunk.CopyTo(payload.AsMemory(1));
            await WriteFramedAsync(payload, ct).ConfigureAwait(false);
        }
    }

    internal static byte[] BuildReport(int reportLength, ReadOnlySpan<byte> payload)
    {
        if (reportLength < payload.Length + 1)
            throw new IOException($"Lungimea raportului USB nu este cunoscută sau e prea mică ({reportLength} octeți): descriptorul HID nu a putut fi citit.");
        var report = new byte[reportLength];
        RandomNumberGenerator.Fill(report.AsSpan(1));   // random padding (see class remarks)
        report[0] = 0x00;                               // report ID
        payload.CopyTo(report.AsSpan(1));
        return report;
    }

    /// <summary>Extracts UART bytes from an input report, or null if it is not a UART frame.</summary>
    internal static byte[]? ParseUartFrame(ReadOnlySpan<byte> report)
    {
        if (report.Length < 2) return null;
        var header = report[1];
        if ((header & 0x80) == 0) return null;
        var length = Math.Min(header & 0x3F, report.Length - 2);
        return report.Slice(2, length).ToArray();
    }

    private async Task WriteFramedAsync(byte[] payload, CancellationToken ct)
    {
        var report = BuildReport(_device.Info.OutputReportLength, payload);
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await _device.WriteReportAsync(report, timeout.Token).ConfigureAwait(false);
        }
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
                var report = await _device.ReadReportAsync(_cts.Token).ConfigureAwait(false);
                var data = ParseUartFrame(report);
                if (data is { Length: > 0 }) _received.Writer.TryWrite(data);
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Fault = ex;
        }
        finally
        {
            _received.Writer.TryComplete(Fault);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _device.Dispose();   // unblocks the pending read
        if (_readLoop is not null)
        {
            try { await _readLoop.ConfigureAwait(false); } catch { /* already recorded */ }
        }
        _cts.Dispose();
        _writeLock.Dispose();
    }
}
