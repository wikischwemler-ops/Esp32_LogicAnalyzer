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
    /// --trigger-text text bzw. --trigger-hex "72 6C 64" (Trigger auf diese Zeichenfolge einstellen),
    /// --run (mit --snapshot: Aufnahme starten, Bild nach 4 s),
    /// --select von bis (Sekunden, UART-Zeichen markieren),
    /// --export-vcd datei.vcd (aktuelle Aufnahme als VCD schreiben; nach --demo bzw. der Datei angeben).
    /// </summary>
    /// <summary>Absturz festhalten: %APPDATA%\Esp32LogicAnalyzer\absturz.log (ohne persönliche Daten, nur Fehlermeldung und Stelle).</summary>
    private static void LogCrash(string where, object? ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Esp32LogicAnalyzer");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "absturz.log"), $"--- {where}\n{ex}\n");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, x) => LogCrash("Oberfläche", x.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, x) => LogCrash("Programm", x.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, x) => LogCrash("Hintergrund", x.Exception);
        base.OnStartup(e);
        if (WikiHub.SayVersion(e.Args))
        {
            Shutdown();
            return;
        }
        Theme.FollowWindows();
        Motion.Paused = e.Args.Contains("--snapshot");
        Motion.Attach(() => Theme.Colors);
        // Bilder haben eine feste Größe und entstehen außerhalb des Bildschirms
        ScreenFit.Enabled = !e.Args.Contains("--snapshot");
        Settings.Disabled = e.Args.Contains("--snapshot") && !e.Args.Contains("--run");
        var w = new MainWindow();
        if (e.Args.Contains("--snapshot"))
        {
            // nur ein Bild speichern: nichts auf dem Bildschirm zeigen und den Fokus nicht nehmen
            w.ShowActivated = false; w.ShowInTaskbar = false;
            w.Left = SystemParameters.VirtualScreenLeft - w.Width - 100; w.Top = SystemParameters.WorkArea.Top;
        }
        if (e.Args.Contains("--no-focus")) w.ShowActivated = false;
        w.Show();
        string? snapshot = null;
        double wait = 4; // Sekunden Lauf vor dem Bild (--run)
        (double, double)? view = null, cursor = null, select = null;
        var a = e.Args;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] == "--demo") w.LoadDemoSession();
            else if (a[i] == "--trigger-text" && i + 1 < a.Length) w.SetTriggerText(a[++i], hex: false);
            else if (a[i] == "--trigger-hex" && i + 1 < a.Length) w.SetTriggerText(a[++i], hex: true);
            else if (a[i] == "--trigger" && i + 2 < a.Length) w.SetEdgeTrigger((int)Num(a[++i]), a[++i] != "fall");
            else if (a[i] == "--holdoff" && i + 1 < a.Length) w.SetHoldoff(Num(a[++i]));
            else if (a[i] == "--mode" && i + 1 < a.Length) w.SetMode(a[++i]);
            else if (a[i] == "--theme" && i + 1 < a.Length) w.SetTheme(a[++i]);
            else if (a[i] == "--colors" && i + 1 < a.Length) w.SetColors(a[++i]);
            else if (a[i] == "--rows" && i + 1 < a.Length) w.SetDecoderRows(a[++i]);
            else if (a[i] == "--show" && i + 1 < a.Length) w.ShowChannels(a[++i]);
            else if (a[i] == "--select" && i + 2 < a.Length) select = (Num(a[++i]), Num(a[++i]));
            else if (a[i] == "--snapshot" && i + 1 < a.Length) snapshot = a[++i];
            else if (a[i] == "--wait" && i + 1 < a.Length) wait = Num(a[++i]);
            else if (a[i] == "--export-vcd" && i + 1 < a.Length) w.ExportVcd(a[++i]);
            else if (a[i] == "--export-csv" && i + 1 < a.Length) w.ExportCsv(a[++i], decoded: false);
            else if (a[i] == "--export-decoded" && i + 1 < a.Length) w.ExportCsv(a[++i], decoded: true);
            else if (a[i] == "--export-html" && i + 1 < a.Length) w.ExportHtml(a[++i]);
            else if (a[i] == "--view" && i + 2 < a.Length) view = (Num(a[++i]), Num(a[++i]));
            else if (a[i] == "--cursor" && i + 2 < a.Length) cursor = (Num(a[++i]), Num(a[++i]));
            else if (File.Exists(a[i])) w.OpenFile(a[i]);
        }
        if (view == null && cursor == null && select == null && snapshot == null) return;

        w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            if (view is var (v0, v1)) w.ShowSeconds(v0, v1);
            if (cursor is var (c0, c1)) w.ShowCursors(c0, c1);
            if (select is var (s0, s1)) w.SelectSeconds(s0, s1);
            if (snapshot == null) return;
            w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
            {
                if (a.Contains("--run")) { w.StartRun(); await Task.Delay(TimeSpan.FromSeconds(wait)); } // Bild aus dem laufenden Betrieb
                SaveWindow(w, snapshot);
                Shutdown();
            });
        });
    }

    private static double Num(string s) => double.Parse(s, CultureInfo.InvariantCulture);

    private static void SaveWindow(Window w, string path)
    {
        var content = (FrameworkElement)w.Content;
        // Bilder immer gleich groß: Windows begrenzt das Fenster auf den Bildschirm. Deshalb den Inhalt verkleinert
        // einpassen und das Bild entsprechend feiner zeichnen.
        const int width = 1384, height = 761;
        double scale = Math.Min(1, Math.Min(content.ActualWidth / width, content.ActualHeight / height));
        content.LayoutTransform = new ScaleTransform(scale, scale);
        content.Width = width; content.Height = height;
        content.HorizontalAlignment = HorizontalAlignment.Left; content.VerticalAlignment = VerticalAlignment.Top;
        w.UpdateLayout();
        var bmp = new RenderTargetBitmap(width, height, 96 / scale, 96 / scale, PixelFormats.Pbgra32);
        bmp.Render(content);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
