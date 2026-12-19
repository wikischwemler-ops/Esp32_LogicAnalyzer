using static LogicAnalyzer.Core.Loc;

namespace LogicAnalyzer.Core.Decoders;

/// <summary>
/// WS2812/WS2812B („NeoPixel“) und Verwandte: 800 kHz, ein Bit je 1,25 µs, High-Zeit kurz (≈ 0,4 µs) = 0,
/// lang (≈ 0,8 µs) = 1, MSB zuerst. 24 Bit je LED (GRB), mit RGBW 32 Bit. Eine Pause ab 50 µs beendet das Bild.
/// </summary>
public sealed class Ws2812Decoder : Decoder
{
    public override string Id => "ws2812";
    public override string Name => "WS2812";
    public override DecoderChannel[] Channels { get; } = [new("din", "DIN")];
    public override DecoderOption[] Options { get; } =
    [
        new("order", "Farbfolge", "GRB", ["GRB", "RGB", "GRBW", "RGBW"]),
        RowsChoice,
    ];
    public override string[] Rows { get; } = ["LED"];
    public override string[] RowChannels { get; } = ["din"];
    public override string[] BitRows => [Tr("Bits")];
    public override string[] BitRowChannels => ["din"];
    public override string[] TransferRows => [Tr("Übertragung")];
    public override string[] TransferRowChannels => ["din"];
    public override bool SupportsAutoChannel => true;

    private const double Threshold = 0.6e-6, MinHigh = 0.15e-6, MaxHigh = 1.2e-6, ResetGap = 50e-6;

    /// <summary>High-Pulse: (Beginn, Ende) in Samples.</summary>
    private static List<(int From, int To)> HighPulses(Capture c, int ch)
    {
        var list = new List<(int, int)>();
        int start = -1;
        foreach (int i in c.Edges(ch))
        {
            if (c.Bit(ch, i)) start = i;
            else if (start >= 0) { list.Add((start, i)); start = -1; }
        }
        return list;
    }

    public override Dictionary<string, int>? AutoDetect(Capture c, IReadOnlyDictionary<string, int> fixedChannels,
        IReadOnlyDictionary<string, string> options, IReadOnlySet<int> exclude)
    {
        if (c.SampleRate < 4e6) return null;
        int f = Fixed(fixedChannels, "din");
        int[] candidates = f >= 0 ? [f] : ActiveChannels(c, 48, exclude);
        int best = -1, bestLeds = 0;
        foreach (int ch in candidates)
        {
            List<Annotation> list;
            try { list = Decode(c, new Dictionary<string, int> { ["din"] = ch }, options); } catch { continue; }
            int leds = list.Count(a => a.Kind == AnnotationKind.Data);
            int errors = list.Count(a => a.Kind == AnnotationKind.Error);
            if (leds == 0 || errors * 2 > leds) continue;
            // ein gleichmäßiger Takt (z. B. 800 kHz Rechteck) hat nur eine Pulsbreite: dann sind alle Bits gleich
            var widths = HighPulses(c, ch).Select(p => p.To - p.From).Distinct().Count();
            if (widths < 2) continue;
            if (leds > bestLeds) { bestLeds = leds; best = ch; }
        }
        return best < 0 ? null : new() { ["din"] = best };
    }

    public override string Summary(Capture c, IReadOnlyDictionary<string, int> channels, IReadOnlyDictionary<string, string> options) =>
        $"D{Ch(channels, "din")} · {Opt(options, "order")}";

    public override List<Annotation> Decode(Capture c, IReadOnlyDictionary<string, int> channels, IReadOnlyDictionary<string, string> options)
    {
        int ch = Ch(channels, "din");
        if (c.SampleRate < 4e6) throw new InvalidOperationException(Tr("Abtastrate zu klein für WS2812 (mindestens 4 MHz)"));
        string order = Opt(options, "order");
        int bitsPerLed = order.Length * 8;
        var result = new List<Annotation>();
        int count = 0, led = 0;
        long value = 0, ledStart = 0, lastEnd = -1;
        long tail = (long)Math.Round(1.25e-6 * c.SampleRate);
        foreach (var (from, to) in HighPulses(c, ch))
        {
            double high = (to - from) / c.SampleRate;
            // Pause seit dem letzten Bit: Reset beendet das Bild, halbe LED bleibt als Fehler stehen
            if (lastEnd >= 0 && (from - lastEnd) / c.SampleRate > ResetGap)
            {
                if (count > 0) result.Add(new Annotation(ledStart, lastEnd, TrF($"{count} Bit"), 0, AnnotationKind.Error));
                count = 0; value = 0; led = 0;
            }
            if (high < MinHigh || high > MaxHigh) { result.Add(new Annotation(from, to, "?", 0, AnnotationKind.Error)); count = 0; value = 0; lastEnd = to; continue; }
            if (count == 0) ledStart = from;
            value = value << 1 | (high > Threshold ? 1L : 0L);
            count++;
            lastEnd = from + tail;
            if (count < bitsPerLed) continue;
            result.Add(new Annotation(ledStart, from + tail, $"{led}: {Color(value, order)}", 0));
            led++; count = 0; value = 0;
        }
        if (count > 0) result.Add(new Annotation(ledStart, lastEnd, TrF($"{count} Bit"), 0, AnnotationKind.Error));
        return result;
    }

    /// <summary>Farbe als #RRGGBB (mit Weiß: #RRGGBB W80).</summary>
    internal static string Color(long v, string order)
    {
        int n = order.Length;
        int Part(char k) => (int)(v >> (8 * (n - 1 - order.IndexOf(k))) & 0xFF);
        string rgb = $"#{Part('R'):X2}{Part('G'):X2}{Part('B'):X2}";
        return order.Contains('W') ? $"{rgb} W{Part('W'):X2}" : rgb;
    }

    /// <summary>Bits: jedes Bit mit 0 oder 1. Übertragung: ein Bild bis zur Reset-Pause, z. B. „3 LEDs“.</summary>
    public override List<Annotation> DecodeExtras(Capture c, IReadOnlyDictionary<string, int> channels,
        IReadOnlyDictionary<string, string> options, IReadOnlyList<Annotation> data)
    {
        int ch = Ch(channels, "din");
        long tail = (long)Math.Round(1.25e-6 * c.SampleRate);
        var result = new List<Annotation>();
        foreach (var (from, to) in HighPulses(c, ch))
        {
            double high = (to - from) / c.SampleRate;
            if (high < MinHigh || high > MaxHigh) continue;
            result.Add(new Annotation(from, from + tail, high > Threshold ? "1" : "0", 0));
        }
        foreach (var g in Group(data.Where(a => a.Kind == AnnotationKind.Data), ResetGap * c.SampleRate))
            result.Add(new Annotation(g[0].Start, g[^1].End, TrF($"{g.Count} LEDs"), 1));
        return result;
    }
}
