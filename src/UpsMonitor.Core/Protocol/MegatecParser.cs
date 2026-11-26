using System.Globalization;
using System.Text.RegularExpressions;
using UpsMonitor.Core.Model;

namespace UpsMonitor.Core.Protocol;

/// <summary>Parses Megatec (Q1 / F) protocol replies.</summary>
public static partial class MegatecParser
{
    // (232.0 000.0 231.0 000 50.0 13.6 30.8 00001001
    [GeneratedRegex(@"^\((?<vin>\d+(\.\d+)?) (?<vf>\d+(\.\d+)?) (?<vout>\d+(\.\d+)?) (?<load>\d+) (?<hz>\d+(\.\d+)?) (?<vbat>\d+(\.\d+)?) (?<temp>-?\d+(\.\d+)?|-+\.-) (?<bits>[01]{8})")]
    private static partial Regex Q1Regex();

    // #220.0 003 12.00 50.0
    [GeneratedRegex(@"^#(?<v>\d+(\.\d+)?) (?<i>\d+(\.\d+)?) (?<vb>\d+(\.\d+)?) (?<hz>\d+(\.\d+)?)")]
    private static partial Regex FRegex();

    public static UpsReading? ParseQ1(string line, DateTimeOffset? time = null)
    {
        var m = Q1Regex().Match(line.Trim());
        if (!m.Success) return null;
        var bits = m.Groups["bits"].Value;
        return new UpsReading
        {
            Time = time ?? DateTimeOffset.Now,
            InputVoltage = D(m, "vin"),
            InputFaultVoltage = D(m, "vf"),
            OutputVoltage = D(m, "vout"),
            LoadPercent = int.Parse(m.Groups["load"].Value, CultureInfo.InvariantCulture),
            Frequency = D(m, "hz"),
            BatteryVoltage = D(m, "vbat"),
            // "--.-" = the UPS has no temperature sensor
            Temperature = double.TryParse(m.Groups["temp"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t : null,
            StatusBits = bits,
            OnBattery = bits[0] == '1',
            BatteryLow = bits[1] == '1',
            AvrActive = bits[2] == '1',
            UpsFault = bits[3] == '1',
            LineInteractive = bits[4] == '1',
            TestInProgress = bits[5] == '1',
            ShutdownActive = bits[6] == '1',
            BeeperOn = bits[7] == '1',
        };
    }

    // Same fields without relying on the leading '(' : some USB chips overwrite the first character(s).
    // vin may have lost all its digits before the decimal point (MEC0003 overwrites the first 4 characters: "*\x04\tÌ.4 …").
    [GeneratedRegex(@"(?<vin>\d{0,3}\.\d) (?<vf>\d+(\.\d+)?) (?<vout>\d+(\.\d+)?) (?<load>\d+) (?<hz>\d+(\.\d+)?) (?<vbat>\d+(\.\d+)?) (?<temp>-?\d+(\.\d+)?|-+\.-) (?<bits>[01]{8})\s*$")]
    private static partial Regex Q1LenientRegex();

    /// <summary>
    /// Parses a Q1 reply whose first characters may be corrupted (string-descriptor UPS chips).
    /// If the input-voltage field lost digits, <see cref="UpsReading.InputVoltageReliable"/> is false.
    /// </summary>
    public static UpsReading? ParseQ1Lenient(string line, DateTimeOffset? time = null)
    {
        var strict = ParseQ1(line, time);
        if (strict is not null) return strict;

        var m = Q1LenientRegex().Match(line);
        if (!m.Success) return null;
        var rebuilt = "(" + m.Groups["vin"].Value.PadLeft(5, '0') + line[(m.Groups["vin"].Index + m.Groups["vin"].Length)..];
        var r = ParseQ1(rebuilt, time);
        if (r is null) return null;
        // If digits of the input voltage were lost, do not show a wrong value: mark it unavailable.
        return m.Groups["vin"].Value.Length >= 5 ? r : r with { InputVoltage = null, InputVoltageReliable = false };
    }

    // "BL045" – battery level in percent (vendor query 0xF3 on MEC0003 / hunnox-type chips)
    [GeneratedRegex(@"BL(?<pct>\d{1,3})\s*$")]
    private static partial Regex BlRegex();

    /// <summary>Battery level reported by the UPS ("BL045" → 45), or null.</summary>
    public static int? ParseBL(string? line)
    {
        if (line is null) return null;
        var m = BlRegex().Match(line.Trim());
        if (!m.Success) return null;
        var v = int.Parse(m.Groups["pct"].Value, CultureInfo.InvariantCulture);
        return v is >= 0 and <= 100 ? v : null;
    }

    /// <summary>Megatec "I" reply: #Company(15) Model(10) Version(10). Fields may be blank (the tested boards send only the version).</summary>
    public sealed record UpsInfo(string? Company, string? Model, string? Firmware);

    public static UpsInfo? ParseI(string? line)
    {
        if (line is null) return null;
        var s = line.TrimEnd('\r', '\n');
        var hash = s.IndexOf('#');
        if (hash < 0) return null;
        s = s[hash..];
        string? Field(int start, int length)
        {
            if (s.Length <= start) return null;
            var f = s.Substring(start, Math.Min(length, s.Length - start)).Trim();
            return f.Length == 0 ? null : f;
        }
        var info = new UpsInfo(Field(1, 15), Field(17, 10), Field(28, 10));
        // Boards that do not respect the fixed layout: take the last token as the firmware.
        if (info is { Company: null, Model: null, Firmware: null })
        {
            var tokens = s[1..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) return null;
            info = info with { Firmware = tokens[^1] };
        }
        return info;
    }

    public static UpsRating? ParseF(string line)
    {
        var m = FRegex().Match(line.Trim());
        if (!m.Success) return null;
        var rating = new UpsRating(D(m, "v"), D(m, "i"), D(m, "vb"), D(m, "hz"));
        // A switched-off UPS answers "#000.0 0.0 00.00 00.0": that is not a rating.
        return rating is { Voltage: 0, Current: 0, BatteryVoltage: 0, Frequency: 0 } ? null : rating;
    }

    private static double D(Match m, string group) =>
        double.Parse(m.Groups[group].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
}
