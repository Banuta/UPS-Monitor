using System.Text.Json;

namespace UpsMonitor.Core.Engine;

public enum ShutdownAction
{
    Shutdown,
    Hibernate,
}

/// <summary>When to turn the PC off while running on UPS battery.</summary>
public sealed record ShutdownPolicy
{
    public bool Enabled { get; init; } = true;

    /// <summary>Shut down after this many minutes on battery (0 = do not use this rule).</summary>
    public int OnBatteryMinutes { get; init; } = 5;

    /// <summary>Shut down when the estimated charge on battery drops below this percent (0 = do not use this rule).</summary>
    public int BatteryPercentBelow { get; init; } = 30;

    /// <summary>Shut down when the UPS signals "battery low".</summary>
    public bool OnBatteryLowSignal { get; init; } = true;

    /// <summary>Countdown shown to the user before the action runs; cancelled automatically if mains returns.</summary>
    public int WarningSeconds { get; init; } = 60;

    public ShutdownAction Action { get; init; } = ShutdownAction.Shutdown;

    /// <summary>Close applications that block the shutdown (unsaved work is lost, but the PC turns off before the battery runs out).</summary>
    public bool ForceCloseApplications { get; init; } = true;

    /// <summary>Test mode: everything runs, but the PC is not actually turned off.</summary>
    public bool DryRun { get; init; }
}

public sealed record MonitorSettings
{
    public int DiscoveryIntervalMs { get; init; } = 3000;

    /// <summary>No reading for this long = "UPS not responding".</summary>
    public int StaleSeconds { get; init; } = 30;

    /// <summary>How often a history sample is stored per UPS.</summary>
    public int HistoryIntervalSeconds { get; init; } = 60;

    /// <summary>Identify unknown UPS devices automatically when they are plugged in (read-only queries only).</summary>
    public bool AutoDetectUnknownDevices { get; init; } = true;

    public ShutdownPolicy Shutdown { get; init; } = new();

    /// <summary>
    /// Per-UPS settings (name, battery…) for boards that cannot report everything. Matched by the board fingerprint
    /// ("match": VID:PID, firmware, nominal values – shown in the window) or, for boards with a USB serial number, by id.
    /// Never by USB port: a different UPS plugged into the same port must not inherit another UPS's settings.
    /// </summary>
    public List<DeviceOverride> Devices { get; init; } = [];

    /// <summary>Kept for callers that only know the id (serial-number based ids).</summary>
    public DeviceOverride? FindDevice(string upsId) =>
        Devices.FirstOrDefault(d => d.Match is null && !string.IsNullOrEmpty(d.Id) && string.Equals(d.Id, upsId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Best setting for a UPS: by serial-number id when the board has a serial; otherwise the most specific "match"
    /// that fits the board fingerprint. Port-based ids are ignored.
    /// </summary>
    public DeviceOverride? FindDevice(string upsId, bool idHasSerial, BoardIdentity identity)
    {
        if (idHasSerial)
        {
            var bySerial = FindDevice(upsId);
            if (bySerial is not null) return bySerial;
        }
        return Devices
            .Where(d => d.Match is not null && d.Match.Matches(identity))
            .OrderByDescending(d => d.Match!.Specificity)
            .FirstOrDefault();
    }

    public static MonitorSettings LoadOrCreate(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<MonitorSettings>(File.ReadAllText(path), Profiles.ProfileCatalog.JsonOptions) ?? new();
        }
        catch (JsonException)
        {
            // fall through to defaults; a corrupt file must never stop UPS monitoring
            return new MonitorSettings();
        }

        var defaults = new MonitorSettings();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(defaults, Profiles.ProfileCatalog.JsonOptions));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return defaults;
    }
}

/// <summary>What a UPS board says about itself: used to recognise the same model/unit on any USB port.</summary>
public sealed record BoardIdentity(string VidPid, string? Firmware, Model.UpsRating? Rating, string? SerialNumber)
{
    /// <summary>Text shown in the window and usable in settings.json, e.g. "0665:5161 · firmware V3.65 · F 220 V/5 A/24 V/50 Hz".</summary>
    public string Fingerprint =>
        string.Join(" · ", new[]
        {
            VidPid,
            Firmware is null ? "firmware necunoscut" : $"firmware {Firmware}",
            Rating is { } r ? string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"F {r.Voltage:0.#} V/{r.Current:0.#} A/{r.BatteryVoltage:0.##} V/{r.Frequency:0.#} Hz") : "F indisponibil",
            SerialNumber is null ? null : $"serie {SerialNumber}",
        }.Where(x => x is not null));
}

/// <summary>Board fingerprint condition; null fields are not checked.</summary>
public sealed record DeviceMatch
{
    /// <summary>"0665:5161"</summary>
    public string? VidPid { get; init; }
    /// <summary>Firmware from the "I" reply, e.g. "V3.65".</summary>
    public string? Firmware { get; init; }
    public double? Voltage { get; init; }
    public double? Current { get; init; }
    public double? BatteryVoltage { get; init; }
    public double? Frequency { get; init; }

    public bool Matches(BoardIdentity id)
    {
        if (VidPid is not null && !string.Equals(VidPid, id.VidPid, StringComparison.OrdinalIgnoreCase)) return false;
        if (Firmware is not null && !string.Equals(Firmware, id.Firmware, StringComparison.OrdinalIgnoreCase)) return false;
        if ((Voltage ?? Current ?? BatteryVoltage ?? Frequency) is not null && id.Rating is null) return false;
        var r = id.Rating;
        return Near(Voltage, r?.Voltage, 2) && Near(Current, r?.Current, 0.05) && Near(BatteryVoltage, r?.BatteryVoltage, 0.2) && Near(Frequency, r?.Frequency, 0.5);
    }

    private static bool Near(double? expected, double? actual, double tol) =>
        expected is null || (actual is { } a && Math.Abs(expected.Value - a) <= tol);

    public int Specificity => (VidPid is null ? 0 : 1) + (Firmware is null ? 0 : 2)
        + new[] { Voltage, Current, BatteryVoltage, Frequency }.Count(x => x is not null);

    /// <summary>Exact match for a fingerprint (what the window shows / "copy for settings").</summary>
    public static DeviceMatch From(BoardIdentity id) => new()
    {
        VidPid = id.VidPid,
        Firmware = id.Firmware,
        Voltage = id.Rating?.Voltage,
        Current = id.Rating?.Current,
        BatteryVoltage = id.Rating?.BatteryVoltage,
        Frequency = id.Rating?.Frequency,
    };
}

public sealed record DeviceOverride
{
    /// <summary>
    /// Only for boards with a USB serial number (id = "VIDPID-serial"). Port-based ids (no serial) are ignored:
    /// use <see cref="Match"/> instead.
    /// </summary>
    public string Id { get; init; } = "";
    /// <summary>Board fingerprint this setting applies to (see the "Amprentă placă" row in the window).</summary>
    public DeviceMatch? Match { get; init; }
    public string? DisplayName { get; init; }
    public double? BatteryNominalVoltage { get; init; }
    public bool? LoadMeasured { get; init; }
    public bool? TemperatureMeasured { get; init; }
}
