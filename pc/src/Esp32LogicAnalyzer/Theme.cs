using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Esp32LogicAnalyzer;

/// <summary>
/// Farben der App, hell oder dunkel. Die Ansicht liest sie bei jedem Zeichnen, die Oberfläche über DynamicResource:
/// Umschalten ändert nur Farben, nie Größen oder Lagen.
/// </summary>
internal static class Theme
{
    /// <summary>Gewählte Einstellung: "light", "dark" oder "system" (wie Windows).</summary>
    public static string Mode { get; private set; } = "light";
    public static bool IsDark { get; private set; }
    public static event Action? Changed;

    private static Palette P = Palette.Light;

    public static Brush Background => P.Background;
    public static Brush NamePanel => P.NamePanel;
    public static Brush Ruler => P.Ruler;
    /// <summary>Bereich ohne Daten (vor dem ersten bzw. nach dem letzten Sample).</summary>
    public static Brush NoData => P.NoData;
    public static Brush DecoderBand => P.DecoderBand;
    public static Brush Text => P.Text;
    public static Brush TextDim => P.TextDim;
    /// <summary>Schrift auf kräftiger Farbe (Kanal-Fähnchen, Trigger-Marke, Cursor-Schilder).</summary>
    public static Brush TextOnColor => P.TextOnColor;
    public static Brush ErrorText => P.ErrorText;
    public static Pen Tick => P.Tick;
    public static Pen Separator => P.Separator;
    public static Pen Grid => P.Grid;
    /// <summary>Bezugslinie auf Low, eine je Signal: kräftiger und dichter als das Raster.</summary>
    public static Pen LowLine => P.LowLine;
    public static Pen Trigger => P.Trigger;
    public static Brush TriggerMark => P.TriggerMark;
    public static Pen CursorA => P.CursorA;
    public static Pen CursorB => P.CursorB;
    public static Brush CursorBand => P.CursorBand;
    /// <summary>Eine Farbe je Kanal (16 Stück); dunkel heller, damit sie auf dunklem Grund gut zu sehen sind.</summary>
    public static Color[] Channel => P.Channel;
    /// <summary>Dekoder-Kästchen je Art: Füllung, Rand, Schrift (Daten, Adresse, Steuerung, ACK, Fehler).</summary>
    public static (Brush Fill, Pen Border, Brush Text)[] Annotation => P.Annotation;

    /// <summary>Kanalfarbe mit Deckkraft, z. B. für die getönte Spur. Dunkel etwas kräftiger, sonst verschwindet sie.</summary>
    public static Brush Tint(int ch, byte alpha)
    {
        var c = Channel[ch % Channel.Length];
        return Frozen(Color.FromArgb((byte)Math.Min(255, alpha * P.TintBoost), c.R, c.G, c.B));
    }

    /// <summary>Farben setzen: "light", "dark" oder "system". Gilt sofort für alle offenen Fenster.</summary>
    public static void Apply(string mode)
    {
        Mode = mode is "dark" or "system" ? mode : "light";
        bool dark = Mode == "dark" || (Mode == "system" && WindowsIsDark());
        IsDark = dark;
        P = dark ? Palette.Dark : Palette.Light;
        if (Application.Current is { } app)
        {
            foreach (var (key, color) in dark ? DarkUi : LightUi) app.Resources[key] = Frozen(Rgb(color));
            foreach (Window w in app.Windows) SetTitleBar(w);
        }
        Changed?.Invoke();
    }

