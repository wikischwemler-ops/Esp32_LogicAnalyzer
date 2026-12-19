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
        QueryId(ct);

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
        // Firmware mit Auslesen auf Abruf: lange Aufnahmen im Tief-Modus (PSRAM), in Stücken mit Prüfsumme
        // (nur mit Tief-Modus; ohne ihn bleibt alles wie bisher)
        string? cap = Identity != null ? DeviceCommands.Send(_stream, "cap", TimeSpan.FromMilliseconds(800)) : null;
        if (cap != null && ParseCap(cap, channels) is { Deep: > 0 } c)
            Info = Info with
            {
                // der schnelle Speicher schwankt etwas mit dem freien RAM: knapp darunter bleiben
                MaxSamples = c.Fast > 0 ? Math.Min(Info.MaxSamples > 0 ? Info.MaxSamples : long.MaxValue, c.Fast * 95 / 100) : Info.MaxSamples,
                DeepSamples = c.Deep, DeepMaxRate = c.DeepRate, Readout = true,
            };
        if (cap != null && ParseCap(cap, channels) is { } now) _deepNow = now.DeepNow;
        if (cap != null && ParseHoldoff(cap)) Info = Info with { Holdoff = true };
        // ab Auslesen Stufe 2: Lauflänge und schnellere Leitung beim Auslesen (nur über einen echten COM-Port)
        if (Info.Readout && cap != null && ParseLevel(cap) is { } lv)
        {
            _rle = lv.Level >= 2;
            _fastBaud = lv.Level >= 2 && _owner is SerialPort && lv.BaudMax >= FastBaud ? FastBaud : 0;
        }
        Drain();
        return Info;
    }, ct);

    /// <summary>So lange fragt die App nach der Kennung, bevor sie aufgibt.</summary>
    public TimeSpan IdTimeout { get; init; } = TimeSpan.FromSeconds(4);

    /// <summary>
    /// Kennung abfragen, bis sie kommt: das Öffnen des COM-Ports kann das Board neu starten (DTR/RTS);
    /// dann schweigt es beim Hochfahren oder schickt Startmeldungen, die keine Kennung sind.
    /// </summary>
    private string QueryId(CancellationToken ct)
    {
        var end = DateTime.UtcNow + IdTimeout;
        string last = "";
        do
        {
            for (int i = 0; i < 5; i++) Write([SumpProtocol.Reset]);
            Drain();
            Write([SumpProtocol.Query]);
            try
            {
                last = Encoding.ASCII.GetString(ReadExact(4, TimeSpan.FromMilliseconds(400), ct));
                if (last is "1ALS" or "1SLO") return last;
            }
            catch (IncompleteException) { }
            catch (NoDataException) { }
        } while (DateTime.UtcNow < end);
        if (last == "") throw new NoDataException(Tr("Keine Antwort vom Gerät (Zeitüberschreitung)"));
        throw new DeviceException(TrF($"Unbekannte Antwort auf Kennung: „{last}“"));
    }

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

    /// <summary>Antwort auf „cap“: schneller Speicher, Tief-Modus (Samples, höchste Rate) für diese Kanalzahl.</summary>
    /// <returns>Fast: schneller Speicher; Deep: größte Aufnahme im Tief-Modus (mit dem größten Ring, den die Firmware
    /// anlegen kann); DeepNow: mit dem Ring, der gerade angelegt ist.</returns>
    public static (long Fast, long Deep, double DeepRate, long DeepNow)? ParseCap(string json, int channels)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (!r.TryGetProperty("readout", out var ro) || ro.GetInt32() < 1) return null;
            string k = channels > 8 ? "16" : "8";
            long Get(string name) => r.TryGetProperty(name, out var v) ? v.GetInt64() : 0;
            bool deep = Get("deep") == 1;
            long now = deep ? Get("deep" + k) : 0;
            return (Get("fast" + k), deep ? Math.Max(now, Get("deepmax" + k)) : 0, deep ? Get("rate" + k) : 0, now);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>Kann das Gerät Hold-off („hoff“ in der Antwort auf „cap“)?</summary>
    public static bool ParseHoldoff(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("hoff", out var h) && h.GetInt32() == 1;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException) { return false; }
    }

    /// <summary>Hold-off in µs, den das Gerät für diese Aufnahme bekommt (0 = keiner). Nur beim Flanken-Trigger;
    /// die Firmware hält ihn höchstens 10 s.</summary>
    public static int HoldoffUs(CaptureSettings s, DeviceInfo info) =>
        info.Holdoff && s.TriggerChannel >= 0 && s.Text == null && s.HoldoffSeconds > 0
            ? (int)Math.Clamp(Math.Round(s.HoldoffSeconds * 1e6), 1, 10_000_000) : 0;

    /// <summary>Zusätzliche Wartezeit für den Hold-off: die Sperrzeit und dazu eine Wiederholung des Signals.</summary>
    private static int HoldoffWaitMs(int us) => us > 0 ? 2 * (us / 1000) + 1000 : 0;

    /// <summary>Stufe des Auslesens (1 = roh, 2 = Lauflänge und Baudrate umschaltbar) und höchste Baudrate.</summary>
    public static (int Level, int BaudMax)? ParseLevel(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            int level = r.TryGetProperty("readout", out var ro) ? ro.GetInt32() : 0;
            int baud = r.TryGetProperty("baudmax", out var b) ? b.GetInt32() : 0;
            return level > 0 ? (level, baud) : null;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>Bytes je Stück über die Leitung beim Auslesen: ~0,4 s bei 921600 Baud, ein Stopp wirkt also schnell.</summary>
    public const int ChunkBytes = 32 * 1024;
    /// <summary>Baudrate fürs Auslesen. Gemessen am CH343 des ESP32-S3-Boards: 2 Mbaud fehlerfrei (190 KB/s),
    /// 3 Mbaud verstümmelt längere Daten.</summary>
    public const int FastBaud = 2_000_000;
    private bool _rle;
    /// <summary>So viele Samples passen in den PSRAM-Ring, der gerade angelegt ist.</summary>
    private long _deepNow;
    /// <summary>Byte je Block im PSRAM-Ring der Firmware (DMA_FRAME) und Reserve-Blöcke (DEEP_SPARE).</summary>
    private const int RingBlock = 3968, RingSpare = 4;

    /// <summary>
    /// Passt die Aufnahme nicht in den schnellen Speicher und nicht in den Ring, der gerade angelegt ist, den Ring
    /// vergrößern (1–5 MB; Firmware ab „deepmax“ in „cap“). Die gehaltene Aufnahme gilt danach nicht mehr.
    /// </summary>
    /// <summary>So groß (1–5 MB) muss der PSRAM-Ring für <paramref name="count"/> Samples sein.</summary>
    public static int RingMegabytes(long count, int channels)
    {
        int bps = channels > 8 ? 2 : 1;
        long blocks = (count * bps + RingBlock - 1) / RingBlock + RingSpare;
        return (int)Math.Clamp((blocks * RingBlock + (1 << 20) - 1) >> 20, 1, 5);
    }

    private void EnsureRing(int count, DeviceInfo info, CancellationToken ct)
    {
        if (count <= info.MaxSamples || count <= _deepNow || count > info.DeepSamples) return;
        int mb = RingMegabytes(count, info.Channels);
        var r = ExtLine($"ring {mb}", TimeSpan.FromSeconds(3), ct);
        string k = info.Channels > 8 ? "deep16" : "deep8";
        if (r.TryGetProperty(k, out var v)) _deepNow = v.GetInt64();
        if (count > _deepNow) throw new DeviceException(Tr("Das Gerät kann den Speicher für diese Aufnahme gerade nicht anlegen"));
    }
    private int _fastBaud;
    /// <summary>Auf welcher Baudrate gerade gelesen wird (für die Zeitgrenzen).</summary>
    private int _baudNow = DefaultBaud;

    private Capture CaptureCore(CaptureSettings s, DeviceInfo info, IProgress<string>? progress, CancellationToken ct)
    {
        if (info.Readout) return CaptureHeld(s, info, progress, ct);
        int count = SumpProtocol.AlignCount(s.SampleCount);
        if (!info.PreTrigger) s = s with { PreTriggerSamples = 0 }; // ältere Firmware: Trigger immer am Anfang
        int hoff = HoldoffUs(s, info);
        if (hoff > 0 && s.PreTriggerSamples < 4) s = s with { PreTriggerSamples = 4 }; // Hold-off geht nur mit Vorlauf
        foreach (var cmd in SumpProtocol.CaptureCommands(s with { SampleCount = count }, info.Channels, info.TextTrigger))
        {
            if (hoff > 0 && cmd is [SumpProtocol.Arm]) ExtLine($"hoff {hoff}", TimeSpan.FromSeconds(1), ct);
            Write(cmd);
        }
        progress?.Report(s.TriggerChannel >= 0 ? Tr("Warte auf Trigger …") : Tr("Nehme auf …"));

        int bps = info.Channels > 8 ? 2 : 1;
        // Wartezeit auf den Trigger + Übertragung (10 Bit je Byte)
        var budget = TimeSpan.FromSeconds(s.TimeoutSeconds + 0.5 + count * bps * 10.0 / DefaultBaud * 2 + HoldoffWaitMs(hoff) / 1000.0);
        var raw = ReadExact(count * bps, budget, ct, n => progress?.Report(TrF($"Empfange {n * 100L / (count * bps)} %")));
        var samples = SumpProtocol.UnpackReversed(raw, info.Channels, count);
        double rate = SumpProtocol.RateFromDivider(SumpProtocol.Divider(s.SampleRate));
        int pre = s.TriggerChannel >= 0 && count <= 0x40000 ? SumpProtocol.PreTrigger(count, s.PreTriggerSamples) : 0;
        return new Capture(samples, rate, Math.Min(info.Channels, 16), s.TriggerChannel >= 0 ? pre : -1);
    }

    /// <summary>
    /// Aufnahme mit Kopfzeile („hold“): beliebig lang, Vorlauf auch über 262 k Samples. Liegt sie im Tief-Modus im
    /// PSRAM, holt der PC erst die Übersicht (zum sofortigen Zeigen) und dann die Daten in Stücken mit Prüfsumme;
    /// ein fehlerhaftes Stück wird einzeln neu geholt. Sonst folgen die Daten wie bei SUMP direkt.
    /// </summary>
    private Capture CaptureHeld(CaptureSettings s, DeviceInfo info, IProgress<string>? progress, CancellationToken ct)
    {
        int count = SumpProtocol.AlignCount(s.SampleCount);
        int hoff = HoldoffUs(s, info);
        if (hoff > 0 && s.PreTriggerSamples < 4) s = s with { PreTriggerSamples = 4 }; // Hold-off geht nur mit Vorlauf
        int pre = s.TriggerChannel >= 0 ? SumpProtocol.PreTrigger(count, s.PreTriggerSamples) : 0;
        var cmds = SumpProtocol.CaptureCommands(s with { SampleCount = count }, info.Channels, info.TextTrigger);
        foreach (var cmd in cmds.Take(cmds.Count - 1)) Write(cmd); // alles bis vor „Arm“
        double rate = SumpProtocol.RateFromDivider(SumpProtocol.Divider(s.SampleRate));
        double duration = count / rate;
        // Die Firmware wartet auf den Trigger und auf die ganze Aufnahme
        int waitMs = (int)Math.Min(int.MaxValue / 2, (s.TriggerChannel >= 0 ? s.TimeoutSeconds * 1000.0 : 1000) + duration * 1200 + 300 + HoldoffWaitMs(hoff));
        EnsureRing(count, info, ct);
        var ok = ExtLine($"hold {count} {pre} {waitMs}", TimeSpan.FromSeconds(2), ct);
        if (!ok.TryGetProperty("ok", out var okv) || okv.GetInt32() != 1) throw new DeviceException(Tr("Das Gerät nimmt die Aufnahme nicht an"));
        if (hoff > 0) ExtLine($"hoff {hoff}", TimeSpan.FromSeconds(1), ct); // gilt nur für diese Aufnahme
        Write([SumpProtocol.Arm]);
        progress?.Report(s.TriggerChannel >= 0 ? Tr("Warte auf Trigger …") : Tr("Nehme auf …"));
        // Text-Trigger: die Firmware wartet ohne Grenze, der PC bricht ab
        var budget = s.Text != null && pre > 0 ? TimeSpan.FromDays(1) : TimeSpan.FromMilliseconds(waitMs + 3000);
        var head = ReadLine(budget, ct);
        if (head.GetProperty("done").GetInt32() != 1)
            throw head.TryGetProperty("err", out _)
                // nicht gestartet (z. B. gerade zu wenig freier Speicher): neu verbinden holt die aktuellen Grenzen
                ? new DeviceException(Tr("Das Gerät kann diese Aufnahme gerade nicht starten"))
                : new NoDataException(Tr("Kein Trigger (Zeitüberschreitung)"));
        int n = head.GetProperty("n").GetInt32();
        double realRate = head.TryGetProperty("rate", out var rv) && rv.GetDouble() > 0 ? rv.GetDouble() : rate;
        long trig = s.TriggerChannel >= 0 ? head.GetProperty("pre").GetInt32() : -1;
        int bps = info.Channels > 8 ? 2 : 1;
        int ch = Math.Min(info.Channels, 16);
        if (head.GetProperty("held").GetInt32() != 1)
        {
            // schneller Speicher: Daten folgen wie bei SUMP (das letzte Sample zuerst)
            var raw = ReadExact(count * bps, TimeSpan.FromSeconds(1 + count * bps * 10.0 / DefaultBaud * 2), ct,
                g => progress?.Report(TrF($"Empfange {g * 100L / (count * bps)} %")));
            return new Capture(SumpProtocol.UnpackReversed(raw, info.Channels, count), realRate, ch, trig);
        }
        uint id = head.GetProperty("id").GetUInt32();
        if (s.Preview != null)
        {
            int cols = Math.Min(4096, n / 2);
            var ov = ExtLine($"ovw {id} 0 {n} {cols}", TimeSpan.FromSeconds(3), ct);
            var data = ReadChecked(ov, ct);
            if (data != null) s.Preview(SumpProtocol.OverviewCapture(data, cols, info.Channels, n, realRate, trig));
        }
        var all = new byte[(long)n * bps];
        // Stückgröße folgt der Verdichtung: je Stück etwa ChunkBytes über die Leitung (höchstens 1 MB Samples)
        int wireChunk = ChunkBytes * Math.Max(1, _fastBaud / DefaultBaud);
        int per = Math.Max(1024, wireChunk / bps);
        bool fast = false;
        var todo = new LoadOrder(n);
        ViewWindow? served = null;
        long loaded = 0;
        try
        {
            ct.ThrowIfCancellationRequested();
            fast = n * bps > 4 * wireChunk && SwitchBaud(true); // lohnt sich erst bei größeren Mengen
            while (todo.Any)
            {
                // Was gerade zu sehen ist, kommt vor allem anderen: erst fein für das Bild, dann die Stücke von dort aus
                var win = s.Preview != null ? s.Window?.Invoke() : null;
                if (win != null && win != served && s.Detail != null && s.Preview != null) // nur solange eine Übersicht steht
                {
                    served = win;
                    ServeWindow(id, win, n, info.Channels, realRate, s.Detail, ct);
                }
                var (from, cnt) = todo.Next(per, win == null ? null : (long)(win.From * n));
                byte[]? part = null;
                int wire = cnt * bps;
                for (int attempt = 0; part == null; attempt++)
                {
                    if (attempt == 3) throw new IncompleteException(Tr("Übertragung gestört: ein Stück kam dreimal falsch an"));
                    if (attempt > 0)
                    {
                        DrainUntilQuiet(TimeSpan.FromMilliseconds(60), TimeSpan.FromSeconds(2), force: true);
                        if (fast) { SwitchBaud(false); fast = false; } // gestört: lieber langsam und sicher weiter
                    }
                    try { (part, wire) = ReadSamples(ExtLine($"raw {id} {from} {cnt}{(_rle ? " 1" : "")}", TimeSpan.FromSeconds(3), ct), cnt * bps, bps, ct); }
                    catch (DeviceException) { } // Stück oder Kopfzeile verloren: einzeln neu holen
                    if (part == null && attempt == 0 && !HeldStillThere(id, ct)) throw new IncompleteException(Tr("Die Aufnahme ist im Gerät nicht mehr da"));
                }
                part.CopyTo(all, (long)from * bps);
                todo.Done(from, cnt);
                loaded += cnt;
                progress?.Report(TrF($"Empfange {loaded * 100 / n} %"));
                // nächstes Stück so groß, dass wieder etwa wireChunk Bytes über die Leitung gehen
                double ratio = Math.Max(1e-3, wire / (double)(cnt * bps));
                per = (int)Math.Clamp(wireChunk / ratio / bps, 1024, 1024 * 1024 / bps);
            }
        }
        finally
        {
            if (fast) SwitchBaud(false);
        }
        return new Capture(SamplePacking.Unpack(all, info.Channels, n), realRate, ch, trig);
    }

    /// <summary>
    /// Sichtbaren Teil fein holen: kleine Bereiche roh, größere als Übersicht mit so vielen Spalten, wie das Bild
    /// braucht (sieht gleich aus, jeder Puls bleibt sichtbar, kostet höchstens 16 KB). Ein Fehler hier stört das
    /// Laden nicht: dann bleibt eben die grobe Übersicht stehen, bis alles da ist.
    /// </summary>
    private void ServeWindow(uint id, ViewWindow w, int n, int channels, double rate, Action<Capture, double, double> detail, CancellationToken ct)
    {
        long a = Math.Clamp((long)Math.Floor(w.From * n), 0, n - 1), b = Math.Clamp((long)Math.Ceiling(w.To * n), a + 1, n);
        int count = (int)(b - a), cols = Math.Clamp(w.Columns, 16, 8192);
        int bps = channels > 8 ? 2 : 1, ch = Math.Min(channels, 16);
        try
        {
            Capture? seg = null;
            if (count <= cols)
            {
                var (data, _) = ReadSamples(ExtLine($"raw {id} {a} {count}", TimeSpan.FromSeconds(3), ct), count * bps, bps, ct);
                if (data != null) seg = new Capture(SamplePacking.Unpack(data, channels, count), rate, ch);
            }
            else
            {
                var data = ReadChecked(ExtLine($"ovw {id} {a} {count} {cols}", TimeSpan.FromSeconds(3), ct), ct);
                if (data != null) seg = SumpProtocol.OverviewCapture(data, cols, channels, count, rate, -1);
            }
            if (seg != null) detail(seg, a / (double)n, b / (double)n);
            else DrainUntilQuiet(TimeSpan.FromMilliseconds(60), TimeSpan.FromSeconds(2), force: true);
        }
        catch (DeviceException) { DrainUntilQuiet(TimeSpan.FromMilliseconds(60), TimeSpan.FromSeconds(2), force: true); }
    }

    /// <summary>
    /// Schnelle Leitung ein (Handschlag: das Gerät gilt erst, wenn „ok“ auf der neuen Baudrate ankommt) bzw. aus.
    /// Geht es nicht, bleibt alles bei 921600 Baud und es wird in dieser Verbindung nicht wieder versucht.
    /// Ohne Abbruch-Token: die Umschaltung dauert höchstens 1–2 s und darf nie halb stehen bleiben (sonst sprächen
    /// PC und Gerät verschiedene Baudraten).
    /// </summary>
    private bool SwitchBaud(bool on)
    {
        var ct = CancellationToken.None;
        if (_owner is not SerialPort sp || on && _fastBaud <= 0) return false;
        try
        {
            if (on)
            {
                var ok = ExtLine($"baud {_fastBaud}", TimeSpan.FromSeconds(1), ct);
                if (!ok.TryGetProperty("ok", out var o) || o.GetInt32() != 1) { _fastBaud = 0; return false; }
                sp.BaudRate = _fastBaud; _baudNow = _fastBaud;
                Thread.Sleep(20);
                sp.DiscardInBuffer();
                var ack = ExtLine("ok", TimeSpan.FromMilliseconds(800), ct);
                if (ack.TryGetProperty("ok", out var a) && a.GetInt32() == 1) return true;
                throw new DeviceException("baud");
            }
            ExtLine("baud 0", TimeSpan.FromMilliseconds(500), ct);
            sp.BaudRate = DefaultBaud; _baudNow = DefaultBaud;
            return true;
        }
        catch (Exception e) when (e is DeviceException or IOException or TimeoutException or InvalidOperationException or KeyNotFoundException)
        {
            // Gerät und PC wieder auf die Grundeinstellung: Bytes auf der falschen Baudrate verwirft das Gerät
            // und schaltet zurück, der Reset danach kommt sauber an
            try
            {
                sp.BaudRate = DefaultBaud; _baudNow = DefaultBaud;
                Thread.Sleep(600); // das Gerät wartet höchstens 0,5 s auf den Handschlag
                Write([SumpProtocol.Reset]);
                Thread.Sleep(60);
                Write([SumpProtocol.Reset]);
                DrainUntilQuiet(TimeSpan.FromMilliseconds(80), TimeSpan.FromSeconds(1), force: true);
            }
            catch (Exception e2) when (e2 is IOException or TimeoutException or InvalidOperationException) { }
            if (on) _fastBaud = 0;
            return false;
        }
    }

    /// <summary>Samples eines Stücks: roh oder als Lauflänge („rle“:1). Prüft die CRC-32 der Samples.
    /// Rückgabe: Samples (null bei Fehler) und Bytes über die Leitung.</summary>
    private (byte[]? Data, int Wire) ReadSamples(System.Text.Json.JsonElement head, int bytes, int bps, CancellationToken ct)
    {
        if (!head.TryGetProperty("len", out var lenv) || !head.TryGetProperty("crc", out var crcv)) return (null, bytes);
        int len = lenv.GetInt32();
        var data = ReadExact(len, TimeSpan.FromSeconds(2 + len * 10.0 / _baudNow * 2), ct);
        bool rle = head.TryGetProperty("rle", out var r) && r.GetInt32() == 1;
        var samples = rle ? SumpProtocol.RunLengthDecode(data, bytes, bps) : data;
        return (samples != null && samples.Length == bytes && SumpProtocol.Crc32(samples) == crcv.GetUInt32() ? samples : null, len);
    }

    private bool HeldStillThere(uint id, CancellationToken ct)
    {
        try { return ExtLine("cap", TimeSpan.FromSeconds(2), ct).TryGetProperty("held", out var h) && h.GetUInt32() == id; }
        catch (DeviceException) { return false; }
    }

    /// <summary>Binärdaten nach einer Kopfzeile mit „len“ und „crc“; null bei falscher Prüfsumme oder Fehlermeldung.</summary>
    private byte[]? ReadChecked(System.Text.Json.JsonElement head, CancellationToken ct)
    {
        if (!head.TryGetProperty("len", out var lenv) || !head.TryGetProperty("crc", out var crcv)) return null;
        int len = lenv.GetInt32();
        var data = ReadExact(len, TimeSpan.FromSeconds(2 + len * 10.0 / DefaultBaud * 2), ct);
        return SumpProtocol.Crc32(data) == crcv.GetUInt32() ? data : null;
    }

    /// <summary>Erweiterte Befehlszeile schicken und die Antwortzeile lesen (danach können Binärdaten folgen).</summary>
    private System.Text.Json.JsonElement ExtLine(string line, TimeSpan timeout, CancellationToken ct)
    {
        Write([DeviceCommands.ExtLine, .. Encoding.ASCII.GetBytes(line), (byte)'\n']);
        return ReadLine(timeout, ct);
    }

    /// <summary>Liest bis zur nächsten Zeile „LA:{…}“ (andere Zeilen, z. B. Startmeldungen, werden überlesen).</summary>
    private System.Text.Json.JsonElement ReadLine(TimeSpan timeout, CancellationToken ct)
    {
        var end = DateTime.UtcNow + timeout;
        var line = new List<byte>();
        while (true)
        {
            byte b = ReadExact(1, end - DateTime.UtcNow, ct)[0];
            if (b != '\n')
            {
                if (line.Count < 1024) line.Add(b);
                continue;
            }
            string text = Encoding.ASCII.GetString(line.ToArray());
            line.Clear();
            int i = text.IndexOf("LA:", StringComparison.Ordinal);
            if (i < 0) continue;
            try { return System.Text.Json.JsonDocument.Parse(text[(i + 3)..]).RootElement.Clone(); }
            catch (System.Text.Json.JsonException) { throw new IncompleteException(TrF($"Gestörte Antwort: {text}")); }
        }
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
