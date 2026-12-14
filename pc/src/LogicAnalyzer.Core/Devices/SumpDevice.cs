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
            ReadTimeout = 300,
            WriteTimeout = 2000,
            ReadBufferSize = 1 << 20,
            DtrEnable = false,
            RtsEnable = false,
        };
        try { port.Open(); }
        catch (Exception e) { port.Dispose(); throw new DeviceException($"{portName} lässt sich nicht öffnen: {e.Message}", e); }
        return new SumpDevice(port.BaseStream, portName, port);
    }

    public string DisplayName { get; }
    public DeviceInfo? Info { get; private set; }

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
            throw new DeviceException($"Unbekannte Antwort auf Kennung: „{ids}“");

        Write([SumpProtocol.Metadata]);
        var meta = SumpProtocol.ParseMetadata(ReadMetadata(ct));
        int channels = meta.Probes > 0 ? meta.Probes : 8;
        int bps = channels > 8 ? 2 : 1;
        long maxSamples = meta.SampleMemoryBytes > 0 ? meta.SampleMemoryBytes / bps : 0;
        Info = new DeviceInfo(string.IsNullOrEmpty(meta.Name) ? "SUMP-Gerät" : meta.Name, channels,
            meta.MaxSampleRate > 0 ? meta.MaxSampleRate : SumpProtocol.BaseClock, maxSamples);
        return Info;
    }, ct);

    public Task<Capture> CaptureAsync(CaptureSettings s, IProgress<string>? progress, CancellationToken ct) => Task.Run(() =>
    {
        var info = Info ?? throw new DeviceException("Nicht verbunden");
        int count = SumpProtocol.AlignCount(s.SampleCount);
        foreach (var cmd in SumpProtocol.CaptureCommands(s with { SampleCount = count }, info.Channels))
            Write(cmd);
        progress?.Report(s.TriggerChannel >= 0 ? "Warte auf Trigger …" : "Nehme auf …");

        int bps = info.Channels > 8 ? 2 : 1;
        // Wartezeit auf den Trigger + Übertragung (10 Bit je Byte)
        var budget = TimeSpan.FromSeconds(s.TimeoutSeconds + 2 + count * bps * 10.0 / DefaultBaud * 2);
        var raw = ReadExact(count * bps, budget, ct, n => progress?.Report($"Empfange {n * 100L / (count * bps)} %"));
        var samples = SumpProtocol.UnpackReversed(raw, info.Channels, count);
        double rate = SumpProtocol.RateFromDivider(SumpProtocol.Divider(s.SampleRate));
        return new Capture(samples, rate, Math.Min(info.Channels, 16), s.TriggerChannel >= 0 ? 0 : -1);
    }, ct);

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

    private byte[] ReadExact(int count, TimeSpan timeout, CancellationToken ct, Action<int>? onProgress = null)
    {
        var buf = new byte[count];
        int got = 0, lastReport = 0;
        var end = DateTime.UtcNow + (timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout);
        while (got < count)
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > end)
                throw new DeviceException(got == 0
                    ? "Keine Antwort vom Gerät (Zeitüberschreitung)"
                    : $"Übertragung unvollständig: {got} von {count} Byte");
            int n;
            try { n = _stream.Read(buf, got, count - got); }
            catch (TimeoutException) { continue; }
            if (n <= 0) { Thread.Sleep(5); continue; }
            got += n;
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
