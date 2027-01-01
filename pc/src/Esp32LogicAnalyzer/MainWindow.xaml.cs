using LogicAnalyzer.Core.View;
using static LogicAnalyzer.Core.Loc;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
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
using LogicAnalyzer.Core.Flashing;
using LogicAnalyzer.Core.Updates;
using Microsoft.Win32;

namespace Esp32LogicAnalyzer;

public partial class MainWindow : Window
{
    private static readonly int[] SampleCounts =
        [1_000, 2_000, 5_000, 10_000, 20_000, 50_000, 100_000, 140_000, 200_000, 500_000, 1_000_000, 2_000_000, 5_000_000, 8_000_000];
    private static readonly double[] Rates =
        [1e3, 2e3, 5e3, 10e3, 20e3, 40e3, 50e3, 100e3, 200e3, 400e3, 500e3, 1e6, 2e6, 4e6, 5e6, 10e6, 20e6, 25e6, 40e6, 50e6, 80e6];

    /// <summary>Wählbare Zeit je Feld. Länger als 50 ms nur mit Firmware, die Aufnahmen hält (sonst bricht sie nach 1 s ab).</summary>
    private static readonly double[] TimeSteps =
        [5e-6, 10e-6, 20e-6, 50e-6, 100e-6, 200e-6, 500e-6, 1e-3, 2e-3, 5e-3, 10e-3, 20e-3, 50e-3, 100e-3, 200e-3, 500e-3, 1, 2];
    private const double ShortSteps = 50e-3;

    private const string DemoItem = "Demo";
    private const string WlanItem = "Wi-Fi (WebSocket)";
    private const string FoundSuffix = " – Logic Analyzer";
    private const string WlanSuffix = " (WLAN)";
    // COM-Port -> true, wenn dort ein SUMP-Gerät geantwortet hat (false: geprüft, keine Antwort)
    private readonly Dictionary<string, bool> _probed = [];
    // COM-Port -> Kennung (ab Firmware 0.2); im WLAN gefundene Geräte: Listeneintrag -> (Kennung, IP)
    private readonly Dictionary<string, DeviceIdentity> _portIds = [];
    private readonly Dictionary<string, (DeviceIdentity Id, string Ip)> _wifiFound = [];
    private bool _discovering;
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

    /// <summary>Größe, für die das Fenster gestaltet ist; daraus folgt der Maßstab auf jedem Bildschirm.</summary>
    internal static readonly DesignSize Design = new(1400, 800);

