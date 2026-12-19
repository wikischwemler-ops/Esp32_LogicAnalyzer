using static LogicAnalyzer.Core.Loc;

namespace LogicAnalyzer.Core.Decoders;

/// <summary>
/// 1-Wire (Dallas/Maxim, z. B. DS18B20) in Standardgeschwindigkeit. Die Leitung ruht hoch; jede Aktion beginnt
/// mit einem Low-Puls des Masters: Reset ≥ 480 µs, danach der Presence-Puls des Slaves (60–240 µs).
/// Ein Bit ist ein kurzer Low-Puls: unter 15 µs = 1, 15–120 µs = 0 (gilt für Schreiben und Lesen).
/// </summary>
public sealed class OneWireDecoder : Decoder
{
    public override string Id => "onewire";
    public override string Name => "1-Wire";
    public override DecoderChannel[] Channels { get; } = [new("dq", "DQ")];
    public override DecoderOption[] Options { get; } = [RowsChoice];
    public override string[] Rows { get; } = ["1-Wire"];
    public override string[] RowChannels { get; } = ["dq"];
    public override string[] BitRows => [Tr("Bits")];
    public override string[] BitRowChannels => ["dq"];
    public override string[] TransferRows => [Tr("Übertragung")];
    public override string[] TransferRowChannels => ["dq"];
    public override bool SupportsAutoChannel => true;

    private const double ResetMin = 360e-6, BitZero = 15e-6, BitMax = 120e-6, PresenceWindow = 300e-6;

    private static readonly Dictionary<int, string> RomCommands = new()
    {
        [0x33] = "Read ROM", [0x55] = "Match ROM", [0xCC] = "Skip ROM", [0xF0] = "Search ROM",
        [0xEC] = "Alarm Search", [0x3C] = "Overdrive Skip", [0x69] = "Overdrive Match",
    };

    /// <summary>Low-Pulse der Leitung: (Beginn, Ende) in Samples.</summary>
    private static List<(int From, int To)> LowPulses(Capture c, int ch)
    {
        var e = c.Edges(ch);
        var list = new List<(int, int)>();
        foreach (int i in e)
        {
            if (c.Bit(ch, i)) { if (list.Count > 0 && list[^1].Item2 < 0) list[^1] = (list[^1].Item1, i); }
            else list.Add((i, -1));
        }
        if (list.Count > 0 && list[^1].Item2 < 0) list.RemoveAt(list.Count - 1); // läuft über das Ende hinaus
        return list;
    }

    public override Dictionary<string, int>? AutoDetect(Capture c, IReadOnlyDictionary<string, int> fixedChannels,
        IReadOnlyDictionary<string, string> options, IReadOnlySet<int> exclude)
    {
        int f = Fixed(fixedChannels, "dq");
        int[] candidates = f >= 0 ? [f] : ActiveChannels(c, 4, exclude);
        int best = -1, bestScore = 0;
        foreach (int ch in candidates)
        {
            if (!c.Bit(ch, 0) && c.Edges(ch).Length > 0 && c.Edges(ch)[0] < 10) continue; // ruht nicht hoch
            List<Annotation> list;
            try { list = Decode(c, new Dictionary<string, int> { ["dq"] = ch }, options); } catch { continue; }
            int presence = list.Count(a => a.Kind == AnnotationKind.Ack);
            int bytes = list.Count(a => a.Kind is AnnotationKind.Data or AnnotationKind.Address);
            int errors = list.Count(a => a.Kind == AnnotationKind.Error);
            if (presence == 0 || errors * 4 > bytes + presence) continue;
            int score = 4 * presence + bytes - 4 * errors;
            if (score > bestScore) { bestScore = score; best = ch; }
        }
        return best < 0 ? null : new() { ["dq"] = best };
    }

    public override string Summary(Capture c, IReadOnlyDictionary<string, int> channels, IReadOnlyDictionary<string, string> options) =>
        $"D{Ch(channels, "dq")}";

