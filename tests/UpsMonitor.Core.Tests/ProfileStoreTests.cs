using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Core.Tests;

public class ProfileStoreTests
{
    [Fact]
    public void BuiltInCatalogKnowsBothUsbIdentities()
    {
        var store = ProfileStore.Load();
        Assert.NotNull(store.FindByUsb(0x0665, 0x5161));
        Assert.NotNull(store.FindByUsb(0x0925, 0x1234));
        Assert.Null(store.FindByUsb(0x046D, 0xC092));   // a mouse
    }

    [Fact]
    public void OverrideFileAddsAndReplacesModels()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
            {
              // company catalog
              "models": [
                { "id": "richcomm-megatec-650", "displayName": "Renamed", "driver": "megatec-richcomm-hid",
                  "usb": [ { "vid": "0665", "pid": "5161" } ] },
                { "id": "new-1000va", "displayName": "UPS 1000 VA", "driver": "megatec-richcomm-hid",
                  "usb": [ { "vid": "1234", "pid": "ABCD" } ], "battery": { "nominalVoltage": 24 } },
              ]
            }
            """);
            var store = ProfileStore.Load(path);
            Assert.Equal("Renamed", store.FindByUsb(0x0665, 0x5161)!.DisplayName);
            Assert.Equal(24, store.FindByUsb(0x1234, 0xABCD)!.Battery.NominalVoltage);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
