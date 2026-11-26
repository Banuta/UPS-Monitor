using System.Diagnostics;
using UpsMonitor.Core.Model;

namespace UpsMonitor.Tray;

/// <summary>A device that may be a UPS but is being identified or is not recognized; offers the diagnostic report.</summary>
internal sealed class UnknownDeviceView : UserControl
{
    private readonly Label _title = Theme.MakeLabel("", Theme.Title);
    private readonly Label _status = Theme.MakeLabel("", Theme.BodyBold);
    private readonly Label _text = Theme.MakeLabel("", Theme.Body, Theme.Text, autoSize: false);
    private readonly Button _open = Theme.MakeButton("Deschide raportul de diagnostic", primary: true);
    private string? _report;

    public UnknownDeviceView()
    {
        BackColor = Theme.Background;
        var card = new CardPanel { Location = new Point(20, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        _title.Location = new Point(22, 18);
        _status.Location = new Point(24, 58);
        _text.Location = new Point(24, 92);
        _open.Visible = false;
        _open.Click += (_, _) =>
        {
            if (_report is not null && File.Exists(_report)) Process.Start("explorer.exe", $"/select,\"{_report}\"");
        };
        card.Controls.AddRange([_title, _status, _text, _open]);
        Controls.Add(card);
        Resize += (_, _) =>
        {
            card.Size = new Size(Math.Max(500, ClientSize.Width - 40), 330);
            _text.Size = new Size(card.Width - 48, 170);
            _open.Location = new Point(24, 270);
        };
    }

    public void UpdateDevice(UnknownDevice d)
    {
        var identifying = d.Status == "identifying";
        _title.Text = $"USB {d.VidPid}" + (string.IsNullOrWhiteSpace(d.Product) ? "" : $" – {d.Product}");
        _status.ForeColor = identifying ? Ui.Gray : Ui.Purple;
        _status.Text = identifying ? "Se identifică… (doar interogări de citire)" : "Dispozitiv nerecunoscut";
        var lines = new List<string>
        {
            $"Producător: {d.Manufacturer ?? "indisponibil"}    Număr de serie: {d.SerialNumber ?? "indisponibil"}",
            $"Pagină HID: 0x{d.UsagePage:X4}    ID Windows: {d.InstanceId}",
            "",
            identifying
                ? "Încerc protocoalele cunoscute…"
                : "Niciun protocol cunoscut nu a răspuns: " + (d.Attempts.Count == 0 ? "–" : string.Join("; ", d.Attempts)),
        };
        if (!identifying)
            lines.Add(d.ReportPath is null
                ? "Raportul de diagnostic nu a putut fi salvat."
                : "Trimite raportul de diagnostic pentru a adăuga suportul acestui model (vezi docs/ADAUGARE_MODELE.md).");
        _text.Text = string.Join(Environment.NewLine, lines);
        _report = d.ReportPath;
        _open.Visible = d.ReportPath is not null;
    }
}
