using System.IO;
using System.Text.Json;

namespace Esp32LogicAnalyzer;

/// <summary>Zuletzt benutzte Einstellungen in %APPDATA%\Esp32LogicAnalyzer\settings.json.</summary>
internal sealed class Settings
{
    public string? Device { get; set; }
    public string Host { get; set; } = "";
    public int Samples { get; set; } = 100_000;
    public double Rate { get; set; } = 10e6;
    public string? Folder { get; set; }
    public int TriggerPosition { get; set; } = 10; // Vorlauf in Prozent
    public int RepeatMs { get; set; } = 3000; // Wiederholung im Lauf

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
