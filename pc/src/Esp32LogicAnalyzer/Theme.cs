using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LogicAnalyzer.Core.View;
using Microsoft.Win32;

namespace Esp32LogicAnalyzer;

/// <summary>
/// Farben der App, hell oder dunkel. Die Ansicht liest sie bei jedem Zeichnen, die Oberfläche über DynamicResource:
/// Umschalten ändert nur Farben, nie Größen oder Lagen.
/// </summary>
internal static class Theme
{
    /// <summary>Gewählte Einstellung: "light", "dark" oder "system" (wie Windows).</summary>
    public static string Mode { get; private set; } = ThemePalettes.DefaultMode;
    /// <summary>Kennung des Farbthemas.</summary>
    public static string Colors { get; private set; } = ThemePalettes.DefaultId;
    public static bool IsDark { get; private set; }
    public static event Action? Changed;

    private static Palette P = Palette.From(ThemePalettes.Get(null).Light, false);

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
    public static void Apply(string mode, string? colors = null)
    {
        Mode = ThemePalettes.Mode(mode);
        if (colors != null) Colors = ThemePalettes.Get(colors).Id;
        var palette = ThemePalettes.Get(Colors);
        bool dark = Mode == "dark" || (Mode == "system" && WindowsIsDark());
        IsDark = dark;
        var c = palette.Colors(dark);
        P = Palette.From(c, dark);
        if (Application.Current is { } app)
        {
            foreach (var (key, color) in Ui(c, dark)) app.Resources[key] = Frozen(color);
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
    /// <summary>Flächen, Schrift und Akzent aus dem Farbthema; Grün (läuft) und Bernstein (Entwicklermodus) bedeuten etwas und bleiben.</summary>
    private static (string, Color)[] Ui(ThemeColors c, bool dark)
    {
        Color surface = Hex(c.Surface), accent = Hex(c.Accent), line = Hex(c.Line), muted = Hex(c.Muted), raised = Hex(c.Surface2);
        return
        [
            ("WindowBg", Hex(c.Bg)), ("Bar1Bg", surface), ("Bar2Bg", Hex(c.Bg)), ("StatusBg", Hex(c.Header)), ("ViewBg", Hex(c.ChartBg)),
            ("Ink", Hex(c.Text)), ("InkDim", muted), ("InkStatus", muted), ("Line", line),
            ("Hover", raised), ("Pressed", Mix(raised, line, 0.7)), ("FieldBg", dark ? raised : Hex(c.Input)), ("FieldBorder", Mix(line, muted, 0.15)), ("FieldHover", Mix(raised, line, 0.3)),
            ("AccentFill", accent), ("AccentInk", accent), ("AccentLine", Mix(surface, accent, 0.5)), ("AccentBg", Mix(surface, accent, 0.07)),
            ("OnAccent", Hex(c.OnAccent)), ("ToggleOnBg", Mix(surface, accent, 0.16)),
            ("ItemHover", Mix(surface, accent, 0.1)), ("ItemSelected", Mix(surface, accent, 0.2)),
            ("RunGreen", Rgb(dark ? 0x4CC27Au : 0x2E9E55u)), ("DevFill", Rgb(dark ? 0xE0A030u : 0xC27C0Eu)), ("DevInk", Rgb(dark ? 0x1A1300u : 0xFFFFFFu)),
            ("ScrollTrack", raised), ("ScrollThumb", Mix(line, muted, 0.25)), ("ScrollThumbHover", Mix(line, muted, 0.5)),
        ];
    }

    private static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    /// <summary>Mischt zwei Farben: 0 = nur die erste, 1 = nur die zweite.</summary>
    private static Color Mix(Color a, Color b, double share)
    {
        byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * share);
        return Color.FromRgb(M(a.R, b.R), M(a.G, b.G), M(a.B, b.B));
    }

    // ---------- Farben der Ansicht ----------
    private sealed record Palette
    {
        public required Brush Background, NamePanel, Ruler, NoData, DecoderBand, Text, TextDim, TextOnColor, ErrorText, TriggerMark, CursorBand;
        public required Pen Tick, Separator, Grid, LowLine, Trigger, CursorA, CursorB;
        public required Color[] Channel;
        public required (Brush, Pen, Brush)[] Annotation;
        public double TintBoost = 1;

        /// <summary>Flächen und Schrift aus dem Farbthema; Kanäle, Trigger, Cursor und Dekoder behalten ihre Farben.</summary>
        public static Palette From(ThemeColors c, bool dark)
        {
            Color back = Hex(c.ChartBg), line = Hex(c.Line), muted = Hex(c.Muted), accent = Hex(c.Accent);
            return (dark ? Dark : Light) with
            {
                Background = Frozen(back), NamePanel = Frozen(Hex(c.Bg)), Ruler = Frozen(Hex(c.Bg)), NoData = Frozen(Hex(c.Surface2)),
                DecoderBand = Frozen(Color.FromArgb(dark ? (byte)0x14 : (byte)0x0A, accent.R, accent.G, accent.B)),
                Text = Frozen(Hex(c.Text)), TextDim = Frozen(muted),
                Tick = FrozenPen(Mix(line, muted, 0.6), 1), Separator = FrozenPen(line, 1),
                Grid = Dotted(Mix(back, muted, 0.55)), LowLine = Dotted(Mix(back, muted, 0.85), gap: 2),
            };
        }

        public static readonly Palette Light = new()
        {
            Background = Frozen(Rgb(0xFFFFFF)), NamePanel = Frozen(Rgb(0xF6F7F9)), Ruler = Frozen(Rgb(0xF6F7F9)),
            NoData = Frozen(Rgb(0xECEEF2)), DecoderBand = Frozen(Color.FromArgb(0x0A, 0x30, 0x58, 0x90)),
            Text = Frozen(Rgb(0x1F242E)), TextDim = Frozen(Rgb(0x6A7280)), TextOnColor = Frozen(System.Windows.Media.Colors.White), ErrorText = Frozen(Rgb(0xB42318)),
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
