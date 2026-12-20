using LogicAnalyzer.Core;
using LogicAnalyzer.Core.Devices;

namespace LogicAnalyzer.Tests;

/// <summary>Schritt 3: lange Aufnahmen im Gerät halten, Übersicht zuerst, Daten in Stücken mit Prüfsumme.</summary>
public class ReadoutTests
{
    // D7 schaltet alle 1000 Samples um, D0 zählt mit
    private static ushort Signal(int i) => (ushort)((i / 1000 % 2) << 7 | i & 1);

    private static async Task<(SumpDevice Dev, FakeSumpStream Fake, DeviceInfo Info)> Connect()
    {
        var fake = new FakeSumpStream(8, Signal) { Readout = true };
        var dev = new SumpDevice(fake, "Test");
        var info = await dev.ConnectAsync(CancellationToken.None);
        return (dev, fake, info);
    }

    [Fact]
    public void Crc32_wie_zlib() => Assert.Equal(0xCBF43926u, SumpProtocol.Crc32("123456789"u8));

    [Fact]
    public async Task Verbinden_meldet_Tief_Modus()
    {
        var (dev, _, info) = await Connect();
        await using var _d = dev;
        Assert.True(info.Readout);
        Assert.Equal(2_000_000, info.DeepSamples);
        Assert.Equal(32e6, info.DeepMaxRate);
        Assert.Equal(95_000, info.MaxSamples); // knapp unter dem gemeldeten schnellen Speicher
        Assert.True(info.Allows(80e6, 50_000));
        Assert.True(info.Allows(25e6, 2_000_000));
        Assert.False(info.Allows(50e6, 500_000)); // zu schnell für den Tief-Modus
        Assert.False(info.Allows(1e6, 3_000_000));
    }

    [Fact]
    public async Task Alte_Firmware_ohne_Auslesen()
    {
        var fake = new FakeSumpStream(8, Signal); // versteht 0xE0 nicht
        await using var dev = new SumpDevice(fake, "Test");
        var info = await dev.ConnectAsync(CancellationToken.None);
        Assert.False(info.Readout);
        Assert.Equal(0, info.DeepSamples);
    }

    [Fact]
    public async Task Lange_Aufnahme_mit_Vorlauf_kommt_vollstaendig()
    {
        var (dev, fake, _) = await Connect();
        await using var _d = dev;
        Capture? preview = null;
        var s = new CaptureSettings(500_000, 10e6, TriggerChannel: 7, PreTriggerSamples: 300_000) { Preview = p => preview = p };
        var cap = await dev.CaptureAsync(s, null, CancellationToken.None);
        Assert.Contains(fake.Lines, l => l.StartsWith("hold 500000 300000 "));
        Assert.Equal(500_000, cap.Length);
        Assert.Equal(300_000, cap.TriggerIndex); // Vorlauf über die alte Grenze von 262 k Samples
        Assert.Equal(10e6, cap.SampleRate);
        for (int i = 0; i < cap.Length; i += 997) Assert.Equal(Signal(i), cap.Samples[i]);
        Assert.Equal(500_000 / (SumpDevice.ChunkBytes), fake.RawRequests - 1); // 16 Stücke à 32 KB
        // Übersicht: gleich lang, jeder D7-Wechsel sichtbar
        Assert.NotNull(preview);
        Assert.True(preview!.IsPreview);
        Assert.Equal(cap.Duration, preview.Duration, 6);
        Assert.Equal(cap.Edges(7).Length, preview.Edges(7).Length);
        Assert.Equal(300_000 / cap.Duration / 10e6, preview.TriggerIndex / preview.Duration / preview.SampleRate, 2);
    }

    [Fact]
    public async Task Gestoertes_Stueck_wird_einzeln_neu_geholt()
    {
        var (dev, fake, _) = await Connect();
        await using var _d = dev;
        fake.CorruptChunks = 2;
        var cap = await dev.CaptureAsync(new CaptureSettings(200_000, 5e6), null, CancellationToken.None);
        Assert.Equal(1, fake.Captures); // nicht neu aufgenommen
        Assert.Equal((200_000 + SumpDevice.ChunkBytes - 1) / SumpDevice.ChunkBytes + 2, fake.RawRequests);
        for (int i = 0; i < cap.Length; i += 501) Assert.Equal(Signal(i), cap.Samples[i]);
    }

