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
    public int Length => Samples.Length;
    public double Duration => Length / SampleRate;

    private readonly int[]?[] _edges;

    public bool Bit(int channel, int index) => ((Samples[index] >> channel) & 1) != 0;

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
