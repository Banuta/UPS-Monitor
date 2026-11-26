using UpsMonitor.Core.Drivers;
using UpsMonitor.Core.Engine;
using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;
using UpsMonitor.Core.Protocol;

namespace UpsMonitor.Core.Tests;

public class DiscoveryAndDiagnosticsTests
{
    private static HidDeviceInfo Dev(string path, ushort vid, ushort pid, string? product, ushort page, string? serial = null) =>
        new(path, vid, pid, null, product, page, 1, 65, 65, serial);

    private sealed class NoShutdown : IShutdownExecutor
    {
        public Task ExecuteAsync(ShutdownAction action, bool force, string reason) => Task.CompletedTask;
    }

    [Fact]
    public void CorruptedInputVoltageIsUnavailableNotWrong()
    {
        var r = MegatecParser.ParseQ1Lenient("\u00cc\u000400.0 000.0 230.0 000 00.0 1.94 21.0 10000001");
        Assert.NotNull(r);
        Assert.Null(r.InputVoltage);              // not "0" and not "30"
        Assert.False(r.InputVoltageReliable);
        Assert.Equal(230.0, r.OutputVoltage);
    }

    [Fact]
    public void MissingTemperatureSensorIsUnavailable()
    {
        var r = MegatecParser.ParseQ1("(230.0 230.0 230.0 010 50.0 13.5 --.- 00001000");
        Assert.NotNull(r);
        Assert.Null(r.Temperature);
    }

    [Fact]
    public void AllZeroAndAlarms()
    {
        Assert.True(MegatecParser.ParseQ1("(000.0 000.0 000.0 000 00.0 0.00 00.0 00000000")!.IsAllZero);
        var r = MegatecParser.ParseQ1("(000.0 000.0 220.0 090 50.0 10.6 25.0 11010110")!;
        Assert.False(r.IsAllZero);
        Assert.Contains("baterie descărcată", r.Alarms());
        Assert.Contains("defect UPS", r.Alarms());
        Assert.Contains("rețea căzută – pe baterie", r.Alarms());
        Assert.Contains("oprire UPS programată", r.Alarms());
        Assert.Contains("test baterie în desfășurare", r.Alarms());
        Assert.Empty(MegatecParser.ParseQ1("(230.0 230.0 230.0 010 50.0 13.5 25.0 00001000")!.Alarms());
    }

    [Fact]
    public void InstanceIdIsDerivedFromInterfacePath()
    {
        var d = Dev(@"\\?\hid#vid_0001&pid_0000#7&2095a1&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", 1, 0, "MEC0003", 0x86);
        Assert.Equal(@"HID\VID_0001&PID_0000\7&2095A1&0&0000", d.InstanceId);
    }

    [Fact]
    public void IdentityUsesSerialNumberWhenAvailable()
    {
        var a = Dev(@"\\?\hid#a", 0x051D, 0x0002, "Back-UPS", 0x84, "3B1234X56789");
        var b = a with { Path = @"\\?\hid#b-other-port" };
        Assert.Equal(UpsSession.MakeId(a), UpsSession.MakeId(b));   // same UPS on another port
        var noSerial = a with { SerialNumber = null };
        Assert.NotEqual(UpsSession.MakeId(noSerial), UpsSession.MakeId(noSerial with { Path = @"\\?\hid#b" }));
    }

    [Fact]
    public void RecognitionLevels()
    {
        var store = ProfileStore.Load();
        Assert.Equal(Recognition.Partial, UpsSession.DescribeRecognition(store.Models.First(m => m.Id == "richcomm-usb")).Item1);   // chip only, model not known
        Assert.Equal(Recognition.Partial, UpsSession.DescribeRecognition(store.Models.First(m => m.Id == "generic-hid-power-device")).Item1);
        Assert.Equal(Recognition.Partial, UpsSession.DescribeRecognition(new ModelProfile { Id = "auto-0001-0000-x", Usb = [new UsbMatch { Vid = "0001", Pid = "0000" }] }).Item1);
    }

    [Fact]
    public async Task UnknownCandidateIsListedWithDiagnosticReportAndRemovedWhenUnplugged()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"upsdiag-{Guid.NewGuid():N}");
        // An unknown device named "UPS" (candidate) at a path that cannot be opened: no protocol can answer.
        var unknown = Dev(@"\\?\hid#vid_1a2b&pid_3c4d#test#{guid}", 0x1A2B, 0x3C4D, "Office UPS 800", 0xFF00);
        var mouse = Dev(@"\\?\hid#vid_046d&pid_c092#mouse", 0x046D, 0xC092, "G102", 0x0001);
        var present = new List<HidDeviceInfo> { unknown, mouse };
        try
        {
            await using var engine = new MonitorEngine(ProfileStore.Load(), DriverRegistry.CreateDefault(), new MonitorSettings(),
                new NoShutdown(), journal: null, enumerate: () => present.ToList(), diagnosticsDir: dir, useHotplug: false);

            await engine.DiscoverOnceAsync();
            UnknownDevice? entry = null;
            for (var i = 0; i < 50; i++)
            {
                entry = engine.Snapshot.UnknownDevices.SingleOrDefault();
                if (entry?.Status == "unrecognized") break;
                await Task.Delay(100);
            }
            Assert.NotNull(entry);
            Assert.Equal("unrecognized", entry.Status);
            Assert.Equal("1A2B:3C4D", entry.VidPid);
            Assert.NotEmpty(entry.Attempts);
            Assert.NotNull(entry.ReportPath);
            Assert.True(File.Exists(entry.ReportPath));
            var json = File.ReadAllText(entry.ReportPath);
            Assert.Contains("1A2B:3C4D", json);
            Assert.Contains("Office UPS 800", json);
            // the mouse is never listed nor probed
            Assert.DoesNotContain(engine.Snapshot.UnknownDevices, d => d.VidPid == "046D:C092");
            Assert.Empty(engine.Snapshot.Ups);

            present.Remove(unknown);   // unplugged
            await engine.DiscoverOnceAsync();
            Assert.Empty(engine.Snapshot.UnknownDevices);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
