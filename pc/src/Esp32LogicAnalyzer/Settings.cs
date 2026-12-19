using System.IO;
using System.Text.Json;

namespace Esp32LogicAnalyzer;

/// <summary>Zuletzt benutzte Einstellungen in %APPDATA%\Esp32LogicAnalyzer\settings.json.</summary>
internal sealed class Settings
{
    public string? Device { get; set; }
    public string Language { get; set; } = "en"; // "en" oder "de"
    public string Theme { get; set; } = "light"; // "light", "dark" oder "system" (wie Windows)
    public string Host { get; set; } = "";
    public List<string> KnownHosts { get; set; } = []; // WLAN-Adressen gefundener ESP32, für die Suche ohne Rundruf
    public int Samples { get; set; } = 100_000;
    public string? Folder { get; set; }
    public int TriggerPosition { get; set; } = 10; // Vorlauf in Prozent
    public double Holdoff { get; set; } // Hold-off in Sekunden, 0 = aus
    public string TriggerText { get; set; } = ""; // Zeichenfolge für den Text-Trigger
    public bool TriggerHex { get; set; } // die Zeichenfolge ist als Hex geschrieben
    public int DotCrossingMs { get; set; } = 100_000; // so lange braucht der Punkt einmal übers Bild, gleich bei jeder Zeitbasis
    public double TimePerDiv { get; set; } = 2e-3; // Zeit je Feld, 10 Felder

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Esp32LogicAnalyzer", "settings.json");

    public static Settings Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* nicht wichtig */ }
    }
}
