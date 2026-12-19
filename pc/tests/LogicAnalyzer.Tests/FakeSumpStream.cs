using System.Collections.Concurrent;

namespace LogicAnalyzer.Tests;

/// <summary>Spielt die SUMP-Seite der ESP32-Firmware nach (wie in logic_analyzer_sump.c beschrieben).</summary>
public sealed class FakeSumpStream(int channels, Func<int, ushort> sample) : Stream
{
    private readonly ConcurrentQueue<byte> _out = new();
    private readonly List<byte> _in = [];
    public int ReadCount { get; private set; }
    /// <summary>So viele der nächsten Aufnahmen verlieren Bytes.</summary>
    public int LossyCaptures { get; set; }
    public int Captures { get; private set; }
    public uint Divider { get; private set; }
    public uint TriggerMask { get; private set; }
    public uint TriggerValues { get; private set; }
    /// <summary>Firmware mit Auslesen auf Abruf („cap“, „hold“, „ovw“, „raw“); darüber hinaus Tief-Modus bis DeepMax.</summary>
    public bool Readout { get; init; }
    public int FastMax { get; init; } = 100_000;
    public int DeepMax { get; set; } = 2_000_000;
    /// <summary>Größter Ring (Firmware mit „ring“): 0 = kann den Ring nicht vergrößern.</summary>
    public int DeepMaxRing { get; init; }
    public List<int> RingRequests { get; } = [];
    /// <summary>Stufe des Auslesens: 1 = roh, 2 = Lauflänge (Firmware ab Schritt 4).</summary>
    public int Level { get; init; } = 1;
    /// <summary>Bytes, die beim Auslesen („raw“) über die Leitung gingen.</summary>
    public long RawWireBytes { get; private set; }
    /// <summary>So viele der nächsten Stücke („raw“) kommen verfälscht an.</summary>
    public int CorruptChunks { get; set; }
    public int RawRequests { get; private set; }
    public List<string> Lines { get; } = [];
    /// <summary>Meldet „hoff“ in „cap“ (Firmware mit Hold-off).</summary>
    public bool Holdoff { get; set; }
    /// <summary>So viele Kennungsabfragen fallen in den Neustart: die erste bekommt Startmeldungen, die übrigen nichts.</summary>
    public int BootingQueries { get; set; }
    private int _bootSeen;
    private int _hold = -1, _held = -1, _heldN, _heldId;

    public override void Write(byte[] buffer, int offset, int count)
    {
        _in.AddRange(buffer.Skip(offset).Take(count));
        while (_in.Count > 0)
        {
            byte cmd = _in[0];
            if (Readout && cmd == 0xE0)
            {
                int nl = _in.IndexOf((byte)'\n');
                if (nl < 0) return;
                string line = System.Text.Encoding.ASCII.GetString(_in.GetRange(1, nl - 1).ToArray());
                _in.RemoveRange(0, nl + 1);
                Ext(line);
                continue;
            }
            bool isLong = cmd >= 0x80;
            if (isLong && _in.Count < 5) return;
            uint v = isLong ? (uint)(_in[1] | _in[2] << 8 | _in[3] << 16 | _in[4] << 24) : 0;
            _in.RemoveRange(0, isLong ? 5 : 1);
            switch (cmd)
            {
                case 0x02:
                    if (_bootSeen < BootingQueries) { if (_bootSeen++ == 0) Enqueue("ets Jun"u8.ToArray()); break; }
                    Enqueue("1ALS"u8.ToArray());
                    break;
                case 0x04:
                    Enqueue([0x01, .."ESP32"u8.ToArray(), 0, 0x02, .."0.00"u8.ToArray(), 0,
                        0x21, 0, 0x02, 0x22, 0xE0, 0x23, 0x04, 0xC4, 0xB4, 0x00, 0x40, (byte)channels, 0x41, 2, 0x00]);
                    break;
                case 0x80: Divider = v & 0xFFFFFF; break;
                case 0x81: ReadCount = (int)(((v & 0xFFFF) + 1) * 4); break;
                case 0x83: ReadCount = (int)((v + 1) * 4); break;
                case 0xC0: TriggerMask = v; break;
                case 0xC1: TriggerValues = v; break;
                case 0x01 when _hold >= 0:
                {
                    int n = ReadCount;
                    bool deep = n > FastMax;
                    _held = -1;
                    Line($"{{\"done\":1,\"held\":{(deep ? 1 : 0)},\"id\":{(deep ? ++_heldId : 0)},\"n\":{n},\"rate\":{100_000_000 / (Divider + 1)},\"ch\":{channels},\"pre\":{_hold}}}");
                    _hold = -1;
                    Captures++;
                    if (deep) { _held = _heldId; _heldN = n; }
                    else
                        for (int i = n - 1; i >= 0; i--) Sample(i);
                    break;
                }
                case 0x01:
                    for (int i = ReadCount - 1; i >= 0; i--)
                    {
                        ushort s = sample(i);
                        _out.Enqueue((byte)s);
                        if (channels > 8) _out.Enqueue((byte)(s >> 8));
                    }
                    Captures++;
                    if (LossyCaptures > 0) { LossyCaptures--; for (int i = 0; i < 7; i++) _out.TryDequeue(out _); }
                    break;
            }
        }
    }

