using System.Globalization;

namespace LogicAnalyzer.Core.Decoders;

public sealed class UartDecoder : Decoder
{
    public override string Id => "uart";
    public override string Name => "UART";
    public override DecoderChannel[] Channels { get; } = [new("rx", "RX")];
    public override DecoderOption[] Options { get; } =
    [
        new("baud", "Baudrate", "115200", ["9600", "19200", "38400", "57600", "115200", "230400", "460800", "921600", "1000000"]),
        new("bits", "Datenbits", "8", ["5", "6", "7", "8", "9"]),
        new("parity", "Parität", "keine", ["keine", "gerade", "ungerade"]),
        new("stop", "Stoppbits", "1", ["1", "1.5", "2"]),
        new("idle", "Ruhepegel", "high", ["high", "low"]),
        new("format", "Anzeige", "hex+ascii", ["hex+ascii", "hex", "ascii", "dez"]),
    ];
    public override string[] Rows { get; } = ["RX"];

    public override List<Annotation> Decode(Capture c, IReadOnlyDictionary<string, int> channels, IReadOnlyDictionary<string, string> options)
    {
        int ch = Ch(channels, "rx");
        double baud = double.Parse(Opt(options, "baud"), CultureInfo.InvariantCulture);
        int bits = int.Parse(Opt(options, "bits"), CultureInfo.InvariantCulture);
        string parity = Opt(options, "parity");
        double stop = double.Parse(Opt(options, "stop"), CultureInfo.InvariantCulture);
        bool idleHigh = Opt(options, "idle") == "high";
        string format = Opt(options, "format");
        if (baud <= 0) throw new InvalidOperationException("Baudrate muss größer 0 sein");

        double bit = c.SampleRate / baud;
        if (bit < 2) throw new InvalidOperationException("Abtastrate zu klein für diese Baudrate");
        int parityBits = parity == "keine" ? 0 : 1;
        var edges = c.Edges(ch);
        var result = new List<Annotation>();
        bool Level(long i) => c.Bit(ch, (int)Math.Min(i, c.Length - 1)) == idleHigh; // true = Ruhepegel

        long searchFrom = 0;
        int e = 0;
        while (true)
        {
            e = Capture.FirstEdgeAtOrAfter(edges, searchFrom);
            // nächste Flanke vom Ruhepegel weg = Startbit
            while (e < edges.Length && Level(edges[e])) e++;
            if (e >= edges.Length) break;
            long s = edges[e];
            double frame = (1 + bits + parityBits + stop) * bit;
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
            if (!stopOk) result.Add(new Annotation(s, end, text + " Rahmenfehler", 0, AnnotationKind.Error));
            else if (!parityOk) result.Add(new Annotation(s, end, text + " Paritätsfehler", 0, AnnotationKind.Error));
            else result.Add(new Annotation(s, end, text, 0));
            searchFrom = (long)(s + (1 + bits + parityBits + 0.5) * bit);
        }
        return result;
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
