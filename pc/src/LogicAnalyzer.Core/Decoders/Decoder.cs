using static LogicAnalyzer.Core.Loc;
namespace LogicAnalyzer.Core.Decoders;

public enum AnnotationKind { Data, Address, Control, Ack, Error }

/// <summary>Ein Ergebnis eines Dekoders über einen Sample-Bereich [Start, End).</summary>
public sealed record Annotation(long Start, long End, string Text, int Row, AnnotationKind Kind = AnnotationKind.Data)
{
    /// <summary>Zahlenwert des Zeichens (UART), -1 = keiner.</summary>
    public int Value { get; init; } = -1;
}

public sealed record DecoderChannel(string Key, string Label, bool Optional = false);

public sealed record DecoderOption(string Key, string Label, string Default, string[]? Choices = null);

public abstract class Decoder
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract DecoderChannel[] Channels { get; }
    public abstract DecoderOption[] Options { get; }
    /// <summary>Namen der Ergebniszeilen, z. B. „MOSI“, „MISO“.</summary>
    public abstract string[] Rows { get; }
    /// <summary>Zu jeder Ergebniszeile der Kanalschlüssel, unter dessen Signal die Daten stehen.</summary>
    public abstract string[] RowChannels { get; }

    /// <summary>Kann der Dekoder seine Kanäle selbst im Signal finden (Kanalwert <see cref="DecoderInstance.AutoChannel"/>)?</summary>
    public virtual bool SupportsAutoChannel => false;
    /// <summary>
    /// Sucht die Kanäle des Dekoders in der Aufnahme. <paramref name="fixedChannels"/> enthält, was der Nutzer
    /// selbst festgelegt hat (≥ 0); nur die übrigen werden gesucht. null, wenn nichts Passendes gefunden wurde.
    /// </summary>
    /// <param name="exclude">Kanäle, die schon ein anderer Dekoder belegt.</param>
    public virtual Dictionary<string, int>? AutoDetect(Capture c, IReadOnlyDictionary<string, int> fixedChannels,
        IReadOnlyDictionary<string, string> options, IReadOnlySet<int> exclude) => null;

    /// <summary>Kanäle mit mindestens <paramref name="minEdges"/> Flanken, ohne ausgeschlossene.</summary>
    protected static int[] ActiveChannels(Capture c, int minEdges, IReadOnlySet<int> exclude) =>
        Enumerable.Range(0, c.ChannelCount).Where(ch => !exclude.Contains(ch) && c.Edges(ch).Length >= minEdges).ToArray();

    /// <summary>
    /// Gleichmäßiger Dauertakt: mindestens 90 % der Abstände liegen bei ±10 % des Medians und keine Pause
    /// ist länger als das Doppelte. Ein solcher Kanal ist weder UART- noch Datenleitung.
    /// </summary>
    protected internal static bool IsPeriodic(int[] edges)
    {
        if (edges.Length < 8) return false;
        var gaps = new int[edges.Length - 1];
        for (int i = 1; i < edges.Length; i++) gaps[i - 1] = edges[i] - edges[i - 1];
        var sorted = (int[])gaps.Clone();
        Array.Sort(sorted);
        double m = sorted[sorted.Length / 2];
        int near = gaps.Count(g => Math.Abs(g - m) <= Math.Max(1, m * 0.1));
        return near >= gaps.Length * 0.9 && sorted[^1] <= 2 * m;
    }

    /// <summary>Vom Nutzer festgelegter Kanal oder -1 (nicht gesetzt bzw. automatisch).</summary>
    protected static int Fixed(IReadOnlyDictionary<string, int> map, string key) =>
        map.TryGetValue(key, out var v) && v >= 0 ? v : -1;

    /// <summary>Index der Flanke in der sortierten Liste, die <paramref name="at"/> am nächsten liegt (oder -1).</summary>
    protected static int Nearest(int[] edges, long at)
    {
        if (edges.Length == 0) return -1;
        int i = Array.BinarySearch(edges, (int)at);
        if (i >= 0) return i;
        i = ~i;
        if (i == 0) return 0;
        if (i >= edges.Length) return edges.Length - 1;
        return at - edges[i - 1] <= edges[i] - at ? i - 1 : i;
    }
    /// <summary>Kurzinfo zur Zeile, z. B. erkannte Baudrate.</summary>
    public virtual string Summary(Capture c, IReadOnlyDictionary<string, int> channels, IReadOnlyDictionary<string, string> options) => "";

    /// <param name="channels">Zuordnung Schlüssel → Kanalnummer; optionale Kanäle fehlen oder sind -1.</param>
    public abstract List<Annotation> Decode(Capture c, IReadOnlyDictionary<string, int> channels, IReadOnlyDictionary<string, string> options);

    protected static int Ch(IReadOnlyDictionary<string, int> map, string key) =>
        map.TryGetValue(key, out var v) ? v : -1;

    protected string Opt(IReadOnlyDictionary<string, string> map, string key) =>
        map.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : Options.First(o => o.Key == key).Default;

    /// <summary>Zwei sortierte Flankenlisten zu einer zusammenführen (ohne Doppelte).</summary>
    protected static List<int> Merge(params int[][] lists)
    {
        var all = new List<int>(lists.Sum(l => l.Length));
        foreach (var l in lists) all.AddRange(l);
        all.Sort();
        var result = new List<int>(all.Count);
        foreach (var v in all) if (result.Count == 0 || result[^1] != v) result.Add(v);
        return result;
    }

    protected static string Hex(int v) => "0x" + v.ToString("X2");
}

