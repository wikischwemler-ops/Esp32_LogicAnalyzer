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
/// Die Farbthemen, zuerst die sechs ursprünglichen. Kennungen und Farben sind in allen Tools gleich.
/// Messgrößen haben in allen Themen dieselbe Farbe: Spannung blau, Strom rot, Leistung bernstein;
/// auf helleren dunklen Flächen ist das Rot etwas heller, damit es lesbar bleibt.
/// </summary>
public static class ThemePalettes
{
    /// <summary>Standard: helle Seite. Wer „wie Windows“ als Standard möchte, ändert nur diese Zeile.</summary>
    public const string DefaultMode = LightMode;

    public const string LightMode = "light";
    public const string DarkMode = "dark";
    public const string SystemMode = "system";

    public const string DefaultId = "petrol";

    /// <summary>In diesem Thema blenden Fenster weich ein.</summary>
    public const string FlowId = "flow";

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
        // Weitere Themen zur Wahl, nie Standard. Die Farben sind dieselben wie in ScreenCraft.
        new("arctic", "Arctic", "Flat greys, system blue",
            Side("#1C1C1E #242426 #2C2C2E #3A3A3C #1C1C1E #48484A #FFFFFF #B4B4B9 #FFFFFF #3A3A3C #222224 #3F9EFF #00152B #4D9DFF #FF5E6E #FFC53D #D6D6D8 #30D158 #FF6961"),
            Side("#F2F2F7 #E9E9EE #FFFFFF #E5E5EA #FFFFFF #D1D1D6 #000000 #5A5A5F #000000 #E5E5EA #FFFFFF #0062CE #FFFFFF #1262C4 #C4242F #8A5F00 #323234 #007A2D #D70F26"), 8),
        new("onedarkpro", "One Dark Pro", "Colors of the editor theme",
            Side("#282C34 #21252B #2C313A #363C47 #1D1F23 #3E4452 #D7DAE0 #ABB2BF #D7DAE0 #363C47 #292E36 #61AFEF #0B1622 #4D9DFF #FF6675 #FFC53D #BFC4CE #8CC265 #EB7580"),
            Side("#FAFAFA #EAEAEB #FFFFFF #E5E5E6 #FFFFFF #D0D0D3 #383A42 #565963 #383A42 #E5E5E6 #FFFFFF #3568D8 #FFFFFF #1262C4 #C4242F #8A5F00 #484B54 #2F7A2E #C23B2E")),
        new("harbor", "Harbor", "Clear greys, strong blue",
            Side("#0D1117 #010409 #161B22 #21262D #0D1117 #30363D #E6EDF3 #9198A1 #E6EDF3 #21262D #10141B #4493F8 #03101F #4D9DFF #FF4D5E #FFC53D #B7BEC6 #3FB950 #F85149"),
            Side("#FFFFFF #F6F8FA #FFFFFF #EFF2F5 #FFFFFF #D0D7DE #1F2328 #59636E #1F2328 #EFF2F5 #FFFFFF #0969DA #FFFFFF #1262C4 #C4242F #8A5F00 #3F464E #1A7F37 #D1242F")),
        new("islands", "Islands", "Calm greys of an editor",
            Side("#191A1C #26282C #212326 #33353B #191A1C #40434A #D1D3D9 #A6A9AF #D1D3D9 #33353B #1C1D20 #71A1FE #0A1530 #4D9DFF #FF4D5E #FFC53D #B9BCC2 #5FC27E #F47C7C"),
            Side("#F7F8F9 #E9EAEE #FFFFFF #E8E8EB #FFFFFF #D1D3D9 #000000 #5A5D64 #000000 #E8E8EB #FFFFFF #2F5EB9 #FFFFFF #1262C4 #C4242F #8A5F00 #323337 #0A7546 #B3281E")),
        new("flow", "Flow", "Cool and calm; windows fade in softly",
            Side("#1B1D22 #202329 #282B32 #343840 #1B1D22 #434852 #F5F7FA #B7BDC9 #F5F7FA #343840 #202228 #4CC2FF #00131F #4D9DFF #FF5666 #FFC53D #D3D7DF #5FE07A #F77F7F"),
            Side("#F3F5F9 #E9EDF4 #FFFFFF #E6EAF2 #FFFFFF #CBD2DE #1A1C20 #50586A #1A1C20 #E6EAF2 #FFFFFF #0067C0 #FFFFFF #1262C4 #C4242F #8A5F00 #383D49 #0A7546 #B3281E"), 5),
        new("mint", "Mint", "Fresh green, as in GitCraft",
            Side("#0D1417 #101A1D #141D21 #1F2B30 #0D1417 #2C3B41 #E8F0F1 #9EB2B7 #E8F0F1 #1F2B30 #0F171A #5FD3BC #0D1417 #4D9DFF #FF4D5E #FFC53D #BFCED1 #2EE59D #F56565"),
            Side("#F1F6F5 #E3EBEA #FFFFFF #E5EEED #FFFFFF #CDD9D8 #182326 #4C5F64 #182326 #E5EEED #FFFFFF #0E7A69 #FFFFFF #1262C4 #C4242F #8A5F00 #354448 #0A7546 #B3281E")),
        new("blue", "Blue", "Soft blue",
            Side("#161B26 #242C3E #1E2533 #29324A #161B26 #36415C #EDF0F7 #B6BFD2 #EDF0F7 #29324A #191E2B #8FB4FF #101A33 #4D9DFF #FF4D5E #FFC53D #CFD5E3 #2EE59D #F56565"),
            Side("#F3F6FB #ECF0F8 #FFFFFF #EAECF0 #FFFFFF #CFD8E6 #17213A #535E75 #17213A #EAECF0 #FFFFFF #2653B0 #FFFFFF #1262C4 #C4242F #8A5F00 #38435A #0A7546 #B3281E")),
        new("gold", "Gold", "Warm gold on blue grey",
            Side("#1D2030 #2C3146 #282C40 #31364D #1D2030 #4A5170 #F3F5F6 #C6CBDD #F3F5F6 #31364D #212436 #F2CD60 #1D2030 #4D9DFF #FF5E6E #FFC53D #DADEE8 #2EE59D #F56565"),
            Side("#E2E5EF #DCE0EC #F2F3F8 #DDDFE7 #F2F3F8 #A5ADC6 #1F2437 #4B5371 #1F2437 #DDDFE7 #F2F3F8 #7A4B00 #FFFFFF #1262C4 #C4242F #835A00 #373E57 #0A7546 #B3281E")),
        new("coral", "Coral", "Coral red on neutral grey",
            Side("#17181D #282A31 #212329 #2E3139 #17181D #454954 #F2F3F5 #B4B9C4 #F2F3F5 #2E3139 #1A1C21 #FF8F80 #2B0C08 #4D9DFF #FF4D5E #FFC53D #D0D3DA #2EE59D #F56565"),
            Side("#F1F3F5 #ECEEF1 #FFFFFF #E9EAEB #FFFFFF #C4CAD2 #15181D #545C67 #15181D #E9EAEB #FFFFFF #B3261E #FFFFFF #1262C4 #C4242F #8A5F00 #383D46 #0A7546 #B3281E")),
        new("plum", "Plum", "Violet with a warm accent",
            Side("#221D2B #322B40 #2C2638 #383047 #221D2B #4D4360 #F1ECF7 #C9C0D7 #F1ECF7 #383047 #262030 #F0B46C #2C1C06 #4D9DFF #FF5666 #FFC53D #DBD4E5 #2EE59D #F56565"),
            Side("#EFEAF6 #E8E2F2 #FAF8FD #E7E4ED #FAF8FD #CBBFDC #2A2038 #5F5273 #2A2038 #E7E4ED #FAF8FD #7D3D92 #FFFFFF #1262C4 #C4242F #8A5F00 #473C58 #0A7546 #B3281E")),
        new("nova", "Nova", "Deep night blue, clear cyan",
            Side("#080D1C #141D3A #0F1730 #182344 #080D1C #2A3A66 #E6EFFF #A3B5D8 #E6EFFF #182344 #0A1023 #58D8FF #03202C #4D9DFF #FF4D5E #FFC53D #C1CFEA #2EE59D #F56565"),
            Side("#EAF1FC #E2ECFA #F7FAFF #E2E7F0 #F7FAFF #B9CAE6 #0F1D3A #4A5A7E #0F1D3A #E2E7F0 #F7FAFF #00628F #FFFFFF #1262C4 #C4242F #8A5F00 #2F3F5F #0A7546 #B3281E")),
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