    [Fact]
    public async Task Kurze_Aufnahme_kommt_direkt()
    {
        var (dev, fake, _) = await Connect();
        await using var _d = dev;
        var cap = await dev.CaptureAsync(new CaptureSettings(20_000, 50e6, TriggerChannel: 7, PreTriggerSamples: 5_000), null, CancellationToken.None);
        Assert.Equal(0, fake.RawRequests);
        Assert.Equal(20_000, cap.Length);
        Assert.Equal(5_000, cap.TriggerIndex);
        for (int i = 0; i < cap.Length; i += 333) Assert.Equal(Signal(i), cap.Samples[i]);
    }

    [Fact]
    public void Zeitbasis_beachtet_Grenzrate_des_Tief_Modus()
    {
        var info = new DeviceInfo("x", 8, 80e6, 100_000, DeepSamples: 2_000_000, DeepMaxRate: 32e6, Readout: true);
        double[] rates = [1e6, 2e6, 5e6, 10e6, 20e6, 25e6, 50e6, 80e6];
        Assert.Equal((80e6, 80_000), TimeBase.Choose(100e-6, 2_000_000, rates, allowed: info.Allows));  // schnell
        Assert.Equal((25e6, 1_250_000), TimeBase.Choose(5e-3, 2_000_000, rates, allowed: info.Allows)); // tief, höchstens 25 MHz
        Assert.Equal((2e6, 2_000_000), TimeBase.Choose(100e-3, 2_000_000, rates, allowed: info.Allows));
    }

    [Fact]
    public void Lauflaenge_hin_und_zurueck()
    {
        var rnd = new Random(1);
        foreach (int bps in new[] { 1, 2 })
        {
            var data = new byte[50_000];
            for (int i = 0; i < data.Length; i += bps) // lange und kurze Abschnitte, auch Läufe über 127 und 16383
            {
                int run = rnd.Next(4) == 0 ? rnd.Next(1, 40_000) : rnd.Next(1, 5);
                byte v = (byte)rnd.Next(256);
                for (int k = 0; k < run * bps && i + k < data.Length; k++) data[i + k] = v;
                i += (run - 1) * bps;
            }
            var packed = SumpProtocol.RunLengthEncode(data, bps);
            Assert.Equal(data, SumpProtocol.RunLengthDecode(packed, data.Length, bps));
            Assert.Null(SumpProtocol.RunLengthDecode(packed, data.Length + bps, bps)); // zu kurz
            Assert.Null(SumpProtocol.RunLengthDecode(packed[..^1], data.Length, bps)); // abgeschnitten
        }
    }

    [Fact]
    public async Task Ruhiges_Signal_kommt_verdichtet()
    {
        static ushort Calm(int i) => (ushort)((i / 1000 % 2) << 7 | i / 333 % 2); // Takt auf D7, langsamer Takt auf D0
        var fake = new FakeSumpStream(8, Calm) { Readout = true, Level = 2 };
        await using var dev = new SumpDevice(fake, "Test");
        await dev.ConnectAsync(CancellationToken.None);
        var cap = await dev.CaptureAsync(new CaptureSettings(1_000_000, 10e6, TriggerChannel: 7, PreTriggerSamples: 400_000), null, CancellationToken.None);
        Assert.Equal(1_000_000, cap.Length);
        Assert.Equal(400_000, cap.TriggerIndex);
        for (int i = 0; i < cap.Length; i += 997) Assert.Equal(Calm(i), cap.Samples[i]);
        Assert.True(fake.RawWireBytes < 1_000_000 / 10, $"{fake.RawWireBytes} Byte über die Leitung");
        Assert.True(fake.RawRequests <= 8, $"{fake.RawRequests} Stücke"); // Stücke wachsen mit der Verdichtung
    }

