using static LogicAnalyzer.Core.Loc;
using System.Globalization;
using System.Text;

namespace LogicAnalyzer.Core.Devices;

/// <summary>Trigger auf eine Zeichenfolge einer UART-Leitung (8 Datenbits, keine Parität, Ruhepegel high).</summary>
public sealed record TextTrigger(int Channel, double Baud, byte[] Pattern)
{
    public const int MaxLength = 32; // mehr merkt sich die Firmware nicht

    /// <summary>Eingabe in Bytes: Text wie getippt, dazu \r \n \t \\ und \x41 für beliebige Werte. null, wenn leer oder ungültig.</summary>
    public static byte[]? Parse(string text)
    {
        var bytes = new List<byte>();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\') { bytes.AddRange(Encoding.UTF8.GetBytes(text, i, char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1)); if (char.IsHighSurrogate(text[i])) i++; continue; }
            if (++i >= text.Length) return null;
            switch (text[i])
            {
                case 'r': bytes.Add(13); break;
                case 'n': bytes.Add(10); break;
                case 't': bytes.Add(9); break;
                case '\\': bytes.Add((byte)'\\'); break;
                case 'x' when i + 2 < text.Length && byte.TryParse(text.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v):
                    bytes.Add(v); i += 2; break;
                default: return null;
            }
        }
        return bytes.Count is 0 or > MaxLength ? null : bytes.ToArray();
    }

    /// <summary>Hex-Eingabe in Bytes: "72 6C 64", "726C64" oder "0x72, 0x6C". null, wenn leer oder ungültig.</summary>
    public static byte[]? ParseHex(string text)
    {
        var bytes = new List<byte>();
        foreach (var part in text.Split([' ', ',', ';', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var t = part.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? part[2..] : part;
            if (t.Length == 1) t = "0" + t;
            if (t.Length == 0 || t.Length % 2 != 0 || !t.All(char.IsAsciiHexDigit)) return null;
            bytes.AddRange(Convert.FromHexString(t));
        }
        return bytes.Count is 0 or > MaxLength ? null : bytes.ToArray();
    }

    public static string FormatHex(IEnumerable<byte> bytes) => string.Join(' ', bytes.Select(b => b.ToString("X2")));

    /// <summary>Bytes so schreiben, dass <see cref="Parse"/> sie wieder liest.</summary>
    public static string FormatText(IEnumerable<byte> bytes) => string.Concat(bytes.Select(b => b switch
    {
        13 => "\\r", 10 => "\\n", 9 => "\\t", (byte)'\\' => "\\\\",
        >= 0x20 and < 0x7F => ((char)b).ToString(),
        _ => $"\\x{b:X2}",
    }));

    private double Frame(double rate) => rate / Baud * 10;

    /// <summary>
    /// Sucht die Zeichenfolge in den Daten: ab jeder fallenden Flanke, Zeichen für Zeichen. So stört es nicht, wenn die
    /// Aufnahme mitten in einem Zeichen beginnt. Liefert den Beginn des ersten Startbits oder -1; mit
    /// <paramref name="expectedEnd"/> den Treffer, dessen Ende dieser Stelle am nächsten liegt.
    /// </summary>
    public int Find(Capture c, long expectedEnd = -1)
    {
        double bit = c.SampleRate / Baud;
        if (bit < 3 || Channel >= c.ChannelCount) return -1;
        var edges = c.Edges(Channel);
        int best = -1;
        double bestOff = double.MaxValue;
        foreach (int start in edges)
        {
            if (c.Bit(Channel, start)) continue; // nur fallende Flanken
            double end = Match(c, edges, start, bit);
            if (end < 0) continue;
            if (expectedEnd < 0) return start;
            double off = Math.Abs(end - expectedEnd);
            if (off < bestOff) { bestOff = off; best = start; }
        }
        return best;
    }

    private double Match(Capture c, int[] edges, long start, double bit)
    {
        long s = start;
        for (int k = 0; k < Pattern.Length; k++)
        {
            if (k > 0)
            {
                // nächstes Startbit: erste fallende Flanke nach der Mitte des Stoppbits
                int e = Capture.FirstEdgeAtOrAfter(edges, (long)(s + 9.5 * bit));
                while (e < edges.Length && c.Bit(Channel, edges[e])) e++;
                if (e >= edges.Length) return -1;
                s = edges[e];
            }
            if (s + 9.5 * bit >= c.Length) return -1;
            bool At(double n) => c.Bit(Channel, (int)(s + n * bit));
            if (At(0.5) || !At(9.5)) return -1;
            for (int i = 0; i < 8; i++)
                if (At(1.5 + i) != ((Pattern[k] >> i & 1) != 0)) return -1;
        }
        return s + 10 * bit;
    }

    /// <summary>
    /// Nimmt auf, bis die Zeichenfolge kommt. Kann die Firmware selbst mitlesen, geht dabei kein Paket verloren; sonst wird
    /// laufend aufgenommen und im PC gesucht. Der Trigger liegt danach auf dem Anfang der Zeichenfolge.
    /// </summary>
    public async Task<Capture> CaptureAsync(ILogicDevice dev, CaptureSettings s, IProgress<string>? progress, CancellationToken ct)
    {
        bool inDevice = dev.Info is { TextTrigger: true };
        int text = (int)Math.Ceiling(Pattern.Length * Frame(s.SampleRate));
        int margin = (int)Math.Ceiling(2 * Frame(s.SampleRate) + 200e-6 * s.SampleRate);
        long max = dev.Info is { MaxSamples: > 0 } i ? i.MaxSamples : int.MaxValue;
        // Das Gerät löst am Ende der Zeichenfolge aus, gezeigt wird ab ihrem Anfang: entsprechend mehr aufnehmen
        int extra = inDevice ? text + 2 * margin : 2 * s.SampleCount;
        int count = (int)Math.Min(max, (long)s.SampleCount + extra);
        int pre = inDevice ? Math.Min(s.PreTriggerSamples + text + margin, count - 4) : s.PreTriggerSamples;
        var wide = s with
        {
            SampleCount = count, PreTriggerSamples = pre, TriggerChannel = Channel, TriggerRising = false,
            TimeoutSeconds = inDevice ? 24 * 3600 : 1, Text = inDevice ? this : null,
        };
        progress?.Report(Tr("Warte auf die Zeichenfolge …"));
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Capture c;
            try { c = await dev.CaptureAsync(wide, null, ct); }
            catch (NoDataException) { continue; } // auf der Leitung war nichts los
            int at = Find(c, inDevice ? c.TriggerIndex : -1);
            if (at >= 0) return Crop(c, at, s.PreTriggerSamples, SumpProtocol.AlignCount(s.SampleCount));
            await Task.Yield();
        }
    }

    /// <summary>Ausschnitt mit dem Trigger auf <paramref name="at"/>; kürzer, wenn die Aufnahme dort endet.</summary>
    public static Capture Crop(Capture c, int at, int pre, int count)
    {
        int from = Math.Max(0, at - pre), to = Math.Min(c.Length, from + count);
        return new Capture(c.Samples[from..to], c.SampleRate, c.ChannelCount, at - from) { FrameStart = at - from };
    }
}
