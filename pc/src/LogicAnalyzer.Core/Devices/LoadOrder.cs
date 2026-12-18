namespace LogicAnalyzer.Core.Devices;

/// <summary>
/// Reihenfolge beim Auslesen einer langen Aufnahme: was noch fehlt, als Liste von Lücken. Mit einem Startpunkt
/// (dem sichtbaren Teil) kommt zuerst, was dort und rechts davon fehlt, danach der Rest links, von dort nach außen.
/// </summary>
public sealed class LoadOrder
{
    private readonly List<(long A, long B)> _gaps; // fehlend [A, B), sortiert, ohne Überlappung

    public LoadOrder(long count) => _gaps = count > 0 ? [(0, count)] : [];

    public bool Any => _gaps.Count > 0;
    public long Missing => _gaps.Sum(g => g.B - g.A);

    /// <summary>Nächstes Stück, höchstens <paramref name="max"/> Samples.</summary>
    public (int From, int Count) Next(int max, long? near)
    {
        if (_gaps.Count == 0) throw new InvalidOperationException("nichts mehr zu laden");
        if (near is long p)
        {
            // erste Lücke, die bei p oder rechts davon noch etwas hat
            foreach (var g in _gaps)
                if (g.B > p)
                {
                    long from = Math.Max(g.A, p);
                    return ((int)from, (int)Math.Min(max, g.B - from));
                }
            // rechts ist alles da: die nächste Lücke links, von ihrem rechten Ende her
            var l = _gaps[^1];
            long start = Math.Max(l.A, l.B - max);
            return ((int)start, (int)(l.B - start));
        }
        var f = _gaps[0];
        return ((int)f.A, (int)Math.Min(max, f.B - f.A));
    }

    public void Done(long from, long count)
    {
        long to = from + count;
        for (int i = 0; i < _gaps.Count; i++)
        {
            var (a, b) = _gaps[i];
            if (b <= from || a >= to) continue;
            _gaps.RemoveAt(i);
            if (b > to) _gaps.Insert(i, (to, b));
            if (a < from) _gaps.Insert(i, (a, from));
            i += (a < from ? 1 : 0) + (b > to ? 1 : 0) - 1;
        }
    }
}