/// <summary>Ein Dekoder in der Ansicht mit seiner Kanalzuordnung und seinen Optionen.</summary>
public sealed class DecoderInstance(Decoder decoder)
{
    public Decoder Decoder { get; } = decoder;
    /// <summary>Kanalwert „automatisch erkennen“.</summary>
    public const int AutoChannel = -2;

    /// <summary>Dekoder, der Pins und Einstellungen selbst sucht.</summary>
    public static DecoderInstance Auto(Decoder d)
    {
        var inst = new DecoderInstance(d);
        foreach (var c in d.Channels) inst.Channels[c.Key] = AutoChannel;
        foreach (var o in d.Options) inst.Options[o.Key] = o.Default;
        return inst;
    }

    public Dictionary<string, int> Channels { get; } = new();
    public Dictionary<string, string> Options { get; } = new();
    /// <summary>Tatsächlich benutzte Kanäle des letzten Laufs (bei Auto die gefundenen).</summary>
    public Dictionary<string, int> Effective { get; private set; } = new();
    /// <summary>Kurzinfo des letzten Laufs, z. B. „D10 · 115200 Bd“.</summary>
    public string Summary { get; private set; } = "";
    /// <summary>Kanäle, die bei der automatischen Suche nicht genommen werden (von anderen Dekodern belegt).</summary>
    public HashSet<int> Exclude { get; } = [];
    /// <summary>Ist mindestens ein Kanal auf „Auto“?</summary>
    public bool IsAuto => Channels.ContainsValue(AutoChannel);
    public List<Annotation> Result { get; private set; } = [];
    public string? Error { get; private set; }

    /// <summary>Kanal, unter dessen Signal die Ergebniszeile gehört, oder -1 (nicht belegt bzw. noch nicht gefunden).</summary>
    public int RowChannel(int row)
    {
        var map = Effective.Count > 0 ? Effective : Channels;
        return map.TryGetValue(Decoder.RowChannels[row], out var v) && v >= 0 ? v : -1;
    }

    public string Title
    {
        get
        {
            var map = Effective.Count > 0 ? Effective : Channels;
            var used = Decoder.Channels.Where(c => map.TryGetValue(c.Key, out var v) && v >= 0)
                .Select(c => $"{c.Label}=D{map[c.Key]}");
            return $"{Decoder.Name} ({string.Join(", ", used)})";
        }
    }

    /// <summary>
    /// Kanäle vorschlagen: zuerst nach Kanalnamen (z. B. „SCK“ → CLK, „UART TX“ → RX), sonst der Reihe nach
    /// mit noch freien Kanälen. Optionales CS bleibt ohne passenden Namen leer.
    /// </summary>
    public void SuggestChannels(IReadOnlyList<string> names, int channelCount)
    {
        Channels.Clear();
        var used = new HashSet<int>();
        foreach (var c in Decoder.Channels)
        {
            int hit = FindByName(c.Key, names, channelCount, used);
            if (hit >= 0) { Channels[c.Key] = hit; used.Add(hit); }
        }
        int next = 0;
        foreach (var c in Decoder.Channels)
        {
            if (Channels.ContainsKey(c.Key)) continue;
            if (c.Optional && c.Key == "cs") { Channels[c.Key] = -1; continue; }
            while (used.Contains(next)) next++;
            Channels[c.Key] = next < channelCount ? next : -1;
            used.Add(next);
        }
    }

