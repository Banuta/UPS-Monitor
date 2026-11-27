using System.Diagnostics;
using System.Globalization;
using UpsMonitor.Core.Engine;
using UpsMonitor.Core.Model;
using PowerState = UpsMonitor.Core.Model.PowerState;

namespace UpsMonitor.Tray;

/// <summary>
/// Main window: a dark sidebar with the UPS list (status color + battery %) and the event log entry, and a content
/// area showing the selected UPS (tabs), an unrecognized device, or the event log.
/// </summary>
internal sealed class MainForm : Form
{
    private const string EventsKey = "::events";

    private readonly Panel _sidebar = new() { Dock = DockStyle.Left, Width = 270, BackColor = Theme.Sidebar };
    private readonly NavList _devices = new() { Dock = DockStyle.Top, ItemHeight = 64, EmptyText = "Niciun UPS conectat.\nConectează cablul USB al UPS-ului." };
    private readonly NavList _sections = new() { Dock = DockStyle.Top, ItemHeight = 56 };
    private readonly CompanyFooter _footer = new() { Dock = DockStyle.Bottom };

    private readonly Panel _content = new() { Dock = DockStyle.Fill, BackColor = Theme.Background };
    private readonly Panel _shutdownBar = new() { Dock = DockStyle.Top, Height = 50, BackColor = Ui.Red, Visible = false, Padding = new Padding(20, 9, 20, 9) };
    private readonly Label _shutdownText = new() { Dock = DockStyle.Fill, ForeColor = Color.White, Font = Theme.Section, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button _cancelShutdown = Theme.MakeButton("Anulează oprirea PC-ului");

    private readonly Dictionary<string, UpsView> _views = new();
    private readonly Dictionary<string, UnknownDeviceView> _unknown = new(StringComparer.OrdinalIgnoreCase);
    private readonly EventsView _events = new() { Dock = DockStyle.Fill, Visible = false };
    private readonly EmptyView _empty = new() { Dock = DockStyle.Fill };
    private string? _selected;
    private MonitorSnapshot? _last;

    public event Action? CancelShutdownRequested;

    /// <summary>Sends a UPS command (already confirmed by the user in the view).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<string, UpsCommand, Task<UpsCommandResult>>? CommandHandler { get; set; }

    /// <summary>When false, closing the window only hides it in the tray.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool AllowClose { get; set; }

    public MainForm()
    {
        Text = "UPS Monitor";
        Size = new Size(1180, 820);
        MinimumSize = new Size(980, 640);
        StartPosition = FormStartPosition.CenterScreen;
        Font = Theme.Body;
        BackColor = Theme.Background;
        Icon = Ui.MakeIcon(Ui.Gray, 100);

        // sidebar
        var brand = new BrandHeader { Dock = DockStyle.Top };
        var devicesTitle = SidebarCaption("DISPOZITIVE");
        var sectionsTitle = SidebarCaption("JURNAL");
        _sections.SetItems([new NavList.Item(EventsKey, "Evenimente", "Istoricul tuturor UPS-urilor", Theme.Accent, null)]);
        _devices.SelectedChanged += Select;
        _sections.SelectedChanged += Select;
        var edge = new Panel { Dock = DockStyle.Right, Width = 1, BackColor = Theme.SidebarLine };
        _sidebar.Controls.Add(_sections);
        _sidebar.Controls.Add(sectionsTitle);
        _sidebar.Controls.Add(_devices);
        _sidebar.Controls.Add(devicesTitle);
        _sidebar.Controls.Add(brand);
        _sidebar.Controls.Add(_footer);
        _sidebar.Controls.Add(edge);

        // content
        _cancelShutdown.Dock = DockStyle.Right;
        _cancelShutdown.Click += (_, _) => CancelShutdownRequested?.Invoke();
        _shutdownBar.Controls.Add(_shutdownText);
        _shutdownBar.Controls.Add(_cancelShutdown);
        _content.Controls.Add(_empty);
        _content.Controls.Add(_events);

        Controls.Add(_content);
        Controls.Add(_shutdownBar);
        Controls.Add(_sidebar);
    }

    private static Label SidebarCaption(string text) => new()
    {
        Text = text,
        Dock = DockStyle.Top,
        Height = 34,
        ForeColor = Theme.SidebarMuted,
        Font = Theme.Caption,
        Padding = new Padding(22, 14, 0, 0),
        BackColor = Theme.Sidebar,
    };

    /// <summary>Where the data comes from (service or local mode). Not shown: the window is meant for operators.</summary>
    public void SetMode(string description, string dataDir) { }

    public void ShowSnapshot(MonitorSnapshot s)
    {
        _last = s;
        SuspendLayout();

        // UPS views
        foreach (var gone in _views.Keys.Except(s.Ups.Select(u => u.Id)).ToList())
        {
            _content.Controls.Remove(_views[gone]);
            _views[gone].Dispose();
            _views.Remove(gone);
        }
        foreach (var u in s.Ups)
        {
            if (!_views.TryGetValue(u.Id, out var view))
            {
                view = new UpsView(u.Id, (id, c) => CommandHandler?.Invoke(id, c)
                    ?? Task.FromResult(new UpsCommandResult(false, "Aplicația nu este conectată la monitor."))) { Dock = DockStyle.Fill, Visible = false };
                _views[u.Id] = view;
                _content.Controls.Add(view);
            }
            view.UpdateState(u);
        }

        // devices being identified / not recognized
        foreach (var gone in _unknown.Keys.Except(s.UnknownDevices.Select(d => d.Path), StringComparer.OrdinalIgnoreCase).ToList())
        {
            _content.Controls.Remove(_unknown[gone]);
            _unknown[gone].Dispose();
            _unknown.Remove(gone);
        }
        foreach (var d in s.UnknownDevices)
        {
            if (!_unknown.TryGetValue(d.Path, out var view))
            {
                view = new UnknownDeviceView { Dock = DockStyle.Fill, Visible = false };
                _unknown[d.Path] = view;
                _content.Controls.Add(view);
            }
            view.UpdateDevice(d);
        }

        // sidebar list
        var items = s.Ups.Select(u =>
        {
            var (color, title, _) = Ui.Describe(u);
            if (u.Reading is { WorkMode: UpsWorkMode.Bypass } && u.Connection == ConnectionState.Connected)
                (color, title) = (Color.FromArgb(0xC2, 0x8A, 0x00), "OCOLIRE (BYPASS)");
            var badge = u.Battery is { } b && u.Reading is not null && u.Power != PowerState.UpsOff ? $"{b.Percent}%" : null;
            return new NavList.Item(u.Id, u.DisplayName, Capitalize(title), color, badge);
        }).Concat(s.UnknownDevices.Select(d => new NavList.Item(d.Path, $"USB {d.VidPid} {d.Product}".Trim(),
            d.Status == "identifying" ? "Se identifică…" : "Nerecunoscut", d.Status == "identifying" ? Ui.Gray : Ui.Purple, null))).ToList();
        _devices.SetItems(items);

        // keep a valid selection
        var keys = items.Select(i => i.Key).Append(EventsKey).ToList();
        if (_selected is null || !keys.Contains(_selected)) Select(items.FirstOrDefault()?.Key ?? (_selected == EventsKey ? EventsKey : null));
        else ApplySelection();

        var sd = s.Shutdown;
        _shutdownBar.Visible = sd.Pending;
        if (sd.Pending && sd.Deadline is { } deadline)
        {
            var left = Math.Max(0, (int)Math.Ceiling((deadline - DateTimeOffset.Now).TotalSeconds));
            _shutdownText.Text = $"Oprire PC în {left} s{(sd.DryRun ? " (MOD TEST)" : "")} – {sd.Reason}";
        }

        Text = Ui.Evaluate(s) switch
        {
            Ui.Overall.Online => "UPS Monitor – în priză",
            Ui.Overall.OnBattery => "UPS Monitor – PE BATERIE",
            Ui.Overall.BatteryLow => "UPS Monitor – BATERIE DESCĂRCATĂ",
            Ui.Overall.Fault => "UPS Monitor – DEFECT UPS",
            Ui.Overall.Off => "UPS Monitor – UPS-ul nu trimite date",
            Ui.Overall.NoUps => "UPS Monitor – caut UPS",
            _ => "UPS Monitor",
        };
        ResumeLayout();
    }

    private static string Capitalize(string upper) =>
        upper.Length == 0 ? upper : char.ToUpper(upper[0], CultureInfo.CurrentCulture) + upper[1..].ToLower(CultureInfo.CurrentCulture);

    private void Select(string? key)
    {
        _selected = key;
        _devices.Select(key == EventsKey ? null : key);
        _sections.Select(key == EventsKey ? key : null);
        ApplySelection();
    }

    private void ApplySelection()
    {
        foreach (var (id, v) in _views) v.Visible = id == _selected;
        foreach (var (path, v) in _unknown) v.Visible = string.Equals(path, _selected, StringComparison.OrdinalIgnoreCase);
        _events.Visible = _selected == EventsKey;
        _empty.Visible = _selected is null;
    }

    public void AddEvent(UpsEvent e, bool atTop = true) => _events.Add(e, atTop);

    public void SetEvents(IReadOnlyList<UpsEvent> newestFirst) => _events.SetAll(newestFirst);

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

    /// <summary>Company logo (TED Electric) with the application name under it, at the top of the sidebar.</summary>
    private sealed class BrandHeader : Control
    {
        private static readonly Image? Logo = LoadLogo();

        private static Image? LoadLogo()
        {
            using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("UpsMonitor.Tray.logo-ted.png");
            return stream is null ? null : new Bitmap(Image.FromStream(stream));
        }

        public BrandHeader()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Sidebar;
            Height = 192;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            var y = 24;
            if (Logo is not null)
            {
                var w = Width - 48;
                var h = (int)(w * (double)Logo.Height / Logo.Width);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(Logo, new Rectangle(24, y, w, h));
                y += h + 18;
            }
            using (var accent = new SolidBrush(Theme.BrandCyan)) g.FillRectangle(accent, 24, y + 3, 3, 34);
            TextRenderer.DrawText(g, "UPS Monitor", Theme.Brand, new Point(35, y), Theme.BrandCharcoal, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "Monitorizare surse UPS", Theme.Small, new Point(36, y + 23), Theme.SidebarMuted, TextFormatFlags.NoPadding);
            using var line = new Pen(Theme.SidebarLine);
            g.DrawLine(line, 20, Height - 1, Width - 20, Height - 1);
        }
    }

