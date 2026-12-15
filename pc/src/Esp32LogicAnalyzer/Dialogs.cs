using static LogicAnalyzer.Core.Loc;
using System.Windows;
using System.Windows.Controls;
using LogicAnalyzer.Core.Decoders;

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
        var dlg = w;
        ok.Click += (_, _) => dlg.DialogResult = true;
        return w;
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
