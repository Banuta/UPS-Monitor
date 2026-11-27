using System.Drawing.Drawing2D;
using System.Globalization;

namespace UpsMonitor.Tray;

/// <summary>White rounded surface with a thin border (the basic "card" of the window).</summary>
internal class CardPanel : Panel
{
    internal Color SurfaceColor = Theme.Surface;
    internal int Radius = 10;

    public CardPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        BackColor = Theme.Background;
        Padding = new Padding(18, 14, 18, 14);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Radius);
        using var fill = new SolidBrush(SurfaceColor);
        using var pen = new Pen(Theme.Border);
        g.FillPath(fill, path);
        g.DrawPath(pen, path);
    }
}

/// <summary>A measured value: caption, big number, unit and a small note. Unavailable values are shown as such.</summary>
internal sealed class StatTile : CardPanel
{
    internal string Caption = "";
    internal string Value = "–";
    internal string Unit = "";
    internal string Note = "";
    internal Color AccentColor = Theme.Accent;
    internal bool Dim;

    public StatTile() { Height = 104; }

    public void Set(string value, string unit, string note, bool dim = false)
    {
        if (value == Value && unit == Unit && note == Note && dim == Dim) return;
        (Value, Unit, Note, Dim) = (value, unit, note, dim);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bar = new SolidBrush(Dim ? Theme.Track : AccentColor))
        using (var path = Theme.Rounded(new RectangleF(14, 16, 4, 18), 2))
            g.FillPath(bar, path);
        TextRenderer.DrawText(g, Caption.ToUpperInvariant(), Theme.Caption, new Point(24, 16), Theme.Muted, TextFormatFlags.NoPadding);
        var valueFont = Dim ? Theme.Section : Theme.TileValue;
        var valueColor = Dim ? Theme.Muted : Theme.Text;
        TextRenderer.DrawText(g, Value, valueFont, new Point(14, 40), valueColor, TextFormatFlags.NoPadding);
        if (!string.IsNullOrEmpty(Unit))
        {
            var w = TextRenderer.MeasureText(g, Value, valueFont, Size.Empty, TextFormatFlags.NoPadding).Width;
            TextRenderer.DrawText(g, Unit, Theme.TileUnit, new Point(14 + w + 4, Dim ? 42 : 49), Theme.Muted, TextFormatFlags.NoPadding);
        }
        if (!string.IsNullOrEmpty(Note))
            TextRenderer.DrawText(g, Note, Theme.Small, new Rectangle(14, Height - 26, Width - 24, 18), Theme.Muted,
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>Circular battery gauge. Percent null = unavailable (never drawn as 0).</summary>
internal sealed class BatteryRing : Control
{
    internal int? Percent;
    internal string Subtitle = "";
    internal Color RingColor = Theme.Green;

    public BatteryRing()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
    }

    public void Set(int? percent, string subtitle, Color color)
    {
        if (percent == Percent && subtitle == Subtitle && color == RingColor) return;
        (Percent, Subtitle, RingColor) = (percent, subtitle, color);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var size = Math.Min(Width, Height - 4) - 16;
        if (size < 40) return;
        var rect = new RectangleF((Width - size) / 2f, 8, size, size);
        const float thickness = 14f;
        rect.Inflate(-thickness / 2, -thickness / 2);
        using (var track = new Pen(Theme.Track, thickness) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(track, rect, 135, 270);
        if (Percent is { } p)
        {
            using var arc = new Pen(RingColor, thickness) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arc, rect, 135, Math.Max(1.5f, 270f * Math.Clamp(p, 0, 100) / 100f));
        }
        var text = Percent is { } v ? $"{v}%" : "–";
        var center = new Rectangle((int)rect.X, (int)(rect.Y + rect.Height / 2 - 30), (int)rect.Width, 48);
        TextRenderer.DrawText(g, text, Theme.Huge, center, Percent is null ? Theme.Muted : Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        var sub = new Rectangle(4, (int)(rect.Y + rect.Height / 2 + 20), Width - 8, 40);
        TextRenderer.DrawText(g, Subtitle, Theme.Small, sub, Theme.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak);
    }
}

/// <summary>Simple time chart (one or more series) for the last minutes of readings.</summary>
internal sealed class LineChart : Control
{
    internal sealed record Series(string Name, Color Color, List<(DateTimeOffset Time, double Value)> Points);

    internal readonly List<Series> Data = [];
    internal string Unit = "";
    internal TimeSpan Window = TimeSpan.FromMinutes(15);
    internal double? FixedMin, FixedMax;

    public LineChart()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var plot = new Rectangle(52, 30, Width - 64, Height - 56);
        if (plot.Width < 50 || plot.Height < 30) return;

        // legend
        var lx = 52;
        foreach (var s in Data)
        {
            using (var b = new SolidBrush(s.Color)) g.FillEllipse(b, lx, 9, 9, 9);
            var last = s.Points.Count > 0 ? $"  {s.Points[^1].Value.ToString("0.#", CultureInfo.GetCultureInfo("ro-RO"))} {Unit}" : "";
            var label = s.Name + last;
            TextRenderer.DrawText(g, label, Theme.Small, new Point(lx + 14, 6), Theme.Muted, TextFormatFlags.NoPadding);
            lx += 14 + TextRenderer.MeasureText(g, label, Theme.Small, Size.Empty, TextFormatFlags.NoPadding).Width + 18;
        }

        var now = DateTimeOffset.Now;
        var from = now - Window;
        var values = Data.SelectMany(s => s.Points).Where(p => p.Time >= from).Select(p => p.Value).ToList();
        if (values.Count == 0)
        {
            TextRenderer.DrawText(g, "Se adună date… (graficul arată ultimele 15 minute)", Theme.Body, plot, Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var min = FixedMin ?? values.Min();
        var max = FixedMax ?? values.Max();
        if (max - min < 1) { var mid = (max + min) / 2; min = mid - 1; max = mid + 1; }
        var pad = (max - min) * 0.12;
        if (FixedMin is null) min -= pad;
        if (FixedMax is null) max += pad;

        using var gridPen = new Pen(Theme.Grid);
        for (var i = 0; i <= 4; i++)
        {
            var y = plot.Bottom - plot.Height * i / 4f;
            g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
            var v = min + (max - min) * i / 4;
            TextRenderer.DrawText(g, v.ToString(max - min < 10 ? "0.0" : "0", CultureInfo.GetCultureInfo("ro-RO")), Theme.Small,
                new Rectangle(0, (int)y - 8, plot.Left - 8, 16), Theme.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }
        for (var m = 0; m <= 15; m += 5)
        {
            var x = plot.Left + plot.Width * (1 - m / 15f);
            var label = m == 0 ? "acum" : $"-{m} min";
            var box = m == 0 ? new Rectangle((int)x - 80, plot.Bottom + 6, 80, 16) : new Rectangle((int)x - 40, plot.Bottom + 6, 80, 16);
            TextRenderer.DrawText(g, label, Theme.Small, box, Theme.Muted, m == 0 ? TextFormatFlags.Right : TextFormatFlags.HorizontalCenter);
        }

        PointF Map((DateTimeOffset Time, double Value) p) => new(
            plot.Left + (float)((p.Time - from).TotalSeconds / Window.TotalSeconds) * plot.Width,
            plot.Bottom - (float)((p.Value - min) / (max - min)) * plot.Height);

        foreach (var s in Data)
        {
            var pts = s.Points.Where(p => p.Time >= from).Select(Map).ToArray();
            if (pts.Length == 0) continue;
            if (pts.Length == 1) { using var dot = new SolidBrush(s.Color); g.FillEllipse(dot, pts[0].X - 3, pts[0].Y - 3, 6, 6); continue; }
            using (var area = new GraphicsPath())
            {
                area.AddLines(pts);
                area.AddLine(pts[^1], new PointF(pts[^1].X, plot.Bottom));
                area.AddLine(new PointF(pts[^1].X, plot.Bottom), new PointF(pts[0].X, plot.Bottom));
                area.CloseFigure();
                using var fill = new LinearGradientBrush(plot, Color.FromArgb(60, s.Color), Color.FromArgb(0, s.Color), LinearGradientMode.Vertical);
                g.FillPath(fill, area);
            }
            using var pen = new Pen(s.Color, 2f) { LineJoin = LineJoin.Round };
            g.DrawLines(pen, pts);
        }
    }
}

/// <summary>Owner-drawn navigation list for the dark sidebar.</summary>
internal sealed class NavList : Control
{
    internal sealed record Item(string Key, string Title, string Subtitle, Color Dot, string? Badge);

    private List<Item> _items = [];
    private int _hover = -1;
    internal string? SelectedKey;
    internal int ItemHeight = 64;
    /// <summary>Shown when the list is empty.</summary>
    internal string? EmptyText;
    public event Action<string>? SelectedChanged;

    public NavList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        BackColor = Theme.Sidebar;
        Cursor = Cursors.Hand;
    }

    public void SetItems(List<Item> items)
    {
        Height = Math.Max(ItemHeight, items.Count * ItemHeight);   // also for an empty list (room for EmptyText)
        if (items.SequenceEqual(_items)) return;
        _items = items;
        Invalidate();
    }

    public void Select(string? key)
    {
        if (key == SelectedKey) return;
        SelectedKey = key;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var i = e.Y / ItemHeight;
        if (i >= _items.Count) i = -1;
        if (i != _hover) { _hover = i; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        var i = e.Y / ItemHeight;
        if (i < 0 || i >= _items.Count) return;
        SelectedKey = _items[i].Key;
        Invalidate();
        SelectedChanged?.Invoke(SelectedKey);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_items.Count == 0 && !string.IsNullOrEmpty(EmptyText))
            TextRenderer.DrawText(g, EmptyText, Theme.Small, new Rectangle(24, 8, Width - 32, ItemHeight - 16), Theme.SidebarMuted,
                TextFormatFlags.NoPadding | TextFormatFlags.WordBreak);
        for (var i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            var r = new Rectangle(10, i * ItemHeight + 3, Width - 20, ItemHeight - 6);
            var selected = it.Key == SelectedKey;
            if (selected || i == _hover)
            {
                using var path = Theme.Rounded(r, 8);
                using var b = new SolidBrush(selected ? Theme.SidebarSelected : Theme.SidebarHover);
                g.FillPath(b, path);
            }
            if (selected)
            {
                using var accent = new SolidBrush(Theme.Accent);
                using var bar = Theme.Rounded(new RectangleF(r.X, r.Y + 12, 3, r.Height - 24), 1.5f);
                g.FillPath(accent, bar);
            }
            using (var dot = new SolidBrush(it.Dot)) g.FillEllipse(dot, r.X + 14, r.Y + 17, 10, 10);
            var textWidth = r.Width - 40 - (it.Badge is null ? 0 : 52);
            TextRenderer.DrawText(g, it.Title, Theme.Nav, new Rectangle(r.X + 32, r.Y + 10, textWidth, 20), Theme.SidebarText,
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, it.Subtitle, Theme.Small, new Rectangle(r.X + 32, r.Y + 32, textWidth, 18), Theme.SidebarMuted,
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            if (it.Badge is { } badge)
                TextRenderer.DrawText(g, badge, Theme.Nav, new Rectangle(r.Right - 60, r.Y + 10, 50, 20), Theme.SidebarText,
                    TextFormatFlags.NoPadding | TextFormatFlags.Right);
        }
    }
}

/// <summary>Horizontal tabs with an accent underline.</summary>
internal sealed class TabStrip : Control
{
    private readonly string[] _tabs;
    private readonly List<Rectangle> _bounds = [];
    private int _hover = -1;
    internal int Selected;
    public event Action<int>? SelectedChanged;

    public TabStrip(params string[] tabs)
    {
        _tabs = tabs;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        BackColor = Theme.Surface;
        Height = 46;
        Cursor = Cursors.Hand;
    }

    public void Select(int index)
    {
        if (index == Selected) return;
        Selected = index;
        Invalidate();
        SelectedChanged?.Invoke(index);
    }

    private int HitTest(Point p) => _bounds.FindIndex(b => b.Contains(p));
    protected override void OnMouseMove(MouseEventArgs e) { var i = HitTest(e.Location); if (i != _hover) { _hover = i; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }
    protected override void OnMouseClick(MouseEventArgs e) { var i = HitTest(e.Location); if (i >= 0) Select(i); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        using (var line = new Pen(Theme.Border)) g.DrawLine(line, 0, Height - 1, Width, Height - 1);
        _bounds.Clear();
        var x = 24;
        for (var i = 0; i < _tabs.Length; i++)
        {
            var w = TextRenderer.MeasureText(g, _tabs[i], Theme.Tab, Size.Empty, TextFormatFlags.NoPadding).Width;
            var r = new Rectangle(x - 4, 0, w + 8, Height);
            _bounds.Add(r);
            var color = i == Selected ? Theme.Accent : i == _hover ? Theme.Text : Theme.Muted;
            TextRenderer.DrawText(g, _tabs[i], Theme.Tab, new Point(x, 14), color, TextFormatFlags.NoPadding);
            if (i == Selected)
                using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, x, Height - 3, w, 3);
            x += w + 32;
        }
    }
}
