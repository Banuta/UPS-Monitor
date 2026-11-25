using System.Text;
using System.Threading.Channels;
using UpsMonitor.Core.Protocol;
using UpsMonitor.Core.Transport;

namespace UpsMonitor.Core.Tests;

public class MegatecClientTests
{
    private static (MegatecClient client, Channel<byte[]> input, List<string> sent) Create(Func<string, IEnumerable<string>> respond)
    {
        var input = Channel.CreateUnbounded<byte[]>();
        var sent = new List<string>();
        var client = new MegatecClient(input.Reader, (data, _) =>
        {
            var cmd = Encoding.ASCII.GetString(data.Span);
            sent.Add(cmd);
            foreach (var chunk in respond(cmd)) input.Writer.TryWrite(Encoding.ASCII.GetBytes(chunk));
            return Task.CompletedTask;
        });
        return (client, input, sent);
    }

    [Fact]
    public async Task ReassemblesReplySplitAcrossFrames()
    {
        var (client, _, sent) = Create(_ => ["(232.0 000.0 23", "1.0 000 50.0 13.6 30.8 0000", "1001\r"]);
        var r = await client.QueryStatusAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.NotNull(r);
        Assert.Equal(231.0, r.OutputVoltage);
        Assert.Equal(["Q1\r"], sent);
    }

    [Fact]
    public async Task ReturnsNullOnTimeout()
    {
        var (client, _, _) = Create(_ => []);
        var r = await client.QueryStatusAsync(TimeSpan.FromMilliseconds(100), CancellationToken.None);
        Assert.Null(r);
    }

    [Fact]
    public async Task IgnoresStaleReplyFromEarlierQuery()
    {
        // A late rating reply sits in the buffer; the status query must not consume it as its answer.
        var (client, input, _) = Create(cmd => cmd == "Q1\r" ? ["(230.0 000.0 230.0 000 50.0 13.6 30.8 00001001\r"] : []);
        input.Writer.TryWrite(Encoding.ASCII.GetBytes("(111.0 000.0 111.0 000 50.0 13.6 30.8 10001001\r"));
        var r = await client.QueryStatusAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.NotNull(r);
        Assert.Equal(230.0, r.InputVoltage);
        Assert.False(r.OnBattery);
    }

    [Fact]
    public async Task SkipsGarbageBeforePrefix()
    {
        var (client, _, _) = Create(_ => ["\u0000ÿ#220.0 003 12.00 50.0\r"]);
        var f = await client.QueryRatingAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.NotNull(f);
        Assert.Equal(12.0, f.BatteryVoltage);
    }

    [Fact]
    public void UartFrameParsing()
    {
        // report id 0, header 0x80|len (+0x40 flag), data, then random padding
        var report = new byte[65];
        report[1] = 0xC0 | 3;
        report[2] = (byte)'a'; report[3] = (byte)'b'; report[4] = (byte)'c'; report[5] = 0x55;
        Assert.Equal("abc"u8.ToArray(), RichcommHidUart.ParseUartFrame(report));

        report[1] = 0x01;   // chip reply, not UART data
        Assert.Null(RichcommHidUart.ParseUartFrame(report));
    }

    [Fact]
    public void OutputReportHasHeaderAndRandomPadding()
    {
        var a = RichcommHidUart.BuildReport(65, [0xA3, (byte)'Q', (byte)'1', 0x0D]);
        var b = RichcommHidUart.BuildReport(65, [0xA3, (byte)'Q', (byte)'1', 0x0D]);
        Assert.Equal(65, a.Length);
        Assert.Equal(0, a[0]);
        Assert.Equal(new byte[] { 0xA3, (byte)'Q', (byte)'1', 0x0D }, a[1..5]);
        // Two identical commands must not produce identical reports (the bridge drops repeats).
        Assert.NotEqual(a, b);
    }
}
