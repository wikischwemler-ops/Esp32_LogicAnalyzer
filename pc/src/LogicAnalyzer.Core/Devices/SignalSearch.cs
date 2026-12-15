using static LogicAnalyzer.Core.Loc;
using LogicAnalyzer.Core.Decoders;

namespace LogicAnalyzer.Core.Devices;

/// <summary>
/// Findet Leitungen, auf denen nur ab und zu gesendet wird: erst eine halbe Sekunde auf allen Kanälen lauschen,
/// dann auf die aktiven Leitungen triggern und dort nach einem Protokoll suchen. Ein kurzes Bild ohne Trigger
/// würde solche Pakete nur zufällig treffen.
/// </summary>
public static class SignalSearch
{
    /// <param name="Channel">Leitung, deren fallende Flanke das Paket einleitet (Startbit, I²C-Start, CS).</param>
    /// <param name="SampleRate">Abtastrate, mit der das Protokoll sicher erkannt wurde.</param>
    public sealed record Hit(int Channel, DecoderInstance Decoder, double SampleRate, double ListenSeconds);

    private const double ListenSeconds = 0.5;
    private const int MaxCandidates = 4;

    public static async Task<Hit?> FindAsync(ILogicDevice dev, IReadOnlyCollection<string> decoderIds, IReadOnlySet<int> exclude,
        IProgress<string>? progress, CancellationToken ct)
    {
        var info = dev.Info ?? throw new DeviceException(Tr("Nicht verbunden"));
        bool Can(double hz) => hz <= info.MaxSampleRate && dev.SupportsRate(hz);
        int memory = (int)Math.Min(info.MaxSamples > 0 ? info.MaxSamples : 50_000, 50_000);

        double listen = new[] { 100e3, 50e3, 40e3, 20e3, 10e3 }.FirstOrDefault(r => Can(r) && r * ListenSeconds <= memory);
        if (listen == 0) return null;

        for (int pass = 0; pass < 2; pass++) // die Sendepause kann etwas länger sein als das Fenster
        {
            progress?.Report(Tr("Suche die sendende Leitung …"));
            Capture overview;
            try { overview = await dev.CaptureAsync(new CaptureSettings((int)(listen * ListenSeconds), listen, -1, false, 2), null, ct); }
            catch (NoDataException) { continue; }

            var candidates = Candidates(overview, exclude);
            foreach (int ch in candidates)
            {
                progress?.Report(TrF($"Auf D{ch} wird gesendet – prüfe das Protokoll …"));
                // schnell zuerst: zu grob abgetastet sähe ein schnelles Signal wie ein anderes aus
                foreach (double rate in new[] { 10e6, 1e6, 100e3 }.Where(Can))
                {
                    int count = Math.Min(memory, 20_000);
                    Capture cap;
                    try { cap = await dev.CaptureAsync(new CaptureSettings(count, rate, ch, false, 1, count / 10), null, ct); }
                    catch (NoDataException) { break; } // keine Flanke in 1 s: nächste Leitung
                    if (Identify(cap, ch, decoderIds, exclude) is { } inst) return new Hit(ch, inst, rate, ListenSeconds);
                }
            }
        }
        return null;
    }

    /// <summary>Leitungen mit Paketen: Flanken vorhanden, Ruhepegel nicht dauernd low, kein Dauertakt.</summary>
    public static int[] Candidates(Capture c, IReadOnlySet<int> exclude) =>
        Enumerable.Range(0, c.ChannelCount)
            .Where(ch => !exclude.Contains(ch) && c.Edges(ch).Length >= 2 && !Decoders.Decoder.IsPeriodic(c.Edges(ch)) && HighShare(c, ch) >= 0.3)
            .OrderByDescending(ch => c.Edges(ch).Length)
            .Take(MaxCandidates).ToArray();

    private static double HighShare(Capture c, int ch)
    {
        int high = 0;
        for (int i = 0; i < c.Length; i++) if (c.Bit(ch, i)) high++;
        return high / (double)c.Length;
    }

    private static DecoderInstance? Identify(Capture c, int ch, IReadOnlyCollection<string> ids, IReadOnlySet<int> exclude)
    {
        foreach (var id in ids)
        {
            var inst = DecoderInstance.Auto(DecoderRegistry.Find(id)!);
            inst.Exclude.UnionWith(exclude);
            // UART hat nur eine Leitung: genau die getriggerte prüfen
            if (id == "uart") inst.Exclude.UnionWith(Enumerable.Range(0, c.ChannelCount).Where(x => x != ch));
            inst.Run(c);
            if (inst.Error == null && inst.Result.Count > 0 && inst.Effective.ContainsValue(ch)) return inst;
        }
        return null;
    }
}
