using static LogicAnalyzer.Core.Loc;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace LogicAnalyzer.Core.Devices;

/// <summary>Eine Nachricht vom ESP32 über Websocket: Text oder Binärdaten.</summary>
public sealed record WsMessage(string? Text, byte[]? Binary);

/// <summary>Protokoll der Weboberfläche der ESP32-Firmware (Adresse /la/ws).</summary>
public static class WsProtocol
{
    public const string EndConfig = "endcfg";
    public const string ClearDiv = "clrdiv";

    public static string Set(string rowId, long value) =>
        JsonSerializer.Serialize(new { rowID = rowId, rowVal = value.ToString() });

    /// <summary>Feld aus einer JSON-Nachricht, sonst null.</summary>
    public static (string? Hdr, string? Row, string? Val, string? Max, string? Min) Parse(string text)
    {
        if (!text.StartsWith('{')) return (null, null, null, null, null);
        try
        {
            using var doc = JsonDocument.Parse(text);
            string? Get(string n) => doc.RootElement.TryGetProperty(n, out var p) ? p.GetString() : null;
            return (Get("hdrID"), Get("rowID"), Get("rowVal"), Get("rowMax"), Get("rowMin"));
        }
        catch (JsonException) { return (null, null, null, null, null); }
    }

    /// <summary>Nachrichten für eine Aufnahme (ohne Pinbelegung, die bleibt wie in der Firmware).</summary>
    public static List<string> CaptureMessages(CaptureSettings s, int channels, int triggerGpio, bool preTrigger = false)
    {
        var list = new List<string>
        {
            Set("chn00", channels),
            Set("ram00", 0),
            Set("smp00", s.SampleCount),
            Set("clk00", (long)s.SampleRate),
            Set("trg00", triggerGpio),
            Set("edg00", s.TriggerBoth ? 3 : s.TriggerRising ? 1 : 2), // 3 = beide Flanken (GPIO_INTR_ANYEDGE)
            Set("tmo00", s.TimeoutSeconds),
        };
        if (preTrigger)
        {
            // Firmware 0.3: Vorlauf und Wartezeit in ms
            list.Add(Set("pre00", PreTrigger(s, triggerGpio)));
            if (s.TimeoutMs > 0) list.Add(Set("tmm00", s.TimeoutMs));
        }
        list.Add(EndConfig);
        return list;
    }

    /// <summary>
    /// Zeile „dep00“ der Firmware (Tief-Modus): Samples mit dem Ring, der gerade angelegt ist, mit dem größten Ring
    /// und höchste Abtastrate, je für 8 Kanäle. null, wenn es nicht diese Zeile ist.
    /// </summary>
    public static (long Now, long Max, double Rate)? ParseDeep(string text)
    {
        var (_, row, val, max, min) = Parse(text);
        if (row != "dep00") return null;
        static long L(string? s) => long.TryParse(s, out var v) ? v : 0;
        return (L(val), L(max), L(min));
    }

    /// <summary>Vorlauf, wie ihn die Firmware nimmt: nur mit Trigger, nach dem Trigger bleiben mindestens 4 Samples.</summary>
    public static int PreTrigger(CaptureSettings s, int triggerGpio) =>
        triggerGpio >= 0 ? Math.Clamp(s.PreTriggerSamples, 0, Math.Max(0, s.SampleCount - 4)) : 0;
}

/// <summary>ESP32 über WLAN (Websocket der Firmware).</summary>
public sealed class WsDevice : ILogicDevice
{
    private readonly Uri _uri;
    private ClientWebSocket? _ws;
    private readonly Channel<WsMessage> _inbox = Channel.CreateUnbounded<WsMessage>();
    private CancellationTokenSource? _loopCts;
    private readonly Dictionary<int, int> _channelGpio = new();
    private bool _preTrigger; // Firmware meldet die Zeile „pre00“ (ab 0.3)
    private readonly Dictionary<string, string> _sent = []; // zuletzt geschickte Einstellungen: nur Änderungen schicken
    private long _deepNow; // so viele Samples (8 Kanäle) passen in den PSRAM-Ring, der gerade angelegt ist