    /// <summary>Alle Farben einer Seite in der Reihenfolge von <see cref="ThemeColors"/>, durch Leerzeichen getrennt.</summary>
    private static ThemeColors Side(string colors)
    {
        var c = colors.Split(' ');
        return new(c[0], c[1], c[2], c[3], c[4], c[5], c[6], c[7], c[8], c[9], c[10], c[11], c[12], c[13], c[14], c[15], c[16], c[17], c[18]);
    }

    private static ThemeColors Dark(string bg, string header, string surface, string surface2, string line, string text, string muted,
        string digits, string grid, string chartBg, string accent, string onAccent, string channel2, string ok = "#2EE59D") =>
        new(bg, header, surface, surface2, bg, line, text, muted, digits, grid, chartBg, accent, onAccent, "#4D9DFF", "#FF4D5E", "#FFC53D", channel2, ok, "#F56565");

    /// <summary>Hell: weiße Karten auf leicht getöntem Grund; Messgrößen dunkler, damit sie auf Weiß lesbar sind.</summary>
    private static ThemeColors Light(string bg, string header, string surface2, string line, string text, string muted, string digits, string accent, string channel2) =>
        new(bg, header, "#FFFFFF", surface2, "#FFFFFF", line, text, muted, digits, surface2, "#FFFFFF", accent, "#FFFFFF", "#1262C4", "#C4242F", "#8A5F00", channel2, "#0A7546", "#B3281E");
}
