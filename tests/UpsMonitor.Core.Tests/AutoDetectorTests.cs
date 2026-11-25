using UpsMonitor.Core.Detection;
using UpsMonitor.Core.Drivers;
using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Core.Tests;

public class AutoDetectorTests
{
    private static HidDeviceInfo Dev(ushort vid, ushort pid, string? product = null, ushort page = 0xFF00, int inLen = 65, int outLen = 65) =>
        new($@"\\?\hid#vid_{vid:x4}&pid_{pid:x4}#t", vid, pid, null, product, page, 1, inLen, outLen);

    [Theory]
    [InlineData(0x0001, 0x0000, "MEC0003", 0x0086, true)]      // power page 0x86
    [InlineData(0x051D, 0x0002, "Back-UPS", 0x0084, true)]     // HID power device
    [InlineData(0x0925, 0x1234, null, 0xFF00, true)]           // UPS interface vendor
    [InlineData(0x1A2B, 0x3C4D, "Smart UPS 1000", 0xFF00, true)] // "UPS" in the name
    [InlineData(0x046D, 0xC092, "G102 LIGHTSYNC", 0x0001, false)] // mouse
    [InlineData(0x04F2, 0xB7BA, "Integrated Camera", 0xFF00, false)]
    [InlineData(0x1234, 0x5678, "Groups keyboard", 0x0001, false)] // "ups" inside a word must not match
    public void OnlyCandidatesAreTouched(ushort vid, ushort pid, string? product, ushort page, bool expected) =>
        Assert.Equal(expected, AutoDetector.IsCandidate(Dev(vid, pid, product, page)));

    [Fact]
    public void RichcommWritesOnlyToUpsInterfaceVendors()
    {
        // vendor-defined 64-byte HID of an unknown vendor named "UPS": only the read-only string probe is allowed
        var plan = AutoDetector.PlanAttempts(Dev(0x1A2B, 0x3C4D, "Smart UPS"));
        Assert.Equal([MegatecStringDescriptorDriver.Id], plan);

        var richcomm = AutoDetector.PlanAttempts(Dev(0x0665, 0x5161));
        Assert.Contains(MegatecRichcommHidDriver.Id, richcomm);

        var pdc = AutoDetector.PlanAttempts(Dev(0x051D, 0x0002, "Back-UPS", 0x0084, 16, 0));
        Assert.Equal(HidPowerDeviceDriver.Id, pdc[0]);
        Assert.DoesNotContain(MegatecRichcommHidDriver.Id, pdc);
    }

    [Theory]
    [InlineData(13.6, 12)]
    [InlineData(12.3, 12)]
    [InlineData(11.0, 12)]
    [InlineData(27.2, 24)]
    [InlineData(24.6, 24)]
    [InlineData(40.8, 36)]
    [InlineData(54.0, 48)]
    [InlineData(1.94, 12)]   // per-cell reporting
    [InlineData(0.0, 12)]    // UPS off
    public void InfersBatteryFromVoltage(double vbat, double expected) =>
        Assert.Equal(expected, AutoDetector.InferBatteryNominal(null, new UpsReading { BatteryVoltage = vbat }));

    [Fact]
    public void RatingWinsOverInference() =>
        Assert.Equal(24, AutoDetector.InferBatteryNominal(new UpsRating(220, 5, 24, 50), new UpsReading { BatteryVoltage = 13.6 }));

    [Fact]
    public void BuildsUsableProfile()
    {
        var d = Dev(0x0001, 0x0000, "MEC0003", 0x0086, 9, 0);
        var p = AutoDetector.BuildProfile(d, MegatecStringDescriptorDriver.Id, new UpsRating(220, 3, 12, 50),
            new UpsReading { BatteryVoltage = 13.5 }, new DateTimeOffset(2026, 11, 25, 13, 0, 0, TimeSpan.Zero));
        Assert.StartsWith(ProfileStore.LearnedPrefix, p.Id);
        Assert.Equal("auto-0001-0000-mec0003", p.Id);
        Assert.Equal("UPS MEC0003 650 VA", p.DisplayName);
        Assert.Equal(12, p.Battery.NominalVoltage);
        Assert.True(p.Usb.Single().Matches(d));
        Assert.NotNull(DriverRegistry.CreateDefault().Find(p.Driver));
    }

    [Fact]
    public void LearnedProfileIsSavedReloadedAndPreferredOverGeneric()
    {
        var path = Path.Combine(Path.GetTempPath(), $"learned-{Guid.NewGuid():N}.json");
        try
        {
            var d = Dev(0x0001, 0x0000, "XYZ-UPS", 0x0086, 9, 0);
            var store = ProfileStore.Load(null, path);
            Assert.Equal("generic-usb-string-megatec", store.Find(d)!.Id);

            store.AddLearned(AutoDetector.BuildProfile(d, MegatecStringDescriptorDriver.Id, null, null, DateTimeOffset.Now));
            Assert.Equal("auto-0001-0000-xyz-ups", store.Find(d)!.Id);
            Assert.True(File.Exists(path));

            var reloaded = ProfileStore.Load(null, path);
            Assert.Equal("auto-0001-0000-xyz-ups", reloaded.Find(d)!.Id);
            // generic HID Power Device profile still matches other devices
            Assert.Equal("generic-hid-power-device", reloaded.Find(Dev(0x051D, 0x0002, "Back-UPS", 0x0084))!.Id);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task NonCandidateIsNeverProbed()
    {
        var r = await new AutoDetector(DriverRegistry.CreateDefault()).DetectAsync(Dev(0x046D, 0xC092, "G102", 0x0001), CancellationToken.None);
        Assert.Null(r.Profile);
        Assert.Single(r.Attempts);
    }
}
