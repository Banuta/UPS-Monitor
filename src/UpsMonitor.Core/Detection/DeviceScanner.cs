using UpsMonitor.Core.Drivers;
using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Core.Detection;

public enum DetectionKind
{
    /// <summary>Matches a model in the catalog (VID:PID, product string).</summary>
    KnownModel,
    /// <summary>Standard HID Power Device, handled by the generic driver.</summary>
    GenericHidPowerDevice,
    /// <summary>USB vendor commonly used for UPS interfaces, but no profile yet.</summary>
    ProbableUps,
    /// <summary>Not a UPS (mouse, keyboard, camera…).</summary>
    Other,
}

public sealed record DetectionResult(HidDeviceInfo Device, DetectionKind Kind, ModelProfile? Profile, string Note);

public sealed record ProbeResult(DetectionResult Detection, bool Connected, UpsRating? Rating, UpsReading? Reading, string? Error);

/// <summary>Classifies the HID devices present and, on request, probes UPS candidates with read-only queries.</summary>
public sealed class DeviceScanner(ProfileStore profiles, DriverRegistry drivers)
{
    /// <summary>USB vendor IDs seen on UPS interfaces (informative, used only to flag unknown devices).</summary>
    public static readonly IReadOnlyDictionary<ushort, string> UpsVendors = new Dictionary<ushort, string>
    {
        [0x051D] = "APC / Schneider Electric",
        [0x0463] = "Eaton / MGE",
        [0x0764] = "CyberPower",
        [0x09AE] = "Tripp Lite",
        [0x050D] = "Belkin",
        [0x10AF] = "Liebert / Vertiv",
        [0x0D9F] = "PowerCOM",
        [0x05DD] = "Delta",
        [0x06DA] = "Phoenixtec (Megatec/Ippon/Mustek…)",
        [0x0665] = "Cypress-based UPS interface (Megatec)",
        [0x0925] = "Richcomm UPS interface",
        [0x0001] = "UPS interface without registered vendor (MEC0003, ATCL…)",
    };

    public IReadOnlyList<DetectionResult> Scan(IEnumerable<HidDeviceInfo>? devices = null)
    {
        var list = new List<DetectionResult>();
        foreach (var d in devices ?? HidEnumerator.Enumerate())
            list.Add(Classify(d));
        return list
            .OrderBy(r => r.Kind)
            .ThenBy(r => r.Device.VidPid)
            .ToList();
    }

    public DetectionResult Classify(HidDeviceInfo d)
    {
        var profile = profiles.Find(d);
        if (profile is not null)
        {
            var generic = profile.HidUsagePages.Contains(d.UsagePage) && !profile.Usb.Any(u => u.Matches(d));
            return generic
                ? new DetectionResult(d, DetectionKind.GenericHidPowerDevice, profile, "HID Power Device standard")
                : new DetectionResult(d, DetectionKind.KnownModel, profile, profile.DisplayName);
        }
        if (UpsVendors.TryGetValue(d.VendorId, out var vendor))
            return new DetectionResult(d, DetectionKind.ProbableUps, null, $"{vendor} – fără profil, se detectează automat");
        if (AutoDetector.IsCandidate(d))
            return new DetectionResult(d, DetectionKind.ProbableUps, null, "posibil UPS – fără profil, se detectează automat");
        return new DetectionResult(d, DetectionKind.Other, null, "");
    }

    /// <summary>Connects with the profile's driver and runs only read-only queries (rating + one status).</summary>
    public async Task<ProbeResult> ProbeAsync(DetectionResult detection, CancellationToken ct)
    {
        if (detection.Profile is null)
            return new ProbeResult(detection, false, null, null, "fără profil – nu se trimite nimic");
        var factory = drivers.Find(detection.Profile.Driver);
        if (factory is null)
            return new ProbeResult(detection, false, null, null, $"driver necunoscut '{detection.Profile.Driver}'");

        await using var driver = factory.Create(detection.Device, detection.Profile);
        try
        {
            await driver.ConnectAsync(ct).ConfigureAwait(false);
            UpsRating? rating = null;
            UpsReading? reading = null;
            for (var i = 0; i < 3 && rating is null; i++) rating = await driver.ReadRatingAsync(ct).ConfigureAwait(false);
            for (var i = 0; i < 3 && reading is null; i++) reading = await driver.ReadStatusAsync(ct).ConfigureAwait(false);
            return new ProbeResult(detection, true, rating, reading, reading is null ? "UPS-ul nu a răspuns la interogarea de stare" : null);
        }
        catch (Exception ex)
        {
            return new ProbeResult(detection, false, null, null, ex.Message);
        }
    }
}
