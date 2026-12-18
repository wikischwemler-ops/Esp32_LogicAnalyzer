using static LogicAnalyzer.Core.Loc;
using System.IO.Ports;
using System.Text;

namespace LogicAnalyzer.Core.Devices;

/// <summary>ESP32 über COM-Port (SUMP, 921600 Baud).</summary>
public sealed class SumpDevice : ILogicDevice
{
    public const int DefaultBaud = 921600;

    private readonly Stream _stream;
    private readonly IDisposable? _owner;

    public SumpDevice(Stream stream, string displayName, IDisposable? owner = null)
    {
        _stream = stream;
        _owner = owner;
        DisplayName = displayName;
    }

    public static SumpDevice OpenSerial(string portName, int baud = DefaultBaud)
    {
        var port = new SerialPort(portName, baud, Parity.None, 8, StopBits.One)
        {
            ReadTimeout = 50, // kurz: Stopp und das Warten auf Ruhe sollen schnell wirken
            WriteTimeout = 2000,
            ReadBufferSize = 1 << 20,
            DtrEnable = false,
            RtsEnable = false,
        };
        try { port.Open(); }
        catch (Exception e) { port.Dispose(); throw new DeviceException(TrF($"{portName} lässt sich nicht öffnen: {e.Message}"), e); }
        return new SumpDevice(port.BaseStream, portName, port) { StallTimeout = TimeSpan.FromSeconds(1) };
    }

    /// <summary>
    /// Schickt Reset und Kennungsabfrage an einen COM-Port und prüft, ob ein SUMP-Gerät („1ALS“) antwortet.
    /// Der Port wird nur kurz geöffnet; ist er belegt oder bleibt die Antwort aus, ist das Ergebnis false.
    /// </summary>
    public static bool Probe(string portName, TimeSpan timeout, int baud = DefaultBaud)
    {
        try
        {
            using var port = new SerialPort(portName, baud, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = 100, WriteTimeout = 500, DtrEnable = false, RtsEnable = false,
            };
            port.Open();
            var end = DateTime.UtcNow + timeout;
            var buf = new byte[4];
            // Kennung kommt direkt nach der Abfrage; bei Zeitablauf Abfrage wiederholen
            while (DateTime.UtcNow < end)
            {
                port.DiscardInBuffer();
                port.Write([SumpProtocol.Reset, SumpProtocol.Reset, SumpProtocol.Reset, SumpProtocol.Reset, SumpProtocol.Reset, SumpProtocol.Query], 0, 6);
                var round = DateTime.UtcNow.AddMilliseconds(300);
                int got = 0;
                while (got < 4 && DateTime.UtcNow < round)
                {
                    try { got += port.Read(buf, got, 4 - got); }
                    catch (TimeoutException) { }
                }
                if (got == 4)
                {
                    string ids = Encoding.ASCII.GetString(buf);
                    if (ids is "1ALS" or "1SLO") return true;
                }
            }
            return false;
        }
        catch { return false; }
    }

    public string DisplayName { get; }
    public DeviceInfo? Info { get; private set; }
    /// <summary>Name, Seriennummer und Version (ab Firmware 0.2), sonst null.</summary>
    public DeviceIdentity? Identity { get; private set; }

    /// <summary>SUMP teilt 100 MHz durch eine ganze Zahl.</summary>
    public bool SupportsRate(double hz)
    {
        double n = SumpProtocol.BaseClock / hz;
        return Math.Abs(n - Math.Round(n)) < 1e-6 && (Info == null || hz <= Info.MaxSampleRate);
    }

