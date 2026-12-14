# Esp32_LogicAnalyzer

Logic Analyzer auf einem ESP32-S3 mit der offenen Firmware [ok-home/logic_analyzer](https://github.com/ok-home/logic_analyzer).

## Ziel
- **Board:** diymore ESP32-S3-DevKitC-1 N16R8 (zwei USB-C-Buchsen, IPEX-Antennenanschluss)
- **WLAN:** Aufnehmen und Ansehen in der Weboberfläche im Browser
- **USB:** direkt in Sigrok PulseView (Treiber „Openbench Logic Sniffer & SUMP“) mit allen Protokolldekodern
- **Leistung ESP32-S3:** 8 Kanäle bis 80 MHz (140.000 Messpunkte), mit PSRAM 8 Mio. Messpunkte bis 10 MHz
- **5-V-Signale:** Eingangsstufe mit 74LVC245 an 3,3 V. Die GPIOs des ESP32-S3 vertragen nur 3,3 V.

## Inhalt
- `logic_analyzer/`: Quellcode von [ok-home/logic_analyzer](https://github.com/ok-home/logic_analyzer) (MIT-Lizenz, siehe `logic_analyzer/LICENSE`), als Git-Subtree übernommen, Stand `bfb15c2` vom 20.11.2026. Es ist eine ESP-IDF-Komponente mit Beispielprojekt in `logic_analyzer/logic_analyzer_example`.

Auf neueren Stand bringen:
```
git remote add upstream-okhome https://github.com/ok-home/logic_analyzer.git
git subtree pull --prefix=logic_analyzer upstream-okhome master --squash
```

## Firmware bauen (Windows, PowerShell)
Das Bauprojekt liegt in `firmware/` (PlatformIO, ESP-IDF 5.4.1, Board diymore ESP32-S3-DevKitC-1 N16R8).

```powershell
cd firmware
$env:PYTHONIOENCODING = 'utf-8'
pio run
```

- WLAN: `sdkconfig.secrets.example` nach `sdkconfig.secrets` kopieren und ausfüllen. Diese Datei und die erzeugte `sdkconfig.*` ignoriert Git.
- Flashen über die Buchse „COM“: `pio run -t upload --upload-port COMx`
- Nicht aus Git Bash bauen.

## Belegung
| Kanal | 0 | 1 | 2 | 3 | 4 | 5 | 6 | 7 |
|---|---|---|---|---|---|---|---|---|
| GPIO | 4 | 5 | 6 | 7 | 15 | 16 | 17 | 18 |

- GPIO40 bleibt frei (interner Abtasttakt PCLK).
- Buchse „COM“ (UART0, GPIO43/44, 921600 Baud): PulseView über SUMP
- Buchse „USB“ (USB-Serial-JTAG): Meldungen des ESP32
- Eingänge nur 3,3 V. Für 5-V-Signale einen 74LVC245 an 3,3 V vorschalten.

## Stand
Die Firmware baut fehlerfrei (Flash 865 KB, RAM 11 %). Auf dem Board ist sie noch nicht getestet.
Die PC-Oberfläche läuft mit dem Demo-Gerät; COM und WLAN sind gegen ein nachgebildetes Gerät getestet, am echten Board noch nicht.

## PC-Oberfläche „Esp32 LogicAnalyzer“ (Windows)
Eigene Windows-App in `pc/` (C#, WPF, .NET 10), nachgebaut nach dem Vorbild der bekannten
Open-Source-Oberflächen für Logic Analyzer. Kein fremder Code, eigene Gestaltung.

![Übersicht mit Demo-Aufnahme und drei Dekodern](docs/images/uebersicht.png)
*Demo-Aufnahme: UART, I²C, SPI und ein Takt, darunter die Dekoderzeilen.*

![I²C vergrößert](docs/images/i2c.png)
*Vergrößert: I²C-Schreibzugriff auf Adresse 0x3C mit ACKs.*

![Messcursor](docs/images/uart-cursor.png)
*Zwei Cursor messen eine UART-Bitfolge: Δt und Frequenz stehen unten rechts.*

- **Geräte:** Demo-Gerät ohne Hardware, ESP32 über COM (SUMP, 921600 Baud, Buchse „COM“) oder über WLAN (Websocket `ws://<IP>/la/ws`)
- **Aufnahme:** Sampleanzahl, Abtastrate (nur Werte, die das Gerät kann), Trigger auf einen Kanal mit steigender oder fallender Flanke
- **Ansicht:** Zoom mit Mausrad an der Mausposition, Ziehen zum Verschieben, Shift+Mausrad, Knöpfe ＋/－/Alles, zwei Cursor mit Δt und 1/Δt
- **Dekoder:** UART (Baudrate, Datenbits, Parität, Stoppbits, Ruhepegel), I²C (Start, Stopp, Adresse, ACK/NACK), SPI (Modus 0–3, MSB/LSB, Wortbreite, CS)
- **Kanäle:** Doppelklick auf den Namen zum Umbenennen, Rechtsklick für Ausblenden und Trigger
- **Dateien:** eigenes Format `.lacap` mit Kanalnamen und Dekodern, Export als VCD
- **Tasten:** Leertaste Start/Stopp, Strg+O/S/E, +/−, Pos1 = alles, C = Cursor

Bauen und testen (PowerShell, .NET-10-SDK):
```powershell
cd pc
dotnet test tests\LogicAnalyzer.Tests
dotnet run --project src\Esp32LogicAnalyzer -- --demo
```

Installer bauen (Inno Setup 6, .NET-10-SDK):
```powershell
powershell -ExecutionPolicy Bypass -File tools\build_installer.ps1
```
Ergebnis: `artifacts\installer\Esp32LogicAnalyzer-Setup-<Version>.exe`, eigenständig (ohne .NET-Laufzeit), Installation ohne Administratorrechte nach `%LOCALAPPDATA%\Programs\Esp32LogicAnalyzer`. Optionen: Desktop-Symbol, `.lacap`-Dateien zuordnen. Im Startmenü gibt es zusätzlich einen Eintrag „(Demo)“. Symbol und Assistenten-Bilder erzeugt `packaging/make_graphics.py` (`uv run --no-project --with pillow python packaging/make_graphics.py`).

Anforderungen, offene Fragen und Stand: `docs/anforderungen.md`, `docs/offene-fragen.md`, `docs/stand.md`.

## Branch-Namen
Neue Branches nur zweistufig als `xxx/yyy`: `xxx` = Präfix (`feat`, `fix`, `docs`, `chore`, `refactor`, `test`, `ci` oder der Windows-Benutzer wie `hp840g6`), `yyy` = funktionaler Name, z. B. `feat/logic-analyzer`. Flache Namen wie `fix-xyz` und tiefere wie `feat/a/b` werden beim Push abgelehnt.
- **Regeln:** `.githooks/branch-rules.json`
- **Einrichten:** einmal je Klon `tools\git_hooks_einrichten.bat` ausführen (oder `git config core.hooksPath .githooks`).
- Einzelnen Namen prüfen: `py .githooks/branch_check.py --name feat/beispiel`
- Die Prüfung läuft nur lokal über den pre-push-Hook; `.github/rulesets/branch-names.json` liegt nur zur Referenz im Repo.
