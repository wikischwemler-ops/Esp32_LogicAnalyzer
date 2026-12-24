using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LogicAnalyzer.Core;

namespace Esp32LogicAnalyzer;

/// <summary>
/// Hält ein Fenster ganz auf dem Bildschirm: beim Öffnen, nach dem Verschieben auf einen anderen Bildschirm und wenn
/// sich Auflösung, Skalierung oder Taskleiste ändern. Der Inhalt wird passend zum Bildschirm vergrößert oder verkleinert.
/// </summary>
public sealed class ScreenFit
{
    private const int DisplayChange = 0x007E, SettingChange = 0x001A, DpiChanged = 0x02E0, ExitSizeMove = 0x0232;

    private readonly Window _window;
    private readonly DesignSize _design;
    private IntPtr _handle;
    private IntPtr _monitor;
    private bool _pending;

    /// <summary>Für Bilder mit fester Größe abschalten, bevor Fenster entstehen.</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>Im Konstruktor des Fensters nach InitializeComponent anlegen.</summary>
    public ScreenFit(Window window, DesignSize design)
    {
        _window = window;
        _design = design;
        if (!Enabled)
            return;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.SourceInitialized += (_, _) => Open();
        window.StateChanged += (_, _) => FitLater();
    }

    /// <summary>Aktueller Maßstab des Inhalts.</summary>
    public double Zoom { get; private set; } = 1;

    private double Scale => GetDpiForWindow(_handle) / 96.0;

    private void Open()
    {
        _handle = new WindowInteropHelper(_window).Handle;
        HwndSource.FromHwnd(_handle)!.AddHook(Hook);
        _monitor = StartMonitor();
        var work = Work(_monitor);
        // Erst auf den Zielbildschirm setzen, dann gilt dessen Skalierung.
        SetWindowPos(_handle, IntPtr.Zero, work.X, work.Y, 0, 0, 0x0015);
        ApplyZoom();
        Place(WindowFit.Start(work, Scale, _design));
    }

    private IntPtr StartMonitor()
    {
        // immer auf dem Hauptmonitor öffnen, nicht auf dem mit der Maus
        return MonitorFromPoint(new NativePoint(), 2);
    }

    private void ApplyZoom()
    {
        var zoom = WindowFit.Zoom(Work(_monitor), Scale, _design);
        if (zoom == Zoom)
            return;
        Zoom = zoom;
        SetZoom(_window, zoom);
    }