    public Task<DeviceInfo> ConnectAsync(CancellationToken ct) => Task.Run(() =>
    {
        for (int i = 0; i < 5; i++) Write([SumpProtocol.Reset]);
        Drain();
        Write([SumpProtocol.Query]);
        var id = ReadExact(4, TimeSpan.FromSeconds(2), ct);
        string ids = Encoding.ASCII.GetString(id);
        if (ids != "1ALS" && ids != "1SLO")
            throw new DeviceException(TrF($"Unbekannte Antwort auf Kennung: „{ids}“"));

        Write([SumpProtocol.Metadata]);
        var meta = SumpProtocol.ParseMetadata(ReadMetadata(ct));
        int channels = meta.Probes > 0 ? meta.Probes : 8;
        int bps = channels > 8 ? 2 : 1;
        long maxSamples = meta.SampleMemoryBytes > 0 ? meta.SampleMemoryBytes / bps : 0;
        Info = new DeviceInfo(string.IsNullOrEmpty(meta.Name) ? Tr("SUMP-Gerät") : meta.Name, channels,
            meta.MaxSampleRate > 0 ? meta.MaxSampleRate : SumpProtocol.BaseClock, maxSamples,
            PreTrigger: meta.Firmware.EndsWith("-pre", StringComparison.Ordinal), // Firmware meldet Vorlauf
            TextTrigger: meta.Firmware.Contains("-text", StringComparison.Ordinal));
        _resetAborts = FirmwareVersion(meta.Firmware) >= 0.04;
        // Ab Firmware 0.2: Kennung holen und melden, dass der PC über USB arbeitet (der ESP32 schaltet dann sein WLAN ab)
        Drain();
        var reply = DeviceCommands.Send(_stream, "usb", TimeSpan.FromMilliseconds(800));
        Identity = reply == null ? null : DeviceIdentity.Parse(reply);
        Drain();
        return Info;
    }, ct);

    // Nach einem Abbruch kann der ESP32 noch auf den Trigger warten oder Daten senden: bis dahin nicht neu starten
    private DateTime _quietAfter = DateTime.MinValue;
    private bool _afterCancel;
    private bool _resetAborts; // ab Firmware 0.04 beendet Reset jedes Warten auf den Trigger sofort

