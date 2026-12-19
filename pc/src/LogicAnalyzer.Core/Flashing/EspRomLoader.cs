using System.Security.Cryptography;
using System.Text;
using static LogicAnalyzer.Core.Loc;

namespace LogicAnalyzer.Core.Flashing;

/// <summary>Leitungen des USB-Seriell-Wandlers: DTR zieht IO0, RTS zieht EN (Reset), wie bei esptool.</summary>
public interface ISerialLines
{
    void SetLines(bool dtr, bool rts);
    void SetBaud(int baud);
}

/// <summary>
/// Spricht mit dem ROM-Bootloader des ESP32 / ESP32-S3 (serielles Protokoll von Espressif, SLIP-Rahmen):
/// in den Bootloader starten, synchronisieren, Chip erkennen, Flash schreiben und per MD5 prüfen.
/// Ohne Stub, nur Befehle, die der ROM selbst kann.
/// </summary>
public sealed class EspRomLoader(Stream stream, ISerialLines? lines)
{
    private const byte FlashBegin = 0x02, FlashData = 0x03, FlashEnd = 0x04, Sync = 0x08, ReadReg = 0x0A,
        SpiSetParams = 0x0B, SpiAttach = 0x0D, ChangeBaud = 0x0F, SpiFlashMd5 = 0x13;
    /// <summary>Blockgröße beim Schreiben über den ROM.</summary>
    public const int BlockSize = 0x400;
    private const uint ChipMagicReg = 0x40001000;
    private const int StatusBytes = 4; // ESP32 und ESP32-S3 (ROM)

    /// <summary>Wartezeit für Antworten; Tests setzen sie kürzer.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(3);
    public EspChip? Chip { get; private set; }

    // ---------- Ablauf ----------

