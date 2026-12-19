using System.Diagnostics;
using System.Text;
using LogicAnalyzer.Core;
using LogicAnalyzer.Core.Decoders;
using LogicAnalyzer.Core.Devices;
using LogicAnalyzer.Core.Files;

namespace LogicAnalyzer.Tests;

public class SumpTests
{
    [Fact] // F-GER-002
    public async Task Verbinden_liest_Kennung_und_Metadaten()
    {
        var fake = new FakeSumpStream(8, i => (ushort)i);
        await using var dev = new SumpDevice(fake, "Test");
        var info = await dev.ConnectAsync(CancellationToken.None);
        Assert.Equal("ESP32", info.Name);
        Assert.Equal(8, info.Channels);
        Assert.Equal(80_000_000, info.MaxSampleRate);
        Assert.Equal(140_000, info.MaxSamples);
    }

    [Fact] // Öffnen des Ports startet das Board neu: erst Startmeldungen, dann Stille, dann die Kennung
    public async Task Verbinden_wartet_auf_Neustart_des_Boards()
    {
        var fake = new FakeSumpStream(8, i => (ushort)i) { BootingQueries = 3 };
        await using var dev = new SumpDevice(fake, "Test");
        var info = await dev.ConnectAsync(CancellationToken.None);
        Assert.Equal("ESP32", info.Name);
    }

    [Fact]
    public async Task Verbinden_gibt_nach_Wartezeit_auf()
    {
        var fake = new FakeSumpStream(8, i => (ushort)i) { BootingQueries = int.MaxValue };
        await using var dev = new SumpDevice(fake, "Test") { IdTimeout = TimeSpan.FromSeconds(1) };
        var e = await Assert.ThrowsAnyAsync<DeviceException>(() => dev.ConnectAsync(CancellationToken.None));
        Assert.Contains("ets", e.Message);
    }

    [Fact] // Herauszoomen über die Aufnahme hinaus: länger aufnehmen, solange der UART lesbar bleibt
    public void Herauszoomen_verlaengert_die_Aufnahme()
    {
        double[] steps = [200e-6, 500e-6, 1e-3, 2e-3, 5e-3, 10e-3], rates = [100e3, 500e3, 1e6, 2e6, 10e6];
        int[] mem = [20_000, 50_000];
        double need = 115200 * 5;
        Assert.Equal((500e-6, 20_000), TimeBase.Longer(200e-6, 20_000, steps, mem, rates, need));
        Assert.Equal((2e-3, 20_000), TimeBase.Longer(1e-3, 20_000, steps, mem, rates, need));
        Assert.Equal((5e-3, 50_000), TimeBase.Longer(2e-3, 20_000, steps, mem, rates, need)); // mehr Speicher statt zu wenig Rate
        Assert.Null(TimeBase.Longer(5e-3, 50_000, steps, mem, rates, need));
        Assert.Equal((10e-3, 20_000), TimeBase.Longer(5e-3, 20_000, steps, mem, rates, 0)); // ohne Dekoder frei
        Assert.Null(TimeBase.Longer(10e-3, 20_000, steps, mem, rates, 0));
    }

