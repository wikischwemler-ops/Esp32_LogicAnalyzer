using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using LogicAnalyzer.Core.View;

namespace Esp32LogicAnalyzer;

/// <summary>
/// The menu "Design", the same in all tools: light, dark or like Windows, then the colours in two columns,
/// then the next design (F12). A click shows and keeps the choice; the menu stays open.
/// </summary>
internal sealed class DesignMenu
{
    private readonly Func<(string Mode, string Colors)> _now;
    private readonly Action<string, string> _choose;
    private readonly Func<bool> _dark;
    private readonly Func<string, string> _name;
    private readonly Func<string, string, string> _text;
    private readonly ResourceDictionary _look;
    private ItemsControl? _shown;

    /// <param name="now">Mode and colours that hold now.</param>
    /// <param name="choose">Shows and saves mode and colours.</param>
    /// <param name="dark">The dark side is shown.</param>
    /// <param name="name">Name of a design by its id.</param>
    /// <param name="text">Picks the text: first German, then English.</param>
    public DesignMenu(Func<(string Mode, string Colors)> now, Action<string, string> choose, Func<bool> dark,
        Func<string, string> name, Func<string, string, string> text)
    {
        (_now, _choose, _dark, _name, _text) = (now, choose, dark, name, text);
        var t = typeof(DesignGrid);
        _look = (ResourceDictionary)XamlReader.Parse(Look.Replace("@LOCAL@", $"clr-namespace:{t.Namespace};assembly={t.Assembly.GetName().Name}"));
    }

    /// <summary>F12 in this window takes the next design, also from a text box.</summary>
    public void Keys(UIElement window) => window.PreviewKeyDown += OnKey;

    /// <summary>Opens the menu below a button or an entry of a menu bar.</summary>
    public void Open(UIElement button)
    {
        var menu = Create();
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private ContextMenu Create()
    {
        var menu = new ContextMenu { Style = (Style)_look["DesignPopup"] };
        menu.PreviewKeyDown += OnKey;
        Fill(menu);
        return menu;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F12 || Keyboard.Modifiers != ModifierKeys.None) return;
        Next();
        e.Handled = true;
    }

    public void Next()
    {
        var (mode, colors) = _now();
        var all = ThemePalettes.All.Select(p => p.Id).ToList();
        Choose(mode, all[(all.IndexOf(ThemePalettes.Get(colors).Id) + 1) % all.Count]);
    }

    private void Choose(string mode, string colors)
    {
        _choose(mode, colors);
        Refresh();
    }

    private void Fill(ItemsControl host)
    {
        _shown = host;
        host.ItemsPanel = (ItemsPanelTemplate)_look["DesignPanel"];
        void Put(Control c, int row, int column, int span)
        {
            Grid.SetRow(c, row);
            Grid.SetColumn(c, column);
            Grid.SetColumnSpan(c, span);
            host.Items.Add(c);
        }

        MenuItem Entry(string text, object? id, Action run)
        {
            var item = new MenuItem { Header = text, Tag = id, Style = (Style)_look["DesignEntry"] };
            item.Click += (_, e) => { run(); e.Handled = true; };
            return item;
        }

        Separator Line() => new() { Style = (Style)_look["DesignLine"] };

        var modes = new[]
        {
            (ThemePalettes.LightMode, _text("Hell", "Light")), (ThemePalettes.DarkMode, _text("Dunkel", "Dark")),
            (ThemePalettes.SystemMode, _text("Wie Windows", "Like Windows")),
        };
        for (var i = 0; i < modes.Length; i++)
        {
            var id = modes[i].Item1;
            Put(Entry(modes[i].Item2, id, () => Choose(id, _now().Colors)), 0, 2 * i, 2);
        }

        Put(Line(), 1, 0, 6);
        var all = ThemePalettes.All;
        var half = (all.Count + 1) / 2;
        for (var i = 0; i < all.Count; i++)
        {
            var id = all[i].Id;
            Put(Entry(_name(id), id, () => Choose(_now().Mode, id)), 2 + i % half, i / half * 3, 3);
        }

        Put(Line(), 2 + half, 0, 6);
        var next = Entry(_text("Nächstes Design", "Next design"), null, Next);
        next.InputGestureText = "F12";
        Put(next, 3 + half, 0, 6);
        Refresh();
    }

