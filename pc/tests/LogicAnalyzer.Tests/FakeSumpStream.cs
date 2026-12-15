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

    public override void Write(byte[] buffer, int offset, int count)
    {
        _in.AddRange(buffer.Skip(offset).Take(count));
        while (_in.Count > 0)
        {
            byte cmd = _in[0];
            bool isLong = cmd >= 0x80;
            if (isLong && _in.Count < 5) return;
            uint v = isLong ? (uint)(_in[1] | _in[2] << 8 | _in[3] << 16 | _in[4] << 24) : 0;
            _in.RemoveRange(0, isLong ? 5 : 1);
            switch (cmd)
            {
                case 0x02: Enqueue("1ALS"u8.ToArray()); break;
                case 0x04:
                    Enqueue([0x01, .."ESP32"u8.ToArray(), 0, 0x02, .."0.00"u8.ToArray(), 0,
                        0x21, 0, 0x02, 0x22, 0xE0, 0x23, 0x04, 0xC4, 0xB4, 0x00, 0x40, (byte)channels, 0x41, 2, 0x00]);
                    break;
                case 0x80: Divider = v & 0xFFFFFF; break;
                case 0x81: ReadCount = (int)(((v & 0xFFFF) + 1) * 4); break;
                case 0x83: ReadCount = (int)((v + 1) * 4); break;
                case 0xC0: TriggerMask = v; break;
                case 0xC1: TriggerValues = v; break;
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
