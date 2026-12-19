using System.Text;
using static LogicAnalyzer.Core.Loc;

namespace LogicAnalyzer.Core.Flashing;

/// <summary>Chip, wie ihn der ROM-Bootloader und der Kopf des Firmware-Abbilds nennen.</summary>
public enum EspChip { Esp32 = 0, Esp32S3 = 9 }

/// <summary>
/// App-Abbild der Firmware (firmware.bin): Kopf mit Chip-Kennung und die App-Beschreibung von ESP-IDF
/// (Version und Projektname). Wird an 0x10000 geschrieben; Bootloader, Partitionstabelle und NVS bleiben.
/// </summary>
public sealed record FirmwareImage(byte[] Data, EspChip Chip, string Version, string Project)
{
    /// <summary>Hier liegt die App (Partition „factory“).</summary>
    public const uint AppOffset = 0x10000;
    /// <summary>Größe der Partition „factory“ (partitions.csv).</summary>
    public const int AppMaxSize = 0x300000;
    /// <summary>Partitionstabelle im Flash.</summary>
    public const uint PartitionOffset = 0x8000;
    public const string ProjectName = "esp32_logic_analyzer";

    public static string ChipName(EspChip c) => c == EspChip.Esp32S3 ? "ESP32-S3" : "ESP32";

    /// <summary>Abbild prüfen und lesen; wirft eine verständliche Meldung, wenn es keine Firmware für den Logic Analyzer ist.</summary>
    public static FirmwareImage Parse(byte[] data)
    {
        if (data.Length < 112 || data[0] != 0xE9)
            throw new InvalidDataException(Tr("Keine ESP32-Firmware (firmware.bin erwartet)"));
        if (data.Length > AppMaxSize)
            throw new InvalidDataException(TrF($"Firmware zu groß: {data.Length} Byte, Platz für {AppMaxSize} Byte"));
        int chipId = data[12] | data[13] << 8;
        if (chipId is not (0 or 9))
            throw new InvalidDataException(TrF($"Firmware für einen anderen Chip (Kennung {chipId})"));
        // erstes Segment: esp_app_desc_t mit Magic 0xABCD5432, Version ab Byte 16, Projektname ab Byte 48
        uint magic = BitConverter.ToUInt32(data, 32);
        if (magic != 0xABCD5432)
            throw new InvalidDataException(Tr("Firmware ohne App-Beschreibung (kein ESP-IDF-Abbild)"));
        string version = Text(data, 48, 32), project = Text(data, 80, 32);
        if (project != ProjectName)
            throw new InvalidDataException(TrF($"Firmware gehört zu „{project}“, nicht zum Logic Analyzer"));
        return new FirmwareImage(data, (EspChip)chipId, version, project);
    }

    private static string Text(byte[] d, int at, int len)
    {
        int end = Array.IndexOf(d, (byte)0, at, len);
        return Encoding.ASCII.GetString(d, at, (end < 0 ? at + len : end) - at);
    }
}