    [Fact]
    public async Task Dichtes_Signal_kommt_roh_und_gestoertes_Stueck_neu()
    {
        // jedes Sample anders: Lauflänge wäre größer, die Firmware schickt roh
        var fake = new FakeSumpStream(16, i => (ushort)(i * 7919)) { Readout = true, Level = 2, CorruptChunks = 1 };
        await using var dev = new SumpDevice(fake, "Test");
        await dev.ConnectAsync(CancellationToken.None);
        var cap = await dev.CaptureAsync(new CaptureSettings(300_000, 5e6), null, CancellationToken.None);
        for (int i = 0; i < cap.Length; i += 331) Assert.Equal((ushort)(i * 7919), cap.Samples[i]);
        Assert.Equal(300_000L * 2, fake.RawWireBytes - SumpDevice.ChunkBytes); // ein Stück doppelt (gestört)
    }

    [Fact]
    public void Ladefolge_vom_Ausschnitt_nach_aussen()
    {
        var o = new LoadOrder(1000);
        Assert.Equal((0, 100), o.Next(100, null));
        Assert.Equal((600, 100), o.Next(100, 600)); // ab dem sichtbaren Teil
        o.Done(600, 400); // rechts alles da
        Assert.Equal((500, 100), o.Next(100, 600)); // dann links davon, von innen nach außen
        o.Done(500, 100);
        o.Done(0, 50);
        Assert.Equal((400, 100), o.Next(100, 600));
        o.Done(100, 300); // 400..500 fehlt noch
        Assert.Equal(150, o.Missing);
        Assert.Equal((400, 100), o.Next(100, 600));
        o.Done(400, 100);
        Assert.Equal((50, 50), o.Next(100, 600));
        o.Done(50, 50);
        Assert.False(o.Any);
    }

    [Fact]
    public async Task Sichtbarer_Ausschnitt_kommt_zuerst()
    {
        var (dev, fake, _) = await Connect();
        await using var _d = dev;
        var details = new List<(Capture Seg, double A, double B)>();
        int rawBeforeDetail = -1;
        var win = new ViewWindow(0.6, 0.6 + 2000 / 500_000.0, 2800); // 2000 Samples sichtbar: kommt roh
        var s = new CaptureSettings(500_000, 10e6, TriggerChannel: 7, PreTriggerSamples: 100_000)
        {
            Preview = _ => { },
            Window = () => details.Count == 0 ? win : win with { From = 0.1, To = 0.3 }, // danach weit herausgezoomt
            Detail = (c, a, b) => { if (details.Count == 0) rawBeforeDetail = fake.RawRequests; details.Add((c, a, b)); },
        };
        var cap = await dev.CaptureAsync(s, null, CancellationToken.None);
        // erst der Ausschnitt (vor jedem Stück), dann die Stücke ab dort
        Assert.Equal(1, rawBeforeDetail); // nur der Ausschnitt selbst (roh, 2000 Samples)
        var rawLines = fake.Lines.Where(l => l.StartsWith("raw ")).ToList();
        Assert.StartsWith("raw 1 300000 2000", rawLines[0]);
        Assert.StartsWith("raw 1 300000 ", rawLines[1]); // erstes Stück beginnt im Ausschnitt
        Assert.Equal(2, details.Count);
        var (seg, a0, b0) = details[0];
        Assert.Equal(0.6, a0, 9);
        Assert.Equal(2000, seg.Length);
        for (int i = 0; i < seg.Length; i++) Assert.Equal(Signal(300_000 + i), seg.Samples[i]);
        // zweiter Ausschnitt: zu groß für roh, kommt als feine Übersicht mit jedem D7-Wechsel
        var (ov, a1, b1) = details[1];
        Assert.True(ov.IsPreview);
        Assert.Equal(2 * 2800, ov.Length);
        Assert.Equal((0.1, 0.3), (a1, b1));
        Assert.InRange(ov.Edges(7).Length - cap.Edges(7).Count(e => e >= 50_000 && e < 150_000), -2, 2);
        // am Ende trotzdem alles, genau wie der Reihe nach geladen
        Assert.Equal(500_000, cap.Length);
        for (int i = 0; i < cap.Length; i++) Assert.Equal(Signal(i), cap.Samples[i]);
        Assert.Equal(100_000, cap.TriggerIndex);
    }