    /// <summary>Company links at the bottom of the sidebar (open in the default browser).</summary>
    private sealed class CompanyFooter : Panel
    {
        private static readonly (string Text, string Url)[] Links =
        [
            ("globstar.ro", "https://globstar.ro"),
            ("serviceups.globstar.ro", "https://serviceups.globstar.ro"),
        ];

        public CompanyFooter()
        {
            BackColor = Theme.Sidebar;
            Height = 112;
            Padding = new Padding(24, 14, 12, 12);
            var title = new Label { Text = "SERVICE ȘI SUPORT", Font = Theme.Caption, ForeColor = Theme.SidebarMuted, AutoSize = true, Location = new Point(24, 16), BackColor = Color.Transparent };
            Controls.Add(title);
            var y = 40;
            foreach (var (text, url) in Links)
            {
                var link = new LinkLabel
                {
                    Text = "↗  " + text,
                    Font = Theme.BodyBold,
                    AutoSize = true,
                    Location = new Point(24, y),
                    LinkColor = Theme.Accent,
                    ActiveLinkColor = Theme.BrandCharcoal,
                    VisitedLinkColor = Theme.Accent,
                    LinkBehavior = LinkBehavior.HoverUnderline,
                    BackColor = Color.Transparent,
                };
                link.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                Controls.Add(link);
                y += 26;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var line = new Pen(Theme.SidebarLine);
            e.Graphics.DrawLine(line, 20, 0, Width - 20, 0);
        }
    }
}

/// <summary>Shown while no UPS is connected.</summary>
internal sealed class EmptyView : Control
{
    public EmptyView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        BackColor = Theme.Background;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        var r = new Rectangle(0, Height / 2 - 70, Width, 40);
        TextRenderer.DrawText(g, "Caut UPS-uri conectate…", Theme.Title, r, Theme.Text, TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, "Conectează cablul USB al UPS-ului. Apare aici automat, în câteva secunde.\nDacă este conectat și nu apare, încearcă alt port USB.",
            Theme.Body, new Rectangle(40, Height / 2 - 20, Width - 80, 60), Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak);
    }
}