    [Theory]
    [InlineData("World", "576F726C64")]
    [InlineData(@"7\r\n", "370D0A")]
    [InlineData(@"\x00A\\", "00415C")]
    [InlineData("", null)]
    [InlineData(@"\q", null)]
    [InlineData(@"a\", null)]
    public void Triggertext_wird_gelesen(string text, string? hex) =>
        Assert.Equal(hex, TextTrigger.Parse(text) is { } b ? Convert.ToHexString(b) : null);

    [Fact] // verlorene Bytes: nicht bis zum Trigger-Zeitlimit hängen, sondern gleich neu aufnehmen
    public async Task Verlorene_Bytes_werden_schnell_bemerkt_und_wiederholt()
    {
        var fake = new FakeSumpStream(16, i => (ushort)(i & 1)) { LossyCaptures = 2 };
        await using var dev = new SumpDevice(fake, "Test") { StallTimeout = TimeSpan.FromMilliseconds(100) };
        await dev.ConnectAsync(default);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var cap = await dev.CaptureAsync(new CaptureSettings(1000, 1e6, TimeoutSeconds: 3600), null, default);
        Assert.Equal(1000, cap.Length);
        Assert.Equal(3, fake.Captures);
        Assert.True(sw.Elapsed.TotalSeconds < 5);
    }

    [Theory]
    [InlineData("72 6C 64", "726C64")]
    [InlineData("726c64", "726C64")]
    [InlineData("0x72, 0x6C,0x64", "726C64")]
    [InlineData("d a", "0D0A")]
    [InlineData("", null)]
    [InlineData("rld", null)]
    [InlineData("72 6C6", null)]
    public void Triggertext_als_Hex_wird_gelesen(string text, string? hex) =>
        Assert.Equal(hex, TextTrigger.ParseHex(text) is { } b ? Convert.ToHexString(b) : null);

    [Fact] // Umschalten Text <-> Hex und Kopieren aus dem Paket ändern die Zeichenfolge nie
    public void Triggertext_bleibt_beim_Umschalten_gleich()
    {
        for (int start = 0; start < 256; start += 32)
        {
            var b = Enumerable.Range(start, 32).Select(i => (byte)i).ToArray();
            Assert.Equal(b, TextTrigger.Parse(TextTrigger.FormatText(b)));
            Assert.Equal(b, TextTrigger.ParseHex(TextTrigger.FormatHex(b)));
        }
        Assert.Equal("72 6C 64", TextTrigger.FormatHex("rld"u8.ToArray()));
        Assert.Equal(@"7\r\n", TextTrigger.FormatText("7\r\n"u8.ToArray()));
    }

    [Theory] // beginnt die Aufnahme mitten im Satz, müssen Trigger und Zeichen trotzdem stimmen
    [InlineData(0.0)]
    [InlineData(0.37)]
    [InlineData(0.52)]
    [InlineData(0.81)]
    public void Triggertext_wird_mitten_im_Satz_gefunden(double cut)
    {
        const double rate = 2e6, baud = 115200;
        var w = new SignalWriter(new ushort[20_000], rate);
        // lückenlos gesendet wie vom Hardware-UART
        double bit = rate / baud, t = 1000;
        w.Set(0, 0, 20_000, true);
        const string text = "Hello World, this is packet 7\r\n";
        foreach (char ch in text)
        {
            w.Set(0, (long)t, (long)(t + bit), false);
            for (int i = 0; i < 8; i++) w.Set(0, (long)(t + (1 + i) * bit), (long)(t + (2 + i) * bit), (ch >> i & 1) != 0);
            w.Set(0, (long)(t + 9 * bit), (long)(t + 10 * bit), true);
            t += 10 * bit;
        }
        int from = (int)(cut * 3000);
        var cap = new Capture(w.Samples[from..], rate, 8, 0);
        var trig = new TextTrigger(0, baud, TextTrigger.Parse("packet 7")!);
        int at = trig.Find(cap);
        Assert.Equal(1000 + 21 * 10 * bit - from, at, 2.0);
        Assert.Equal(-1, (trig with { Pattern = TextTrigger.Parse("packet 8")! }).Find(cap));

        var part = TextTrigger.Crop(cap, at, 600, 4000);
        Assert.Equal(600, part.TriggerIndex);
        var uart = DecoderInstance.Auto(new UartDecoder());
        uart.Options["baud"] = "115200"; uart.Options["format"] = "ascii";
        uart.Run(part);
        string read = string.Concat(uart.Result.Select(a => a.Text.Trim('\''))); 
        Assert.Contains("packet 7", read);
        Assert.Contains(uart.Result, a => Math.Abs(a.Start - 600) <= 1);
    }

    [Fact] // Firmware ohne Text-Trigger bekommt die neuen Befehle nie
    public void Texttrigger_Befehle_nur_wenn_die_Firmware_sie_kennt()
    {
        var s = new CaptureSettings(1000, 1e6, 0, false, 1, 100, new TextTrigger(0, 115200, "World"u8.ToArray()));
        var with = SumpProtocol.CaptureCommands(s, 16, textTrigger: true);
        Assert.Contains(with, c => c.SequenceEqual(SumpProtocol.Long(SumpProtocol.SetTextBaud, 115200)));
        Assert.Contains(with, c => c.SequenceEqual(new byte[] { 0xD1, 3, (byte)'W', (byte)'o', (byte)'r' }));
        Assert.Contains(with, c => c.SequenceEqual(new byte[] { 0xD1, 2, (byte)'l', (byte)'d', 0 }));
        Assert.Equal(SumpProtocol.Arm, with[^1][0]);
        Assert.DoesNotContain(SumpProtocol.CaptureCommands(s, 16), c => c[0] is 0xD0 or 0xD1);
        Assert.Contains(SumpProtocol.CaptureCommands(s with { Text = null }, 16, true), c => c.SequenceEqual(SumpProtocol.Long(0xD0, 0)));
    }

    [Fact] // Datenpaket steht unter dem Signal, aus dem es stammt
    public void Ergebniszeile_gehoert_zu_ihrem_Kanal()
    {
        foreach (var d in DecoderRegistry.All)
        {
            Assert.Equal(d.Rows.Length, d.RowChannels.Length);
            Assert.All(d.RowChannels, k => Assert.Contains(d.Channels, c => c.Key == k));
        }
        var spi = DecoderInstance.Auto(new SpiDecoder());
        Assert.Equal(-1, spi.RowChannel(0)); // noch nicht gefunden
        spi.Channels["mosi"] = 4; spi.Channels["miso"] = -1;
        Assert.Equal(4, spi.RowChannel(0));
        Assert.Equal(-1, spi.RowChannel(1));
    }

    [Fact] // 16-Kanal-Firmware: die App zeigt nur D0 bis D7
    public async Task Nur_die_ersten_acht_Kanaele()
    {
        await using var dev = new FirstChannels(new SumpDevice(new FakeSumpStream(16, i => (ushort)(i * 7)), "Test"), 8);
        Assert.Equal(8, (await dev.ConnectAsync(CancellationToken.None)).Channels);
        var cap = await dev.CaptureAsync(new CaptureSettings(1000, 10_000_000, TriggerChannel: 3), null, CancellationToken.None);
        Assert.Equal(8, cap.ChannelCount);
        for (int i = 0; i < 1000; i++) Assert.Equal((ushort)(i * 7 & 0xFF), cap.Samples[i]);
    }

    [Theory] // F-AUF-001/002/004
    [InlineData(8)]
    [InlineData(16)]
    public async Task Aufnahme_kommt_in_richtiger_Reihenfolge(int channels)
    {
        var fake = new FakeSumpStream(channels, i => (ushort)(i * 7));
        await using var dev = new SumpDevice(fake, "Test");
        await dev.ConnectAsync(CancellationToken.None);
        var cap = await dev.CaptureAsync(new CaptureSettings(1000, 10_000_000, TriggerChannel: 3, TriggerRising: false), null, CancellationToken.None);
        Assert.Equal(1000, cap.Length);
        Assert.Equal(9u, fake.Divider);
        Assert.Equal(10_000_000, cap.SampleRate);
        Assert.Equal(8u, fake.TriggerMask);
        Assert.Equal(0u, fake.TriggerValues);
        ushort mask = (ushort)(channels > 8 ? 0xFFFF : 0xFF);
        for (int i = 0; i < 1000; i++) Assert.Equal((ushort)(i * 7 & mask), cap.Samples[i]);
    }

    [Fact]
    public void Grosse_Sampleanzahl_nutzt_Befehl_0x83()
    {
        var cmds = SumpProtocol.CaptureCommands(new CaptureSettings(1_000_000, 10e6), 8);
        Assert.Contains(cmds, c => c[0] == 0x83);
        Assert.DoesNotContain(cmds, c => c[0] == 0x81);
        Assert.Equal(0x01, cmds[^1][0]);
    }

    [Fact] // Vorlauf: delayCount (obere 16 Bit von 0x81) = Samples nach dem Trigger
    public void Vorlauf_wird_als_Delay_gesendet()
    {
        var cmds = SumpProtocol.CaptureCommands(new CaptureSettings(20000, 1e6, 10, false, 1, PreTriggerSamples: 2000), 16);
        var rd = cmds.Single(c => c[0] == 0x81);
        uint v = BitConverter.ToUInt32(rd, 1);
        Assert.Equal(20000u / 4 - 1, v & 0xFFFF);          // readCount
        Assert.Equal(18000u / 4 - 1, v >> 16);              // delayCount = 20000 - 2000
        var ohne = SumpProtocol.CaptureCommands(new CaptureSettings(20000, 1e6, -1, true, 1, PreTriggerSamples: 2000), 16);
        uint w = BitConverter.ToUInt32(ohne.Single(c => c[0] == 0x81), 1);
        Assert.Equal(w & 0xFFFF, w >> 16);                   // ohne Trigger kein Vorlauf
    }

    [Fact] // ältere Firmware ohne "-pre" in der Version: kein Vorlauf senden, Trigger bleibt am Anfang
    public async Task Ohne_Vorlauf_Firmware_bleibt_Trigger_am_Anfang()
    {
        var fake = new FakeSumpStream(16, i => 0);
        await using var dev = new SumpDevice(fake, "Test");
        var info = await dev.ConnectAsync(CancellationToken.None);
        Assert.False(info.PreTrigger);
        var cap = await dev.CaptureAsync(new CaptureSettings(1000, 1e6, 3, false, 1, PreTriggerSamples: 200), null, CancellationToken.None);
        Assert.Equal(0, cap.TriggerIndex);
    }

    [Fact] // Demo-Gerät verhält sich wie die Hardware: Flanke genau am Ende des Vorlaufs
    public async Task Demo_Trigger_liegt_hinter_dem_Vorlauf()
    {
        await using var dev = new DemoDevice();
        await dev.ConnectAsync(CancellationToken.None);
        var cap = await dev.CaptureAsync(new CaptureSettings(100_000, 10e6, 0, false, 1, PreTriggerSamples: 5000), null, CancellationToken.None);
        Assert.Equal(5000, cap.TriggerIndex);
        Assert.True(cap.Bit(0, 4999));
        Assert.False(cap.Bit(0, 5000));
    }

    [Fact] // F-GER-003
    public void Entpacken_4_8_16_Kanaele()
    {
        Assert.Equal([0x2, 0x1, 0x4, 0x3], SamplePacking.Unpack([0x12, 0x34], 4, 4));
        Assert.Equal([0x12, 0x34], SamplePacking.Unpack([0x12, 0x34], 8, 2));
        Assert.Equal([0x3412], SamplePacking.Unpack([0x12, 0x34], 16, 1));
    }

    [Fact] // lange Aufnahmen über WLAN: Firmware meldet den Tief-Modus
    public void Websocket_Tief_Modus_und_Ringgroesse()
    {
        Assert.Equal((2_101_000L, 5_270_000L, 32e6), WsProtocol.ParseDeep("{\"rowID\":\"dep00\",\"rowVal\":\"2101000\",\"rowMax\":\"5270000\",\"rowMin\":\"32000000\"}"));
        Assert.Null(WsProtocol.ParseDeep("{\"rowID\":\"smp00\",\"rowVal\":\"1000\"}"));
        Assert.Null(WsProtocol.ParseDeep("Samples transfer done"));
        Assert.Equal(1, SumpDevice.RingMegabytes(500_000, 8));
        Assert.Equal(5, SumpDevice.RingMegabytes(5_000_000, 8));
        Assert.Equal(4, SumpDevice.RingMegabytes(2_000_000, 16));
    }

    [Fact]
    public void Websocket_Nachrichten_fuer_Aufnahme()
    {
        var m = WsProtocol.CaptureMessages(new CaptureSettings(5000, 2e6, 0, false, 10), 8, 4);
        Assert.Contains("{\"rowID\":\"smp00\",\"rowVal\":\"5000\"}", m);
        Assert.Contains("{\"rowID\":\"trg00\",\"rowVal\":\"4\"}", m);
        Assert.Contains("{\"rowID\":\"edg00\",\"rowVal\":\"2\"}", m);
        Assert.Equal("endcfg", m[^1]);
        Assert.DoesNotContain(m, x => x.Contains("pre00")); // ältere Firmware kennt keinen Vorlauf
        // Firmware 0.3: Vorlauf und kurze Wartezeit gehen mit
        var n = WsProtocol.CaptureMessages(new CaptureSettings(5000, 2e6, 0, false, 10, PreTriggerSamples: 2500, TimeoutMs: 100), 8, 4, preTrigger: true);
        Assert.Contains("{\"rowID\":\"pre00\",\"rowVal\":\"2500\"}", n);
        Assert.Contains("{\"rowID\":\"tmm00\",\"rowVal\":\"100\"}", n);
        Assert.Equal("endcfg", n[^1]);
        // beide Flanken: über WLAN Flankenart 3
        var both = WsProtocol.CaptureMessages(new CaptureSettings(5000, 2e6, 0, TriggerBoth: true), 8, 4, preTrigger: true);
        Assert.Contains("{\"rowID\":\"edg00\",\"rowVal\":\"3\"}", both);
        // über USB (SUMP): dasselbe Bit in Maske B
        var cmds = SumpProtocol.CaptureCommands(new CaptureSettings(4000, 1e6, 2, TriggerBoth: true), 8);
        Assert.Contains(cmds, c => c[0] == SumpProtocol.TriggerMask1 && c[1] == 0x04);
        var one = SumpProtocol.CaptureCommands(new CaptureSettings(4000, 1e6, 2), 8);
        Assert.Contains(one, c => c[0] == SumpProtocol.TriggerMask1 && c[1] == 0);
        // ohne Trigger kein Vorlauf
        Assert.Equal(0, WsProtocol.PreTrigger(new CaptureSettings(5000, 2e6, -1, PreTriggerSamples: 2500), -1));
        var p = WsProtocol.Parse("{\"rowID\":\"smp00\",\"rowVal\":\"140000\"}");
        Assert.Null(p.Hdr);
        Assert.Equal("140000", p.Val);
    }
}

public class DecoderTests
{
    private static DecoderInstance Make(string id, Dictionary<string, int> ch, Dictionary<string, string>? opt = null)
    {
        var d = new DecoderInstance(DecoderRegistry.Find(id)!);
        foreach (var kv in ch) d.Channels[kv.Key] = kv.Value;
        if (opt != null) foreach (var kv in opt) d.Options[kv.Key] = kv.Value;
        return d;
    }

    [Theory] // F-DEK-002
    [InlineData(115200, 10e6)]
    [InlineData(9600, 1e6)]
    [InlineData(1_000_000, 16e6)]
    public void Uart_dekodiert_Text(int baud, double rate)
    {
        var w = new SignalWriter(new ushort[(int)(rate / baud * 12 * 8) + 1000], rate);
        w.Uart(0, 200, baud, Encoding.ASCII.GetBytes("Hallo"));
        var d = Make("uart", new() { ["rx"] = 0 }, new() { ["baud"] = baud.ToString(), ["format"] = "ascii" });
        d.Run(new Capture(w.Samples, rate, 8));
        Assert.Null(d.Error);
        Assert.Equal("'H' 'a' 'l' 'l' 'o'", string.Join(" ", d.Result.Select(a => a.Text)));
    }

    [Theory] // Baudrate automatisch erkennen
    [InlineData(115200, 10e6)]
    [InlineData(9600, 1e6)]
    [InlineData(57600, 4e6)]
    [InlineData(1_000_000, 16e6)]
    public void Uart_erkennt_Baudrate_selbst(int baud, double rate)
    {
        var w = new SignalWriter(new ushort[(int)(rate / baud * 14 * 12) + 1000], rate);
        w.Uart(0, 200, baud, Encoding.ASCII.GetBytes("Hallo ESP32"));
        var inst = Make("uart", new() { ["rx"] = 0 }, new() { ["baud"] = "auto", ["format"] = "ascii" });
        inst.Run(new Capture(w.Samples, rate, 8));
        Assert.Null(inst.Error);
        Assert.Equal("'H' 'a' 'l' 'l' 'o' ' ' 'E' 'S' 'P' '3' '2'", string.Join(" ", inst.Result.Select(a => a.Text)));
        Assert.Equal(baud, UartDecoder.DetectBaud(new Capture(w.Samples, rate, 8), 0));
    }

    [Fact] // Kanal und Baudrate ohne Vorgabe finden
    public void Uart_findet_Kanal_und_Baudrate_selbst()
    {
        var w = new SignalWriter(new ushort[(int)(1e6 / 9600 * 14 * 8) + 1000], 1e6);
        w.Uart(5, 200, 9600, Encoding.ASCII.GetBytes("Hi ESP"));
        for (int i = 0; i < w.Samples.Length; i += 700) w.Samples[i] |= 1 << 2; // Störer auf Kanal 2
        var inst = Make("uart", new() { ["rx"] = DecoderInstance.AutoChannel }, new() { ["format"] = "ascii" });
        inst.Run(new Capture(w.Samples, 1e6, 8));
        Assert.Null(inst.Error);
        Assert.Equal(5, inst.Effective["rx"]);
        Assert.Equal("'H' 'i' ' ' 'E' 'S' 'P'", string.Join(" ", inst.Result.Select(a => a.Text)));
        Assert.Equal("D5 · 9600 Bd", inst.Summary);
    }

    [Fact] // alle drei Protokolle finden ihre Kanäle in der Demo-Aufnahme selbst
    public void Demo_Protokolle_werden_automatisch_gefunden()
    {
        var cap = new DemoDevice().CaptureAsync(new CaptureSettings(100_000, 10e6), null, default).Result;
        DecoderInstance Auto(string id)
        {
            var d = DecoderRegistry.Find(id)!;
            var inst = new DecoderInstance(d);
            foreach (var c in d.Channels) inst.Channels[c.Key] = DecoderInstance.AutoChannel;
            inst.Run(cap);
            Assert.Null(inst.Error);
            return inst;
        }
        var uart = Auto("uart");
        Assert.Equal(0, uart.Effective["rx"]);
        var i2c = Auto("i2c");
        Assert.Equal((1, 2), (i2c.Effective["scl"], i2c.Effective["sda"]));
        Assert.Contains(i2c.Result, a => a.Text == "Addr 0x3C W");
        var spi = Auto("spi");
        Assert.Equal((3, 4, 5, 6), (spi.Effective["clk"], spi.Effective["mosi"], spi.Effective["miso"], spi.Effective["cs"]));
        Assert.Equal("0x9F 0x00 0x00", string.Join(" ", spi.Result.Where(a => a.Row == 0).Select(a => a.Text)));
        Assert.Equal("0xFF 0xEF 0x40", string.Join(" ", spi.Result.Where(a => a.Row == 1).Select(a => a.Text)));
        Assert.EndsWith("Mode 0", spi.Summary);
    }

    [Fact] // wie am echten ESP32: UART auf D10 (und als Kopie auf D0), 1-kHz-Takt auf D9
    public void Takt_wird_nicht_als_Uart_erkannt()
    {
        const double rate = 1e6;
        var w = new SignalWriter(new ushort[30_000], rate);
        w.Clock(9, 1000);
        w.Uart(10, 5000, 115200, Encoding.ASCII.GetBytes("Hallo ESP32\r\n"));
        for (int i = 0; i < w.Samples.Length; i++) if ((w.Samples[i] >> 10 & 1) != 0) w.Samples[i] |= 1; // Brücke D10 -> D0
        var cap = new Capture(w.Samples, rate, 16);
        var uart = new DecoderInstance(new UartDecoder());
        uart.Channels["rx"] = DecoderInstance.AutoChannel;
        uart.Exclude.UnionWith([0, 10]); // beide UART-Leitungen schon vergeben
        uart.Run(cap);
        Assert.NotNull(uart.Error); // D9 (Takt) darf nicht als UART gelten
        var spi = new DecoderInstance(new SpiDecoder());
        foreach (var c in spi.Decoder.Channels) spi.Channels[c.Key] = DecoderInstance.AutoChannel;
        spi.Run(cap);
        Assert.NotNull(spi.Error); // UART-Kopie ist kein SPI
    }

    [Fact] // getriggerte Aufnahme beginnt genau im Startbit des ersten Zeichens
    public void Uart_dekodiert_erstes_Zeichen_ab_Trigger()
    {
        var w = new SignalWriter(new ushort[20_000], 1e6);
        w.Uart(3, 500, 115200, Encoding.ASCII.GetBytes("Hallo"));
        var cut = w.Samples[500..]; // Trigger auf die fallende Flanke bei Sample 500
        var inst = new DecoderInstance(new UartDecoder());
        inst.Channels["rx"] = DecoderInstance.AutoChannel;
        inst.Run(new Capture(cut, 1e6, 8, triggerIndex: 0));
        Assert.Null(inst.Error);
        Assert.Equal("Hallo", string.Concat(inst.Result.Select(a => a.Text.Split('\'')[1])));
    }

    [Fact] // Trigger auf steigende Flanke trifft mitten in ein Zeichen: der Dekoder findet den Zeichentakt wieder
    public void Uart_findet_Takt_wenn_Aufnahme_mitten_im_Zeichen_beginnt()
    {
        var w = new SignalWriter(new ushort[20_000], 1e6);
        w.Uart(3, 500, 115200, Encoding.ASCII.GetBytes("Hallo ESP32"));
        var cut = w.Samples[(500 + 35)..]; // 35 µs = mitten im ersten Zeichen, erste steigende Flanke
        var inst = new DecoderInstance(new UartDecoder());
        inst.Channels["rx"] = 3;
        inst.Run(new Capture(cut, 1e6, 8, triggerIndex: 0));
        string text = string.Concat(inst.Result.Where(a => a.Kind == AnnotationKind.Data).Select(a => a.Text.Split('\'')[1]));
        Assert.EndsWith("allo ESP32", text);
        Assert.DoesNotContain(inst.Result, a => a.Kind == AnnotationKind.Error);
    }

    [Theory] // zu grob abgetastet: lieber keine Baudrate als eine falsche
    [InlineData(40e3)]
    [InlineData(100e3)]
    [InlineData(200e3)]
    public void Uart_raet_keine_Baudrate_bei_zu_kleiner_Abtastrate(double rate)
    {
        const double fine = 10e6;
        var w = new SignalWriter(new ushort[200_000], fine);
        w.Uart(0, 1000, 115200, Encoding.ASCII.GetBytes("Hallo ESP32\r\n"));
        int step = (int)(fine / rate);
        var s = Enumerable.Range(0, w.Samples.Length / step).Select(i => w.Samples[i * step]).ToArray();
        var inst = new DecoderInstance(new UartDecoder());
        inst.Channels["rx"] = 0;
        inst.Run(new Capture(s, rate, 8));
        Assert.NotNull(inst.Error);
    }

    [Fact] // Dauertakt plus ein rauschender offener Eingang ist kein I²C
    public void Dauertakt_mit_Stoerimpulsen_ist_kein_I2c()
    {
        var w = new SignalWriter(new ushort[20_000], 1e6);
        w.Clock(9, 1000);
        var s = w.Samples;
        for (int i = 0; i < s.Length; i++) s[i] |= 1 << 14; // Ruhepegel high
        foreach (int g in new[] { 3200, 3260, 7700, 7720, 12210, 12290 })
            for (int i = g; i < g + 15; i++) s[i] &= unchecked((ushort)~(1 << 14)); // kurze Einbrüche
        var inst = new DecoderInstance(new I2cDecoder());
        inst.Channels["scl"] = DecoderInstance.AutoChannel;
        inst.Channels["sda"] = DecoderInstance.AutoChannel;
        inst.Run(new Capture(s, 1e6, 16));
        Assert.NotNull(inst.Error);
    }

    [Fact] // Dauerlauf: einmal gefundene Pins bleiben, auch wenn eine Aufnahme kein Paket enthält
    public void Auto_behaelt_Pins_bei_leerer_Aufnahme()
    {
        var w = new SignalWriter(new ushort[20_000], 1e6);
        w.Uart(3, 500, 115200, Encoding.ASCII.GetBytes("Hallo"));
        var inst = new DecoderInstance(new UartDecoder());
        inst.Channels["rx"] = DecoderInstance.AutoChannel;
        inst.Run(new Capture(w.Samples, 1e6, 8));
        Assert.Equal(3, inst.Effective["rx"]);
        var leer = new ushort[20_000];
        for (int i = 0; i < leer.Length; i++) leer[i] = 1 << 3; // Ruhepegel high, kein Paket
        inst.Run(new Capture(leer, 1e6, 8));
        Assert.Null(inst.Error);
        Assert.Empty(inst.Result);
        Assert.Equal(3, inst.Effective["rx"]);
    }

    /// <summary>Sendet wie die Testsignale der Firmware alle 500 ms „Hallo ESP32“ auf D10, dazu 1-kHz-Takt auf D9.</summary>
    private sealed class BurstDevice(bool sends) : ILogicDevice
    {
        public string DisplayName => "Test";
        public DeviceInfo? Info { get; } = new("Test", 16, 20e6, 130_000, PreTrigger: true);
        public Task<DeviceInfo> ConnectAsync(CancellationToken ct) => Task.FromResult(Info!);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<Capture> CaptureAsync(CaptureSettings s, IProgress<string>? progress, CancellationToken ct)
        {
            if (s.TriggerChannel == 10 && !sends) throw new NoDataException("kein Trigger");
            var w = new SignalWriter(new ushort[s.SampleCount], s.SampleRate);
            w.Clock(9, 1000);
            w.Set(10, 0, s.SampleCount, true); w.Set(1, 0, s.SampleCount, true);
            long start = s.TriggerChannel == 10 ? s.PreTriggerSamples : w.At(0.3);
            if (sends && start < s.SampleCount) w.Uart(10, start, 115200, Encoding.ASCII.GetBytes("Hallo ESP32\r\n"));
            return Task.FromResult(new Capture(w.Samples, s.SampleRate, 16, s.TriggerChannel >= 0 ? s.PreTriggerSamples : -1));
        }
    }

    [Fact] // ein 10-ms-Bild trifft den Text fast nie: der Suchlauf lauscht länger und triggert dann auf die Leitung
    public async Task Suchlauf_findet_seltenes_Uart_Paket()
    {
        var hit = await SignalSearch.FindAsync(new BurstDevice(sends: true), ["i2c", "spi", "uart"], new HashSet<int>(), null, default);
        Assert.NotNull(hit);
        Assert.Equal(10, hit.Channel);
        Assert.Equal("uart", hit.Decoder.Decoder.Id);
        Assert.Equal("D10 · 115200 Bd", hit.Decoder.Summary);
    }

    [Fact] // Dauertakt und ruhige Leitungen sind kein Fund
    public async Task Suchlauf_ohne_Paket_findet_nichts() =>
        Assert.Null(await SignalSearch.FindAsync(new BurstDevice(sends: false), ["i2c", "spi", "uart"], new HashSet<int>(), null, default));

    [Fact] // vom Nutzer festgelegte Pins bleiben, nur der Rest wird gesucht
    public void Spi_behaelt_festgelegte_Pins()
    {
        var cap = new DemoDevice().CaptureAsync(new CaptureSettings(100_000, 10e6), null, default).Result;
        var inst = new DecoderInstance(new SpiDecoder());
        inst.Channels["clk"] = 3; inst.Channels["mosi"] = 5; // MOSI/MISO vertauscht festgelegt
        inst.Channels["miso"] = DecoderInstance.AutoChannel; inst.Channels["cs"] = DecoderInstance.AutoChannel;
        inst.Run(cap);
        Assert.Null(inst.Error);
        Assert.Equal((3, 5, 4, 6), (inst.Effective["clk"], inst.Effective["mosi"], inst.Effective["miso"], inst.Effective["cs"]));
    }

    [Fact] // CLK invertiert = Ruhepegel high, Daten wechseln auf steigender Flanke -> Modus 2
    public void Spi_erkennt_Modus_aus_dem_Signal()
    {
        var w = new SignalWriter(new ushort[4000], 10e6);
        w.Spi(0, 1, 2, 3, 200, 1e6, [0xA5, 0x3C], [0x5A, 0xC3]);
        for (int i = 0; i < w.Samples.Length; i++) w.Samples[i] ^= 1; // CLK invertieren
        var cap = new Capture(w.Samples, 10e6, 8);
        Assert.Equal(2, SpiDecoder.DetectMode(cap, 0, 1, 2, 3));
        var inst = new DecoderInstance(new SpiDecoder());
        foreach (var c in inst.Decoder.Channels) inst.Channels[c.Key] = DecoderInstance.AutoChannel;
        inst.Run(cap);
        Assert.Null(inst.Error);
        Assert.Equal("0xA5 0x3C", string.Join(" ", inst.Result.Where(a => a.Row == 0).Select(a => a.Text)));
        Assert.Equal("0x5A 0xC3", string.Join(" ", inst.Result.Where(a => a.Row == 1).Select(a => a.Text)));
    }

    [Fact]
    public void Uart_meldet_Paritaetsfehler()
    {
        var w = new SignalWriter(new ushort[3000], 1e6);
        w.Uart(0, 100, 9600, [0x41], withParity: true, parityEven: false); // ungerade erzeugt
        var d = Make("uart", new() { ["rx"] = 0 }, new() { ["baud"] = "9600", ["parity"] = "gerade" });
        d.Run(new Capture(w.Samples, 1e6, 8));
        Assert.Single(d.Result);
        Assert.Equal(AnnotationKind.Error, d.Result[0].Kind);
    }

    [Fact] // F-DEK-003
    public void I2c_dekodiert_Schreibzugriff()
    {
        var w = new SignalWriter(new ushort[20000], 10e6);
        w.I2cWrite(1, 2, 500, 100_000, 0x3C, [0x00, 0xAF]);
        var d = Make("i2c", new() { ["scl"] = 1, ["sda"] = 2 });
        d.Run(new Capture(w.Samples, 10e6, 8));
        Assert.Null(d.Error);
        var texts = d.Result.Select(a => a.Text).ToList();
        Assert.Equal(["S", "Addr 0x3C W", "ACK", "Write 0x00", "ACK", "Write 0xAF", "ACK", "P"], texts);
    }

    [Fact] // F-DEK-004
    public void Spi_dekodiert_MOSI_und_MISO()
    {
        var w = new SignalWriter(new ushort[5000], 10e6);
        w.Spi(3, 4, 5, 6, 100, 1_000_000, [0x9F, 0x12], [0xFF, 0xEF]);
        var d = Make("spi", new() { ["clk"] = 3, ["mosi"] = 4, ["miso"] = 5, ["cs"] = 6 });
        d.Run(new Capture(w.Samples, 10e6, 8));
        Assert.Null(d.Error);
        Assert.Equal(["0x9F", "0x12"], d.Result.Where(a => a.Row == 0).Select(a => a.Text));
        Assert.Equal(["0xFF", "0xEF"], d.Result.Where(a => a.Row == 1).Select(a => a.Text));
    }

    [Fact] // F-DEK-007
    public void Zusatzzeilen_sind_aus_wenn_nicht_gewaehlt()
    {
        var w = new SignalWriter(new ushort[5000], 10e6);
        w.Spi(3, 4, 5, 6, 100, 1_000_000, [0x9F, 0x12], [0xFF, 0xEF]);
        var d = Make("spi", new() { ["clk"] = 3, ["mosi"] = 4, ["miso"] = 5, ["cs"] = 6 });
        d.Run(new Capture(w.Samples, 10e6, 8));
        Assert.False(d.HasExtraRows);
        Assert.Empty(d.Extra);
        Assert.Equal(["MOSI", "MISO"], d.RowNames);
        Assert.Equal(4, d.Result.Count);
    }

    [Fact] // F-DEK-007
    public void Spi_zeigt_Bits_und_Uebertragung()
    {
        var w = new SignalWriter(new ushort[5000], 10e6);
        w.Spi(3, 4, 5, 6, 100, 1_000_000, [0x9F, 0x12], [0xFF, 0xEF]);
        var d = Make("spi", new() { ["clk"] = 3, ["mosi"] = 4, ["miso"] = 5, ["cs"] = 6 }, new() { ["rows"] = "alle" });
        d.Run(new Capture(w.Samples, 10e6, 8));
        Assert.Null(d.Error);
        Assert.Equal(["MOSI", "MISO", "MOSI Bits", "MISO Bits", "MOSI Transfer", "MISO Transfer"], d.RowNames);
        Assert.Equal("1001111100010010", string.Concat(d.Extra.Where(a => a.Row == 2).Select(a => a.Text)));
        Assert.Equal("1111111111101111", string.Concat(d.Extra.Where(a => a.Row == 3).Select(a => a.Text)));
        Assert.Equal(["9F 12 (2)"], d.Extra.Where(a => a.Row == 4).Select(a => a.Text));
        Assert.Equal(["FF EF (2)"], d.Extra.Where(a => a.Row == 5).Select(a => a.Text));
        Assert.All(d.Extra, a => Assert.Equal(-1, a.Value)); // nichts davon ist ein Zeichen zum Markieren
        Assert.Equal(4, d.Result.Count); // Daten unverändert
    }

    [Fact] // SPI 1 MHz mit nur 2 MHz abgetastet: kein „kein Signal“, sondern ein klarer Hinweis auf die Abtastrate
    public void Zu_niedrige_Abtastrate_wird_gemeldet()
    {
        Capture Spi(double rate)
        {
            var w = new SignalWriter(new ushort[(int)(rate * 0.002)], rate);
            // ein Rahmen (Spi() setzt den Takt für die ganze Aufnahme zurück)
            w.Spi(0, 2, 5, 1, (long)(rate * 100e-6), 1_000_000, [0xA5, 0x5A, 0x07, 0xF8], [0xFF, 0xFF, 0xFF, 0xFF]);
            return new Capture(w.Samples, rate, 8);
        }
        var low = Spi(2e6);
        Assert.Equal(0, low.Undersampled(Enumerable.Range(0, 8)));
        Assert.NotNull(low.RateWarning(Enumerable.Range(0, 8)));
        // ein Dekoder, der nichts findet, nennt statt „kein Signal“ die Abtastrate
        var d = DecoderInstance.Auto(new I2cDecoder());
        d.Run(low);
        Assert.Empty(d.Result);
        Assert.Contains("2 MHz", d.RateWarning); // Text je nach Sprache
        Assert.Contains("D0", d.RateWarning);
        Assert.Contains("8 MHz", d.RateWarning);

        var ok = Spi(10e6);
        Assert.Null(ok.Undersampled(Enumerable.Range(0, 8)));
        d.Run(ok);
        Assert.Null(d.RateWarning); // findet weiter kein I²C, aber ohne Hinweis auf die Rate
        d = DecoderInstance.Auto(new SpiDecoder());
        d.Run(ok);
        Assert.Null(d.RateWarning);
        Assert.Null(d.Error);
        Assert.Equal(["0xA5", "0x5A", "0x07", "0xF8"], d.Result.Where(a => a.Row == 0).Select(a => a.Text));
    }

    [Fact] // Autoscale: 50 ms/div mit 1 M Speicher ergibt 2 MHz; für 8 MHz nötig geht es auf 10 ms/div (10 MHz)
    public void Autoscale_waehlt_schnell_genug_und_bleibt_dort()
    {
        double[] steps = [1e-6, 5e-6, 1e-5, 1e-4, 1e-3, 5e-3, 1e-2, 5e-2, 1e-1];
        double[] rates = [2e6, 5e6, 10e6, 20e6, 40e6];
        double RateAt(double perDiv) => TimeBase.Choose(perDiv, 1_000_000, rates)?.Rate ?? 0;
        Assert.Equal(2e6, RateAt(5e-2));
        Assert.Equal(1e-2, TimeBase.FastEnough(5e-2, steps, RateAt, 8e6)); // längste Stufe, die reicht
        Assert.Null(TimeBase.FastEnough(1e-2, steps, RateAt, 8e6)); // reicht schon
        // länger nur, solange die Rate reicht: kein Pendeln zurück auf 50 ms/div
        Assert.False(TimeBase.MeetsRate(5e-2, RateAt, 8e6));
        Assert.True(TimeBase.MeetsRate(5e-2, RateAt, 0)); // ohne Grenze frei
        // unerreichbare Grenze (80 MHz) wird auf das Mögliche gekappt und sperrt nicht alles
        double floor = TimeBase.ReachableFloor(80e6, steps, RateAt);
        Assert.Equal(40e6, floor);
        Assert.Equal(1e-3, TimeBase.FastEnough(5e-2, steps, RateAt, floor));
    }

    [Fact] // ein einzelner kurzer Störpuls oder ein langsames Signal ist kein Grund zur Warnung
    public void Abtastrate_Warnung_nur_bei_vielen_kurzen_Pegeln()
    {
        var w = new SignalWriter(new ushort[20000], 1e6);
        w.Uart(0, 100, 115200, System.Text.Encoding.ASCII.GetBytes("Hello World"));
        var c = new Capture(w.Samples, 1e6, 8);
        Assert.Null(c.Undersampled(Enumerable.Range(0, 8)));
        Assert.Null(c.RateWarning(Enumerable.Range(0, 8)));
    }

    [Fact] // F-DEK-007
    public void Uart_zeigt_Bits_und_Uebertragung()
    {
        var w = new SignalWriter(new ushort[2000], 1e6);
        w.Uart(0, 100, 115200, Encoding.ASCII.GetBytes("Hi"));
        var d = Make("uart", new() { ["rx"] = 0 }, new() { ["baud"] = "115200", ["rows"] = "alle" });
        d.Run(new Capture(w.Samples, 1e6, 8));
        Assert.Null(d.Error);
        Assert.Equal(["RX", "Bits", "Transfer"], d.RowNames);
        var bits = d.Extra.Where(a => a.Row == 1).Select(a => a.Text).ToList();
        // 'H' = 0x48, auf der Leitung LSB zuerst
        Assert.Equal(["Start", "0", "0", "0", "1", "0", "0", "1", "0", "Stop"], bits.Take(10));
        Assert.Equal(20, bits.Count);
        Assert.Equal(["\"Hi\" (2 B)"], d.Extra.Where(a => a.Row == 2).Select(a => a.Text));
    }

    [Fact] // F-DEK-007
    public void Uart_nur_Uebertragung_ohne_Bits()
    {
        var w = new SignalWriter(new ushort[2000], 1e6);
        w.Uart(0, 100, 115200, [0x01, 0xFF]);
        var d = Make("uart", new() { ["rx"] = 0 }, new() { ["baud"] = "115200", ["rows"] = "Daten + Übertragung" });
        d.Run(new Capture(w.Samples, 1e6, 8));
        Assert.Equal(["RX", "Transfer"], d.RowNames);
        Assert.Equal(["01 FF (2 B)"], d.Extra.Select(a => a.Text));
        Assert.All(d.Extra, a => Assert.Equal(1, a.Row));
    }

    [Fact] // F-DEK-007
    public void I2c_zeigt_Bits_und_Uebertragung()
    {
        var w = new SignalWriter(new ushort[20000], 10e6);
        w.I2cWrite(1, 2, 500, 100_000, 0x3C, [0x00, 0xAF]);
        var d = Make("i2c", new() { ["scl"] = 1, ["sda"] = 2 }, new() { ["rows"] = "alle" });
        d.Run(new Capture(w.Samples, 10e6, 8));
        Assert.Null(d.Error);
        Assert.Equal("0111100W" + "00000000" + "10101111", string.Concat(d.Extra.Where(a => a.Row == 1).Select(a => a.Text)));
        Assert.Equal(["Addr 0x3C W: 00 AF"], d.Extra.Where(a => a.Row == 2).Select(a => a.Text));
    }

    [Fact] // F-DEK-005
    public void OneWire_dekodiert_Reset_Presence_und_Bytes()
    {
        var w = new SignalWriter(new ushort[3000], 1e6);
        w.OneWire(2, 100, [0xCC, 0x44]);
        var d = Make("onewire", new() { ["dq"] = 2 }, new() { ["rows"] = "alle" });
        d.Run(new Capture(w.Samples, 1e6, 8));
        Assert.Null(d.Error);
        Assert.Equal(["Reset", "Presence", "Skip ROM 0xCC", "0x44"], d.Result.Select(a => a.Text));
        // auf der Leitung LSB zuerst: 0xCC = 0011 0011, 0x44 = 0010 0010
        Assert.Equal("0011001100100010", string.Concat(d.Extra.Where(a => a.Row == 1).Select(a => a.Text)));
        Assert.Equal(["Skip ROM: 44"], d.Extra.Where(a => a.Row == 2).Select(a => a.Text));
    }

    [Fact] // F-DEK-005
    public void OneWire_ohne_Presence_und_Erkennen()
    {
        var w = new SignalWriter(new ushort[3000], 1e6);
        w.OneWire(5, 100, [0x33]);
        var d = DecoderInstance.Auto(DecoderRegistry.Find("onewire")!);
        d.Run(new Capture(w.Samples, 1e6, 8));
        Assert.Null(d.Error);
        Assert.Equal(5, d.RowChannel(0));
        Assert.Equal(["Reset", "Presence", "Read ROM 0x33"], d.Result.Select(a => a.Text));

        var w2 = new SignalWriter(new ushort[3000], 1e6);
        w2.OneWire(5, 100, [0x33], presence: false);
        var d2 = Make("onewire", new() { ["dq"] = 5 });
        d2.Run(new Capture(w2.Samples, 1e6, 8));
        Assert.DoesNotContain(d2.Result, a => a.Text == "Presence");
    }

    [Fact] // F-DEK-005
    public void Ws2812_dekodiert_Farben_und_findet_Leitung()
    {
        var w = new SignalWriter(new ushort[2000], 10e6);
        w.Ws2812(6, 50, [(255, 128, 0), (0, 0, 255), (1, 2, 3)]);
        var d = DecoderInstance.Auto(DecoderRegistry.Find("ws2812")!);
        d.Options["rows"] = "alle";
        d.Run(new Capture(w.Samples, 10e6, 8));
        Assert.Null(d.Error);
        Assert.Equal(6, d.RowChannel(0));
        Assert.Equal(["0: #FF8000", "1: #0000FF", "2: #010203"], d.Result.Select(a => a.Text));
        Assert.Equal(72, d.Extra.Count(a => a.Row == 1));
        Assert.Equal(["3 LEDs"], d.Extra.Where(a => a.Row == 2).Select(a => a.Text));
    }

    [Fact] // F-DEK-005
    public void Ws2812_erkennt_keinen_Dauertakt_und_meldet_kleine_Abtastrate()
    {
        var w = new SignalWriter(new ushort[2000], 10e6);
        for (int i = 0; i < 100; i++) w.Set(1, 100 + i * 12, 100 + i * 12 + 6, true); // 833 kHz Rechteck
        var d = DecoderInstance.Auto(DecoderRegistry.Find("ws2812")!);
        d.Run(new Capture(w.Samples, 10e6, 8));
        Assert.NotNull(d.Error);
        var slow = Make("ws2812", new() { ["din"] = 1 });
        slow.Run(new Capture(new ushort[100], 1e6, 8));
        Assert.Contains("4 MHz", slow.Error);
    }

    [Fact]
    public void Fehlender_Kanal_ergibt_Meldung()
    {
        var d = Make("i2c", new() { ["scl"] = 1 });
        d.Run(DemoDevice.Generate(1000, 1e6));
        Assert.Contains("SDA", d.Error);
    }

    [Fact] // F-GER-004
    public void Demo_Signale_lassen_sich_dekodieren()
    {
        var cap = DemoDevice.Generate(100_000, 10e6);
        var uart = Make("uart", new() { ["rx"] = 0 }, new() { ["format"] = "ascii" });
        uart.Run(cap);
        Assert.Equal("Hallo ESP32!", string.Concat(uart.Result.Select(a => a.Text.Trim('\''))));
        var i2c = Make("i2c", new() { ["scl"] = 1, ["sda"] = 2 });
        i2c.Run(cap);
        Assert.Contains(i2c.Result, a => a.Text == "Addr 0x3C W");
        var spi = Make("spi", new() { ["clk"] = 3, ["mosi"] = 4, ["miso"] = 5, ["cs"] = 6 });
        spi.Run(cap);
        Assert.Equal(["0x9F", "0x00", "0x00"], spi.Result.Where(a => a.Row == 0).Select(a => a.Text));
    }
}

public class TimeBaseTests
{
    [Fact] // Punkt als Lebenszeichen nur bei gleichem Signal
    public void Gleiches_Signal_wird_erkannt()
    {
        static Capture Pulse(int at, int width, long trigger = 0)
        {
            var s = new ushort[20_000];
            for (int i = at; i < at + width; i++) s[i] = 1;
            return new Capture(s, 1e6, 16, trigger);
        }
        var a = Pulse(5000, 1000);
        Assert.True(a.LooksLike(Pulse(5003, 1000), [0]));        // Zittern
        Assert.False(a.LooksLike(Pulse(7000, 1000), [0]));       // verschoben
        Assert.False(a.LooksLike(Pulse(5000, 0), [0]));          // Puls fehlt
        Assert.False(a.LooksLike(Pulse(5000, 1000, -1), [0]));   // ohne Trigger
        Assert.True(a.LooksLike(Pulse(7000, 1000), [1]));        // Änderung nur auf ausgeblendetem Kanal
    }

    private static readonly double[] Rates = [5e3, 10e3, 20e3, 50e3, 100e3, 200e3, 500e3, 1e6, 2e6, 5e6, 10e6, 20e6];

    [Theory] // 10 Felder sind immer die ganze Aufnahme
    [InlineData(2e-3, 1e6, 20_000)]
    [InlineData(5e-3, 200e3, 10_000)]
    [InlineData(50e-6, 20e6, 10_000)]
    [InlineData(50e-3, 20e3, 10_000)]
    public void Rate_passt_zur_Zeit_je_Feld(double perDiv, double rate, int count) =>
        Assert.Equal((rate, count), TimeBase.Choose(perDiv, 20_000, Rates));

    [Fact]
    public void Unmoegliche_Zeitbasis_liefert_null()
    {
        Assert.Null(TimeBase.Choose(1, 20_000, Rates));     // selbst 5 kHz bräuchten 50 k Samples
        Assert.Null(TimeBase.Choose(1e-7, 20_000, Rates));  // nur 20 Samples
    }

    [Fact]
    public void Stufen_1_2_5()
    {
        Assert.Equal(2e-3, TimeBase.Fit(0.02));
        Assert.Equal(5e-3, TimeBase.Fit(0.021));
        Assert.Equal(1e-3, TimeBase.Finer(2e-3));
        Assert.Equal(5e-3, TimeBase.Coarser(2e-3));
        Assert.Equal(2e-3, TimeBase.Nearest(2.0001e-3));
    }
}

public class FileTests
{
    [Fact] // F-DAT-001
    public void Speichern_und_Laden_ergibt_dasselbe()
    {
        var cap = DemoDevice.Generate(50_000, 10e6);
        var dec = new DecoderInstance(DecoderRegistry.Find("uart")!);
        dec.Channels["rx"] = 0; dec.Options["baud"] = "115200";
        string path = Path.Combine(Path.GetTempPath(), $"la_test_{Guid.NewGuid():N}.lacap");
        try
        {
            CaptureFile.Save(path, new Session { Capture = cap, ChannelNames = ["RX", "SCL"], ChannelVisible = [true, false], Decoders = [dec] });
            var s = CaptureFile.Load(path);
            Assert.Equal(cap.Samples, s.Capture.Samples);
            Assert.Equal(cap.SampleRate, s.Capture.SampleRate);
            Assert.Equal(["RX", "SCL"], s.ChannelNames);
            Assert.False(s.ChannelVisible[1]);
            Assert.Equal("uart", s.Decoders.Single().Decoder.Id);
            Assert.Equal(0, s.Decoders[0].Channels["rx"]);
        }
        finally { File.Delete(path); }
    }

    [Fact] // F-DAT-002
    public void Vcd_Export_enthaelt_Kanaele_und_Wechsel()
    {
        var cap = new Capture([0, 1, 1, 3, 2], 1e6, 2);
        var sw = new StringWriter();
        VcdExport.Write(sw, cap, ["A", "B"]);
        string vcd = sw.ToString().Replace("\r", "");
        Assert.Contains("$timescale 1 ns $end", vcd);
        Assert.Contains("$var wire 1 ! A $end", vcd);
        Assert.Contains("$var wire 1 \" B $end", vcd);
        Assert.Contains("#0\n0!\n0\"", vcd);
        Assert.Contains("#1000\n1!", vcd);
        Assert.Contains("#3000\n1\"", vcd);
        Assert.Contains("#4000\n0!", vcd);
    }

    [Fact]
    public void Csv_Signale_nur_bei_Aenderung_Zeit_ab_Trigger()
    {
        var cap = new Capture([0, 1, 1, 3, 3, 2], 1e6, 2, triggerIndex: 2);
        var sw = new StringWriter { NewLine = "\n" };
        CsvExport.WriteSignals(sw, cap, ["TX, seriell", ""]);
        Assert.Equal("time_s,\"TX, seriell\",D1\n-0.000002,0,0\n-0.000001,1,0\n0.000001,1,1\n0.000003,0,1\n", sw.ToString());
    }

    [Fact]
    public void Csv_dekodierte_Daten_nach_Zeit_mit_Fehlern()
    {
        var cap = new Capture(new ushort[1000], 1e6, 2);
        var d = new DecoderInstance(new UartDecoder());
        typeof(DecoderInstance).GetProperty("Result")!.SetValue(d, new List<Annotation>
        {
            new(500, 600, "'\"' 22", 0) { Value = 34 },
            new(100, 200, "41 Rahmenfehler", 0, AnnotationKind.Error),
        });
        var sw = new StringWriter { NewLine = "\n" };
        CsvExport.WriteAnnotations(sw, cap, [d]);
        Assert.Equal("start_s,end_s,decoder,row,text,value,error\n-0.0004,-0.0003,UART,RX,41 Rahmenfehler,,1\n0,0.0001,UART,RX,\"'\"\"' 22\",34,0\n", sw.ToString());
    }

    [Fact] // F-DAT-004
    public void Html_Export_JSON_mit_Flanken_und_Dekodern()
    {
        var cap = new Capture([0, 1, 1, 3, 3, 2], 1e6, 2, triggerIndex: 2);
        var d = new DecoderInstance(new UartDecoder());
        typeof(DecoderInstance).GetProperty("Result")!.SetValue(d, new List<Annotation> { new(1, 4, "'<'", 0) { Value = 60 } });
        typeof(DecoderInstance).GetProperty("Effective")!.SetValue(d, new Dictionary<string, int> { ["rx"] = 1 });
        var ms = new MemoryStream();
        HtmlExport.WriteJson(ms, cap, ["TX", ""], [true, false], [d], "probe", english: false);
        using var doc = System.Text.Json.JsonDocument.Parse(ms.ToArray());
        var r = doc.RootElement;
        Assert.Equal("esp32-logic-analyzer", r.GetProperty("format").GetString());
        Assert.Equal(1e6, r.GetProperty("sampleRate").GetDouble());
        Assert.Equal(2, r.GetProperty("origin").GetInt32());
        var ch = r.GetProperty("channels");
        Assert.Equal("TX", ch[0].GetProperty("name").GetString());
        Assert.Equal("D1", ch[1].GetProperty("name").GetString());
        Assert.False(ch[1].GetProperty("visible").GetBoolean());
        Assert.Equal([1, 5], ch[0].GetProperty("edges").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal([3], ch[1].GetProperty("edges").EnumerateArray().Select(e => e.GetInt32()));
        var dec = r.GetProperty("decoders")[0];
        Assert.Equal(1, dec.GetProperty("rowChannels")[0].GetInt32());
        Assert.Equal("'<'", dec.GetProperty("annotations")[0][4].GetString());
    }

    [Fact] // F-DAT-004
    public void Html_Export_bettet_JSON_sicher_ein()
    {
        var cap = new Capture([0, 1], 1e6, 1);
        string dir = Path.Combine(Path.GetTempPath(), $"la_html_{Guid.NewGuid():N}");
        try
        {
            var (html, json) = HtmlExport.Write(Path.Combine(dir, "a.html"), cap, ["</script><b>"], [true], [], english: true, dark: true);
            string page = File.ReadAllText(html), data = File.ReadAllText(json);
            Assert.DoesNotContain("/*LA_DATA*/", page);
            Assert.Contains(data, page);
            Assert.DoesNotContain("</script><b>", data); // < und > maskiert: der Name kann das Skript nicht beenden
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(page, "</script>").Count);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact] // F-DAT-003
    public void Sigrok_Speichern_und_Laden_ergibt_dasselbe()
    {
        var cap = DemoDevice.Generate(50_000, 10e6);
        string path = Path.Combine(Path.GetTempPath(), $"la_test_{Guid.NewGuid():N}.sr");
        try
        {
            SigrokFile.Save(path, cap, ["RX", "SCL"], [true, false, true, true, true, true, true, true]);
            var s = SigrokFile.Load(path);
            Assert.Equal(cap.Samples, s.Capture.Samples);
            Assert.Equal(10e6, s.Capture.SampleRate);
            Assert.Equal(8, s.Capture.ChannelCount);
            Assert.Equal("RX", s.ChannelNames[0]);
            Assert.False(s.ChannelVisible[1]); // ohne probe2 = in PulseView ausgeschaltet
            Assert.Equal("D2", s.ChannelNames[2]);
        }
        finally { File.Delete(path); }
    }

    [Fact] // F-DAT-003
    public void Sigrok_Version1_mit_zwei_Bytes_je_Sample()
    {
        string path = Path.Combine(Path.GetTempPath(), $"la_test_{Guid.NewGuid():N}.sr");
        try
        {
            using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
            {
                void Put(string name, byte[] data) { using var e = zip.CreateEntry(name).Open(); e.Write(data); }
                Put("version", Encoding.ASCII.GetBytes("1"));
                Put("metadata", Encoding.ASCII.GetBytes("[global]\nsigrok version=0.2.0\n\n[device 1]\ndriver=fx2lafw\ncapturefile=logic-1\nunitsize=2\n" +
                    "total probes=16\nsamplerate=24MHz\nprobe1=CLK\nprobe10=DATA\n"));
                Put("logic-1", [0x01, 0x00, 0x00, 0x02, 0xFF, 0xFF]);
            }
            var s = SigrokFile.Load(path);
            Assert.Equal(24e6, s.Capture.SampleRate);
            Assert.Equal(16, s.Capture.ChannelCount);
            Assert.Equal(new ushort[] { 0x0001, 0x0200, 0xFFFF }, s.Capture.Samples);
            Assert.Equal("CLK", s.ChannelNames[0]);
            Assert.Equal("DATA", s.ChannelNames[9]);
            Assert.True(s.ChannelVisible[9]);
            Assert.False(s.ChannelVisible[1]);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("1 MHz", 1e6)]
    [InlineData("24MHz", 24e6)]
    [InlineData("500 kHz", 500e3)]
    [InlineData("200 Hz", 200)]
    [InlineData("1 GHz", 1e9)]
    public void Sigrok_Abtastrate_lesen(string text, double hz) => Assert.Equal(hz, SigrokFile.ParseRate(text));
}

public class PerformanceTests
{
    [Fact] // F-ANS-006 (Vorarbeit: Flanken für 16 Kanäle bei 1M Samples)
    public void Flanken_fuer_eine_Million_Samples_schnell()
    {
        var s = new ushort[1_000_000];
        for (int i = 0; i < s.Length; i++) s[i] = (ushort)(i / 3);
        var cap = new Capture(s, 10e6, 16);
        var sw = Stopwatch.StartNew();
        for (int ch = 0; ch < 16; ch++) cap.Edges(ch);
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 1500, $"{sw.ElapsedMilliseconds} ms");
        Assert.Equal(333_333, cap.Edges(0).Length);
    }
}

public class ChannelSuggestionTests
{
    private static readonly string[] DemoNames = ["UART TX", "SCL", "SDA", "SCK", "MOSI", "MISO", "CS", "Takt"];

    [Fact] // F-DEK-006
    public void Kanaele_werden_nach_Namen_zugeordnet()
    {
        var spi = new DecoderInstance(DecoderRegistry.Find("spi")!);
        spi.SuggestChannels(DemoNames, 8);
        Assert.Equal(3, spi.Channels["clk"]);
        Assert.Equal(4, spi.Channels["mosi"]);
        Assert.Equal(5, spi.Channels["miso"]);
        Assert.Equal(6, spi.Channels["cs"]);

        var i2c = new DecoderInstance(DecoderRegistry.Find("i2c")!);
        i2c.SuggestChannels(DemoNames, 8);
        Assert.Equal(1, i2c.Channels["scl"]);
        Assert.Equal(2, i2c.Channels["sda"]);

        var uart = new DecoderInstance(DecoderRegistry.Find("uart")!);
        uart.SuggestChannels(DemoNames, 8);
        Assert.Equal(0, uart.Channels["rx"]);
    }

    [Fact]
    public void Ohne_passende_Namen_der_Reihe_nach()
    {
        var names = Enumerable.Range(0, 8).Select(i => $"D{i}").ToArray();
        var spi = new DecoderInstance(DecoderRegistry.Find("spi")!);
        spi.SuggestChannels(names, 8);
        Assert.Equal(0, spi.Channels["clk"]);
        Assert.Equal(1, spi.Channels["mosi"]);
        Assert.Equal(2, spi.Channels["miso"]);
        Assert.Equal(-1, spi.Channels["cs"]);
    }
}

public class SprachTests
{
    [Fact] // sonst fehlt auf Englisch ein Wert oder string.Format wirft
    public void Uebersetzungen_haben_dieselben_Platzhalter()
    {
        static string[] Holes(string t) => System.Text.RegularExpressions.Regex.Matches(t, @"\{\d+[^}]*\}").Select(m => m.Value).Order().ToArray();
        foreach (var (de, en) in Loc.Texts) Assert.Equal(Holes(de), Holes(en));
    }

    [Fact]
    public void Englisch_ist_Standard()
    {
        Assert.True(Loc.English);
        Assert.Equal("Waiting for trigger on D10 …", Loc.TrF($"Warte auf Trigger an D{10} …"));
        Assert.Equal("1.5 ms", Units.Time(1.5e-3));
    }

    [Fact] // ab 0.04 bricht Reset das Warten auf den Trigger ab, das Programm startet dann sofort neu
    public void FirmwareVersionAusKennung()
    {
        Assert.Equal(0.04, SumpDevice.FirmwareVersion("0.04-text-pre"), 6);
        Assert.Equal(0.02, SumpDevice.FirmwareVersion("0.02-text-pre"), 6);
        Assert.Equal(0, SumpDevice.FirmwareVersion("unbekannt"));
    }
}
