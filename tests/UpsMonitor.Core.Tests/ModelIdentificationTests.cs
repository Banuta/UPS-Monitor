using UpsMonitor.Core.Engine;
using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Core.Tests;

/// <summary>Many UPS models share one USB chip: the model must come from what each UPS reports, not from VID:PID.</summary>
public class ModelIdentificationTests
{
    private static readonly HidDeviceInfo Richcomm = new(@"\\?\hid#vid_0665&pid_5161#x", 0x0665, 0x5161, null, null, 0xFF00, 1, 65, 65);
    private static readonly HidDeviceInfo Mec = new(@"\\?\hid#vid_0001&pid_0000#y", 0x0001, 0x0000, null, "MEC0003", 0x0086, 4, 9, 0);

    private static ModelProfile Iface(string id) => ProfileStore.Load().Models.Single(m => m.Id == id);

    [Fact]
    public void SameChipDifferentTrustedRatingsGiveDifferentNames()
    {
        // an interface whose rating is real (e.g. HID Power Device): the name follows what each UPS reports
        var p = new ModelProfile { Id = "x", Driver = "hid-power-device", IsInterfaceProfile = true };
        var d = Richcomm with { Product = "Back-UPS" };
        Assert.Equal("UPS 650 VA · baterie 12 V (Back-UPS)", UpsSession.BuildDisplayName(p, d, new UpsRating(220, 3, 12, 50), null));
        Assert.Equal("UPS 2000 VA · baterie 24 V (Back-UPS)", UpsSession.BuildDisplayName(p, d, new UpsRating(220, 9, 24, 50), null));
    }

    [Fact]
    public void RichcommGenericRatingNeverNamesTheModel()
    {
        // Real case: a 1100 VA UPS and another model both answer F with "220 V / 3 A / 12 V".
        var p = Iface("richcomm-usb");
        Assert.True(p.RatingIsGeneric);
        var name = UpsSession.BuildDisplayName(p, Richcomm, new UpsRating(220, 3, 12, 50), null);
        Assert.Equal("UPS baterie 12 V (interfață Richcomm USB)", name);   // battery from F is real, VA is not
        Assert.DoesNotContain("650", name);
        Assert.DoesNotContain("1100", UpsSession.BuildDisplayName(p, Richcomm, new UpsRating(220, 5, 24, 50), null));
        // the per-device name wins
        Assert.Equal("UPS 1100 VA (Richcomm USB)", UpsSession.BuildDisplayName(p, Richcomm, new UpsRating(220, 3, 12, 50),
            new DeviceOverride { Id = "06655161-3BAFE7", DisplayName = "UPS 1100 VA (Richcomm USB)" }));
    }

    [Fact]
    public void BatteryNominalSources()
    {
        var p = Iface("richcomm-usb");
        // real boards: 1100 VA → F battery 12 V, 3100 VA → F battery 24 V (both confirmed by measurement)
        Assert.Equal((12.0, "raportat de UPS"), UpsSession.EffectiveBatteryNominal(p, null, new UpsRating(220, 3, 12, 50), new UpsReading { BatteryVoltage = 13.6 }));
        Assert.Equal((24.0, "raportat de UPS"), UpsSession.EffectiveBatteryNominal(p, null, new UpsRating(220, 5, 24, 50), new UpsReading { BatteryVoltage = 24.2 }));
        // no rating: inferred from the measured voltage
        var (v24, src24) = UpsSession.EffectiveBatteryNominal(p, null, null, new UpsReading { BatteryVoltage = 27.2 });
        Assert.Equal(24, v24);
        Assert.Contains("dedus", src24);
        // per-UPS setting wins
        var (vSet, srcSet) = UpsSession.EffectiveBatteryNominal(p, new DeviceOverride { BatteryNominalVoltage = 36 }, new UpsRating(220, 5, 24, 50), null);
        Assert.Equal(36, vSet);
        Assert.Contains("manual", srcSet);
    }

    [Fact]
    public void BeforeTheRatingIsKnownNoModelIsClaimed()
    {
        var name = UpsSession.BuildDisplayName(Iface("richcomm-usb"), Richcomm, null, null);
        Assert.Equal("UPS (interfață Richcomm USB)", name);
        Assert.DoesNotContain("650", name);
    }

    [Fact]
    public void MecWithoutRatingUsesOnlyWhatIsKnown()
    {
        Assert.Equal("UPS (interfață MEC0003)", UpsSession.BuildDisplayName(Iface("mec0003-usb"), Mec, null, null));
        var withSetting = new DeviceOverride { Id = "x", BatteryNominalVoltage = 24 };
        Assert.Equal("UPS baterie 24 V (setat manual) (interfață MEC0003)", UpsSession.BuildDisplayName(Iface("mec0003-usb"), Mec, null, withSetting));
        var named = withSetting with { DisplayName = "UPS magazin – casa 1" };
        Assert.Equal("UPS magazin – casa 1", UpsSession.BuildDisplayName(Iface("mec0003-usb"), Mec, null, named));
    }

    [Fact]
    public void InterfaceProfilesAreNotModelVariants()
    {
        var store = ProfileStore.Load();
        Assert.All(store.Models, m => Assert.True(m.IsInterfaceProfile));
        Assert.Null(store.FindVariant(Richcomm, "megatec-richcomm-hid", new UpsRating(220, 3, 12, 50)));
    }

    [Fact]
    public void CompanyCatalogVariantIsChosenByReportedRating()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
            { "models": [
              { "id": "firma-650", "displayName": "UPS Model A 650 VA", "driver": "megatec-richcomm-hid",
                "usb": [ { "vid": "0665", "pid": "5161" } ], "rating": { "voltage": 220, "current": 3, "batteryVoltage": 12 },
                "loadMeasured": false, "temperatureMeasured": false },
              { "id": "firma-1500", "displayName": "UPS Model B 1500 VA", "driver": "megatec-richcomm-hid",
                "usb": [ { "vid": "0665", "pid": "5161" } ], "rating": { "current": 7, "batteryVoltage": 24 },
                "battery": { "nominalVoltage": 24 } }
            ] }
            """);
            var store = ProfileStore.Load(path);
            // the chip still selects the interface profile
            Assert.Equal("richcomm-usb", store.Find(Richcomm)!.Id);
            // the reported rating selects the model
            Assert.Equal("firma-650", store.FindVariant(Richcomm, "megatec-richcomm-hid", new UpsRating(220, 3, 12, 50))!.Id);
            Assert.Equal("firma-1500", store.FindVariant(Richcomm, "megatec-richcomm-hid", new UpsRating(230, 7, 24, 50))!.Id);
            Assert.Null(store.FindVariant(Richcomm, "megatec-richcomm-hid", new UpsRating(220, 5, 12, 50)));   // unknown model

            var merged = UpsSession.MergeVariant(store.Find(Richcomm)!, store.FindVariant(Richcomm, "megatec-richcomm-hid", new UpsRating(220, 3, 12, 50))!);
            Assert.Equal("UPS Model A 650 VA", UpsSession.BuildDisplayName(merged, Richcomm, new UpsRating(220, 3, 12, 50), null));
            Assert.False(merged.LoadMeasured);
            Assert.Equal(2400, merged.BaudRate);   // connection settings stay those of the interface
            Assert.Equal(Recognition.Recognized, UpsSession.DescribeRecognition(store.Find(Richcomm)!, merged, null).Item1);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
