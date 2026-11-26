using UpsMonitor.Core.Engine;
using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Protocol;

namespace UpsMonitor.Core.Tests;

/// <summary>Per-UPS settings follow the board (firmware + nominal values), never the USB port.</summary>
public class BoardFingerprintTests
{
    // Real replies captured on 2026-11-25
    private const string I3100 = "#                           V3.65     ";
    private const string IMec = "#                           V32";
    private static readonly UpsRating F1100 = new(220, 3, 12, 50);   // UPS labelled 1100 VA
    private static readonly UpsRating F3100 = new(220, 5, 24, 50);   // UPS labelled 3100 VA

    private static MonitorSettings UserSettings() => new()
    {
        Devices =
        [
            new DeviceOverride { DisplayName = "UPS 1100 VA", Match = new DeviceMatch { VidPid = "0665:5161", Current = 3, BatteryVoltage = 12 } },
            new DeviceOverride { DisplayName = "UPS 3100 VA", Match = new DeviceMatch { VidPid = "0665:5161", Firmware = "V3.65", Current = 5, BatteryVoltage = 24 } },
            new DeviceOverride { BatteryNominalVoltage = 24, Match = new DeviceMatch { VidPid = "0001:0000", Firmware = "V32" } },
            // old port-based entry: must be ignored for boards without serial
            new DeviceOverride { Id = "06655161-3BAFE7", DisplayName = "VECHI după port" },
        ],
    };

    [Fact]
    public void ParsesFirmwareFromRealIReplies()
    {
        Assert.Equal(new MegatecParser.UpsInfo(null, null, "V3.65"), MegatecParser.ParseI(I3100));
        Assert.Equal(new MegatecParser.UpsInfo(null, null, "V32"), MegatecParser.ParseI(IMec));
        // Megatec layout: '#' + company(15) + ' ' + model(10) + ' ' + version(10)
        var full = MegatecParser.ParseI("#UPS COMPANY LTD Model1000  V2.1      ");
        Assert.Equal("UPS COMPANY LTD", full!.Company);
        Assert.Equal("Model1000", full.Model);
        Assert.Equal("V2.1", full.Firmware);
        Assert.Null(MegatecParser.ParseI(null));
        Assert.Null(MegatecParser.ParseI("NAK"));
    }

    [Fact]
    public void TwoUpsOnTheSamePortGetTheirOwnSettings()
    {
        var s = UserSettings();
        const string samePortId = "06655161-3BAFE7";   // both UPS were plugged into the same USB port
        var ups1100 = s.FindDevice(samePortId, idHasSerial: false, new BoardIdentity("0665:5161", null, F1100, null));
        var ups3100 = s.FindDevice(samePortId, idHasSerial: false, new BoardIdentity("0665:5161", "V3.65", F3100, null));
        Assert.Equal("UPS 1100 VA", ups1100!.DisplayName);
        Assert.Equal("UPS 3100 VA", ups3100!.DisplayName);
    }

    [Fact]
    public void PortBasedIdIsIgnoredWithoutSerial()
    {
        var s = UserSettings();
        var unknownModel = s.FindDevice("06655161-3BAFE7", idHasSerial: false, new BoardIdentity("0665:5161", "V9.99", new UpsRating(220, 9, 48, 50), null));
        Assert.Null(unknownModel);
    }

    [Fact]
    public void SerialNumberIdStillWorks()
    {
        var s = new MonitorSettings { Devices = [new DeviceOverride { Id = "051D0002-3B1234X56789", DisplayName = "APC birou" }] };
        Assert.Equal("APC birou", s.FindDevice("051D0002-3B1234X56789", idHasSerial: true, new BoardIdentity("051D:0002", null, null, "3B1234X56789"))!.DisplayName);
    }

    [Fact]
    public void MecSettingFollowsFirmwareWithoutRating()
    {
        var s = UserSettings();
        var mec = s.FindDevice("00010000-FE181B", false, new BoardIdentity("0001:0000", "V32", null, null));
        Assert.Equal(24, mec!.BatteryNominalVoltage);
        Assert.Null(s.FindDevice("00010000-FE181B", false, new BoardIdentity("0001:0000", "V40", null, null)));
    }

    [Fact]
    public void MostSpecificMatchWins()
    {
        var s = new MonitorSettings
        {
            Devices =
            [
                new DeviceOverride { DisplayName = "orice Richcomm 24 V", Match = new DeviceMatch { VidPid = "0665:5161", BatteryVoltage = 24 } },
                new DeviceOverride { DisplayName = "3100 VA", Match = new DeviceMatch { VidPid = "0665:5161", Firmware = "V3.65", BatteryVoltage = 24 } },
            ],
        };
        Assert.Equal("3100 VA", s.FindDevice("x", false, new BoardIdentity("0665:5161", "V3.65", F3100, null))!.DisplayName);
        Assert.Equal("orice Richcomm 24 V", s.FindDevice("x", false, new BoardIdentity("0665:5161", "V1.00", F3100, null))!.DisplayName);
    }

    [Fact]
    public void FingerprintTextIsReadable()
    {
        Assert.Equal("0665:5161 · firmware V3.65 · F 220 V/5 A/24 V/50 Hz", new BoardIdentity("0665:5161", "V3.65", F3100, null).Fingerprint);
        Assert.Equal("0001:0000 · firmware V32 · F indisponibil", new BoardIdentity("0001:0000", "V32", null, null).Fingerprint);
    }

    [Fact]
    public void SettingsWithMatchesLoadFromJson()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
            { "devices": [ { "displayName": "UPS 3100 VA", "match": { "vidPid": "0665:5161", "firmware": "V3.65", "current": 5, "batteryVoltage": 24 } } ] }
            """);
            var s = MonitorSettings.LoadOrCreate(path);
            Assert.Equal("UPS 3100 VA", s.FindDevice("x", false, new BoardIdentity("0665:5161", "V3.65", F3100, null))!.DisplayName);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
