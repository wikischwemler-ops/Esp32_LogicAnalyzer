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
        new("mode", "Modus", "0", ["0", "1", "2", "3"]),
        new("order", "Bitfolge", "MSB zuerst", ["MSB zuerst", "LSB zuerst"]),
        new("bits", "Wortbreite", "8", ["4", "8", "16", "24", "32"]),
        new("cspol", "CS aktiv", "low", ["low", "high"]),
    ];
    public override string[] Rows { get; } = ["MOSI", "MISO"];

    public override List<Annotation> Decode(Capture c, IReadOnlyDictionary<string, int> channels, IReadOnlyDictionary<string, string> options)
    {
        int clk = Ch(channels, "clk"), mosi = Ch(channels, "mosi"), miso = Ch(channels, "miso"), cs = Ch(channels, "cs");
        if (mosi < 0 && miso < 0) throw new InvalidOperationException("MOSI oder MISO zuordnen");
        int mode = int.Parse(Opt(options, "mode"), CultureInfo.InvariantCulture);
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
