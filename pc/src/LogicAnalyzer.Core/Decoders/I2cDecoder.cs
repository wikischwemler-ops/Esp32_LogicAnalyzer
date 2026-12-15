using static LogicAnalyzer.Core.Loc;
namespace LogicAnalyzer.Core.Decoders;

public sealed class I2cDecoder : Decoder
{
    public override string Id => "i2c";
    public override string Name => "I²C";
    public override DecoderChannel[] Channels { get; } = [new("scl", "SCL"), new("sda", "SDA")];
    public override DecoderOption[] Options { get; } =
    [
        new("addr", "Adressformat", "7 Bit", ["7 Bit", "8 Bit"]),
    ];
    public override string[] Rows { get; } = ["I²C"];
    public override string[] RowChannels { get; } = ["sda"];

    public override bool SupportsAutoChannel => true;

    /// <summary>
    /// Probiert alle Kanalpaare (SCL, SDA). Ein Paar zählt, wenn mindestens eine Adresse mit ACK entsteht;
    /// es gewinnt das Paar mit den meisten ACKs (NACKs zählen dagegen).
    /// </summary>
    public override Dictionary<string, int>? AutoDetect(Capture c, IReadOnlyDictionary<string, int> fixedChannels,
        IReadOnlyDictionary<string, string> options, IReadOnlySet<int> exclude)
    {
        var active = ActiveChannels(c, 6, exclude);
        int fs = Fixed(fixedChannels, "scl"), fd = Fixed(fixedChannels, "sda");
        int[] scls = fs >= 0 ? [fs] : active, sdas = fd >= 0 ? [fd] : active;
        int bestScl = -1, bestSda = -1, bestScore = 0;
        foreach (int scl in scls)
            foreach (int sda in sdas)
            {
                if (scl == sda) continue;
                int score = Score(c, scl, sda, options);
                if (score > bestScore) { bestScore = score; bestScl = scl; bestSda = sda; }
            }
        return bestScl < 0 ? null : new() { ["scl"] = bestScl, ["sda"] = bestSda };
    }

    /// <summary>Wie gut passt das Paar? 0 = kein I²C.</summary>
    internal int Score(Capture c, int scl, int sda, IReadOnlyDictionary<string, string> options)
    {
        // Ein Takt, der über die ganze Aufnahme durchläuft, ist kein SCL: bei I²C ruht der Takt zwischen den Übertragungen
        var se = c.Edges(scl);
        if (IsPeriodic(se))
        {
            double gap = (se[^1] - se[0]) / (double)Math.Max(1, se.Length - 1);
            if (se[0] < 3 * gap && c.Length - se[^1] < 3 * gap) return 0;
        }
        var list = Decode(c, new Dictionary<string, int> { ["scl"] = scl, ["sda"] = sda }, options);
        int addr = list.Count(a => a.Kind == AnnotationKind.Address);
        int acks = list.Count(a => a.Kind == AnnotationKind.Ack);
        int nacks = list.Count(a => a.Text == "NACK");
        if (addr == 0 || acks == 0 || acks < nacks) return 0;
        // Bei echtem I²C wechselt SDA bei hohem SCL nur für Start und Stopp (je Übertragung etwa zwei- bis dreimal).
        // Wechselt SDA dort viel öfter, ist es kein I²C-Paar (z. B. UART-Leitung und ein freier Takt).
        int startStop = c.Edges(sda).Count(i => c.Bit(scl, i));
        if (startStop > 3 * addr + 2) return 0;
        return Math.Max(0, 2 * acks + addr - 3 * nacks);
    }

    public override string Summary(Capture c, IReadOnlyDictionary<string, int> channels, IReadOnlyDictionary<string, string> options) =>
        $"SCL D{Ch(channels, "scl")} · SDA D{Ch(channels, "sda")}";

    public override List<Annotation> Decode(Capture c, IReadOnlyDictionary<string, int> channels, IReadOnlyDictionary<string, string> options)
    {
        int scl = Ch(channels, "scl"), sda = Ch(channels, "sda");
        bool eightBit = Opt(options, "addr") == "8 Bit";
        var result = new List<Annotation>();
        var changes = Merge(c.Edges(scl), c.Edges(sda));

        bool inFrame = false, firstByte = false;
        int bitCount = 0, value = 0;
        long byteStart = 0, lastRise = 0;
        bool read = false;

        foreach (int i in changes)
        {
            bool sclPrev = c.Bit(scl, i - 1), sclNow = c.Bit(scl, i);
            bool sdaPrev = c.Bit(sda, i - 1), sdaNow = c.Bit(sda, i);

            if (sclPrev && sclNow && sdaPrev != sdaNow)
            {
                long w = Math.Max(1, (long)(c.SampleRate / 1e6)); // Breite der Markierung
                if (!sdaNow)
                {
                    result.Add(new Annotation(i, i + w, inFrame ? "Sr" : "S", 0, AnnotationKind.Control));
                    inFrame = true; firstByte = true; bitCount = 0; value = 0;
                }
                else
                {
                    result.Add(new Annotation(i, i + w, "P", 0, AnnotationKind.Control));
                    inFrame = false;
                }
                continue;
            }

            if (!inFrame || sclPrev || !sclNow) continue; // nur steigende SCL-Flanken
            bool bit = sdaNow; // SDA ist stabil, solange SCL hoch ist
            if (bitCount == 0) byteStart = i;
            if (bitCount < 8)
            {
                value = value << 1 | (bit ? 1 : 0);
                bitCount++;
                lastRise = i;
                continue;
            }

            // 9. Takt: ACK/NACK
            long byteEnd = i;
            if (firstByte)
            {
                read = (value & 1) != 0;
                int addr = eightBit ? value & 0xFE : value >> 1;
                result.Add(new Annotation(byteStart, byteEnd, TrF($"Adr. {Hex(addr)} {(read ? "R" : "W")}"), 0, AnnotationKind.Address));
                firstByte = false;
            }
            else
            {
                result.Add(new Annotation(byteStart, byteEnd, (read ? Tr("Lesen ") : Tr("Schreiben ")) + Hex(value), 0));
            }
            long ackEnd = byteEnd + Math.Max(1, byteEnd - lastRise);
            result.Add(new Annotation(byteEnd, ackEnd, bit ? "NACK" : "ACK", 0, bit ? AnnotationKind.Error : AnnotationKind.Ack));
            bitCount = 0; value = 0;
        }
        return result;
    }
}