/// <summary>Event log of all UPS units, newest first, color-coded by kind.</summary>
internal sealed class EventsView : UserControl
{
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
        BorderStyle = BorderStyle.None,
        Font = Theme.Body,
    };

    public EventsView()
    {
        BackColor = Theme.Background;
        Padding = new Padding(20);
        var card = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(16, 54, 16, 16) };
        var title = Theme.MakeLabel("Evenimente", Theme.Section);
        title.Location = new Point(18, 16);
        _list.Columns.Add("Data și ora", 140);
        _list.Columns.Add("Tip", 150);
        _list.Columns.Add("Eveniment", 800);
        card.Controls.Add(_list);
        card.Controls.Add(title);
        Controls.Add(card);
    }

    private static (string Text, Color Color) Kind(UpsEventKind k) => k switch
    {
        UpsEventKind.PowerFailed => ("Curent picat", Ui.Red),
        UpsEventKind.PowerRestored => ("Curent revenit", Ui.Green),
        UpsEventKind.BatteryLow => ("Baterie descărcată", Ui.Red),
        UpsEventKind.UpsFault => ("Defect / fără date", Ui.Purple),
        UpsEventKind.Connected => ("Conectat", Ui.Green),
        UpsEventKind.Disconnected => ("Deconectat", Ui.Gray),
        UpsEventKind.NoResponse => ("Nu răspunde", Ui.Orange),
        UpsEventKind.ShutdownScheduled => ("Oprire programată", Ui.Red),
        UpsEventKind.ShutdownCancelled => ("Oprire anulată", Ui.Green),
        UpsEventKind.ShutdownExecuted => ("Oprire PC", Ui.Red),
        _ => ("Informare", Theme.Text),
    };

    public void Add(UpsEvent e, bool atTop)
    {
        var (kind, color) = Kind(e.Kind);
        var item = new ListViewItem(e.Time.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture)) { ForeColor = color };
        item.SubItems.Add(kind);
        item.SubItems.Add(e.Message);
        if (atTop) _list.Items.Insert(0, item); else _list.Items.Add(item);
        while (_list.Items.Count > 1000) _list.Items.RemoveAt(_list.Items.Count - 1);
    }

    public void SetAll(IReadOnlyList<UpsEvent> newestFirst)
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var e in newestFirst) Add(e, atTop: false);
        _list.EndUpdate();
    }
}
