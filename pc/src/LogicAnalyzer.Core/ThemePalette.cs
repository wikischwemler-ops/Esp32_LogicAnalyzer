namespace LogicAnalyzer.Core.View;

/// <summary>Farben einer Seite (hell oder dunkel) eines Farbthemas, als „#RRGGBB“.</summary>
public sealed record ThemeColors(
    string Bg,
    string Header,
    string Surface,
    string Surface2,
    string Input,
    string Line,
    string Text,
    string Muted,
    string Digits,
    string Grid,
    string ChartBg,
    string Accent,
    string OnAccent,
    string Voltage,
    string Current,
    string Power,
    string Channel2,
    string Ok,
    string Danger);

/// <summary>Ein Farbthema mit dunkler und heller Seite.</summary>
public sealed record ThemePalette(string Id, string Name, string Description, ThemeColors Dark, ThemeColors Light, double Radius = 6)
{
    public ThemeColors Colors(bool dark) => dark ? Dark : Light;
}

/// <summary>
/// Die sechs Farbthemen. Kennungen und Farben sind in allen Tools gleich.
/// Messgrößen haben in allen Themen dieselbe Farbe: Spannung blau, Strom rot, Leistung bernstein.
/// </summary>
public static class ThemePalettes
{
    /// <summary>Standard: helle Seite. Wer „wie Windows“ als Standard möchte, ändert nur diese Zeile.</summary>
    public const string DefaultMode = LightMode;

    public const string LightMode = "light";
    public const string DarkMode = "dark";
    public const string SystemMode = "system";

    public const string DefaultId = "petrol";

    public static IReadOnlyList<ThemePalette> All { get; } =
    [
        new("graphit", "Graphite", "Neutral, blue accent",
            Dark("#0E1013", "#13161A", "#171A1F", "#20242A", "#2C3138", "#EEF1F4", "#A6AFBA", "#F2F4F6", "#22262C", "#101317", "#4D9DFF", "#06121F", "#C3CBD5"),
            Light("#F0F3F6", "#E4E8EE", "#E8EAEC", "#C5CFDB", "#13181F", "#3D4F65", "#13181F", "#1D62B5", "#4F5B69")),
        new("messgeraet", "Instrument", "Amber like a device display",
            Dark("#08090A", "#0D0E0F", "#101113", "#191A1D", "#26282C", "#EEF1F4", "#A6AFBA", "#FFB000", "#1C1E21", "#0A0B0C", "#FFB000", "#1A1200", "#9AA0A8", "#39E37A"),
            Light("#F4F3F0", "#E9E8E3", "#EAEAE8", "#D1CDC4", "#1A1712", "#534C3C", "#805500", "#805500", "#5C574C"), 3),
        new("stahlblau", "Steel blue", "Cool blue",
            Dark("#0D1118", "#111620", "#151B26", "#1D2531", "#29323F", "#EEF1F4", "#A6B0BE", "#F2F4F6", "#1F2733", "#0F141C", "#5AB0FF", "#04101F", "#C9D2DE"),
            Light("#F0F3F5", "#E3E8ED", "#E8EAEB", "#C4CFD8", "#12181E", "#3B4F60", "#12181E", "#14619E", "#4D5D6B")),
        new("windows11", "Windows 11", "Fluent grey, rounded corners, system blue",
            Dark("#1A1A1A", "#202020", "#262626", "#323232", "#3A3A3A", "#FFFFFF", "#B4B4B4", "#FFFFFF", "#2E2E2E", "#1D1D1D", "#4CC2FF", "#000000", "#D0D0D0", "#5FE07A"),
            Light("#F4F4F4", "#E9EAEA", "#EAEAEB", "#D1D2D3", "#1A1A1B", "#535457", "#1A1A1B", "#005FB8", "#5A5B5E"), 8),
        new("monochrom", "Monochrome", "Greys only, color only for measured values",
            Dark("#0E1013", "#13161A", "#171A1F", "#20242A", "#2C3138", "#EEF1F4", "#A6AFBA", "#F2F4F6", "#22262C", "#101317", "#F2F4F6", "#0E1013", "#8A929C"),
            Light("#F4F4F4", "#E9EAEA", "#EAEAEB", "#D1D2D3", "#1A1A1B", "#535457", "#1A1A1B", "#30363E", "#5A5B5E")),
        new("petrol", "Petrol", "Calm petrol accent (default)",
            Dark("#0B1214", "#0F171A", "#131D21", "#1B282D", "#26363C", "#EEF1F4", "#A3B1B7", "#F2F4F6", "#1B272C", "#0D1518", "#1FD6C6", "#04201D", "#C0CDD2"),
            Light("#F0F4F4", "#E2EAEA", "#E8EAEA", "#C1D2D3", "#111A1A", "#365456", "#111A1A", "#007A71", "#4A6163")),
    ];

    public static ThemePalette Get(string? id) => All.FirstOrDefault(t => t.Id == id) ?? All.First(t => t.Id == DefaultId);

    /// <summary>Unbekannte oder fehlende Angabe: Standard.</summary>
    public static string Mode(string? mode) => mode is LightMode or DarkMode or SystemMode ? mode : DefaultMode;

    /// <summary>
    /// Einstellungen von früher haben kein Farbthema und enthalten immer den alten Standard „dark“, auch wenn ihn
    /// niemand gewählt hat. Sie starten einmal mit dem neuen Standard; „system“ und jede spätere Wahl bleiben.
    /// </summary>
    public static string UpgradeMode(string? mode, string settingsJson)
    {
        using var file = System.Text.Json.JsonDocument.Parse(settingsJson);
        return mode == DarkMode && !file.RootElement.TryGetProperty("Colors", out _) ? DefaultMode : Mode(mode);
    }

    private static ThemeColors Dark(string bg, string header, string surface, string surface2, string line, string text, string muted,
        string digits, string grid, string chartBg, string accent, string onAccent, string channel2, string ok = "#2EE59D") =>
        new(bg, header, surface, surface2, bg, line, text, muted, digits, grid, chartBg, accent, onAccent, "#4D9DFF", "#FF4D5E", "#FFC53D", channel2, ok, "#F56565");

    /// <summary>Hell: weiße Karten auf leicht getöntem Grund; Messgrößen dunkler, damit sie auf Weiß lesbar sind.</summary>
    private static ThemeColors Light(string bg, string header, string surface2, string line, string text, string muted, string digits, string accent, string channel2) =>
        new(bg, header, "#FFFFFF", surface2, "#FFFFFF", line, text, muted, digits, surface2, "#FFFFFF", accent, "#FFFFFF", "#1262C4", "#C4242F", "#8A5F00", channel2, "#0A7546", "#B3281E");
}