    private void Enqueue(byte[] b) { foreach (var x in b) _out.Enqueue(x); }
    private void Line(string json) => Enqueue(System.Text.Encoding.ASCII.GetBytes("LA:" + json + "\n"));
    private int Bps => channels > 8 ? 2 : 1;
    private void Sample(int i, List<byte>? to = null)
    {
        ushort s = sample(i);
        if (to != null) { to.Add((byte)s); if (channels > 8) to.Add((byte)(s >> 8)); return; }
        _out.Enqueue((byte)s);
        if (channels > 8) _out.Enqueue((byte)(s >> 8));
    }

    private void Ext(string line)
    {
        Lines.Add(line);
        var a = line.Split(' ');
        switch (a[0])
        {
            case "usb": Line("{\"device\":\"ESP32 Logic Analyzer\",\"name\":\"ESP32-LA-TEST\",\"serial\":\"0\",\"version\":\"0.4.0\",\"wifi\":\"off\",\"ssid\":\"\",\"ip\":\"\",\"dev\":0}"); break;
            case "cap": Line($"{{\"readout\":{Level},\"fast8\":{FastMax},\"fast16\":{FastMax / 2},\"deep\":1,\"deep8\":{DeepMax},\"deep16\":{DeepMax / 2},\"rate8\":32000000,\"rate16\":16000000,\"held\":{Math.Max(_held, 0)}{(DeepMaxRing > 0 ? $",\"deepmax8\":{DeepMaxRing},\"deepmax16\":{DeepMaxRing / 2}" : "")}{(Holdoff ? ",\"hoff\":1" : "")}}}"); break;
            case "hoff": Line($"{{\"ok\":1,\"hoff\":{a[1]}}}"); break;
            case "ring":
            {
                int mb = int.Parse(a[1]);
                RingRequests.Add(mb);
                DeepMax = (mb * 1048576 / 3968 - 4) * 3968;
                Line($"{{\"ok\":1,\"ring\":{mb * 1048576},\"deep8\":{DeepMax},\"deep16\":{DeepMax / 2}}}");
                break;
            }
            case "hold":
                ReadCount = int.Parse(a[1]);
                _hold = int.Parse(a[2]);
                Line("{\"ok\":1}");
                break;
            case "ovw" or "raw":
            {
                int id = int.Parse(a[1]), from = int.Parse(a[2]), cnt = int.Parse(a[3]);
                if (id != _held || from < 0 || from + cnt > _heldN) { Line("{\"error\":\"range\"}"); break; }
                var d = new List<byte>();
                if (a[0] == "raw")
                {
                    RawRequests++;
                    for (int i = from; i < from + cnt; i++) Sample(i, d);
                }
                else
                {
                    int cols = int.Parse(a[4]);
                    for (int c = 0; c < cols; c++)
                    {
                        int x = from + (int)((long)cnt * c / cols), y = from + (int)((long)cnt * (c + 1) / cols);
                        ushort f = sample(x), acc = 0;
                        for (int i = x; i < y; i++) acc |= (ushort)(sample(i) ^ f);
                        d.Add((byte)f); if (channels > 8) d.Add((byte)(f >> 8));
                        d.Add((byte)acc); if (channels > 8) d.Add((byte)(acc >> 8));
                    }
                }
                var bytes = d.ToArray();
                uint crc = LogicAnalyzer.Core.Devices.SumpProtocol.Crc32(bytes);
                int rle = 0;
                if (a[0] == "raw" && Level >= 2 && a.Length > 4 && a[4] == "1")
                {
                    var packed = LogicAnalyzer.Core.Devices.SumpProtocol.RunLengthEncode(bytes, Bps);
                    if (packed.Length < bytes.Length) { bytes = packed; rle = 1; }
                }
                if (a[0] == "raw") RawWireBytes += bytes.Length;
                if (a[0] == "raw" && CorruptChunks > 0) { CorruptChunks--; bytes[bytes.Length / 2] ^= 0x55; }
                Line($"{{\"{a[0]}\":{cnt},\"len\":{bytes.Length},\"crc\":{crc},\"rle\":{rle}}}");
                Enqueue(bytes);
                break;
            }
            default: Line("{\"error\":\"unknown command\"}"); break;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int n = 0;
        while (n < count && _out.TryDequeue(out var b)) buffer[offset + n++] = b;
        if (n == 0) throw new TimeoutException();
        return n;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => 0; set { } }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