    public WsDevice(string host)
    {
        host = host.Trim();
        if (!host.Contains("://")) host = "ws://" + host;
        var b = new UriBuilder(host) { Scheme = "ws" };
        if (b.Path is "" or "/") b.Path = "/la/ws";
        _uri = b.Uri;
        DisplayName = "Wi-Fi " + _uri.Host;
    }

    public string DisplayName { get; }
    public DeviceInfo? Info { get; private set; }

    public async Task<DeviceInfo> ConnectAsync(CancellationToken ct)
    {
        _ws = new ClientWebSocket();
        using (var t = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            t.CancelAfter(TimeSpan.FromSeconds(5));
            try { await _ws.ConnectAsync(_uri, t.Token); }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            { throw new DeviceException(TrF($"Keine Verbindung zu {_uri}: {e.Message}"), e); }
        }
        _loopCts = new CancellationTokenSource();
        _ = Task.Run(() => ReceiveLoop(_loopCts.Token));

        _sent.Clear();
        await SendText(WsProtocol.ClearDiv, ct);
        int channels = 8; long maxSamples = 0, deepMax = 0; double maxRate = 0, deepRate = 0;
        // Die Firmware schickt ihre Einstellungen als Folge von JSON-Zeilen
        var quietUntil = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < quietUntil)
        {
            var msg = await Next(TimeSpan.FromMilliseconds(700), ct);
            if (msg == null) { if (maxRate > 0) break; continue; }
            if (msg.Text == null) continue;
            if (WsProtocol.ParseDeep(msg.Text) is { } dp) { (_deepNow, deepMax, deepRate) = dp; continue; }
            var (hdr, row, val, max, _) = WsProtocol.Parse(msg.Text);
            if (hdr == null || row == null) continue;
            if (row == "chn00" && int.TryParse(val, out var c)) channels = c;
            else if (row == "smp00" && long.TryParse(max, out var m)) maxSamples = m;
            else if (row == "clk00" && double.TryParse(max, out var r)) maxRate = r;
            else if (row == "pre00") _preTrigger = true;
            else if (row.StartsWith("pin") && int.TryParse(row[3..], out var ch) && int.TryParse(val, out var g))
                _channelGpio[ch] = g;
        }
        // Tief-Modus (Firmware mit „dep00“, nur 8 Kanäle): lange Aufnahmen kommen als ein Block über das WLAN
        bool deep = channels == 8 && deepMax > maxSamples && deepRate > 0;
        Info = new DeviceInfo(Tr("ESP32 (WLAN)"), channels, maxRate > 0 ? maxRate : 80e6, maxSamples, PreTrigger: _preTrigger,
            DeepSamples: deep ? deepMax : 0, DeepMaxRate: deep ? deepRate : 0);
        return Info;
    }

    public async Task<Capture> CaptureAsync(CaptureSettings s, IProgress<string>? progress, CancellationToken ct)
    {
        var info = Info ?? throw new DeviceException(Tr("Nicht verbunden"));
        while (_inbox.Reader.TryRead(out _)) { }
        await EnsureRing(s.SampleCount, info, ct);
        int gpio = s.TriggerChannel >= 0 && _channelGpio.TryGetValue(s.TriggerChannel, out var g) ? g : -1;
        // Nur geänderte Einstellungen schicken: jede Nachricht kostet im WLAN Zeit. Die Firmware behält die übrigen.
        // „tmo“ und „tmm“ schreiben dieselbe Wartezeit, darum gehen beide zusammen.
        var msgs = WsProtocol.CaptureMessages(s, info.Channels, gpio, _preTrigger);
        bool timeoutChanged = msgs.Any(m => Changed(m, "tmo") || Changed(m, "tmm"));
        foreach (var m in msgs)
        {
            var (_, row, _, _, _) = WsProtocol.Parse(m);
            if (row != null && !Changed(m, row[..3]) && !(timeoutChanged && row[..3] is "tmo" or "tmm")) continue;
            if (row != null) _sent[row] = m;
            await SendText(m, ct);
        }
        progress?.Report(gpio >= 0 ? Tr("Warte auf Trigger …") : Tr("Nehme auf …"));

        int count = s.SampleCount; double rate = s.SampleRate;
        var deadline = DateTime.UtcNow.AddSeconds(s.TimeoutSeconds + 30);
        while (true)
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) throw new DeviceException(Tr("Zeitüberschreitung bei der Aufnahme"));
            var msg = await Next(left, ct) ?? throw new DeviceException(Tr("Zeitüberschreitung bei der Aufnahme"));
            if (msg.Binary != null)
            {
                var samples = SamplePacking.Unpack(msg.Binary, info.Channels, count);
                return new Capture(samples, rate, Math.Min(info.Channels, 16), gpio >= 0 ? WsProtocol.PreTrigger(s with { SampleCount = count }, gpio) : -1);
            }
            var text = msg.Text ?? "";
            var (hdr, row, val, _, _) = WsProtocol.Parse(text);
            if (hdr == null && row == "smp00" && int.TryParse(val, out var n)) count = n;
            else if (hdr == null && row == "clk00" && double.TryParse(val, out var r)) rate = r;
            else if (text.Contains("callback imeout", StringComparison.OrdinalIgnoreCase) || text.Contains("callback timeout", StringComparison.OrdinalIgnoreCase))
                throw new NoDataException(Tr("Kein Trigger in der Wartezeit")); // Firmware: Wartezeit um, neu aufnehmen
            else if (text.Contains(" err", StringComparison.OrdinalIgnoreCase) || text.StartsWith("Error"))
                throw new DeviceException(Tr("Gerät meldet: ") + text);
            else if (!text.StartsWith('{')) progress?.Report(text);
        }
    }

    /// <summary>Passt die Aufnahme nur in einen größeren PSRAM-Ring, ihn anlegen lassen (1–5 MB) und die Antwort abwarten.</summary>
    private async Task EnsureRing(int count, DeviceInfo info, CancellationToken ct)
    {
        if (count <= info.MaxSamples || count <= _deepNow || count > info.DeepSamples) return;
        await SendText(WsProtocol.Set("drg00", SumpDevice.RingMegabytes(count, info.Channels)), ct);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < until)
        {
            var msg = await Next(until - DateTime.UtcNow, ct);
            if (msg?.Text != null && WsProtocol.ParseDeep(msg.Text) is { } dp) { _deepNow = dp.Now; break; }
        }
        if (count > _deepNow) throw new DeviceException(Tr("Das Gerät kann den Speicher für diese Aufnahme gerade nicht anlegen"));
    }

    private bool Changed(string msg, string prefix)
    {
        var (_, row, _, _, _) = WsProtocol.Parse(msg);
        return row != null && row.StartsWith(prefix, StringComparison.Ordinal) && (!_sent.TryGetValue(row, out var old) || old != msg);
    }

    private async Task SendText(string text, CancellationToken ct)
    {
        if (_ws == null) throw new DeviceException(Tr("Nicht verbunden"));
        await _ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ct);
    }

    private async Task<WsMessage?> Next(TimeSpan timeout, CancellationToken ct)
    {
        using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
        t.CancelAfter(timeout);
        try { return await _inbox.Reader.ReadAsync(t.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (ChannelClosedException) { throw new DeviceException(Tr("Verbindung getrennt")); }
    }

    private async Task ReceiveLoop(CancellationToken ct)
    {
        var buf = new byte[64 * 1024];
        var ms = new MemoryStream();
        try
        {
            while (!ct.IsCancellationRequested && _ws!.State == WebSocketState.Open)
            {
                var r = await _ws.ReceiveAsync(buf, ct);
                if (r.MessageType == WebSocketMessageType.Close) break;
                ms.Write(buf, 0, r.Count);
                if (!r.EndOfMessage) continue;
                var data = ms.ToArray();
                ms.SetLength(0);
                await _inbox.Writer.WriteAsync(r.MessageType == WebSocketMessageType.Binary
                    ? new WsMessage(null, data)
                    : new WsMessage(Encoding.UTF8.GetString(data), null), ct);
            }
        }
        catch { /* Verbindung beendet */ }
        _inbox.Writer.TryComplete();
    }

    public async ValueTask DisposeAsync()
    {
        _loopCts?.Cancel();
        if (_ws is { State: WebSocketState.Open })
        {
            try { await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
        }
        _ws?.Dispose();
    }
}
