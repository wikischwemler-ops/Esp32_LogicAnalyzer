using System.Text;
using System.Text.Json;
using LogicAnalyzer.Core.Devices;

namespace LogicAnalyzer.Tests;

public class DeviceIdentityTests
{
    private const string Info =
        "{\"device\":\"ESP32 Logic Analyzer\",\"name\":\"ESP32-LA-600D\",\"serial\":\"1020BA71600C\",\"version\":\"0.2.0\",\"wifi\":\"home\",\"ssid\":\"Netz\",\"ip\":\"192.168.0.111\"}";

    /// <summary>Antwortet auf jeden geschriebenen Befehl mit einer festen Zeile, davor etwas Müll.</summary>
    private sealed class ReplyStream(string reply) : Stream
    {
        private readonly MemoryStream _out = new();
        public MemoryStream Written { get; } = new();
        public override int Read(byte[] buffer, int offset, int count) => _out.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count)
        {
            Written.Write(buffer, offset, count);
            long pos = _out.Position;
            _out.Seek(0, SeekOrigin.End);
            var bytes = Encoding.UTF8.GetBytes("\u0001xyLA:" + reply + "\n");
            _out.Write(bytes);
            _out.Position = pos;
        }
        public override bool CanRead => true; public override bool CanWrite => true; public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
    }

    [Fact] // F-GER-005
    public void Kennung_wird_gelesen()
    {
        var id = DeviceIdentity.Parse(Info)!;
        Assert.Equal("ESP32-LA-600D", id.Name);
        Assert.Equal("1020BA71600C", id.Serial);
        Assert.Equal("0.2.0", id.Version);
        Assert.Equal("ESP32-LA-600D · SN 1020BA71600C · FW 0.2.0", id.Summary);
    }

    [Fact] // F-GER-005
    public void Fremdes_Geraet_ist_kein_Logic_Analyzer()
    {
        Assert.Null(DeviceIdentity.Parse("{\"device\":\"Drucker\"}"));
        Assert.Null(DeviceIdentity.Parse("kein json"));
    }

    [Fact] // F-GER-005
    public void Befehl_geht_mit_0xE0_raus_und_Antwort_kommt_ohne_Vorsatz()
    {
        var s = new ReplyStream(Info);
        var reply = DeviceCommands.Send(s, "info", TimeSpan.FromSeconds(1));
        Assert.Equal(Info, reply);
        Assert.Equal([0xE0, (byte)'i', (byte)'n', (byte)'f', (byte)'o', (byte)'\n'], s.Written.ToArray());
    }

    [Fact] // F-GER-007
    public void WLAN_Befehl_maskiert_Sonderzeichen()
    {
        string cmd = DeviceCommands.WifiCommand("Mein \"Netz\"", "a\\b");
        Assert.StartsWith("wifi ", cmd);
        using var doc = JsonDocument.Parse(cmd[5..]);
        Assert.Equal("Mein \"Netz\"", doc.RootElement.GetProperty("ssid").GetString());
        Assert.Equal("a\\b", doc.RootElement.GetProperty("pass").GetString());
        Assert.DoesNotContain('\n', cmd);
    }

    [Fact] // F-GER-007
    public void Netzliste_und_Ergebnis()
    {
        var nets = DeviceCommands.ParseNetworks("{\"nets\":[{\"ssid\":\"A\",\"rssi\":-50,\"lock\":true},{\"ssid\":\"B\",\"rssi\":-80,\"lock\":false}]}");
        Assert.Equal(2, nets.Count);
        Assert.Equal(new WifiNetwork("B", -80, false), nets[1]);
        Assert.Empty(DeviceCommands.ParseNetworks(null));
        Assert.True(DeviceCommands.IsOk("{\"ok\":true}"));
        Assert.False(DeviceCommands.IsOk("{\"ok\":false,\"error\":\"x\"}"));
    }
}
