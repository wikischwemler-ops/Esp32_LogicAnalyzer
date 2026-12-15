using System.IO;
using System.IO.Ports;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LogicAnalyzer.Core;
using LogicAnalyzer.Core.Decoders;
using LogicAnalyzer.Core.Devices;
using LogicAnalyzer.Core.Files;
using Microsoft.Win32;

namespace Esp32LogicAnalyzer;

public partial class MainWindow : Window
{
    private static readonly int[] SampleCounts =
        [1_000, 2_000, 5_000, 10_000, 20_000, 50_000, 100_000, 140_000, 200_000, 500_000, 1_000_000, 2_000_000, 5_000_000, 8_000_000];
    private static readonly double[] Rates =
        [1e3, 2e3, 5e3, 10e3, 20e3, 40e3, 50e3, 100e3, 200e3, 400e3, 500e3, 1e6, 2e6, 4e6, 5e6, 10e6, 20e6, 25e6, 40e6, 50e6, 80e6];

    /// <summary>Wählbare Zeit je Feld. Länger als 50 ms geht nicht: Die Firmware bricht nach 1 s ab.</summary>
    private static readonly double[] TimeSteps =
        [5e-6, 10e-6, 20e-6, 50e-6, 100e-6, 200e-6, 500e-6, 1e-3, 2e-3, 5e-3, 10e-3, 20e-3, 50e-3];

    private const string DemoItem = "Demo-Gerät";
    private const string WlanItem = "WLAN (Websocket)";
    private const string FoundSuffix = " – Logic Analyzer";
    // COM-Port -> true, wenn dort ein SUMP-Gerät geantwortet hat (false: geprüft, keine Antwort)
    private readonly Dictionary<string, bool> _probed = [];
    private bool _scanning;

    private readonly Settings _settings = Settings.Load();
    private ILogicDevice? _device;
    private string? _deviceKey;
    private CancellationTokenSource? _runCts;
    private Capture? _capture;
    private string[] _names = Enumerable.Range(0, 16).Select(i => $"D{i}").ToArray();
    private bool[] _visible = Enumerable.Repeat(true, 16).ToArray();
    private readonly List<DecoderInstance> _decoders = [];
    private string? _filePath;
    private bool _updatingScroll;

    public MainWindow()
    {
        InitializeComponent();
        // immer mittig auf dem Hauptmonitor öffnen (CenterScreen nähme den Monitor mit der Maus)
        var area = SystemParameters.WorkArea;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = Math.Min(Width, area.Width); Height = Math.Min(Height, area.Height);
        Left = area.Left + (area.Width - Width) / 2; Top = area.Top + (area.Height - Height) / 2;
        FillDevices();
        FillLists(null);
        Loaded += async (_, _) => await ScanPortsAsync(selectFound: true);
        HostBox.Text = _settings.Host;
        foreach (ComboBoxItem it in RepeatBox.Items)
            if ((string)it.Tag == _settings.DotCrossingMs.ToString()) RepeatBox.SelectedItem = it;
        foreach (ComboBoxItem it in PositionBox.Items)
            if ((string)it.Tag == _settings.TriggerPosition.ToString()) PositionBox.SelectedItem = it;
        View.ViewChanged += (_, _) => UpdateScrollBar();
        View.UserNavigated += (_, _) => AutoscaleToggle.IsChecked = false; // wer zoomt oder schiebt, will die Ansicht behalten
        View.CursorsChanged += (_, _) => UpdateCursorText();
        View.NameDoubleClick += View_NameDoubleClick;
        TriggerBox.SelectionChanged += (_, _) => SuggestEdge();
        foreach (var box in new[] { TriggerBox, EdgeBox, PositionBox, TimeBox, SamplesBox })
            box.SelectionChanged += (_, _) => _changed.TrySetResult();
        foreach (var mode in new[] { ModeAuto, ModeNormal, ModeSingle })
            mode.Checked += (_, _) => _changed.TrySetResult();
        View.MouseRightButtonUp += View_MouseRightButtonUp;
        Closing += (_, _) => { SaveSettings(); _runCts?.Cancel(); };
        PreviewKeyDown += Window_PreviewKeyDown;
        UpdateTitle();
    }

    // ---------- Geräte ----------

    private void FillDevices()
    {
        string? keep = DeviceBox.SelectedItem is string cur ? PortOf(cur) : PortOf(_settings.Device);
        DeviceBox.Items.Clear();
        DeviceBox.Items.Add(DemoItem);
        foreach (var p in SerialPort.GetPortNames().Distinct().OrderBy(p => p.Length).ThenBy(p => p))
            DeviceBox.Items.Add(_probed.TryGetValue(p, out bool found) && found ? p + FoundSuffix : p);
        DeviceBox.Items.Add(WlanItem);
        string? sel = DeviceBox.Items.Cast<string>().FirstOrDefault(i => PortOf(i) == keep);
        DeviceBox.SelectedItem = sel ?? DemoItem;
    }

    /// <summary>„COM14 – Logic Analyzer“ -> „COM14“; andere Einträge bleiben unverändert.</summary>
    private static string? PortOf(string? item) =>
        item != null && item.EndsWith(FoundSuffix) ? item[..^FoundSuffix.Length] : item;

