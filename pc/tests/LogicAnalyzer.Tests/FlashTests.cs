using System.Security.Cryptography;
using System.Text;
using LogicAnalyzer.Core.Flashing;

namespace LogicAnalyzer.Tests;

/// <summary>Nachgebauter ROM-Bootloader: versteht SLIP und die Befehle, die der Flasher schickt, und merkt sich den Flash.</summary>
internal sealed class FakeRomStream(uint chipMagic) : Stream, ISerialLines
{
    public readonly byte[] Flash = Enumerable.Repeat((byte)0xFF, 4 * 1024 * 1024).ToArray();
    public bool InBootloader { get; private set; }
    public int Baud { get; private set; } = 115200;
    public List<byte> Commands { get; } = [];
    /// <summary>So viele SYNC-Versuche bleiben ohne Antwort.</summary>
    public int MissSyncs { get; set; }
    /// <summary>Verfälscht einen geschriebenen Block (für die MD5-Prüfung).</summary>
    public bool CorruptWrite { get; set; }
    private readonly List<byte> _in = [];
    private readonly Queue<byte> _out = new();
    private uint _writeAddr;
    private bool _rtsLow;

    public void SetLines(bool dtr, bool rts)
    {
        if (rts) { _rtsLow = true; return; }       // EN low
        if (_rtsLow) { InBootloader = dtr; _rtsLow = false; } // EN geht hoch: IO0 low → Bootloader
    }
    public void SetBaud(int baud) => Baud = baud;

    public override void Write(byte[] buffer, int offset, int count)
    {
        _in.AddRange(buffer.AsSpan(offset, count).ToArray());
        while (true)
        {
            int s = _in.IndexOf(0xC0); if (s < 0) return;
            int e = _in.IndexOf(0xC0, s + 1); if (e < 0) return;
            var pkt = Slip.Decode(_in.GetRange(s + 1, e - s - 1).ToArray());
            _in.RemoveRange(0, e + 1);
            if (InBootloader && pkt.Length >= 8) Handle(pkt);
        }
    }

    private void Handle(byte[] p)
    {
        byte op = p[1];
        var d = p.AsSpan(8).ToArray();
        uint U(int i) => BitConverter.ToUInt32(d, i * 4);
        Commands.Add(op);
        uint value = 0; byte[] data = [];
        switch (op)
        {
            case 0x08:
                if (MissSyncs > 0) { MissSyncs--; return; }
                for (int i = 0; i < 3; i++) Reply(op, 0, []); // mehrfach wie der echte ROM
                return;
            case 0x0A: value = U(0) == 0x40001000 ? chipMagic : 0; break;
            case 0x02: _writeAddr = U(3); break;
            case 0x03:
                {
                    var block = d.AsSpan(16, (int)U(0)).ToArray();
                    if (BitConverter.ToUInt32(p, 4) != EspRomLoader.Checksum(block)) { Reply(op, 0, [], 1, 0x07); return; }
                    if (CorruptWrite && U(1) == 1) block[3] ^= 0x55;
                    block.CopyTo(Flash, (int)(_writeAddr + U(1) * EspRomLoader.BlockSize));
                    break;
                }
            case 0x13:
                data = Encoding.ASCII.GetBytes(Convert.ToHexStringLower(MD5.HashData(Flash.AsSpan((int)U(0), (int)U(1)))));
                break;
        }
        Reply(op, value, data);
    }

    private void Reply(byte op, uint value, byte[] data, byte status = 0, byte err = 0)
    {
        byte[] body = [.. data, status, err, 0, 0];
        byte[] r = [0x01, op, (byte)body.Length, (byte)(body.Length >> 8), .. BitConverter.GetBytes(value), .. body];
        foreach (var b in Slip.Encode(r)) _out.Enqueue(b);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int n = 0;
        while (n < count && _out.TryDequeue(out var b)) buffer[offset + n++] = b;
        return n;
    }

    public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => true;
    public override long Length => 0; public override long Position { get => 0; set { } }
    public override void Flush() { }
    public override long Seek(long o, SeekOrigin s) => 0; public override void SetLength(long v) { }
}

