namespace LogicAnalyzer.Core.Devices;

/// <summary>
/// Zeigt von einem Gerät nur die ersten Kanäle (D0 bis D7). Die Firmware darf mehr senden, der Rest wird verworfen.
/// </summary>
public sealed class FirstChannels(ILogicDevice inner, int count) : ILogicDevice
{
    public string DisplayName => inner.DisplayName;
    public ILogicDevice Inner => inner;
    public DeviceInfo? Info => inner.Info is { } i ? i with { Channels = Math.Min(i.Channels, count) } : null;
    public bool SupportsRate(double hz) => inner.SupportsRate(hz);
    public ValueTask DisposeAsync() => inner.DisposeAsync();

    public async Task<DeviceInfo> ConnectAsync(CancellationToken ct)
    {
        await inner.ConnectAsync(ct);
        return Info!;
    }

    public async Task<Capture> CaptureAsync(CaptureSettings settings, IProgress<string>? progress, CancellationToken ct)
    {
        if (settings.Preview is { } show) settings = settings with { Preview = p => show(Cut(p)) };
        return Cut(await inner.CaptureAsync(settings, progress, ct));
    }

    private Capture Cut(Capture c)
    {
        if (c.ChannelCount <= count) return c;
        ushort mask = (ushort)((1 << count) - 1);
        return new Capture(Array.ConvertAll(c.Samples, s => (ushort)(s & mask)), c.SampleRate, count, c.TriggerIndex) { IsPreview = c.IsPreview, FrameStart = c.FrameStart };
    }
}
