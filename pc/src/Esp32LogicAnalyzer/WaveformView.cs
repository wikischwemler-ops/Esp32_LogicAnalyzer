using static LogicAnalyzer.Core.Loc;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LogicAnalyzer.Core;
using LogicAnalyzer.Core.Decoders;
using LogicAnalyzer.Core.Devices;

namespace Esp32LogicAnalyzer;

/// <summary>Was unter der Maus liegt.</summary>
public enum HitKind { None, ChannelName, DecoderName, Trace, Ruler }
public readonly record struct Hit(HitKind Kind, int Index);

/// <summary>Zeichnet Zeitlineal, Kanalspuren, Dekoderzeilen und Cursor; Zoom und Verschieben mit der Maus.</summary>
public sealed class WaveformView : FrameworkElement
{
    public const double RulerHeight = 30, NameWidth = 150, TraceHeight = 74, DecoderRowHeight = 24, DecoderGap = 8, DecoderHeader = 20;
    /// <summary>Aufteilung einer Signalzeile von oben: Luft, Signal, Bezugslinie, fester Platz für das Datenpaket.</summary>
    private const double TracePad = 12, SignalHeight = 26, DataTop = TracePad + SignalHeight + 6;
    /// <summary>Die Bezugslinie liegt direkt unter dem Low-Pegel, damit ein Signal auf Low sie nicht verdeckt.</summary>
    private const double LowLineOffset = 2;

    private Capture? _capture;
    private string[] _names = [];
    private bool[] _visible = [];
    private IReadOnlyList<DecoderInstance> _decoders = [];

    private double _viewStart;          // Sample am linken Rand
    private double _spp = 1;            // Samples je Pixel
    private bool _cursorsOn;
    private double _cursorA, _cursorB;  // Sample-Positionen

    private Point? _dragFrom; private double _dragStartView; private int _dragCursor; // 0 = keiner, 1 = A, 2 = B
    private readonly Typeface _face = new("Segoe UI");
    private readonly Typeface _mono = new("Consolas");

    // markierte UART-Zeichen: Dekoder, Bereich in Samples und die Zeichen selbst
    private (int Dec, double From, double To, byte[] Bytes)? _sel;
    private bool _selecting; private double _selectAnchor; // Mitte des ersten Zeichens

    public event EventHandler? ViewChanged;
    public event EventHandler? CursorsChanged;
    public event EventHandler<Hit>? NameDoubleClick;
    /// <summary>Der Nutzer hat gezoomt oder verschoben (nicht bei automatischem Einpassen).</summary>
    public event EventHandler? UserNavigated;
    /// <summary>Herauszoomen, obwohl schon die ganze Aufnahme zu sehen ist: Der Nutzer will mehr Zeit sehen.</summary>
    public event EventHandler? WantsLonger;
    /// <summary>
    /// Nach Autoscale: Zeit je Feld, die für die Aufnahme reicht (Sekunden), oder -1, wenn das Signal am Ende der
    /// Aufnahme abgeschnitten ist und die Aufnahme länger werden muss.
    /// </summary>
    public event EventHandler<double>? AutoScaled;
    /// <summary>Die Triggerlinie wurde mit der Maus verschoben: neue Lage im Bild, 0 = links, 1 = rechts.</summary>
    public event EventHandler<double>? TriggerMoved;

    private DrawingGroup? _picture;     // fertig gezeichnetes Bild, damit der Punkt allein wandern kann
    private bool _dirty = true;
    private double? _dot;

    /// <summary>Lebenszeichen bei gleichbleibendem Signal: Punkt auf jeder Kennlinie, 0 = rechts, 1 = links, null = aus.</summary>
    public double? Dot
    {
        set { if (_dot == value) return; _dot = value; InvalidateVisual(); } // nur der Punkt wandert
    }

    /// <summary>Inhalt neu zeichnen.</summary>
    private void Redraw()
    {
        _dirty = true;
        InvalidateVisual();
    }

    public WaveformView()
    {
        Focusable = true;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
    }

    public Capture? Capture => _capture;
    public double ViewStart => _viewStart;
    public double SamplesPerPixel => _spp;
    public double TraceWidth => Math.Max(10, ActualWidth - NameWidth);
    public double VisibleSamples => TraceWidth * _spp;

    /// <summary>Rand links und rechts, um den die Ansicht über Anfang und Ende hinaus verschoben werden kann.</summary>
    private double Margin => VisibleSamples * 0.04;
    public double MinViewStart => _capture == null ? 0 : Math.Min(Math.Min(-Margin, FitStart), LiveRange?.Min ?? double.MaxValue);
    public double MaxViewStart => _capture == null ? 0 : Math.Max(Math.Max(-Margin, _capture.Length - VisibleSamples + Margin), LiveRange?.Max ?? double.MinValue);

    /// <summary>Lauf mit Trigger (vom Hauptfenster gesetzt): ganz herausgezoomt darf das Bild wie am Oszilloskop
    /// verschoben werden, bis die Triggerlinie bei 5 % bzw. 95 % steht; die nächste Aufnahme füllt es dann neu.</summary>
    public bool Live { get; set; }
    private bool WholeShown => _capture != null && VisibleSamples >= _capture.Length * 0.98;
    private (double Min, double Max)? LiveRange =>
        Live && WholeShown && _capture is { TriggerIndex: >= 0 } c
            ? (c.TriggerIndex - 0.95 * VisibleSamples, c.TriggerIndex - 0.05 * VisibleSamples) : null;
    /// <summary>Zeit je Feld (10 Felder über die Breite).</summary>
    public double TimePerDiv => _capture == null ? 0 : TimeBase.Nearest(VisibleSamples / TimeBase.Divisions / _capture.SampleRate);
    private void SetTimePerDiv(double t) => _spp = t * TimeBase.Divisions * _capture!.SampleRate / TraceWidth;
    private double FitStart => -(VisibleSamples - _capture!.Length) / 2;
    public bool CursorsOn => _cursorsOn;
    public double CursorA => _cursorA;
    public double CursorB => _cursorB;

    /// <summary>Fein aufgelöster Ausschnitt über der Übersicht: Aufnahme, Beginn und Faktor in Samples der Übersicht.</summary>
    private (Capture Seg, double Off, double K)? _detail;

    /// <summary>
    /// Feinen Ausschnitt einer langen Aufnahme über die grobe Übersicht legen, solange sie lädt
    /// (<paramref name="from"/> und <paramref name="to"/> als Anteil 0..1 der Aufnahme). Gilt bis zum nächsten SetData.
    /// </summary>
    public void SetDetail(Capture seg, double from, double to)
    {
        if (_capture is not { IsPreview: true } p || seg.Length == 0 || to <= from) return;
        _detail = (seg, from * p.Length, (to - from) * p.Length / seg.Length);
        InvalidateVisual();
    }

