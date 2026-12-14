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
                result.Add(new Annotation(byteStart, byteEnd, $"Adr. {Hex(addr)} {(read ? "R" : "W")}", 0, AnnotationKind.Address));
                firstByte = false;
            }
            else
            {
                result.Add(new Annotation(byteStart, byteEnd, (read ? "Lesen " : "Schreiben ") + Hex(value), 0));
            }
            long ackEnd = byteEnd + Math.Max(1, byteEnd - lastRise);
            result.Add(new Annotation(byteEnd, ackEnd, bit ? "NACK" : "ACK", 0, bit ? AnnotationKind.Error : AnnotationKind.Ack));
            bitCount = 0; value = 0;
        }
        return result;
    }
}
