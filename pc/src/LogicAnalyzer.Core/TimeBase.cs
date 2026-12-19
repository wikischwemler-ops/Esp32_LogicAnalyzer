namespace LogicAnalyzer.Core;

/// <summary>Zeitbasis wie am Oszilloskop: 10 Felder über die Bildbreite, Zeit je Feld in 1-2-5-Stufen.</summary>
public static class TimeBase
{
    public const int Divisions = 10;

    /// <summary>Alle Stufen von 1 ns bis 500 s je Feld.</summary>
    private static readonly double[] Steps =
        Enumerable.Range(-9, 12).SelectMany(e => new[] { 1, 2, 5 }.Select(m => double.Parse($"{m}e{e}", System.Globalization.CultureInfo.InvariantCulture))).ToArray();

    /// <summary>Nächstliegende Stufe (gleicht Rundungsfehler aus).</summary>
    public static double Nearest(double perDiv) => Steps.MinBy(s => Math.Abs(Math.Log(s / perDiv)));

    /// <summary>Kleinste Stufe, bei der die Dauer ganz in 10 Felder passt.</summary>
    public static double Fit(double duration) => Steps.FirstOrDefault(s => s * Divisions >= duration * 0.995, Steps[^1]);

    /// <summary>Eine Stufe feiner.</summary>
    public static double Finer(double perDiv) => Steps.LastOrDefault(s => s < perDiv * 0.99, Steps[0]);

    /// <summary>Eine Stufe gröber.</summary>
    public static double Coarser(double perDiv) => Steps.FirstOrDefault(s => s > perDiv * 1.01, Steps[^1]);

    /// <summary>
    /// Höchste Abtastrate, mit der 10 Felder in den Speicher passen, und die Sampleanzahl dafür.
    /// null, wenn selbst die kleinste Rate zu viele oder die größte zu wenige Samples liefert.
    /// </summary>
    /// <param name="allowed">Gerät kann diese Rate mit dieser Sampleanzahl (z. B. Tief-Modus nur bis 25 MHz); null = jede.</param>
    public static (double Rate, int Count)? Choose(double perDiv, int maxSamples, IEnumerable<double> rates, int minSamples = 200,
        Func<double, long, bool>? allowed = null)
    {
        double window = perDiv * Divisions;
        var fits = rates.Where(r => r * window <= maxSamples * 1.0001 && (allowed == null || allowed(r, (long)Math.Round(r * window)))).ToList();
        if (fits.Count == 0) return null;
        double rate = fits.Max();
        int count = (int)Math.Round(rate * window);
        return count < minSamples ? null : (rate, count);
    }

    /// <summary>
    /// Mindestrate für Autoscale, höchstens so hoch, wie eine Stufe mit diesem Speicher erreicht: eine
    /// unerreichbare Grenze würde sonst jedes Herauszoomen sperren.
    /// </summary>
    public static double ReachableFloor(double minRate, IEnumerable<double> steps, Func<double, double> rateAt) =>
        Math.Min(minRate, steps.Select(rateAt).DefaultIfEmpty(0).Max());

    /// <summary>Reicht die Rate dieser Stufe für die Mindestrate (0 = keine Grenze)?</summary>
    public static bool MeetsRate(double perDiv, Func<double, double> rateAt, double minRate) =>
        minRate <= 0 || rateAt(perDiv) >= minRate * 0.999;

    /// <summary>
    /// Zu grob abgetastet: die längste Stufe unter <paramref name="perDiv"/>, deren Rate die Mindestrate erreicht.
    /// null, wenn die jetzige Stufe schon reicht oder keine kürzere es schafft.
    /// </summary>
    public static double? FastEnough(double perDiv, IEnumerable<double> steps, Func<double, double> rateAt, double minRate)
    {
        if (MeetsRate(perDiv, rateAt, minRate)) return null;
        var ok = steps.Where(s => s < perDiv * 0.99 && MeetsRate(s, rateAt, minRate)).ToList();
        return ok.Count == 0 ? null : ok.Max();
    }

    /// <summary>
    /// Herauszoomen über die Aufnahme hinaus: nächstgröbere Stufe und der Speicher dafür. Der Speicher wächst nur,
    /// wenn die Abtastrate sonst unter <paramref name="needRate"/> fiele. null, wenn es nicht weiter geht.
    /// </summary>
    public static (double PerDiv, int Memory)? Longer(double perDiv, int memory, IEnumerable<double> steps, IEnumerable<int> memories,
        IReadOnlyCollection<double> rates, double needRate, Func<double, long, bool>? allowed = null)
    {
        double next = steps.Where(s => s > perDiv * 1.01).DefaultIfEmpty(0).Min();
        if (next <= 0) return null;
        foreach (int m in memories.Where(m => m >= memory).Order())
            if (Choose(next, m, rates, allowed: allowed) is { } c && c.Rate >= needRate) return (next, m);
        return null;
    }
}
