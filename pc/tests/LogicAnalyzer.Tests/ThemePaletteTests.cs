using LogicAnalyzer.Core.View;

namespace LogicAnalyzer.Tests;

public class ThemePaletteTests
{
    public static TheoryData<string, bool> Sides()
    {
        var d = new TheoryData<string, bool>();
        foreach (var t in ThemePalettes.All)
        {
            d.Add(t.Id, false);
            d.Add(t.Id, true);
        }

        return d;
    }

    /// <summary>Text, gedämpfter Text, Akzent und Messgrößen müssen auf jeder Fläche lesbar sein (WCAG AA).</summary>
    [Theory]
    [MemberData(nameof(Sides))]
    public void EverythingIsReadable(string id, bool dark)
    {
        var c = ThemePalettes.Get(id).Colors(dark);
        foreach (var on in new[] { c.Bg, c.Header, c.Surface, c.Surface2, c.Input, c.ChartBg })
        {
            Check(c.Text, on, 4.5);
            Check(c.Muted, on, 4.5);
            Check(c.Digits, on, 4.5);
            Check(c.Accent, on, 4.0);
        }

        foreach (var on in new[] { c.Surface, c.ChartBg, c.Bg })
            foreach (var color in new[] { c.Voltage, c.Current, c.Power, c.Channel2, c.Ok, c.Danger })
                Check(color, on, 4.5);
        Check(c.OnAccent, c.Accent, 4.5);
    }

    [Fact]
    public void LightIsTheDefaultAndUnknownValuesFallBack()
    {
        Assert.Equal("light", ThemePalettes.Mode(null));
        Assert.Equal("light", ThemePalettes.Mode("quatsch"));
        Assert.Equal("dark", ThemePalettes.Mode("dark"));
        Assert.Equal("petrol", ThemePalettes.Get("quatsch").Id);
    }

    [Theory]
    [InlineData("dark", "{\"Theme\":\"dark\"}", "light")]
    [InlineData("system", "{\"Theme\":\"system\"}", "system")]
    [InlineData("dark", "{\"Theme\":\"dark\",\"Colors\":\"petrol\"}", "dark")]
    public void Der_alte_Standard_wird_einmal_hell(string mode, string json, string expected) =>
        Assert.Equal(expected, ThemePalettes.UpgradeMode(mode, json));

    [Fact]
    public void EveryThemeIsThereOnceAndInFull()
    {
        Assert.Equal(17, ThemePalettes.All.Count);
        Assert.Equal(17, ThemePalettes.All.Select(t => t.Id).Distinct().Count());
        Assert.Equal(ThemePalettes.FlowId, ThemePalettes.Get(ThemePalettes.FlowId).Id);
        foreach (var t in ThemePalettes.All)
            foreach (var side in new[] { t.Dark, t.Light })
                foreach (var p in typeof(ThemeColors).GetProperties().Where(p => p.PropertyType == typeof(string)))
                    Assert.Matches("^#[0-9A-F]{6}$", (string)p.GetValue(side)!);
    }

    private static void Check(string color, string on, double least)
    {
        double a = Luminance(color), b = Luminance(on);
        var k = (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
        Assert.True(k >= least, $"{color} auf {on}: nur {k:0.0}");
    }

    private static double Luminance(string hex)
    {
        double F(int at)
        {
            var v = Convert.ToInt32(hex.Substring(at, 2), 16) / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * F(1) + 0.7152 * F(3) + 0.0722 * F(5);
    }
}
