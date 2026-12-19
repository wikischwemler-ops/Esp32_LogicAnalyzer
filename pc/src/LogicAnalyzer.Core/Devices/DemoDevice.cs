using static LogicAnalyzer.Core.Loc;
using System.Text;

namespace LogicAnalyzer.Core.Devices;

/// <summary>Schreibt Pegel in ein Sample-Array; Hilfe für Demo-Gerät und Tests.</summary>
public sealed class SignalWriter(ushort[] samples, double sampleRate)
{
    public ushort[] Samples { get; } = samples;
    public double SampleRate { get; } = sampleRate;

    public void Set(int channel, long from, long to, bool high)
    {
        from = Math.Max(0, from); to = Math.Min(Samples.Length, to);
        ushort m = (ushort)(1 << channel);
        for (long i = from; i < to; i++)
            Samples[i] = high ? (ushort)(Samples[i] | m) : (ushort)(Samples[i] & ~m);
    }

    public long At(double seconds) => (long)Math.Round(seconds * SampleRate);

    /// <summary>UART 8N1, LSB zuerst. Gibt den Index nach dem letzten Stoppbit zurück.</summary>
    public long Uart(int ch, long start, double baud, byte[] data, int stopBits = 1, bool parityEven = false, bool withParity = false)
    {
        double bit = SampleRate / baud;
        double t = start;
        Set(ch, 0, (long)start, true);
        foreach (var b in data)
        {
            Set(ch, (long)t, (long)(t + bit), false); t += bit; // Start
            int ones = 0;
            for (int i = 0; i < 8; i++)
            {
                bool v = ((b >> i) & 1) != 0; if (v) ones++;
                Set(ch, (long)t, (long)(t + bit), v); t += bit;
            }
            if (withParity)
            {
                bool p = parityEven ? ones % 2 == 1 : ones % 2 == 0;
                Set(ch, (long)t, (long)(t + bit), p); t += bit;
            }
            Set(ch, (long)t, (long)(t + bit * stopBits), true); t += bit * stopBits;
            t += bit * 2; // kleine Pause
            Set(ch, (long)(t - bit * 2), (long)t, true);
        }
        Set(ch, (long)t, Samples.Length, true);
        return (long)t;
    }

    /// <summary>1-Wire: Reset, Presence, dann die Bytes (LSB zuerst). Gibt den Index nach dem letzten Zeitschlitz zurück.</summary>
    public long OneWire(int ch, long start, byte[] data, bool presence = true)
    {
        double us = SampleRate * 1e-6, t = start;
        Set(ch, 0, Samples.Length, true);
        Set(ch, (long)t, (long)(t + 480 * us), false); t += 480 * us;   // Reset
        t += 30 * us;
        if (presence) Set(ch, (long)t, (long)(t + 120 * us), false);    // Presence des Slaves
        t += 450 * us;
        foreach (var b in data)
            for (int i = 0; i < 8; i++)
            {
                bool one = ((b >> i) & 1) != 0;
                Set(ch, (long)t, (long)(t + (one ? 6 : 60) * us), false);
                t += 70 * us;
            }
        return (long)t;
    }

    /// <summary>WS2812: je LED 24 Bit GRB, MSB zuerst, 1,25 µs je Bit; danach 80 µs Pause (Reset).</summary>
    public long Ws2812(int ch, long start, (byte R, byte G, byte B)[] leds)
    {
        double us = SampleRate * 1e-6, t = start;
        Set(ch, 0, Samples.Length, false);
        foreach (var (r, g, b) in leds)
        {
            int v = g << 16 | r << 8 | b;
            for (int i = 23; i >= 0; i--)
            {
                bool one = ((v >> i) & 1) != 0;
                Set(ch, (long)t, (long)(t + (one ? 0.8 : 0.4) * us), true);
                t += 1.25 * us;
            }
        }
        return (long)(t + 80 * us);
    }

    /// <summary>I²C-Schreibzugriff (Start, Adresse+W, Daten, Stopp), alle ACK.</summary>
    public long I2cWrite(int scl, int sda, long start, double clock, byte address7, byte[] data, bool read = false)
    {
        double half = SampleRate / clock / 2;
        double t = start;
        Set(scl, 0, (long)t, true); Set(sda, 0, (long)t, true);
        // Start: SDA fällt bei SCL hoch
        Set(sda, (long)t, (long)(t + half), false); Set(scl, (long)t, (long)(t + half), true); t += half;
        var bytes = new List<byte> { (byte)(address7 << 1 | (read ? 1 : 0)) };
        bytes.AddRange(data);
        foreach (var b in bytes)
        {
            for (int i = 7; i >= -1; i--) // 8 Datenbits + ACK
            {
                bool v = i >= 0 && ((b >> i) & 1) != 0; // ACK = 0
                Set(scl, (long)t, (long)(t + half), false);
                Set(sda, (long)t, (long)(t + 2 * half), v);
                t += half;
                Set(scl, (long)t, (long)(t + half), true);
                t += half;
            }
        }
        // Stopp: SCL hoch, dann SDA steigt
        Set(scl, (long)t, (long)(t + half), false); Set(sda, (long)t, (long)(t + half), false); t += half;
        Set(scl, (long)t, Samples.Length, true); Set(sda, (long)t, (long)(t + half), false); t += half;
        Set(sda, (long)t, Samples.Length, true);
        return (long)t;
    }

