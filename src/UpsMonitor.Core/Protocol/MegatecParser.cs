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
            Temperature = double.TryParse(m.Groups["temp"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t : double.NaN,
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
    [GeneratedRegex(@"(?<vin>\d{1,3}\.\d) (?<vf>\d+(\.\d+)?) (?<vout>\d+(\.\d+)?) (?<load>\d+) (?<hz>\d+(\.\d+)?) (?<vbat>\d+(\.\d+)?) (?<temp>-?\d+(\.\d+)?|-+\.-) (?<bits>[01]{8})\s*$")]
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
        return r is null ? null : r with { InputVoltageReliable = m.Groups["vin"].Value.Length >= 5 };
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
