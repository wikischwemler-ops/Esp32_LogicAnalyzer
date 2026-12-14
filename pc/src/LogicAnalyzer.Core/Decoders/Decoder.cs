namespace LogicAnalyzer.Core.Decoders;

public enum AnnotationKind { Data, Address, Control, Ack, Error }

/// <summary>Ein Ergebnis eines Dekoders über einen Sample-Bereich [Start, End).</summary>
public sealed record Annotation(long Start, long End, string Text, int Row, AnnotationKind Kind = AnnotationKind.Data);

public sealed record DecoderChannel(string Key, string Label, bool Optional = false);

public sealed record DecoderOption(string Key, string Label, string Default, string[]? Choices = null);

public abstract class Decoder
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract DecoderChannel[] Channels { get; }
    public abstract DecoderOption[] Options { get; }
    /// <summary>Namen der Ergebniszeilen, z. B. „MOSI“, „MISO“.</summary>
    public abstract string[] Rows { get; }

    /// <param name="channels">Zuordnung Schlüssel → Kanalnummer; optionale Kanäle fehlen oder sind -1.</param>
    public abstract List<Annotation> Decode(Capture c, IReadOnlyDictionary<string, int> channels, IReadOnlyDictionary<string, string> options);

    protected static int Ch(IReadOnlyDictionary<string, int> map, string key) =>
        map.TryGetValue(key, out var v) ? v : -1;

    protected string Opt(IReadOnlyDictionary<string, string> map, string key) =>
        map.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : Options.First(o => o.Key == key).Default;

    /// <summary>Zwei sortierte Flankenlisten zu einer zusammenführen (ohne Doppelte).</summary>
    protected static List<int> Merge(params int[][] lists)
    {
        var all = new List<int>(lists.Sum(l => l.Length));
        foreach (var l in lists) all.AddRange(l);
        all.Sort();
        var result = new List<int>(all.Count);
        foreach (var v in all) if (result.Count == 0 || result[^1] != v) result.Add(v);
        return result;
    }

    protected static string Hex(int v) => "0x" + v.ToString("X2");
}

/// <summary>Ein Dekoder in der Ansicht mit seiner Kanalzuordnung und seinen Optionen.</summary>
public sealed class DecoderInstance(Decoder decoder)
{
    public Decoder Decoder { get; } = decoder;
    public Dictionary<string, int> Channels { get; } = new();
    public Dictionary<string, string> Options { get; } = new();
    public List<Annotation> Result { get; private set; } = [];
    public string? Error { get; private set; }

    public string Title
    {
        get
        {
            var used = Decoder.Channels.Where(c => Channels.TryGetValue(c.Key, out var v) && v >= 0)
                .Select(c => $"{c.Label}=D{Channels[c.Key]}");
            return $"{Decoder.Name} ({string.Join(", ", used)})";
        }
    }

    public void Run(Capture capture)
    {
        try
        {
            foreach (var c in Decoder.Channels.Where(c => !c.Optional))
                if (!Channels.TryGetValue(c.Key, out var v) || v < 0 || v >= capture.ChannelCount)
                    throw new InvalidOperationException($"Kanal „{c.Label}“ fehlt");
            Result = Decoder.Decode(capture, Channels, Options);
            Error = null;
        }
        catch (Exception e)
        {
            Result = [];
            Error = e.Message;
        }
    }
}

public static class DecoderRegistry
{
    public static IReadOnlyList<Decoder> All { get; } = [new UartDecoder(), new I2cDecoder(), new SpiDecoder()];
    public static Decoder? Find(string id) => All.FirstOrDefault(d => d.Id == id);
}