    public override List<Annotation> Decode(Capture c, IReadOnlyDictionary<string, int> channels, IReadOnlyDictionary<string, string> options)
    {
        int ch = Ch(channels, "dq");
        double us = c.SampleRate * 1e-6;
        if (us < 0.5) throw new InvalidOperationException(Tr("Abtastrate zu klein für 1-Wire (mindestens 500 kHz)"));
        var result = new List<Annotation>();
        int bit = 0, value = 0, byteIndex = 0;
        long byteStart = 0;
        bool afterReset = false, search = false;
        long resetEnd = -1;
        foreach (var (from, to) in LowPulses(c, ch))
        {
            double width = (to - from) / c.SampleRate;
            if (width >= ResetMin)
            {
                result.Add(new Annotation(from, to, "Reset", 0, AnnotationKind.Control));
                bit = value = byteIndex = 0; afterReset = true; search = false; resetEnd = to;
                continue;
            }
            // Presence: der erste Low-Puls kurz nach dem Reset, 60–240 µs lang
            if (afterReset && resetEnd >= 0 && (from - resetEnd) / c.SampleRate < PresenceWindow && width >= 50e-6 && width <= 300e-6)
            {
                result.Add(new Annotation(from, to, "Presence", 0, AnnotationKind.Ack));
                resetEnd = -1;
                continue;
            }
            resetEnd = -1;
            if (width > BitMax) { result.Add(new Annotation(from, to, "?", 0, AnnotationKind.Error)); bit = value = 0; continue; }
            if (search) continue; // Suche: je Bit drei Zeitschlitze, keine Bytes
            if (bit == 0) byteStart = from;
            if (width < BitZero) value |= 1 << bit;
            bit++;
            if (bit < 8) continue;
            long end = to + (long)(45 * us); // Rest des Zeitschlitzes
            if (afterReset && byteIndex == 0 && RomCommands.TryGetValue(value, out var cmd))
            {
                result.Add(new Annotation(byteStart, end, $"{cmd} {Hex(value)}", 0, AnnotationKind.Address));
                search = value is 0xF0 or 0xEC;
            }
            else result.Add(new Annotation(byteStart, end, Hex(value), 0));
            byteIndex++; bit = value = 0;
        }
        return result;
    }

    /// <summary>Bits: jeder Zeitschlitz mit 0 oder 1. Übertragung: Reset bis zum nächsten Reset, z. B. „Skip ROM: 44“.</summary>
    public override List<Annotation> DecodeExtras(Capture c, IReadOnlyDictionary<string, int> channels,
        IReadOnlyDictionary<string, string> options, IReadOnlyList<Annotation> data)
    {
        int ch = Ch(channels, "dq");
        long slot = (long)(c.SampleRate * 60e-6);
        var result = new List<Annotation>();
        var marks = data.Where(a => a.Kind is AnnotationKind.Control or AnnotationKind.Ack).Select(a => a.Start).ToHashSet(); // Reset, Presence
        foreach (var (from, to) in LowPulses(c, ch))
        {
            double width = (to - from) / c.SampleRate;
            if (width > BitMax || marks.Contains(from)) continue;
            result.Add(new Annotation(from, from + slot, width < BitZero ? "1" : "0", 0));
        }
        long start = -1;
        var parts = new List<string>();
        void Close(long end)
        {
            if (start >= 0 && parts.Count > 0)
                result.Add(new Annotation(start, end, parts[0] + (parts.Count > 1 ? ": " + string.Join(" ", parts.Skip(1)) : ""), 1));
            start = -1; parts.Clear();
        }
        foreach (var a in data)
        {
            if (a.Text == "Reset") { Close(a.Start); start = a.Start; }
            else if (start < 0) continue;
            else if (a.Kind == AnnotationKind.Address) parts.Add(a.Text.Split(" 0x")[0]);
            else if (a.Kind == AnnotationKind.Data) parts.Add(a.Text.Replace("0x", ""));
        }
        if (data.Count > 0) Close(data[^1].End);
        return result;
    }
}
