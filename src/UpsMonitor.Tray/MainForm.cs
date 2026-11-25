using System.Diagnostics;
using System.Globalization;
using UpsMonitor.Core.Engine;

namespace UpsMonitor.Tray;

/// <summary>Main status window: one card per UPS, the event list and the current mode.</summary>
internal sealed class MainForm : Form
{
    private readonly FlowLayoutPanel _cards = new()
    {
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoScroll = true,
        Padding = new Padding(12),
        BackColor = Color.FromArgb(0xF3, 0xF4, 0xF6),
    };
    private readonly Label _noUps = new()
    {
        Text = "Caut UPS-uri compatibile…\r\n\r\nConectează cablul USB al UPS-ului. Dacă este conectat și nu apare, încearcă alt port USB.",
        AutoSize = false,
        Width = 480,
        Height = 120,
        Font = new Font("Segoe UI", 11f),
        ForeColor = Color.DimGray,
        Margin = new Padding(8, 20, 8, 8),
    };
    private readonly Panel _shutdownBar = new() { Dock = DockStyle.Top, Height = 44, BackColor = Ui.Red, Visible = false, Padding = new Padding(12, 6, 12, 6) };
    private readonly Label _shutdownText = new() { Dock = DockStyle.Fill, ForeColor = Color.White, Font = new Font("Segoe UI", 10f, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button _cancelShutdown = new() { Text = "Anulează oprirea", Dock = DockStyle.Right, Width = 140, BackColor = Color.White };
    private readonly ListView _events = new()
    {
        Dock = DockStyle.Bottom,
        Height = 170,
        View = View.Details,
        FullRowSelect = true,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
        Font = new Font("Segoe UI", 9f),
    };
    private readonly ToolStripStatusLabel _mode = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Dictionary<string, UpsCard> _cardById = new();
    private string _dataDir = "";

    public event Action? CancelShutdownRequested;

    /// <summary>When false, closing the window only hides it in the tray.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool AllowClose { get; set; }

    public MainForm()
    {
        Text = "UPS Monitor";
        Width = 600;
        Height = 820;
        MinimumSize = new Size(540, 560);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9f);
        Icon = Ui.MakeIcon(Ui.Gray, 100);

        _events.Columns.Add("Ora", 130);
        _events.Columns.Add("Eveniment", 420);

        _cancelShutdown.Click += (_, _) => CancelShutdownRequested?.Invoke();
        _shutdownBar.Controls.Add(_shutdownText);
        _shutdownBar.Controls.Add(_cancelShutdown);

        var eventsTitle = new Label { Text = "Evenimente", Dock = DockStyle.Bottom, Height = 24, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), Padding = new Padding(10, 4, 0, 0) };
        var status = new StatusStrip();
        status.Items.Add(_mode);
        var openData = new ToolStripStatusLabel("Folder date") { IsLink = true };
        openData.Click += (_, _) => { if (Directory.Exists(_dataDir)) Process.Start("explorer.exe", _dataDir); };
        status.Items.Add(openData);

        _cards.Controls.Add(_noUps);
        _cards.SizeChanged += (_, _) => ResizeCards();

        Controls.Add(_cards);
        Controls.Add(_shutdownBar);
        Controls.Add(eventsTitle);
        Controls.Add(_events);
        Controls.Add(status);
    }

    public void SetMode(string description, string dataDir)
    {
        _mode.Text = description;
        _dataDir = dataDir;
    }

    public void ShowSnapshot(MonitorSnapshot s)
    {
        _noUps.Visible = s.Ups.Count == 0;

        foreach (var gone in _cardById.Keys.Except(s.Ups.Select(u => u.Id)).ToList())
        {
            _cards.Controls.Remove(_cardById[gone]);
            _cardById[gone].Dispose();
            _cardById.Remove(gone);
        }
        foreach (var u in s.Ups)
        {
            if (!_cardById.TryGetValue(u.Id, out var card))
            {
                card = new UpsCard(u.Id);
                _cardById[u.Id] = card;
                _cards.Controls.Add(card);
                ResizeCards();
            }
            card.UpdateState(u);
        }

        var sd = s.Shutdown;
        _shutdownBar.Visible = sd.Pending;
        if (sd.Pending && sd.Deadline is { } deadline)
        {
            var left = Math.Max(0, (int)Math.Ceiling((deadline - DateTimeOffset.Now).TotalSeconds));
            _shutdownText.Text = $"Oprire PC în {left} s{(sd.DryRun ? " (MOD TEST)" : "")} – {sd.Reason}";
        }

        var overall = Ui.Evaluate(s);
        Text = overall switch
        {
            Ui.Overall.Online => "UPS Monitor – în priză",
            Ui.Overall.OnBattery => "UPS Monitor – PE BATERIE",
            Ui.Overall.BatteryLow => "UPS Monitor – BATERIE DESCĂRCATĂ",
            Ui.Overall.Fault => "UPS Monitor – DEFECT UPS",
            Ui.Overall.Off => "UPS Monitor – UPS oprit",
            Ui.Overall.NoUps => "UPS Monitor – caut UPS",
            _ => "UPS Monitor",
        };
    }

    public void AddEvent(UpsEvent e, bool atTop = true)
    {
        var item = new ListViewItem(e.Time.ToLocalTime().ToString("dd.MM HH:mm:ss", CultureInfo.InvariantCulture));
        item.SubItems.Add(e.Message);
        item.ForeColor = e.Kind switch
        {
            UpsEventKind.PowerFailed or UpsEventKind.BatteryLow or UpsEventKind.ShutdownScheduled or UpsEventKind.ShutdownExecuted => Ui.Red,
            UpsEventKind.PowerRestored or UpsEventKind.Connected => Ui.Green,
            UpsEventKind.UpsFault => Ui.Purple,
            _ => Color.Black,
        };
        if (atTop) _events.Items.Insert(0, item); else _events.Items.Add(item);
        while (_events.Items.Count > 500) _events.Items.RemoveAt(_events.Items.Count - 1);
    }

    public void SetEvents(IReadOnlyList<UpsEvent> newestFirst)
    {
        _events.BeginUpdate();
        _events.Items.Clear();
        foreach (var e in newestFirst) AddEvent(e, atTop: false);
        _events.EndUpdate();
    }

    private void ResizeCards()
    {
        var width = _cards.ClientSize.Width - _cards.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth;
        foreach (Control c in _cards.Controls) c.Width = Math.Max(400, width);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!AllowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }
}
