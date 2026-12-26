using static LogicAnalyzer.Core.Loc;
using System.Windows;
using System.Windows.Controls;
using LogicAnalyzer.Core.Decoders;
using LogicAnalyzer.Core.Devices;
using System.IO.Ports;

namespace Esp32LogicAnalyzer;

/// <summary>Kleine Dialoge, im Code aufgebaut.</summary>
internal static class Dialogs
{
    private static Window Make(Window owner, string title, UIElement content, out Button ok, out Button cancel, Button? extra = null)
    {
        ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80, Margin = new Thickness(6, 0, 0, 0) };
        cancel = new Button { Content = Tr("Abbrechen"), IsCancel = true, MinWidth = 80, Margin = new Thickness(6, 0, 0, 0) };
        var buttons = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
        if (extra != null) { DockPanel.SetDock(extra, Dock.Left); buttons.Children.Add(extra); }
        DockPanel.SetDock(cancel, Dock.Right); DockPanel.SetDock(ok, Dock.Right);
        buttons.Children.Add(cancel); buttons.Children.Add(ok);
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(content);
        root.Children.Add(buttons);
        var w = new Window
        {
            Title = title, Owner = owner, Content = root, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, MinWidth = 320,
        };
        // Farben wie das Hauptfenster, auch die Titelleiste
        w.SetResourceReference(Control.BackgroundProperty, "WindowBg");
        w.SetResourceReference(Control.ForegroundProperty, "Ink");
        Theme.SetTitleBar(w);
        ScreenFit.Dialog(w, MainWindow.Design);
        var dlg = w;
        ok.Click += (_, _) => dlg.DialogResult = true;
        return w;
    }

    /// <summary>
    /// Firmware aktualisieren: zeigt Port, Version im Gerät und mitgelieferte Version. Rückgabe: "" = mitgelieferte
    /// Firmware, sonst Pfad einer eigenen firmware.bin, null = abgebrochen.
    /// </summary>
    public static (string Port, string File)? FirmwareUpdate(Window owner, IReadOnlyDictionary<string, string> ports, string pre,
        string? device, string? bundled)
    {
        var portBox = new ComboBox { MinWidth = 260, Margin = new Thickness(0, 0, 0, 10) };
        foreach (var (p, label) in ports) portBox.Items.Add(new ComboBoxItem { Content = label, Tag = p, IsSelected = p == pre });
        var portRow = new DockPanel();
        portRow.Children.Add(new TextBlock { Text = Tr("COM-Port"), Width = 80, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) });
        portRow.Children.Add(portBox);
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 460 };
        var panel = new StackPanel();
        panel.Children.Add(portRow);
        panel.Children.Add(text);
        text.Text = Tr("Im Gerät: ") + (device ?? Tr("unbekannt (nicht verbunden oder ältere Firmware)")) + "\n" +
                    Tr("Mitgeliefert: ") + (bundled ?? Tr("keine")) + "\n\n" +
                    Tr("Geschrieben wird nur die Firmware; WLAN-Zugangsdaten und Entwicklermodus im Gerät bleiben. " +
                       "Wurde das WLAN beim Bauen eingetragen statt über „WLAN …“, danach über „WLAN …“ neu einrichten.") + "\n\n" +
                    Tr("Nicht abziehen, bis die Statuszeile „geprüft“ meldet (etwa 20 s).");
        string? file = null;
        var other = new Button { Content = Tr("Andere Datei …"), MinWidth = 80 };
        var w = Make(owner, Tr("Firmware aktualisieren"), panel, out var ok, out _, other);
        ok.Content = Tr("Aktualisieren");
        if (bundled == null) { ok.IsEnabled = false; ok.IsDefault = false; other.IsDefault = true; }
        other.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Tr("Firmware") + " (firmware.bin)|*.bin", Title = Tr("Firmware wählen") };
            if (dlg.ShowDialog(w) == true) { file = dlg.FileName; w.DialogResult = true; }
        };
        w.Loaded += (_, _) => (ok.IsEnabled ? ok : other).Focus();
        if (w.ShowDialog() != true || portBox.SelectedItem is not ComboBoxItem { Tag: string port }) return null;
        return (port, file ?? "");
    }

    /// <summary>Frage mit Ja-Knopf (Enter) und Abbrechen (Esc).</summary>
    public static bool Confirm(Window owner, string title, string text, string yes)
    {
        var panel = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
        var w = Make(owner, title, panel, out var ok, out _);
        ok.Content = yes;
        return w.ShowDialog() == true;
    }

    public static string? Input(Window owner, string title, string label, string value)
    {
        // festes Feld statt nackter TextBox (springt nicht beim Fokus)
        var box = new TextBox { Text = value, Style = (Style)Application.Current.FindResource("PlainBox") };
        var field = new Border { Style = (Style)Application.Current.FindResource("FixedField"), MinWidth = 260, Child = box };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(field);
        var w = Make(owner, title, panel, out _, out _);
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return w.ShowDialog() == true ? box.Text.Trim() : null;
    }

    /// <summary>
    /// WLAN des ESP32 über USB einrichten: Netze suchen, eines wählen, Passwort eingeben. Der ESP32 speichert es,
    /// startet neu und verbindet sich. Gibt eine Meldung für die Statuszeile zurück (null = abgebrochen).
    /// </summary>
    public static string? WifiSetup(Window owner, string portName)
    {
        SerialPort port;
        try { port = DeviceCommands.OpenQuiet(portName); }
        catch (Exception e) { return TrF($"{portName} lässt sich nicht öffnen: {e.Message}"); }
        using var portOwner = port;
        string? Ask(string line, double seconds) { port.DiscardInBuffer(); return DeviceCommands.Send(port.BaseStream, line, TimeSpan.FromSeconds(seconds)); }

        var id = Ask("info", 1) is { } j ? DeviceIdentity.Parse(j) : null;
        if (id == null) return TrF($"An {portName} antwortet kein ESP32 Logic Analyzer mit Firmware ab 0.2.");

        var head = new TextBlock { Text = id.Summary, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) };
        var now = new TextBlock
        {
            Margin = new Thickness(0, 0, 0, 12),
            Text = id.Wifi switch
            {
                "home" => TrF($"Jetzt verbunden mit {id.Ssid} ({id.Ip})"),
                "own" => TrF($"Jetzt eigenes WLAN {id.Ssid} offen"),
                "off" => Tr("WLAN gerade aus (Betrieb über USB)"),
                _ => Tr("WLAN verbindet …"),
            },
        };
        now.SetResourceReference(TextBlock.ForegroundProperty, "InkDim");
        var nets = new ComboBox { IsEditable = true, Width = 230, ToolTip = Tr("Netz wählen oder Namen eintippen") };
        var search = new Button { Content = Tr("Suchen"), MinWidth = 70, Margin = new Thickness(6, 0, 0, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(nets); row.Children.Add(search);
        var pass = new PasswordBox { Style = (Style)Application.Current.FindResource("PlainPassword") };
        var passField = new Border { Style = (Style)Application.Current.FindResource("FixedField"), Width = 306, Child = pass, HorizontalAlignment = HorizontalAlignment.Left };
        // feste Höhe: die Meldung ändert nichts an der Größe des Fensters
        var info = new TextBlock { Height = 34, TextWrapping = TextWrapping.Wrap, Width = 306, Margin = new Thickness(0, 10, 0, 0) };
        info.SetResourceReference(TextBlock.ForegroundProperty, "InkDim");

        var panel = new StackPanel();
        panel.Children.Add(head); panel.Children.Add(now);
        panel.Children.Add(new TextBlock { Text = Tr("WLAN"), Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(row);
        panel.Children.Add(new TextBlock { Text = Tr("Passwort"), Margin = new Thickness(0, 10, 0, 4) });
        panel.Children.Add(passField);
        panel.Children.Add(info);

        var forget = new Button { Content = Tr("Vergessen"), MinWidth = 80, ToolTip = Tr("Gespeichertes WLAN im ESP32 löschen") };
        var w = Make(owner, Tr("WLAN einrichten"), panel, out var ok, out _, forget);
        ok.Content = Tr("Speichern");
        bool doForget = false;
        forget.Click += (_, _) => { doForget = true; w.DialogResult = true; };

        async Task Scan()
        {
            search.IsEnabled = false;
            info.Text = Tr("Suche WLAN-Netze …");
            var list = DeviceCommands.ParseNetworks(await Task.Run(() => Ask("scan", 8)));
            string keep = nets.Text;
            nets.Items.Clear();
            foreach (var n in list)
                nets.Items.Add(new ComboBoxItem { Content = n.Ssid, ToolTip = $"{n.Rssi} dBm{(n.Locked ? "" : " · " + Tr("offen"))}" });
            nets.Text = keep.Length > 0 ? keep : id.Wifi == "home" ? id.Ssid : list.FirstOrDefault()?.Ssid ?? "";
            info.Text = list.Count > 0 ? TrF($"{list.Count} Netze gefunden") : Tr("Keine Netze gefunden");
            search.IsEnabled = true;
        }
        search.Click += async (_, _) => await Scan();
        w.Loaded += async (_, _) => { await Scan(); pass.Focus(); };

        if (w.ShowDialog() != true) return null;
        if (doForget)
            return DeviceCommands.IsOk(Ask("forget", 2)) ? Tr("WLAN im ESP32 gelöscht – er startet neu und öffnet sein eigenes WLAN") : Tr("WLAN löschen hat nicht geklappt");
        string ssid = nets.Text.Trim();
        if (ssid.Length == 0) return Tr("Kein WLAN gewählt – nichts geändert");
        return DeviceCommands.IsOk(Ask(DeviceCommands.WifiCommand(ssid, pass.Password), 2))
            ? TrF($"WLAN {ssid} im ESP32 gespeichert – er startet neu und verbindet sich")
            : Tr("Speichern hat nicht geklappt (Name höchstens 32, Passwort höchstens 64 Zeichen)");
    }

    public enum DecoderResult { Cancel, Ok, Remove }

    /// <summary>Kanäle und Optionen eines Dekoders einstellen.</summary>
    public static DecoderResult EditDecoder(Window owner, DecoderInstance inst, int channelCount, IReadOnlyList<string> names, bool isNew)
    {
        var d = inst.Decoder;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        int row = 0;
        void AddRow(string label, FrameworkElement el)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tb = new TextBlock { Text = label, Margin = new Thickness(0, 4, 12, 4), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(tb, row); Grid.SetRow(el, row); Grid.SetColumn(el, 1);
            el.Margin = new Thickness(0, 3, 0, 3);
            grid.Children.Add(tb); grid.Children.Add(el);
            row++;
        }

        var chBoxes = new Dictionary<string, ComboBox>();
        foreach (var c in d.Channels)
        {
            var cb = new ComboBox();
            bool auto = d.SupportsAutoChannel;
            cb.Items.Add(c.Optional ? Tr("– (nicht benutzt)") : Tr("– bitte wählen"));
            if (auto) cb.Items.Add(Tr("Auto (im Signal suchen)"));
            int offset = auto ? 2 : 1;
            for (int i = 0; i < channelCount; i++)
                cb.Items.Add(i < names.Count && !string.IsNullOrWhiteSpace(names[i]) && names[i] != $"D{i}" ? $"D{i} ({names[i]})" : $"D{i}");
            inst.Channels.TryGetValue(c.Key, out var v);
            cb.SelectedIndex = auto && v == DecoderInstance.AutoChannel ? 1 : v >= 0 && v < channelCount ? v + offset : 0;
            cb.Tag = offset;
            chBoxes[c.Key] = cb;
            AddRow(c.Label + (c.Optional ? " (optional)" : ""), cb);
        }
        var optBoxes = new Dictionary<string, ComboBox>();
        foreach (var o in d.Options)
        {
            var cb = new ComboBox { IsEditable = o.Key == "baud" };
            foreach (var choice in o.Choices ?? []) cb.Items.Add(Tr(choice)); // gespeichert wird immer der deutsche Schlüssel
            cb.Text = inst.Options.TryGetValue(o.Key, out var v) ? v : o.Default;
            if (!cb.IsEditable) cb.SelectedIndex = Math.Max(0, Array.IndexOf(o.Choices ?? [], cb.Text));
            optBoxes[o.Key] = cb;
            AddRow(Tr(o.Label), cb);
        }

        var header = new StackPanel();
        header.Children.Add(new TextBlock { Text = d.Name, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });
        header.Children.Add(grid);

        var result = DecoderResult.Cancel;
        Button? remove = isNew ? null : new Button { Content = Tr("Entfernen"), MinWidth = 80 };
        var w = Make(owner, isNew ? Tr("Dekoder hinzufügen") : Tr("Dekoder bearbeiten"), header, out var okBtn, out _, remove);
        okBtn.Click += (_, _) => result = DecoderResult.Ok;
        if (remove != null) remove.Click += (_, _) => { result = DecoderResult.Remove; w.DialogResult = false; };
        w.ShowDialog();
        if (result == DecoderResult.Ok)
        {
            foreach (var (key, cb) in chBoxes)
            {
                int offset = (int)cb.Tag;
                inst.Channels[key] = cb.SelectedIndex == 0 ? -1
                    : offset == 2 && cb.SelectedIndex == 1 ? DecoderInstance.AutoChannel
                    : cb.SelectedIndex - offset;
            }
            foreach (var o in d.Options)
                inst.Options[o.Key] = optBoxes[o.Key] is { IsEditable: false } cb && cb.SelectedIndex >= 0 ? o.Choices![cb.SelectedIndex] : optBoxes[o.Key].Text;
        }
        return result;
    }
}
