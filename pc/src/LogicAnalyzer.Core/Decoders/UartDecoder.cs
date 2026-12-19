using static LogicAnalyzer.Core.Loc;
using System.Globalization;

namespace LogicAnalyzer.Core.Decoders;

public sealed class UartDecoder : Decoder
{
    public override string Id => "uart";
    public override string Name => "UART";
    public override DecoderChannel[] Channels { get; } = [new("rx", "RX")];
    public override DecoderOption[] Options { get; } =
    [
        new("baud", "Baudrate", "auto", ["auto", "9600", "19200", "38400", "57600", "115200", "230400", "460800", "921600", "1000000"]),
        new("bits", "Datenbits", "8", ["5", "6", "7", "8", "9"]),
        new("parity", "Parität", "keine", ["keine", "gerade", "ungerade"]),
        new("stop", "Stoppbits", "1", ["1", "1.5", "2"]),
        new("idle", "Ruhepegel", "high", ["high", "low"]),
        new("format", "Anzeige", "hex+ascii", ["hex+ascii", "hex", "ascii", "dez"]),
        RowsChoice,
    ];
    public override string[] Rows { get; } = ["RX"];
    public override string[] RowChannels { get; } = ["rx"];
    public override string[] BitRows => [Tr("Bits")];
    public override string[] BitRowChannels => ["rx"];
    public override string[] TransferRows => [Tr("Übertragung")];
    public override string[] TransferRowChannels => ["rx"];

    /// <summary>
    /// Bits: Start, Datenbits (LSB zuerst, so wie sie auf der Leitung kommen), Parität, Stopp.
    /// Übertragung: Zeichen ohne Pause dazwischen (Pause länger als zwei Zeichen trennt).
    /// </summary>
    public override List<Annotation> DecodeExtras(Capture c, IReadOnlyDictionary<string, int> channels,
        IReadOnlyDictionary<string, string> options, IReadOnlyList<Annotation> data)
    {
        int ch = Ch(channels, "rx");
        int bits = int.Parse(Opt(options, "bits"), CultureInfo.InvariantCulture);
        int parityBits = Opt(options, "parity") == "keine" ? 0 : 1;
        double stop = double.Parse(Opt(options, "stop"), CultureInfo.InvariantCulture);
        bool idleHigh = Opt(options, "idle") == "high";
        double slots = 1 + bits + parityBits + stop;
        var result = new List<Annotation>();
        foreach (var a in data)
        {
            double bit = (a.End - a.Start) / slots;
            long At(double k) => a.Start + (long)Math.Round(k * bit);
            bool One(double k) => c.Bit(ch, (int)Math.Min(At(k), c.Length - 1)) == idleHigh;
            result.Add(new Annotation(At(0), At(1), "Start", 0, AnnotationKind.Control));
            for (int i = 0; i < bits; i++)
                result.Add(new Annotation(At(1 + i), At(2 + i), One(1.5 + i) ? "1" : "0", 0));
            if (parityBits == 1)
                result.Add(new Annotation(At(1 + bits), At(2 + bits), "P" + (One(1.5 + bits) ? "1" : "0"), 0, AnnotationKind.Address));
            result.Add(new Annotation(At(1 + bits + parityBits), a.End, "Stop", 0,
                One(1.5 + bits + parityBits) ? AnnotationKind.Control : AnnotationKind.Error));
        }
        double frame = data.Count > 0 ? data.Min(a => a.End - a.Start) : 0;
        foreach (var g in Group(data, 2 * frame))
            result.Add(new Annotation(g[0].Start, g[^1].End, TransferText(g), 1));
        return result;
    }

    /// <summary>Text einer Übertragung: lesbarer Text in Anführungszeichen, sonst Hex-Bytes.</summary>
    internal static string TransferText(IReadOnlyList<Annotation> g)
    {
        string body;
        if (g.All(a => a.Value is >= 0x20 and < 0x7F or 0x0D or 0x0A or 0x09))
            body = "\"" + string.Concat(g.Select(a => a.Value switch { 0x0D => "\\r", 0x0A => "\\n", 0x09 => "\\t", _ => ((char)a.Value).ToString() })) + "\"";
        else
            body = string.Join(" ", g.Select(a => a.Value >= 0 ? a.Value.ToString("X2") : "??"));
        return $"{body} ({g.Count} B)";
    }

