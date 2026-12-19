namespace LogicAnalyzer.Core;

/// <summary>Eine Aufnahme: bis zu 16 Kanäle, ein Sample = ein Bit je Kanal.</summary>
public sealed class Capture
{
    public Capture(ushort[] samples, double sampleRate, int channelCount, long triggerIndex = -1)
    {
        if (channelCount is < 1 or > 16) throw new ArgumentOutOfRangeException(nameof(channelCount));
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        Samples = samples;
        SampleRate = sampleRate;
        ChannelCount = channelCount;
        TriggerIndex = triggerIndex;
        _edges = new int[channelCount][];
    }

    public ushort[] Samples { get; }
    public double SampleRate { get; }
    public int ChannelCount { get; }
    /// <summary>Sample-Index des Triggers, -1 = kein Trigger.</summary>
    public long TriggerIndex { get; }
    /// <summary>Hier beginnt sicher ein UART-Zeichen (Text-Trigger), -1 = unbekannt.</summary>
    public long FrameStart { get; init; } = -1;
    /// <summary>Nur die grobe Übersicht einer langen Aufnahme; die volle Aufnahme wird gerade geladen.</summary>
    public bool IsPreview { get; init; }
    public int Length => Samples.Length;
    public double Duration => Length / SampleRate;

    private readonly int[]?[] _edges;

    public bool Bit(int channel, int index) => ((Samples[index] >> channel) & 1) != 0;

    /// <summary>
    /// Zu grob abgetastet? Ein Kanal mit mindestens 16 Flanken, bei dem mindestens ein Viertel der Pegel nur
    /// 1 Sample lang ist: dann fallen Daten- und Taktflanken zusammen, kein Dekoder kann das Signal sicher lesen.
    /// Liefert den ersten solchen Kanal oder null.
    /// </summary>
    public int? Undersampled(IEnumerable<int> channels)
    {
        if (IsPreview) return null; // Übersicht aus Min/Max-Spalten: kurze Pegel sind dort normal
        foreach (int ch in channels)
        {
            if (ch < 0 || ch >= ChannelCount) continue;
            var e = Edges(ch);
            if (e.Length < 16) continue;
            int shortLevels = 0;
            for (int i = 1; i < e.Length; i++)
                if (e[i] - e[i - 1] <= 1) shortLevels++;
            if (shortLevels * 4 >= e.Length - 1) return ch;
        }
        return null;
    }

    /// <summary>Hinweis für den Nutzer, wenn <see cref="Undersampled"/> anschlägt.</summary>
    public string? RateWarning(IEnumerable<int> channels) => Undersampled(channels) is int ch
        ? Loc.TrF($"Abtastrate {Units.Frequency(SampleRate)} zu niedrig für D{ch}: Pegel nur 1 Sample lang, nötig mindestens {Units.Frequency(SampleRate * 4)} – Autoscale drücken, Zeit/Feld kleiner oder Speicher größer wählen")
        : null;

    /// <summary>Indizes, an denen sich der Kanal ändert (Sample i unterscheidet sich von i-1).</summary>
    public int[] Edges(int channel)
    {
        var cached = _edges[channel];
        if (cached != null) return cached;
        var list = new List<int>();
        var s = Samples;
        int mask = 1 << channel;
        for (int i = 1; i < s.Length; i++)
            if (((s[i] ^ s[i - 1]) & mask) != 0) list.Add(i);
        cached = list.ToArray();
        _edges[channel] = cached;
        return cached;
    }

    /// <summary>
    /// Sieht die Aufnahme für den Betrachter gleich aus? Gleiche Zeitbasis und je Kanal gleich viele Flanken,
    /// höchstens 0,5 % der Bildbreite verschoben (etwas Zittern ist normal).
    /// </summary>
    public bool LooksLike(Capture other, IEnumerable<int> channels)
    {
        if (Length != other.Length || SampleRate != other.SampleRate || TriggerIndex != other.TriggerIndex) return false;
        if (Length == 0) return true;
        int tolerance = Math.Max(2, Length / 200);
        foreach (int ch in channels)
        {
            if (ch >= ChannelCount || ch >= other.ChannelCount) continue;
            int[] a = Edges(ch), b = other.Edges(ch);
            if (a.Length != b.Length || Bit(ch, 0) != other.Bit(ch, 0)) return false;
            for (int i = 0; i < a.Length; i++) if (Math.Abs(a[i] - b[i]) > tolerance) return false;
        }
        return true;
    }

    /// <summary>Erster Flankenindex &gt;= index (oder Länge des Arrays).</summary>
    public static int FirstEdgeAtOrAfter(int[] edges, long index)
    {
        int lo = 0, hi = edges.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (edges[mid] < index) lo = mid + 1; else hi = mid;
        }
        return lo;
    }
}
