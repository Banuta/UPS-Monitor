using System.Globalization;
using System.Text.RegularExpressions;
using UpsMonitor.Core.Drivers;
using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Core.Detection;

/// <summary>Outcome of trying to identify an unknown USB device.</summary>
public sealed record AutoDetectResult(HidDeviceInfo Device, ModelProfile? Profile, UpsRating? Rating, UpsReading? Reading,
    IReadOnlyList<string> Attempts);

/// <summary>
/// Identifies an unknown UPS when it is plugged in: tries each supported protocol with READ-ONLY queries and,
/// on the first valid answer, builds a model profile automatically.
/// Only "candidate" devices are touched (power-device HID pages, known UPS interface vendors, "UPS" in the name),
/// so keyboards, mice, cameras etc. are never probed.
/// </summary>
public sealed partial class AutoDetector(DriverRegistry drivers)
{
    private static readonly ushort[] PowerPages = [0x84, 0x85, 0x86];

    /// <summary>True if the device may be a UPS and can safely be probed.</summary>
    public static bool IsCandidate(HidDeviceInfo d) =>
        PowerPages.Contains(d.UsagePage)
        || DeviceScanner.UpsVendors.ContainsKey(d.VendorId)
        || ContainsUps(d.Product) || ContainsUps(d.Manufacturer);

    private static bool ContainsUps(string? s) => s is not null && UpsWord().IsMatch(s);

    [GeneratedRegex(@"\bUPS\b|U\.P\.S|onduleur|unterbrechungsfrei", RegexOptions.IgnoreCase)]
    private static partial Regex UpsWord();

    /// <summary>Protocol attempts for a device, in order, with a reason when one is skipped for safety.</summary>
    internal static IReadOnlyList<string> PlanAttempts(HidDeviceInfo d)
    {
        var plan = new List<string>();
        if (d.UsagePage is 0x84 or 0x85) plan.Add(HidPowerDeviceDriver.Id);
        // String-descriptor queries only read a USB string: harmless for any device.
        plan.Add(MegatecStringDescriptorDriver.Id);
        // The Richcomm bridge needs output reports: only on vendor-defined 64-byte interfaces of UPS interface vendors.
        if (d.UsagePage == 0xFF00 && d.OutputReportLength >= 65 && d.InputReportLength >= 65
            && DeviceScanner.UpsVendors.ContainsKey(d.VendorId))
            plan.Add(MegatecRichcommHidDriver.Id);
        return plan;
    }

    public async Task<AutoDetectResult> DetectAsync(HidDeviceInfo d, CancellationToken ct)
    {
        var attempts = new List<string>();
        if (!IsCandidate(d))
            return new AutoDetectResult(d, null, null, null, ["nu este candidat UPS – nu a fost atins"]);

        foreach (var driverId in PlanAttempts(d))
        {
            var factory = drivers.Find(driverId);
            if (factory is null) continue;
            var probeProfile = new ModelProfile { Id = "probe", DisplayName = "probe", Driver = driverId, ReplyTimeoutMs = 2000 };
            await using var driver = factory.Create(d, probeProfile);
            try
            {
                await driver.ConnectAsync(ct).ConfigureAwait(false);
                UpsReading? reading = null;
                for (var i = 0; i < 3 && reading is null && driver.Fault is null; i++)
                    reading = await driver.ReadStatusAsync(ct).ConfigureAwait(false);
                if (reading is null)
                {
                    if (driver.LastProblem is { } problem && problem.Contains("No Ack", StringComparison.OrdinalIgnoreCase))
                    {
                        // The interface speaks this protocol and says the UPS board is not answering: protocol identified.
                        attempts.Add($"{driverId}: interfața răspunde, dar {problem}");
                        return new AutoDetectResult(d, BuildProfile(d, driverId, null, null, DateTimeOffset.Now), null, null, attempts);
                    }
                    attempts.Add($"{driverId}: fără răspuns{(driver.LastProblem is { } p2 ? $" ({p2})" : "")}");
                    continue;
                }
                UpsRating? rating = null;
                for (var i = 0; i < 2 && rating is null && driver.Fault is null; i++)
                    rating = await driver.ReadRatingAsync(ct).ConfigureAwait(false);
                attempts.Add($"{driverId}: răspunde");
                return new AutoDetectResult(d, BuildProfile(d, driverId, rating, reading, DateTimeOffset.Now), rating, reading, attempts);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                attempts.Add($"{driverId}: {ex.Message}");
            }
        }
        return new AutoDetectResult(d, null, null, null, attempts);
    }

    private static readonly int[] StandardBatteries = [6, 12, 24, 36, 48, 72, 96, 192];

    /// <summary>Nominal battery voltage: from the rating if valid, otherwise inferred from the measured voltage.</summary>
    internal static double InferBatteryNominal(UpsRating? rating, UpsReading? reading)
    {
        if (rating is { BatteryVoltage: > 0 } r) return r.BatteryVoltage;
        var v = reading?.BatteryVoltage ?? 0;
        if (v <= 0 || v < 3.0) return 12;   // unknown, or reported per cell: assume one 12 V block
        // lead-acid sits between ~0.9× (discharged) and ~1.15× (float charge) of nominal
        return StandardBatteries.MinBy(s => Math.Abs(v - s * 1.05));
    }

    internal static ModelProfile BuildProfile(HidDeviceInfo d, string driverId, UpsRating? rating, UpsReading? reading, DateTimeOffset when)
    {
        var name = !string.IsNullOrWhiteSpace(d.Product) ? d.Product!.Trim()
            : DeviceScanner.UpsVendors.TryGetValue(d.VendorId, out var vendor) ? vendor
            : $"USB {d.VidPid}";
        var va = rating is { Voltage: > 0, Current: > 0 } f ? (int)(Math.Round(f.Voltage * f.Current / 50.0) * 50) : 0;
        var allZero = reading?.IsAllZero == true;
        var slug = SlugRegex().Replace((d.Product ?? "").ToLowerInvariant(), "-").Trim('-');

        return new ModelProfile
        {
            Id = $"{ProfileStore.LearnedPrefix}{d.VendorId:x4}-{d.ProductId:x4}{(slug.Length > 0 ? "-" + slug : "")}",
            DisplayName = $"UPS {name}{(va > 0 ? $" {va} VA" : "")}",
            // A learned profile identifies the interface chip; each UPS is still named from what it reports.
            IsInterfaceProfile = true,
            Driver = driverId,
            Usb = [new UsbMatch { Vid = d.VendorId.ToString("X4"), Pid = d.ProductId.ToString("X4"), Product = string.IsNullOrWhiteSpace(d.Product) ? null : d.Product.Trim() }],
            PollIntervalMs = driverId == HidPowerDeviceDriver.Id ? 2000 : 1000,
            ReplyTimeoutMs = driverId == MegatecRichcommHidDriver.Id ? 3000 : 2000,
            Battery = new BatteryProfile { NominalVoltage = InferBatteryNominal(rating, reading) },
            Notes = string.Create(CultureInfo.InvariantCulture,
                $"Creat automat la {when:yyyy-MM-dd HH:mm} (driver {driverId}).") +
                (rating is null ? " Valorile nominale nu au fost citite." : string.Create(CultureInfo.InvariantCulture, $" Nominal: {rating.Voltage:0} V, {rating.Current:0.#} A, baterie {rating.BatteryVoltage:0.##} V.")) +
                (allZero ? " UPS-ul era oprit la detectare: tensiunea bateriei trebuie verificată." : ""),
        };
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex SlugRegex();
}