    public override List<Annotation> Decode(Capture c, IReadOnlyDictionary<string, int> channels, IReadOnlyDictionary<string, string> options)
    {
        int ch = Ch(channels, "rx");
        string baudText = Opt(options, "baud");
        double baud = baudText == "auto" ? DetectBaud(c, ch) : double.Parse(baudText, CultureInfo.InvariantCulture);

        int bits = int.Parse(Opt(options, "bits"), CultureInfo.InvariantCulture);
        string parity = Opt(options, "parity");
        double stop = double.Parse(Opt(options, "stop"), CultureInfo.InvariantCulture);
        bool idleHigh = Opt(options, "idle") == "high";
        string format = Opt(options, "format");
        if (baud <= 0) throw new InvalidOperationException(Tr("Baudrate muss größer 0 sein"));

        double bit = c.SampleRate / baud;
        if (baudText == "auto" && Undersampled(c.Edges(ch), bit))
            throw new InvalidOperationException(Tr("Abtastrate zu klein, um die Baudrate zu erkennen – kürzere Zeit je Feld oder mehr Speicher wählen"));
        if (bit < 2) throw new InvalidOperationException(Tr("Abtastrate zu klein für diese Baudrate"));
        int parityBits = parity == "keine" ? 0 : 1;
        var edges = c.Edges(ch);
        bool Level(long i) => c.Bit(ch, (int)Math.Min(i, c.Length - 1)) == idleHigh; // true = Ruhepegel

        double frame = (1 + bits + parityBits + stop) * bit;

        List<Annotation> Run(long searchFrom, bool startAtZero)
        {
        var result = new List<Annotation>();
        int e = 0;
        while (true)
        {
            long s;
            if (startAtZero) { s = 0; startAtZero = false; }
            else
            {
                e = Capture.FirstEdgeAtOrAfter(edges, searchFrom);
                // nächste Flanke vom Ruhepegel weg = Startbit
                while (e < edges.Length && Level(edges[e])) e++;
                if (e >= edges.Length) break;
                s = edges[e];
            }
            if (s + frame > c.Length) break;
            if (Level((long)(s + bit / 2))) { searchFrom = s + 1; continue; } // Störimpuls

            int value = 0, ones = 0;
            for (int i = 0; i < bits; i++)
            {
                bool one = Level((long)(s + (1.5 + i) * bit)); // Ruhepegel = logisch 1
                if (one) { value |= 1 << i; ones++; }
            }
            bool parityOk = true;
            if (parityBits == 1)
            {
                bool p = Level((long)(s + (1.5 + bits) * bit));
                if (p) ones++;
                parityOk = parity == "gerade" ? ones % 2 == 0 : ones % 2 == 1;
            }
            bool stopOk = Level((long)(s + (1 + bits + parityBits + 0.5) * bit));
            long end = (long)(s + (1 + bits + parityBits) * bit + bit * stop);
            string text = Format(value, format);
            if (!stopOk) result.Add(new Annotation(s, end, text + Tr(" Rahmenfehler"), 0, AnnotationKind.Error));
            else if (!parityOk) result.Add(new Annotation(s, end, text + Tr(" Paritätsfehler"), 0, AnnotationKind.Error));
            else result.Add(new Annotation(s, end, text, 0) { Value = value });
            searchFrom = (long)(s + (1 + bits + parityBits + 0.5) * bit);
        }
        return result;
        }

        // Getriggerte Aufnahme beginnt genau im Startbit: die Leitung steht bei Sample 0 schon nicht mehr auf Ruhepegel.
        var best = Run(0, c.TriggerIndex == 0 && !Level(0));
        // Beginnt die Aufnahme mitten in einem Zeichen (z. B. Trigger auf steigende Flanke), stimmt der Zeichentakt
        // am Anfang nicht. Dann ab jeder der ersten Flanken neu ansetzen und den Takt mit den wenigsten Fehlern nehmen.
        // Mitten im Zeichen: getriggert und die erste Flanke liegt innerhalb eines Zeichens,
        // oder ungetriggert und die Leitung wechselt schon im ersten halben Bit.
        bool startsInFrame = edges.Length > 0 && !(c.TriggerIndex == 0 && !Level(0))
            && (c.TriggerIndex == 0 ? edges[0] < frame : edges[0] < bit / 2);
        if (c.FrameStart >= 0)
        {
            // Text-Trigger: dort beginnt sicher ein Zeichen. Den Takt davor so wählen, dass er dort ankommt.
            int Good(List<Annotation> l) => l.Any(a => Math.Abs(a.Start - c.FrameStart) < bit / 2)
                ? l.Count(a => a.Kind != AnnotationKind.Error) - 2 * l.Count(a => a.Kind == AnnotationKind.Error) : int.MinValue;
            int good = Good(best);
            foreach (var edge in edges.TakeWhile(x => x <= c.FrameStart && x < edges[0] + 2 * frame).Append((int)c.FrameStart))
            {
                if (Level(edge)) continue;
                var r = Run(edge, false);
                if (Good(r) > good) { good = Good(r); best = r; }
            }
        }
        else if (startsInFrame && best.Count > 0 && best.Take(3).Any(a => a.Kind == AnnotationKind.Error))
        {
            int Score(List<Annotation> l) => l.Count(a => a.Kind != AnnotationKind.Error) - 2 * l.Count(a => a.Kind == AnnotationKind.Error);
            int bestScore = Score(best);
            foreach (var edge in edges.TakeWhile(x => x < best[0].Start + 2 * frame))
            {
                if (Level(edge)) continue; // nur Flanken vom Ruhepegel weg können Startbits sein
                var r = Run(edge, false);
                int sc = Score(r);
                if (sc > bestScore) { best = r; bestScore = sc; }
            }
        }
        return best;
    }

