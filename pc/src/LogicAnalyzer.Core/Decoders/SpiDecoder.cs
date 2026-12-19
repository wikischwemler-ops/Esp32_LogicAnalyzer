using static LogicAnalyzer.Core.Loc;
using System.Globalization;

namespace LogicAnalyzer.Core.Decoders;

public sealed class SpiDecoder : Decoder
{
    public override string Id => "spi";
    public override string Name => "SPI";
    public override DecoderChannel[] Channels { get; } =
        [new("clk", "CLK"), new("mosi", "MOSI", true), new("miso", "MISO", true), new("cs", "CS", true)];
    public override DecoderOption[] Options { get; } =
    [
        new("mode", "Modus", "auto", ["auto", "0", "1", "2", "3"]),
        new("order", "Bitfolge", "MSB zuerst", ["MSB zuerst", "LSB zuerst"]),
        new("bits", "Wortbreite", "8", ["4", "8", "16", "24", "32"]),
        new("cspol", "CS aktiv", "low", ["low", "high"]),
        RowsChoice,
    ];
    public override string[] Rows { get; } = ["MOSI", "MISO"];
    public override string[] RowChannels { get; } = ["mosi", "miso"];
    public override string[] BitRows => ["MOSI " + Tr("Bits"), "MISO " + Tr("Bits")];
    public override string[] BitRowChannels => ["mosi", "miso"];
    public override string[] TransferRows => ["MOSI " + Tr("Übertragung"), "MISO " + Tr("Übertragung")];
    public override string[] TransferRowChannels => ["mosi", "miso"];

    /// <summary>
    /// Bits: der Pegel an jeder Abtastflanke eines Worts. Übertragung: alle Wörter eines CS-Rahmens,
    /// ohne CS die Wörter ohne längere Pause (länger als ein Wort) dazwischen.
    /// </summary>
    public override List<Annotation> DecodeExtras(Capture c, IReadOnlyDictionary<string, int> channels,
        IReadOnlyDictionary<string, string> options, IReadOnlyList<Annotation> data)
    {
        int clk = Ch(channels, "clk"), mosi = Ch(channels, "mosi"), miso = Ch(channels, "miso"), cs = Ch(channels, "cs");
        string modeText = Opt(options, "mode");
        int mode = modeText == "auto" ? DetectMode(c, clk, mosi, miso, cs) : int.Parse(modeText, CultureInfo.InvariantCulture);
        bool sampleOnRising = (mode >= 2) == ((mode & 1) == 1);
        var e = c.Edges(clk);
        var result = new List<Annotation>();
        int[] lines = [mosi, miso];
        foreach (var a in data)
        {
            int line = a.Row is 0 or 1 ? lines[a.Row] : -1;
            if (line < 0) continue;
            // Abtastflanken des Worts: vom Wortanfang bis vor das Ende
            var samples = new List<int>();
            for (int k = Capture.FirstEdgeAtOrAfter(e, a.Start); k < e.Length && e[k] < a.End; k++)
                if (c.Bit(clk, e[k]) == sampleOnRising) samples.Add(e[k]);
            if (samples.Count == 0) continue;
            long half = samples.Count > 1 ? Math.Max(1, (samples[^1] - samples[0]) / (samples.Count - 1) / 2) : Math.Max(1, (a.End - a.Start) / 2);
            foreach (int s in samples)
                result.Add(new Annotation(Math.Max(a.Start, s - half), s + half, c.Bit(line, s) ? "1" : "0", a.Row));
        }
        double word = data.Count > 0 ? data.Min(a => a.End - a.Start) : 0;
        int[]? bounds = cs >= 0 ? c.Edges(cs) : null;
        for (int row = 0; row < 2; row++)
        {
            if (lines[row] < 0) continue;
            foreach (var g in Group(data.Where(a => a.Row == row), cs >= 0 ? double.MaxValue : word, bounds))
                result.Add(new Annotation(g[0].Start, g[^1].End,
                    string.Join(" ", g.Select(a => a.Text.StartsWith("0x") ? a.Text[2..] : a.Text)) + $" ({g.Count})", 2 + row));
        }
        return result;
    }

    public override bool SupportsAutoChannel => true;