    [Fact]
    public void Kennung_meldet_Entwicklermodus()
    {
        const string j = "{\"device\":\"ESP32 Logic Analyzer\",\"name\":\"ESP32-LA-1\",\"serial\":\"S\",\"version\":\"0.4.0\",\"wifi\":\"off\"";
        Assert.Equal(1, DeviceIdentity.Parse(j + ",\"dev\":1}")!.Dev);
        Assert.DoesNotContain("Dev", DeviceIdentity.Parse(j + ",\"dev\":1}")!.Summary); // zeigt das Abzeichen
        Assert.Equal(0, DeviceIdentity.Parse(j + ",\"dev\":0}")!.Dev);
        Assert.Equal(-1, DeviceIdentity.Parse(j + "}")!.Dev); // ältere Firmware
        Assert.DoesNotContain("Dev", DeviceIdentity.Parse(j + "}")!.Summary);
    }

    [Fact]
    public async Task Ring_wird_fuer_lange_Aufnahme_vergroessert()
    {
        var fake = new FakeSumpStream(8, Signal) { Readout = true, Level = 2, DeepMax = 2_079_232, DeepMaxRing = 5_225_856 };
        await using var dev = new SumpDevice(fake, "Test");
        var info = await dev.ConnectAsync(CancellationToken.None);
        Assert.Equal(5_225_856, info.DeepSamples); // so viel geht mit dem größten Ring
        var small = await dev.CaptureAsync(new CaptureSettings(1_000_000, 10e6), null, CancellationToken.None);
        Assert.Empty(fake.RingRequests); // passt in den Ring, der da ist
        var cap = await dev.CaptureAsync(new CaptureSettings(5_000_000, 10e6, TriggerChannel: 7, PreTriggerSamples: 2_500_000), null, CancellationToken.None);
        Assert.Equal([5], fake.RingRequests);
        Assert.Equal(5_000_000, cap.Length);
        for (int i = 0; i < cap.Length; i += 4999) Assert.Equal(Signal(i), cap.Samples[i]);
        await dev.CaptureAsync(new CaptureSettings(3_000_000, 10e6), null, CancellationToken.None);
        Assert.Single(fake.RingRequests); // großer Ring bleibt
    }

    [Fact]
    public async Task Holdoff_geht_vor_dem_Start_ans_Geraet()
    {
        var fake = new FakeSumpStream(8, Signal) { Readout = true, Level = 2, Holdoff = true };
        await using var dev = new SumpDevice(fake, "Test");
        var info = await dev.ConnectAsync(CancellationToken.None);
        Assert.True(info.Holdoff);
        // Flanken-Trigger mit 50 ms Hold-off und ohne Vorlauf: „hoff“ kommt nach „hold“, der Vorlauf wird mindestens 4
        await dev.CaptureAsync(new CaptureSettings(100_000, 1e6, TriggerChannel: 0, HoldoffSeconds: 0.05), null, CancellationToken.None);
        int hold = fake.Lines.FindLastIndex(l => l.StartsWith("hold "));
        Assert.Equal("hoff 50000", fake.Lines[hold + 1]);
        Assert.Equal("4", fake.Lines[hold].Split(' ')[2]);
        // ohne Trigger, beim Text-Trigger und ohne Hold-off geht nichts ans Gerät
        fake.Lines.Clear();
        await dev.CaptureAsync(new CaptureSettings(100_000, 1e6, HoldoffSeconds: 0.05), null, CancellationToken.None);
        await dev.CaptureAsync(new CaptureSettings(100_000, 1e6, TriggerChannel: 0), null, CancellationToken.None);
        Assert.DoesNotContain(fake.Lines, l => l.StartsWith("hoff"));
        Assert.Equal(0, SumpDevice.HoldoffUs(new CaptureSettings(1, 1, 0, Text: new TextTrigger(0, 115200, [0x48]), HoldoffSeconds: 0.05), info));
        Assert.Equal(10_000_000, SumpDevice.HoldoffUs(new CaptureSettings(1, 1, 0, HoldoffSeconds: 60), info));
    }
}
