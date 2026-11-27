using System.Drawing.Drawing2D;

namespace UpsMonitor.Tray;

/// <summary>Colors, fonts and drawing helpers of the application window (one place, consistent look).</summary>
internal static class Theme
{
    // Brand colors of TED Electric (measured on the logo)
    public static readonly Color BrandCyan = Color.FromArgb(0x00, 0xAF, 0xF0);
    public static readonly Color BrandCharcoal = Color.FromArgb(0x36, 0x34, 0x35);

    // Sidebar (white, so the logo sits on its own background)
    public static readonly Color Sidebar = Color.White;
    public static readonly Color SidebarHover = Color.FromArgb(0xF2, 0xF4, 0xF6);
    public static readonly Color SidebarSelected = Color.FromArgb(0xE5, 0xF6, 0xFD);   // light brand cyan
    public static readonly Color SidebarText = BrandCharcoal;
    public static readonly Color SidebarMuted = Color.FromArgb(0x7C, 0x80, 0x86);
    public static readonly Color SidebarLine = Color.FromArgb(0xE6, 0xE8, 0xEB);

    // Content (light neutral grey, charcoal text, cyan accent)
    public static readonly Color Background = Color.FromArgb(0xF3, 0xF4, 0xF6);
    public static readonly Color Surface = Color.White;
    public static readonly Color Border = Color.FromArgb(0xE3, 0xE5, 0xE8);
    public static readonly Color Text = Color.FromArgb(0x2A, 0x29, 0x2A);
    public static readonly Color Muted = Color.FromArgb(0x6E, 0x72, 0x78);
    /// <summary>Brand cyan, slightly darker for readable text and buttons on white.</summary>
    public static readonly Color Accent = Color.FromArgb(0x00, 0x96, 0xD1);
    public static readonly Color Track = Color.FromArgb(0xE7, 0xE9, 0xEC);
    public static readonly Color Grid = Color.FromArgb(0xEF, 0xF1, 0xF3);

    // Status colors (same meaning as the tray icon)
    public static Color Green => Ui.Green;
    public static Color Orange => Ui.Orange;
    public static Color Red => Ui.Red;
    public static Color Purple => Ui.Purple;
    public static Color Gray => Ui.Gray;

    public const string Family = "Segoe UI";
    public const string FamilySemibold = "Segoe UI Semibold";
    public static readonly Font Body = new(Family, 9.5f);
    public static readonly Font BodyBold = new(FamilySemibold, 9.5f);
    public static readonly Font Small = new(Family, 8.5f);
    public static readonly Font Caption = new(FamilySemibold, 8.25f);
    public static readonly Font Nav = new(FamilySemibold, 10f);
    public static readonly Font Title = new(FamilySemibold, 17f);
    public static readonly Font Section = new(FamilySemibold, 11.5f);
    public static readonly Font Tab = new(FamilySemibold, 9.75f);
    public static readonly Font TileValue = new(FamilySemibold, 19f);
    public static readonly Font TileUnit = new(Family, 10.5f);
    public static readonly Font Huge = new(FamilySemibold, 30f);
    public static readonly Font Brand = new(FamilySemibold, 13f);

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        if (d <= 0.5f) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Color Mix(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    /// <summary>Soft background tint of a status color (for pills and badges).</summary>
    public static Color Tint(Color c) => Mix(c, Color.White, 0.86f);

    /// <summary>Draws a rounded "pill" with text; returns its width.</summary>
    public static int DrawPill(Graphics g, string text, Font font, Color color, int x, int y, bool solid = false)
    {
        var size = TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.NoPadding);
        var rect = new RectangleF(x, y, size.Width + 20, size.Height + 8);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Rounded(rect, rect.Height / 2))
        using (var brush = new SolidBrush(solid ? color : Tint(color)))
            g.FillPath(brush, path);
        TextRenderer.DrawText(g, text, font, new Point(x + 10, y + 4), solid ? Color.White : Mix(color, Color.Black, 0.15f),
            TextFormatFlags.NoPadding);
        return (int)rect.Width;
    }

    /// <summary>Flat, modern button.</summary>
    public static Button MakeButton(string text, bool primary = false, Color? color = null)
    {
        var c = color ?? Accent;
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlatStyle = FlatStyle.Flat,
            Font = BodyBold,
            Padding = new Padding(12, 5, 12, 5),
            Cursor = Cursors.Hand,
            BackColor = primary ? c : Surface,
            ForeColor = primary ? Color.White : c,
            UseVisualStyleBackColor = false,
        };
        b.FlatAppearance.BorderColor = primary ? c : Mix(c, Color.White, 0.55f);
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.MouseOverBackColor = primary ? Mix(c, Color.Black, 0.12f) : Tint(c);
        b.FlatAppearance.MouseDownBackColor = primary ? Mix(c, Color.Black, 0.22f) : Mix(c, Color.White, 0.75f);
        return b;
    }

    public static Label MakeLabel(string text, Font? font = null, Color? color = null, bool autoSize = true) => new()
    {
        Text = text,
        Font = font ?? Body,
        ForeColor = color ?? Text,
        AutoSize = autoSize,
        BackColor = Color.Transparent,
    };
}
