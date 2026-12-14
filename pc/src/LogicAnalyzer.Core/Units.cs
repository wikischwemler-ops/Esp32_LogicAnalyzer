using System.Globalization;

namespace LogicAnalyzer.Core;

public static class Units
{
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    public static string Time(double seconds, int digits = 3)
    {
        double a = Math.Abs(seconds);
        if (a == 0) return "0 s";
        if (a >= 1) return Fmt(seconds, digits) + " s";
        if (a >= 1e-3) return Fmt(seconds * 1e3, digits) + " ms";
        if (a >= 1e-6) return Fmt(seconds * 1e6, digits) + " µs";
        return Fmt(seconds * 1e9, digits) + " ns";
    }

    public static string Frequency(double hz, int digits = 3)
    {
        double a = Math.Abs(hz);
        if (a >= 1e6) return Fmt(hz / 1e6, digits) + " MHz";
        if (a >= 1e3) return Fmt(hz / 1e3, digits) + " kHz";
        return Fmt(hz, digits) + " Hz";
    }

    public static string Count(long n)
    {
        if (n >= 1_000_000 && n % 1_000_000 == 0) return n / 1_000_000 + " M";
        if (n >= 1_000 && n % 1_000 == 0) return n / 1_000 + " k";
        return n.ToString(De);
    }

    private static string Fmt(double v, int digits)
    {
        string s = Math.Round(v, digits).ToString("0.###", De);
        return s;
    }
}
