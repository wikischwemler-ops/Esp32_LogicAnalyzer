namespace LogicAnalyzer.Core.Devices;

/// <summary>Einstellungen einer Aufnahme.</summary>
/// <param name="TriggerChannel">Kanal 0–15 oder -1 für sofortigen Start.</param>
public sealed record CaptureSettings(
    int SampleCount,
    double SampleRate,
    int TriggerChannel = -1,
    bool TriggerRising = true,
    int TimeoutSeconds = 20,
    int PreTriggerSamples = 0, // Vorlauf: so viele Samples vor dem Trigger (Gerät muss es können)
    TextTrigger? Text = null, // Trigger auf Zeichenfolge statt Flanke (Gerät muss es können)
    int TimeoutMs = 0, // > 0: so lange auf den Trigger warten statt TimeoutSeconds (WLAN ab Firmware 0.3)
    bool TriggerBoth = false, // beide Flanken (Firmware ab 0.3), sonst gilt TriggerRising
    double HoldoffSeconds = 0) // Hold-off wie am Oszilloskop: nach einer Flanke so lange nicht auslösen (Gerät muss es können)
{
    /// <summary>Lange Aufnahmen: erst eine grobe Übersicht zum sofortigen Zeigen, die volle Aufnahme folgt (nicht aus dem UI-Thread).</summary>
    public Action<Capture>? Preview { get; init; }

    /// <summary>
    /// Welcher Teil der Aufnahme gerade zu sehen ist, solange die Übersicht steht (null = die Übersicht reicht).
    /// Wird aus dem Gerätefaden gefragt; das Gerät holt diesen Teil fein aufgelöst vor allem anderen.
    /// </summary>
    public Func<ViewWindow?>? Window { get; init; }

    /// <summary>Fein aufgelöster Ausschnitt für <see cref="Window"/>: Aufnahme des Ausschnitts und seine Lage als
    /// Anteil 0..1 der ganzen Aufnahme (nicht aus dem UI-Thread).</summary>
    public Action<Capture, double, double>? Detail { get; init; }
}

/// <summary>Sichtbarer Teil einer Aufnahme als Anteil 0..1 (von, bis) und wie viele Spalten er fein braucht.</summary>
public sealed record ViewWindow(double From, double To, int Columns);

/// <summary>Was das Gerät über sich meldet.</summary>
/// <param name="MaxSamples">größte Aufnahme im schnellen Speicher (alle Abtastraten).</param>
/// <param name="DeepSamples">größte Aufnahme im Tief-Modus (PSRAM), 0 = keiner.</param>
/// <param name="DeepMaxRate">höchste Abtastrate im Tief-Modus.</param>
/// <param name="Readout">Gerät hält Aufnahmen zum Auslesen in Stücken (Firmware mit „cap“): auch länger als 1 s.</param>
/// <param name="Holdoff">Gerät kann Hold-off (Sperrzeit nach einer Flanke, Befehl „hoff“).</param>
public sealed record DeviceInfo(string Name, int Channels, double MaxSampleRate, long MaxSamples, bool PreTrigger = false, bool TextTrigger = false,
    long DeepSamples = 0, double DeepMaxRate = 0, bool Readout = false, bool Holdoff = false)
{
    /// <summary>Geht eine Aufnahme mit so vielen Samples bei dieser Rate (schnell oder im Tief-Modus)?</summary>
    public bool Allows(double rate, long count) =>
        MaxSamples <= 0 || count <= MaxSamples || count <= DeepSamples && rate <= DeepMaxRate;

    /// <summary>Größte mögliche Aufnahme.</summary>
    public long Largest => Math.Max(MaxSamples, DeepSamples);
}

public interface ILogicDevice : IAsyncDisposable
{
    string DisplayName { get; }
    DeviceInfo? Info { get; }
    Task<DeviceInfo> ConnectAsync(CancellationToken ct);
    Task<Capture> CaptureAsync(CaptureSettings settings, IProgress<string>? progress, CancellationToken ct);
    /// <summary>Kann das Gerät diese Abtastrate genau einstellen?</summary>
    bool SupportsRate(double hz) => true;
}

public class DeviceException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Das Gerät hat gar nichts geschickt, z. B. weil der Trigger nicht kam.</summary>
public sealed class NoDataException(string message) : DeviceException(message);

/// <summary>Packt die Rohbytes des ESP32 in Samples aus (vorwärts, wie über WLAN gesendet).</summary>
public static class SamplePacking
{
    /// <param name="channels">4, 8 oder 16.</param>
    public static ushort[] Unpack(ReadOnlySpan<byte> data, int channels, int sampleCount)
    {
        var result = new ushort[sampleCount];
        switch (channels)
        {
            case 16:
                for (int i = 0; i < sampleCount && 2 * i + 1 < data.Length; i++)
                    result[i] = (ushort)(data[2 * i] | (data[2 * i + 1] << 8));
                break;
            case 4:
                // zwei Samples je Byte, unteres Halbbyte zuerst
                for (int i = 0; i < sampleCount && i / 2 < data.Length; i++)
                    result[i] = (ushort)((i & 1) == 0 ? data[i / 2] & 0x0F : (data[i / 2] >> 4) & 0x0F);
                break;
            default:
                for (int i = 0; i < sampleCount && i < data.Length; i++)
                    result[i] = data[i];
                break;
        }
        return result;
    }
}
