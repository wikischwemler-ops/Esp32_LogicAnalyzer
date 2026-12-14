# Stand der PC-Oberfläche

Stand 14.12.2026, Branch `feat/pc-app`.

## Fertig
- Projektmappe `pc/Esp32LogicAnalyzer.slnx`: Kern (`LogicAnalyzer.Core`), App (`Esp32LogicAnalyzer`, WPF), Tests (xUnit, 19 grün)
- Geräte: Demo, SUMP über COM, Websocket über WLAN
- Ansicht mit Lineal, Zoom, Verschieben, Cursor, Trigger-Markierung, Dekoderzeilen
- Dekoder UART, I²C, SPI; Kanäle werden beim Hinzufügen nach Namen vorgeschlagen
- Speichern/Laden `.lacap`, VCD-Export
- Startoptionen für Vorführung und Bilder: `--demo`, `--view von bis`, `--cursor a b`, `--snapshot bild.png` (Sekunden), `--export-vcd datei.vcd`
- README-Bilder aus `--demo` erzeugt (`docs/images/`)

## Offen
1. ~~Vergleich mit dem Vorbild~~: erledigt am 14.12.2026 (`docs/nachweise.md`). Gleiche Dekoderergebnisse; offene Unterschiede als F-ANS-007 und F-DEK-007 (später) eingetragen.
2. **Test am Board:** SUMP über COM und WLAN mit dem diymore ESP32-S3 (siehe `docs/offene-fragen.md`).
3. ~~Installer~~: erledigt (`tools/build_installer.ps1`, `packaging/`). Still installiert, gestartet und deinstalliert getestet (14.12.2026); Dateizuordnung und Startmenü werden sauber entfernt. Die Assistentenseiten noch einmal von Hand durchklicken.
4. Bedienung im Fenster per Maus (Zoom am Mausrad, Dekoder-Dialog) einmal von Hand durchgehen; bisher geprüft: Start im Demo-Gerät, Zoom/Cursor über Startoptionen.
5. Später: weitere Dekoder, Bit- und Übertragungszeilen (F-DEK-007), Cursorzeiten im Lineal (F-ANS-007), CSV-Export, `.sr`-Import.

## Nächster Schritt
Test am Board, sobald es da ist. Hinweis: PulseView unter Windows braucht die Visual-C++-2010-Laufzeit x64 (`MSVCR100.dll`).