    /// <summary>Reset in den Bootloader (IO0 low beim Start) und synchronisieren; mehrere Versuche.</summary>
    public void Connect(CancellationToken ct, ResetKind kind = ResetKind.Auto)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            bool classic = kind == ResetKind.Classic || kind == ResetKind.Auto && attempt % 2 == 0;
            if (kind == ResetKind.None) { }
            else if (lines != null && classic)
            {
                // Buchse „COM“ (USB-Seriell-Wandler mit Auto-Reset): RTS zieht EN, DTR zieht IO0
                lines.SetLines(dtr: false, rts: true);  // EN low: Reset
                Thread.Sleep(100);
                lines.SetLines(dtr: true, rts: false);  // EN high, IO0 low: startet in den Bootloader
                Thread.Sleep(50);
                lines.SetLines(dtr: false, rts: false); // IO0 wieder frei
            }
            else if (lines != null)
            {
                // native USB-Buchse des ESP32-S3 (USB-Serial-JTAG): andere Folge, wie esptool
                lines.SetLines(dtr: false, rts: false);
                Thread.Sleep(100);
                lines.SetLines(dtr: true, rts: false);  // IO0
                Thread.Sleep(100);
                lines.SetLines(dtr: true, rts: true);   // über (1,1), nicht (0,0): IO0 bleibt beim Reset low
                lines.SetLines(dtr: false, rts: true);  // Reset
                Thread.Sleep(100);
                lines.SetLines(dtr: false, rts: false); // aus dem Reset
                Thread.Sleep(400);                      // USB meldet sich neu an
            }
            Thread.Sleep(50);
            Drain();
            for (int i = 0; i < 7; i++)
            {
                try
                {
                    byte[] data = [0x07, 0x07, 0x12, 0x20, .. Enumerable.Repeat((byte)0x55, 32)];
                    Command(Sync, data, TimeSpan.FromMilliseconds(100));
                    Thread.Sleep(50);
                    Drain(); // der ROM antwortet auf SYNC mehrmals
                    Chip = DetectChip();
                    return;
                }
                catch (EspLoaderException) { }
            }
        }
        throw new EspLoaderException(Tr("Der ESP32 startet nicht in den Bootloader (keine Antwort auf SYNC). Ist der COM-Port die Buchse „COM“? Sonst BOOT gedrückt halten und RST drücken."));
    }

    private EspChip DetectChip()
    {
        uint magic = ReadRegister(ChipMagicReg);
        return magic switch
        {
            0x00F01D83 => EspChip.Esp32,
            0x00000009 => EspChip.Esp32S3,
            _ => throw new EspLoaderException(TrF($"Unbekannter Chip (Kennung 0x{magic:X8}): nur ESP32 und ESP32-S3")),
        };
    }

    public uint ReadRegister(uint addr) => Command(ReadReg, U32(addr)).Value;

    /// <summary>SPI-Flash anschließen und Größe festlegen (4 MB reichen für alle Adressen, die hier geschrieben werden).</summary>
    public void PrepareFlash()
    {
        Command(SpiAttach, [.. U32(0), .. U32(0)]);
        Command(SpiSetParams, [.. U32(0), .. U32(4 * 1024 * 1024), .. U32(64 * 1024), .. U32(4 * 1024), .. U32(256), .. U32(0xFFFF)]);
    }

    /// <summary>Schnellere Leitung (ROM: zweiter Wert 0). Gibt false zurück, wenn der Wandler es nicht kann.</summary>
    public bool TryChangeBaud(int baud)
    {
        if (lines == null) return false;
        try
        {
            Command(ChangeBaud, [.. U32((uint)baud), .. U32(0)]);
            lines.SetBaud(baud);
            Thread.Sleep(50);
            Drain();
            return true;
        }
        catch (Exception e) when (e is EspLoaderException or IOException or InvalidOperationException) { return false; }
    }

    /// <summary>MD5 eines Flash-Bereichs, vom ROM berechnet.</summary>
    public string FlashMd5(uint addr, int size)
    {
        var r = Command(SpiFlashMd5, [.. U32(addr), .. U32((uint)size), .. U32(0), .. U32(0)],
            TimeSpan.FromSeconds(Math.Max(Timeout.TotalSeconds, 8.0 * size / 1_000_000 + 3)));
        if (r.Data.Length < 32) throw new EspLoaderException(Tr("MD5-Antwort zu kurz"));
        return Encoding.ASCII.GetString(r.Data, 0, 32).ToLowerInvariant();
    }

    /// <summary>Bereich löschen und schreiben (Blöcke zu 1 KB), danach per MD5 prüfen.</summary>
    public void WriteFlash(uint addr, byte[] data, IProgress<double>? progress, CancellationToken ct)
    {
        int blocks = (data.Length + BlockSize - 1) / BlockSize;
        // Löschen dauert: bis 30 s je MB
        var begin = new List<byte>();
        begin.AddRange(U32((uint)data.Length)); begin.AddRange(U32((uint)blocks)); begin.AddRange(U32(BlockSize)); begin.AddRange(U32(addr));
        if (Chip == EspChip.Esp32S3) begin.AddRange(U32(0)); // S3-ROM: nicht verschlüsselt
        Command(FlashBegin, [.. begin], TimeSpan.FromSeconds(Math.Max(Timeout.TotalSeconds, 30.0 * data.Length / 1_000_000 + 5)));
        for (int b = 0; b < blocks; b++)
        {
            ct.ThrowIfCancellationRequested();
            var block = new byte[BlockSize];
            Array.Fill(block, (byte)0xFF);
            Array.Copy(data, b * BlockSize, block, 0, Math.Min(BlockSize, data.Length - b * BlockSize));
            byte[] pkt = [.. U32(BlockSize), .. U32((uint)b), .. U32(0), .. U32(0), .. block];
            Command(FlashData, pkt, null, Checksum(block));
            progress?.Report((b + 1.0) / blocks);
        }
        string want = Convert.ToHexStringLower(MD5.HashData(data));
        string got = FlashMd5(addr, data.Length);
        if (got != want) throw new EspLoaderException(TrF($"Prüfung fehlgeschlagen: MD5 im Flash {got}, erwartet {want}"));
    }

    /// <summary>Bootloader verlassen und die neue Firmware starten.</summary>
    public void Restart()
    {
        try { Command(FlashEnd, U32(1), TimeSpan.FromMilliseconds(500)); } catch (EspLoaderException) { } // nur beenden, nicht springen
        if (lines == null) return;
        lines.SetLines(dtr: false, rts: true);
        Thread.Sleep(100);
        lines.SetLines(dtr: false, rts: false);
    }

    // ---------- Protokoll ----------

    public readonly record struct Reply(uint Value, byte[] Data);

    private Reply Command(byte op, byte[] data, TimeSpan? timeout = null, uint checksum = 0)
    {
        var pkt = new byte[8 + data.Length];
        pkt[0] = 0x00; pkt[1] = op;
        pkt[2] = (byte)data.Length; pkt[3] = (byte)(data.Length >> 8);
        BitConverter.GetBytes(checksum).CopyTo(pkt, 4);
        data.CopyTo(pkt, 8);
        var frame = Slip.Encode(pkt);
        stream.Write(frame, 0, frame.Length);
        stream.Flush();
        var end = DateTime.UtcNow + (timeout ?? Timeout);
        while (true)
        {
            var r = ReadFrame(end);
            if (r.Length < 8 || r[0] != 0x01 || r[1] != op) continue; // fremde oder verspätete Antwort
            int len = r[2] | r[3] << 8;
            uint value = BitConverter.ToUInt32(r, 4);
            var body = r.AsSpan(8, Math.Min(len, r.Length - 8)).ToArray();
            if (body.Length < StatusBytes) throw new EspLoaderException(Tr("Antwort des Bootloaders zu kurz"));
            byte status = body[^StatusBytes], error = body[^(StatusBytes - 1)];
            if (status != 0) throw new EspLoaderException(TrF($"Bootloader meldet Fehler 0x{error:X2} bei Befehl 0x{op:X2}"));
            return new Reply(value, body[..^StatusBytes]);
        }
    }

    private readonly List<byte> _rx = [];
    private readonly byte[] _buf = new byte[4096];

    private byte[] ReadFrame(DateTime end)
    {
        while (true)
        {
            int start = _rx.IndexOf(0xC0);
            if (start >= 0)
            {
                int stop = _rx.IndexOf(0xC0, start + 1);
                if (stop > start)
                {
                    var raw = _rx.GetRange(start + 1, stop - start - 1).ToArray();
                    _rx.RemoveRange(0, stop); // das schließende C0 kann das nächste öffnen
                    if (raw.Length == 0) continue;
                    return Slip.Decode(raw);
                }
            }
            if (DateTime.UtcNow > end) throw new EspLoaderException(Tr("Keine Antwort vom Bootloader (Zeitüberschreitung)"));
            int n;
            try { n = stream.Read(_buf, 0, _buf.Length); }
            catch (TimeoutException) { n = 0; }
            if (n > 0) _rx.AddRange(_buf.AsSpan(0, n).ToArray()); else Thread.Sleep(2);
        }
    }

    private void Drain()
    {
        _rx.Clear();
        var end = DateTime.UtcNow.AddMilliseconds(30);
        while (DateTime.UtcNow < end)
        {
            int n;
            try { n = stream.Read(_buf, 0, _buf.Length); }
            catch (TimeoutException) { break; }
            if (n <= 0) break;
        }
    }

    private static byte[] U32(uint v) => BitConverter.GetBytes(v);
    private static byte[] U32(int v) => BitConverter.GetBytes((uint)v);

    /// <summary>Prüfsumme der Daten bei FLASH_DATA: 0xEF XOR aller Bytes.</summary>
    public static uint Checksum(byte[] data)
    {
        byte c = 0xEF;
        foreach (var b in data) c ^= b;
        return c;
    }
}

/// <summary>SLIP-Rahmen: C0 … C0, darin C0 → DB DC und DB → DB DD.</summary>
public static class Slip
{
    public static byte[] Encode(ReadOnlySpan<byte> data)
    {
        var o = new List<byte>(data.Length + 8) { 0xC0 };
        foreach (var b in data)
        {
            if (b == 0xC0) { o.Add(0xDB); o.Add(0xDC); }
            else if (b == 0xDB) { o.Add(0xDB); o.Add(0xDD); }
            else o.Add(b);
        }
        o.Add(0xC0);
        return [.. o];
    }

    public static byte[] Decode(ReadOnlySpan<byte> raw)
    {
        var o = new List<byte>(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == 0xDB && i + 1 < raw.Length) { o.Add(raw[++i] == 0xDC ? (byte)0xC0 : (byte)0xDB); }
            else o.Add(raw[i]);
        }
        return [.. o];
    }
}

/// <summary>Wie in den Bootloader starten: abwechselnd beide Folgen, nur eine davon, oder gar nicht (schon dort).</summary>
public enum ResetKind { Auto, Classic, UsbJtag, None }

public sealed class EspLoaderException(string message) : Exception(message);