    /// <summary>
    /// Sucht CLK, Datenleitungen und CS: Datenleitungen wechseln fast nur zusammen mit einer CLK-Flanke,
    /// CS wechselt selten und hat bei allen CLK-Flanken denselben (aktiven) Pegel.
    /// Paare, die sich als I²C dekodieren lassen, werden nicht als SPI genommen.
    /// </summary>
    public override Dictionary<string, int>? AutoDetect(Capture c, IReadOnlyDictionary<string, int> fixedChannels,
        IReadOnlyDictionary<string, string> options, IReadOnlySet<int> exclude)
    {
        var active = ActiveChannels(c, 2, exclude);
        int fClk = Fixed(fixedChannels, "clk"), fMosi = Fixed(fixedChannels, "mosi"),
            fMiso = Fixed(fixedChannels, "miso"), fCs = Fixed(fixedChannels, "cs");
        var taken = new HashSet<int>(new[] { fMosi, fMiso, fCs }.Where(v => v >= 0));
        // SPI-Takt kommt in Paketen mit Pausen dazwischen; ein Dauertakt ist kein SPI-CLK
        int[] clks = fClk >= 0 ? [fClk] : active.Where(ch => !taken.Contains(ch) && c.Edges(ch).Length >= 16 && IsBursty(c.Edges(ch), c.Length) && IsRegular(c.Edges(ch))).ToArray();
        var i2c = new I2cDecoder();
        var noOpts = new Dictionary<string, string>();

        Dictionary<string, int>? best = null;
        int bestScore = 0;
        foreach (int clk in clks)
        {
            var e = c.Edges(clk);
            int tol = Tolerance(e);
            // Datenleitungen: Anteil der Flanken, die auf eine CLK-Flanke fallen
            var data = new List<(int ch, int matched)>();
            foreach (int d in active)
            {
                if (d == clk || d == fCs) continue;
                var de = c.Edges(d);
                if (de.Length > e.Length) continue;
                int matched = de.Count(x => Math.Abs(e[Nearest(e, x)] - x) <= tol);
                if (matched < 2 || matched < de.Length * 0.6) continue;
                // eine Leitung, die (fast) jede CLK-Flanke mitmacht, ist eine Kopie des Takts, keine Daten
                if (matched >= e.Length * 0.9) continue;
                if (i2c.Score(c, clk, d, noOpts) > 0) continue; // das ist I²C
                data.Add((d, matched));
            }
            // feste Datenleitungen zählen immer
            foreach (int f in new[] { fMosi, fMiso })
                if (f >= 0 && data.All(x => x.ch != f)) data.Add((f, 1));
            if (data.Count == 0) continue;
            data = data.OrderByDescending(x => x.matched).Take(2).OrderBy(x => x.ch).ToList();

            int cs = fCs >= 0 ? fCs : FindCs(c, clk, e, active.Where(ch => ch != clk && data.All(x => x.ch != ch)));
            int score = data.Sum(x => x.matched) + (cs >= 0 ? 10 : 0);
            if (score <= bestScore) continue;
            bestScore = score;

            int mosi = fMosi, miso = fMiso;
            var free = data.Select(x => x.ch).Where(ch => ch != fMosi && ch != fMiso).ToList();
            if (mosi < 0 && free.Count > 0) { mosi = free[0]; free.RemoveAt(0); }
            if (miso < 0 && free.Count > 0) miso = free[0];
            best = new() { ["clk"] = clk, ["mosi"] = mosi, ["miso"] = miso, ["cs"] = cs };
        }
        return best;
    }

    /// <summary>CS: wechselt selten, bei allen CLK-Flanken derselbe Pegel.</summary>
    private static int FindCs(Capture c, int clk, int[] clkEdges, IEnumerable<int> candidates)
    {
        int best = -1, bestEdges = 0;
        foreach (int ch in candidates)
        {
            var ce = c.Edges(ch);
            if (ce.Length < 1 || ce.Length > Math.Max(2, clkEdges.Length / 4)) continue;
            bool level = c.Bit(ch, clkEdges[0]);
            int same = clkEdges.Count(i => c.Bit(ch, i) == level);
            if (same < clkEdges.Length * 0.98) continue;
            if (ce.Length > bestEdges) { bestEdges = ce.Length; best = ch; }
        }
        return best;
    }

    private static int MedianGap(int[] edges)
    {
        if (edges.Length < 3) return 1;
        var gaps = new int[edges.Length - 1];
        for (int i = 1; i < edges.Length; i++) gaps[i - 1] = edges[i] - edges[i - 1];
        Array.Sort(gaps);
        return Math.Max(1, gaps[gaps.Length / 2]);
    }

    /// <summary>
    /// Zeitfenster, in dem eine Datenflanke als „zusammen mit der CLK-Flanke“ gilt: höchstens ein Viertel
    /// des halben Takts und höchstens 3 Samples (Laufzeit und Abtastraster), mindestens 1.
    /// </summary>
    private static int Tolerance(int[] clkEdges) => Math.Clamp(MedianGap(clkEdges) / 4, 1, 3);

    /// <summary>
    /// Ein Takt hat innerhalb der Pakete gleich lange Halbperioden: mindestens 70 % der Abstände
    /// liegen bei ±35 % des Medians (UART-Bitfolgen haben dagegen Läufe von 1 bis 9 Bit).
    /// </summary>
    private static bool IsRegular(int[] edges)
    {
        int m = MedianGap(edges), regular = 0, inBurst = 0;
        for (int i = 1; i < edges.Length; i++)
        {
            int g = edges[i] - edges[i - 1];
            if (g >= 3 * m) continue; // Pause zwischen Paketen
            inBurst++;
            if (Math.Abs(g - m) <= Math.Max(1, m * 0.35)) regular++;
        }
        return inBurst > 0 && regular >= inBurst * 0.7;
    }

