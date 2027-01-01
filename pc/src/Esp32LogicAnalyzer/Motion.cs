using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using LogicAnalyzer.Core.View;

namespace Esp32LogicAnalyzer;

/// <summary>
/// Bewegung des Themas Flow: Fenster, Menüs und neue Seiten blenden in einer Viertelsekunde ein,
/// erst schnell, dann weich. In jedem anderen Thema und ohne Animationseffekte in Windows ist
/// alles sofort da. Nichts ändert seinen Platz oder seine Größe.
/// </summary>
internal static class Motion
{
    private static Func<string> _theme = () => "";

    /// <summary>Aus, während Bilder vom Fenster entstehen.</summary>
    public static bool Paused { get; set; }

    private static bool On => !Paused && _theme() == ThemePalettes.FlowId && SystemParameters.ClientAreaAnimation;

    public static void Attach(Func<string> theme)
    {
        _theme = theme;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) => FadeIn((s as Window)?.Content as UIElement)));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
            new RoutedEventHandler((s, _) => FadeIn(s as UIElement)));
    }

    /// <summary>Blendet ein, was gerade erschienen ist.</summary>
    public static void FadeIn(UIElement? shown)
    {
        if (shown is null || !On) return;
        shown.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(250))
        {
            EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        });
    }
}
