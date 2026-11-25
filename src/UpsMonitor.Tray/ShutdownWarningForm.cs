using UpsMonitor.Core.Engine;

namespace UpsMonitor.Tray;

/// <summary>Always-on-top countdown shown before the PC is turned off.</summary>
internal sealed class ShutdownWarningForm : Form
{
    private readonly Label _countdown = new() { Dock = DockStyle.Top, Height = 64, Font = new Font("Segoe UI", 26f, FontStyle.Bold), ForeColor = Color.White, TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _reason = new() { Dock = DockStyle.Top, Height = 56, Font = new Font("Segoe UI", 10f), ForeColor = Color.White, TextAlign = ContentAlignment.MiddleCenter };
    private readonly Button _cancel = new() { Text = "Anulează oprirea", Width = 180, Height = 36, BackColor = Color.White, Font = new Font("Segoe UI", 10f, FontStyle.Bold) };

    public event Action? CancelRequested;

    public ShutdownWarningForm()
    {
        Text = "UPS Monitor – oprire PC";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        TopMost = true;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(460, 210);
        BackColor = Ui.Red;

        var title = new Label { Text = "PC-ul se va opri – UPS-ul merge pe baterie", Dock = DockStyle.Top, Height = 40, Font = new Font("Segoe UI", 11f, FontStyle.Bold), ForeColor = Color.White, TextAlign = ContentAlignment.MiddleCenter };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 140, 0) };
        _cancel.Click += (_, _) => CancelRequested?.Invoke();
        buttons.Controls.Add(_cancel);

        Controls.Add(buttons);
        Controls.Add(_reason);
        Controls.Add(_countdown);
        Controls.Add(title);
    }

    public void UpdateInfo(ShutdownInfo info)
    {
        if (info.Deadline is { } deadline)
        {
            var left = Math.Max(0, (int)Math.Ceiling((deadline - DateTimeOffset.Now).TotalSeconds));
            _countdown.Text = $"{left} s";
        }
        _reason.Text = (info.Reason ?? "") + (info.DryRun ? "\r\n(MOD TEST – PC-ul nu va fi oprit efectiv)" : "\r\nSalvează-ți lucrul acum.");
    }
}