    /// <summary>Sichtbarer Teil als Anteil der Aufnahme, wenn die Übersicht dafür zu grob ist (weniger als ein
    /// Übersichtspunkt je Bildpunkt); sonst null.</summary>
    public ViewWindow? PreviewWindow()
    {
        if (_capture is not { IsPreview: true } p || p.Length == 0) return null;
        double vs = _viewStart, ve = _viewStart + VisibleSamples;
        double a = Math.Clamp(vs / p.Length, 0, 1), b = Math.Clamp(ve / p.Length, 0, 1);
        if (b <= a || VisibleSamples >= TraceWidth) return null;
        return new ViewWindow(a, b, (int)Math.Ceiling(2 * TraceWidth));
    }

    public void SetData(Capture? capture, string[] names, bool[] visible, IReadOnlyList<DecoderInstance> decoders, bool fit)
    {
        // Ohne Einpassen: Ansicht relativ zum Trigger halten (wie die Horizontalposition am Oszilloskop).
        // So bleibt bei jeder neuen Aufnahme der Trigger an derselben Stelle auf dem Bildschirm.
        // Ohne Trigger ist die Mitte der Aufnahme die Zeit 0: auch dann bleibt das Bild ruhig stehen
        long oldTrig = _capture?.TriggerIndex ?? -1, newTrig = capture?.TriggerIndex ?? -1;
        double shift = _capture != null && capture != null && (oldTrig >= 0) == (newTrig >= 0)
            ? OriginOf(capture) - OriginOf(_capture) : 0;
        if (!fit && _capture != null && capture != null && capture.SampleRate != _capture.SampleRate)
        {
            // andere Abtastrate (Übersicht ↔ volle Aufnahme): Ansicht und Cursor in Zeit umrechnen, nicht in Samples
            double k = capture.SampleRate / _capture.SampleRate, o0 = OriginOf(_capture), o1 = OriginOf(capture);
            _viewStart = o1 + (_viewStart - o0) * k; _cursorA = o1 + (_cursorA - o0) * k; _cursorB = o1 + (_cursorB - o0) * k;
            _spp *= k;
            _sel = null;
            shift = 0;
        }
        else if (!fit)
        {
            _viewStart += shift; _cursorA += shift; _cursorB += shift; // auch die Cursor bleiben relativ zum Trigger
        }
        _capture = capture; _names = names; _visible = visible; _decoders = decoders;
        _detail = null;
        if (_sel is { } s)
        {
            // Markierung bleibt, solange im neuen Bild an derselben Stelle dasselbe steht
            double d = shift;
            var now = BytesIn(s.Dec, s.From + d, s.To + d);
            _selectAnchor += d;
            _sel = now.Length > 0 && (_selecting || now.SequenceEqual(s.Bytes)) ? (s.Dec, s.From + d, s.To + d, now) : null;
        }
        if (fit) ZoomActivity(); else { Clamp(); Changed(); }
        InvalidateMeasure();
    }

    public void Refresh() { InvalidateMeasure(); Redraw(); }

    protected override Size MeasureOverride(Size available)
    {
        double h = RulerHeight + VisibleChannels().Count() * TraceHeight
                   + Below().Sum(d => DecoderHeight(_decoders[d])) + 8;
        return new Size(double.IsInfinity(available.Width) ? 600 : available.Width, h);
    }

    /// <summary>Höhe eines Dekoders: Abstand, Kopfzeile, Ergebniszeilen.</summary>
    private static double DecoderHeight(DecoderInstance d) => DecoderGap + DecoderHeader + d.RowNames.Length * DecoderRowHeight;

    /// <summary>Datenpakete, die direkt unter ihrem Signal stehen: Kanal → Dekoder und Ergebniszeile.</summary>
    private Dictionary<int, (int Decoder, int Row)> Lanes()
    {
        var lanes = new Dictionary<int, (int, int)>();
        var shown = VisibleChannels().ToHashSet();
        for (int d = 0; d < _decoders.Count; d++)
        {
            var dec = _decoders[d];
            if (dec.HasExtraRows) continue; // mit Bits/Übertragungen: als Block unten, alle Zeilen untereinander
            var rows = Enumerable.Range(0, dec.Decoder.Rows.Length).Select(r => (Row: r, Ch: dec.RowChannel(r))).Where(t => t.Ch >= 0).ToList();
            // ganz oder gar nicht: ist eine Zeile belegt oder ausgeblendet, kommt der Dekoder als Block nach unten
            if (rows.Any(t => !shown.Contains(t.Ch) || lanes.ContainsKey(t.Ch)) || rows.Select(t => t.Ch).Distinct().Count() != rows.Count) continue;
            foreach (var (r, ch) in rows) lanes[ch] = (d, r);
        }
        return lanes;
    }

    /// <summary>Dekoder ohne Platz unter einem Signal (Leitung noch nicht gefunden, ausgeblendet oder schon belegt).</summary>
    private List<int> Below()
    {
        var placed = Lanes().Values.Select(v => v.Decoder).ToHashSet();
        return Enumerable.Range(0, _decoders.Count).Where(d => !placed.Contains(d)).ToList();
    }

    private IEnumerable<int> VisibleChannels()
    {
        if (_capture == null) yield break;
        for (int ch = 0; ch < _capture.ChannelCount; ch++)
            if (ch >= _visible.Length || _visible[ch]) yield return ch;
    }

    // ---------- Ansicht steuern ----------

    /// <summary>
    /// Autoscale wie am Oszilloskop: das Geschehen auf den sichtbaren Kanälen (erste bis letzte Flanke, samt Trigger)
    /// füllt das Bild, stufenlos. Ohne Flanken: ganze Aufnahme.
    /// </summary>
    /// <summary>Zeit 0: der Trigger, ohne Trigger die Mitte der Aufnahme.</summary>
    public double Origin => _capture == null ? 0 : OriginOf(_capture);
    private static double OriginOf(Capture c) => c.TriggerIndex >= 0 ? c.TriggerIndex : Math.Floor(c.Length / 2.0);

    public void ZoomActivity()
    {
        if (_capture == null) return;
        var (a, b, gap) = ActivitySpan();
        if (a < 0)
        {
            // Kein einziger Wechsel im Bild: länger aufnehmen, bis Signal zu sehen ist (höchstens bis 0,2 s je Bild,
            // damit das Bild weiter flott kommt)
            ZoomFit();
            if (_capture.Duration < 0.2) AutoScaled?.Invoke(this, -1);
            return;
        }
        var c = _capture;
        long trig = c.TriggerIndex;
        double full = TimeBase.Fit(c.Duration) * TimeBase.Divisions * c.SampleRate;
        double samples, center;
        if (trig >= 0)
        {
            // Trigger in der Mitte, davor und danach gleich viel: so weit, dass alles Geschehen hineinpasst
            double half = Math.Max(Math.Max(trig - a, b - trig), 8) * 1.15;
            samples = Math.Min(full, 2 * half);
            center = trig;
        }
        else
        {
            // ohne Trigger: Zeit 0 (Mitte der Aufnahme) bleibt in der Bildmitte, Autoscale zoomt nur
            center = Origin;
            double half = Math.Max(Math.Max(center - a, b - center), 8) * 1.15;
            samples = Math.Min(full, 2 * half);
        }
        SetTimePerDiv(samples / TimeBase.Divisions / c.SampleRate);
        _viewStart = center - VisibleSamples / 2;
        Clamp(); Changed();
        // Ein Paket (es gibt eine ruhige Strecke) stößt an den Rand der Aufnahme: länger aufnehmen.
        // Ein Dauersignal (Takt) ohne Pause bleibt, wie es ist.
        long edge = Math.Max(2, c.Length / 50);
        bool cut = gap > c.Length / 4 && (a <= edge || b >= c.Length - edge);
        AutoScaled?.Invoke(this, cut ? -1 : samples / TimeBase.Divisions / c.SampleRate);
    }

