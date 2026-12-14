# Stand der PC-Oberfläche

Stand 14.12.2026, Branch `feat/pc-app`.

## Fertig
- Projektmappe `pc/Esp32LogicAnalyzer.slnx`: Kern (`LogicAnalyzer.Core`), App (`Esp32LogicAnalyzer`, WPF), Tests (xUnit, 17 grün)
- Geräte: Demo, SUMP über COM, Websocket über WLAN
- Ansicht mit Lineal, Zoom, Verschieben, Cursor, Trigger-Markierung, Dekoderzeilen
- Dekoder UART, I²C, SPI
- Speichern/Laden `.lacap`, VCD-Export
- Startoptionen für Vorführung und Bilder: `--demo`, `--view von bis`, `--cursor a b`, `--snapshot bild.png` (Sekunden)
- README-Bilder aus `--demo` erzeugt (`docs/images/`)

## Offen
1. **Vergleich mit dem Vorbild:** PulseView installieren (offizielle Windows-Version), gleiche VCD-Datei in beiden öffnen, Zustände vergleichen, Anforderungen von „D“ auf „O“ setzen.
2. **Test am Board:** SUMP über COM und WLAN mit dem diymore ESP32-S3 (siehe `docs/offene-fragen.md`).
3. ~~Installer~~: erledigt (`tools/build_installer.ps1`, `packaging/`). Still installiert, gestartet und deinstalliert getestet (14.12.2026); Dateizuordnung und Startmenü werden sauber entfernt. Die Assistentenseiten noch einmal von Hand durchklicken.
4. Bedienung im Fenster per Maus (Zoom am Mausrad, Dekoder-Dialog) einmal von Hand durchgehen; bisher geprüft: Start im Demo-Gerät, Zoom/Cursor über Startoptionen.
5. Später: weitere Dekoder, CSV-Export, `.sr`-Import.

## Nächster Schritt
Vergleich mit dem Vorbild, sobald es startet. PulseView 0.5.0 (Nightly) unter `C:\tools\PulseView` startet nicht, weil `MSVCR100.dll` fehlt (Visual C++ 2010 SP1 Redistributable x64 installieren).
