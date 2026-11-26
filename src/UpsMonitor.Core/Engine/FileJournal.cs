using System.Globalization;
using System.Text;
using System.Text.Json;
using UpsMonitor.Core.Model;

namespace UpsMonitor.Core.Engine;

public interface IEventJournal
{
    void WriteEvent(UpsEvent e);
    void WriteSample(UpsState state);
    IReadOnlyList<UpsEvent> ReadRecentEvents(int max);
}

/// <summary>
/// Stores events as JSON lines (events.jsonl) and periodic readings as monthly CSV files (history-YYYY-MM.csv).
/// </summary>
public sealed class FileJournal : IEventJournal
{
    private readonly string _dir;
    private readonly object _lock = new();

    public FileJournal(string directory)
    {
        _dir = directory;
        Directory.CreateDirectory(_dir);
    }

    private string EventsPath => Path.Combine(_dir, "events.jsonl");

    public void WriteEvent(UpsEvent e)
    {
        var line = JsonSerializer.Serialize(e, Profiles.ProfileCatalog.JsonOptions).Replace("\r", "").Replace("\n", "");
        Append(EventsPath, line + "\n");
        RotateIfLarge(EventsPath, 5_000_000);
    }

    public void WriteSample(UpsState s)
    {
        var r = s.Reading;
        if (r is null) return;
        var path = Path.Combine(_dir, $"history-{r.Time:yyyy-MM}.csv");
        var header = !File.Exists(path)
            ? "time;ups;power;input_v;output_v;load_pct;freq_hz;battery_v;battery_pct;battery_mode;temp_c;status_bits\n"
            : "";
        var c = CultureInfo.InvariantCulture;
        // Empty cell = value not provided by this UPS.
        static string F(double? v, string fmt) => v is { } x ? x.ToString(fmt, CultureInfo.InvariantCulture) : "";
        var row = string.Join(';',
            r.Time.ToString("yyyy-MM-dd HH:mm:ss", c), s.Id, s.Power,
            F(r.InputVoltage, "0.0"), F(r.OutputVoltage, "0.0"), F(r.LoadPercent, "0"),
            F(r.Frequency, "0.0"), F(r.BatteryVoltage, "0.00"),
            s.Battery is { Mode: not BatteryMode.Unknown } b ? b.Percent.ToString(c) : "", s.Battery?.Mode ?? BatteryMode.Unknown,
            F(r.Temperature, "0.0"), r.StatusBits);
        Append(path, header + row + "\n");
    }

    public IReadOnlyList<UpsEvent> ReadRecentEvents(int max)
    {
        lock (_lock)
        {
            if (!File.Exists(EventsPath)) return [];
            var result = new List<UpsEvent>();
            foreach (var line in File.ReadLines(EventsPath).Reverse().Take(max))
            {
                try
                {
                    var e = JsonSerializer.Deserialize<UpsEvent>(line, Profiles.ProfileCatalog.JsonOptions);
                    if (e is not null) result.Add(e);
                }
                catch (JsonException) { }
            }
            return result;
        }
    }

    private void Append(string path, string text)
    {
        lock (_lock)
        {
            try { File.AppendAllText(path, text, Encoding.UTF8); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private void RotateIfLarge(string path, long maxBytes)
    {
        lock (_lock)
        {
            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > maxBytes) File.Move(path, path + ".old", overwrite: true);
            }
            catch (IOException) { }
        }
    }
}
