# Stand der PC-Oberfläche

[English](en/status.md) · **Deutsch**

Stand: Version 0.1.1.

## Fertig
- Projektmappe `pc/Esp32LogicAnalyzer.slnx`: Kern (`LogicAnalyzer.Core`), App (`Esp32LogicAnalyzer`, WPF), Tests (xUnit, 77 grün)
- Geräte: Demo, SUMP über COM, Websocket über WLAN
- Ansicht mit Lineal, Zoom, Verschieben, Cursor, Trigger-Markierung, Dekoderzeilen
- Dekoder UART, I²C, SPI; Kanäle werden beim Hinzufügen nach Namen vorgeschlagen
- Speichern/Laden `.lacap`, VCD-Export
- Startoptionen für Vorführung und Bilder: `--demo`, `--view von bis`, `--cursor a b`, `--snapshot bild.png` (Sekunden), `--run --wait s` (Bild aus dem Lauf nach s Sekunden), `--select a b`, `--trigger-text`/`--trigger-hex`, `--export-vcd datei.vcd`
- README-Bilder aus `--demo` und einer echten Aufnahme erzeugt (`docs/images/`)
- Gerät am COM-Port selbst finden (SUMP-Kennung „1ALS“, ab Firmware 0.2 mit Name, Seriennummer und Version) und im WLAN suchen
- WLAN des ESP32-S3 über USB einrichten; über USB schaltet er sein WLAN ab; gedimmte Status-LED mit Farbe je Betriebsart
- Bedienung wie am Oszilloskop: Betriebsart Auto/Normal/Einzel, Trigger-Position (Vorlauf 0–90 %), Trigger-Linie, Autoscale, Zoomen/Verschieben im Lauf ohne Anhalten, Zeitbasis mit Zeit/Feld (10 Felder, 1-2-5), Aufnahme alle 5 s, Punkt auf der Kennlinie bei gleichem Signal, Lauf-Anzeige
- Trigger auf eine Zeichenfolge (Text oder Hex); am normalen ESP32 löst die Firmware selbst aus. Zeichen lassen sich aus dem UART-Paket übernehmen
- Herauszoomen über die Aufnahme hinaus verlängert sie; verlorene Bytes werden nach 1 s bemerkt und die Aufnahme wiederholt
- Vorlauf in der Firmware (normaler ESP32): DMA im Kreis, Flanke in den Daten suchen, Fenster ausschneiden; am Board bei 0/10/50/90 % geprüft
- Automatische Erkennung UART (Kanal, Baudrate), I²C (SCL/SDA), SPI (CLK/MOSI/MISO/CS, Modus); einzelne Pins festlegbar; Suchlauf für Leitungen mit langen Sendepausen setzt den Trigger selbst
- Helle Oberfläche: Kanal-Fähnchen, getönte Spuren mit Fläche unter High, Kopfzeile je Dekoder, zweizeilige Werkzeugleiste
- Firmware-Profil `esp32-4mb` für den normalen ESP32 mit eingebauten Testsignalen (GPIO23 UART, GPIO22 Takt), abschaltbar mit `CONFIG_LA_TESTSIGNAL=n`
- Release 0.1.1 mit Installer für Windows
- ESP32-S3: Tief-Modus (Stufe 2 des Speicherkonzepts) mit 2-MB-PSRAM-Ring, bis 2 Mio. Samples mit Vorlauf, am Board geprüft
- ESP32-S3: Auslesen auf Abruf (Schritt 3): Aufnahme bleibt im Gerät, PC zeigt sofort die Übersicht und lädt die Daten in Stücken mit CRC-32; Speicher bis 2 M, Zeit/Feld bis 2 s; am Board geprüft
- ESP32-S3: Testsignale I²C/SPI/PWM/UART auf freien Pins im Entwicklermodus (im Gerät gespeichert, `dev 0|1`)

## Offen
1. ~~Vergleich mit dem Vorbild~~: erledigt (`docs/nachweise.md`). Gleiche Dekoderergebnisse; offene Unterschiede als F-ANS-007 und F-DEK-007 (später) eingetragen.
2. **Test am Board:** normaler ESP32 über USB erledigt (COM-Suche, Aufnahme, UART-Erkennung, Dauerlauf, Standbild). ESP32-S3 (Firmware 0.2.0) über USB und WLAN erste Tests erledigt (Kennung, Suche, Aufnahme über WLAN). Offen: Betrieb an der Powerbank, WLAN-Dialog von Hand.
   Bekannt: Bei einer getriggerten Aufnahme waren die ersten Zeichen einmal verstümmelt; noch nicht untersucht.
3. ~~Installer~~: erledigt (`tools/build_installer.ps1`, `packaging/`). Still installiert, gestartet und deinstalliert getestet; Dateizuordnung und Startmenü werden sauber entfernt. Die Assistentenseiten noch einmal von Hand durchklicken.
4. Bedienung im Fenster per Maus (Zoom am Mausrad, Dekoder-Dialog, Zeichen markieren, Rechtsklick-Menü) einmal von Hand durchgehen; bisher geprüft: Start im Demo-Gerät, Zoom/Cursor über Startoptionen.
5. Später: weitere Dekoder, Bit- und Übertragungszeilen (F-DEK-007), Quad-SPI, Cursorzeiten im Lineal (F-ANS-007), CSV-Export, `.sr`-Import.

## Nächster Schritt
ESP32-S3 flashen und testen. Hinweis: PulseView unter Windows braucht die Visual-C++-2010-Laufzeit x64 (`MSVCR100.dll`).
