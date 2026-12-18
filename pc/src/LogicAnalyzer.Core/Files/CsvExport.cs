using System.Globalization;
using System.Text;
using LogicAnalyzer.Core.Decoders;

namespace LogicAnalyzer.Core.Files;

/// <summary>
/// CSV-Export: Komma als Trenner, Punkt als Dezimalzeichen, Zeit in Sekunden ab dem Trigger (ohne Trigger ab der
/// Mitte der Aufnahme) – so wie die Zeitachse der App zählt, damit die Zeiten zu den Cursorwerten passen.
/// </summary>
public static class CsvExport
{
    /// <summary>
    /// Signale: eine Zeile am Anfang, eine bei jeder Änderung eines Kanals und eine am Ende.
    /// Spalten: time_s, dann je Kanal sein Name (0 oder 1).
    /// </summary>
    public static void WriteSignals(TextWriter w, Capture c, IReadOnlyList<string> names)
    {
        var sb = new StringBuilder("time_s");
        for (int ch = 0; ch < c.ChannelCount; ch++) sb.Append(',').Append(Field(Name(names, ch)));
        w.WriteLine(sb.ToString());
        long t0 = Origin(c);
        void Row(long i, ushort v)
        {
            sb.Clear().Append(Time(i, t0, c.SampleRate));
            for (int ch = 0; ch < c.ChannelCount; ch++) sb.Append(',').Append((v >> ch) & 1);
            w.WriteLine(sb.ToString());
        }
        if (c.Length == 0) return;
        ushort mask = (ushort)((1 << c.ChannelCount) - 1);
        ushort prev = (ushort)(c.Samples[0] & mask);
        Row(0, prev);
        long last = 0;
        for (int i = 1; i < c.Length; i++)
        {
            ushort v = (ushort)(c.Samples[i] & mask);
            if (v == prev) continue;
            Row(i, v);
            prev = v;
            last = i;
        }
        if (last != c.Length - 1) Row(c.Length - 1, prev);
    }

    /// <summary>
    /// Dekodierte Daten aller Dekoder, nach Startzeit sortiert. Spalten: start_s, end_s, decoder, row, text, value
    /// (Zahlenwert, leer wenn keiner), error (1 = Fehler).
    /// </summary>
    public static void WriteAnnotations(TextWriter w, Capture c, IEnumerable<DecoderInstance> decoders)
    {
        w.WriteLine("start_s,end_s,decoder,row,text,value,error");
        long t0 = Origin(c);
        var rows = decoders.Where(d => d.Error == null)
            .SelectMany(d => d.Result.Select(a => (d, a)))
            .OrderBy(x => x.a.Start).ThenBy(x => x.a.Row);
        foreach (var (d, a) in rows)
        {
            string row = a.Row >= 0 && a.Row < d.Decoder.Rows.Length ? d.Decoder.Rows[a.Row] : "";
            w.WriteLine(string.Join(',',
                Time(a.Start, t0, c.SampleRate), Time(a.End, t0, c.SampleRate), Field(d.Decoder.Name), Field(row), Field(a.Text),
                a.Value >= 0 ? a.Value.ToString(CultureInfo.InvariantCulture) : "", a.Kind == AnnotationKind.Error ? "1" : "0"));
        }
    }

    // wie WaveformView.OriginOf
    private static long Origin(Capture c) => c.TriggerIndex >= 0 ? c.TriggerIndex : c.Length / 2;

    private static string Name(IReadOnlyList<string> names, int ch) =>
        ch < names.Count && !string.IsNullOrWhiteSpace(names[ch]) ? names[ch] : $"D{ch}";

    // bis 0,1 ps genau: reicht auch bei 80 MHz (12,5 ns je Sample)
    private static string Time(long i, long t0, double rate) =>
        ((i - t0) / rate).ToString("0.#############", CultureInfo.InvariantCulture);

    /// <summary>Feld nach RFC 4180: in Anführungszeichen, wenn Komma, Anführungszeichen oder Zeilenumbruch darin.</summary>
    private static string Field(string s) =>
        s.IndexOfAny([',', '"', '\n', '\r']) < 0 ? s : "\"" + s.Replace("\"", "\"\"") + "\"";
}