    /// <summary>Marks the choice and takes over the colours of the design that holds now.</summary>
    private void Refresh()
    {
        if (_shown == null) return;
        var (mode, colors) = _now();
        mode = ThemePalettes.Mode(mode);
        var design = ThemePalettes.Get(colors);
        foreach (var item in _shown.Items.OfType<MenuItem>())
            item.IsChecked = item.Tag is string id && (id == mode || id == design.Id);
        var c = design.Colors(_dark());
        foreach (var (key, hex) in new[] { ("DesignBack", c.Surface), ("DesignOver", c.Surface2), ("DesignEdge", c.Line), ("DesignText", c.Text), ("DesignQuiet", c.Muted), ("DesignMark", c.Accent) })
            _shown.Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    }

    private const string Look = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:l="@LOCAL@">
            <ItemsPanelTemplate x:Key="DesignPanel"><l:DesignGrid KeyboardNavigation.DirectionalNavigation="Cycle"/></ItemsPanelTemplate>
            <Style x:Key="DesignEntry" TargetType="MenuItem">
                <Setter Property="OverridesDefaultStyle" Value="True"/>
                <Setter Property="StaysOpenOnClick" Value="True"/>
                <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
                <Setter Property="FontSize" Value="14"/>
                <Setter Property="Foreground" Value="{DynamicResource DesignText}"/>
                <Setter Property="Template">
                    <Setter.Value>
                        <ControlTemplate TargetType="MenuItem">
                            <Border x:Name="Row" Background="Transparent" CornerRadius="4" Padding="6,4,10,4">
                                <DockPanel>
                                    <TextBlock DockPanel.Dock="Right" Text="{TemplateBinding InputGestureText}" Foreground="{DynamicResource DesignQuiet}" Margin="16,0,0,0"/>
                                    <Grid x:Name="Circle" DockPanel.Dock="Left" Width="14" Height="14" Margin="0,0,7,0" VerticalAlignment="Center">
                                        <Ellipse x:Name="Ring" Stroke="{DynamicResource DesignQuiet}" StrokeThickness="1.2"/>
                                        <Ellipse x:Name="Dot" Width="7" Height="7" Fill="{DynamicResource DesignMark}" Visibility="Hidden"/>
                                    </Grid>
                                    <ContentPresenter ContentSource="Header" VerticalAlignment="Center"/>
                                </DockPanel>
                            </Border>
                            <ControlTemplate.Triggers>
                                <Trigger Property="Tag" Value="{x:Null}">
                                    <Setter TargetName="Circle" Property="Visibility" Value="Collapsed"/>
                                </Trigger>
                                <Trigger Property="IsChecked" Value="True">
                                    <Setter TargetName="Dot" Property="Visibility" Value="Visible"/>
                                    <Setter TargetName="Ring" Property="Stroke" Value="{DynamicResource DesignMark}"/>
                                </Trigger>
                                <Trigger Property="IsHighlighted" Value="True">
                                    <Setter TargetName="Row" Property="Background" Value="{DynamicResource DesignOver}"/>
                                </Trigger>
                            </ControlTemplate.Triggers>
                        </ControlTemplate>
                    </Setter.Value>
                </Setter>
            </Style>
            <Style x:Key="DesignLine" TargetType="Separator">
                <Setter Property="OverridesDefaultStyle" Value="True"/>
                <Setter Property="Template">
                    <Setter.Value>
                        <ControlTemplate TargetType="Separator"><Border Height="1" Margin="4" Background="{DynamicResource DesignEdge}"/></ControlTemplate>
                    </Setter.Value>
                </Setter>
            </Style>
            <Style x:Key="DesignPopup" TargetType="ContextMenu">
                <Setter Property="OverridesDefaultStyle" Value="True"/>
                <Setter Property="Template">
                    <Setter.Value>
                        <ControlTemplate TargetType="ContextMenu">
                            <Border Background="{DynamicResource DesignBack}" BorderBrush="{DynamicResource DesignEdge}" BorderThickness="1" CornerRadius="6" Padding="5">
                                <ItemsPresenter/>
                            </Border>
                        </ControlTemplate>
                    </Setter.Value>
                </Setter>
            </Style>
        </ResourceDictionary>
        """;
}

/// <summary>Three entries in the first row, two columns below.</summary>
public sealed class DesignGrid : Grid
{
    public DesignGrid()
    {
        for (var i = 0; i < 6; i++) ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 4 + (ThemePalettes.All.Count + 1) / 2; i++) RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
    }
}
