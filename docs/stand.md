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
3. **Installer:** Inno Setup (`WizardStyle=modern`, ohne Adminrechte), eigenes Symbol und Assistenten-Grafiken unter `packaging/`, Dateizuordnung `.lacap`.
4. Bedienung im Fenster per Maus (Zoom am Mausrad, Dekoder-Dialog) einmal von Hand durchgehen; bisher geprüft: Start im Demo-Gerät, Zoom/Cursor über Startoptionen.
5. Später: weitere Dekoder, CSV-Export, `.sr`-Import.

## Nächster Schritt
Installer bauen, dann Vergleich mit dem Vorbild, sobald es installiert ist.
