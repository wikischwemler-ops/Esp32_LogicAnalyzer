using LogicAnalyzer.Core;

namespace LogicAnalyzer.Tests;

public class WindowFitTests
{
    /// <summary>Fenster des Programms: gestaltete Größe und kleinste erlaubte Größe (wie im XAML).</summary>
    private static readonly (string Name, DesignSize Design, double MinWidth, double MinHeight)[] Windows =
    [
        ("Hauptfenster", new(1400, 800), 900, 420),
    ];

    // Übliche Bildschirme: Auflösung ohne Taskleiste und Windows-Skalierung
    [Theory]
    [InlineData("13 Zoll, 1920x1080, 150 %", 1920, 1008, 1.5)]
    [InlineData("13 Zoll, 1920x1200, 150 %", 1920, 1128, 1.5)]
    [InlineData("13 Zoll, 2560x1600, 200 %", 2560, 1504, 2.0)]
    [InlineData("13 Zoll, 1366x768, 100 %", 1366, 720, 1.0)]
    [InlineData("14 Zoll, 1920x1080, 175 %", 1920, 996, 1.75)]
    [InlineData("16 Zoll, 2560x1600, 150 %", 2560, 1528, 1.5)]
    [InlineData("19 Zoll, 1280x1024, 100 %", 1280, 976, 1.0)]
    [InlineData("19 Zoll, 1440x900, 100 %", 1440, 852, 1.0)]
    [InlineData("24 Zoll, 1920x1080, 100 %", 1920, 1032, 1.0)]
    [InlineData("27 Zoll, 2560x1440, 100 %", 2560, 1392, 1.0)]
    [InlineData("27 Zoll, 3840x2160, 150 %", 3840, 2088, 1.5)]
    [InlineData("sehr klein, 1024x600, 100 %", 1024, 552, 1.0)]
    [InlineData("hochkant, 1080x1920, 100 %", 1080, 1872, 1.0)]
    public void Every_window_opens_completely_inside_the_display(string display, int width, int height, double scale)
    {
        // Der zweite Bildschirm liegt links oberhalb des ersten.
        foreach (var work in new[] { new PixelRect(0, 0, width, height), new PixelRect(-width, -200, width, height) })
        foreach (var (name, design, minWidth, minHeight) in Windows)
        {
            var w = WindowFit.Start(work, scale, design);
            Assert.True(w.X > work.X && w.Y > work.Y && w.Right < work.Right && w.Bottom < work.Bottom, $"{name}, {display}: {w} in {work}");
            Assert.InRange(WindowFit.Zoom(work, scale, design), WindowFit.MinZoom, WindowFit.MaxZoom);
            // WPF erzwingt die Mindestgröße: Sie muss kleiner sein als die Startgröße, wenn die Fläche knapp ist.
            Assert.True(minWidth * scale < work.Width * 0.94 && minHeight * scale < work.Height * 0.94, $"{name}, {display}: Mindestgröße zu groß");
        }
    }

    [Fact]
    public void Content_scales_in_proportion_to_the_display()
    {
        var design = new DesignSize(1400, 800);
        var laptop = WindowFit.Zoom(new PixelRect(0, 0, 1920, 1008), 1.5, design);
        var desktop = WindowFit.Zoom(new PixelRect(0, 0, 1920, 1032), 1.0, design);
        var large = WindowFit.Zoom(new PixelRect(0, 0, 2560, 1392), 1.0, design);
        Assert.True(laptop < 1 && laptop < desktop && desktop < large, $"{laptop} {desktop} {large}");
    }

    [Fact]
    public void Window_comes_back_after_a_display_change()
    {
        var laptop = new PixelRect(0, 0, 1920, 1008);
        Assert.Equal(new PixelRect(0, 0, 1920, 1008), WindowFit.Inside(new PixelRect(2100, -300, 2400, 1300), laptop));
        Assert.Equal(new PixelRect(1120, 408, 800, 600), WindowFit.Inside(new PixelRect(1700, 900, 800, 600), laptop));
        Assert.Equal(new PixelRect(100, 100, 800, 600), WindowFit.Inside(new PixelRect(100, 100, 800, 600), laptop));
    }

    [Fact]
    public void Dialog_shrinks_until_it_fits()
    {
        var laptop = new PixelRect(0, 0, 1920, 1008);
        Assert.Equal(1, WindowFit.Shrink(new PixelRect(0, 0, 780, 900), laptop));
        var tall = new PixelRect(0, 0, 780, 1200);
        Assert.True(tall.Height * WindowFit.Shrink(tall, laptop) < laptop.Height);
    }
}
