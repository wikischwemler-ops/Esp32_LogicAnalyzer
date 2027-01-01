# Stand der PC-Oberfläche

[English](en/status.md) · **Deutsch**

Stand: PC-Programm 0.5.0 (letztes Release), Firmware 0.5.0.

## Fertig
- Projektmappe `pc/Esp32LogicAnalyzer.slnx`: Kern (`LogicAnalyzer.Core`), App (`Esp32LogicAnalyzer`, WPF), Tests (xUnit, 128 grün)
- Geräte: Demo, SUMP über COM, Websocket über WLAN; über WLAN auch lange Aufnahmen im Tief-Modus bis etwa 5 Mio. Samples (8 Kanäle, bis 32 MHz): die Firmware meldet ihn mit `dep00` und vergrößert den Ring auf `drg00`; am S3 8 von 8 Aufnahmen von 0,2 bis 5 Mio. Samples vollständig, 1,3–1,4 MB/s (5 Mio. in 3,5–3,9 s) mit 64-KB-Stücken statt 2 KB
- Ansicht mit Lineal, Zoom, Verschieben, Cursor (Zeiten auch im Lineal), Trigger-Markierung, Dekoderzeilen
- Dekoder UART, I²C, SPI, 1-Wire, WS2812; Kanäle werden beim Hinzufügen nach Namen vorgeschlagen; auf Wunsch Bit- und Übertragungszeilen (Option „Zeilen“, F-DEK-007)
- Speichern/Laden `.lacap`, `.sr` von sigrok/PulseView öffnen und speichern, VCD- und CSV-Export (Signale oder dekodierte Daten), HTML-Export: JSON-Daten und eine Seite für den Browser mit Kanalwahl, Scrollen, Zoom, Cursorn und Pulsmessung (Startoption `--export-html datei.html`)
- Startoptionen für Vorführung und Bilder: `--demo`, `--view von bis`, `--cursor a b`, `--snapshot bild.png` (Sekunden), `--run --wait s` (Bild aus dem Lauf nach s Sekunden), `--select a b`, `--trigger-text`/`--trigger-hex`, `--export-vcd datei.vcd`, `--export-csv datei.csv` (Signale), `--export-decoded datei.csv` (dekodierte Daten), `--rows alle` (Dekoderzeilen), `--show 1,2` (nur diese Kanäle)
- README-Bilder aus `--demo` und einer echten Aufnahme erzeugt (`docs/images/`)
- Gerät am COM-Port selbst finden (SUMP-Kennung „1ALS“, ab Firmware 0.2 mit Name, Seriennummer und Version) und im WLAN suchen
- WLAN des ESP32-S3 über USB einrichten; über USB schaltet er sein WLAN ab; gedimmte Status-LED mit Farbe je Betriebsart
- Bedienung wie am Oszilloskop: Betriebsart Auto/Normal/Einzel, Trigger-Position (Vorlauf 0–90 %), Trigger-Linie, Autoscale, Zoomen/Verschieben im Lauf ohne Anhalten, Zeitbasis mit Zeit/Feld (10 Felder, 1-2-5), Aufnahme alle 5 s, Punkt auf der Kennlinie bei gleichem Signal, Lauf-Anzeige
- Trigger auf eine Zeichenfolge (Text oder Hex); am normalen ESP32 löst die Firmware selbst aus. Zeichen lassen sich aus dem UART-Paket übernehmen
- Herauszoomen über die Aufnahme hinaus verlängert sie; verlorene Bytes werden nach 1 s bemerkt und die Aufnahme wiederholt
- Vorlauf in der Firmware (normaler ESP32): DMA im Kreis, Flanke in den Daten suchen, Fenster ausschneiden; am Board bei 0/10/50/90 % geprüft
- Automatische Erkennung UART (Kanal, Baudrate), I²C (SCL/SDA), SPI (CLK/MOSI/MISO/CS, Modus); einzelne Pins festlegbar; Suchlauf für Leitungen mit langen Sendepausen setzt den Trigger selbst
- Helle oder dunkle Oberfläche (Standard Hell, dazu Dunkel und System; Strg+Umschalt+L; sechs Farbthemen im Menü Einstellungen; Startoptionen `--theme light|dark|system`, `--colors graphit`): Kanal-Fähnchen, getönte Spuren mit Fläche unter High, Kopfzeile je Dekoder, zweizeilige Werkzeugleiste
- Firmware-Profil `esp32-4mb` für den normalen ESP32 mit eingebauten Testsignalen (GPIO23 UART, GPIO22 Takt), abschaltbar mit `CONFIG_LA_TESTSIGNAL=n`
- Release 0.5.0 mit Installer für Windows, der die Firmware 0.5.0 für ESP32-S3 und ESP32 mitbringt (davor 0.4.1, 0.4.0, 0.3.0, 0.2.0 und 0.1.1)
- App-Updater: beim Start fragt die App GitHub nach einem neueren Release, meldet es in der Statuszeile und lädt und prüft (SHA-256) das Setup auf Klick, über „Update ▾“ oder Strg+U
- Firmware-Update aus der App über den ROM-Bootloader, an der Buchse „COM“ und an der nativen USB-Buchse des S3: nur die App an 0x10000, Prüfung per MD5, danach fragt die App den neu gestarteten ESP32 nach seiner Version; Fortschrittsbalken in der Statuszeile. Die Firmware im Installer wird ohne WLAN-Zugangsdaten gebaut (`tools/build_firmware.ps1`)
- Menüs „Einstellungen ▾“ (WLAN einrichten, Entwicklermodus) und „Update ▾“; den COM-Port findet die App auch, wenn als Gerät das WLAN gewählt ist
- ESP32-S3: Tief-Modus (Stufe 2 des Speicherkonzepts) mit 2-MB-PSRAM-Ring, bis 2 Mio. Samples mit Vorlauf, am Board geprüft
- ESP32-S3: Auslesen auf Abruf (Schritt 3): Aufnahme bleibt im Gerät, PC zeigt sofort die Übersicht und lädt die Daten in Stücken mit CRC-32; Speicher bis 2 M, Zeit/Feld bis 2 s; am Board geprüft
- ESP32-S3: schnelleres Auslesen (Schritt 4): Lauflänge je Stück, nur wenn kleiner, und 2 Mbaud mit Handschlag während des Auslesens; 2 Mio. Samples in 0,6–2,6 s statt 24 s; am Board geprüft
- ESP32-S3: sichtbarer Ausschnitt zuerst: beim Zoomen während des Ladens kommt der gezeigte Teil fein in 0,03–0,07 s, der Rest danach
- ESP32-S3: Entwicklermodus in der App umschalten: „Einstellungen ▾“, Strg+Umschalt+D oder fünfmal auf die Gerätezeile; die App fragt vorher das Gerät, ein Abzeichen in der Statuszeile zeigt „Entwicklermodus an“ (bernsteinfarben) oder „aus“ (grau)
- Verstümmelte erste Zeichen nach getriggerter Aufnahme: in 78 Aufnahmen am S3 (fallende/steigende Flanke, Vorlauf 0–50 %, 1–10 MHz, Tief-Modus 2 M, Text-Trigger) nicht mehr aufgetreten, jedes Zeichen richtig
- ESP32-S3: Tief-Modus bis 5 Mio. Samples: die App vergrößert den PSRAM-Ring bei Bedarf auf bis zu 5 MB
- ESP32-S3: Testsignale I²C/SPI/PWM/UART auf freien Pins im Entwicklermodus (im Gerät gespeichert, `dev 0|1`)
- Hold-off wie am Oszilloskop (Feld „Hold-off“ neben der Trigger-Position, Befehl `hoff`): die erste Flanke nach dem Scharfschalten startet die Sperrzeit, ausgelöst wird auf die erste Flanke danach. Am S3 mit dem UART-Paket (2,7 ms, alle 500 ms) bei 50 und 200 ms Hold-off 24 von 24 Aufnahmen am Paketanfang; ohne Hold-off meist mitten im Paket. Dabei behoben: der schnelle Ring war bei 50 % Vorlauf um einen Block zu knapp
- Startoptionen `--trigger <kanal> rise|fall`, `--holdoff <s>` und `--mode auto|normal|single`; Auto mit 0,2 und 0,5 s und Normal mit 50 ms Hold-off am S3 geprüft, jedes Bild am Paketanfang. Kann das Gerät keinen Hold-off (WLAN, ältere Firmware), ist das Feld gesperrt
- Lange WLAN-Aufnahme mit gestecktem Prüfsignal gegen USB verglichen (S3, Testsignale SPI und PWM 1 kHz, 5 Mio. Samples bei 1, 10 und 20 MHz): über WLAN wie über USB jede PWM-Periode genau 1000 µs bis zum Ende der Aufnahme und jedes SPI-Paket mit fortlaufendem Zähler, keine Lücke; 5 Mio. Samples über WLAN bei 10 und 20 MHz in 5–6 s, bei 1 MHz in 11–16 s (die Aufnahme selbst dauert dort 5 s), über USB in 1,3–1,7 s
- Von Hand am S3 über USB geprüft: Mausrad-Zoom, Verschieben, Cursor, Triggerlinie ziehen, Kanal umbenennen, Rechtsklick-Menüs von Kanal und Dekoder, Dekoder-Dialog, Zeichen markieren, kopieren und als Trigger übernehmen, alle Seiten des Installers
- Erste USB-Verbindung nach dem Einstecken: das Öffnen des COM-Ports startet das Board neu; die App fragt die Kennung jetzt bis zu 4 s lang wiederholt ab, statt einmal 2 s zu warten (vorher „Keine Antwort“ oder „Unbekannte Antwort auf Kennung“)

## Offen
Reihenfolge: erst Oberfläche und USB, danach WLAN.

**Oberfläche und USB**
1. Normaler ESP32: Firmware mit den neuen Befehlen baut, ist am Gerät aber nicht erneut getestet.

**Danach WLAN**
2. Betrieb an der Powerbank, WLAN-Dialog von Hand.

**Hardware**
3. Gehäuse: Sitzhöhe des ESP32-S3-Boards in den Buchsen messen (erwartet 8,4 mm), dann drucken.
4. Trägerplatine fertigen.

**Später**
5. Weitere Dekoder (CAN), Quad-SPI; 1-Wire und WS2812 an echter Hardware prüfen.

Erledigt und darum hier gestrichen: Vergleich mit dem Vorbild (`docs/nachweise.md`), Installer (`tools/build_installer.ps1`), erste Tests des ESP32-S3 über USB und WLAN, Handprüfung der Bedienung und des Installers.

## Nächster Schritt
Punkt 1 der Liste: normalen ESP32 anschließen. Hinweis: PulseView unter Windows braucht die Visual-C++-2010-Laufzeit x64 (`MSVCR100.dll`).