    private static readonly Dictionary<string, string[]> Aliases = new()
    {
        ["rx"] = ["rx", "tx", "rxd", "txd", "uart"],
        ["scl"] = ["scl"],
        ["sda"] = ["sda"],
        ["clk"] = ["clk", "sck", "sclk"],
        ["mosi"] = ["mosi", "sdo", "copi"],
        ["miso"] = ["miso", "sdi", "cipo"],
        ["cs"] = ["cs", "ss", "nss", "ncs", "csn"],
    };

    private static int FindByName(string key, IReadOnlyList<string> names, int channelCount, HashSet<int> used)
    {
        if (!Aliases.TryGetValue(key, out var words)) words = [key];
        for (int ch = 0; ch < Math.Min(names.Count, channelCount); ch++)
        {
            if (used.Contains(ch) || string.IsNullOrWhiteSpace(names[ch])) continue;
            var tokens = names[ch].ToLowerInvariant().Split([' ', '_', '-', '.', '/', '#', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Any(t => words.Contains(t))) return ch;
        }
        return -1;
    }

    /// <summary>Nach Änderungen im Dialog: zwischengespeicherte Fundstelle vergessen.</summary>
    public void ResetAuto() { Effective = new(); Error = null; }

    private bool TryDecode(Capture capture, Dictionary<string, int> map)
    {
        try
        {
            if (map.Values.Any(v => v >= capture.ChannelCount)) return false;
            var r = Decoder.Decode(capture, map, Options);
            if (r.Count == 0 || r.Count(a => a.Kind == AnnotationKind.Error) * 2 > r.Count) return false;
            Result = r;
            Summary = Decoder.Summary(capture, map, Options);
            return true;
        }
        catch { return false; }
    }

    public void Run(Capture capture)
    {
        try
        {
            var map = new Dictionary<string, int>(Channels);
            // Dauerlauf: zuerst die zuletzt gefundenen Kanäle probieren, neu suchen nur, wenn nichts mehr dekodiert wird
            if (Decoder.SupportsAutoChannel && IsAuto && Effective.Count > 0 && Error == null && TryDecode(capture, Effective))
                return;
            if (Decoder.SupportsAutoChannel && map.ContainsValue(AutoChannel))
            {
                var fixedMap = map.Where(kv => kv.Value >= 0).ToDictionary(kv => kv.Key, kv => kv.Value);
                var found = Decoder.AutoDetect(capture, fixedMap, Options, Exclude);
                if (found == null && Effective.Count > 0 && Error == null)
                {
                    // schon einmal gefunden, in dieser Aufnahme aber nichts: Pins behalten, Zeile bleibt leer
                    Result = Decoder.Decode(capture, Effective, Options);
                    return;
                }
                if (found == null) throw new InvalidOperationException(TrF($"Kein {Decoder.Name}-Signal in dieser Aufnahme"));
                foreach (var key in map.Keys.ToList())
                    if (map[key] == AutoChannel) map[key] = found.TryGetValue(key, out var v) ? v : -1;
            }
            foreach (var c in Decoder.Channels.Where(c => !c.Optional))
                if (!map.TryGetValue(c.Key, out var v) || v < 0 || v >= capture.ChannelCount)
                    throw new InvalidOperationException(TrF($"Kanal „{c.Label}“ fehlt"));
            Effective = map;
            Result = Decoder.Decode(capture, map, Options);
            Summary = Decoder.Summary(capture, map, Options);
            Error = null;
        }
        catch (Exception e)
        {
            Result = [];
            Summary = "";
            Effective = new();
            Error = e.Message;
        }
    }
}

public static class DecoderRegistry
{
    public static IReadOnlyList<Decoder> All { get; } = [new UartDecoder(), new I2cDecoder(), new SpiDecoder()];
    public static Decoder? Find(string id) => All.FirstOrDefault(d => d.Id == id);
}
