using System.Text;

namespace LogicAnalyzer.Core.Devices;

/// <summary>
/// SUMP-Protokoll (Openbench Logic Sniffer), so wie es die ESP32-Firmware versteht:
/// Kurzbefehle 1 Byte, lange Befehle 1 Byte + 4 Byte (little endian).
/// </summary>
public static class SumpProtocol
{
    public const double BaseClock = 100_000_000;

    public const byte Reset = 0x00, Arm = 0x01, Query = 0x02, Metadata = 0x04;
    public const byte SetDivider = 0x80, SetReadDelay = 0x81, SetFlags = 0x82, SetBigReadCount = 0x83;
    public const byte SetTextBaud = 0xD0, AddTextBytes = 0xD1; // Erweiterung unserer Firmware ("-text")
    public const byte TriggerMask0 = 0xC0, TriggerValues0 = 0xC1, TriggerConfig0 = 0xC2, TriggerMask1 = 0xC4;

    public static byte[] Long(byte cmd, uint value) =>
        [cmd, (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];

    /// <summary>Teiler zum Basistakt: Rate = 100 MHz / (Teiler + 1).</summary>
    public static uint Divider(double sampleRate) =>
        (uint)Math.Clamp(Math.Round(BaseClock / sampleRate) - 1, 0, 0xFFFFFF);

    public static double RateFromDivider(uint divider) => BaseClock / (divider + 1);

    /// <summary>Sampleanzahl auf ein Vielfaches von 4 aufrunden.</summary>
    public static int AlignCount(int count) => Math.Max(4, (count + 3) / 4 * 4);

    /// <summary>Befehle für eine Aufnahme bis einschließlich „Arm“.</summary>
    /// <param name="textTrigger">Firmware kennt den Text-Trigger (sonst dürfen die Befehle nicht gesendet werden).</param>
    public static List<byte[]> CaptureCommands(CaptureSettings s, int channels, bool textTrigger = false)
    {
        int count = AlignCount(s.SampleCount);
        uint quarter = (uint)(count / 4 - 1);
        var cmds = new List<byte[]>
        {
            Long(SetDivider, Divider(s.SampleRate)),
        };
        if (quarter <= 0xFFFF)
        {
            // delay = Samples nach dem Trigger; der Rest ist Vorlauf
            int pre = s.TriggerChannel >= 0 ? PreTrigger(count, s.PreTriggerSamples) : 0;
            uint delayQuarter = (uint)((count - pre) / 4 - 1);
            cmds.Add(Long(SetReadDelay, quarter | (delayQuarter << 16)));
        }
        else
            cmds.Add(Long(SetBigReadCount, quarter));

        // Kanalgruppen 2–4 abschalten (8 Kanäle) bzw. 3–4 (16 Kanäle); die Firmware ignoriert es
        uint flags = channels > 8 ? 0x30u : 0x38u;
        cmds.Add(Long(SetFlags, flags));

        uint mask = 0, values = 0;
        if (s.TriggerChannel >= 0)
        {
            mask = 1u << s.TriggerChannel;
            values = s.TriggerRising ? mask : 0;
        }
        cmds.Add(Long(TriggerMask0, mask));
        cmds.Add(Long(TriggerValues0, values));
        cmds.Add(Long(TriggerConfig0, 0x0800_0000)); // Stufe 0 startet die Aufnahme
        // Firmware 0.3: dasselbe Bit in Maske B heißt „beide Flanken“; ältere Firmware überliest es
        cmds.Add(Long(TriggerMask1, s.TriggerBoth ? mask : 0));
        if (textTrigger)
        {
            cmds.Add(Long(SetTextBaud, s.Text is { } t ? (uint)Math.Round(t.Baud) : 0)); // 0 schaltet ihn aus
            foreach (var part in (s.Text?.Pattern ?? []).Chunk(3))
                cmds.Add([AddTextBytes, (byte)part.Length, .. part, .. new byte[3 - part.Length]]);
        }
        cmds.Add([Arm]);
        return cmds;
    }

    /// <summary>Vorlauf auf ein Vielfaches von 4 runden und so begrenzen, dass nach dem Trigger mindestens 4 Samples bleiben.</summary>
    public static int PreTrigger(int count, int requested) =>
        Math.Clamp(requested / 4 * 4, 0, Math.Max(0, count - 4));

    /// <summary>Metadaten-Antwort in Felder zerlegen.</summary>
    public sealed record Meta(string Name, string Firmware, long SampleMemoryBytes, double MaxSampleRate, int Probes, int ProtocolVersion);

    public static Meta ParseMetadata(IReadOnlyList<byte> data)
    {
        string name = "", fw = "";
        long mem = 0; double rate = 0; int probes = 0, proto = 0;
        int i = 0;
        while (i < data.Count)
        {
            byte key = data[i++];
            if (key == 0x00) break;
            if (key <= 0x1F)
            {
                var sb = new StringBuilder();
                while (i < data.Count && data[i] != 0) sb.Append((char)data[i++]);
                i++; // Null-Byte
                if (key == 0x01) name = sb.ToString();
                else if (key == 0x02) fw = sb.ToString();
            }
            else if (key <= 0x3F)
            {
                if (i + 4 > data.Count) break;
                uint v = (uint)(data[i] << 24 | data[i + 1] << 16 | data[i + 2] << 8 | data[i + 3]);
                i += 4;
                if (key == 0x21) mem = v;
                else if (key == 0x23) rate = v;
                else if (key == 0x20) probes = (int)v;
            }
            else if (key <= 0x5F)
            {
                if (i >= data.Count) break;
                byte v = data[i++];
                if (key == 0x40) probes = v;
                else if (key == 0x41) proto = v;
            }
            else break;
        }
        return new Meta(name, fw, mem, rate, probes, proto);
    }

    /// <summary>
    /// Lauflänge der Firmware auspacken: je Abschnitt der Wert (<paramref name="bps"/> Byte) und die Anzahl gleicher
    /// Samples (LEB128, 7 Bit je Byte, das höchste Bit heißt „es folgt noch ein Byte“). null, wenn es nicht genau
    /// <paramref name="bytes"/> Byte ergibt.
    /// </summary>
    public static byte[]? RunLengthDecode(ReadOnlySpan<byte> data, int bytes, int bps)
    {
        var out_ = new byte[bytes];
        int o = 0, i = 0;
        while (i < data.Length)
        {
            if (i + bps > data.Length) return null;
            byte v0 = data[i], v1 = bps == 2 ? data[i + 1] : (byte)0;
            i += bps;
            long run = 0;
            for (int shift = 0; ; shift += 7)
            {
                if (i >= data.Length || shift > 28) return null;
                byte c = data[i++];
                run |= (long)(c & 0x7F) << shift;
                if ((c & 0x80) == 0) break;
            }
            if (run <= 0 || o + run * bps > bytes) return null;
            if (bps == 1) out_.AsSpan(o, (int)run).Fill(v0);
            else for (long k = 0; k < run; k++) { out_[o + 2 * k] = v0; out_[o + 2 * k + 1] = v1; }
            o += (int)run * bps;
        }
        return o == bytes ? out_ : null;
    }

    /// <summary>Gegenstück zur Firmware (für Tests): Lauflänge packen.</summary>
    public static byte[] RunLengthEncode(ReadOnlySpan<byte> samples, int bps)
    {
        var list = new List<byte>();
        for (int i = 0; i < samples.Length;)
        {
            int j = i + bps;
            while (j + bps <= samples.Length && samples.Slice(j, bps).SequenceEqual(samples.Slice(i, bps))) j += bps;
            list.AddRange(samples.Slice(i, bps).ToArray());
            uint run = (uint)((j - i) / bps);
            do { list.Add((byte)(run & 0x7F | (run > 0x7F ? 0x80 : 0))); run >>= 7; } while (run != 0);
            i = j;
        }
        return list.ToArray();
    }

    /// <summary>CRC-32 wie zlib (die Firmware rechnet mit esp_rom_crc32_le).</summary>
    public static uint Crc32(ReadOnlySpan<byte> data, uint crc = 0)
    {
        crc = ~crc;
        foreach (byte b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    /// <summary>
    /// Übersicht der Firmware („ovw“) als grobe Aufnahme zum sofortigen Zeigen: je Spalte zwei Samples, der Wert am
    /// Anfang und – hat ein Kanal in der Spalte gewechselt – derselbe Wert mit umgedrehtem Bit. So bleibt jeder Puls
    /// sichtbar, auch wenn er schmaler als eine Spalte ist.
    /// </summary>
    /// <param name="data">je Spalte erster Wert und Wechselmaske, je 1 Byte (8 Kanäle) bzw. 2 Byte (16 Kanäle).</param>
    public static Capture OverviewCapture(ReadOnlySpan<byte> data, int columns, int channels, long samples, double rate, long triggerIndex)
    {
        int bps = channels > 8 ? 2 : 1;
        var s = new ushort[2 * columns];
        for (int c = 0; c < columns && (c + 1) * 2 * bps <= data.Length; c++)
        {
            int o = c * 2 * bps;
            ushort first = bps == 2 ? (ushort)(data[o] | data[o + 1] << 8) : data[o];
            ushort changed = bps == 2 ? (ushort)(data[o + 2] | data[o + 3] << 8) : data[o + 1];
            s[2 * c] = first;
            s[2 * c + 1] = (ushort)(first ^ changed);
        }
        double perSample = samples / (2.0 * columns); // echte Samples je Übersichtspunkt
        return new Capture(s, rate / perSample, Math.Min(channels, 16), triggerIndex >= 0 ? (long)Math.Round(triggerIndex / perSample) : -1)
        {
            IsPreview = true,
        };
    }

    /// <summary>
    /// Rohdaten einer SUMP-Aufnahme auspacken: das letzte Sample kommt zuerst,
    /// bei mehr als 8 Kanälen 2 Byte je Sample (little endian).
    /// </summary>
    public static ushort[] UnpackReversed(ReadOnlySpan<byte> data, int channels, int count)
    {
        int bps = channels > 8 ? 2 : 1;
        var result = new ushort[count];
        for (int k = 0; k < count; k++)
        {
            int src = k * bps;
            if (src + bps > data.Length) break;
            ushort v = bps == 2 ? (ushort)(data[src] | data[src + 1] << 8) : data[src];
            result[count - 1 - k] = v;
        }
        return result;
    }
}