    /// <summary>Prüft alle noch nicht geprüften COM-Ports mit der SUMP-Kennungsabfrage.</summary>
    private async Task ScanPortsAsync(bool selectFound)
    {
        if (_scanning) return;
        _scanning = true;
        try
        {
            var ports = SerialPort.GetPortNames().Distinct()
                .Where(p => !_probed.ContainsKey(p) && p != _deviceKey).ToList();
            if (ports.Count == 0) return;
            Status("Suche Logic Analyzer an den COM-Ports …");
            var results = await Task.WhenAll(ports.Select(p =>
                Task.Run(() => (p, ok: SumpDevice.Probe(p, TimeSpan.FromSeconds(1.5))))));
            foreach (var (p, ok) in results) _probed[p] = ok;

            var found = results.Where(r => r.ok).Select(r => r.p).ToList();
            bool userChoseDevice = DeviceBox.SelectedItem is string cur && cur != DemoItem && PortOf(cur) != _settings.Device;
            FillDevices();
            if (found.Count > 0 && selectFound && !userChoseDevice && _device == null)
            {
                string? pick = found.Contains(_settings.Device ?? "") ? _settings.Device : found[0];
                DeviceBox.SelectedItem = DeviceBox.Items.Cast<string>().FirstOrDefault(i => PortOf(i) == pick);
            }
            Status(found.Count > 0
                ? "Logic Analyzer erkannt: " + string.Join(", ", found)
                : "Kein Logic Analyzer an den COM-Ports gefunden");
        }
        finally { _scanning = false; }
    }

    private async void DeviceBox_DropDownOpened(object? sender, EventArgs e)
    {
        FillDevices();
        await ScanPortsAsync(selectFound: false);
    }