    /// <summary>Bei „Wie Windows“ der Einstellung von Windows folgen, auch wenn sie sich ändert.</summary>
    public static void FollowWindows()
    {
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General && Mode == "system")
                Application.Current?.Dispatcher.BeginInvoke(() => Apply("system"));
        };
    }

    private static bool WindowsIsDark()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    // ---------- Titelleiste ----------
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Titelleiste dunkel oder hell, passend zur App (Windows 10 ab 20H1, Windows 11).</summary>
    public static void SetTitleBar(Window w)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h == IntPtr.Zero) { w.SourceInitialized += (_, _) => SetTitleBar(w); return; }
        int on = IsDark ? 1 : 0;
        try { DwmSetWindowAttribute(h, 20, ref on, sizeof(int)); } catch { /* ältere Windows-Version: Titelleiste bleibt hell */ }
    }

    // ---------- Farben der Oberfläche (Schlüssel wie in App.xaml) ----------
    private static readonly (string, uint)[] LightUi =
    [
        ("WindowBg", 0xF5F6F8), ("Bar1Bg", 0xFFFFFF), ("Bar2Bg", 0xFAFBFC), ("StatusBg", 0xEEF1F5), ("ViewBg", 0xFFFFFF),
        ("Ink", 0x1F242E), ("InkDim", 0x6A7280), ("InkStatus", 0x4A5260), ("Line", 0xDDE1E7),
        ("Hover", 0xEBEEF3), ("Pressed", 0xDFE4EB), ("FieldBg", 0xFFFFFF), ("FieldBorder", 0xC9CED6), ("FieldHover", 0xF0F3F7),
        ("AccentFill", 0x2B6CB0), ("AccentInk", 0x1A4F8B), ("AccentLine", 0x8FB4E0), ("AccentBg", 0xF2F7FD), ("ToggleOnBg", 0xE2EEFB),
        ("ItemHover", 0xE8F0FA), ("ItemSelected", 0xDCE8F7), ("RunGreen", 0x2E9E55), ("DevFill", 0xC27C0E), ("DevInk", 0xFFFFFF),
        ("ScrollTrack", 0xF0F2F5), ("ScrollThumb", 0xC3C9D2), ("ScrollThumbHover", 0xA8B0BC),
    ];
    private static readonly (string, uint)[] DarkUi =
    [
        ("WindowBg", 0x14171C), ("Bar1Bg", 0x1C2026), ("Bar2Bg", 0x191C22), ("StatusBg", 0x171A1F), ("ViewBg", 0x16191E),
        ("Ink", 0xE3E7ED), ("InkDim", 0x9AA3B0), ("InkStatus", 0xB4BCC8), ("Line", 0x2E343D),
        ("Hover", 0x2A3039), ("Pressed", 0x343B45), ("FieldBg", 0x232830), ("FieldBorder", 0x3E4652), ("FieldHover", 0x2A3039),
        ("AccentFill", 0x3A7DC9), ("AccentInk", 0x9CC8F5), ("AccentLine", 0x4C7BB0), ("AccentBg", 0x1C2A3A), ("ToggleOnBg", 0x22344A),
        ("ItemHover", 0x2C3A4C), ("ItemSelected", 0x2A4566), ("RunGreen", 0x4CC27A), ("DevFill", 0xE0A030), ("DevInk", 0x1A1300),
        ("ScrollTrack", 0x181B20), ("ScrollThumb", 0x444C58), ("ScrollThumbHover", 0x5A6471),
    ];

    // ---------- Farben der Ansicht ----------
    private sealed class Palette
    {
        public required Brush Background, NamePanel, Ruler, NoData, DecoderBand, Text, TextDim, TextOnColor, ErrorText, TriggerMark, CursorBand;
        public required Pen Tick, Separator, Grid, LowLine, Trigger, CursorA, CursorB;
        public required Color[] Channel;
        public required (Brush, Pen, Brush)[] Annotation;
        public double TintBoost = 1;

        public static readonly Palette Light = new()
        {
            Background = Frozen(Rgb(0xFFFFFF)), NamePanel = Frozen(Rgb(0xF6F7F9)), Ruler = Frozen(Rgb(0xF6F7F9)),
            NoData = Frozen(Rgb(0xECEEF2)), DecoderBand = Frozen(Color.FromArgb(0x0A, 0x30, 0x58, 0x90)),
            Text = Frozen(Rgb(0x1F242E)), TextDim = Frozen(Rgb(0x6A7280)), TextOnColor = Frozen(Colors.White), ErrorText = Frozen(Rgb(0xB42318)),
            Tick = FrozenPen(Rgb(0x9AA1AD), 1), Separator = FrozenPen(Rgb(0xDDE1E7), 1),
            Grid = Dotted(Rgb(0x8C95A4)), LowLine = Dotted(Rgb(0x4A5260), gap: 2),
            Trigger = FrozenPen(Rgb(0xD32F2F), 2), TriggerMark = Frozen(Rgb(0xD32F2F)),
            CursorA = FrozenPen(Rgb(0x0E8FA3), 1.5), CursorB = FrozenPen(Rgb(0xD9772B), 1.5),
            CursorBand = Frozen(Color.FromArgb(0x1A, 0x0E, 0x8F, 0xA3)),
            Channel = Colors16(0xC8960C, 0x8E44AD, 0x2471A3, 0x229954, 0xD35400, 0x17A589, 0xC0392B, 0x7D5A3C,
                               0xD81B60, 0x3949AB, 0x00897B, 0x9E9D24, 0x0288D1, 0x7B1FA2, 0xE65100, 0x546E7A),
            Annotation =
            [
                Box(0xDCEBFA, 0x4A88C7, 0x143A5F),
                Box(0xDDF3E4, 0x3C9A5F, 0x144D2A),
                Box(0xECE3F7, 0x8A5CB5, 0x45236B),
                Box(0xE6F4D9, 0x6AA83A, 0x345A14),
                Box(0xFBE0DD, 0xD34A3A, 0x8A1C12),
            ],
        };

        public static readonly Palette Dark = new()
        {
            Background = Frozen(Rgb(0x16191E)), NamePanel = Frozen(Rgb(0x1C2026)), Ruler = Frozen(Rgb(0x1C2026)),
            NoData = Frozen(Rgb(0x22262D)), DecoderBand = Frozen(Color.FromArgb(0x14, 0x6A, 0x9A, 0xD0)),
            Text = Frozen(Rgb(0xE3E7ED)), TextDim = Frozen(Rgb(0x9AA3B0)), TextOnColor = Frozen(Rgb(0x101317)), ErrorText = Frozen(Rgb(0xFF7A6E)),
            Tick = FrozenPen(Rgb(0x6E7784), 1), Separator = FrozenPen(Rgb(0x2E343D), 1),
            Grid = Dotted(Rgb(0x5A6370)), LowLine = Dotted(Rgb(0x8A93A0), gap: 2),
            Trigger = FrozenPen(Rgb(0xFF5A52), 2), TriggerMark = Frozen(Rgb(0xFF5A52)),
            CursorA = FrozenPen(Rgb(0x2EC4D6), 1.5), CursorB = FrozenPen(Rgb(0xF0954A), 1.5),
            CursorBand = Frozen(Color.FromArgb(0x22, 0x2E, 0xC4, 0xD6)),
            Channel = Colors16(0xE8B53A, 0xB583E0, 0x5AA9E6, 0x4CC27A, 0xF08A3C, 0x3CCFB0, 0xEF6B5E, 0xC49A74,
                               0xF0609A, 0x7D8CE8, 0x33B8A8, 0xC9C84A, 0x3FB3F0, 0xB36BD6, 0xFF8A3D, 0x8FA6B3),
            Annotation =
            [
                Box(0x1E3550, 0x4A88C7, 0xCFE3F7),
                Box(0x1D3A29, 0x3C9A5F, 0xCDEFD9),
                Box(0x33264A, 0x8A5CB5, 0xE3D3F5),
                Box(0x2A3A1A, 0x6AA83A, 0xDCEFC6),
                Box(0x4A1F1C, 0xD34A3A, 0xF8D3CE),
            ],
            TintBoost = 1.4,
        };
    }

    private static Color Rgb(uint c) => Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c);
    private static Color[] Colors16(params uint[] c) => c.Select(Rgb).ToArray();
    private static (Brush, Pen, Brush) Box(uint fill, uint border, uint text) => (Frozen(Rgb(fill)), FrozenPen(Rgb(border), 1), Frozen(Rgb(text)));

    public static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>Punktiert wie das Raster am Oszilloskop: 1 px Punkt, dann die Lücke.</summary>
    private static Pen Dotted(Color c, double gap = 4)
    {
        var p = new Pen(new SolidColorBrush(c), 1) { DashStyle = new DashStyle([1, gap], 0), DashCap = PenLineCap.Flat };
        p.Freeze();
        return p;
    }

    public static Pen FrozenPen(Color c, double w, bool dashed = false)
    {
        var p = new Pen(Frozen(c), w);
        if (dashed) p.DashStyle = DashStyles.Dash;
        p.Freeze();
        return p;
    }
}
