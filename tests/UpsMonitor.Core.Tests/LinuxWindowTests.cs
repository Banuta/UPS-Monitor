using System.Text.Json;
using UpsMonitor.Cli.Web;
using UpsMonitor.Core.Engine;
using UpsMonitor.Core.Hid.Linux;
using UpsMonitor.Core.Model;
using Xunit;

namespace UpsMonitor.Core.Tests;

/// <summary>The Linux window: the page's data (Presenter) and the sysfs read it depends on.</summary>
public class LinuxWindowTests
{
    internal static MonitorSnapshot Sample()
    {
        var now = DateTimeOffset.Now;
        var online = new UpsState
        {
            Id = "06655161-3B4D97", DisplayName = "UPS (interfață Richcomm USB)", VidPid = "0665:5161", DriverId = "megatec-richcomm-hid",
            ProfileId = "richcomm-generic", Connection = ConnectionState.Connected, Power = PowerState.Online,
            Reading = new UpsReading
            {
                InputVoltage = 231.4, OutputVoltage = 229.8, Frequency = 50.0, LoadPercent = 23, BatteryVoltage = 27.1,
                Temperature = 31, LineInteractive = true, BeeperOn = true, StatusBits = "00001001",
            },
            Battery = new BatteryEstimate(96, BatteryMode.Float), BatteryNominalVoltage = 24, BatteryNominalSource = "catalog",
            Rating = new UpsRating(220, 5, 24, 50), LastReadingTime = now, StateSince = now.AddMinutes(-42),
            Commands = [UpsCommand.BeeperToggle, UpsCommand.BatteryTest10s, UpsCommand.CancelTask],
        };
        var battery = online with
        {
            Id = "00010000-1", DisplayName = "UPS MEC0003", VidPid = "0001:0000", Power = PowerState.OnBattery,
            Reading = online.Reading with { InputVoltage = 0, OutputVoltage = 220, OnBattery = true, StatusBits = "10001001" },
            Battery = new BatteryEstimate(41, BatteryMode.Discharging), Commands = [],
        };
        var failing = new UpsState
        {
            Id = "x", DisplayName = "UPS fără date", VidPid = "0665:5161", Connection = ConnectionState.NoResponse,
            LastError = "raportul HID are lungimea 0", StateSince = now,
        };
        return new MonitorSnapshot
        {
            Ups = [online, battery, failing], HotplugActive = true,
            UnknownDevices = [new UnknownDevice { Path = "/dev/hidraw3", VidPid = "1234:5678", Product = "USB UPS", Status = "unrecognized" }],
            Shutdown = new ShutdownInfo { Pending = true, Deadline = now.AddSeconds(95), Reason = "5 min pe baterie" },
        };
    }

    [Fact]
    public void Presenter_builds_all_states_and_serializes()
    {
        var events = new List<UpsEvent> { new(DateTimeOffset.Now, "x", UpsEventKind.PowerFailed, "Curent picat") };
        var view = Presenter.Build(Sample(), events);
        Assert.Equal(3, view.Ups.Count);
        Assert.Equal("ÎN PRIZĂ", view.Ups[0].Status);
        Assert.Equal(96, view.Ups[0].BatteryPercent);
        Assert.Equal("231,4", view.Ups[0].Tiles[0].Value);          // Romanian decimal comma without ICU
        Assert.Equal("on", view.Ups[0].BeeperState);
        Assert.Equal("PE BATERIE", view.Ups[1].Status);
        Assert.Equal("UPS NU TRIMITE DATE", view.Ups[2].Status);
        Assert.Contains("lungimea 0", view.Ups[2].Detail);
        Assert.True(view.Shutdown.Pending);
        var json = JsonSerializer.Serialize(view, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        Assert.Contains("\"batteryPercent\":96", json);
        if (Environment.GetEnvironmentVariable("UPSMONITOR_SAMPLE_JSON") is { Length: > 0 } file) File.WriteAllText(file, json);
    }

    [Fact]
    public void Sysfs_style_short_file_is_read_whole()
    {
        // sysfs report_descriptor announces 4096 bytes but returns fewer: the read must stop at EOF, not fail.
        var path = Path.GetTempFileName();
        try
        {
            var bytes = Enumerable.Range(0, 34).Select(i => (byte)i).ToArray();
            File.WriteAllBytes(path, bytes);
            Assert.Equal(bytes, LinuxHidEnumerator.ReadBytes(path));
            Assert.Null(LinuxHidEnumerator.ReadBytes(path + ".missing"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Richcomm_report_with_zero_length_fails_with_clear_message()
    {
        var ex = Assert.ThrowsAny<IOException>(() => UpsMonitor.Core.Transport.RichcommHidUart.BuildReport(0, "Q1\r"u8.ToArray()));
        Assert.Contains("0", ex.Message);
    }
}