    private void DeviceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HostBox == null) return;
        HostField.Visibility = DeviceBox.SelectedItem as string == WlanItem ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HostBox_TextChanged(object sender, TextChangedEventArgs e) { }

    private string CurrentDeviceKey() =>
        DeviceBox.SelectedItem as string == WlanItem ? "ws:" + HostBox.Text.Trim() : PortOf(DeviceBox.SelectedItem as string) ?? DemoItem;

    private async Task<ILogicDevice> EnsureDevice(CancellationToken ct)
    {
        string key = CurrentDeviceKey();
        if (_device != null && _deviceKey == key) return _device;
        if (_device != null) { await _device.DisposeAsync(); _device = null; }

        ILogicDevice dev;
        if (key == DemoItem) dev = new DemoDevice();
        else if (key.StartsWith("ws:"))
        {
            if (key.Length <= 3) throw new DeviceException("Bitte die IP-Adresse des ESP32 eintragen.");
            dev = new WsDevice(key[3..]);
        }
        else dev = SumpDevice.OpenSerial(key);

        Status($"Verbinde mit {dev.DisplayName} …");
        try
        {
            var info = await dev.ConnectAsync(ct);
            _device = dev; _deviceKey = key;
            FillLists(dev);
            Status($"Verbunden: {info.Name}, {info.Channels} Kanäle, max. {Units.Frequency(info.MaxSampleRate)}" +
                   (info.MaxSamples > 0 ? $", max. {Units.Count(info.MaxSamples)} Samples" : ""));
            return dev;
        }
        catch
        {
            await dev.DisposeAsync();
            throw;
        }
    }

    private void FillLists(ILogicDevice? dev)
    {
        var info = dev?.Info;
        int keepCount = SamplesBox.SelectedItem is ComboBoxItem { Tag: int c } ? c : _settings.Samples;
        SamplesBox.Items.Clear();
        foreach (var n in SampleCounts.Where(n => info == null || info.MaxSamples <= 0 || n <= info.MaxSamples))
            SamplesBox.Items.Add(new ComboBoxItem { Content = Units.Count(n), Tag = n });
        Select(SamplesBox, keepCount);

        FillTimes();

        int channels = info?.Channels ?? 8;
        int keepTrig = TriggerBox.SelectedIndex >= 0 ? TriggerBox.SelectedIndex - 1 : -1;
        TriggerBox.Items.Clear();
        TriggerBox.Items.Add("aus");
        for (int i = 0; i < Math.Min(channels, 16); i++) TriggerBox.Items.Add($"D{i}");
        TriggerBox.SelectedIndex = keepTrig + 1 < TriggerBox.Items.Count ? keepTrig + 1 : 0;
    }

    private int Memory => SamplesBox.SelectedItem is ComboBoxItem { Tag: int c } ? c : 20_000;
    private double TimePerDiv => TimeBox.SelectedItem is ComboBoxItem { Tag: double t } ? t : 2e-3;

    /// <summary>Abtastraten, die das verbundene Gerät kann.</summary>
    private IEnumerable<double> DeviceRates() =>
        Rates.Where(x => (_device == null || _device.SupportsRate(x)) && x <= (_device?.Info?.MaxSampleRate ?? double.MaxValue)
                         && x >= 5e3); // langsamer taktet der ESP32 nicht

    /// <summary>Zeitbasis-Liste: nur Stufen, die mit Speicher und Abtastraten des Geräts gehen.</summary>
    private void FillTimes()
    {
        double keep = TimeBox.SelectedItem is ComboBoxItem { Tag: double t } ? t : _settings.TimePerDiv;
        TimeBox.Items.Clear();
        foreach (var t2 in TimeSteps.Where(t2 => TimeBase.Choose(t2, Memory, DeviceRates()) != null))
            TimeBox.Items.Add(new ComboBoxItem { Content = Units.Time(t2), Tag = t2 });
        Select(TimeBox, keep);
    }

    private void SamplesBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SamplesBox.SelectedItem != null && TimeBox != null) FillTimes();
    }

    /// <summary>Neue Zeitbasis: Die nächste Aufnahme füllt das Bild wieder ganz.</summary>
    private void TimeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AutoscaleToggle != null && e.AddedItems.Count > 0 && e.RemovedItems.Count > 0) AutoscaleToggle.IsChecked = true;
    }

    private static void Select<T>(ComboBox box, T value) where T : IComparable<T>
    {
        ComboBoxItem? best = null;
        foreach (ComboBoxItem it in box.Items)
            if (it.Tag is T v && v.CompareTo(value) <= 0) best = it;
        box.SelectedItem = best ?? (box.Items.Count > 0 ? box.Items[0] : null);
    }

    // ---------- Aufnahme ----------

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_runCts != null) { _runCts.Cancel(); return; }
        _runCts = new CancellationTokenSource();
        var ct = _runCts.Token;
        RunButton.Content = "■ Stopp";
        try
        {
            // Im Dauerlauf kein springender Fortschritt ("Empfange 38 %"), nur die erste Aufnahme zeigt ihn
            int round = 0, failures = 0;
            if (Running) StartRunIndicator();
            var progress = new Progress<string>(m => { if (round == 0) Status(m); });
            // ohne Dekoder: in jeder Aufnahme suchen, bis etwas gefunden ist (Pakete kommen oft nur ab und zu)
            bool detect = _decoders.Count == 0;
            if (!_searchNow) _searchesLeft = 2;
            // Auto und Normal: laufen, bis der Nutzer stoppt – auch Übertragungsfehler beenden den Lauf nicht.
            // Einzel: genau eine Aufnahme.
            while (true)
            {
                var started = DateTime.Now;
                try
                {
                    var dev = await EnsureDevice(ct);
                    bool atOnce = _changed.Task.IsCompleted; // Einstellung geändert: neues Bild sofort ganz zeigen
                    _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    var settings = CurrentSettings(); // Änderungen an Trigger, Position, Rate wirken sofort
                    var cap = await CaptureOnce(dev, settings, ModeAuto.IsChecked == true, progress, ct);
                    if (cap == null) break;
                    round++; failures = 0;
                    // gleiches Signal wie eben: der Punkt zeigt, dass trotzdem neu aufgenommen wird
                    bool same = round > 1 && !atOnce && _capture != null &&
                                cap.LooksLike(_capture, Enumerable.Range(0, cap.ChannelCount).Where(ch => _visible[ch]));
                    SetCapture(cap, keepNames: true, fit: View.Capture == null || AutoscaleToggle.IsChecked == true);
                    if (Running) NewRound(same);
                    if (detect && !_decoders.Any(d => d.Error == null)) DetectProtocols(quiet: true);
                    _filePath = null;
                    UpdateTitle();
                    Status($"Aufnahme{(Running ? $" {round}" : "")}: {Units.Count(cap.Length)} Samples mit {Units.Frequency(cap.SampleRate)} = {Units.Time(cap.Duration)}{DecoderStatus()}");
                    if (await SearchIfNeeded(dev, ct)) { detect = true; continue; } // Trigger sitzt jetzt auf der Leitung: gleich neu aufnehmen
                    if (!Running) break;
                    // ruhiges Bild: alle 5 s eine Aufnahme
                    var wait = CaptureEvery - (DateTime.Now - started);
                    await WaitOrChange(wait > TimeSpan.FromMilliseconds(100) ? wait : TimeSpan.FromMilliseconds(100), ct);
                }
                catch (Exception ex) when (Running && !ct.IsCancellationRequested)
                {
                    // Nur der Nutzer stoppt: jeder andere Fehler wird gemeldet, dann geht es weiter
                    failures++;
                    Status($"Übertragungsfehler ({ex.GetType().Name}: {ex.Message}) – verbinde neu und mache weiter …");
                    if (_device != null) { await _device.DisposeAsync(); _device = null; _deviceKey = null; }
                    await Task.Delay(Math.Min(3000, 300 * failures), ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Status("Gestoppt"); }
        catch (Exception ex)
        {
            Status("Fehler: " + ex.Message);
            if (_device != null && ex is DeviceException) { await _device.DisposeAsync(); _device = null; _deviceKey = null; }
        }
        finally
        {
            StopRunIndicator();
            _runCts?.Dispose(); _runCts = null;
            RunButton.Content = "▶ Start";
        }
    }

    /// <summary>
    /// Eine Aufnahme. Trigger „Auto“: kommt keine Flanke, wird ohne Trigger aufgenommen.
    /// Trigger „Normal“: es wird so lange neu gewartet, bis die Flanke kommt (oder Stopp).
    /// </summary>
    private async Task<Capture?> CaptureOnce(ILogicDevice dev, CaptureSettings settings, bool auto, IProgress<string> progress, CancellationToken ct)
    {
        while (true)
        {
            try { return await dev.CaptureAsync(settings, progress, ct); }
            catch (NoDataException) when (settings.TriggerChannel >= 0)
            {
                if (auto)
                {
                    Status("Kein Trigger – Auto-Aufnahme …");
                    return await dev.CaptureAsync(settings with { TriggerChannel = -1 }, progress, ct);
                }
                Status($"Warte auf Trigger an D{settings.TriggerChannel} …");
            }
        }
    }

    // ---------- Suchlauf: Leitungen finden, auf denen nur ab und zu gesendet wird ----------
    private bool _searchNow;   // „Erkennen“ gedrückt: auch bei gesetztem Trigger suchen
    private int _searchesLeft; // selbst höchstens zweimal suchen, dann nicht weiter stören

    /// <summary>
    /// Zeigt die Aufnahme kein Protokoll, lauscht die App eine halbe Sekunde auf allen Kanälen und setzt den Trigger
    /// auf die gefundene Leitung. true: Trigger wurde gesetzt. Einen vom Nutzer gewählten Trigger ändert nur „Erkennen“.
    /// </summary>
    private async Task<bool> SearchIfNeeded(ILogicDevice dev, CancellationToken ct)
    {
        bool asked = _searchNow;
        _searchNow = false;
        if (dev is DemoDevice) return false;
        var missing = _decoders.Where(d => d.IsAuto && d.Error != null).Select(d => d.Decoder.Id).Distinct().ToArray();
        if (!asked && _decoders.Count > 0 && missing.Length == 0) return false;
        if (!asked && (_searchesLeft <= 0 || TriggerBox.SelectedIndex > 0)) return false;
        if (_changed.Task.IsCompleted) return false; // der Nutzer stellt gerade etwas um
        _searchesLeft--;

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var search = SignalSearch.FindAsync(dev, missing.Length > 0 ? missing : ["i2c", "spi", "uart"], asked ? new HashSet<int>() : DecoderChannels(),
            new Progress<string>(m => { if (!stop.IsCancellationRequested) Status(m); }), stop.Token);
        if (await Task.WhenAny(search, _changed.Task) != search) await stop.CancelAsync(); // Nutzer geht vor
        SignalSearch.Hit? hit;
        try { hit = await search; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        if (hit == null)
        {
            Status("Kein Protokoll gefunden: In einer halben Sekunde kam auf keiner Leitung ein UART-, I²C- oder SPI-Paket");
            return false;
        }
        TriggerBox.SelectedIndex = hit.Channel + 1;
        EdgeBox.SelectedIndex = 1;
        EnsureRate(hit);
        return true;
    }

    /// <summary>Ist die Zeitbasis zu grob für das gefundene Signal, die längste passende wählen.</summary>
    private void EnsureRate(SignalSearch.Hit hit)
    {
        double need = hit.SampleRate;
        if (hit.Decoder.Decoder.Id == "uart" && double.TryParse(hit.Decoder.Summary.Split(' ').Reverse().Skip(1).FirstOrDefault(),
                System.Globalization.CultureInfo.InvariantCulture, out double baud))
            need = Math.Min(need, baud * 5);
        bool Enough(double t) => TimeBase.Choose(t, Memory, DeviceRates()) is { } c && c.Rate >= need;
        if (Enough(TimePerDiv)) return;
        var fit = TimeBox.Items.Cast<ComboBoxItem>().LastOrDefault(i => i.Tag is double t && Enough(t));
        if (fit != null) TimeBox.SelectedItem = fit;
    }

    /// <summary>Trigger auf einer UART-Leitung: fallende Flanke vorschlagen, denn das Startbit beginnt fallend.</summary>
    private void SuggestEdge()
    {
        int ch = TriggerBox.SelectedIndex - 1;
        if (ch < 0) return;
        bool uart = _decoders.Any(d => d.Decoder.Id == "uart" && d.Error == null && d.Effective.TryGetValue("rx", out var rx) && rx == ch);
        if (uart && EdgeBox.SelectedIndex != 1)
        {
            EdgeBox.SelectedIndex = 1;
            Status($"D{ch} ist eine UART-Leitung – Trigger auf fallende Flanke (Startbit) gestellt");
        }
    }

    // ---------- Lauf-Anzeige: blinkende Lampe, bei gleichem Signal ein Punkt auf jeder Kennlinie ----------
    private readonly System.Windows.Threading.DispatcherTimer _sweepTimer =
        new(System.Windows.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) }; // ruckelfrei
    private static readonly TimeSpan CaptureEvery = TimeSpan.FromSeconds(5);
    private DateTime? _dotStart; // null = Signal hat sich geändert, kein Punkt
    private int _rounds;
    private int RepeatMs => RepeatBox.SelectedItem is ComboBoxItem { Tag: string t } ? int.Parse(t) : 100000;

    // Wird erfüllt, sobald der Nutzer Trigger, Zeitbasis o. Ä. ändert: dann nicht bis zum nächsten Bild warten
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task WaitOrChange(TimeSpan time, CancellationToken ct)
    {
        await Task.WhenAny(Task.Delay(time, ct), _changed.Task);
        ct.ThrowIfCancellationRequested();
    }

    private void StartRunIndicator()
    {
        _rounds = 0; _dotStart = null;
        RunLamp.Visibility = Visibility.Visible;
        LampText.Text = "läuft";
        _sweepTimer.Tick -= SweepTick; _sweepTimer.Tick += SweepTick;
        _sweepTimer.Start();
    }

    private void NewRound(bool same)
    {
        _rounds++;
        _dotStart = same ? _dotStart ?? DateTime.Now : null;
    }

    private void StopRunIndicator()
    {
        _sweepTimer.Stop();
        View.Dot = null;
        RunLamp.Visibility = Visibility.Collapsed;
    }

    private void SweepTick(object? sender, EventArgs e)
    {
        // einmal in RepeatMs von rechts nach links, dann von vorn
        View.Dot = _dotStart is { } d ? (DateTime.Now - d).TotalMilliseconds / RepeatMs % 1.0 : null;
        LampDot.Opacity = 0.7 + 0.3 * Math.Cos(DateTime.Now.TimeOfDay.TotalSeconds * Math.PI / 2); // weich, alle 4 s, schont die Augen
        LampText.Text = $"läuft · {_rounds}";
    }

    /// <summary>Aufnahme-Einstellungen aus der Leiste, bei jeder Aufnahme neu gelesen.</summary>
    private CaptureSettings CurrentSettings()
    {
        var (rate, count) = TimeBase.Choose(TimePerDiv, Memory, DeviceRates())
                            ?? throw new DeviceException("Diese Zeitbasis kann das Gerät nicht.");
        int trig = TriggerBox.SelectedIndex - 1;
        // Vorlauf: Anteil der Aufnahme vor dem Trigger (Trigger-Position wie am Oszilloskop)
        int percent = PositionBox.SelectedItem is ComboBoxItem { Tag: string p } ? int.Parse(p) : 0;
        // Die Firmware wartet höchstens 1 s auf die Flanke (CONFIG_ANALYZER_TIMEOUT), danach wird neu gestartet
        return new CaptureSettings(count, rate, trig, EdgeBox.SelectedIndex == 0, trig >= 0 ? 1 : 20,
            PreTriggerSamples: (int)((long)count * percent / 100));
    }

    /// <summary>Auto und Normal laufen wie am Oszilloskop dauernd, Einzel nimmt einmal auf.</summary>
    private bool Running => ModeSingle.IsChecked != true;

    private string DecoderStatus()
    {
        var ok = _decoders.Where(d => d.Error == null && d.Result.Count > 0).Select(d => $"{d.Decoder.Name} ({d.Summary})").ToList();
        return ok.Count == 0 ? "" : " · " + string.Join(", ", ok);
    }


    /// <summary>
    /// Sucht in der aktuellen Aufnahme nacheinander I²C, SPI und UART auf noch freien Kanälen und fügt
    /// für jeden Fund eine Dekoderzeile hinzu. Die Pins bleiben auf „Auto“ und lassen sich im Dialog festlegen.
    /// </summary>
    private void DetectProtocols(bool quiet)
    {
        if (_capture == null) { if (!quiet) Status("Erst eine Aufnahme machen, dann erkennen."); return; }
        var used = new HashSet<int>(_decoders.SelectMany(d => d.Effective.Values).Where(v => v >= 0));
        var found = new List<string>();
        foreach (var id in new[] { "i2c", "spi", "uart", "uart", "uart" }) // bis zu drei UARTs
        {
            var d = DecoderRegistry.Find(id)!;
            var inst = DecoderInstance.Auto(d);
            inst.Exclude.UnionWith(used);
            inst.Run(_capture);
            if (inst.Error != null || inst.Result.Count == 0) continue;
            _decoders.Add(inst);
            used.UnionWith(inst.Effective.Values.Where(v => v >= 0));
            found.Add($"{d.Name} ({inst.Summary})");
        }
        // vergeblich wartende Zeilen desselben Protokolls sind jetzt überflüssig
        _decoders.RemoveAll(d => d.IsAuto && d.Error != null && _decoders.Any(o => o != d && o.Error == null && o.Decoder.Id == d.Decoder.Id));
        int hidden = found.Count > 0 ? HideQuietChannels(used) : 0;
        View.Refresh();
        if (!quiet || found.Count > 0)
            Status(found.Count == 0 ? "Kein UART-, I²C- oder SPI-Signal erkannt"
                : "Erkannt: " + string.Join(", ", found) + (hidden > 0 ? $" · {hidden} ruhige Kanäle ausgeblendet (Kanäle ▾)" : ""));
    }

    /// <summary>
    /// Nach dem Erkennen Kanäle ohne jede Flanke ausblenden, damit die Dekoderzeilen ohne Scrollen sichtbar sind.
    /// Kanäle eines Dekoders bleiben immer sichtbar; zurückholen über „Kanäle ▾“.
    /// </summary>
    private int HideQuietChannels(IReadOnlySet<int> used)
    {
        if (_capture == null) return 0;
        int hidden = 0;
        for (int ch = 0; ch < _capture.ChannelCount && ch < _visible.Length; ch++)
        {
            if (!_visible[ch] || used.Contains(ch)) continue;
            bool first = _capture.Bit(ch, 0), edge = false;
            for (int i = 1; i < _capture.Length && !edge; i++) edge = _capture.Bit(ch, i) != first;
            if (!edge) { _visible[ch] = false; hidden++; }
        }
        return hidden;
    }

    private void Detect_Click(object sender, RoutedEventArgs e) => DetectNow();

    /// <summary>Erst im Bild suchen; ist dort nichts, am Gerät lauschen (nicht bei geöffneten Dateien).</summary>
    private void DetectNow()
    {
        DetectProtocols(quiet: false);
        if (_filePath != null || _decoders.Any(d => d.Error == null && d.Result.Count > 0)) return;
        _searchNow = true;
        if (_runCts != null) _changed.TrySetResult();
        else Run_Click(this, new RoutedEventArgs());
    }

    private void SetCapture(Capture cap, bool keepNames, bool fit = true)
    {
        _capture = cap;
        if (!keepNames) { _names = Enumerable.Range(0, 16).Select(i => $"D{i}").ToArray(); _visible = Enumerable.Repeat(true, 16).ToArray(); }
        RunDecoders();
        View.SetData(cap, _names, _visible, _decoders, fit: fit);
        UpdateCursorText();
    }

    private void RunDecoders()
    {
        if (_capture == null) return;
        var used = new HashSet<int>();
        foreach (var d in _decoders)
        {
            d.Exclude.Clear();
            d.Exclude.UnionWith(used);
            d.Run(_capture);
            used.UnionWith(d.Effective.Values.Where(v => v >= 0));
        }
    }

    // ---------- Ansicht ----------

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => View.Zoom(finer: true);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => View.Zoom(finer: false);
    private void ZoomFit_Click(object sender, RoutedEventArgs e) => View.ZoomFit();
    private void Cursor_Click(object sender, RoutedEventArgs e) => View.SetCursors(CursorToggle.IsChecked == true);

    private void UpdateScrollBar()
    {
        _updatingScroll = true;
        var cap = View.Capture;
        if (cap == null) { HScroll.Maximum = 0; HScroll.ViewportSize = 1; }
        else
        {
            double vis = View.VisibleSamples;
            HScroll.Minimum = View.MinViewStart;
            HScroll.Maximum = View.MaxViewStart;
            HScroll.ViewportSize = vis;
            HScroll.LargeChange = vis * 0.9;
            HScroll.SmallChange = vis / 10;
            HScroll.Value = View.ViewStart;
        }
        _updatingScroll = false;
        UpdateCursorText();
    }

    private void HScroll_Scroll(object sender, ScrollEventArgs e)
    {
        if (!_updatingScroll) View.ScrollTo(HScroll.Value);
    }

    private void UpdateCursorText()
    {
        var cap = View.Capture;
        if (cap == null) { CursorText.Text = ""; return; }
        string view = $"{Units.Time(View.TimePerDiv)}/Feld · Bild {Units.Time(View.TimePerDiv * TimeBase.Divisions)}";
        if (!View.CursorsOn) { CursorText.Text = view; return; }
        double origin = cap.TriggerIndex >= 0 ? cap.TriggerIndex : 0;
        double ta = (View.CursorA - origin) / cap.SampleRate, tb = (View.CursorB - origin) / cap.SampleRate;
        double dt = Math.Abs(tb - ta);
        string f = dt > 0 ? Units.Frequency(1 / dt) : "–";
        CursorText.Text = $"A {Units.Time(ta)}   B {Units.Time(tb)}   Δt {Units.Time(dt)}   1/Δt {f}   ·   {view}";
    }

    // ---------- Kanäle und Dekoder ----------

    private void View_NameDoubleClick(object? sender, Hit hit)
    {
        if (hit.Kind == HitKind.ChannelName) RenameChannel(hit.Index);
        else if (hit.Kind == HitKind.DecoderName) EditDecoder(hit.Index);
    }

    private void View_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var hit = View.HitTest(e.GetPosition(View));
        var menu = new ContextMenu();
        if (hit.Kind == HitKind.ChannelName)
        {
            int ch = hit.Index;
            menu.Items.Add(MenuItem("Umbenennen …", () => RenameChannel(ch)));
            menu.Items.Add(MenuItem("Ausblenden", () => { _visible[ch] = false; View.Refresh(); }));
            menu.Items.Add(MenuItem("Nur diesen zeigen", () => ShowOnly([ch])));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem($"Trigger auf D{ch}, fallende Flanke", () => SetTrigger(ch, rising: false)));
            menu.Items.Add(MenuItem($"Trigger auf D{ch}, steigende Flanke", () => SetTrigger(ch, rising: true)));
        }
        else if (hit.Kind == HitKind.DecoderName)
        {
            int d = hit.Index;
            menu.Items.Add(MenuItem("Bearbeiten …", () => EditDecoder(d)));
            menu.Items.Add(MenuItem("Entfernen", () => { _decoders.RemoveAt(d); View.Refresh(); }));
        }
        else return;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static MenuItem MenuItem(string header, Action a)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => a();
        return mi;
    }

    private void RenameChannel(int ch)
    {
        var name = Dialogs.Input(this, "Kanal umbenennen", $"Name für D{ch}:", _names[ch]);
        if (name == null) return;
        _names[ch] = string.IsNullOrWhiteSpace(name) ? $"D{ch}" : name;
        View.Refresh();
    }

    private void Channels_Click(object sender, RoutedEventArgs e)
    {
        int n = _capture?.ChannelCount ?? 8;
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        for (int ch = 0; ch < n; ch++)
        {
            int c = ch;
            var mi = new MenuItem { Header = _names[c] == $"D{c}" ? $"D{c}" : $"D{c}  {_names[c]}", IsCheckable = true, IsChecked = _visible[c], StaysOpenOnClick = true };
            mi.Click += (_, _) => { _visible[c] = mi.IsChecked; View.Refresh(); };
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem("Nur Kanäle mit Signal", () =>
        {
            Array.Fill(_visible, true);
            int n = HideQuietChannels(DecoderChannels());
            View.Refresh();
            Status(n > 0 ? $"{n} Kanäle ohne Flanke ausgeblendet" : "Alle Kanäle haben Flanken");
        }));
        menu.Items.Add(MenuItem("Nur Dekoder- und Trigger-Kanäle", () =>
        {
            var keep = DecoderChannels();
            if (TriggerBox.SelectedIndex > 0) keep.Add(TriggerBox.SelectedIndex - 1);
            if (keep.Count == 0) { Status("Noch keine Dekoder – erst „Erkennen“"); return; }
            ShowOnly(keep);
        }));
        menu.Items.Add(MenuItem("Alle einblenden", () => { Array.Fill(_visible, true); View.Refresh(); }));
        menu.IsOpen = true;
    }

    /// <summary>Kanäle, die ein Dekoder gerade benutzt.</summary>
    private HashSet<int> DecoderChannels() =>
        new(_decoders.Where(d => d.Error == null).SelectMany(d => d.Effective.Values).Where(v => v >= 0));

    /// <summary>Nur die genannten Kanäle zeigen, alle anderen ausblenden.</summary>
    private void ShowOnly(IReadOnlyCollection<int> keep)
    {
        for (int c = 0; c < _visible.Length; c++) _visible[c] = keep.Contains(c);
        View.Refresh();
        Status($"Gezeigt: {string.Join(", ", keep.Order().Select(c => $"D{c}"))} – alle wieder über „Kanäle ▾“");
    }

    /// <summary>Trigger auf einen Kanal setzen; der Kanal bleibt sichtbar.</summary>
    private void SetTrigger(int ch, bool rising)
    {
        TriggerBox.SelectedIndex = ch + 1;
        EdgeBox.SelectedIndex = rising ? 0 : 1;
        _visible[ch] = true;
        View.Refresh();
        Status($"Trigger auf D{ch}, {(rising ? "steigende" : "fallende")} Flanke. UART im Ruhezustand high: fallende Flanke = Startbit.");
    }

    private void AddDecoder_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        menu.Items.Add(MenuItem("Automatisch erkennen (I²C, SPI, UART)", DetectNow));
        menu.Items.Add(new Separator());
        foreach (var d in DecoderRegistry.All)
        {
            var dec = d;
            menu.Items.Add(MenuItem(d.Name, () => AddDecoder(dec)));
        }
        menu.IsOpen = true;
    }

    private void AddDecoder(LogicAnalyzer.Core.Decoders.Decoder d)
    {
        var inst = new DecoderInstance(d);
        int n = _capture?.ChannelCount ?? 8;
        inst.SuggestChannels(_names, n);
        if (d.SupportsAutoChannel)
            inst = DecoderInstance.Auto(d); // Pins und Einstellungen sucht der Dekoder selbst; ändern per Doppelklick auf die Dekoderzeile
        else if (Dialogs.EditDecoder(this, inst, n, _names, isNew: true) != Dialogs.DecoderResult.Ok) return;
        _decoders.Add(inst);
        RunDecoders();
        if (_capture != null && inst.Error != null)
        {
            Status($"{d.Name}: {inst.Error}");
            if (_runCts != null) { _searchesLeft = 2; _changed.TrySetResult(); } // gleich die Leitung suchen
        }
        View.Refresh();
    }

    private void EditDecoder(int index)
    {
        var inst = _decoders[index];
        var r = Dialogs.EditDecoder(this, inst, _capture?.ChannelCount ?? 8, _names, isNew: false);
        if (r == Dialogs.DecoderResult.Remove) _decoders.RemoveAt(index);
        else if (r == Dialogs.DecoderResult.Ok) { inst.ResetAuto(); RunDecoders(); }
        View.Refresh();
    }

    // ---------- Dateien ----------

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Aufnahmen (*.lacap)|*.lacap|Alle Dateien|*.*", InitialDirectory = _settings.Folder };
        if (dlg.ShowDialog(this) != true) return;
        OpenFile(dlg.FileName);
    }

    /// <summary>Beispielsitzung mit benannten Kanälen und drei Dekodern (für Vorführung und Bildschirmfotos).</summary>
    public void LoadDemoSession()
    {
        string[] demoNames = ["UART TX", "SCL", "SDA", "SCK", "MOSI", "MISO", "CS", "Takt"];
        for (int i = 0; i < demoNames.Length; i++) _names[i] = demoNames[i];
        _decoders.Clear();
        SetCapture(DemoDevice.Generate(100_000, 10e6), keepNames: true);
        DetectProtocols(quiet: true); // Pins, Baudrate und SPI-Modus findet die App selbst
        Status("Demo-Sitzung geladen" + DecoderStatus());
    }

    public void ShowSeconds(double from, double to)
    {
        if (_capture == null) return;
        View.ShowRange(from * _capture.SampleRate, to * _capture.SampleRate);
    }

    public void ShowCursors(double a, double b)
    {
        if (_capture == null) return;
        CursorToggle.IsChecked = true;
        View.SetCursors(true);
        View.SetCursorPositions(a * _capture.SampleRate, b * _capture.SampleRate);
    }

    public void OpenFile(string path)
    {
        try
        {
            var s = CaptureFile.Load(path);
            _names = Enumerable.Range(0, 16).Select(i => i < s.ChannelNames.Length ? s.ChannelNames[i] : $"D{i}").ToArray();
            _visible = Enumerable.Range(0, 16).Select(i => i >= s.ChannelVisible.Length || s.ChannelVisible[i]).ToArray();
            _decoders.Clear();
            _decoders.AddRange(s.Decoders);
            SetCapture(s.Capture, keepNames: true);
            bool detect = _decoders.Count == 0;
            if (detect) DetectProtocols(quiet: true); // ohne gespeicherte Dekoder selbst suchen
            _filePath = path;
            _settings.Folder = Path.GetDirectoryName(path);
            UpdateTitle();
            Status($"Geöffnet: {Path.GetFileName(path)}" + (detect ? DecoderStatus() : ""));
        }
        catch (Exception ex) { Status("Öffnen fehlgeschlagen: " + ex.Message); }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_capture == null) { Status("Nichts zu speichern"); return; }
        var dlg = new SaveFileDialog
        {
            Filter = "Aufnahmen (*.lacap)|*.lacap", DefaultExt = CaptureFile.Extension, InitialDirectory = _settings.Folder,
            FileName = _filePath != null ? Path.GetFileName(_filePath) : $"aufnahme_{DateTime.Now:yyyyMMdd_HHmmss}.lacap",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            CaptureFile.Save(dlg.FileName, new Session
            {
                Capture = _capture, ChannelNames = _names[.._capture.ChannelCount], ChannelVisible = _visible[.._capture.ChannelCount], Decoders = _decoders,
            });
            _filePath = dlg.FileName;
            _settings.Folder = Path.GetDirectoryName(dlg.FileName);
            UpdateTitle();
            Status($"Gespeichert: {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex) { Status("Speichern fehlgeschlagen: " + ex.Message); }
    }

    private void ExportVcd_Click(object sender, RoutedEventArgs e)
    {
        if (_capture == null) { Status("Nichts zu exportieren"); return; }
        var dlg = new SaveFileDialog
        {
            Filter = "Value Change Dump (*.vcd)|*.vcd", DefaultExt = ".vcd", InitialDirectory = _settings.Folder,
            FileName = Path.GetFileNameWithoutExtension(_filePath ?? $"aufnahme_{DateTime.Now:yyyyMMdd_HHmmss}") + ".vcd",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            using var w = new StreamWriter(dlg.FileName, false, new UTF8Encoding(false)) { NewLine = "\n" };
            VcdExport.Write(w, _capture, _names);
            Status($"Exportiert: {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex) { Status("Export fehlgeschlagen: " + ex.Message); }
    }

    /// <summary>Schreibt die aktuelle Aufnahme ohne Dialog als VCD (Startoption --export-vcd).</summary>
    public void ExportVcd(string path)
    {
        if (_capture == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var w = new StreamWriter(path, false, new UTF8Encoding(false)) { NewLine = "\n" };
        VcdExport.Write(w, _capture, _names);
    }

    // ---------- Sonstiges ----------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        switch (e.Key)
        {
            case Key.Space when Keyboard.Modifiers == ModifierKeys.None: Run_Click(this, e); break;
            case Key.O when ctrl: Open_Click(this, e); break;
            case Key.S when ctrl: Save_Click(this, e); break;
            case Key.E when ctrl: ExportVcd_Click(this, e); break;
            case Key.Add or Key.OemPlus: View.Zoom(finer: true); break;
            case Key.Subtract or Key.OemMinus: View.Zoom(finer: false); break;
            case Key.Home: View.ZoomFit(); break;
            case Key.C when Keyboard.Modifiers == ModifierKeys.None:
                CursorToggle.IsChecked = !(CursorToggle.IsChecked == true); View.SetCursors(CursorToggle.IsChecked == true); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Status(string text) => StatusText.Text = text;

    private void UpdateTitle() =>
        Title = _filePath != null ? $"{Path.GetFileName(_filePath)} – Esp32 LogicAnalyzer" : "Esp32 LogicAnalyzer";

    private void SaveSettings()
    {
        _settings.Device = PortOf(DeviceBox.SelectedItem as string);
        _settings.Host = HostBox.Text.Trim();
        if (SamplesBox.SelectedItem is ComboBoxItem { Tag: int c }) _settings.Samples = c;
        if (PositionBox.SelectedItem is ComboBoxItem { Tag: string pos }) _settings.TriggerPosition = int.Parse(pos);
        _settings.DotCrossingMs = RepeatMs;
        _settings.TimePerDiv = TimePerDiv;
        _settings.Save();
    }
}
