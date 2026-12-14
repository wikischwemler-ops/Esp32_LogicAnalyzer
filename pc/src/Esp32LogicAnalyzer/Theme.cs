using System.Windows.Media;

namespace Esp32LogicAnalyzer;

/// <summary>Eigene Farben der Ansicht (dunkel, ruhig).</summary>
internal static class Theme
{
    public static readonly Brush Background = Frozen(Color.FromRgb(0x17, 0x19, 0x1E));
    public static readonly Brush RowAlt = Frozen(Color.FromRgb(0x1C, 0x1F, 0x25));
    public static readonly Brush NamePanel = Frozen(Color.FromRgb(0x22, 0x25, 0x2C));
    public static readonly Brush Ruler = Frozen(Color.FromRgb(0x26, 0x29, 0x31));
    public static readonly Brush Text = Frozen(Color.FromRgb(0xDC, 0xDF, 0xE6));
    public static readonly Brush TextDim = Frozen(Color.FromRgb(0x8A, 0x90, 0x9C));
    public static readonly Pen Grid = FrozenPen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF), 1);
    public static readonly Pen Tick = FrozenPen(Color.FromRgb(0x8A, 0x90, 0x9C), 1);
    public static readonly Pen Separator = FrozenPen(Color.FromRgb(0x30, 0x34, 0x3D), 1);
    public static readonly Pen Trigger = FrozenPen(Color.FromRgb(0xFF, 0x5C, 0x5C), 1, true);
    public static readonly Pen CursorA = FrozenPen(Color.FromRgb(0x4D, 0xD0, 0xE1), 1.5);
    public static readonly Pen CursorB = FrozenPen(Color.FromRgb(0xF2, 0xC1, 0x4E), 1.5);
    public static readonly Brush CursorBand = Frozen(Color.FromArgb(0x22, 0x4D, 0xD0, 0xE1));

    /// <summary>Eine Farbe je Kanal (16 Stück, gut unterscheidbar auf dunklem Grund).</summary>
    public static readonly Color[] Channel =
    [
        Color.FromRgb(0x5E, 0xD3, 0x8A), Color.FromRgb(0x5A, 0xB4, 0xF0), Color.FromRgb(0xF0, 0x9A, 0x4A), Color.FromRgb(0xC5, 0x86, 0xF0),
        Color.FromRgb(0xF0, 0xD0, 0x4A), Color.FromRgb(0x4A, 0xE0, 0xD0), Color.FromRgb(0xF0, 0x6E, 0x8C), Color.FromRgb(0xA8, 0xD8, 0x4A),
        Color.FromRgb(0x8C, 0x9C, 0xF5), Color.FromRgb(0xE8, 0x84, 0x5C), Color.FromRgb(0x6C, 0xC8, 0x9E), Color.FromRgb(0xD8, 0x9C, 0xD0),
        Color.FromRgb(0xC8, 0xC0, 0x78), Color.FromRgb(0x78, 0xB8, 0xC8), Color.FromRgb(0xE0, 0x70, 0x70), Color.FromRgb(0xB0, 0xB0, 0xB8),
    ];

    public static readonly Color[] Annotation =
    [
        Color.FromRgb(0x3E, 0x7C, 0xB1), Color.FromRgb(0x2F, 0x8F, 0x6A), Color.FromRgb(0x8A, 0x5C, 0xB5),
        Color.FromRgb(0x4E, 0x8F, 0x2F), Color.FromRgb(0xB5, 0x3E, 0x3E),
    ];

    public static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public static Pen FrozenPen(Color c, double w, bool dashed = false)
    {
        var p = new Pen(Frozen(c), w);
        if (dashed) p.DashStyle = DashStyles.Dash;
        p.Freeze();
        return p;
    }
}
