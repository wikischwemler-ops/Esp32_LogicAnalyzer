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
}
