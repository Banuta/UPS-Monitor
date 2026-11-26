using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using UpsMonitor.Core.Engine;
using UpsMonitor.Core.Model;
using PowerState = UpsMonitor.Core.Model.PowerState;

namespace UpsMonitor.Tray;

/// <summary>Colors, texts and icons shared by the tray icon and the windows.</summary>
internal static class Ui
{
    public static readonly Color Green = Color.FromArgb(0x1F, 0x9D, 0x55);
    public static readonly Color Orange = Color.FromArgb(0xD9, 0x48, 0x0F);
    public static readonly Color Red = Color.FromArgb(0xC9, 0x2A, 0x2A);
    public static readonly Color Purple = Color.FromArgb(0x86, 0x2E, 0x9C);
    public static readonly Color Gray = Color.FromArgb(0x68, 0x72, 0x7D);

    public enum Overall { NoUps, Online, OnBattery, BatteryLow, Fault, Off, NoResponse }

    public static Overall Evaluate(MonitorSnapshot s)
    {
        if (s.Ups.Count == 0) return Overall.NoUps;
        if (s.Ups.Any(u => u.Power == PowerState.UpsFault)) return Overall.Fault;
        if (s.Ups.Any(u => u.Power == PowerState.BatteryLow)) return Overall.BatteryLow;
        if (s.Ups.Any(u => u.Power == PowerState.OnBattery)) return Overall.OnBattery;
        if (s.Ups.Any(u => u.Power == PowerState.UpsOff)) return Overall.Off;
        if (s.Ups.Any(u => u.Connection is ConnectionState.NoResponse or ConnectionState.Connecting or ConnectionState.Disconnected)
            || s.Ups.Any(u => u.Power == PowerState.Unknown)) return Overall.NoResponse;
        return Overall.Online;
    }

    public static (Color color, string title, string detail) Describe(UpsState u) => u.Connection switch
    {
        ConnectionState.Disconnected => (Gray, "UPS DECONECTAT", "Cablul USB al UPS-ului nu mai este detectat"),
        ConnectionState.Connecting when u.Reading is null => (Gray, "SE CONECTEAZĂ", "Pornesc comunicarea cu UPS-ul…"),
        ConnectionState.NoResponse => (Gray, "UPS NU TRIMITE DATE",
            (u.LastError is { Length: > 0 } why ? char.ToUpper(why[0]) + why[1..] + ". " : "") +
            (u.Reading is null ? "Nu există valori de afișat." : "Valorile afișate sunt ultimele primite.")),
        _ => u.Power switch
        {
            PowerState.Online => (Green, "ÎN PRIZĂ", "Alimentare normală de la rețea"),
            PowerState.OnBattery => (Orange, "PE BATERIE", "Curent picat – UPS-ul alimentează de pe acumulator"),
            PowerState.BatteryLow => (Red, "BATERIE DESCĂRCATĂ", "UPS-ul se va opri în curând – salvează lucrul"),
            PowerState.UpsFault => (Purple, "DEFECT UPS", "UPS-ul raportează o defecțiune"),
            PowerState.UpsOff => (Gray, "UPS-UL NU TRIMITE DATE", "Interfața USB răspunde, dar primește doar zerouri de la UPS: UPS oprit sau legătura internă cu placa UPS-ului întreruptă"),
            _ => (Gray, "AȘTEPT DATE", "Interoghez UPS-ul…"),
        },
    };

    public static Color ColorOf(Overall o) => o switch
    {
        Overall.Online => Green,
        Overall.OnBattery => Orange,
        Overall.BatteryLow => Red,
        Overall.Fault => Purple,
        _ => Gray,
    };

    public static string BatteryNote(BatteryEstimate? b) => b?.Mode switch
    {
        BatteryMode.Float => "plin – în priză, încărcătorul ține bateria la întreținere",
        BatteryMode.Charging => "se încarcă – estimat din tensiune (corectată pentru încărcător)",
        BatteryMode.Discharging => "pe baterie – estimat din tensiunea sub sarcină",
        _ => "necunoscut",
    };

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{t.Minutes}m {t.Seconds:00}s" : $"{Math.Max(0, t.Seconds)}s";

    /// <summary>Draws a battery glyph filled to <paramref name="percent"/> in the given color.</summary>
    public static Icon MakeIcon(Color color, int? percent, int size = 32)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            float s = size / 32f;
            var body = new RectangleF(2 * s, 8 * s, 25 * s, 16 * s);
            var tip = new RectangleF(27 * s, 13 * s, 3 * s, 6 * s);
            using var fillBrush = new SolidBrush(color);
            using var outline = new Pen(Color.FromArgb(40, 40, 40), 2.2f * s);
            using var bg = new SolidBrush(Color.White);
            g.FillRectangle(bg, body);
            var p = Math.Clamp(percent ?? 100, 0, 100) / 100f;
            var inner = new RectangleF(body.X + 2.5f * s, body.Y + 2.5f * s, (body.Width - 5 * s) * Math.Max(p, 0.12f), body.Height - 5 * s);
            g.FillRectangle(fillBrush, inner);
            g.DrawRectangle(outline, body.X, body.Y, body.Width, body.Height);
            g.FillRectangle(new SolidBrush(Color.FromArgb(40, 40, 40)), tip);
        }
        var handle = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(handle);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}