    private IntPtr Hook(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message is DisplayChange or SettingChange or DpiChanged)
            FitLater();
        else if (message == ExitSizeMove && MonitorFromWindow(_handle, 2) != _monitor)
            FitLater();
        return IntPtr.Zero;
    }

    /// <summary>Windows schickt mehrere Meldungen und verschiebt Fenster auch selbst: erst danach eingreifen.</summary>
    private void FitLater()
    {
        if (_pending || _handle == IntPtr.Zero)
            return;
        _pending = true;
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _pending = false;
            // Nicht stören, solange das Fenster noch mit der Maus gezogen wird (danach kommt ExitSizeMove).
            if ((GetAsyncKeyState(1) & 0x8000) != 0 && _window.WindowState == WindowState.Normal && MonitorFromWindow(_handle, 2) != _monitor)
                return;
            Fit();
        });
    }

    private void Fit()
    {
        if (!IsWindow(_handle) || _window.WindowState == WindowState.Minimized)
            return;
        _monitor = MonitorFromWindow(_handle, 2);
        ApplyZoom();
        if (_window.WindowState != WindowState.Normal)
            return;
        var now = Rect(_handle);
        var inside = WindowFit.Inside(now, Work(_monitor));
        if (inside != now)
            Place(inside);
    }

    // ---------- Dialoge, deren Größe sich nach dem Inhalt richtet ----------

    /// <summary>
    /// Dialog im gleichen Maßstab wie das Hauptfenster zeigen und ganz auf dem Bildschirm halten. Passt er trotzdem nicht,
    /// wird er so weit verkleinert, dass auch die unteren Knöpfe erreichbar sind. Vor dem Anzeigen aufrufen.
    /// </summary>
    public static void Dialog(Window dialog, DesignSize main)
    {
        if (!Enabled)
            return;
        double width = dialog.Width, minWidth = dialog.MinWidth, applied = 1;
        var pending = false;

        void Apply(double zoom)
        {
            applied = zoom;
            SetZoom(dialog, zoom);
            dialog.MinWidth = minWidth * zoom;
            if (!double.IsNaN(width))
                dialog.Width = width * zoom;
        }

        // WPF hat den Dialog mit der Größe vor dem Skalieren zentriert.
        void Center()
        {
            if (dialog.Owner is not { } owner)
                return;
            var handle = new WindowInteropHelper(dialog).Handle;
            var (now, around) = (Rect(handle), Rect(new WindowInteropHelper(owner).Handle));
            SetWindowPos(handle, IntPtr.Zero, around.X + (around.Width - now.Width) / 2, around.Y + (around.Height - now.Height) / 2, 0, 0, 0x0015);
        }

        void Keep()
        {
            var handle = new WindowInteropHelper(dialog).Handle;
            if (handle == IntPtr.Zero)
                return;
            dialog.UpdateLayout();
            var work = Work(MonitorFromWindow(handle, 2));
            var shrink = WindowFit.Shrink(Rect(handle), work);
            if (shrink < 1)
            {
                Apply(applied * shrink);
                dialog.UpdateLayout();
                Center();
            }

            var now = Rect(handle);
            var inside = WindowFit.Inside(now, work);
            // Nur verschieben: Eine gesetzte Größe würde die Anpassung an den Inhalt abschalten.
            if (inside.X != now.X || inside.Y != now.Y)
                SetWindowPos(handle, IntPtr.Zero, inside.X, inside.Y, 0, 0, 0x0015);
        }

        void KeepLater()
        {
            if (pending)
                return;
            pending = true;
            dialog.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                pending = false;
                Keep();
            });
        }

        dialog.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(dialog).Handle;
            var reference = dialog.Owner is { } owner ? new WindowInteropHelper(owner).Handle : handle;
            Apply(WindowFit.Zoom(Work(MonitorFromWindow(reference, 2)), GetDpiForWindow(reference) / 96.0, main));
            dialog.UpdateLayout();
            Center();
            HwndSource.FromHwnd(handle)!.AddHook((IntPtr _, int message, IntPtr _, IntPtr _, ref bool _) =>
            {
                if (message is DisplayChange or SettingChange or DpiChanged)
                    KeepLater();
                return IntPtr.Zero;
            });
        };
        dialog.ContentRendered += (_, _) => Keep();
        // Der Inhalt kann später wachsen, zum Beispiel durch eine Meldung.
        dialog.SizeChanged += (_, _) => KeepLater();
    }

    private static void SetZoom(Window window, double zoom)
    {
        ((FrameworkElement)window.Content).LayoutTransform = new ScaleTransform(zoom, zoom);
        // „Display“ rundet Buchstaben auf ganze Punkte der unskalierten Größe und wirkt verkleinert unruhig.
        TextOptions.SetTextFormattingMode(window, zoom == 1 ? TextFormattingMode.Display : TextFormattingMode.Ideal);
    }

    private static PixelRect Rect(IntPtr handle)
    {
        GetWindowRect(handle, out var r);
        return new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    private void Place(PixelRect r) => SetWindowPos(_handle, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, 0x0014);

    private static PixelRect Work(IntPtr monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(monitor, ref info);
        var w = info.Work;
        return new PixelRect(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top);
    }

    private struct NativePoint { public int X, Y; }
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public int Flags; }

    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, int flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, int flags);
    [DllImport("user32.dll")] private static extern int GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}