    /// <summary>Lage der Triggerlinie im Bild (0 = links, 1 = rechts), null ohne Trigger.</summary>
    public double? TriggerFraction => _capture is { TriggerIndex: >= 0 } c ? (X(c.TriggerIndex) - NameWidth) / TraceWidth : null;

    /// <summary>
    /// Erste und letzte Stelle, an der sich ein sichtbarer Kanal ändert, und die längste ruhige Strecke
    /// (auch vor der ersten und nach der letzten Flanke); (-1, -1, 0) ohne Flanke.
    /// </summary>
    private (long, long, long) ActivitySpan()
    {
        var c = _capture!; int mask = 0;
        foreach (int ch in VisibleChannels()) mask |= 1 << ch;
        var smp = c.Samples; long first = -1, last = -1, gap = 0;
        if (mask == 0 || smp.Length < 2) return (-1, -1, 0);
        for (int i = 1; i < smp.Length; i++)
            if (((smp[i] ^ smp[i - 1]) & mask) != 0)
            {
                if (first < 0) { first = i - 1; gap = first; }
                else gap = Math.Max(gap, i - last);
                last = i;
            }
        if (first >= 0) gap = Math.Max(gap, smp.Length - last);
        return (first, last, gap);
    }

    public void ZoomFit()
    {
        if (_capture == null) return;
        SetTimePerDiv(TimeBase.Fit(_capture.Duration)); // volle 10 Felder
        _viewStart = FitStart;
        Changed();
    }

