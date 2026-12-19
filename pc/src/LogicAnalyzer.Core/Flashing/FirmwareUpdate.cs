using System.IO.Ports;
using System.Security.Cryptography;
using static LogicAnalyzer.Core.Loc;

namespace LogicAnalyzer.Core.Flashing;

/// <summary>
/// Firmware über USB aktualisieren: nur die App an 0x10000 wird geschrieben. Bootloader, Partitionstabelle
/// und NVS (WLAN-Zugangsdaten, Entwicklermodus) bleiben unberührt.
/// </summary>
public static class FirmwareUpdate
{
    /// <summary>Mitgelieferte Firmware: firmware\esp32s3\ und firmware\esp32\ neben der App.</summary>
    public static string BundleFolder => Path.Combine(AppContext.BaseDirectory, "firmware");

    public static string ChipFolder(EspChip c) => c == EspChip.Esp32S3 ? "esp32s3" : "esp32";

    /// <summary>Mitgelieferte Firmware für den Chip, oder null.</summary>
    public static (FirmwareImage Image, byte[]? Partitions)? Bundled(EspChip chip)
    {
        string dir = Path.Combine(BundleFolder, ChipFolder(chip));
        string app = Path.Combine(dir, "firmware.bin"), parts = Path.Combine(dir, "partitions.bin");
        if (!File.Exists(app)) return null;
        try { return (FirmwareImage.Parse(File.ReadAllBytes(app)), File.Exists(parts) ? File.ReadAllBytes(parts) : null); }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>Version der mitgelieferten Firmware (beide Chips gleich gebaut), oder null.</summary>
    public static string? BundledVersion() => (Bundled(EspChip.Esp32S3) ?? Bundled(EspChip.Esp32))?.Image.Version;

    /// <summary>Ist die Version im Gerät älter als die mitgelieferte?</summary>
    public static bool IsOlder(string? device, string? bundled)
    {
        static Version? V(string? s) => Updates.AppUpdate.ParseVersion(s);
        return V(device) is { } d && V(bundled) is { } b && d < b;
    }

    /// <summary>
    /// Am COM-Port flashen. <paramref name="pick"/> wählt nach erkanntem Chip das Abbild (und die erwartete
    /// Partitionstabelle, null = nicht prüfen). Gibt eine Meldung für die Statuszeile zurück.
    /// </summary>
    public static string Run(string portName, Func<EspChip, (FirmwareImage Image, byte[]? Partitions)?> pick,
        IProgress<string>? progress, CancellationToken ct, IProgress<double>? fraction = null)
    {
        progress?.Report(Tr("Starte den ESP32 in den Bootloader …"));
        var (port, esp) = OpenAndConnect(portName, ct);
        using var _ = port;
        try
        {
            var chip = esp.Chip!.Value;
            var sel = pick(chip) ?? throw new EspLoaderException(TrF($"Keine Firmware für {FirmwareImage.ChipName(chip)} vorhanden"));
            if (sel.Image.Chip != chip)
                throw new EspLoaderException(TrF($"Firmware ist für {FirmwareImage.ChipName(sel.Image.Chip)}, angeschlossen ist ein {FirmwareImage.ChipName(chip)}: nichts geschrieben"));
            esp.PrepareFlash();
            if (sel.Partitions is { } parts)
            {
                // nur wenn die Partitionstabelle im Gerät gleich ist, passt die App an 0x10000
                string want = Convert.ToHexStringLower(MD5.HashData(parts));
                if (esp.FlashMd5(FirmwareImage.PartitionOffset, parts.Length) != want)
                    throw new EspLoaderException(Tr("Die Partitionstabelle im Gerät passt nicht zu dieser Firmware: nichts geschrieben. Bitte einmal mit PlatformIO flashen (siehe README)."));
            }
            esp.TryChangeBaud(921600);
            // Text einmal, den Fortschritt zeigt der Balken (die Statuszeile flackert nicht bei jedem Prozent)
            progress?.Report(TrF($"Schreibe Firmware {sel.Image.Version} …"));
            esp.WriteFlash(FirmwareImage.AppOffset, sel.Image.Data, fraction, ct);
            progress?.Report(Tr("Geprüft, starte den ESP32 neu …"));
            esp.Restart();
            return TrF($"Firmware {sel.Image.Version} auf {FirmwareImage.ChipName(chip)} geschrieben und geprüft (MD5); der ESP32 startet neu");
        }
        catch
        {
            try { esp.Restart(); } catch (Exception e) when (e is IOException or InvalidOperationException or EspLoaderException) { }
            throw;
        }
    }

    /// <summary>
    /// Port öffnen und in den Bootloader starten. Die native USB-Buchse des ESP32-S3 meldet sich beim Reset neu an:
    /// dann wird der Port ungültig, also neu öffnen und mit der passenden Folge (oder ohne Reset) weiter versuchen.
    /// </summary>
    private static (SerialPort, EspRomLoader) OpenAndConnect(string portName, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var kind in new[] { ResetKind.Auto, ResetKind.None, ResetKind.UsbJtag, ResetKind.None })
        {
            ct.ThrowIfCancellationRequested();
            SerialPort? port = null;
            try
            {
                port = Open(portName, ct);
                var esp = new EspRomLoader(port.BaseStream, new PortLines(port));
                esp.Connect(ct, kind);
                return (port, esp);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or EspLoaderException)
            {
                last = e;
                try { port?.Dispose(); } catch (IOException) { }
                Thread.Sleep(1000); // USB meldet sich neu an
            }
        }
        throw last is EspLoaderException ? last : new EspLoaderException(Tr("Der ESP32 startet nicht in den Bootloader (keine Antwort auf SYNC). Ist der COM-Port die Buchse „COM“? Sonst BOOT gedrückt halten und RST drücken."));
    }

    private static SerialPort Open(string portName, CancellationToken ct)
    {
        // nach dem Neuanmelden kann der Port kurz fehlen
        var end = DateTime.UtcNow.AddSeconds(5);
        while (!SerialPort.GetPortNames().Contains(portName, StringComparer.OrdinalIgnoreCase) && DateTime.UtcNow < end)
        {
            ct.ThrowIfCancellationRequested();
            Thread.Sleep(200);
        }
        var port = new SerialPort(portName, 115200, Parity.None, 8, StopBits.One)
        {
            ReadTimeout = 20, WriteTimeout = 3000, DtrEnable = false, RtsEnable = false,
        };
        port.Open();
        return port;
    }

    private sealed class PortLines(SerialPort p) : ISerialLines
    {
        public void SetLines(bool dtr, bool rts) { p.DtrEnable = dtr; p.RtsEnable = rts; }
        public void SetBaud(int baud) => p.BaudRate = baud;
    }
}
