using System.Globalization;
using UpsMonitor.Core.Model;

namespace UpsMonitor.Tray;

/// <summary>Shows one UPS: status banner, battery gauge and measured values.</summary>
internal sealed class UpsCard : UserControl
{
    private readonly Panel _banner = new() { Dock = DockStyle.Top, Height = 74, Padding = new Padding(14, 8, 14, 8) };
    private readonly Label _title = new() { Dock = DockStyle.Top, Height = 34, ForeColor = Color.White, Font = new Font("Segoe UI", 18f, FontStyle.Bold) };
    private readonly Label _detail = new() { Dock = DockStyle.Fill, ForeColor = Color.White, Font = new Font("Segoe UI", 9.5f) };
    private readonly Label _name = new() { AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Margin = new Padding(0, 0, 0, 6) };
    private readonly Label _percent = new() { AutoSize = true, Font = new Font("Segoe UI", 26f, FontStyle.Bold), Margin = new Padding(0, 0, 10, 0) };
    private readonly ProgressBar _bar = new() { Width = 300, Height = 22, Maximum = 100, Margin = new Padding(0, 16, 0, 0) };
    private readonly Label _note = new() { AutoSize = true, ForeColor = Color.DimGray, Font = new Font("Segoe UI", 8.5f), Margin = new Padding(0, 0, 0, 8) };
    private readonly Dictionary<string, Label> _values = new();

    private static readonly string[] Rows =
    [
        "Tensiune rețea", "Tensiune ieșire", "Tensiune baterie", "Sarcină", "Frecvență", "Temperatură",
        "În starea actuală de", "Ultima citire", "Valori nominale", "Dispozitiv",
    ];

    public string UpsId { get; }

    public UpsCard(string upsId)
    {
        UpsId = upsId;
        BackColor = Color.White;
        Margin = new Padding(0, 0, 0, 12);
        Padding = new Padding(0);
        BorderStyle = BorderStyle.FixedSingle;

        _banner.Controls.Add(_detail);
        _banner.Controls.Add(_title);

        var body = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(14, 10, 14, 10),
            AutoSize = true,
        };
        body.Controls.Add(_name);
        body.Controls.Add(new Label { Text = "Acumulator", AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) });
        var gauge = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
        gauge.Controls.Add(_percent);
        gauge.Controls.Add(_bar);
        body.Controls.Add(gauge);
        body.Controls.Add(_note);

        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        foreach (var row in Rows)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(new Label { Text = row + ":", AutoSize = true, Font = new Font("Segoe UI", 9.5f), Margin = new Padding(0, 2, 0, 2) });
            var v = new Label { Text = "–", AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), Margin = new Padding(0, 2, 0, 2) };
            _values[row] = v;
            grid.Controls.Add(v);
        }
        body.Controls.Add(grid);

        Controls.Add(body);
        Controls.Add(_banner);
        AutoSize = false;
        Height = 470;
    }

    public void UpdateState(UpsState s)
    {
        var (color, title, detail) = Ui.Describe(s);
        _banner.BackColor = color;
        _title.Text = title;
        _detail.Text = detail;
        _name.Text = s.DisplayName;

        var c = CultureInfo.GetCultureInfo("ro-RO");
        var r = s.Reading;
        if (s.Battery is { } b && r is not null)
        {
            _percent.Text = $"{b.Percent}%";
            _bar.Value = Math.Clamp(b.Percent, 0, 100);
            _note.Text = Ui.BatteryNote(b);
        }
        else
        {
            _percent.Text = "–%";
            _bar.Value = 0;
            _note.Text = "fără date";
        }

        Set("Tensiune rețea", r is null ? "–" : string.Format(c, "{0:0.0} V", r.InputVoltage));
        Set("Tensiune ieșire", r is null ? "–" : string.Format(c, "{0:0.0} V", r.OutputVoltage));
        Set("Tensiune baterie", r is null ? "–" : string.Format(c, "{0:0.00} V", r.BatteryVoltage));
        Set("Sarcină", r is null ? "–" : s.LoadMeasured ? $"{r.LoadPercent} %" : $"{r.LoadPercent} % (nemăsurat de acest model)");
        Set("Frecvență", r is null ? "–" : string.Format(c, "{0:0.0} Hz", r.Frequency));
        Set("Temperatură", r is null ? "–" : s.TemperatureMeasured ? string.Format(c, "{0:0.0} °C", r.Temperature) : "nemăsurată de acest model");
        Set("În starea actuală de", Ui.Duration(DateTimeOffset.Now - s.StateSince));
        Set("Ultima citire", s.LastReadingTime is { } t ? t.ToLocalTime().ToString("HH:mm:ss", c) : "–");
        Set("Valori nominale", s.Rating is { } f
            ? string.Format(c, "{0:0} V · {1:0} A · baterie {2:0} V · {3:0} Hz", f.Voltage, f.Current, f.BatteryVoltage, f.Frequency)
            : "–");
        Set("Dispozitiv", $"USB {s.VidPid} · {s.DriverId}");
    }

    private void Set(string row, string text)
    {
        if (_values[row].Text != text) _values[row].Text = text;
    }
}
