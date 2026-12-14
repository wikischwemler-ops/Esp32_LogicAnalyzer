using System.IO;
using System.IO.Ports;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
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
        [1e3, 2e3, 5e3, 10e3, 20e3, 50e3, 100e3, 200e3, 500e3, 1e6, 2e6, 4e6, 5e6, 10e6, 20e6, 25e6, 40e6, 50e6, 80e6];

    private const string DemoItem = "Demo-Gerät";
    private const string WlanItem = "WLAN (Websocket)";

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
        FillDevices();
        FillLists(null);
        HostBox.Text = _settings.Host;
        View.ViewChanged += (_, _) => UpdateScrollBar();
        View.CursorsChanged += (_, _) => UpdateCursorText();
        View.NameDoubleClick += View_NameDoubleClick;
        View.MouseRightButtonUp += View_MouseRightButtonUp;
        Closing += (_, _) => { SaveSettings(); _runCts?.Cancel(); };
        PreviewKeyDown += Window_PreviewKeyDown;
        UpdateTitle();
    }

    // ---------- Geräte ----------

    private void FillDevices()
    {
        string? keep = DeviceBox.SelectedItem as string ?? _settings.Device;
        DeviceBox.Items.Clear();
        DeviceBox.Items.Add(DemoItem);
        foreach (var p in SerialPort.GetPortNames().Distinct().OrderBy(p => p.Length).ThenBy(p => p))
            DeviceBox.Items.Add(p);
        DeviceBox.Items.Add(WlanItem);
        DeviceBox.SelectedItem = keep != null && DeviceBox.Items.Contains(keep) ? keep : DemoItem;
    }

    private void DeviceBox_DropDownOpened(object? sender, EventArgs e) => FillDevices();

    private void DeviceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HostBox == null) return;
        HostBox.Visibility = DeviceBox.SelectedItem as string == WlanItem ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HostBox_TextChanged(object sender, TextChangedEventArgs e) { }

    private string CurrentDeviceKey() =>
        DeviceBox.SelectedItem as string == WlanItem ? "ws:" + HostBox.Text.Trim() : DeviceBox.SelectedItem as string ?? DemoItem;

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
        double keepRate = RateBox.SelectedItem is ComboBoxItem { Tag: double r } ? r : _settings.Rate;

        SamplesBox.Items.Clear();
        foreach (var n in SampleCounts.Where(n => info == null || info.MaxSamples <= 0 || n <= info.MaxSamples))
            SamplesBox.Items.Add(new ComboBoxItem { Content = Units.Count(n), Tag = n });
        Select(SamplesBox, keepCount);

        RateBox.Items.Clear();
        foreach (var hz in Rates.Where(x => (info == null || x <= info.MaxSampleRate) && (dev == null || dev.SupportsRate(x))))
            RateBox.Items.Add(new ComboBoxItem { Content = Units.Frequency(hz), Tag = hz });
        Select(RateBox, keepRate);

        int channels = info?.Channels ?? 8;
        int keepTrig = TriggerBox.SelectedIndex >= 0 ? TriggerBox.SelectedIndex - 1 : -1;
        TriggerBox.Items.Clear();
        TriggerBox.Items.Add("aus");
        for (int i = 0; i < Math.Min(channels, 16); i++) TriggerBox.Items.Add($"D{i}");
        TriggerBox.SelectedIndex = keepTrig + 1 < TriggerBox.Items.Count ? keepTrig + 1 : 0;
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
        RunButton.Content = "■ Stopp";
        try
        {
            var dev = await EnsureDevice(_runCts.Token);
            int count = SamplesBox.SelectedItem is ComboBoxItem { Tag: int c } ? c : 100_000;
            double rate = RateBox.SelectedItem is ComboBoxItem { Tag: double r } ? r : 10e6;
            var settings = new CaptureSettings(count, rate, TriggerBox.SelectedIndex - 1, EdgeBox.SelectedIndex == 0);
            var progress = new Progress<string>(Status);
            var cap = await dev.CaptureAsync(settings, progress, _runCts.Token);
            SetCapture(cap, keepNames: true);
            _filePath = null;
            UpdateTitle();
            Status($"Aufnahme: {Units.Count(cap.Length)} Samples mit {Units.Frequency(cap.SampleRate)} = {Units.Time(cap.Duration)}");
        }
        catch (OperationCanceledException) { Status("Abgebrochen"); }
        catch (Exception ex)
        {
            Status("Fehler: " + ex.Message);
            if (_device != null && ex is DeviceException) { await _device.DisposeAsync(); _device = null; _deviceKey = null; }
        }
        finally
        {
            _runCts?.Dispose(); _runCts = null;
            RunButton.Content = "▶ Start";
        }
    }

    private void SetCapture(Capture cap, bool keepNames)
    {
        _capture = cap;
        if (!keepNames) { _names = Enumerable.Range(0, 16).Select(i => $"D{i}").ToArray(); _visible = Enumerable.Repeat(true, 16).ToArray(); }
        RunDecoders();
        View.SetData(cap, _names, _visible, _decoders, fit: true);
        UpdateCursorText();
    }

    private void RunDecoders()
    {
        if (_capture == null) return;
        foreach (var d in _decoders) d.Run(_capture);
    }

    // ---------- Ansicht ----------

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => View.Zoom(2);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => View.Zoom(0.5);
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
            HScroll.Minimum = 0;
            HScroll.Maximum = Math.Max(0, cap.Length - vis);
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
        string view = $"Ansicht {Units.Time(View.VisibleSamples / cap.SampleRate)}";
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
            menu.Items.Add(MenuItem($"Trigger auf D{ch}", () => TriggerBox.SelectedIndex = ch + 1));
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
        menu.Items.Add(MenuItem("Alle einblenden", () => { Array.Fill(_visible, true); View.Refresh(); }));
        menu.IsOpen = true;
    }

    private void AddDecoder_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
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
        if (Dialogs.EditDecoder(this, inst, n, _names, isNew: true) != Dialogs.DecoderResult.Ok) return;
        _decoders.Add(inst);
        if (_capture != null) inst.Run(_capture);
        View.Refresh();
    }

    private void EditDecoder(int index)
    {
        var inst = _decoders[index];
        var r = Dialogs.EditDecoder(this, inst, _capture?.ChannelCount ?? 8, _names, isNew: false);
        if (r == Dialogs.DecoderResult.Remove) _decoders.RemoveAt(index);
        else if (r == Dialogs.DecoderResult.Ok && _capture != null) inst.Run(_capture);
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
        void Add(string id, params (string Key, int Ch)[] map)
        {
            var d = new DecoderInstance(DecoderRegistry.Find(id)!);
            foreach (var (k, ch) in map) d.Channels[k] = ch;
            _decoders.Add(d);
        }
        Add("uart", ("rx", 0));
        Add("i2c", ("scl", 1), ("sda", 2));
        Add("spi", ("clk", 3), ("mosi", 4), ("miso", 5), ("cs", 6));
        SetCapture(DemoDevice.Generate(100_000, 10e6), keepNames: true);
        Status("Demo-Sitzung geladen");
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
            _filePath = path;
            _settings.Folder = Path.GetDirectoryName(path);
            UpdateTitle();
            Status($"Geöffnet: {Path.GetFileName(path)}");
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
            case Key.Add or Key.OemPlus: View.Zoom(2); break;
            case Key.Subtract or Key.OemMinus: View.Zoom(0.5); break;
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
        _settings.Device = DeviceBox.SelectedItem as string;
        _settings.Host = HostBox.Text.Trim();
        if (SamplesBox.SelectedItem is ComboBoxItem { Tag: int c }) _settings.Samples = c;
        if (RateBox.SelectedItem is ComboBoxItem { Tag: double r }) _settings.Rate = r;
        _settings.Save();
    }
}
