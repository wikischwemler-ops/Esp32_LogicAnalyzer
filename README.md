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

## Branch-Namen
Neue Branches nur zweistufig als `xxx/yyy`: `xxx` = Präfix (`feat`, `fix`, `docs`, `chore`, `refactor`, `test`, `ci` oder der Windows-Benutzer wie `hp840g6`), `yyy` = funktionaler Name, z. B. `feat/logic-analyzer`. Flache Namen wie `fix-xyz` und tiefere wie `feat/a/b` werden beim Push abgelehnt.
- **Regeln:** `.githooks/branch-rules.json`
- **Einrichten:** einmal je Klon `tools\git_hooks_einrichten.bat` ausführen (oder `git config core.hooksPath .githooks`).
- Einzelnen Namen prüfen: `py .githooks/branch_check.py --name feat/beispiel`
- Die Prüfung läuft nur lokal über den pre-push-Hook; `.github/rulesets/branch-names.json` liegt nur zur Referenz im Repo.