    /// <summary>„0.04-text-pre“ → 0.04; unbekannt → 0.</summary>
    public static double FirmwareVersion(string fw)
    {
        int end = 0;
        while (end < fw.Length && (char.IsDigit(fw[end]) || fw[end] == '.')) end++;
        return double.TryParse(fw[..end], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    public Task<Capture> CaptureAsync(CaptureSettings s, IProgress<string>? progress, CancellationToken ct) => Task.Run(() =>
    {
        var info = Info ?? throw new DeviceException(Tr("Nicht verbunden"));
        var wait = _quietAfter - DateTime.UtcNow;
        if (wait > TimeSpan.Zero) Thread.Sleep(wait);
        // nach einem Stopp können noch Daten der abgebrochenen Aufnahme unterwegs sein: auf Ruhe warten
        DrainUntilQuiet(TimeSpan.FromMilliseconds(60), TimeSpan.FromSeconds(5), force: _afterCancel);
        _afterCancel = false;
        try
        {
            for (int attempt = 1; ; attempt++)
            {
                try { return CaptureCore(s, info, progress, ct); }
                catch (IncompleteException) when (attempt < 4)
                {
                    // USB-Seriell-Wandler ohne Flusskontrolle (CH340) verlieren gelegentlich Bytes: gleich noch einmal aufnehmen
                    DrainUntilQuiet(TimeSpan.FromMilliseconds(60), TimeSpan.FromSeconds(5));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Reset beendet das Warten auf die Zeichenfolge, ab Firmware 0.04 auch auf die Flanke: dann kann sofort
            // neu gestartet werden. Ältere Firmware bricht selbst nach 1 s ab (CONFIG_ANALYZER_TIMEOUT).
            try { Write([SumpProtocol.Reset]); } catch (Exception e) when (e is IOException or TimeoutException or InvalidOperationException) { }
            _afterCancel = true;
            _quietAfter = _resetAborts ? DateTime.UtcNow.AddMilliseconds(30)
                                       : DateTime.UtcNow.AddSeconds(Math.Min(s.TimeoutSeconds, 1) + 0.3);
            throw;
        }
    }, ct);

    private Capture CaptureCore(CaptureSettings s, DeviceInfo info, IProgress<string>? progress, CancellationToken ct)
    {
        int count = SumpProtocol.AlignCount(s.SampleCount);
        if (!info.PreTrigger) s = s with { PreTriggerSamples = 0 }; // ältere Firmware: Trigger immer am Anfang
        foreach (var cmd in SumpProtocol.CaptureCommands(s with { SampleCount = count }, info.Channels, info.TextTrigger))
            Write(cmd);
        progress?.Report(s.TriggerChannel >= 0 ? Tr("Warte auf Trigger …") : Tr("Nehme auf …"));

        int bps = info.Channels > 8 ? 2 : 1;
        // Wartezeit auf den Trigger + Übertragung (10 Bit je Byte)
        var budget = TimeSpan.FromSeconds(s.TimeoutSeconds + 0.5 + count * bps * 10.0 / DefaultBaud * 2);
        var raw = ReadExact(count * bps, budget, ct, n => progress?.Report(TrF($"Empfange {n * 100L / (count * bps)} %")));
        var samples = SumpProtocol.UnpackReversed(raw, info.Channels, count);
        double rate = SumpProtocol.RateFromDivider(SumpProtocol.Divider(s.SampleRate));
        int pre = s.TriggerChannel >= 0 && count <= 0x40000 ? SumpProtocol.PreTrigger(count, s.PreTriggerSamples) : 0;
        return new Capture(samples, rate, Math.Min(info.Channels, 16), s.TriggerChannel >= 0 ? pre : -1);
    }

    /// <summary>Liest und verwirft, bis <paramref name="quiet"/> lang nichts mehr kommt (höchstens <paramref name="max"/>).</summary>
    private void DrainUntilQuiet(TimeSpan quiet, TimeSpan max, bool force = false)
    {
        if (!force && _owner is SerialPort sp && sp.IsOpen && sp.BytesToRead == 0) return;
        var buf = new byte[4096];
        var end = DateTime.UtcNow + max;
        var lastData = DateTime.UtcNow;
        while (DateTime.UtcNow < end && DateTime.UtcNow - lastData < quiet)
        {
            int n;
            try { n = _stream.Read(buf, 0, buf.Length); }
            catch (TimeoutException) { n = 0; }
            if (n > 0) lastData = DateTime.UtcNow; else Thread.Sleep(5);
        }
    }

    private void Write(byte[] data)
    {
        _stream.Write(data, 0, data.Length);
        _stream.Flush();
    }

    private void Drain()
    {
        var buf = new byte[256];
        var end = DateTime.UtcNow.AddMilliseconds(150);
        while (DateTime.UtcNow < end)
        {
            try { if (_stream.Read(buf, 0, buf.Length) <= 0) break; }
            catch (TimeoutException) { break; }
        }
    }

    private List<byte> ReadMetadata(CancellationToken ct)
    {
        var list = new List<byte>();
        var end = DateTime.UtcNow.AddSeconds(2);
        var one = new byte[1];
        // Schlüssel lesen, Wert passend zur Schlüsselart, bis Schlüssel 0
        while (true)
        {
            byte key = ReadExact(1, end - DateTime.UtcNow, ct)[0];
            list.Add(key);
            if (key == 0) return list;
            if (key <= 0x1F)
            {
                byte b;
                do { b = ReadExact(1, end - DateTime.UtcNow, ct)[0]; list.Add(b); } while (b != 0);
            }
            else if (key <= 0x3F) list.AddRange(ReadExact(4, end - DateTime.UtcNow, ct));
            else if (key <= 0x5F) list.Add(ReadExact(1, end - DateTime.UtcNow, ct)[0]);
            else return list;
        }
    }

    private sealed class IncompleteException(string message) : DeviceException(message);

    /// <summary>So lange darf mitten in einer Antwort nichts kommen; im WLAN sind kurze Pausen normal.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(3);

    private byte[] ReadExact(int count, TimeSpan timeout, CancellationToken ct, Action<int>? onProgress = null)
    {
        var buf = new byte[count];
        int got = 0, lastReport = 0;
        var lastData = DateTime.UtcNow;
        var end = DateTime.UtcNow + (timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout);
        while (got < count)
        {
            ct.ThrowIfCancellationRequested();
            // die Daten kommen am Stück: reißt der Strom ab, fehlt etwas und es kommt auch nichts mehr
            if (DateTime.UtcNow > end || got > 0 && DateTime.UtcNow - lastData > StallTimeout)
                throw got == 0
                    ? new NoDataException(Tr("Keine Antwort vom Gerät (Zeitüberschreitung)"))
                    : new IncompleteException(TrF($"Übertragung unvollständig: {got} von {count} Byte"));
            int n;
            try { n = _stream.Read(buf, got, count - got); }
            catch (TimeoutException) { continue; }
            if (n <= 0) { Thread.Sleep(5); continue; }
            got += n;
            lastData = DateTime.UtcNow;
            if (onProgress != null && got - lastReport > count / 50) { lastReport = got; onProgress(got); }
        }
        return buf;
    }

    public ValueTask DisposeAsync()
    {
        try { _stream.Dispose(); } catch { /* egal */ }
        _owner?.Dispose();
        return ValueTask.CompletedTask;
    }
}