public class FlashTests
{
    /// <summary>Kleines gültiges App-Abbild wie von ESP-IDF: Kopf, Segment, esp_app_desc_t.</summary>
    internal static byte[] Image(int chip, string version, int size = 5000, string project = FirmwareImage.ProjectName)
    {
        var b = new byte[size];
        new Random(1).NextBytes(b);
        b[0] = 0xE9; b[12] = (byte)chip; b[13] = 0;
        BitConverter.GetBytes(0xABCD5432u).CopyTo(b, 32);
        Array.Clear(b, 48, 64);
        Encoding.ASCII.GetBytes(version).CopyTo(b, 48);
        Encoding.ASCII.GetBytes(project).CopyTo(b, 80);
        return b;
    }

    [Fact]
    public void Abbild_wird_gelesen_und_geprueft()
    {
        var img = FirmwareImage.Parse(Image(9, "0.5.0"));
        Assert.Equal(EspChip.Esp32S3, img.Chip);
        Assert.Equal("0.5.0", img.Version);
        Assert.Throws<InvalidDataException>(() => FirmwareImage.Parse(new byte[200]));
        Assert.Throws<InvalidDataException>(() => FirmwareImage.Parse(Image(9, "1.0", project: "anderes_projekt")));
        Assert.Throws<InvalidDataException>(() => FirmwareImage.Parse(Image(5, "1.0")));
    }

    [Fact]
    public void Slip_kodiert_Sonderzeichen_hin_und_zurueck()
    {
        byte[] d = [1, 0xC0, 2, 0xDB, 3];
        var enc = Slip.Encode(d);
        Assert.Equal([0xC0, 1, 0xDB, 0xDC, 2, 0xDB, 0xDD, 3, 0xC0], enc);
        Assert.Equal(d, Slip.Decode(enc.AsSpan(1, enc.Length - 2)));
    }

    [Fact]
    public void Schreibt_nur_die_App_und_prueft_sie()
    {
        var rom = new FakeRomStream(0x00000009) { MissSyncs = 3 };
        var esp = new EspRomLoader(rom, rom) { Timeout = TimeSpan.FromMilliseconds(200) };
        esp.Connect(CancellationToken.None);
        Assert.Equal(EspChip.Esp32S3, esp.Chip);
        Array.Fill(rom.Flash, (byte)0x42, 0x9000, 0x6000); // NVS mit Daten
        var img = Image(9, "0.5.0", 3 * EspRomLoader.BlockSize + 17);
        esp.PrepareFlash();
        Assert.True(esp.TryChangeBaud(921600));
        Assert.Equal(921600, rom.Baud);
        esp.WriteFlash(FirmwareImage.AppOffset, img, null, CancellationToken.None);
        Assert.Equal(img, rom.Flash.AsSpan((int)FirmwareImage.AppOffset, img.Length).ToArray());
        Assert.All(rom.Flash.AsSpan(0x9000, 0x6000).ToArray(), b => Assert.Equal(0x42, b)); // NVS unberührt
        Assert.DoesNotContain((byte)0xD0, rom.Commands); // kein Löschen des ganzen Flashs
    }

    [Fact]
    public void Falsch_geschriebener_Block_faellt_bei_MD5_auf()
    {
        var rom = new FakeRomStream(0x00F01D83) { CorruptWrite = true };
        var esp = new EspRomLoader(rom, rom) { Timeout = TimeSpan.FromMilliseconds(200) };
        esp.Connect(CancellationToken.None);
        Assert.Equal(EspChip.Esp32, esp.Chip);
        var e = Assert.Throws<EspLoaderException>(() =>
            esp.WriteFlash(FirmwareImage.AppOffset, Image(0, "0.5.0", 4 * EspRomLoader.BlockSize), null, CancellationToken.None));
        Assert.Contains("MD5", e.Message);
    }

    [Fact]
    public void Ohne_Bootloader_klare_Meldung()
    {
        var rom = new FakeRomStream(9) { MissSyncs = int.MaxValue };
        var esp = new EspRomLoader(rom, rom) { Timeout = TimeSpan.FromMilliseconds(50) };
        Assert.Throws<EspLoaderException>(() => esp.Connect(CancellationToken.None));
    }

    [Fact]
    public void Firmware_Versionen_vergleichen()
    {
        Assert.True(FirmwareUpdate.IsOlder("0.4.0", "0.5.0"));
        Assert.False(FirmwareUpdate.IsOlder("0.5.0", "0.5.0"));
        Assert.False(FirmwareUpdate.IsOlder(null, "0.5.0"));
        Assert.False(FirmwareUpdate.IsOlder("0.4.0", null));
    }
}