    public override bool SupportsAutoChannel => true;

    /// <summary>Probiert jeden Kanal mit automatischer Baudrate; der mit den meisten fehlerfreien Zeichen gewinnt.</summary>
    public override Dictionary<string, int>? AutoDetect(Capture c, IReadOnlyDictionary<string, int> fixedChannels,
        IReadOnlyDictionary<string, string> options, IReadOnlySet<int> exclude)
    {
        if (Fixed(fixedChannels, "rx") is var rx and >= 0) return new() { ["rx"] = rx };
        var opts = new Dictionary<string, string>(options) { ["baud"] = options.GetValueOrDefault("baud", "auto") };
        int best = -1, bestScore = 1; // mindestens 2 Punkte nötig
        foreach (int ch in ActiveChannels(c, 6, exclude))
        {
            if (IsPeriodic(c.Edges(ch))) continue; // Dauertakt, kein UART
            try
            {
                var list = Decode(c, new Dictionary<string, int> { ["rx"] = ch }, opts);
                int ok = list.Count(a => a.Kind != AnnotationKind.Error), bad = list.Count - ok;
                int score = ok - 2 * bad;
                if (score > bestScore) { bestScore = score; best = ch; }
            }
            catch { /* Kanal unbrauchbar */ }
        }
        return best < 0 ? null : new Dictionary<string, int> { ["rx"] = best };
    }

    public override string Summary(Capture c, IReadOnlyDictionary<string, int> channels, IReadOnlyDictionary<string, string> options)
    {
        string baud = options.GetValueOrDefault("baud", "auto");
        if (string.IsNullOrWhiteSpace(baud) || baud == "auto")
            baud = DetectBaud(c, Ch(channels, "rx")).ToString("0", CultureInfo.InvariantCulture);
        return $"D{Ch(channels, "rx")} · {baud} Bd";
    }

    /// <summary>
    /// Zu grob abgetastet: unter 4 Samples je Bit oder viele 1-Sample-Pulse. Dann wäre jede erkannte Baudrate geraten.
    /// </summary>
    private static bool Undersampled(int[] edges, double bit)
    {
        if (bit < 4) return true;
        int single = 0;
        for (int i = 1; i < edges.Length; i++) if (edges[i] - edges[i - 1] == 1) single++;
        return edges.Length > 8 && single * 4 > edges.Length;
    }

    private static readonly double[] StandardBauds =
        [1200, 2400, 4800, 9600, 14400, 19200, 28800, 38400, 57600, 76800, 115200, 230400, 250000, 460800, 500000, 921600, 1000000, 2000000];

    /// <summary>
    /// Baudrate aus der kürzesten häufigen Flankenlänge (= ein Bit). Rastet auf eine Standardrate ein,
    /// wenn sie innerhalb von 6 % liegt; sonst wird der gemessene Wert verwendet.
    /// </summary>
    public static double DetectBaud(Capture c, int ch)
    {
        var edges = c.Edges(ch);
        if (edges.Length < 2) return 115200;
        var widths = new List<long>(edges.Length);
        for (int i = 1; i < edges.Length; i++)
        {
            long w = edges[i] - edges[i - 1];
            if (w >= 2) widths.Add(w); // 1-Sample-Störimpulse ignorieren
        }
        if (widths.Count == 0) return 115200;
        widths.Sort();
        int need = widths.Count >= 6 ? 3 : 1; // eine Länge zählt, wenn sie mehrfach vorkommt
        double bit = widths[0];
        for (int i = 0; i < widths.Count; i++)
        {
            double lo = widths[i], hi = lo * 1.15;
            int n = 0;
            for (int j = i; j < widths.Count && widths[j] <= hi; j++) n++;
            if (n >= need) { bit = widths.Skip(i).Take(n).Average(); break; }
        }
        double baud = c.SampleRate / bit;
        double best = StandardBauds.OrderBy(b => Math.Abs(b - baud) / b).First();
        return Math.Abs(best - baud) / best <= 0.06 ? best : Math.Round(baud);
    }

    private static string Format(int v, string format)
    {
        string ascii = v is >= 32 and < 127 ? $"'{(char)v}'" : v switch { 10 => "\\n", 13 => "\\r", 0 => "\\0", _ => "·" };
        return format switch
        {
            "hex" => Hex(v),
            "ascii" => ascii,
            "dez" => v.ToString(CultureInfo.InvariantCulture),
            _ => $"{Hex(v)} {ascii}",
        };
    }
}