    /// <summary>SPI Modus 0, MSB zuerst, CS aktiv low.</summary>
    public long Spi(int clk, int mosi, int miso, int cs, long start, double clock, byte[] tx, byte[] rx)
    {
        double half = SampleRate / clock / 2;
        double t = start;
        Set(cs, 0, (long)t, true); Set(clk, 0, Samples.Length, false);
        Set(cs, (long)t, Samples.Length, false);
        t += half * 2;
        for (int n = 0; n < tx.Length; n++)
        {
            for (int i = 7; i >= 0; i--)
            {
                Set(mosi, (long)t, (long)(t + 2 * half), ((tx[n] >> i) & 1) != 0);
                Set(miso, (long)t, (long)(t + 2 * half), ((rx[n] >> i) & 1) != 0);
                t += half;
                Set(clk, (long)t, (long)(t + half), true);
                t += half;
            }
            t += half * 2;
        }
        Set(cs, (long)t, Samples.Length, true);
        return (long)t;
    }

    /// <summary>Rechtecktakt über den ganzen Bereich.</summary>
    public void Clock(int ch, double frequency, double phase = 0)
    {
        double period = SampleRate / frequency;
        for (long i = 0; i < Samples.Length; i++)
        {
            double p = (i / period + phase) % 1.0;
            bool v = p < 0.5;
            Samples[i] = v ? (ushort)(Samples[i] | 1 << ch) : (ushort)(Samples[i] & ~(1 << ch));
        }
    }
}

/// <summary>Gerät ohne Hardware: erzeugt UART, I²C, SPI und Takte.</summary>
public sealed class DemoDevice : ILogicDevice
{
    public string DisplayName => "Demo";
    public DeviceInfo? Info { get; private set; }

    public Task<DeviceInfo> ConnectAsync(CancellationToken ct)
    {
        Info = new DeviceInfo("Demo", 8, 80_000_000, 8_000_000, PreTrigger: true);
        return Task.FromResult(Info);
    }

    public async Task<Capture> CaptureAsync(CaptureSettings s, IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report(Tr("Erzeuge Demo-Signale …"));
        await Task.Delay(150, ct);
        return await Task.Run(() => s.TriggerChannel >= 0 ? Triggered(s) : Generate(s.SampleCount, s.SampleRate), ct);
    }

    /// <summary>Wie ein Gerät mit Trigger und Vorlauf: Fenster so ausschneiden, dass die erste passende Flanke bei PreTriggerSamples liegt.</summary>
    private static Capture Triggered(CaptureSettings s)
    {
        var full = Generate(s.SampleCount, s.SampleRate);
        int pre = Math.Clamp(s.PreTriggerSamples, 0, s.SampleCount - 1);
        int t = -1;
        for (int i = 1; i < full.Length; i++)
            if (full.Bit(s.TriggerChannel, i) != full.Bit(s.TriggerChannel, i - 1) && (s.TriggerBoth || full.Bit(s.TriggerChannel, i) == s.TriggerRising)) { t = i; break; }
        if (t < 0) return new Capture(full.Samples, full.SampleRate, full.ChannelCount); // keine Flanke: wie ohne Trigger
        var win = new ushort[s.SampleCount];
        for (int i = 0; i < win.Length; i++)
        {
            int src = t - pre + i;
            win[i] = full.Samples[Math.Clamp(src, 0, full.Length - 1)];
        }
        return new Capture(win, full.SampleRate, full.ChannelCount, pre);
    }

    /// <summary>Demo-Aufnahme; Kanäle: 0 UART, 1 SCL, 2 SDA, 3 SCK, 4 MOSI, 5 MISO, 6 CS, 7 Takt.</summary>
    public static Capture Generate(int count, double rate)
    {
        var w = new SignalWriter(new ushort[count], rate);
        double dur = count / rate;
        w.Clock(7, Math.Max(rate / 2000, 1)); // gut sichtbarer Takt
        w.Uart(0, w.At(dur * 0.05), Math.Min(115200, rate / 16), Encoding.ASCII.GetBytes("Hallo ESP32!"));
        w.I2cWrite(1, 2, w.At(dur * 0.10), Math.Min(100_000, rate / 20), 0x3C, [0x00, 0xAF, 0x81]);
        w.Spi(3, 4, 5, 6, w.At(dur * 0.20), Math.Min(1_000_000, rate / 10), [0x9F, 0x00, 0x00], [0xFF, 0xEF, 0x40]);
        return new Capture(w.Samples, rate, 8);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
