using static LogicAnalyzer.Core.Loc;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace LogicAnalyzer.Core.Files;

/// <summary>
/// Sitzungsdatei von sigrok/PulseView (.sr): ZIP mit „version“, „metadata“ (INI) und den Rohdaten
/// „logic-1-1“, „logic-1-2“ … (Version 2) bzw. „logic-1“ (Version 1). Je Sample „unitsize“ Bytes, Bit n = probe(n+1).
/// Gelesen werden die ersten 16 Logikkanäle; analoge Kanäle und Trigger kennt das Format hier nicht.
/// </summary>
public static class SigrokFile
{
    public const string Extension = ".sr";

    public static Session Load(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var meta = Ini(Read(zip, "metadata") ?? throw new InvalidDataException(Tr("Keine sigrok-Datei: metadata fehlt")));
        var dev = meta.FirstOrDefault(s => s.Key.StartsWith("device", StringComparison.OrdinalIgnoreCase)).Value
                  ?? throw new InvalidDataException(Tr("Keine sigrok-Datei: Gerät fehlt"));
        string file = dev.GetValueOrDefault("capturefile") ?? throw new InvalidDataException(Tr("Die Datei enthält keine Logikdaten"));
        int probes = int.Parse(dev.GetValueOrDefault("total probes") ?? "0", CultureInfo.InvariantCulture);
        int unit = int.Parse(dev.GetValueOrDefault("unitsize") ?? "1", CultureInfo.InvariantCulture);
        double rate = ParseRate(dev.GetValueOrDefault("samplerate") ?? throw new InvalidDataException(Tr("Abtastrate fehlt")));
        if (probes < 1 || unit < 1 || unit > 8) throw new InvalidDataException(Tr("Die Datei enthält keine Logikdaten"));

        // Rohdaten: Version 2 in Stücken file-1, file-2 …, Version 1 als eine Datei
        var parts = zip.Entries.Where(e => e.FullName.StartsWith(file + "-", StringComparison.Ordinal) && int.TryParse(e.FullName[(file.Length + 1)..], out _))
            .OrderBy(e => int.Parse(e.FullName[(file.Length + 1)..], CultureInfo.InvariantCulture)).ToList();
        if (parts.Count == 0 && zip.GetEntry(file) is { } single) parts.Add(single);
        long bytes = parts.Sum(e => e.Length);
        long count = bytes / unit;
        if (count > int.MaxValue) throw new InvalidDataException(Tr("Die Aufnahme ist zu lang"));
        int channels = Math.Min(16, probes);
        var samples = new ushort[count];
        long i = 0;
        var buf = new byte[unit * 65536];
        int keep = 0; // Rest eines Samples, das über das Ende eines Stücks reicht
        foreach (var part in parts)
        {
            using var s = part.Open();
            int n;
            while ((n = s.Read(buf, keep, buf.Length - keep)) > 0)
            {
                n += keep;
                int whole = n / unit * unit;
                for (int p = 0; p < whole && i < count; p += unit)
                    samples[i++] = unit == 1 ? buf[p] : (ushort)(buf[p] | buf[p + 1] << 8);
                keep = n - whole;
                Array.Copy(buf, whole, buf, 0, keep);
            }
        }
        if (channels < 16) for (long k = 0; k < i; k++) samples[k] &= (ushort)((1 << channels) - 1);

        var names = Enumerable.Range(0, channels).Select(ch => dev.GetValueOrDefault($"probe{ch + 1}") ?? $"D{ch}").ToArray();
        // In sigrok fehlt ein Eintrag probeN, wenn der Kanal ausgeschaltet war
        var visible = Enumerable.Range(0, channels).Select(ch => dev.ContainsKey($"probe{ch + 1}")).ToArray();
        return new Session { Capture = new Capture(samples, rate, channels), ChannelNames = names, ChannelVisible = visible };
    }

    /// <summary>Schreibt Version 2 (lesbar für PulseView): ein Stück je 4 MB, unitsize 1 bis 8 Kanäle, sonst 2.</summary>
    public static void Save(string path, Capture c, IReadOnlyList<string> names, IReadOnlyList<bool> visible)
    {
        int unit = c.ChannelCount <= 8 ? 1 : 2;
        var meta = new StringBuilder();
        meta.Append("[global]\nsigrok version=0.5.2\n\n[device 1]\ncapturefile=logic-1\n");
        meta.Append(CultureInfo.InvariantCulture, $"total probes={c.ChannelCount}\nsamplerate={RateText(c.SampleRate)}\ntotal analog=0\n");
        for (int ch = 0; ch < c.ChannelCount; ch++)
            if (ch >= visible.Count || visible[ch])
                meta.Append(CultureInfo.InvariantCulture, $"probe{ch + 1}={(ch < names.Count && !string.IsNullOrWhiteSpace(names[ch]) ? names[ch] : $"D{ch}")}\n");
        meta.Append(CultureInfo.InvariantCulture, $"unitsize={unit}\n");
        string tmp = path + ".tmp";
        using (var fs = File.Create(tmp))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            Write(zip, "version", "2");
            Write(zip, "metadata", meta.ToString());
            const int chunk = 4 << 20;
            int per = chunk / unit, no = 1;
            for (int start = 0; start < c.Length || no == 1; start += per, no++)
            {
                int len = Math.Min(per, c.Length - start);
                var data = new byte[len * unit];
                for (int k = 0; k < len; k++)
                {
                    ushort v = c.Samples[start + k];
                    data[k * unit] = (byte)v;
                    if (unit == 2) data[k * unit + 1] = (byte)(v >> 8);
                }
                using var e = zip.CreateEntry($"logic-1-{no}", CompressionLevel.Optimal).Open();
                e.Write(data);
                if (c.Length == 0) break;
            }
        }
        File.Move(tmp, path, true);
    }

    /// <summary>„1 MHz“, „500 kHz“, „24MHz“, „200 Hz“ oder eine Zahl in Hz.</summary>
    public static double ParseRate(string text)
    {
        string t = text.Trim();
        double mul = 1;
        foreach (var (suffix, m) in new[] { ("GHz", 1e9), ("MHz", 1e6), ("kHz", 1e3), ("Hz", 1.0) })
            if (t.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) { mul = m; t = t[..^suffix.Length].Trim(); break; }
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v <= 0)
            throw new InvalidDataException(TrF($"Unbekannte Abtastrate „{text}“"));
        return v * mul;
    }

    private static string RateText(double hz) =>
        hz >= 1e9 && hz % 1e9 == 0 ? $"{hz / 1e9:0} GHz" : hz >= 1e6 && hz % 1e6 == 0 ? $"{hz / 1e6:0} MHz"
        : hz >= 1e3 && hz % 1e3 == 0 ? $"{hz / 1e3:0} kHz" : string.Create(CultureInfo.InvariantCulture, $"{hz:0} Hz");

    private static string? Read(ZipArchive zip, string name)
    {
        var e = zip.GetEntry(name);
        if (e == null) return null;
        using var r = new StreamReader(e.Open(), Encoding.UTF8);
        return r.ReadToEnd();
    }

    private static void Write(ZipArchive zip, string name, string text)
    {
        using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        w.Write(text);
    }

    private static Dictionary<string, Dictionary<string, string>> Ini(string text)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? sec = null;
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line[0] == '[' && line[^1] == ']') { result[line[1..^1]] = sec = new(StringComparer.OrdinalIgnoreCase); continue; }
            int eq = line.IndexOf('=');
            if (sec != null && eq > 0) sec[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return result;
    }
}