    /// <summary>Eine Stufe der Zeitbasis (1-2-5) feiner oder gröber; der Punkt unter xPixel bleibt stehen.</summary>
    public void ZoomAt(bool finer, double xPixel)
    {
        if (_capture == null) return;
        double next = finer ? TimeBase.Finer(TimePerDiv) : TimeBase.Coarser(TimePerDiv);
        if (next > TimeBase.Fit(_capture.Duration) * 1.01)
        {
            WantsLonger?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (next * TimeBase.Divisions * _capture.SampleRate / TraceWidth < 1.0 / 64) return;
        double anchor = _viewStart + (xPixel - NameWidth) * _spp;
        SetTimePerDiv(next);
        _viewStart = anchor - (xPixel - NameWidth) * _spp;
        Clamp();
        Changed();
        UserNavigated?.Invoke(this, EventArgs.Empty);
    }

    public void Zoom(bool finer) => ZoomAt(finer, ZoomAnchor(NameWidth + TraceWidth / 2));

    /// <summary>Wie am Oszilloskop: Zeit 0 (Trigger, ohne Trigger die Mitte der Aufnahme) bleibt beim Zoomen stehen,
    /// solange sie im Bild ist; sonst die Stelle unter der Maus.</summary>
    private double ZoomAnchor(double fallback)
    {
        if (_capture == null) return fallback;
        double x = X(Origin);
        return x >= NameWidth && x <= NameWidth + TraceWidth ? x : fallback;
    }

    /// <summary>Ansicht auf einen Sample-Bereich setzen.</summary>
    public void ShowRange(double from, double to)
    {
        if (_capture == null || to <= from) return;
        SetTimePerDiv(TimeBase.Fit((to - from) / _capture.SampleRate));
        _viewStart = from;
        Clamp();
        Changed();
    }

    public void ScrollTo(double sample)
    {
        _viewStart = sample;
        Clamp();
        Changed();
        UserNavigated?.Invoke(this, EventArgs.Empty);
    }

    public void SetCursors(bool on)
    {
        _cursorsOn = on;
        if (on && _capture != null)
        {
            _cursorA = _viewStart + VisibleSamples / 3;
            _cursorB = _viewStart + VisibleSamples * 2 / 3;
        }
        Redraw();
        CursorsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetCursorPositions(double a, double b)
    {
        _cursorA = a; _cursorB = b;
        Redraw();
        CursorsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Clamp()
    {
        if (_capture == null) { _viewStart = 0; return; }
        _viewStart = Math.Clamp(_viewStart, MinViewStart, MaxViewStart);
    }

    private void Changed()
    {
        Redraw();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        if (info.WidthChanged)
        {
            _spp *= Math.Max(10, info.PreviousSize.Width - NameWidth) / TraceWidth; // Zeit je Feld bleibt gleich
            Clamp(); Changed();
        }
        Redraw();
    }

    private double X(double sample) => NameWidth + (sample - _viewStart) / _spp;
    private double SampleAt(double x) => _viewStart + (x - NameWidth) * _spp;

    // ---------- Treffer ----------

    public Hit HitTest(Point p)
    {
        if (p.Y < RulerHeight) return new Hit(HitKind.Ruler, -1);
        double y = RulerHeight;
        var lanes = Lanes();
        foreach (int ch in VisibleChannels())
        {
            if (p.X < NameWidth && p.Y >= y + DataTop && p.Y < y + TraceHeight && lanes.TryGetValue(ch, out var lane))
                return new Hit(HitKind.DecoderName, lane.Decoder);
            if (p.Y < y + TraceHeight) return new Hit(p.X < NameWidth ? HitKind.ChannelName : HitKind.Trace, ch);
            y += TraceHeight;
        }
        foreach (int d in Below())
        {
            double h = DecoderHeight(_decoders[d]);
            // Kopfzeile und Namensspalte öffnen den Dialog
            if (p.Y < y + h) return new Hit(p.X < NameWidth || p.Y < y + DecoderGap + DecoderHeader ? HitKind.DecoderName : HitKind.Trace, d);
            y += h;
        }
        return new Hit(HitKind.None, -1);
    }

    // ---------- UART-Zeichen markieren ----------

    private static bool Inside(Annotation a, double from, double to) =>
        a.Value is >= 0 and <= 255 && (a.Start + a.End) / 2.0 >= Math.Min(from, to) && (a.Start + a.End) / 2.0 <= Math.Max(from, to);

    private byte[] BytesIn(int dec, double from, double to) =>
        dec >= _decoders.Count ? [] : _decoders[dec].Result.Where(a => Inside(a, from, to)).Select(a => (byte)a.Value).ToArray();

    private void Select(int dec, double from, double to)
    {
        _sel = BytesIn(dec, from, to) is { Length: > 0 } b ? (dec, from, to, b) : null;
        Redraw();
    }

    /// <summary>UART-Zeichen im Bereich (Samples) markieren.</summary>
    public void SelectRange(double from, double to)
    {
        int d = Enumerable.Range(0, _decoders.Count).FirstOrDefault(i => BytesIn(i, from, to).Length > 0, -1);
        if (d >= 0) Select(d, from, to);
    }

    /// <summary>UART-Zeichen unter der Maus; null, wenn dort keines ist oder die Kästchen zum Treffen zu schmal sind.</summary>
    private (int Dec, int Channel, Annotation Char)? CharAt(Point p)
    {
        if (_capture == null || p.X < NameWidth) return null;
        double y = RulerHeight, s = SampleAt(p.X);
        var lanes = Lanes();
        foreach (int ch in VisibleChannels())
        {
            if (_capture?.IsPreview != true && p.Y >= y + DataTop && p.Y < y + DataTop + DecoderRowHeight && lanes.TryGetValue(ch, out var lane)
                && _decoders[lane.Decoder].Result.FirstOrDefault(a => a.Value >= 0 && a.Start <= s && s < a.End) is { } hit)
                return (hit.End - hit.Start) / _spp >= 6 ? (lane.Decoder, ch, hit) : null;
            y += TraceHeight;
        }
        // Dekoder als Block unten (z. B. mit Bit- und Übertragungszeilen): dort zählen nur die Datenzeilen
        if (_capture?.IsPreview == true) return null;
        foreach (int d in Below())
        {
            var dec = _decoders[d];
            y += DecoderGap + DecoderHeader;
            for (int r = 0; r < dec.RowNames.Length; r++, y += DecoderRowHeight)
            {
                if (p.Y < y || p.Y >= y + DecoderRowHeight) continue;
                if (r >= dec.Decoder.Rows.Length || dec.RowChannel(r) is var ch && ch < 0) return null;
                var hit = dec.Result.FirstOrDefault(a => a.Row == r && a.Value >= 0 && a.Start <= s && s < a.End);
                return hit != null && (hit.End - hit.Start) / _spp >= 6 ? (d, ch, hit) : null;
            }
        }
        return null;
    }

    /// <summary>Rechtsklick: Kanal und markierte Zeichen; liegt der Klick neben der Markierung, gilt nur das Zeichen darunter.</summary>
    public (int Channel, byte[] Bytes)? PickAt(Point p)
    {
        if (CharAt(p) is not var (dec, ch, a)) return null;
        if (_sel is not { } s || s.Dec != dec || !Inside(a, s.From, s.To)) Select(dec, a.Start, a.End);
        return _sel is { } now ? (ch, now.Bytes) : null;
    }

    // ---------- Zeichnen ----------

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (_dirty || _picture == null)
        {
            _picture = new DrawingGroup();
            using (var pdc = _picture.Open()) DrawPicture(pdc, w, h);
            _picture.Freeze();
            _dirty = false;
        }
        dc.DrawDrawing(_picture);
        if (_capture == null || _dot is not double dot) return;

        double x = w - dot * TraceWidth;
        dc.PushClip(new RectangleGeometry(new Rect(NameWidth, 0, Math.Max(0, w - NameWidth), h)));
        double y = RulerHeight;
        foreach (int ch in VisibleChannels()) { DrawDot(dc, ch, y, x); y += TraceHeight; }
        dc.Pop();
    }

    /// <summary>Das ganze Bild einer Aufnahme.</summary>
    private void DrawPicture(DrawingContext dc, double w, double h)
    {
        dc.DrawRectangle(Theme.Background, null, new Rect(0, 0, w, h));
        dc.DrawRectangle(Theme.NamePanel, null, new Rect(0, 0, NameWidth, h));
        if (_capture == null)
        {
            DrawRuler(dc, w);
            DrawText(dc, Tr("Noch keine Aufnahme"), NameWidth + 24, RulerHeight + 28, Theme.Text, 16);
            DrawText(dc, Tr("Gerät wählen (ein angeschlossener ESP32 wird selbst erkannt) und ▶ Start drücken."), NameWidth + 24, RulerHeight + 54, Theme.TextDim, 13);
            DrawText(dc, Tr("„Erkennen“ findet danach UART, I²C und SPI samt Pins, Baudrate und Modus."), NameWidth + 24, RulerHeight + 74, Theme.TextDim, 13);
            return;
        }

        var traceClip = new RectangleGeometry(new Rect(NameWidth, 0, Math.Max(0, w - NameWidth), h));
        DrawNoData(dc, w, h);
        dc.PushClip(traceClip);
        DrawGrid(dc, w, h); // hinter den Signalen
        dc.Pop();
        double y = RulerHeight;
        var lanes = Lanes();
        foreach (int ch in VisibleChannels())
        {
            double dx0 = Math.Clamp(X(0), NameWidth, w), dx1 = Math.Clamp(X(_capture.Length), NameWidth, w);
            dc.DrawRectangle(Theme.Tint(ch, 0x10), null, new Rect(dx0, y + TracePad, Math.Max(0, dx1 - dx0), SignalHeight + LowLineOffset)); // Farbband genau von High bis zur Bezugslinie
            dc.PushClip(traceClip);
            DrawChannel(dc, ch, y);
            dc.Pop();
            DrawChannelName(dc, ch, y);
            if (lanes.TryGetValue(ch, out var lane)) DrawLane(dc, _decoders[lane.Decoder], lane.Row, ch, y + DataTop, w, traceClip);
            y += TraceHeight;
        }

        foreach (int d in Below())
        {
            var dec = _decoders[d];
            y += DecoderGap;
            var rowNames = dec.RowNames;
            double blockH = DecoderHeader + rowNames.Length * DecoderRowHeight;
            double bx0 = Math.Clamp(X(0), NameWidth, w), bx1 = Math.Clamp(X(_capture.Length), NameWidth, w);
            dc.DrawRectangle(Theme.DecoderBand, null, new Rect(bx0, y, Math.Max(0, bx1 - bx0), blockH));
            dc.DrawLine(Theme.Separator, new Point(0, y - 0.5), new Point(w, y - 0.5));
            DrawDecoderHeader(dc, dec, y, w);
            y += DecoderHeader;
            for (int r = 0; r < rowNames.Length; r++)
            {
                string rowName = rowNames[r] == dec.Decoder.Name ? Tr("Daten") : rowNames[r];
                DrawText(dc, rowName, 14, y + 5, Theme.TextDim, 11.5, maxWidth: NameWidth - 18);
                dc.PushClip(traceClip);
                if (r == 0 && dec.RateWarning != null)
                    DrawText(dc, "⚠ " + dec.RateWarning, NameWidth + 8, y + 4, Theme.ErrorText, 12);
                else if (r == 0 && dec.Error != null)
                    DrawText(dc, "⚠ " + dec.Error + Tr(" – „Erkennen“ sucht die Leitung, Doppelklick auf die Kopfzeile legt sie fest"), NameWidth + 8, y + 4, Theme.ErrorText, 12);
                else if (r == 0 && dec.Result.Count == 0)
                    DrawText(dc, Tr("keine Daten in diesem Bild – ein Trigger auf diese Leitung wartet darauf"), NameWidth + 8, y + 4, Theme.TextDim, 12);
                else
                    DrawAnnotations(dc, dec, r, y);
                dc.Pop();
                y += DecoderRowHeight;
            }
        }

        dc.DrawLine(Theme.Separator, new Point(NameWidth - 0.5, RulerHeight), new Point(NameWidth - 0.5, h));
        dc.PushClip(traceClip);
        if (_capture.TriggerIndex >= 0)
        {
            double tx = X(_capture.TriggerIndex);
            dc.DrawLine(Theme.Trigger, new Point(tx, RulerHeight), new Point(tx, h));
        }
        if (_cursorsOn) DrawCursors(dc, h);
        dc.Pop();
        DrawRuler(dc, w);
    }

    /// <summary>Langer Text, dann kürzere Fassungen für schmale Kästchen.</summary>
    private static IEnumerable<string> ShortForms(string text)
    {
        yield return text;
        int q = text.IndexOf('\'');
        if (q >= 0 && text.LastIndexOf('\'') is var q2 && q2 > q)
        {
            yield return text[q..(q2 + 1)]; // 'H'
            if (q2 - q == 2) yield return text[q + 1] == ' ' ? "␣" : text[(q + 1)..q2]; // H: so bleibt ein Satz auch in schmalen Kästchen lesbar
        }
        var first = text.Split(' ')[0];
        if (first.StartsWith("0x")) yield return first[2..];                                       // 48
        var last = text.Split(' ')[^1];
        if (last != text && last.Length <= 3 && last != "'") yield return last;                                  // \r
    }

    /// <summary>Vor dem ersten und nach dem letzten Sample gibt es keine Daten: grau abdecken und beschriften.</summary>
    private void DrawNoData(DrawingContext dc, double w, double h)
    {
        var cap = _capture!;
        double x0 = X(0), x1 = X(cap.Length);
        if (x0 > NameWidth)
        {
            dc.DrawRectangle(Theme.NoData, null, new Rect(NameWidth, RulerHeight, x0 - NameWidth, h - RulerHeight));
            if (x0 - NameWidth > 190 && cap.TriggerIndex == 0) // nur ganz lesbar, nie abgeschnitten
                DrawText(dc, Tr("vor dem Trigger keine Daten"), NameWidth + 6, h - 20, Theme.TextDim, 11, maxWidth: x0 - NameWidth - 10);
        }
        if (x1 < w)
            dc.DrawRectangle(Theme.NoData, null, new Rect(x1, RulerHeight, w - x1, h - RulerHeight));
    }

    /// <summary>Links: eigener Name (falls vergeben) und ein Fähnchen in Kanalfarbe mit der Kanalnummer.</summary>
    private void DrawChannelName(DrawingContext dc, int ch, double y)
    {
        const double tagW = 40, tagH = 20, tip = 8;
        double right = NameWidth - 6, top = y + TracePad + (SignalHeight - tagH) / 2;
        var fill = Theme.Frozen(Theme.Channel[ch % 16]);
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            double x0 = right - tagW - tip;
            g.BeginFigure(new Point(x0, top), true, true);
            g.LineTo(new Point(right - tip, top), true, false);
            g.LineTo(new Point(right, top + tagH / 2), true, false);
            g.LineTo(new Point(right - tip, top + tagH), true, false);
            g.LineTo(new Point(x0, top + tagH), true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(fill, null, geo);
        var label = Text($"D{ch}", Theme.TextOnColor, 11.5, mono: true);
        label.SetFontWeight(FontWeights.Bold);
        dc.DrawText(label, new Point(right - tip - tagW + (tagW - label.Width) / 2, top + (tagH - label.Height) / 2));

        string name = ch < _names.Length && !string.IsNullOrWhiteSpace(_names[ch]) ? _names[ch] : $"D{ch}";
        if (name != $"D{ch}")
            DrawText(dc, name, 10, y + TracePad + SignalHeight / 2 - 9, Theme.Text, 12.5, maxWidth: NameWidth - tagW - tip - 22);
    }

    /// <summary>Datenpaket direkt unter seinem Signal, links Dekoder und z. B. Baudrate.</summary>
    private void DrawLane(DrawingContext dc, DecoderInstance dec, int row, int ch, double top, double w, Geometry clip)
    {
        string name = dec.Decoder.Rows.Length > 1 ? $"{dec.Decoder.Name} {dec.Decoder.Rows[row]}" : dec.Decoder.Name;
        if (dec.Summary.StartsWith($"D{ch} · ")) name += dec.Summary[$"D{ch}".Length..]; // "UART · 115200 Bd"
        DrawText(dc, name, 10, top + 4, Theme.Text, 11.5, maxWidth: NameWidth - 16);
        dc.PushClip(clip);
        // Übersicht einer langen Aufnahme: die Zeile bleibt stehen (nichts springt), dekodiert wird nach dem Laden
        if (_capture?.IsPreview == true) DrawText(dc, Tr("wird nach dem Laden dekodiert …"), NameWidth + 8, top + 4, Theme.TextDim, 12);
        else if (dec.RateWarning != null) DrawText(dc, "⚠ " + dec.RateWarning, NameWidth + 8, top + 4, Theme.ErrorText, 12);
        else if (dec.Error != null) DrawText(dc, "⚠ " + dec.Error, NameWidth + 8, top + 4, Theme.ErrorText, 12);
        else if (dec.Result.Count == 0) DrawText(dc, Tr("keine Daten in diesem Bild – ein Trigger auf diese Leitung wartet darauf"), NameWidth + 8, top + 4, Theme.TextDim, 12);
        else DrawAnnotations(dc, dec, row, top);
        dc.Pop();
    }

    /// <summary>Kopfzeile eines Dekoders: Name fett, dahinter was erkannt bzw. eingestellt ist.</summary>
    private void DrawDecoderHeader(DrawingContext dc, DecoderInstance dec, double y, double w)
    {
        var name = Text(dec.Decoder.Name, Theme.Text, 12.5);
        name.SetFontWeight(FontWeights.SemiBold);
        dc.DrawText(name, new Point(10, y + 2));
        string info = dec.Error == null ? dec.Summary : "";
        if (dec.IsAuto) info = (info.Length > 0 ? info + "   " : "") + "· Auto";
        if (info.Length > 0) DrawText(dc, info, NameWidth + 8, y + 3, Theme.TextDim, 11.5, maxWidth: Math.Max(10, w - NameWidth - 16));
    }

    /// <summary>Kleiner Punkt, nur wenig dicker als die Linie (1,5 px), fährt die Kennlinie ab.</summary>
    private void DrawDot(DrawingContext dc, int ch, double top, double x)
    {
        long smp = (long)SampleAt(x);
        if (smp < 0 || smp >= _capture!.Length) return;
        double y = _capture.Bit(ch, (int)smp) ? top + TracePad : top + TracePad + SignalHeight;
        dc.DrawEllipse(Theme.Frozen(Theme.Channel[ch % 16]), null, new Point(x, y), 2, 2);
    }

    private void DrawChannel(DrawingContext dc, int ch, double top)
    {
        double vs = _viewStart, ve = _viewStart + VisibleSamples;
        if (_detail is not { } d) { DrawTrace(dc, ch, top, _capture!, 0, 1, vs, ve); return; }
        // feiner Ausschnitt, daneben die grobe Übersicht
        double d0 = d.Off, d1 = d.Off + d.Seg.Length * d.K;
        if (vs < d0) DrawTrace(dc, ch, top, _capture!, 0, 1, vs, Math.Min(ve, d0));
        if (ve > d1) DrawTrace(dc, ch, top, _capture!, 0, 1, Math.Max(vs, d1), ve);
        if (ve > d0 && vs < d1) DrawTrace(dc, ch, top, d.Seg, d.Off, d.K, Math.Max(vs, d0), Math.Min(ve, d1));
    }

    /// <summary>Kennlinie von <paramref name="cap"/> zwischen <paramref name="from"/> und <paramref name="to"/>
    /// (in Samples der angezeigten Aufnahme); Sample i von cap liegt bei off + i·scale.</summary>
    private void DrawTrace(DrawingContext dc, int ch, double top, Capture cap, double off, double scale, double from, double to)
    {
        double X(double i) => this.X(off + i * scale);
        double SampleAt(double x) => (this.SampleAt(x) - off) / scale;
        double yHigh = top + TracePad, yLow = yHigh + SignalHeight;
        var color = Theme.Channel[ch % 16];
        var pen = new Pen(new SolidColorBrush(color), 1.5); pen.Freeze();
        var dense = new SolidColorBrush(Color.FromArgb(0x90, color.R, color.G, color.B)); dense.Freeze();
        var highs = new List<Rect>(); // Fläche unter High-Pegel

        long s0 = Math.Max(0, (long)Math.Floor((from - off) / scale));
        long s1 = Math.Min(cap.Length, (long)Math.Ceiling((to - off) / scale) + 1);
        if (s0 >= s1) return;
        var edges = cap.Edges(ch);
        bool lev = cap.Bit(ch, (int)s0);
        double left = Math.Max(Math.Max(NameWidth, this.X(from)), X(s0)), right = Math.Min(Math.Min(ActualWidth, this.X(to)), X(s1));
        if (right <= left) return;

        var geo = new StreamGeometry();
        var blocks = new List<Rect>();
        double highFrom = lev ? left : double.NaN;
        void EndHigh(double x) { if (!double.IsNaN(highFrom) && x > highFrom) highs.Add(new Rect(highFrom, yHigh, x - highFrom, yLow + LowLineOffset - yHigh)); highFrom = double.NaN; }
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(left, lev ? yHigh : yLow), false, false);
            double lastX = left;
            int k = Capture.FirstEdgeAtOrAfter(edges, s0 + 1);
            while (k < edges.Length && edges[k] < s1)
            {
                double x = Math.Clamp(X(edges[k]), left, right);
                int px = (int)Math.Floor(x);
                // alle Flanken bis zum Ende dieses Pixels überspringen
                long nextPixelSample = (long)Math.Ceiling(SampleAt(px + 1));
                int k2 = Math.Max(k + 1, Capture.FirstEdgeAtOrAfter(edges, nextPixelSample));
                int n = k2 - k;
                g.LineTo(new Point(x, lev ? yHigh : yLow), true, false);
                if (n == 1)
                {
                    lev = !lev;
                    g.LineTo(new Point(x, lev ? yHigh : yLow), true, false);
                    if (lev) highFrom = x; else EndHigh(x);
                    lastX = x;
                }
                else
                {
                    // viele Wechsel in einem Pixel: als Block zeichnen
                    int last = edges[k2 - 1];
                    double xe = Math.Max(px + 1, X(last));
                    EndHigh(x);
                    blocks.Add(new Rect(x, yHigh, Math.Max(1, xe - x), yLow - yHigh));
                    lev = cap.Bit(ch, last);
                    if (lev) highFrom = xe;
                    g.BeginFigure(new Point(xe, lev ? yHigh : yLow), false, false);
                    lastX = xe;
                }
                k = k2;
            }
            if (right > lastX) g.LineTo(new Point(right, lev ? yHigh : yLow), true, false);
        }
        EndHigh(right);
        geo.Freeze();
        if (highs.Count > 0)
        {
            var hg = new GeometryGroup();
            foreach (var r in highs) hg.Children.Add(new RectangleGeometry(r));
            hg.Freeze();
            dc.DrawGeometry(Theme.Tint(ch, 0x22), null, hg);
        }
        dc.DrawGeometry(null, pen, geo);
        if (blocks.Count > 0)
        {
            var bg = new GeometryGroup();
            foreach (var b in blocks) bg.Children.Add(new RectangleGeometry(b));
            bg.Freeze();
            dc.DrawGeometry(dense, null, bg);
        }
    }

    private void DrawAnnotations(DrawingContext dc, DecoderInstance dec, int row, double top)
    {
        var list = dec.ListFor(row);
        if (list.Count == 0) return;
        double vs = _viewStart, ve = _viewStart + VisibleSamples;
        // erstes Element, das rechts vom linken Rand endet (Liste nach Start sortiert)
        int lo = 0, hi = list.Count;
        while (lo < hi) { int mid = (lo + hi) >>> 1; if (list[mid].Start < vs) lo = mid + 1; else hi = mid; }
        int first = Math.Max(0, lo - 8);
        double lastRight = double.NegativeInfinity;
        for (int i = first; i < list.Count; i++)
        {
            var a = list[i];
            if (a.Start > ve) break;
            if (a.Row != row || a.End < vs) continue;
            double x0 = X(a.Start), x1 = X(a.End);
            if (x1 - x0 < 1) x1 = x0 + 1;
            if (x1 <= lastRight) continue; // dicht an dicht: zusammenfassen
            x0 = Math.Max(x0, lastRight);
            var (fill, border, textBrush) = Theme.Annotation[(int)a.Kind % Theme.Annotation.Length];
            var rect = new Rect(x0 + 0.5, top + 3.5, Math.Max(1, x1 - x0 - 1), DecoderRowHeight - 7);
            if (_sel is { } sel && sel.Dec < _decoders.Count && _decoders[sel.Dec] == dec && Inside(a, sel.From, sel.To))
                (fill, textBrush) = (border.Brush, Theme.TextOnColor); // markiert: gleiche Größe, nur kräftig gefüllt
            dc.DrawRoundedRectangle(fill, rect.Width > 4 ? border : null, rect, Math.Min(4, rect.Width / 2), 4);
            // passt der Text nicht, kürzere Fassungen probieren: "0x48 'H'" -> "'H'" -> "48"
            foreach (var t in ShortForms(a.Text))
            {
                var ft = Text(t, textBrush, 11, mono: true);
                if (ft.Width + 6 > rect.Width) continue;
                dc.DrawText(ft, new Point(rect.X + (rect.Width - ft.Width) / 2, rect.Y + (rect.Height - ft.Height) / 2));
                break;
            }
            lastRight = x1;
        }
    }

    private void DrawCursors(DrawingContext dc, double h)
    {
        double xa = X(_cursorA), xb = X(_cursorB);
        dc.DrawRectangle(Theme.CursorBand, null, new Rect(Math.Min(xa, xb), RulerHeight, Math.Abs(xb - xa), h - RulerHeight));
        dc.DrawLine(Theme.CursorA, new Point(xa, RulerHeight), new Point(xa, h));
        dc.DrawLine(Theme.CursorB, new Point(xb, RulerHeight), new Point(xb, h));
    }

    /// <summary>
    /// Punktiertes Raster wie am Oszilloskop: senkrecht 10 Felder je Bildbreite, gezählt ab dem Trigger,
    /// waagerecht je Kanal eine Bezugslinie direkt unter Low, immer sichtbar: Das Signal liegt bei Low darauf und hebt sich bei High ab.
    /// </summary>
    private void DrawGrid(DrawingContext dc, double w, double h)
    {
        double half = HalfStep ? TraceWidth / TimeBase.Divisions / 2 : 0;
        foreach (var (x, _) in DivisionLines())
        {
            dc.DrawLine(Theme.Grid, new Point(x, RulerHeight), new Point(x, h));
            if (half > 0) dc.DrawLine(Theme.Grid, new Point(x + half, RulerHeight), new Point(x + half, h));
        }
        double y = RulerHeight + TracePad + SignalHeight + LowLineOffset;
        foreach (int _ in VisibleChannels()) // gehört zum Kanal: ausgeblendet = keine Linie
        {
            dc.DrawLine(Theme.LowLine, new Point(NameWidth, y), new Point(w, y));
            y += TraceHeight;
        }
    }

    /// <summary>2er-Stufen (2 ms, 20 ms …) zusätzlich halbieren: 4 ms, 5 ms, 6 ms statt krummer Fünftel zu 0,4 ms.</summary>
    private bool HalfStep => TimePerDiv is > 0 and var t && Math.Round(t / Math.Pow(10, Math.Floor(Math.Log10(t) + 1e-9))) == 2;

    /// <summary>Feldlinien im Bild: Pixelposition und Nummer (0 = Trigger bzw. Anfang); eine mehr links für die Unterteilung.</summary>
    private IEnumerable<(double X, long N)> DivisionLines()
    {
        double origin = Origin;
        double step = TimePerDiv * _capture!.SampleRate; // Samples je Feld
        long first = (long)Math.Floor((_viewStart - origin) / step + 1e-6), last = (long)Math.Floor((_viewStart + VisibleSamples - origin) / step + 1e-6);
        for (long n = first; n <= last; n++) yield return (X(origin + n * step), n);
    }

    private void DrawRuler(DrawingContext dc, double w)
    {
        dc.DrawRectangle(Theme.Ruler, null, new Rect(0, 0, w, RulerHeight));
        dc.DrawLine(Theme.Separator, new Point(0, RulerHeight - 0.5), new Point(w, RulerHeight - 0.5));
        if (_capture == null) return;
        double rate = _capture.SampleRate;
        double perDiv = TimePerDiv, divPx = perDiv * rate / _spp; // Abstand der Feldlinien in Pixeln (Autoscale zoomt stufenlos)
        var marks = CursorTimeMarks(w);
        void Label(string s, double x)
        {
            var t = Text(s, Theme.TextDim, 11);
            var r = new Rect(x - 3, 0, t.Width + 6, 16);
            if (!marks.Any(m => m.R.IntersectsWith(r))) dc.DrawText(t, new Point(x, 3));
        }
        foreach (var (x, n) in DivisionLines())
        {
            dc.DrawLine(Theme.Tick, new Point(x, RulerHeight - 10), new Point(x, RulerHeight));
            Label(Units.Time(n * perDiv), x + 3);
            int parts = HalfStep ? 4 : 5; // kleine Striche immer auf glatten Werten
            for (int m = 1; m < parts; m++)
            {
                double xm = x + divPx * m / parts;
                bool middle = HalfStep && m == 2;
                dc.DrawLine(Theme.Tick, new Point(xm, RulerHeight - (middle ? 10 : 4)), new Point(xm, RulerHeight));
                if (middle && divPx >= 110) Label(Units.Time((n + 0.5) * perDiv), xm + 3);
            }
        }
        if (_capture.TriggerIndex >= 0)
        {
            double tx = X(_capture.TriggerIndex);
            if (tx >= NameWidth && tx <= w)
            {
                var tri = new StreamGeometry();
                using (var g = tri.Open())
                {
                    g.BeginFigure(new Point(tx - 6, RulerHeight - 9), true, true);
                    g.LineTo(new Point(tx + 6, RulerHeight - 9), true, false);
                    g.LineTo(new Point(tx, RulerHeight - 1), true, false);
                }
                tri.Freeze();
                dc.DrawGeometry(Theme.TriggerMark, null, tri);
                // Fähnchen „T“ = hier hat der Trigger ausgelöst
                dc.DrawRoundedRectangle(Theme.TriggerMark, null, new Rect(tx + 3, 2, 14, 15), 3, 3);
                DrawText(dc, "T", tx + 6, 2, Theme.TextOnColor, 11);
            }
        }
        dc.DrawRectangle(Theme.Ruler, null, new Rect(0, 0, NameWidth, RulerHeight));
        dc.DrawLine(Theme.Separator, new Point(NameWidth - 0.5, 0), new Point(NameWidth - 0.5, RulerHeight));
        DrawText(dc, Units.Time(perDiv) + Tr("/Feld"), 10, 0, Theme.Text, 12, maxWidth: NameWidth - 14);
        DrawText(dc, _capture.IsPreview ? Tr("Übersicht") : Units.Frequency(rate) + " · " + Units.Count(_capture.Length), 10, 14, Theme.TextDim, 10.5, maxWidth: NameWidth - 14);
        if (_cursorsOn)
        {
            DrawCursorTimeMarks(dc, marks);
            DrawCursorFlag(dc, X(_cursorA), "A", Theme.CursorA.Brush);
            DrawCursorFlag(dc, X(_cursorB), "B", Theme.CursorB.Brush);
        }
    }

    /// <summary>
    /// Zeiten von A und B oben im Lineal (Schild in der Farbe des Cursors), dazwischen Δt, wenn Platz ist.
    /// Liegen A und B dicht beieinander, weicht das linke Schild nach links und das rechte nach rechts aus.
    /// Feldzahlen, die ein Schild berühren, lässt das Lineal weg.
    /// </summary>
    private List<(Rect R, FormattedText T, Brush? Bg)> CursorTimeMarks(double w)
    {
        var marks = new List<(Rect, FormattedText, Brush?)>();
        if (!_cursorsOn || _capture == null) return marks;
        double rate = _capture.SampleRate, origin = Origin;
        const double top = 1, height = 14, pad = 4, size = 10.5;
        var a = (X: X(_cursorA), T: Text(Units.Time((_cursorA - origin) / rate), Theme.TextOnColor, size), B: Theme.CursorA.Brush);
        var b = (X: X(_cursorB), T: Text(Units.Time((_cursorB - origin) / rate), Theme.TextOnColor, size), B: Theme.CursorB.Brush);
        var (l, r) = a.X <= b.X ? (a, b) : (b, a);
        double lw = l.T.Width + 2 * pad, rw = r.T.Width + 2 * pad;
        double lx = l.X - lw / 2, rx = r.X - rw / 2;
        if (lx + lw + 2 > rx) // überlappen: auseinanderschieben, die Mitte zwischen den Cursorn bleibt die Grenze
        {
            double mid = (l.X + r.X) / 2;
            lx = Math.Min(lx, mid - 1 - lw);
            rx = Math.Max(rx, mid + 1);
        }
        bool lIn = l.X >= NameWidth && l.X <= w, rIn = r.X >= NameWidth && r.X <= w;
        lx = Math.Clamp(lx, NameWidth, Math.Max(NameWidth, w - lw));
        rx = Math.Clamp(rx, NameWidth, Math.Max(NameWidth, w - rw));
        if (lIn) marks.Add((new Rect(lx, top, lw, height), l.T, l.B));
        if (rIn) marks.Add((new Rect(rx, top, rw, height), r.T, r.B));
        if (lIn && rIn)
        {
            var dt = Text("Δt " + Units.Time(Math.Abs(_cursorB - _cursorA) / rate), Theme.TextDim, size);
            double dw = dt.Width + 2 * pad, dx = (l.X + r.X) / 2 - dw / 2;
            if (dx >= lx + lw + 6 && dx + dw <= rx - 6) marks.Add((new Rect(dx, top, dw, height), dt, null));
        }
        return marks;
    }

    private static void DrawCursorTimeMarks(DrawingContext dc, List<(Rect R, FormattedText T, Brush? Bg)> marks)
    {
        foreach (var (r, t, bg) in marks)
        {
            if (bg != null) dc.DrawRoundedRectangle(bg, null, r, 3, 3);
            dc.DrawText(t, new Point(r.X + (r.Width - t.Width) / 2, r.Y + (r.Height - t.Height) / 2));
        }
    }

    private void DrawCursorFlag(DrawingContext dc, double x, string label, Brush b)
    {
        if (x < NameWidth || x > ActualWidth) return;
        dc.DrawRoundedRectangle(b, null, new Rect(x - 8, RulerHeight - 17, 16, 16), 3, 3);
        DrawText(dc, label, x - 4, RulerHeight - 17, Theme.TextOnColor, 11);
    }

    private FormattedText Text(string s, Brush b, double size, bool mono = false) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, mono ? _mono : _face, size, b,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private void DrawText(DrawingContext dc, string s, double x, double y, Brush b, double size, double maxWidth = 0, bool mono = false)
    {
        var ft = Text(s, b, size, mono);
        if (maxWidth > 0) { ft.MaxTextWidth = maxWidth; ft.Trimming = TextTrimming.CharacterEllipsis; ft.MaxLineCount = 1; }
        dc.DrawText(ft, new Point(x, y));
    }

    // ---------- Maus ----------

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_capture == null) return;
        var p = e.GetPosition(this);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            ScrollTo(_viewStart - e.Delta / 120.0 * VisibleSamples / 10);
        else
            ZoomAt(e.Delta > 0, ZoomAnchor(Math.Max(p.X, NameWidth)));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        var p = e.GetPosition(this);
        if (e.ClickCount == 2)
        {
            var hit = HitTest(p);
            if (hit.Kind is HitKind.ChannelName or HitKind.DecoderName) { NameDoubleClick?.Invoke(this, hit); e.Handled = true; return; }
        }
        if (_capture == null || p.X < NameWidth) return;
        _dragCursor = 0;
        if (_cursorsOn)
        {
            if (Math.Abs(p.X - X(_cursorA)) < 5) _dragCursor = 1;
            else if (Math.Abs(p.X - X(_cursorB)) < 5) _dragCursor = 2;
        }
        if (_dragCursor == 0 && NearTrigger(p)) _dragCursor = 3; // Triggerlinie: Bild läuft mit, beim Loslassen gilt die neue Lage
        if (_dragCursor == 0 && CharAt(p) is var (dec, _, a))
        {
            Select(dec, a.Start, a.End);
            _selecting = true; _selectAnchor = (a.Start + a.End) / 2.0;
            CaptureMouse();
            e.Handled = true;
            return;
        }
        if (_sel != null) { _sel = null; Redraw(); }
        _dragFrom = p; _dragStartView = _viewStart;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_selecting && IsMouseCaptured)
        {
            // Anfang bleibt, das Zeichen unter der Maus zählt mit, auch wenn sie senkrecht daneben liegt
            if (_sel is not { } sel) return;
            double s = SampleAt(p.X);
            var under = _decoders[sel.Dec].Result.FirstOrDefault(c => c.Start <= s && s < c.End);
            double to = under == null ? s : (under.Start + under.End) / 2.0;
            double start = _selectAnchor;
            if (BytesIn(sel.Dec, start, to).Length > 0) Select(sel.Dec, start, to);
            return;
        }
        if (_dragFrom is { } from && IsMouseCaptured)
        {
            if (_dragCursor == 3) { ScrollTo(_dragStartView - (p.X - from.X) * _spp); return; }
            if (_dragCursor != 0)
            {
                double s = Math.Clamp(SampleAt(p.X), 0, _capture!.Length);
                if (_dragCursor == 1) _cursorA = s; else _cursorB = s;
                Redraw();
                CursorsChanged?.Invoke(this, EventArgs.Empty);
            }
            else ScrollTo(_dragStartView - (p.X - from.X) * _spp);
            return;
        }
        bool nearCursor = _cursorsOn && p.X >= NameWidth &&
                          (Math.Abs(p.X - X(_cursorA)) < 5 || Math.Abs(p.X - X(_cursorB)) < 5) || NearTrigger(p);
        Cursor = nearCursor ? Cursors.SizeWE : CharAt(p) != null ? Cursors.IBeam : p.X >= NameWidth && _capture != null ? Cursors.Hand : Cursors.Arrow;
    }

    /// <summary>Maus auf der Triggerlinie (±5 Pixel) oder ihrem Fähnchen im Lineal.</summary>
    private bool NearTrigger(Point p)
    {
        if (_capture is not { TriggerIndex: >= 0 } c || p.X < NameWidth) return false;
        double tx = X(c.TriggerIndex);
        return Math.Abs(p.X - tx) < 5 || (p.Y < RulerHeight && p.X >= tx - 6 && p.X <= tx + 18);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_dragCursor == 3 && TriggerFraction is double f) TriggerMoved?.Invoke(this, Math.Clamp(f, 0, 1));
        // im Lauf ganz herausgezoomt verschoben: neue Trigger-Lage, die nächste Aufnahme holt den Bereich
        else if (_dragCursor == 0 && _dragFrom != null && !_selecting && LiveRange != null && TriggerFraction is double g)
            TriggerMoved?.Invoke(this, Math.Clamp(g, 0.05, 0.95));
        _dragFrom = null; _dragCursor = 0; _selecting = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }
}
