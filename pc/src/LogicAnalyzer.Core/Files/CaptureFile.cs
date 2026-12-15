using static LogicAnalyzer.Core.Loc;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using LogicAnalyzer.Core.Decoders;

namespace LogicAnalyzer.Core.Files;

/// <summary>Inhalt einer gespeicherten Sitzung.</summary>
public sealed class Session
{
    public required Capture Capture { get; init; }
    public string[] ChannelNames { get; init; } = [];
    public bool[] ChannelVisible { get; init; } = [];
    public List<DecoderInstance> Decoders { get; init; } = [];
}

/// <summary>Eigenes Dateiformat .lacap: ZIP mit capture.json und samples.bin (UInt16 LE).</summary>
public static class CaptureFile
{
    public const string Extension = ".lacap";

    private sealed record DecoderDto(string Id, Dictionary<string, int> Channels, Dictionary<string, string> Options);
    private sealed record HeaderDto(int Version, double SampleRate, int ChannelCount, int SampleCount, long TriggerIndex,
        string[] ChannelNames, bool[] ChannelVisible, List<DecoderDto> Decoders);

    public static void Save(string path, Session s)
    {
        var c = s.Capture;
        var header = new HeaderDto(1, c.SampleRate, c.ChannelCount, c.Length, c.TriggerIndex, s.ChannelNames, s.ChannelVisible,
            s.Decoders.Select(d => new DecoderDto(d.Decoder.Id, new(d.Channels), new(d.Options))).ToList());
        string tmp = path + ".tmp";
        using (var fs = File.Create(tmp))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("capture.json").Open(), new UTF8Encoding(false)))
                w.Write(JsonSerializer.Serialize(header, new JsonSerializerOptions { WriteIndented = true }));
            using var bin = zip.CreateEntry("samples.bin", CompressionLevel.Optimal).Open();
            var bytes = new byte[c.Length * 2];
            Buffer.BlockCopy(c.Samples, 0, bytes, 0, bytes.Length); // Windows/x64: little endian
            bin.Write(bytes);
        }
        File.Move(tmp, path, true);
    }

    public static Session Load(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var hEntry = zip.GetEntry("capture.json") ?? throw new InvalidDataException(Tr("capture.json fehlt"));
        HeaderDto h;
        using (var r = new StreamReader(hEntry.Open()))
            h = JsonSerializer.Deserialize<HeaderDto>(r.ReadToEnd()) ?? throw new InvalidDataException(Tr("Kopf leer"));
        if (h.Version != 1) throw new InvalidDataException(TrF($"Unbekannte Version {h.Version}"));
        var bEntry = zip.GetEntry("samples.bin") ?? throw new InvalidDataException(Tr("samples.bin fehlt"));
        var bytes = new byte[h.SampleCount * 2];
        using (var b = bEntry.Open()) b.ReadExactly(bytes);
        var samples = new ushort[h.SampleCount];
        Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
        var cap = new Capture(samples, h.SampleRate, h.ChannelCount, h.TriggerIndex);
        var decs = new List<DecoderInstance>();
        foreach (var d in h.Decoders)
        {
            var dec = DecoderRegistry.Find(d.Id);
            if (dec == null) continue;
            var inst = new DecoderInstance(dec);
            foreach (var kv in d.Channels) inst.Channels[kv.Key] = kv.Value;
            foreach (var kv in d.Options) inst.Options[kv.Key] = kv.Value;
            decs.Add(inst);
        }
        return new Session { Capture = cap, ChannelNames = h.ChannelNames, ChannelVisible = h.ChannelVisible, Decoders = decs };
    }
}

/// <summary>Export als Value Change Dump (IEEE 1364), lesbar in vielen Werkzeugen.</summary>
public static class VcdExport
{
    public static void Write(TextWriter w, Capture c, IReadOnlyList<string> names)
    {
        // Zeitbasis: kleinste ganze ns-Zahl je Sample
        double ns = 1e9 / c.SampleRate;
        bool integerNs = Math.Abs(ns - Math.Round(ns)) < 1e-9 && ns >= 1;
        string unit = integerNs ? "1 ns" : "1 ps";
        double perSample = integerNs ? Math.Round(ns) : 1e12 / c.SampleRate;

        w.WriteLine($"$date {DateTime.Now:yyyy-MM-dd HH:mm:ss} $end");
        w.WriteLine("$version Esp32 LogicAnalyzer $end");
        w.WriteLine($"$timescale {unit} $end");
        w.WriteLine("$scope module logic $end");
        for (int ch = 0; ch < c.ChannelCount; ch++)
        {
            string name = ch < names.Count && !string.IsNullOrWhiteSpace(names[ch]) ? names[ch].Replace(' ', '_') : $"D{ch}";
            w.WriteLine($"$var wire 1 {Id(ch)} {name} $end");
        }
        w.WriteLine("$upscope $end");
        w.WriteLine("$enddefinitions $end");

        ushort prev = 0;
        for (int i = 0; i < c.Length; i++)
        {
            ushort v = c.Samples[i];
            ushort diff = (ushort)(i == 0 ? 0xFFFF : v ^ prev);
            if (diff == 0) continue;
            var sb = new StringBuilder();
            sb.Append('#').Append(((long)Math.Round(i * perSample)).ToString(CultureInfo.InvariantCulture));
            for (int ch = 0; ch < c.ChannelCount; ch++)
                if (((diff >> ch) & 1) != 0) sb.Append('\n').Append((v >> ch) & 1).Append(Id(ch));
            w.WriteLine(sb.ToString());
            prev = v;
        }
        w.WriteLine("#" + ((long)Math.Round(c.Length * perSample)).ToString(CultureInfo.InvariantCulture));
    }

    private static char Id(int ch) => (char)('!' + ch);
}
