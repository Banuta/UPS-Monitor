using System.Drawing.Drawing2D;
using UpsMonitor.Core.Model;

namespace UpsMonitor.Tray;

/// <summary>
/// Power-flow diagram: mains → rectifier → inverter → load, the bypass branch above and the battery below.
/// The active path is drawn in color with moving dashes; inactive paths are grey. Values that the UPS does not
/// report are written as "–".
/// </summary>
internal sealed class PowerFlow : Control
{
    internal UpsWorkMode? Mode;
    internal string InputText = "–", BypassText = "–", LoadText = "–", BatteryText = "–";
    internal int? BatteryPercent;
    private static readonly Font SymbolBig = new(Theme.FamilySemibold, 22f);
    private static readonly Font SymbolSmall = new(Theme.FamilySemibold, 13f);
    private float _dash;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 90 };

    public PowerFlow()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        // Visible is false when any parent (tab page, window) is hidden: no repaint work in the background.
        _timer.Tick += (_, _) => { if (!Visible) return; _dash = (_dash + 1f) % 12f; Invalidate(); };
        _timer.Start();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        _timer.Enabled = Visible;
    }

    public void Set(UpsWorkMode? mode, string input, string bypass, string load, string battery, int? percent)
    {
        (Mode, InputText, BypassText, LoadText, BatteryText, BatteryPercent) = (mode, input, bypass, load, battery, percent);
        Invalidate();
    }

    private static Color ModeColor(UpsWorkMode? m) => m switch
    {
        UpsWorkMode.Mains or UpsWorkMode.Avr => Theme.Green,
        UpsWorkMode.Battery or UpsWorkMode.Test => Theme.Orange,
        UpsWorkMode.Bypass => Color.FromArgb(0xC2, 0x8A, 0x00),
        UpsWorkMode.Fault => Theme.Purple,
        _ => Theme.Gray,
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        const int node = 64;
        var w = Width;
        var xs = new[] { 0.10f, 0.37f, 0.63f, 0.90f }.Select(f => (int)(w * f)).ToArray();
        var (xIn, xRec, xInv, xLoad) = (xs[0], xs[1], xs[2], xs[3]);
        var yBypass = 56;                   // bypass node (title above it)
        var cy = 56 + (Height - 56 - 150) / 2 + 28;   // main line
        var xBatt = (xRec + xInv) / 2;
        var yBatt = Height - 108;           // battery body centre; label + values + mode text below

        var m = Mode;
        var active = ModeColor(m);
        bool mainsPath = m is UpsWorkMode.Mains or UpsWorkMode.Avr;
        bool battPath = m is UpsWorkMode.Battery or UpsWorkMode.Test;
        bool bypassPath = m == UpsWorkMode.Bypass;
        bool charging = mainsPath || bypassPath;

        void Line(Point a, Point b, bool on, bool reverse = false)
        {
            using var pen = new Pen(on ? active : Theme.Track, on ? 4f : 3f);
            if (on)
            {
                pen.DashStyle = DashStyle.Custom;
                pen.DashPattern = [2f, 1f];
                pen.DashOffset = reverse ? _dash / 4f : -_dash / 4f;
            }
            g.DrawLine(pen, a, b);
        }

        // bypass branch (above)
        Line(new(xIn + node / 2, cy), new(xIn + node / 2 + 20, cy), bypassPath);
        Line(new(xIn + node / 2 + 20, cy), new(xIn + node / 2 + 20, yBypass), bypassPath);
        Line(new(xIn + node / 2 + 20, yBypass), new(w / 2 - node / 2, yBypass), bypassPath);
        Line(new(w / 2 + node / 2, yBypass), new(xLoad - node / 2 - 20, yBypass), bypassPath);
        Line(new(xLoad - node / 2 - 20, yBypass), new(xLoad - node / 2 - 20, cy), bypassPath);
        // main path
        Line(new(xIn + node / 2, cy), new(xRec - node / 2, cy), mainsPath || charging);
        Line(new(xRec + node / 2, cy), new(xBatt, cy), mainsPath);
        Line(new(xBatt, cy), new(xInv - node / 2, cy), mainsPath || battPath);
        Line(new(xInv + node / 2, cy), new(xLoad - node / 2, cy), mainsPath || battPath);
        // battery: charging (down) or discharging (up)
        Line(new(xBatt, cy), new(xBatt, yBatt - 32), charging || battPath, reverse: battPath);

        var inputOk = m is UpsWorkMode.Mains or UpsWorkMode.Avr or UpsWorkMode.Bypass;
        DrawNode(g, new(w / 2, yBypass), "OCOLIRE", "BYPASS", "~", bypassPath ? active : Theme.Gray, "");
        TextRenderer.DrawText(g, BypassText, Theme.Small, new Rectangle(w / 2 + node / 2 + 10, yBypass + 6, 200, 18), Theme.Muted, TextFormatFlags.NoPadding);
        DrawNode(g, new(xIn, cy), "REȚEA", "", "~", inputOk ? active : m is null ? Theme.Gray : Theme.Red, InputText);
        DrawNode(g, new(xRec, cy), "REDRESOR", "", "~/=", mainsPath || charging ? active : Theme.Gray, "");
        DrawNode(g, new(xInv, cy), "INVERTOR", "", "=/~", mainsPath || battPath ? active : Theme.Gray, "");
        DrawNode(g, new(xLoad, cy), "CONSUMATORI", "", "⏻", m is null or UpsWorkMode.Off ? Theme.Gray : active, LoadText);
        DrawBattery(g, new(xBatt, yBatt), battPath ? Theme.Orange : charging ? Theme.Green : Theme.Gray);

        var modeText = m switch
        {
            UpsWorkMode.Mains => "Funcționare normală de la rețea",
            UpsWorkMode.Avr => "De la rețea – stabilizatorul (AVR) corectează tensiunea",
            UpsWorkMode.Battery => "Pe baterie – rețeaua lipsește",
            UpsWorkMode.Test => "Test de baterie în desfășurare",
            UpsWorkMode.Bypass => "OCOLIRE (bypass) – consumatorii primesc direct rețeaua, fără protecția invertorului",
            UpsWorkMode.Fault => "UPS-ul raportează defect",
            UpsWorkMode.Off => "UPS-ul nu trimite date",
            _ => "Aștept date de la UPS…",
        };
        TextRenderer.DrawText(g, modeText, Theme.BodyBold, new Rectangle(0, Height - 24, Width, 20), active,
            TextFormatFlags.HorizontalCenter);
    }

    private static void DrawNode(Graphics g, Point c, string title, string subtitle, string symbol, Color color, string values, bool below = true)
    {
        const int s = 64;
        var r = new Rectangle(c.X - s / 2, c.Y - s / 2, s, s);
        using (var path = Theme.Rounded(r, 12))
        using (var fill = new LinearGradientBrush(r, Theme.Mix(color, Color.White, 0.15f), Theme.Mix(color, Color.Black, 0.12f), LinearGradientMode.Vertical))
            g.FillPath(fill, path);
        TextRenderer.DrawText(g, symbol, symbol.Length > 1 ? SymbolSmall : SymbolBig, r, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        var titleText = string.IsNullOrEmpty(subtitle) ? title : $"{title} ({subtitle})";
        TextRenderer.DrawText(g, titleText, Theme.Caption, new Rectangle(c.X - 90, r.Top - 20, 180, 16), Theme.Muted, TextFormatFlags.HorizontalCenter);
        if (!string.IsNullOrEmpty(values))
            TextRenderer.DrawText(g, values, Theme.Small, new Rectangle(c.X - 90, below ? r.Bottom + 6 : r.Bottom + 4, 180, 34), Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak);
    }

    private void DrawBattery(Graphics g, Point c, Color color)
    {
        var body = new Rectangle(c.X - 18, c.Y - 26, 36, 50);
        using (var path = Theme.Rounded(body, 6))
        using (var pen = new Pen(Theme.Mix(color, Color.Black, 0.1f), 3f))
        {
            using var bg = new SolidBrush(Theme.Surface);
            g.FillPath(bg, path);
            if (BatteryPercent is { } p)
            {
                var h = (int)((body.Height - 8) * Math.Clamp(p, 0, 100) / 100f);
                var lvl = new Rectangle(body.X + 4, body.Bottom - 4 - h, body.Width - 8, h);
                using var fill = new SolidBrush(color);
                using var lp = Theme.Rounded(lvl, 3);
                if (h > 0) g.FillPath(fill, lp);
            }
            g.DrawPath(pen, path);
        }
        using (var tip = new SolidBrush(Theme.Mix(color, Color.Black, 0.1f))) g.FillRectangle(tip, c.X - 8, body.Top - 6, 16, 6);
        TextRenderer.DrawText(g, "BATERIE", Theme.Caption, new Rectangle(c.X - 90, body.Bottom + 6, 180, 16), Theme.Muted, TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, BatteryText, Theme.Small, new Rectangle(c.X - 90, body.Bottom + 22, 180, 18), Theme.Text, TextFormatFlags.HorizontalCenter);
    }
}
