using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Esp32LogicAnalyzer;

public partial class App : Application
{
    /// <summary>
    /// Aufrufe: Datei (Doppelklick auf .lacap), --demo (Beispielsitzung),
    /// --view von bis (Sekunden), --cursor a b (Sekunden), --snapshot bild.png (Fenster als Bild speichern und beenden),
    /// --no-focus (Fenster öffnen, ohne den Tastaturfokus zu nehmen),
    /// --trigger-text text (Trigger auf diese Zeichenfolge einstellen),
    /// --export-vcd datei.vcd (aktuelle Aufnahme als VCD schreiben; nach --demo bzw. der Datei angeben).
    /// </summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var w = new MainWindow();
        if (e.Args.Contains("--snapshot"))
        {
            // nur ein Bild speichern: nichts auf dem Bildschirm zeigen und den Fokus nicht nehmen
            w.ShowActivated = false; w.ShowInTaskbar = false;
            w.Left = SystemParameters.VirtualScreenLeft - w.Width - 100;
        }
        if (e.Args.Contains("--no-focus")) w.ShowActivated = false;
        w.Show();
        string? snapshot = null;
        (double, double)? view = null, cursor = null;
        var a = e.Args;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] == "--demo") w.LoadDemoSession();
            else if (a[i] == "--trigger-text" && i + 1 < a.Length) w.SetTriggerText(a[++i]);
            else if (a[i] == "--snapshot" && i + 1 < a.Length) snapshot = a[++i];
            else if (a[i] == "--export-vcd" && i + 1 < a.Length) w.ExportVcd(a[++i]);
            else if (a[i] == "--view" && i + 2 < a.Length) view = (Num(a[++i]), Num(a[++i]));
            else if (a[i] == "--cursor" && i + 2 < a.Length) cursor = (Num(a[++i]), Num(a[++i]));
            else if (File.Exists(a[i])) w.OpenFile(a[i]);
        }
        if (view == null && cursor == null && snapshot == null) return;

        w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            if (view is var (v0, v1)) w.ShowSeconds(v0, v1);
            if (cursor is var (c0, c1)) w.ShowCursors(c0, c1);
            if (snapshot == null) return;
            w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                SaveWindow(w, snapshot);
                Shutdown();
            });
        });
    }

    private static double Num(string s) => double.Parse(s, CultureInfo.InvariantCulture);

    private static void SaveWindow(Window w, string path)
    {
        var content = (FrameworkElement)w.Content;
        var dpi = VisualTreeHelper.GetDpi(w);
        var bmp = new RenderTargetBitmap((int)(content.ActualWidth * dpi.DpiScaleX), (int)(content.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(content);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