    /// <summary>
    /// Gibt es Pausen, die deutlich länger als ein Takt sind (Pakete statt Dauertakt)? Die Ruhezeit vor dem
    /// ersten und nach dem letzten Takt zählt mit.
    /// </summary>
    private static bool IsBursty(int[] edges, long length)
    {
        int m = MedianGap(edges);
        if (edges[0] > 4 * m || length - edges[^1] > 4 * m) return true;
        for (int i = 1; i < edges.Length; i++) if (edges[i] - edges[i - 1] >= 3 * m) return true;
        return false;
    }

    /// <summary>
    /// SPI-Modus aus dem Signal: CPOL = Ruhepegel von CLK (bei inaktivem CS bzw. am Anfang),
    /// CPHA aus der CLK-Flanke, mit der die Daten wechseln (die andere ist die Abtastflanke).
    /// </summary>
    public static int DetectMode(Capture c, int clk, int mosi, int miso, int cs)
    {
        var e = c.Edges(clk);
        if (e.Length == 0) return 0;
        bool cpol = c.Bit(clk, Math.Max(0, e[0] - 1));
        int tol = Tolerance(e);
        int onRising = 0, onFalling = 0;
        foreach (int d in new[] { mosi, miso })
        {
            if (d < 0) continue;
            foreach (int x in c.Edges(d))
            {
                int k = Nearest(e, x);
                if (Math.Abs(e[k] - x) > tol) continue;
                if (c.Bit(clk, e[k])) onRising++; else onFalling++;
            }
        }
        // Daten wechseln auf der einen Flanke, abgetastet wird auf der anderen
        bool sampleOnRising = onFalling >= onRising;
        bool cpha = sampleOnRising ? cpol : !cpol;
        return (cpol ? 2 : 0) + (cpha ? 1 : 0);
    }

    public override string Summary(Capture c, IReadOnlyDictionary<string, int> channels, IReadOnlyDictionary<string, string> options)
    {
        int clk = Ch(channels, "clk"), mosi = Ch(channels, "mosi"), miso = Ch(channels, "miso"), cs = Ch(channels, "cs");
        string mode = Opt(options, "mode");
        if (mode == "auto") mode = DetectMode(c, clk, mosi, miso, cs).ToString(CultureInfo.InvariantCulture);
        string D(int v) => v >= 0 ? $"D{v}" : "–";
        return $"CLK {D(clk)} · MOSI {D(mosi)} · MISO {D(miso)} · CS {D(cs)} · {Tr("Modus")} {mode}";
    }

    public override List<Annotation> Decode(Capture c, IReadOnlyDictionary<string, int> channels, IReadOnlyDictionary<string, string> options)
    {
        int clk = Ch(channels, "clk"), mosi = Ch(channels, "mosi"), miso = Ch(channels, "miso"), cs = Ch(channels, "cs");
        if (mosi < 0 && miso < 0) throw new InvalidOperationException(Tr("MOSI oder MISO zuordnen"));
        string modeText = Opt(options, "mode");
        int mode = modeText == "auto" ? DetectMode(c, clk, mosi, miso, cs) : int.Parse(modeText, CultureInfo.InvariantCulture);
        bool msbFirst = Opt(options, "order") == "MSB zuerst";
        int wordBits = int.Parse(Opt(options, "bits"), CultureInfo.InvariantCulture);
        bool csActiveLow = Opt(options, "cspol") == "low";
        bool cpol = mode >= 2, cpha = (mode & 1) == 1;
        bool sampleOnRising = cpol == cpha;

        var result = new List<Annotation>();
        var changes = cs >= 0 ? Merge(c.Edges(clk), c.Edges(cs)) : Merge(c.Edges(clk));
        bool Selected(int i) => cs < 0 || c.Bit(cs, i) != csActiveLow;

        int count = 0;
        long mo = 0, mi = 0, wordStart = 0;
        foreach (int i in changes)
        {
            if (cs >= 0 && c.Bit(cs, i) != c.Bit(cs, i - 1)) { count = 0; mo = mi = 0; continue; }
            if (!Selected(i)) continue;
            bool rising = c.Bit(clk, i) && !c.Bit(clk, i - 1);
            bool falling = !c.Bit(clk, i) && c.Bit(clk, i - 1);
            if (!(sampleOnRising ? rising : falling)) continue;

            if (count == 0) wordStart = i;
            int bMo = mosi >= 0 && c.Bit(mosi, i) ? 1 : 0;
            int bMi = miso >= 0 && c.Bit(miso, i) ? 1 : 0;
            if (msbFirst) { mo = mo << 1 | (uint)bMo; mi = mi << 1 | (uint)bMi; }
            else { mo |= (long)bMo << count; mi |= (long)bMi << count; }
            count++;
            if (count == wordBits)
            {
                long period = count > 1 ? (i - wordStart) / (count - 1) : 1;
                long end = i + Math.Max(1, period / 2);
                string fmt = "X" + (wordBits + 3) / 4;
                if (mosi >= 0) result.Add(new Annotation(wordStart, end, "0x" + mo.ToString(fmt), 0));
                if (miso >= 0) result.Add(new Annotation(wordStart, end, "0x" + mi.ToString(fmt), 1));
                count = 0; mo = mi = 0;
            }
        }
        return result;
    }
}
