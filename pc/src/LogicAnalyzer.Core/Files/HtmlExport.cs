using System.Reflection;
using System.Text;
using System.Text.Json;
using LogicAnalyzer.Core.Decoders;

namespace LogicAnalyzer.Core.Files;

/// <summary>
/// Export für den Browser: die Aufnahme als JSON (je Kanal Startpegel und Flanken, dazu die dekodierten Daten)
/// und eine eigenständige HTML-Seite, die diese Daten enthält und anzeigt – Kanäle ein- und ausschalten,
/// scrollen, zoomen, mit zwei Cursorn und am Puls unter der Maus messen. Die Seite öffnet auch andere
/// JSON-Dateien dieses Formats (Datei wählen oder hineinziehen).
/// </summary>
public static class HtmlExport
{
    /// <summary>Kennung im JSON; die Seite lehnt Dateien ohne sie ab.</summary>
    public const string Format = "esp32-logic-analyzer";
    public const int Version = 1;

    /// <summary>
    /// JSON: format, version, title, sampleRate (Hz), length (Samples), trigger (Index, -1 = keiner), origin
    /// (Index der Zeit 0, wie in der App), lang, channels[] {index, name, visible, initial, edges[]} und
    /// decoders[] {name, rows[], rowChannels[], annotations[[start, end, row, kind, text]]}.
    /// Sample-Indizes statt Zeiten: exakt und kurz; Zeit = (Index − origin) / sampleRate.
    /// </summary>
    public static void WriteJson(Stream s, Capture c, IReadOnlyList<string> names, IReadOnlyList<bool> visible,
        IEnumerable<DecoderInstance> decoders, string title, bool english)
    {
        // Standard-Encoder: maskiert <, >, & und Nicht-ASCII – so kann das JSON ungefährdet in einem <script> stehen
        using var w = new Utf8JsonWriter(s, new JsonWriterOptions { Indented = false });
        w.WriteStartObject();
        w.WriteString("format", Format);
        w.WriteNumber("version", Version);
        w.WriteString("title", title);
        w.WriteNumber("sampleRate", c.SampleRate);
        w.WriteNumber("length", c.Length);
        w.WriteNumber("trigger", c.TriggerIndex);
        w.WriteNumber("origin", c.TriggerIndex >= 0 ? c.TriggerIndex : c.Length / 2); // wie CsvExport und die App
        w.WriteString("lang", english ? "en" : "de");
        w.WriteStartArray("channels");
        for (int ch = 0; ch < c.ChannelCount; ch++)
        {
            w.WriteStartObject();
            w.WriteNumber("index", ch);
            w.WriteString("name", ch < names.Count && !string.IsNullOrWhiteSpace(names[ch]) ? names[ch] : $"D{ch}");
            w.WriteBoolean("visible", ch >= visible.Count || visible[ch]);
            w.WriteNumber("initial", c.Length > 0 && c.Bit(ch, 0) ? 1 : 0);
            w.WriteStartArray("edges");
            foreach (int e in c.Edges(ch)) w.WriteNumberValue(e);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("decoders");
        foreach (var d in decoders.Where(d => d.Error == null && d.Result.Count > 0))
        {
            w.WriteStartObject();
            w.WriteString("name", d.Decoder.Name);
            w.WriteStartArray("rows");
            foreach (var r in d.Decoder.Rows) w.WriteStringValue(r);
            w.WriteEndArray();
            w.WriteStartArray("rowChannels"); // Kanal, unter dem die Zeile steht (-1 = unbekannt)
            foreach (var key in d.Decoder.RowChannels) w.WriteNumberValue(d.Effective.TryGetValue(key, out int ch) ? ch : -1);
            w.WriteEndArray();
            w.WriteStartArray("annotations");
            foreach (var a in d.Result.OrderBy(a => a.Start))
            {
                w.WriteStartArray();
                w.WriteNumberValue(a.Start);
                w.WriteNumberValue(a.End);
                w.WriteNumberValue(a.Row);
                w.WriteNumberValue((int)a.Kind);
                w.WriteStringValue(a.Text);
                w.WriteEndArray();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>HTML-Seite mit eingebetteten JSON-Daten (UTF-8 ohne BOM).</summary>
    public static void WriteHtml(Stream s, byte[] json, bool dark)
    {
        string page = Template();
        const string marker = "/*LA_DATA*/null";
        int at = page.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) throw new InvalidOperationException("Vorlage ohne Datenplatz");
        string head = page[..at].Replace("data-theme=\"dark\"", dark ? "data-theme=\"dark\"" : "data-theme=\"light\"");
        var enc = new UTF8Encoding(false);
        s.Write(enc.GetBytes(head));
        s.Write(json);
        s.Write(enc.GetBytes(page[(at + marker.Length)..]));
    }

    /// <summary>Schreibt name.json und name.html nebeneinander; der Pfad darf auf .html oder .json enden.</summary>
    public static (string Html, string Json) Write(string path, Capture c, IReadOnlyList<string> names, IReadOnlyList<bool> visible,
        IEnumerable<DecoderInstance> decoders, bool english, bool dark)
    {
        string full = Path.GetFullPath(path);
        string dir = Path.GetDirectoryName(full)!, stem = Path.GetFileNameWithoutExtension(full);
        Directory.CreateDirectory(dir);
        string html = Path.Combine(dir, stem + ".html"), jsonPath = Path.Combine(dir, stem + ".json");
        var ms = new MemoryStream();
        WriteJson(ms, c, names, visible, decoders, stem, english);
        byte[] json = ms.ToArray();
        File.WriteAllBytes(jsonPath, json);
        using (var f = File.Create(html)) WriteHtml(f, json, dark);
        return (html, jsonPath);
    }

    private static string? _template;

    private static string Template()
    {
        if (_template != null) return _template;
        using var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("LogicAnalyzer.Core.Files.viewer.html")
                       ?? throw new InvalidOperationException("viewer.html fehlt");
        using var r = new StreamReader(st, Encoding.UTF8);
        return _template = r.ReadToEnd();
    }
}
