using System.Windows.Media;

namespace Esp32LogicAnalyzer;

/// <summary>Eigene Farben der Ansicht: hell, ruhig, Kanalfarben kräftig genug für weißen Grund.</summary>
internal static class Theme
{
    public static readonly Brush Background = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
    public static readonly Brush NamePanel = Frozen(Color.FromRgb(0xF6, 0xF7, 0xF9));
    public static readonly Brush Ruler = Frozen(Color.FromRgb(0xF6, 0xF7, 0xF9));
    /// <summary>Bereich ohne Daten (vor dem ersten bzw. nach dem letzten Sample).</summary>
    public static readonly Brush NoData = Frozen(Color.FromRgb(0xEC, 0xEE, 0xF2));
    public static readonly Brush DecoderBand = Frozen(Color.FromArgb(0x0A, 0x30, 0x58, 0x90));
    public static readonly Brush Text = Frozen(Color.FromRgb(0x1F, 0x24, 0x2E));
    public static readonly Brush TextDim = Frozen(Color.FromRgb(0x6A, 0x72, 0x80));
    public static readonly Brush TextOnColor = Frozen(Colors.White);
    public static readonly Brush ErrorText = Frozen(Color.FromRgb(0xB4, 0x23, 0x18));
    public static readonly Pen Tick = FrozenPen(Color.FromRgb(0x9A, 0xA1, 0xAD), 1);
    public static readonly Pen Separator = FrozenPen(Color.FromRgb(0xDD, 0xE1, 0xE7), 1);
    public static readonly Pen Grid = Dotted(Color.FromRgb(0x8C, 0x95, 0xA4));
    /// <summary>Bezugslinie auf Low, eine je Signal: kräftiger und dichter als das Raster.</summary>
    public static readonly Pen LowLine = Dotted(Color.FromRgb(0x4A, 0x52, 0x60), gap: 2);
    public static readonly Pen Trigger = FrozenPen(Color.FromRgb(0xD3, 0x2F, 0x2F), 2, false);
    public static readonly Brush TriggerMark = Frozen(Color.FromRgb(0xD3, 0x2F, 0x2F));
    public static readonly Pen CursorA = FrozenPen(Color.FromRgb(0x0E, 0x8F, 0xA3), 1.5);
    public static readonly Pen CursorB = FrozenPen(Color.FromRgb(0xD9, 0x77, 0x2B), 1.5);
    public static readonly Brush CursorBand = Frozen(Color.FromArgb(0x1A, 0x0E, 0x8F, 0xA3));

    /// <summary>Eine Farbe je Kanal (16 Stück, gut unterscheidbar auf hellem Grund).</summary>
    public static readonly Color[] Channel =
    [
        Color.FromRgb(0xC8, 0x96, 0x0C), Color.FromRgb(0x8E, 0x44, 0xAD), Color.FromRgb(0x24, 0x71, 0xA3), Color.FromRgb(0x22, 0x99, 0x54),
        Color.FromRgb(0xD3, 0x54, 0x00), Color.FromRgb(0x17, 0xA5, 0x89), Color.FromRgb(0xC0, 0x39, 0x2B), Color.FromRgb(0x7D, 0x5A, 0x3C),
        Color.FromRgb(0xD8, 0x1B, 0x60), Color.FromRgb(0x39, 0x49, 0xAB), Color.FromRgb(0x00, 0x89, 0x7B), Color.FromRgb(0x9E, 0x9D, 0x24),
        Color.FromRgb(0x02, 0x88, 0xD1), Color.FromRgb(0x7B, 0x1F, 0xA2), Color.FromRgb(0xE6, 0x51, 0x00), Color.FromRgb(0x54, 0x6E, 0x7A),
    ];

    /// <summary>Dekoder-Kästchen je Art: Füllung, Rand, Schrift (Daten, Adresse, Steuerung, ACK, Fehler).</summary>
    public static readonly (Brush Fill, Pen Border, Brush Text)[] Annotation =
    [
        Box(0xDC, 0xEB, 0xFA, 0x4A, 0x88, 0xC7, 0x14, 0x3A, 0x5F),
        Box(0xDD, 0xF3, 0xE4, 0x3C, 0x9A, 0x5F, 0x14, 0x4D, 0x2A),
        Box(0xEC, 0xE3, 0xF7, 0x8A, 0x5C, 0xB5, 0x45, 0x23, 0x6B),
        Box(0xE6, 0xF4, 0xD9, 0x6A, 0xA8, 0x3A, 0x34, 0x5A, 0x14),
        Box(0xFB, 0xE0, 0xDD, 0xD3, 0x4A, 0x3A, 0x8A, 0x1C, 0x12),
    ];

    private static (Brush, Pen, Brush) Box(byte fr, byte fg, byte fb, byte br, byte bg, byte bb, byte tr, byte tg, byte tb) =>
        (Frozen(Color.FromRgb(fr, fg, fb)), FrozenPen(Color.FromRgb(br, bg, bb), 1), Frozen(Color.FromRgb(tr, tg, tb)));

    /// <summary>Kanalfarbe mit Deckkraft, z. B. für die getönte Spur.</summary>
    public static Brush Tint(int ch, byte alpha)
    {
        var c = Channel[ch % Channel.Length];
        return Frozen(Color.FromArgb(alpha, c.R, c.G, c.B));
    }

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