    public MainWindow()
    {
        InitializeComponent();
        // immer mittig auf dem Hauptmonitor öffnen (CenterScreen nähme den Monitor mit der Maus)
        _ = new ScreenFit(this, Design);
        if (_settings.Device == "WLAN (Websocket)") _settings.Device = WlanItem; // früherer Name
        English = _settings.Language != "de";
        LanguageBox.SelectedIndex = English ? 0 : 1;
        ApplyLanguage();
        Status(Tr("Bereit"));
        LanguageBox.SelectionChanged += (_, _) => SwitchLanguage(LanguageBox.SelectedIndex == 0);
        // Farben: hell, dunkel oder wie Windows; Umschalten ändert nur Farben, nichts verschiebt sich
        Theme.Changed += () => View.Refresh();
        Theme.SetTitleBar(this);
        ThemeBox.SelectedIndex = _settings.Theme switch { "dark" => 1, "system" => 2, _ => 0 };
        Theme.Apply(_settings.Theme, _settings.Colors);
        ThemeBox.SelectionChanged += (_, _) => { if (ThemeBox.SelectedItem is ComboBoxItem { Tag: string m }) Theme.Apply(m); };
        FillDevices();
        FillLists(null);
        // Für ein gespeichertes Bild keine Geräte ansprechen
        if (!Settings.Disabled) Loaded += async (_, _) => { await ScanPortsAsync(selectFound: true); await DiscoverWifiAsync(); };
        // nur beim normalen Start nach einer neuen Version fragen, nicht bei Vorführung, Bildern oder Export
        if (Environment.GetCommandLineArgs().Skip(1).All(x => !x.StartsWith("--", StringComparison.Ordinal)))
            Loaded += async (_, _) => await CheckForUpdateAsync(manual: false);
        HostBox.Text = _settings.Host;
        foreach (ComboBoxItem it in RepeatBox.Items)
            if ((string)it.Tag == _settings.DotCrossingMs.ToString()) RepeatBox.SelectedItem = it;
        // Autoscale ist beim Start an und legt den Trigger in die Mitte: dann auch 50 % Vorlauf aufnehmen, sonst bliebe
        // die linke Bildhälfte leer (z. B. beim ersten Start mit dem Grundwert 10 %)
        SetTriggerPosition(AutoscaleToggle.IsChecked == true ? 50 : Math.Clamp(_settings.TriggerPosition, 0, 95));
        View.ViewChanged += (_, _) => { UpdateScrollBar(); _window = View.PreviewWindow(); };
        View.UserNavigated += (_, _) => AutoscaleToggle.IsChecked = false; // wer zoomt oder schiebt, will die Ansicht behalten
        View.WantsLonger += (_, _) => RecordLonger();
        View.CursorsChanged += (_, _) => UpdateCursorText();
        View.NameDoubleClick += View_NameDoubleClick;
        TriggerBox.SelectionChanged += (_, _) => SuggestEdge();
        TriggerText.Text = _appliedText = _settings.TriggerText;
        _fieldHex = _settings.TriggerHex;
        foreach (ComboBoxItem it in HoldoffBox.Items)
            if (double.Parse((string)it.Tag, System.Globalization.CultureInfo.InvariantCulture) == _settings.Holdoff) HoldoffBox.SelectedItem = it;
        EdgeBox.SelectionChanged += (_, _) =>
        {
            TextField.IsEnabled = TextMode;
            TextField.Opacity = TextMode ? 1 : 0.45;
            UpdateHoldoffBox();
            if (TextMode) ConvertField(EdgeBox.SelectedIndex == 4);
        };
        TriggerText.LostKeyboardFocus += (_, _) => ApplyTriggerText();
        TriggerText.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { ApplyTriggerText(); e.Handled = true; } };
        // Autoscale holt die ganze Aufnahme samt Triggerlinie sofort zurück, nicht erst mit der nächsten
        // Autoscale wirkt sofort: auch eine zu grob abgetastete Aufnahme stellt gleich die Zeitbasis um
        AutoscaleToggle.Checked += (_, _) => { _minRate = 0; CenterTrigger(); if (_capture != null && _runCts != null) RaiseRate(_capture); View.ZoomActivity(); };
        // neue Lage (anderer Speicher, anderer Trigger): die gelernte Mindestrate gilt nicht mehr
        TriggerBox.SelectionChanged += (_, _) => _minRate = 0;
        View.TriggerMoved += (_, f) => MoveTrigger(f);
        View.AutoScaled += (_, perDiv) => AlignTimeBase(perDiv);
        foreach (var box in new[] { TriggerBox, EdgeBox, PositionBox, HoldoffBox, TimeBox, SamplesBox })
            box.SelectionChanged += (_, _) => _changed.TrySetResult();
        foreach (var mode in new[] { ModeAuto, ModeNormal, ModeSingle })
            mode.Checked += (_, _) => _changed.TrySetResult();
        foreach (var mode in new[] { ModeAuto, ModeNormal, ModeSingle })
        {
            mode.Checked += (_, _) => PlaceSpinner();
            mode.SizeChanged += (_, _) => PlaceSpinner();
        }
        View.MouseRightButtonUp += View_MouseRightButtonUp;
        Closing += (_, _) => { SaveSettings(); _runCts?.Cancel(); };
        PreviewKeyDown += Window_PreviewKeyDown;
        UpdateTitle();
    }

    // ---------- Sprache ----------

    // deutsche Texte aus dem XAML, beim ersten Durchgang gemerkt
    private readonly List<(Action<string> Set, string German)> _texts = [];

    /// <summary>Alle festen Texte des Fensters in der gewählten Sprache zeigen.</summary>
    private void ApplyLanguage()
    {
        if (_texts.Count == 0) Collect((DependencyObject)Content);
        foreach (var (set, german) in _texts) set(Tr(german));
        RunButton.Content = _runCts != null ? Tr("■ Stopp") : Tr("▶ Start");
    }

    private void Collect(DependencyObject o)
    {
        if (o is TextBlock tb && tb != StatusText && tb != CursorText && tb != LampText && tb.Text.Length > 0) _texts.Add((t => tb.Text = t, tb.Text));
        if (o is ContentControl { Content: string c } cc && cc != RunButton) _texts.Add((t => cc.Content = t, c));
        if (o is FrameworkElement { ToolTip: string tip } fe) _texts.Add((t => fe.ToolTip = t, tip));
        foreach (var child in LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>()) Collect(child);
    }

    /// <summary>Sprache im laufenden Betrieb wechseln; die Aufnahme läuft weiter.</summary>
    private void SwitchLanguage(bool english)
    {
        if (English == english) return;
        English = english;
        ApplyLanguage();
        int trigger = TriggerBox.SelectedIndex;
        if (TriggerBox.Items.Count > 0) { TriggerBox.Items[0] = Tr("aus"); TriggerBox.SelectedIndex = trigger; }
        RunDecoders(); // Texte in den Kästchen
        View.Refresh();
        UpdateCursorText();
        Status(Tr("Bereit") + DecoderStatus());
        SaveSettings();
    }

    // ---------- Geräte ----------

    private void FillDevices()
    {
        string? keep = DeviceBox.SelectedItem is string cur ? PortOf(cur) : PortOf(_settings.Device);
        DeviceBox.Items.Clear();
        DeviceBox.Items.Add(DemoItem);
        foreach (var p in SerialPort.GetPortNames().Distinct().OrderBy(p => p.Length).ThenBy(p => p))
            DeviceBox.Items.Add(_portIds.TryGetValue(p, out var id) ? $"{p} – {id.Name}"
                : _probed.TryGetValue(p, out bool found) && found ? p + FoundSuffix : p);
        foreach (var item in _wifiFound.Keys.OrderBy(k => k)) DeviceBox.Items.Add(item);
        DeviceBox.Items.Add(WlanItem);
        string? sel = DeviceBox.Items.Cast<string>().FirstOrDefault(i => PortOf(i) == keep);
        DeviceBox.SelectedItem = sel ?? DemoItem;
    }

    /// <summary>„COM14 – Logic Analyzer“ oder „COM14 – ESP32-LA-600D“ -> „COM14“; andere Einträge bleiben unverändert.</summary>
    private static string? PortOf(string? item) =>
        item != null && item.StartsWith("COM") && item.Contains(" – ") ? item[..item.IndexOf(" – ", StringComparison.Ordinal)] : item;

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
            Status(Tr("Suche Logic Analyzer an den COM-Ports …"));
            // zuerst nach der Kennung fragen (Firmware ab 0.2), sonst wie bisher nach der SUMP-Kennung
            var results = await Task.WhenAll(ports.Select(p => Task.Run(() =>
            {
                var id = DeviceCommands.QueryPort(p, TimeSpan.FromMilliseconds(700));
                return (p, id, ok: id != null || SumpDevice.Probe(p, TimeSpan.FromSeconds(1.5)));
            })));
            foreach (var (p, id, ok) in results)
            {
                _probed[p] = ok;
                if (id != null) { _portIds[p] = id; Remember(id); }
            }

            var found = results.Where(r => r.ok).Select(r => r.p).ToList();
            bool userChoseDevice = DeviceBox.SelectedItem is string cur && cur != DemoItem && PortOf(cur) != _settings.Device;
            FillDevices();
            if (found.Count > 0 && selectFound && !userChoseDevice && _device == null)
            {
                string? pick = found.Contains(_settings.Device ?? "") ? _settings.Device : found[0];
                DeviceBox.SelectedItem = DeviceBox.Items.Cast<string>().FirstOrDefault(i => PortOf(i) == pick);
            }
            Status(found.Count > 0
                ? Tr("Logic Analyzer erkannt: ") + string.Join(", ", found.Select(p => _portIds.TryGetValue(p, out var id) ? $"{p} ({id.Name})" : p))
                : Tr("Kein Logic Analyzer an den COM-Ports gefunden"));
        }
        finally { _scanning = false; }
    }

    /// <summary>Sucht ESP32 im WLAN (Rundruf und jede Adresse des eigenen Netzes einzeln).</summary>
    private async Task DiscoverWifiAsync()
    {
        if (_discovering) return;
        _discovering = true;
        try
        {
            var known = new[] { _settings.Host }.Concat(_settings.KnownHosts).Where(h => !string.IsNullOrWhiteSpace(h));
            var list = await DeviceCommands.DiscoverAsync(known, TimeSpan.FromSeconds(2));
            // Geräte, die gerade über USB laufen, haben ihr WLAN aus und antworten nicht
            // Name ohne IP: der Eintrag bleibt gleich, auch wenn der Router eine neue Adresse vergibt
            _wifiFound.Clear();
            foreach (var (id, ip) in list) _wifiFound[id.Name + WlanSuffix] = (id, ip);
            foreach (var (id, _) in list) Remember(id);
            // bei offener Liste nichts austauschen (nichts darf zappeln): neue Einträge kommen beim nächsten Aufklappen
            if (list.Count > 0 && !DeviceBox.IsDropDownOpen)
            {
                bool restore = _device == null && DeviceBox.SelectedItem as string == DemoItem
                               && _settings.Device is string d && _wifiFound.ContainsKey(d);
                FillDevices();
                if (restore) DeviceBox.SelectedItem = _settings.Device;
            }
        }
        catch { /* ohne Netz einfach nichts gefunden */ }
        finally { _discovering = false; }
    }

    /// <summary>WLAN-Adresse eines Geräts merken, damit es später auch ohne Rundruf gefunden wird.</summary>
    private void Remember(DeviceIdentity id)
    {
        if (id.Wifi != "home" || string.IsNullOrEmpty(id.Ip) || _settings.KnownHosts.Contains(id.Ip)) return;
        _settings.KnownHosts.Insert(0, id.Ip);
        if (_settings.KnownHosts.Count > 8) _settings.KnownHosts.RemoveAt(8);
    }

    /// <summary>Name, Seriennummer und Version des verbundenen Geräts unten rechts zeigen.</summary>
    private void ShowIdentity(DeviceIdentity? id)
    {
        // ältere Firmware am Gerät: einmal je Verbindung darauf hinweisen
        if (id != null && id.Serial != _identity?.Serial && FirmwareUpdate.IsOlder(id.Version, FirmwareUpdate.BundledVersion()))
            Status(TrF($"Firmware {id.Version} im Gerät, {FirmwareUpdate.BundledVersion()} liegt bei – „Update ▾“ oder Strg+Umschalt+F aktualisiert"));
        _identity = id;
        DeviceInfoText.Text = id?.Summary ?? "";
        ShowDevBadge(id?.Dev ?? -1);
        DeviceInfoText.ToolTip = id == null ? null
            : Tr("Gerät") + $": {id.Name}\n" + Tr("Seriennummer") + $": {id.Serial}\n" + Tr("Firmware") + $": {id.Version}\n" +
              (id.Wifi == "off" ? Tr("WLAN aus (Betrieb über USB)") : $"WLAN: {id.Ssid} {id.Ip}".TrimEnd()) +
              (id.Dev >= 0 ? "\n" + (id.Dev == 1 ? Tr("Entwicklermodus an") : Tr("Entwicklermodus aus")) + " – " + Tr("5× klicken oder Strg+Umschalt+D schaltet um") : "");
    }

    private DeviceIdentity? _identity;

    /// <summary>Abzeichen in der Statuszeile: 1 = Entwicklermodus an, 0 = aus, sonst ausgeblendet (Demo, ältere Firmware).</summary>
    private void ShowDevBadge(int dev)
    {
        DevBadge.Visibility = dev >= 0 ? Visibility.Visible : Visibility.Collapsed;
        bool on = dev == 1;
        DevBadgeText.Text = on ? Tr("Entwicklermodus an") : Tr("Entwicklermodus aus");
        DevBadge.SetResourceReference(Border.BackgroundProperty, on ? "DevFill" : "StatusBg");
        DevBadge.SetResourceReference(Border.BorderBrushProperty, on ? "DevFill" : "Line");
        DevBadgeText.SetResourceReference(TextBlock.ForegroundProperty, on ? "DevInk" : "InkDim");
        DevBadge.ToolTip = on
            ? Tr("Testsignale laufen: I²C auf GPIO1/2, SPI auf GPIO42/41/39, 1 kHz auf GPIO38, UART auf GPIO47.") + "\n" + Tr("Ausschalten: Einstellungen ▾")
            : Tr("Keine Testsignale.") + "\n" + Tr("Einschalten: Einstellungen ▾");
    }
    private int _devClicks;
    private DateTime _devFirstClick;

    /// <summary>Wie bei Handys: mehrmals schnell auf die Version klicken schaltet den Entwicklermodus um.</summary>
    private void DeviceInfoText_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_identity is not { Dev: >= 0 } id) return;
        if (DateTime.UtcNow - _devFirstClick > TimeSpan.FromSeconds(3)) { _devClicks = 0; _devFirstClick = DateTime.UtcNow; }
        _devClicks++;
        if (_devClicks >= 5) { _devClicks = 0; _ = ToggleDevMode(); }
        else if (_devClicks >= 2)
            Status(TrF($"Noch {5 - _devClicks}× klicken: Entwicklermodus {(id.Dev == 1 ? Tr("aus") : Tr("an"))}"));
    }

    /// <summary>
    /// Entwicklermodus des ESP32-S3 umschalten (Befehl „dev 0|1“): Testsignale I²C, SPI, Takt und UART auf freien
    /// Pins. Das Gerät speichert es und startet neu; danach verbindet sich die App wieder.
    /// </summary>
    /// <param name="target">1 = einschalten, 0 = ausschalten, null = umschalten. Ist das Gerät schon so, bleibt es dabei.</param>
    private async Task ToggleDevMode(int? target = null)
    {
        if (_runCts != null) { Status(Tr("Erst die Aufnahme stoppen, dann den Entwicklermodus umschalten.")); return; }
        string? port = await FindUsbPort();
        var id = port != null && _portIds.TryGetValue(port, out var pid) ? pid : port != null && port == _deviceKey ? _identity : null;
        if (port == null || id is not { Dev: >= 0 })
        {
            Status(Tr("Den Entwicklermodus gibt es nur über USB (Buchse „COM“) und ab Firmware 0.3."));
            return;
        }
        Status(Tr("Frage das Gerät nach dem Entwicklermodus …"));
        bool current = PortOf(DeviceBox.SelectedItem as string) == port;
        if (_device != null) { await _device.DisposeAsync(); _device = null; _deviceKey = null; } // das Gerät startet neu, auch im WLAN
        // Zustand im Gerät fragen, nicht dem Zwischenspeicher trauen: sonst schaltet ein veralteter Wert in die falsche Richtung
        int want = -1;
        bool same = false;
        bool ok = await Task.Run(() =>
        {
            try
            {
                using var p = DeviceCommands.OpenQuiet(port);
                Thread.Sleep(100);
                p.DiscardInBuffer();
                // das Öffnen kann das Board neu starten: dann geht die erste Frage verloren, also nachfragen
                int now = -1;
                for (int i = 0; i < 4 && now < 0; i++)
                    now = DeviceCommands.DevState(DeviceCommands.Send(p.BaseStream, "dev", TimeSpan.FromSeconds(1.5)));
                int known = now >= 0 ? now : id.Dev;
                want = target ?? (known == 1 ? 0 : 1);
                if (now == want) { same = true; return true; } // schon so: nichts schalten, kein Neustart
                return DeviceCommands.IsOk(DeviceCommands.Send(p.BaseStream, $"dev {want}", TimeSpan.FromSeconds(2)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException) { return false; }
        });
        if (!ok) { Status(Tr("Entwicklermodus umschalten hat nicht geklappt.")); ShowIdentity(null); return; }
        Status(same ? TrF($"Entwicklermodus ist schon {(want == 1 ? Tr("an") : Tr("aus"))}")
                    : TrF($"Entwicklermodus {(want == 1 ? Tr("an") : Tr("aus"))} – das Gerät startet neu …"));
        if (!same) await Task.Delay(2500); // Neustart abwarten
        _portIds.Remove(port); _probed.Remove(port);
        if (!current)
        {
            // Gerät im WLAN gewählt: Port neu fragen, die WLAN-Verbindung kommt beim nächsten Start
            await ScanPortsAsync(selectFound: false);
            bool now = _portIds.TryGetValue(port, out var nid) && nid.Dev == 1;
            Status(now ? Tr("Entwicklermodus an: Testsignale I²C auf GPIO1/2, SPI auf GPIO42/41/39, 1 kHz auf GPIO38, UART auf GPIO47.")
                       : Tr("Entwicklermodus aus: keine Testsignale."));
            ShowIdentity(null);
            return;
        }
        try
        {
            await EnsureDevice(CancellationToken.None);
            bool on = _identity?.Dev == 1;
            Status(on ? Tr("Entwicklermodus an: Testsignale I²C auf GPIO1/2, SPI auf GPIO42/41/39, 1 kHz auf GPIO38, UART auf GPIO47.")
                      : Tr("Entwicklermodus aus: keine Testsignale."));
        }
        catch (Exception e) when (e is DeviceException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            Status(Tr("Fehler: ") + e.Message);
        }
    }

    private async void DeviceBox_DropDownOpened(object? sender, EventArgs e)
    {
        FillDevices();
        _ = DiscoverWifiAsync();
        await ScanPortsAsync(selectFound: false);
    }

    private void DeviceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HostBox == null) return;
        HostField.Visibility = DeviceBox.SelectedItem as string == WlanItem ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HostBox_TextChanged(object sender, TextChangedEventArgs e) { }

    // ---------- Menüs Einstellungen und Update ----------

    private void SettingsMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        menu.Items.Add(MenuItem(Tr("WLAN des ESP32 einrichten …"), () => WifiSetup_Click(this, e)));
        // Richtung ausdrücklich nennen: ein „an/aus“ schaltet leicht das Falsche (die App fragt vorher das Gerät)
        int dev = _identity?.Dev ?? _portIds.Values.Select(i => i.Dev).DefaultIfEmpty(-1).Max();
        var colors = new MenuItem { Header = Tr("Farbthema") };
        foreach (var palette in ThemePalettes.All)
        {
            var item = MenuItem(Tr(ThemeName(palette.Id)), () => Theme.Apply(Theme.Mode, palette.Id));
            item.IsChecked = palette.Id == Theme.Colors;
            colors.Items.Add(item);
        }
        menu.Items.Add(colors);
        menu.Items.Add(dev == 1
            ? MenuItem(Tr("Entwicklermodus ausschalten (Strg+Umschalt+D)"), () => _ = ToggleDevMode(0))
            : MenuItem(Tr("Entwicklermodus einschalten (Strg+Umschalt+D)"), () => _ = ToggleDevMode(1)));
        menu.IsOpen = true;
    }

    private static string ThemeName(string id) => id switch
    {
        "graphit" => "Graphit",
        "messgeraet" => "Messgerät",
        "stahlblau" => "Stahlblau",
        "windows11" => "Windows 11",
        "monochrom" => "Monochrom",
        "petrol" => "Petrol",
        "arctic" => "Arktis",
        "harbor" => "Hafen",
        "mint" => "Minze",
        "blue" => "Blau",
        "coral" => "Koralle",
        "plum" => "Pflaume",
        _ => ThemePalettes.Get(id).Name,
    };

    private void UpdateMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        menu.Items.Add(MenuItem(_update != null ? TrF($"App-Version {_update.Version.ToString(3)} laden und installieren (Strg+U)")
                                                : Tr("Nach neuer App-Version suchen (Strg+U)"), () => _ = OnUpdateRequested()));
        menu.Items.Add(MenuItem(Tr("Firmware des ESP32 aktualisieren … (Strg+Umschalt+F)"), () => FirmwareUpdate_Click(this, e)));
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = TrF($"App {AppVersion.ToString(3)} · Firmware mitgeliefert {FirmwareUpdate.BundledVersion() ?? "–"}"), IsEnabled = false });
        menu.IsOpen = true;
    }

    /// <summary>
    /// COM-Port, an dem das Board über USB (Buchse „COM“) antwortet: der gewählte Port, sonst der Port mit derselben
    /// Seriennummer wie das Gerät im WLAN, sonst der einzige gefundene. Ports, die noch nicht gefragt wurden, werden gefragt.
    /// </summary>
    private async Task<string?> FindUsbPort()
    {
        string? sel = PortOf(DeviceBox.SelectedItem as string);
        if (sel != null && sel.StartsWith("COM")) return sel;
        string? Match()
        {
            var now = SerialPort.GetPortNames();
            var ids = _portIds.Where(kv => now.Contains(kv.Key)).ToList();
            if (_identity != null && ids.FirstOrDefault(kv => kv.Value.Serial == _identity.Serial) is { Key: not null } m) return m.Key;
            return ids.Count == 1 ? ids[0].Key : null;
        }
        if (Match() is { } p) return p;
        await ScanPortsAsync(selectFound: false);
        return Match();
    }

    private async void WifiSetup_Click(object sender, RoutedEventArgs e)
    {
        if (_runCts != null) { Status(Tr("Bitte zuerst die Aufnahme stoppen")); return; }
        string? port = await FindUsbPort();
        if (port == null)
        {
            Status(Tr("WLAN einrichten geht über USB: den ESP32 an seiner Buchse „COM“ anstecken (an der nativen USB-Buchse des S3 geht es nicht)"));
            return;
        }
        if (_device != null && _deviceKey == port) { await _device.DisposeAsync(); _device = null; _deviceKey = null; ShowIdentity(null); }
        string? msg = Dialogs.WifiSetup(this, port);
        if (msg != null) Status(msg);
        _portIds.Remove(port); _probed.Remove(port); // nach dem Neustart neu fragen
    }

    private string CurrentDeviceKey() =>
        DeviceBox.SelectedItem as string == WlanItem ? "ws:" + HostBox.Text.Trim()
        : DeviceBox.SelectedItem is string w && _wifiFound.TryGetValue(w, out var f) ? "ws:" + f.Ip
        : PortOf(DeviceBox.SelectedItem as string) ?? DemoItem;

    private async Task<ILogicDevice> EnsureDevice(CancellationToken ct)
    {
        string key = CurrentDeviceKey();
        if (_device != null && _deviceKey == key) return _device;
        if (_device != null) { await _device.DisposeAsync(); _device = null; }

        ILogicDevice dev;
        if (key == DemoItem) dev = new DemoDevice();
        else if (key.StartsWith("ws:"))
        {
            if (key.Length <= 3) throw new DeviceException(Tr("Bitte die IP-Adresse des ESP32 eintragen."));
            dev = new FirstChannels(new WsDevice(key[3..]), DeviceChannels);
        }
        else dev = new FirstChannels(SumpDevice.OpenSerial(key), DeviceChannels);

        Status(TrF($"Verbinde mit {dev.DisplayName} …"));
        try
        {
            var info = await dev.ConnectAsync(ct);
            _device = dev; _deviceKey = key;
            FillLists(dev);
            UpdateHoldoffBox();
            DeviceIdentity? ident = dev is FirstChannels { Inner: SumpDevice sd } ? sd.Identity
                : _wifiFound.Values.Where(v => "ws:" + v.Ip == key).Select(v => v.Id).FirstOrDefault();
            if (ident != null && dev is FirstChannels { Inner: SumpDevice }) _portIds[key] = ident;
            ShowIdentity(ident);
            Status(TrF($"Verbunden: {info.Name}, {info.Channels} Kanäle, max. {Units.Frequency(info.MaxSampleRate)}") +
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
        foreach (var n in SampleCounts.Where(n => info == null || info.MaxSamples <= 0 || n <= info.Largest))
            SamplesBox.Items.Add(new ComboBoxItem { Content = Units.Count(n), Tag = n });
        Select(SamplesBox, keepCount);

        FillTimes();

        int channels = info?.Channels ?? 8;
        int keepTrig = TriggerBox.SelectedIndex >= 0 ? TriggerBox.SelectedIndex - 1 : -1;
        TriggerBox.Items.Clear();
        TriggerBox.Items.Add(Tr("aus"));
        for (int i = 0; i < Math.Min(channels, 16); i++) TriggerBox.Items.Add($"D{i}");
        TriggerBox.SelectedIndex = keepTrig + 1 < TriggerBox.Items.Count ? keepTrig + 1 : 0;
    }

    private int Memory => SamplesBox.SelectedItem is ComboBoxItem { Tag: int c } ? c : 20_000;
    private double TimePerDiv => TimeBox.SelectedItem is ComboBoxItem { Tag: double t } ? t : 2e-3;
    /// <summary>Hold-off in Sekunden aus der Leiste (0 = aus).</summary>
    private double Holdoff => HoldoffBox.SelectedItem is ComboBoxItem { Tag: string h }
        ? double.Parse(h, System.Globalization.CultureInfo.InvariantCulture) : 0;

    /// <summary>Höchste Abtastrate und Sampleanzahl für diese Zeitbasis (Tief-Modus nur bis zu seiner Grenzrate).</summary>
    private (double Rate, int Count)? Choose(double perDiv, int memory) =>
        TimeBase.Choose(perDiv, memory, DeviceRates(), allowed: _device?.Info is { } i ? i.Allows : null);

    /// <summary>Abtastraten, die das verbundene Gerät kann.</summary>
    private IEnumerable<double> DeviceRates() =>
        Rates.Where(x => (_device == null || _device.SupportsRate(x)) && x <= (_device?.Info?.MaxSampleRate ?? double.MaxValue)
                         && x >= 5e3); // langsamer taktet der ESP32 nicht

    /// <summary>Zeitbasis-Liste: nur Stufen, die mit Speicher und Abtastraten des Geräts gehen.</summary>
    private void FillTimes()
    {
        // gewünschte Zeitbasis merken: vor dem Verbinden fehlen die langen Stufen noch, danach gilt wieder die Wahl
        if (double.IsNaN(_wantTime)) _wantTime = TimeBox.SelectedItem is ComboBoxItem { Tag: double t } ? t : _settings.TimePerDiv;
        double keep = _wantTime;
        _fillingTimes = true;
        TimeBox.Items.Clear();
        bool longOk = _device?.Info is { Readout: true };
        foreach (var t2 in TimeSteps.Where(t2 => (t2 <= ShortSteps * 1.01 || longOk) && Choose(t2, Memory) != null))
            TimeBox.Items.Add(new ComboBoxItem { Content = Units.Time(t2), Tag = t2 });
        Select(TimeBox, keep);
        _fillingTimes = false;
    }

    private double _wantTime = double.NaN;
    private bool _fillingTimes;

    private void SamplesBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _minRate = 0;
        if (SamplesBox.SelectedItem != null && TimeBox != null) FillTimes();
    }

    private bool _showWholeNext; // neue Zeitbasis: die nächste Aufnahme ganz zeigen (Autoscale bleibt, wie es ist)

    /// <summary>Neue Zeitbasis: Die nächste Aufnahme füllt das Bild wieder ganz.</summary>
    private void TimeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_fillingTimes && TimeBox.SelectedItem is ComboBoxItem { Tag: double t }) _wantTime = t;
        if (e.AddedItems.Count > 0 && e.RemovedItems.Count > 0 && AutoscaleToggle?.IsChecked != true) _showWholeNext = true;
    }

    /// <summary>Neue Trigger-Position: die nächste Aufnahme ganz zeigen, dann steht T an der gewählten Stelle im Bild.</summary>
    private void PositionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.RemovedItems.Count > 0) _showWholeNext = true;
    }

    /// <summary>
    /// Autoscale richtet die Zeitbasis nach: so kurz aufnehmen, wie das Geschehen braucht (schnellere Übertragung),
    /// oder eine Stufe länger, wenn es am Ende abgeschnitten ist. perDiv &lt; 0 = länger.
    /// </summary>
    private void AlignTimeBase(double perDiv)
    {
        if (AutoscaleToggle.IsChecked != true || TimeBox.SelectedItem is not ComboBoxItem { Tag: double now }) return;
        var steps = TimeBox.Items.Cast<ComboBoxItem>().Select(i => (double)i.Tag).ToList();
        double? want = perDiv < 0 ? steps.Where(t => t > now * 1.01).Cast<double?>().FirstOrDefault()
                                  : steps.Where(t => t >= perDiv * 0.995).Cast<double?>().FirstOrDefault();
        // länger nur, solange die Abtastrate für das Signal reicht (sonst pendelte es mit RaiseRate hin und her)
        if (want is double l && l > now && !TimeBase.MeetsRate(l, RateAt, _minRate)) return;
        if (want is double w && Math.Abs(w / now - 1) > 0.01) Select(TimeBox, w);
    }

    /// <summary>
    /// Kleinste Abtastrate, die Autoscale halten muss: gelernt aus einer zu grob abgetasteten Aufnahme
    /// (das Vierfache ihrer Rate). 0 = keine Grenze; neu beim Einschalten von Autoscale.
    /// </summary>
    private double _minRate;

    /// <summary>
    /// Autoscale: ein Kanal ist zu grob abgetastet (Pegel nur 1 Sample lang). Grenze merken und Zeit/Feld so weit
    /// verkleinern, dass der Speicher die nötige Rate erreicht. true, wenn die Zeitbasis umgestellt wurde.
    /// </summary>
    private bool RaiseRate(Capture cap)
    {
        if (AutoscaleToggle.IsChecked != true || TimeBox.SelectedItem is not ComboBoxItem { Tag: double now }) return false;
        var steps = TimeBox.Items.Cast<ComboBoxItem>().Select(i => (double)i.Tag).ToList();
        if (cap.Undersampled(ShownChannels(cap)) != null)
            _minRate = TimeBase.ReachableFloor(Math.Max(_minRate, cap.SampleRate * 4), steps, RateAt);
        if (TimeBase.FastEnough(now, steps, RateAt, _minRate) is not double f) return false; // reicht schon oder schneller geht es nicht
        Select(TimeBox, f);
        return true;
    }

    private double RateAt(double perDiv) => Choose(perDiv, Memory)?.Rate ?? 0;

    /// <summary>Kanäle, die geprüft werden: gezeigt und vom Gerät geliefert.</summary>
    private IEnumerable<int> ShownChannels(Capture cap) =>
        Enumerable.Range(0, Math.Min(cap.ChannelCount, DeviceChannels)).Where(ch => _visible[ch]);

    /// <summary>Weiter herauszoomen als die Aufnahme lang ist: im Lauf eine Stufe länger aufnehmen.</summary>
    private void RecordLonger()
    {
        if (_capture == null) return;
        if (_runCts == null)
        {
            Status(Tr("Das ist die ganze Aufnahme – für mehr Zeit Zeit/Feld größer wählen und neu starten"));
            return;
        }
        if (TimeBase.Fit(_capture.Duration) < TimePerDiv * 0.99) return; // voriger Schritt wird gerade noch aufgenommen
        var next = TimeBase.Longer(TimePerDiv, Memory, TimeSteps, SamplesBox.Items.Cast<ComboBoxItem>().Select(i => (int)i.Tag),
            DeviceRates().ToList(), NeededRate(), _device?.Info is { } i ? i.Allows : null);
        if (next is not { } n)
        {
            Status(Tr("Länger geht nicht: Die Abtastrate würde für die Dekoder zu klein (über Zeit/Feld trotzdem wählbar)"));
            return;
        }
        if (n.Memory != Memory) Select(SamplesBox, n.Memory);
        Select(TimeBox, n.PerDiv);
    }

    /// <summary>Kleinste Abtastrate, mit der die gezeigten Dekoder noch lesen können (0 = beliebig).</summary>
    private double NeededRate()
    {
        double need = 0;
        foreach (var d in _decoders.Where(d => d.Error == null))
        {
            if (UartBaud(d) is { } baud) need = Math.Max(need, baud * 5);
            // I²C und SPI: je Taktpegel mindestens 2 Messpunkte, gemessen am kürzesten Taktpuls im Bild
            else if ((d.Effective.TryGetValue("scl", out int clk) || d.Effective.TryGetValue("clk", out clk)) && clk >= 0
                     && _capture!.Edges(clk) is { Length: > 1 } e)
                need = Math.Max(need, 2 * _capture.SampleRate / e.Zip(e.Skip(1), (a, b) => b - a).Min());
        }
        return need;
    }

    private static double? UartBaud(DecoderInstance d) =>
        d.Decoder.Id == "uart" && double.TryParse(d.Summary.Split(' ').Reverse().Skip(1).FirstOrDefault(),
            System.Globalization.CultureInfo.InvariantCulture, out double baud) ? baud : null;

    private static void Select<T>(ComboBox box, T value) where T : IComparable<T>
    {
        ComboBoxItem? best = null;
        foreach (ComboBoxItem it in box.Items)
            if (it.Tag is T v && v.CompareTo(value) <= 0) best = it;
        box.SelectedItem = best ?? (box.Items.Count > 0 ? box.Items[0] : null);
    }

    // ---------- Aufnahme ----------

    private bool _restartAfterStop; // während des Stoppens wieder „Start“ gedrückt: gleich danach neu starten

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_runCts != null)
        {
            if (!_runCts.IsCancellationRequested)
            {
                // Stopp wirkt sofort sichtbar; der Lauf endet im Hintergrund (höchstens ein paar 100 ms)
                _runCts.Cancel();
                _restartAfterStop = false;
            }
            else _restartAfterStop = !_restartAfterStop; // Start vorgemerkt, nochmal Drücken nimmt es zurück
            RunButton.Tag = _restartAfterStop ? "run" : null;
            RunButton.Content = _restartAfterStop ? Tr("■ Stopp") : Tr("▶ Start");
            return;
        }
        _restartAfterStop = false;
        _runCts = new CancellationTokenSource();
        var ct = _runCts.Token;
        View.Live = Running;
        RunButton.Content = Tr("■ Stopp");
        RunButton.Tag = "run";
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
                    // Übersicht nur, solange kein volles Bild zu dieser Einstellung da ist; sonst bleibt das letzte stehen
                    if (round > 0 && !atOnce) settings = settings with { Preview = null };
                    var cap = await CaptureOnce(dev, settings, ModeAuto.IsChecked == true, progress, ct);
                    if (cap == null) continue; // beim Warten auf die Zeichenfolge wurde etwas umgestellt
                    round++; failures = 0;
                    // gleiches Signal wie eben: der Punkt zeigt, dass trotzdem neu aufgenommen wird
                    bool same = round > 1 && !atOnce && _capture != null &&
                                cap.LooksLike(_capture, Enumerable.Range(0, cap.ChannelCount).Where(ch => _visible[ch]));
                    bool whole = _showWholeNext; _showWholeNext = false;
                    bool raise = RaiseRate(cap); // vor SetCapture: Autoscale darf dann nicht wieder auf eine zu lange Zeitbasis gehen
                    SetCapture(cap, keepNames: true, fit: View.Capture == null || AutoscaleToggle.IsChecked == true);
                    // die Aufnahme ist schon mit der neuen Einstellung (eine laufende wird bei Änderungen abgebrochen)
                    if (whole && AutoscaleToggle.IsChecked != true) View.ZoomFit();
                    if (Running) NewRound(same);
                    if (detect && !_decoders.Any(d => d.Error == null)) DetectProtocols(quiet: true);
                    _filePath = null;
                    UpdateTitle();
                    Status(TrF($"Aufnahme{(Running ? $" {round}" : "")}: {Units.Count(cap.Length)} Samples mit {Units.Frequency(cap.SampleRate)} = {Units.Time(cap.Duration)}{DecoderStatus()}") + (raise ? " · " + TrF($"Autoscale: Abtastrate zu niedrig, Zeit/Feld jetzt {(TimeBox.SelectedItem as ComboBoxItem)?.Content}") : RateStatus(cap)));
                    if (await SearchIfNeeded(dev, ct)) { detect = true; continue; } // Trigger sitzt jetzt auf der Leitung: gleich neu aufnehmen
                    if (!Running) break;
                    // ruhiges Bild: alle 5 s eine Aufnahme
                    var wait = CaptureEvery - (DateTime.Now - started);
                    if (wait > TimeSpan.Zero) await WaitOrChange(wait, ct);
                }
                catch (Exception ex) when (Running && !ct.IsCancellationRequested)
                {
                    // Nur der Nutzer stoppt: jeder andere Fehler wird gemeldet, dann geht es weiter
                    failures++;
                    Status(TrF($"Übertragungsfehler ({ex.GetType().Name}: {ex.Message}) – verbinde neu und mache weiter …"));
                    if (_device != null) { await _device.DisposeAsync(); _device = null; _deviceKey = null; }
                    await Task.Delay(Math.Min(3000, 300 * failures), ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Status(Tr("Gestoppt"));
            if (View.Capture is { IsPreview: true }) View.SetData(_capture, _names, _visible, _decoders, fit: false); // halb geladene Übersicht weg
        }
        catch (Exception ex)
        {
            Status(Tr("Fehler: ") + ex.Message);
            if (_device != null && ex is DeviceException) { await _device.DisposeAsync(); _device = null; _deviceKey = null; }
        }
        finally
        {
            StopRunIndicator();
            View.Live = false;
            _runCts?.Dispose(); _runCts = null;
            RunButton.Tag = null;
            RunButton.Content = Tr("▶ Start");
            if (_restartAfterStop)
            {
                _restartAfterStop = false;
                _ = Dispatcher.BeginInvoke(StartRun);
            }
        }
    }

    /// <summary>
    /// Eine Aufnahme. Trigger „Auto“: kommt keine Flanke, wird ohne Trigger aufgenommen.
    /// Trigger „Normal“: es wird so lange neu gewartet, bis die Flanke kommt (oder Stopp).
    /// </summary>
    private async Task<Capture?> CaptureOnce(ILogicDevice dev, CaptureSettings settings, bool auto, IProgress<string> progress, CancellationToken ct)
    {
        if (TextMode && settings.TriggerChannel >= 0 && CurrentTextTrigger(settings) is { } text)
        {
            // auch im Auto-Betrieb warten: ein beliebiges anderes Bild wäre hier nicht gefragt. Änderungen brechen das Warten ab.
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var wait = text.CaptureAsync(dev, settings, null, stop.Token);
            if (await Task.WhenAny(wait, _changed.Task, Task.Delay(700, ct)) != wait && !_changed.Task.IsCompleted)
                Status(TrF($"Warte auf „{_appliedText}“ an D{settings.TriggerChannel} …"));
            if (await Task.WhenAny(wait, _changed.Task) != wait) await stop.CancelAsync();
            try { return await wait; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        }
        // Stellt der Nutzer während des Wartens etwas um (Trigger, Flanke, Zeitbasis …), wird das Warten sofort
        // abgebrochen und mit der neuen Einstellung neu begonnen (null an den Aufrufer).
        using var stopOnChange = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _ = _changed.Task.ContinueWith(_ => { try { stopOnChange.Cancel(); } catch (ObjectDisposedException) { } }, TaskScheduler.Default);
        try
        {
            while (true)
            {
                try { return await dev.CaptureAsync(settings, progress, stopOnChange.Token); }
                catch (NoDataException) when (settings.TriggerChannel >= 0)
                {
                    if (auto)
                    {
                        Status(Tr("Kein Trigger – Auto-Aufnahme …"));
                        return await dev.CaptureAsync(settings with { TriggerChannel = -1 }, progress, stopOnChange.Token);
                    }
                    Status(TrF($"Warte auf Trigger an D{settings.TriggerChannel} …"));
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    // ---------- Trigger auf Zeichenfolge ----------
    private string _appliedText = "";
    private bool _fieldHex; // so ist der Inhalt des Feldes geschrieben
    private bool TextMode => EdgeBox.SelectedIndex >= 3; // 0 steigt, 1 fällt, 2 beide, 3 Text, 4 Hex
    private static byte[]? ParsePattern(string s, bool hex) => hex ? TextTrigger.ParseHex(s) : TextTrigger.Parse(s);
    private static string FormatPattern(byte[] b, bool hex) => hex ? TextTrigger.FormatHex(b) : TextTrigger.FormatText(b);

    /// <summary>Beim Wechsel zwischen Text und Hex bleibt die Zeichenfolge dieselbe, nur anders geschrieben.</summary>
    private void ConvertField(bool hex)
    {
        if (hex == _fieldHex) return;
        if (ParsePattern(TriggerText.Text, _fieldHex) is { } b) TriggerText.Text = FormatPattern(b, hex);
        _appliedText = TriggerText.Text;
        _fieldHex = hex;
    }

    /// <summary>Zeichen aus dem Datenpaket als Trigger nehmen; die gewählte Schreibweise bleibt.</summary>
    private void TriggerOn(int ch, byte[] bytes)
    {
        TriggerText.Text = _appliedText = FormatPattern(bytes, _fieldHex);
        TriggerBox.SelectedIndex = ch + 1;
        EdgeBox.SelectedIndex = _fieldHex ? 4 : 3;
        _changed.TrySetResult();
    }

    private void CopyText(string s)
    {
        try { Clipboard.SetText(s); Status(TrF($"Kopiert: {s}")); }
        catch (System.Runtime.InteropServices.ExternalException ex) { Status(ex.Message); } // Zwischenablage gerade belegt
    }

    public void SelectSeconds(double from, double to)
    {
        if (_capture == null) return;
        double t0 = View.Origin;
        View.SelectRange(t0 + from * _capture.SampleRate, t0 + to * _capture.SampleRate);
    }

    /// <summary>Trigger auf diese Zeichenfolge stellen (Startoption).</summary>
    public void SetTriggerText(string text, bool hex)
    {
        _fieldHex = hex;
        TriggerText.Text = _appliedText = text;
        EdgeBox.SelectedIndex = hex ? 4 : 3;
    }

    private void ApplyTriggerText()
    {
        if (TriggerText.Text == _appliedText) return;
        _appliedText = TriggerText.Text;
        if (TextMode) _changed.TrySetResult();
    }

    /// <summary>Text-Trigger aus Eingabe und erkanntem UART; null (mit Hinweis), wenn etwas fehlt – dann gilt die fallende Flanke.</summary>
    private TextTrigger? CurrentTextTrigger(CaptureSettings s)
    {
        if (ParsePattern(_appliedText, _fieldHex) is not { } pattern)
        {
            if (_appliedText.Length > 0) Status(_fieldHex ? Tr("Das ist kein Hex: zwei Stellen je Zeichen, z. B. 72 6C 64, höchstens 32 Zeichen") : Tr("Diese Zeichenfolge geht nicht: höchstens 32 Zeichen, Sonderzeichen als \\r \\n \\x41"));
            return null;
        }
        var uart = _decoders.FirstOrDefault(d => UartBaud(d) != null && d.RowChannel(0) == s.TriggerChannel);
        if (uart == null) return null;
        string Opt(string key) => uart.Options.TryGetValue(key, out var v) ? v : uart.Decoder.Options.First(o => o.Key == key).Default;
        if (Opt("bits") != "8" || Opt("parity") != "keine" || Opt("idle") != "high") return null;
        double baud = UartBaud(uart)!.Value;
        return s.SampleRate >= baud * 3 ? new TextTrigger(s.TriggerChannel, baud, pattern) : null;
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
            Status(Tr("Kein Protokoll gefunden: In einer halben Sekunde kam auf keiner Leitung ein UART-, I²C- oder SPI-Paket"));
            return false;
        }
        TriggerBox.SelectedIndex = hit.Channel + 1;
        if (!TextMode) EdgeBox.SelectedIndex = 1;
        EnsureRate(hit);
        return true;
    }

    /// <summary>Ist die Zeitbasis zu grob für das gefundene Signal, die längste passende wählen.</summary>
    private void EnsureRate(SignalSearch.Hit hit)
    {
        double need = hit.SampleRate;
        if (UartBaud(hit.Decoder) is { } baud) need = Math.Min(need, baud * 5);
        bool Enough(double t) => Choose(t, Memory) is { } c && c.Rate >= need;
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
        if (uart && EdgeBox.SelectedIndex == 0)
        {
            EdgeBox.SelectedIndex = 1;
            Status(TrF($"D{ch} ist eine UART-Leitung – Trigger auf fallende Flanke (Startbit) gestellt"));
        }
    }

    public void StartRun() { if (_runCts == null) Run_Click(this, new RoutedEventArgs()); }

    /// <summary>Ring mittig unter die gewählte Betriebsart setzen.</summary>
    private void PlaceSpinner()
    {
        var mode = ModeSingle.IsChecked == true ? ModeSingle : ModeNormal.IsChecked == true ? ModeNormal : ModeAuto;
        if (mode.ActualWidth > 0)
            Canvas.SetLeft(Spinner, Math.Round(mode.TranslatePoint(new Point(mode.ActualWidth / 2, 0), ModePanel).X - Spinner.Width / 2));
    }

    private void Spin(bool on)
    {
        PlaceSpinner();
        Spinner.Visibility = on ? Visibility.Visible : Visibility.Hidden;
        System.Windows.Media.Animation.DoubleAnimation? turn = null;
        if (on)
        {
            turn = new(0, 360, TimeSpan.FromSeconds(1.4)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever };
            System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(turn, 30); // reicht und schont den PC
        }
        SpinnerTurn.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, turn);
    }

    // ---------- Lauf-Anzeige: blinkende Lampe, bei gleichem Signal ein Punkt auf jeder Kennlinie ----------
    private readonly System.Windows.Threading.DispatcherTimer _sweepTimer =
        new(System.Windows.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) }; // ruckelfrei
    private static readonly TimeSpan CaptureEvery = TimeSpan.Zero; // neues Bild, sobald das vorige da ist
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
        Spin(true);
        LampText.Text = Tr("läuft");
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
        Spin(false);
    }

    private void SweepTick(object? sender, EventArgs e)
    {
        // einmal in RepeatMs von rechts nach links, dann von vorn
        View.Dot = _dotStart is { } d ? (DateTime.Now - d).TotalMilliseconds / RepeatMs % 1.0 : null;
        LampDot.Opacity = 0.7 + 0.3 * Math.Cos(DateTime.Now.TimeOfDay.TotalSeconds * Math.PI / 2); // weich, alle 4 s, schont die Augen
        LampText.Text = TrF($"läuft · {_rounds}");
    }

    /// <summary>Aufnahme-Einstellungen aus der Leiste, bei jeder Aufnahme neu gelesen.</summary>
    private CaptureSettings CurrentSettings()
    {
        var (rate, count) = Choose(TimePerDiv, Memory)
                            ?? throw new DeviceException(Tr("Diese Zeitbasis kann das Gerät nicht."));
        int trig = TriggerBox.SelectedIndex - 1;
        // Vorlauf: Anteil der Aufnahme vor dem Trigger (Trigger-Position wie am Oszilloskop)
        int percent = PositionBox.SelectedItem is ComboBoxItem { Tag: string p } ? int.Parse(p) : 0;
        // Die Firmware wartet höchstens 1 s auf die Flanke (CONFIG_ANALYZER_TIMEOUT), danach wird neu gestartet
        // Über WLAN (Firmware 0.3) nur kurz auf den Trigger warten: so reagiert das Bild spätestens nach etwa 0,1 s.
        // Die Wartezeit muss die Aufnahme selbst (Vorlauf füllen, Nachlauf) mit abdecken.
        int waitMs = (int)Math.Max(100, count / rate * 1000 * 1.5 + 50);
        double holdoff = TextMode ? 0 : Holdoff;
        if (holdoff > 0) waitMs += (int)(holdoff * 2000) + 1000; // Sperrzeit und eine Wiederholung des Signals
        return new CaptureSettings(count, rate, trig, EdgeBox.SelectedIndex == 0, trig >= 0 ? 1 : 20,
            PreTriggerSamples: (int)((long)count * percent / 100), TimeoutMs: waitMs, TriggerBoth: EdgeBox.SelectedIndex == 2,
            HoldoffSeconds: holdoff)
        {
            // lange Aufnahme: die Übersicht sofort zeigen, während die Daten nachkommen
            Preview = c => { _window = null; Dispatcher.BeginInvoke(() => ShowPreview(c)); },
            // was gerade zu sehen ist, holt das Gerät zuerst fein: Zoomen beim Laden zeigt gleich Details
            Window = () => _window,
            Detail = (seg, a, b) => Dispatcher.BeginInvoke(() => { if (View.Capture is { IsPreview: true }) View.SetDetail(seg, a, b); }),
        };
    }

    /// <summary>Autoscale: Trigger in die Mitte, Vorgeschichte und Verlauf gleich lang.</summary>
    private void CenterTrigger()
    {
        if (_device?.Info is { PreTrigger: false }) return; // Gerät ohne Vorlauf: Trigger bleibt am Anfang
        SetTriggerPosition(50);
    }

    /// <summary>Triggerlinie gezogen: die nächsten Aufnahmen haben so viel Vorgeschichte, wie links davon Platz ist.</summary>
    private void MoveTrigger(double fraction)
    {
        if (_device?.Info is { PreTrigger: false }) { Status(Tr("Dieses Gerät kann keine Vorgeschichte vor dem Trigger aufnehmen.")); return; }
        SetTriggerPosition((int)Math.Round(Math.Clamp(fraction, 0, 0.95) * 100));
        _changed.TrySetResult(); // gleich neu aufnehmen
    }

    /// <summary>Vorlauf in Prozent setzen; fehlt der Wert in der Liste, kommt er an der passenden Stelle dazu.</summary>
    private void SetTriggerPosition(int percent)
    {
        ComboBoxItem? hit = null; int at = 0;
        foreach (ComboBoxItem it in PositionBox.Items)
        {
            int v = int.Parse((string)it.Tag);
            if (v == percent) { hit = it; break; }
            if (v < percent) at++;
        }
        if (hit == null)
        {
            hit = new ComboBoxItem { Content = $"{percent} %", Tag = percent.ToString() };
            PositionBox.Items.Insert(at, hit);
        }
        PositionBox.SelectedItem = hit;
    }

    /// <summary>Auto und Normal laufen wie am Oszilloskop dauernd, Einzel nimmt einmal auf.</summary>
    private bool Running => ModeSingle.IsChecked != true;

    /// <summary>Zu grob abgetastet: in der Statuszeile sagen, was zu tun ist (auch ohne Dekoder).</summary>
    private string RateStatus(Capture cap) => cap.RateWarning(ShownChannels(cap)) is string w ? " · ⚠ " + w : "";

    private string DecoderStatus()
    {
        var ok = _decoders.Where(d => d.Error == null && d.Result.Count > 0).Select(d => $"{d.Decoder.Name} ({d.Summary})").ToList();
        return ok.Count == 0 ? "" : " · " + string.Join(", ", ok);
    }


    private const int DeviceChannels = 8; // gezeigt werden nur D0 bis D7, darunter die Dekoder
    private const int MaxDecoders = 8; // mehr Zeilen passen nicht übersichtlich unter die Kanäle

    /// <summary>
    /// Sucht in der aktuellen Aufnahme nacheinander I²C, SPI und UART auf noch freien Kanälen und fügt
    /// für jeden Fund eine Dekoderzeile hinzu. Die Pins bleiben auf „Auto“ und lassen sich im Dialog festlegen.
    /// </summary>
    private void DetectProtocols(bool quiet)
    {
        if (_capture == null) { if (!quiet) Status(Tr("Erst eine Aufnahme machen, dann erkennen.")); return; }
        var used = new HashSet<int>(_decoders.SelectMany(d => d.Effective.Values).Where(v => v >= 0));
        var found = new List<string>();
        foreach (var id in new[] { "i2c", "spi", "onewire", "ws2812" }.Concat(Enumerable.Repeat("uart", MaxDecoders))) // der Rest dürfen UARTs sein
        {
            if (_decoders.Count >= MaxDecoders) break;
            var d = DecoderRegistry.Find(id)!;
            var inst = DecoderInstance.Auto(d);
            inst.Exclude.UnionWith(used);
            inst.Run(_capture);
            if (inst.Error != null || inst.Result.Count == 0) { if (id == "uart") break; continue; }
            _decoders.Add(inst);
            used.UnionWith(inst.Effective.Values.Where(v => v >= 0));
            found.Add($"{d.Name} ({inst.Summary})");
        }
        // vergeblich wartende Zeilen desselben Protokolls sind jetzt überflüssig
        _decoders.RemoveAll(d => d.IsAuto && d.Error != null && _decoders.Any(o => o != d && o.Error == null && o.Decoder.Id == d.Decoder.Id));
        // bis 8 Signale bleiben alle stehen; nur alte 16-Kanal-Dateien brauchen den Platz
        int hidden = found.Count > 0 && _capture.ChannelCount > DeviceChannels ? HideQuietChannels(used) : 0;
        View.Refresh();
        if (!quiet || found.Count > 0)
            Status(found.Count == 0 ? Tr("Kein UART-, I²C-, SPI-, 1-Wire- oder WS2812-Signal erkannt")
                : Tr("Erkannt: ") + string.Join(", ", found) + (hidden > 0 ? TrF($" · {hidden} ruhige Kanäle ausgeblendet (Kanäle ▾)") : ""));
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

    private void Detect_Click(object sender, RoutedEventArgs e) { _minRate = 0; DetectNow(); }

    /// <summary>Erst im Bild suchen; ist dort nichts, am Gerät lauschen (nicht bei geöffneten Dateien).</summary>
    private void DetectNow()
    {
        DetectProtocols(quiet: false);
        if (_filePath != null || _decoders.Any(d => d.Error == null && d.Result.Count > 0)) return;
        _searchNow = true;
        Status(Tr("Im Bild gerade kein Paket – suche die sendende Leitung …"));
        if (_runCts != null) _changed.TrySetResult();
        else Run_Click(this, new RoutedEventArgs());
    }

    /// <summary>Sichtbarer Teil der gerade ladenden Übersicht (vom Gerätefaden gelesen); null = die Übersicht reicht.</summary>
    private volatile ViewWindow? _window;

    /// <summary>Grobe Übersicht einer langen Aufnahme zeigen, bis die volle Aufnahme da ist (ohne Dekoder).</summary>
    private void ShowPreview(Capture preview)
    {
        if (_runCts == null || _runCts.IsCancellationRequested) return;
        View.SetData(preview, _names, _visible, _decoders, fit: View.Capture == null || AutoscaleToggle.IsChecked == true);
        _window = View.PreviewWindow();
        Status(TrF($"Übersicht: {Units.Time(preview.Duration)} – lade die Details …"));
    }

    private void SetCapture(Capture cap, bool keepNames, bool fit = true)
    {
        _capture = cap;
        _window = null;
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
        string view = TrF($"{Units.Time(View.TimePerDiv)}/Feld · Bild {Units.Time(View.Capture is { } vc ? View.VisibleSamples / vc.SampleRate : View.TimePerDiv * TimeBase.Divisions)}");
        if (!View.CursorsOn) { CursorText.Text = view; return; }
        double origin = View.Origin;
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
            menu.Items.Add(MenuItem(Tr("Umbenennen …"), () => RenameChannel(ch)));
            menu.Items.Add(MenuItem(Tr("Ausblenden"), () => { _visible[ch] = false; View.Refresh(); }));
            menu.Items.Add(MenuItem(Tr("Nur diesen zeigen"), () => ShowOnly([ch])));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem(TrF($"Trigger auf D{ch}, fallende Flanke"), () => SetTrigger(ch, rising: false)));
            menu.Items.Add(MenuItem(TrF($"Trigger auf D{ch}, steigende Flanke"), () => SetTrigger(ch, rising: true)));
        }
        else if (hit.Kind == HitKind.DecoderName)
        {
            int d = hit.Index;
            menu.Items.Add(MenuItem(Tr("Bearbeiten …"), () => EditDecoder(d)));
            menu.Items.Add(MenuItem(Tr("Entfernen"), () => { _decoders.RemoveAt(d); View.Refresh(); }));
        }
        else if (View.PickAt(e.GetPosition(View)) is var (channel, bytes))
        {
            string text = TextTrigger.FormatText(bytes), hex = TextTrigger.FormatHex(bytes);
            string Short(string s) => (s.Length > 40 ? s[..40] + "…" : s).Replace("_", "__"); // _ wäre sonst eine Tastenmarke
            var trigger = MenuItem(TrF($"Trigger auf „{Short(text)}“ ({Short(hex)})"), () => TriggerOn(channel, bytes));
            trigger.IsEnabled = bytes.Length <= TextTrigger.MaxLength;
            menu.Items.Add(trigger);
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem(Tr("Als Text kopieren"), () => CopyText(text)));
            menu.Items.Add(MenuItem(Tr("Als Hex kopieren"), () => CopyText(hex)));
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
        var name = Dialogs.Input(this, Tr("Kanal umbenennen"), TrF($"Name für D{ch}:"), _names[ch]);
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
        menu.Items.Add(MenuItem(Tr("Nur Kanäle mit Signal"), () =>
        {
            Array.Fill(_visible, true);
            int n = HideQuietChannels(DecoderChannels());
            View.Refresh();
            Status(n > 0 ? TrF($"{n} Kanäle ohne Flanke ausgeblendet") : Tr("Alle Kanäle haben Flanken"));
        }));
        menu.Items.Add(MenuItem(Tr("Nur Dekoder- und Trigger-Kanäle"), () =>
        {
            var keep = DecoderChannels();
            if (TriggerBox.SelectedIndex > 0) keep.Add(TriggerBox.SelectedIndex - 1);
            if (keep.Count == 0) { Status(Tr("Noch keine Dekoder – erst „Erkennen“")); return; }
            ShowOnly(keep);
        }));
        menu.Items.Add(MenuItem(Tr("Alle einblenden"), () => { Array.Fill(_visible, true); View.Refresh(); }));
        menu.IsOpen = true;
    }

    /// <summary>Kanäle, die ein Dekoder gerade benutzt.</summary>
    private HashSet<int> DecoderChannels() =>
        new(_decoders.Where(d => d.Error == null).SelectMany(d => d.Effective.Values).Where(v => v >= 0));

    /// <summary>Startoption --show: nur diese Kanäle zeigen, z. B. „3,4,5,6“.</summary>
    public void ShowChannels(string list) =>
        ShowOnly(list.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray());

    /// <summary>Nur die genannten Kanäle zeigen, alle anderen ausblenden.</summary>
    private void ShowOnly(IReadOnlyCollection<int> keep)
    {
        for (int c = 0; c < _visible.Length; c++) _visible[c] = keep.Contains(c);
        View.Refresh();
        Status(TrF($"Gezeigt: {string.Join(", ", keep.Order().Select(c => $"D{c}"))} – alle wieder über „Kanäle ▾“"));
    }

    /// <summary>Startoption --trigger: Flanken-Trigger auf einen Kanal.</summary>
    public void SetEdgeTrigger(int ch, bool rising) => SetTrigger(Math.Clamp(ch, 0, TriggerBox.Items.Count - 2), rising);

    /// <summary>
    /// Hold-off nur, wo er wirkt: nicht beim Text-Trigger (der findet den Paketanfang selbst) und nicht an einem Gerät
    /// ohne Hold-off (WLAN, ältere Firmware). Das Feld bleibt an seinem Platz, es wird nur gesperrt.
    /// </summary>
    private void UpdateHoldoffBox()
    {
        bool can = _device?.Info is not { Holdoff: false };
        HoldoffBox.IsEnabled = !TextMode && can;
        HoldoffBox.ToolTip = can ? Tr(HoldoffTip) : Tr("Dieses Gerät kann keinen Hold-off (erst ab Firmware mit Befehl „hoff“, nur über USB).");
    }

    private const string HoldoffTip = "Hold-off wie am Oszilloskop: Nach einer Flanke löst der Trigger so lange nicht aus. Etwas länger als ein Paket und kürzer als der Abstand bis zum nächsten wählen – dann beginnt jedes Bild am Paketanfang.";

    /// <summary>Startoption --theme: light, dark oder system.</summary>
    public void SetTheme(string mode) => ThemeBox.SelectedIndex = mode switch { "dark" => 1, "system" => 2, _ => 0 };

    /// <summary>Startoption --colors: Kennung eines Farbthemas, z. B. graphit.</summary>
    public void SetColors(string id) => Theme.Apply(Theme.Mode, id);

    /// <summary>Startoption --mode: Betriebsart auto, normal oder single.</summary>
    public void SetMode(string mode) =>
        (mode == "normal" ? ModeNormal : mode == "single" ? ModeSingle : ModeAuto).IsChecked = true;

    /// <summary>Startoption --holdoff: der nächste Wert der Liste (Sekunden, 0 = aus).</summary>
    public void SetHoldoff(double seconds) =>
        HoldoffBox.SelectedItem = HoldoffBox.Items.Cast<ComboBoxItem>()
            .MinBy(it => Math.Abs(double.Parse((string)it.Tag, System.Globalization.CultureInfo.InvariantCulture) - seconds));

    /// <summary>Trigger auf einen Kanal setzen; der Kanal bleibt sichtbar.</summary>
    private void SetTrigger(int ch, bool rising)
    {
        TriggerBox.SelectedIndex = ch + 1;
        EdgeBox.SelectedIndex = rising ? 0 : 1;
        _visible[ch] = true;
        View.Refresh();
        Status(TrF($"Trigger auf D{ch}, {(rising ? Tr("steigende") : Tr("fallende"))} Flanke. UART im Ruhezustand high: fallende Flanke = Startbit."));
    }

    private void AddDecoder_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        menu.Items.Add(MenuItem(Tr("Automatisch erkennen (I²C, SPI, UART, 1-Wire, WS2812)"), DetectNow));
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
        if (_decoders.Count >= MaxDecoders) { Status(TrF($"Höchstens {MaxDecoders} Dekoder – erst einen entfernen (Rechtsklick auf seine Kopfzeile)")); return; }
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
        var dlg = new OpenFileDialog { Filter = Tr("Aufnahmen (*.lacap, *.sr)|*.lacap;*.sr|Alle Dateien|*.*"), InitialDirectory = _settings.Folder };
        if (dlg.ShowDialog(this) != true) return;
        OpenFile(dlg.FileName);
    }

    /// <summary>Beispielsitzung mit benannten Kanälen und drei Dekodern (für Vorführung und Bildschirmfotos).</summary>
    public void LoadDemoSession()
    {
        string[] demoNames = ["UART TX", "SCL", "SDA", "SCK", "MOSI", "MISO", "CS", Tr("Takt")];
        for (int i = 0; i < demoNames.Length; i++) _names[i] = demoNames[i];
        _decoders.Clear();
        SetCapture(DemoDevice.Generate(100_000, 10e6), keepNames: true);
        DetectProtocols(quiet: true); // Pins, Baudrate und SPI-Modus findet die App selbst
        Status(Tr("Demo-Sitzung geladen") + DecoderStatus());
    }

    /// <summary>Startoption --rows: Zeilen aller Dekoder („Daten“, „Daten + Bits“, „Daten + Übertragung“, „alle“).</summary>
    public void SetDecoderRows(string rows)
    {
        foreach (var d in _decoders) d.Options[LogicAnalyzer.Core.Decoders.Decoder.RowsOption] = rows;
        RunDecoders();
        View.Refresh();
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
            bool sigrok = path.EndsWith(SigrokFile.Extension, StringComparison.OrdinalIgnoreCase);
            var s = sigrok ? SigrokFile.Load(path) : CaptureFile.Load(path); // .sr von sigrok/PulseView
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
            Status(TrF($"Geöffnet: {Path.GetFileName(path)}") + (detect ? DecoderStatus() : ""));
        }
        catch (Exception ex) { Status(Tr("Öffnen fehlgeschlagen: ") + ex.Message); }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_capture == null) { Status(Tr("Nichts zu speichern")); return; }
        var dlg = new SaveFileDialog
        {
            Filter = Tr("Aufnahmen (*.lacap)|*.lacap|sigrok/PulseView (*.sr)|*.sr"), DefaultExt = CaptureFile.Extension, InitialDirectory = _settings.Folder,
            FileName = _filePath != null ? Path.GetFileName(_filePath) : TrF($"aufnahme_{DateTime.Now:yyyyMMdd_HHmmss}.lacap"),
            FilterIndex = _filePath?.EndsWith(SigrokFile.Extension, StringComparison.OrdinalIgnoreCase) == true ? 2 : 1,
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            if (dlg.FilterIndex == 2 || dlg.FileName.EndsWith(SigrokFile.Extension, StringComparison.OrdinalIgnoreCase))
                SigrokFile.Save(dlg.FileName, _capture, _names[.._capture.ChannelCount], _visible[.._capture.ChannelCount]); // ohne Dekoder: die kennt PulseView selbst
            else
                CaptureFile.Save(dlg.FileName, new Session
                {
                    Capture = _capture, ChannelNames = _names[.._capture.ChannelCount], ChannelVisible = _visible[.._capture.ChannelCount], Decoders = _decoders,
                });
            _filePath = dlg.FileName;
            _settings.Folder = Path.GetDirectoryName(dlg.FileName);
            UpdateTitle();
            Status(TrF($"Gespeichert: {Path.GetFileName(dlg.FileName)}"));
        }
        catch (Exception ex) { Status(Tr("Speichern fehlgeschlagen: ") + ex.Message); }
    }

    private void ExportVcd_Click(object sender, RoutedEventArgs e)
    {
        if (_capture == null) { Status(Tr("Nichts zu exportieren")); return; }
        var dlg = new SaveFileDialog
        {
            Filter = "Value Change Dump (*.vcd)|*.vcd", DefaultExt = ".vcd", InitialDirectory = _settings.Folder,
            FileName = Path.GetFileNameWithoutExtension(_filePath ?? TrF($"aufnahme_{DateTime.Now:yyyyMMdd_HHmmss}")) + ".vcd",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            using var w = new StreamWriter(dlg.FileName, false, new UTF8Encoding(false)) { NewLine = "\n" };
            VcdExport.Write(w, _capture, _names);
            Status(TrF($"Exportiert: {Path.GetFileName(dlg.FileName)}"));
        }
        catch (Exception ex) { Status(Tr("Export fehlgeschlagen: ") + ex.Message); }
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (_capture == null) { Status(Tr("Nichts zu exportieren")); return; }
        bool decoded = _decoders.Any(d => d.Error == null && d.Result.Count > 0);
        var dlg = new SaveFileDialog
        {
            // mit Dekoder-Ergebnissen sind die dekodierten Daten vorgewählt: die will man dann meist
            Filter = decoded ? Tr("Dekodierte Daten (*.csv)|*.csv|Signale (*.csv)|*.csv") : Tr("Signale (*.csv)|*.csv"),
            DefaultExt = ".csv", InitialDirectory = _settings.Folder,
            FileName = Path.GetFileNameWithoutExtension(_filePath ?? TrF($"aufnahme_{DateTime.Now:yyyyMMdd_HHmmss}")) + ".csv",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            ExportCsv(dlg.FileName, decoded && dlg.FilterIndex == 1);
            Status(TrF($"Exportiert: {Path.GetFileName(dlg.FileName)}"));
        }
        catch (Exception ex) { Status(Tr("Export fehlgeschlagen: ") + ex.Message); }
    }

    private void ExportHtml_Click(object sender, RoutedEventArgs e)
    {
        if (_capture == null) { Status(Tr("Nichts zu exportieren")); return; }
        var dlg = new SaveFileDialog
        {
            Filter = Tr("HTML-Seite mit JSON-Daten (*.html)|*.html"), DefaultExt = ".html", InitialDirectory = _settings.Folder,
            FileName = Path.GetFileNameWithoutExtension(_filePath ?? TrF($"aufnahme_{DateTime.Now:yyyyMMdd_HHmmss}")) + ".html",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var (html, json) = ExportHtml(dlg.FileName);
            Status(TrF($"Exportiert: {Path.GetFileName(html)} und {Path.GetFileName(json)}"));
        }
        catch (Exception ex) { Status(Tr("Export fehlgeschlagen: ") + ex.Message); }
    }

    /// <summary>
    /// Schreibt die Aufnahme als name.json und name.html (Seite mit eingebetteten Daten) nebeneinander, in der Sprache
    /// und den Farben der App; ausgeblendete Kanäle sind auch dort aus (Startoption --export-html).
    /// </summary>
    public (string Html, string Json) ExportHtml(string path)
    {
        if (_capture == null) return ("", "");
        return HtmlExport.Write(path, _capture, _names, _visible, _decoders, Loc.English, Theme.IsDark);
    }

    /// <summary>Schreibt die aktuelle Aufnahme als CSV: Signale oder dekodierte Daten (Startoptionen --export-csv, --export-decoded).</summary>
    public void ExportCsv(string path, bool decoded)
    {
        if (_capture == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var w = new StreamWriter(path, false, new UTF8Encoding(true)) { NewLine = "\r\n" }; // BOM: Excel erkennt UTF-8 (deutsches Excel: über Daten → Aus Text/CSV öffnen, Trenner ist das Komma)
        if (decoded) CsvExport.WriteAnnotations(w, _capture, _decoders);
        else CsvExport.WriteSignals(w, _capture, _names);
    }

    /// <summary>Schreibt die aktuelle Aufnahme ohne Dialog als VCD (Startoption --export-vcd).</summary>
    public void ExportVcd(string path)
    {
        if (_capture == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var w = new StreamWriter(path, false, new UTF8Encoding(false)) { NewLine = "\n" };
        VcdExport.Write(w, _capture, _names);
    }

    // ---------- Firmware aktualisieren ----------

    private bool _flashing;

    private async void FirmwareUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_flashing) return;
        if (_runCts != null) { Status(Tr("Bitte zuerst die Aufnahme stoppen")); return; }
        var ports = SerialPort.GetPortNames().Distinct().OrderBy(p => p.Length).ThenBy(p => p).ToList();
        if (ports.Count == 0) { Status(Tr("Kein COM-Port: den ESP32 per USB anstecken (Buchse „COM“ oder native USB-Buchse des S3)")); return; }
        // vorgewählt: der Port des Geräts, sonst der zuletzt dazugekommene (meist der gerade gesteckte ESP32)
        string pre = await FindUsbPort() is { } fp && ports.Contains(fp) ? fp : ports[^1];
        var labels = ports.ToDictionary(p => p, p => _portIds.TryGetValue(p, out var pi) ? $"{p} – {pi.Name} · FW {pi.Version}" : p);
        string? device = _identity?.Version ?? (_portIds.TryGetValue(pre, out var di) ? di.Version : null);
        var result = Dialogs.FirmwareUpdate(this, labels, pre, device, FirmwareUpdate.BundledVersion());
        if (result is not { } r) return;
        string port = r.Port, choice = r.File;
        Func<EspChip, (FirmwareImage, byte[]?)?> pick;
        string? written = null; // Version, die geschrieben wird: nach dem Neustart damit vergleichen
        if (choice == "")
            pick = c =>
            {
                if (FirmwareUpdate.Bundled(c) is not { } b) return null;
                written = b.Image.Version;
                return (b.Image, b.Partitions);
            };
        else
        {
            FirmwareImage img;
            try { img = FirmwareImage.Parse(File.ReadAllBytes(choice)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { Status(ex.Message); return; }
            // eigene Datei: Partitionstabelle daneben (wie im Build-Ordner von PlatformIO) prüfen, falls vorhanden
            string parts = Path.Combine(Path.GetDirectoryName(choice) ?? "", "partitions.bin");
            byte[]? p = File.Exists(parts) ? File.ReadAllBytes(parts) : null;
            pick = _ => { written = img.Version; return (img, p); };
        }
        if (_device != null) { await _device.DisposeAsync(); _device = null; _deviceKey = null; ShowIdentity(null); } // das Gerät startet neu, auch im WLAN
        _flashing = true;
        UpdateMenuButton.IsEnabled = false; RunButton.IsEnabled = false;
        try
        {
            var progress = new Progress<string>(Status);
            var fraction = ShowProgress();
            await Task.Run(() => FirmwareUpdate.Run(port, pick, progress, CancellationToken.None, fraction));
            HideProgress();
            await CheckAfterFlashAsync(port, written);
        }
        catch (Exception ex) when (ex is EspLoaderException or IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
        {
            Status(Tr("Firmware nicht aktualisiert: ") + ex.Message);
        }
        finally
        {
            HideProgress();
            _flashing = false;
            UpdateMenuButton.IsEnabled = true; RunButton.IsEnabled = true;
            _portIds.Remove(port); _probed.Remove(port); // nach dem Neustart neu fragen
        }
    }

    /// <summary>
    /// Nach dem Schreiben: warten, bis der ESP32 neu gestartet ist, und ihn nach seiner Version fragen –
    /// an der Buchse „COM“ über USB, an der nativen USB-Buchse über das WLAN. Erst dann „Bereit“.
    /// </summary>
    private async Task CheckAfterFlashAsync(string port, string? written)
    {
        Status(Tr("Firmware geschrieben und geprüft (MD5), warte auf den Neustart des ESP32 …"));
        _portIds.Remove(port); _probed.Remove(port);
        var known = new[] { _settings.Host }.Concat(_settings.KnownHosts).Where(h => !string.IsNullOrWhiteSpace(h)).ToList();
        string? serial = _identity?.Serial;
        await Task.Delay(2500); // Bootloader und Start der Firmware
        DeviceIdentity? id = null;
        var until = DateTime.UtcNow.AddSeconds(20);
        while (id == null && DateTime.UtcNow < until)
        {
            if (SerialPort.GetPortNames().Contains(port))
                id = await Task.Run(() => DeviceCommands.QueryPort(port, TimeSpan.FromMilliseconds(700)));
            if (id == null && known.Count > 0)
            {
                var list = await DeviceCommands.DiscoverAsync(known, TimeSpan.FromSeconds(1));
                // nur dasselbe Board: bekannte Seriennummer, sonst das einzige im WLAN
                id = list.Select(x => x.Id).FirstOrDefault(i => serial != null && i.Serial == serial)
                     ?? (serial == null && list.Count == 1 ? list[0].Id : null);
            }
            if (id == null) await Task.Delay(1000);
        }
        if (id != null)
        {
            if (SerialPort.GetPortNames().Contains(port) && id.Wifi == "off") { _portIds[port] = id; _probed[port] = true; }
            Remember(id);
            _identity = null; // Hinweis „ältere Firmware“ nicht mehr zeigen
            ShowIdentity(id);
            Status(written == null || id.Version == written
                ? TrF($"Bereit – Firmware {id.Version} läuft auf {id.Name} (geprüft)")
                : TrF($"Firmware {written} wurde geschrieben, im Gerät meldet sich aber {id.Version}"));
        }
        else
            Status(Tr("Bereit – Firmware geschrieben und geprüft (MD5), der ESP32 hat neu gestartet. Seine Version zeigt er an der Buchse „COM“ oder im WLAN."));
    }

    /// <summary>Balken in der Statuszeile zeigen; Rückgabe meldet 0…1.</summary>
    private IProgress<double> ShowProgress()
    {
        ProgressBarStatus.Value = 0; ProgressPercent.Text = "0 %";
        ProgressBox.Visibility = Visibility.Visible;
        return new Progress<double>(f =>
        {
            ProgressBarStatus.Value = Math.Clamp(f, 0, 1);
            ProgressPercent.Text = $"{Math.Clamp(f, 0, 1) * 100:F0} %";
        });
    }

    private void HideProgress() => ProgressBox.Visibility = Visibility.Collapsed;

    // ---------- Update der App ----------

    private ReleaseInfo? _update;
    private bool _updating;

    /// <summary>Diese Version der App (ohne Git-Kennung).</summary>
    private static Version AppVersion =>
        AppUpdate.ParseVersion(typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion)
        ?? new Version(0, 0, 0);

    /// <summary>GitHub nach einer neueren Version fragen; neu: Hinweis in der Statuszeile, nichts springt auf.</summary>
    private async Task CheckForUpdateAsync(bool manual)
    {
        if (manual) Status(Tr("Suche nach einer neuen Version …"));
        var latest = await AppUpdate.FetchLatestAsync(CancellationToken.None);
        if (latest != null && AppUpdate.IsNewer(latest, AppVersion))
        {
            _update = latest;
            UpdateText.Text = TrF($"Update {latest.Version.ToString(3)} verfügbar");
            UpdateText.ToolTip = TrF($"Neue Version {latest.Version.ToString(3)} (diese: {AppVersion.ToString(3)}) – klicken oder Strg+U zum Laden und Installieren");
            UpdateText.Visibility = Visibility.Visible;
            if (manual) Status(TrF($"Neue Version {latest.Version.ToString(3)} verfügbar – Strg+U lädt und installiert sie"));
        }
        else if (manual)
            Status(latest == null ? Tr("Keine Verbindung zu GitHub – später noch einmal versuchen")
                                  : TrF($"Die App ist aktuell ({AppVersion.ToString(3)})"));
    }

    private void UpdateText_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => _ = OnUpdateRequested();

    /// <summary>Strg+U: ohne bekannte neue Version erst suchen, sonst nachfragen, laden, prüfen und das Setup starten.</summary>
    private async Task OnUpdateRequested()
    {
        if (_updating) return;
        if (_update == null) { await CheckForUpdateAsync(manual: true); return; }
        if (_runCts != null) { Status(Tr("Bitte zuerst die Aufnahme stoppen")); return; }
        var u = _update;
        string size = u.SetupSize > 0 ? $" ({u.SetupSize / 1e6:F0} MB)" : "";
        if (!Dialogs.Confirm(this, Tr("Update"),
                TrF($"Version {u.Version.ToString(3)} laden und installieren?{size}") + "\n\n" +
                Tr("Die App schließt sich dafür, das Setup führt durch die Installation. Einstellungen bleiben erhalten."),
                Tr("Laden und installieren")))
            return;
        _updating = true;
        try
        {
            Status(TrF($"Lade Version {u.Version.ToString(3)} …"));
            string path = await AppUpdate.DownloadAsync(u, ShowProgress(), CancellationToken.None);
            HideProgress();
            Status(Tr("Starte das Setup …"));
            SaveSettings();
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            Close();
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or TaskCanceledException or System.ComponentModel.Win32Exception)
        {
            Status(Tr("Update fehlgeschlagen: ") + ex.Message);
        }
        finally { _updating = false; HideProgress(); }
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
            case Key.E when Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift): ExportCsv_Click(this, e); break;
            case Key.H when Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift): ExportHtml_Click(this, e); break;
            case Key.E when ctrl: ExportVcd_Click(this, e); break;
            case Key.Add or Key.OemPlus: View.Zoom(finer: true); break;
            case Key.Subtract or Key.OemMinus: View.Zoom(finer: false); break;
            case Key.Home: View.ZoomFit(); break;
            case Key.D when Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift):
                _ = ToggleDevMode(); e.Handled = true; break;
            case Key.L when Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift):
                ThemeBox.SelectedIndex = (ThemeBox.SelectedIndex + 1) % ThemeBox.Items.Count; break; // Hell → Dunkel → System
            case Key.U when ctrl: _ = OnUpdateRequested(); break;
            case Key.F when Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift): FirmwareUpdate_Click(this, e); break;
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
        _settings.Language = English ? "en" : "de";
        _settings.Theme = Theme.Mode;
        _settings.Colors = Theme.Colors;
        _settings.Host = HostBox.Text.Trim();
        if (SamplesBox.SelectedItem is ComboBoxItem { Tag: int c }) _settings.Samples = c;
        if (PositionBox.SelectedItem is ComboBoxItem { Tag: string pos }) _settings.TriggerPosition = int.Parse(pos);
        _settings.DotCrossingMs = RepeatMs;
        _settings.Holdoff = Holdoff;
        _settings.TimePerDiv = TimePerDiv;
        _settings.TriggerText = TriggerText.Text;
        _settings.TriggerHex = _fieldHex;
        _settings.Save();
    }
}
