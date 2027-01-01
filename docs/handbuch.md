# Esp32_LogicAnalyzer

Ausführliche Anleitung. Kurzfassung: [README.de.md](../README.de.md)

[English](../README.md) · **Deutsch**

Macht aus einem ESP32 einen Logic Analyzer: Eine Windows-App nimmt 8 digitale Signale auf, zeigt sie als Kurven und dekodiert UART, I²C und SPI. Es genügt ein normaler ESP32 über USB. Die Firmware beruht auf dem offenen Projekt [ok-home/logic_analyzer](https://github.com/ok-home/logic_analyzer).

## Herunterladen und loslegen
1. Den Installer `Esp32LogicAnalyzer-Setup-<Version>.exe` aus dem [neuesten Release](https://github.com/wikischwemler-ops/Esp32_LogicAnalyzer/releases/latest) laden (Windows x64, ohne Administratorrechte, .NET muss nicht installiert sein). Der Installer ist nicht signiert, deshalb kann Windows SmartScreen warnen.
2. Ohne Hardware: als Gerät „Demo“ wählen und **▶ Start** drücken.
3. Für echte Signale die Firmware auf einen ESP32 flashen (siehe [Firmware bauen](#firmware-bauen-windows-powershell)), über USB anschließen und **▶ Start** drücken. Die App findet das Board selbst. Spätere Firmware-Updates bringt der Installer mit, die App spielt sie auf (**Update ▾**).

## Ziel mit dem ESP32-S3
- **Board:** diymore ESP32-S3-DevKitC-1 N16R8 (zwei USB-C-Buchsen, IPEX-Antennenanschluss)
- **WLAN:** Aufnehmen und Ansehen in der Weboberfläche im Browser
- **WLAN, USB und Status-LED (ESP32-S3, Firmware 0.2):**
  - Über USB (Buchse „COM“) meldet die App dem ESP32, dass sie ihn nutzt; er schaltet dann sein WLAN ab. An einer Powerbank bleibt er im WLAN.
  - WLAN über USB einrichten: ESP32 an seiner Buchse „COM“ anstecken, **Einstellungen ▾ → WLAN des ESP32 einrichten …** wählen (den COM-Port sucht die App selbst, auch wenn als Gerät das WLAN gewählt ist), Netz suchen und wählen, Passwort eingeben, **Speichern**. Der ESP32 merkt es sich, startet neu und verbindet sich ab dann selbst. **Vergessen** löscht es wieder.
  - Ohne Heimnetz öffnet er sein eigenes WLAN `ESP32-LA-xxxx` (Passwort `analyzer`, Adresse 192.168.4.1); `xxxx` sind die letzten Stellen seiner MAC-Adresse.
  - Über USB meldet jeder ESP32 Name, Seriennummer (MAC-Adresse) und Firmware-Version und unterscheidet sich so von anderen COM-Ports. Im WLAN findet ihn die App selbst (UDP-Port 48890), Eintrag „WLAN – ESP32-LA-xxxx (IP)“. Unten rechts stehen Name, Seriennummer und Version des verbundenen Geräts.
  - Lange Aufnahmen über WLAN: bis etwa 5 Mio. Samples (8 Kanäle, bis 32 MHz) auch über WLAN; der ESP32 schickt sie nach der Aufnahme am Stück, etwa 1,3 MB/s (5 Mio. Samples in rund 4 s).
  - Status-LED (gedimmt): blau = Heim-WLAN, türkis = eigenes WLAN, grün = USB. Kurzer Doppelblitz alle 2,4 s = bereit, langsames Blinken = verbindet, schnelles Atmen = Aufnahme läuft, weißer Blitz = fertig.
- **USB:** direkt in Sigrok PulseView (Treiber „Openbench Logic Sniffer & SUMP“) mit allen Protokolldekodern
- **Leistung ESP32-S3:** 8 Kanäle bis 80 MHz (etwa 90.000 Messpunkte), im Tief-Modus (PSRAM) bis 5 Mio. Messpunkte bis 25 MHz über USB, jeweils mit Vorlauf
- **5-V-Signale:** Eingangsstufe mit 74LVC245 an 3,3 V. Die GPIOs des ESP32-S3 vertragen nur 3,3 V.

## Inhalt
- `logic_analyzer/`: Quellcode von [ok-home/logic_analyzer](https://github.com/ok-home/logic_analyzer) (MIT-Lizenz, siehe `logic_analyzer/LICENSE`), als Git-Subtree übernommen, Stand `bfb15c2`. Es ist eine ESP-IDF-Komponente mit Beispielprojekt in `logic_analyzer/logic_analyzer_example`.
  Eigene Änderungen darin (beim `subtree pull` auf Konflikte achten): Vorlauf (Pre-Trigger) und Text-Trigger für den ESP32 in `logic_analyzer_hal/esp32/logic_analyzer_ll.c` und `logic_analyzer_hal/logic_analyzer_hal.c`, Vorlauf-Ring und Tief-Modus für den ESP32-S3 in `logic_analyzer_hal/esp32s3/logic_analyzer_ll.c`, `logic_analyzer_hal/logic_analyzer_hal.c` und `include/logic_analyzer_hal.h`, SUMP-Auswertung von `delayCount`, Kennung `0.04-text-pre` die Auslese-Befehle `cap`, `hold`, `ovw`, `raw`, `ring` und der Hold-off `hoff` in `logic_analyzer_sump/logic_analyzer_sump.c`.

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

### Normaler ESP32 (4 MB, z. B. ESP32-DevKit mit CH340)
Zum Ausprobieren ohne S3 gibt es das Profil `esp32-4mb` (16 Kanäle, bis 40 MHz, rund 69.000 Messpunkte):
```powershell
cd firmware
pio run -e esp32-4mb -t upload --upload-port COMx
```
SUMP läuft hier über die USB-Buchse (UART0, 921600 Baud). Zum Testen ohne Schaltung sendet die Firmware selbst Signale:
GPIO23 = Kanal 10 gibt alle 500 ms den Satz „Hello World, this is packet 0“ mit 115200 Baud aus, die Zahl zählt von 0 bis 9 (zum Ausprobieren des Triggers GPIO23 mit einem Draht auf GPIO4 = D0 legen), GPIO22 = Kanal 9 einen Takt mit 1 kHz.
Abschalten mit `CONFIG_LA_TESTSIGNAL=n` in `firmware/sdkconfig.defaults.esp32`; danach die erzeugte `firmware/sdkconfig.esp32-4mb` löschen, sonst bleibt die alte Einstellung.

| Kanal | 0 | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 | 11 | 12 | 13 | 14 | 15 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| GPIO | 4 | 5 | 13 | 14 | 16 | 17 | 18 | 19 | 21 | 22 | 23 | 25 | 26 | 27 | 32 | 33 |

## Belegung ESP32-S3
![Anschlüsse des ESP32-S3-Boards](images/board/pinout.png)

| Kanal | 0 | 1 | 2 | 3 | 4 | 5 | 6 | 7 |
|---|---|---|---|---|---|---|---|---|
| GPIO | 4 | 5 | 6 | 7 | 15 | 16 | 17 | 18 |

- Pinbelegung mit Testsignalen als Seite zum Drucken oder Herunterladen: [docs/pinbelegung.html](pinbelegung.html)
- GPIO40 bleibt frei (interner Abtasttakt PCLK).
- **Testsignale (Entwicklermodus):** I²C auf GPIO1 (SDA) / GPIO2 (SCL), SPI auf GPIO42 (SCLK) / GPIO41 (MOSI) / GPIO39 (CS), ein Takt mit 1 kHz auf GPIO38 und „Hello World, this is packet n“ mit 115200 Baud auf GPIO47. Zum Ansehen mit einem Draht auf einen Kanal legen. D0–D7 werden nie angesteuert. Jeder Eingang hat einen internen Pull-down (etwa 45 kΩ): Ein offener Kanal zeigt eine ruhige Low-Linie statt aufgefangenem Netzbrummen. Der Entwicklermodus ist im Gerät gespeichert. Ob er an ist, zeigt unten rechts das Abzeichen „Entwicklermodus an“ (bernsteinfarben) oder „Entwicklermodus aus“ (grau). Umschalten in der App über USB mit **Einstellungen ▾ → Entwicklermodus einschalten/ausschalten** (oder Strg+Umschalt+D, oder fünfmal auf die Gerätezeile klicken); die App fragt vorher das Gerät, das danach neu startet. Der Erweiterungsbefehl dazu ist `dev 0` / `dev 1` (siehe [Speicherkonzept](konzept-speicher.md), Abschnitt 14).
- Buchse „COM“ (UART0, GPIO43/44, 921600 Baud): PulseView über SUMP
- Buchse „USB“ (USB-Serial-JTAG): Meldungen des ESP32
- Eingänge nur 3,3 V. Für 5-V-Signale einen 74LVC245 an 3,3 V vorschalten.

## Stand
Am normalen ESP32 (Profil `esp32-4mb`) über USB getestet: Die App findet das Gerät selbst, nimmt auf, erkennt UART samt Baudrate, dekodiert den Testsatz und triggert auf Flanke, Text und Hex; der Dauerlauf läuft.
Die Firmware für den ESP32-S3 baut, ist am S3 aber noch nicht getestet. WLAN ist noch nicht am Board getestet.

## PC-Oberfläche „Esp32 LogicAnalyzer“ (Windows)
Eigene Windows-App in `pc/` (C#, WPF, .NET 10), nachgebaut nach dem Vorbild der bekannten
Open-Source-Oberflächen für Logic Analyzer. Kein fremder Code, eigene Gestaltung.

![Übersicht mit Demo-Aufnahme und drei Dekodern](images/uebersicht.png)
*Demo-Aufnahme: I²C, SPI und UART hat die App selbst gefunden – die Datenpakete stehen direkt unter ihrem Signal, Pins, Baudrate und SPI-Modus in der Statuszeile.*

![I²C vergrößert](images/i2c.png)
*Vergrößert: I²C-Schreibzugriff auf Adresse 0x3C mit ACKs.*

![Messcursor](images/uart-cursor.png)
*Zwei Cursor messen ein UART-Zeichen: 86,8 µs = 10 Bit bei 115200 Baud. Ihre Zeiten stehen auch im Lineal.*

![Ganzer Satz vom ESP32-S3](images/esp32-satz.png)
*Laufende Aufnahme vom ESP32-S3 (UART-Testsignal GPIO47 per Draht auf D0, Testtakt 1 kHz auf D7), Trigger auf die fallende Flanke mit 50 % Vorlauf und 50 ms Hold-off, so beginnt jedes Bild mit dem „H“ des Pakets: 8 Signale mit je einer punktierten Bezugslinie auf Low, die UART-Daten (115200 Baud) direkt unter D0.*

![Trigger auf eine Zeichenfolge](images/esp32-board.png)
*Dasselbe Signal mit Trigger „Text“ auf „packet 7“: Gezeigt wird nur noch dieses Paket, die Triggerlinie steht am Anfang der Zeichenfolge.*

![Zeichen im Paket markiert](images/trigger-hex.png)
*Im Paket „rld“ markiert, der Trigger steht auf denselben Zeichen als Hex.*

![Dunkle Oberfläche](images/dunkel.png)
*Dunkle Oberfläche mit I²C und den Cursorn: Die Kanalfarben sind heller, alles andere bleibt an seinem Platz.*

![HTML-Export im Browser](images/html.png)
*HTML-Export der Demo-Aufnahme im Browser: oben Kanäle ein und aus, unten wird der Puls unter der Maus gemessen.*

![Bit- und Übertragungszeilen](images/bits.png)
*Dekoderzeilen „alle“: unter den I²C- und UART-Daten jedes Bit (Start, R/W, Stopp als Marken) und die ganze Übertragung, z. B. `Addr 0x3C W: 00 AF 81` oder `"Hallo ESP32!" (12 B)`.*

- **Geräte:** Demo-Gerät ohne Hardware, ESP32 über COM (SUMP, 921600 Baud) oder über WLAN (Websocket `ws://<IP>/la/ws`). Beim Start und beim Aufklappen der Geräteliste fragt die App alle COM-Ports und das WLAN ab und wählt einen gefundenen Logic Analyzer selbst aus.
- **Sprache:** Die Oberfläche ist Englisch (Standard) oder Deutsch, umschaltbar oben rechts, auch im laufenden Betrieb. Die Bilder zeigen Englisch, dieser Text nennt die deutschen Namen: Erkennen = Detect, Dekoder = Decoders, Kanäle = Channels, Zeit/Feld = Time/div, Speicher = Memory, Einzel = Single, Stopp = Stop, Hell/Dunkel = Light/Dark.
- **Hell oder dunkel:** neben der Sprache „Hell“ (Standard), „Dunkel“ oder „System“ (wie in Windows eingestellt, auch wenn es sich ändert); Strg+Umschalt+L schaltet weiter. Unter **Einstellungen ▾ → Farbthema** gibt es siebzehn Themen, jeweils hell und dunkel: Graphit, Messgerät, Stahlblau, Windows 11, Monochrom, Petrol, Arktis, One Dark Pro, Hafen, Islands, Flow, Minze, Blau, Gold, Koralle, Pflaume, Nova. In Flow blenden Fenster und Menüs weich ein. Es ändern sich nur die Farben, nichts verschiebt sich; Titelleiste und Dialoge machen mit.
- **Jede Bildschirmgröße:** Das Fenster öffnet auf dem Hauptbildschirm (13 bis 27 Zoll) vollständig sichtbar, der Inhalt wächst und schrumpft im Verhältnis mit; nach einem Bildschirmwechsel kommt das Fenster von selbst zurück. Dialoge haben denselben Maßstab.
- **Updates:** Beim Start fragt die App GitHub nach einer neueren Version (nur beim normalen Start, nicht mit Startoptionen). Gibt es eine, steht unten rechts „Update x.y.z verfügbar“; ein Klick, **Update ▾** oder Strg+U lädt das Setup, prüft seine SHA-256-Prüfsumme und startet es. Ist noch kein Update bekannt, sucht Strg+U danach. Von selbst springt nichts auf.
- **Aufnahme wie am Oszilloskop:** **Zeit/Feld** (5 µs bis 50 ms, mit dem ESP32-S3 bis 2 s, das Bild ist 10 Felder breit, mit punktiertem Raster und je Kanal einer Bezugslinie auf Low; die höchste passende Abtastrate stellt sich selbst ein), **Speicher** (höchstens so viele Samples je Bild; mehr Speicher = höhere Rate, aber längere Übertragung; mit dem ESP32-S3 bis 5 M – das Gerät vergrößert seinen PSRAM-Ring dafür bei Bedarf von 2 auf bis zu 5 MB: so eine lange Aufnahme bleibt im Gerät, die App zeigt sofort eine Übersicht – links oben steht dann „Übersicht“ – und lädt die Details in Stücken mit Prüfsumme nach; seit Firmware 0.4 verdichtet und mit 2 Mbaud über USB, 2 M Samples meist in 1–3 s, ein Signal, das sich fast bei jedem Sample ändert, in etwa 11 s; wer beim Laden hineinzoomt, sieht den gezeigten Teil sofort fein; **■ Stopp** wirkt jederzeit), Trigger auf einen Kanal mit steigender oder fallender Flanke und **Trigger-Position** (0–90 % der Aufnahme liegen vor dem Trigger, Vorlauf). **Hold-off** wie am Oszilloskop: Nach einer Flanke löst der Trigger so lange nicht aus. Bei Paketen (UART, I²C, SPI) etwas länger als ein Paket und kürzer als der Abstand bis zum nächsten wählen, dann beginnt jedes Bild am Paketanfang. Beispiel: Das UART-Testpaket dauert 2,7 ms und kommt alle 500 ms, also passen 10–250 ms, z. B. 50 ms. Zu kurz: Der Trigger fällt mitten ins Paket, das Bild springt. Zu lang: Pakete werden ausgelassen. Betriebsart **Auto** (laufend; kommt in etwa 1 s keine Flanke, wird trotzdem aufgenommen), **Normal** (laufend, nur bei Trigger) oder **Einzel** (einmal bei Trigger). Im Lauf kommt alle 5 s eine neue Aufnahme. Sieht das Signal gleich aus wie eben, fährt auf jeder Kennlinie ein kleiner Punkt langsam von rechts nach links: Daran sieht man, dass trotzdem neu aufgenommen wird. In der zweiten Leiste stellt man ein, wie lange er einmal übers Bild braucht (50 / 100 / 200 / 300 s, Standard 100 s, bei jeder Zeitbasis gleich). Ändert sich das Signal, verschwindet er. Änderungen an Trigger, Zeit/Feld usw. wirken sofort. Mausrad und ＋/－ stellen die Zeit je Feld in 1-2-5-Stufen. Zoomen und Verschieben geht während des Laufs; der Trigger bleibt dabei an seiner Stelle, und anhalten kann nur **■ Stopp** (Übertragungsfehler werden gemeldet, der Lauf geht weiter). Unten zählt „● läuft · n“ die Aufnahmen – so sieht man auch bei gleichem Signal, dass es live ist. **Autoscale** (zweite Zeile): jede Aufnahme ganz zeigen; ist ein Kanal zu grob abgetastet (viele Pegel nur 1 Sample lang, etwa SPI mit 1 MHz bei 2 MHz), nennen Statuszeile und Dekoderzeile die nötige Rate, und Autoscale verkleinert Zeit/Feld, bis der Speicher die vierfache Rate erreicht; Zoomen schaltet es aus. Die Zeitachse zählt ab dem Trigger (rote Linie mit „T“).
- **Firmware aktualisieren:** Der Installer bringt die Firmware für den ESP32-S3 und den normalen ESP32 mit (gebaut ohne WLAN-Zugangsdaten). Hat das angeschlossene Gerät eine ältere Version, sagt es die Statuszeile. **Update ▾ → Firmware des ESP32 aktualisieren …** (Strg+Umschalt+F; den COM-Port wählt die App selbst, im Dialog änderbar) schreibt sie über USB mit dem ROM-Bootloader des ESP32, ohne weitere Werkzeuge, an der Buchse „COM“ oder an der nativen USB-Buchse des S3: geschrieben wird nur die App an 0x10000, Bootloader, Partitionstabelle und die gespeicherten Einstellungen (WLAN, Entwicklermodus) bleiben; das Ergebnis wird per MD5 geprüft, dann startet der ESP32 neu (etwa 20 s). Die App prüft vorher den Chip und ob die Partitionstabelle im Gerät passt, sonst schreibt sie nichts. „Andere Datei …“ schreibt eine eigene `firmware.bin` (z. B. aus `firmware\.pio\build\<env>\`). Wer das WLAN in `sdkconfig.secrets` eingetragen hat statt über das Menü, richtet es nach dem Update über **Einstellungen ▾ → WLAN des ESP32 einrichten …** neu ein.
- **Vorlauf in der Firmware (normaler ESP32):** Die DMA schreibt dauernd im Kreis; nach dem Trigger läuft sie nur noch so lange, bis der Rest der Aufnahme da ist. Die Firmware sucht die Flanke danach in den Daten und schneidet das Fenster so aus, dass sie genau an der gewählten Stelle liegt. Der ESP32-S3 macht es genauso, bei langen Aufnahmen über den PSRAM-Ring (Tief-Modus). Ältere Firmware ohne Vorlauf erkennt die App an der Kennung und legt den Trigger dann an den Anfang.
- **Trigger auf eine Zeichenfolge:** im Trigger-Menü statt steigend/fallend „Text“ oder „Hex“ wählen, Zeichenfolge eintippen, Eingabetaste. Text: `rld`, auch `\r`, `\n` und `\x41`, Groß und klein zählt. Hex: `72 6C 64`. Beim Umschalten wird umgerechnet, höchstens 32 Zeichen. Oder im dekodierten UART-Paket Zeichen mit der Maus markieren und rechts klicken: darauf triggern, als Text oder als Hex kopieren. Voraussetzung: Auf dem Trigger-Kanal ist ein UART erkannt (8 Datenbits, keine Parität, Ruhepegel high). Am normalen ESP32 liest ein zweiter UART-Baustein die Leitung ständig mit und löst selbst aus, beim Warten geht deshalb kein Paket verloren. Andere Firmware (auch ESP32-S3) kann das nicht; dort nimmt die App laufend auf und sucht im PC, Pakete zwischen zwei Aufnahmen werden dabei verpasst.
- **Lauf-Anzeige:** Unter der gewählten Betriebsart (Auto, Normal, Einzel) dreht sich ein Ring, solange die Aufnahme läuft oder auf den Trigger wartet.
- **Herauszoomen über die Aufnahme hinaus** verlängert im Lauf die Aufnahme um eine Stufe (bei Bedarf mit mehr Speicher), solange die Abtastrate für die Dekoder reicht.
- **Erkennen:** sucht UART, I²C, SPI, 1-Wire und WS2812 in der Aufnahme und legt die Dekoder an (höchstens 8) – Pins, UART-Baudrate und SPI-Modus werden aus dem Signal bestimmt. Im Dauerlauf ohne Dekoder geschieht das selbst. Wird nur ab und zu gesendet und ist im Bild gerade nichts, lauscht die App eine halbe Sekunde auf allen Kanälen, stellt den Trigger auf die gefundene Leitung (fallende Flanke) und zeigt das Paket. Einen selbst gewählten Trigger ändert nur der Knopf „Erkennen“. Pins lassen sich festlegen (Doppelklick auf die Kopfzeile des Dekoders, je Pin „Auto“ oder ein Kanal); der Rest wird weiter gesucht.
- **Ansicht:** Zoom mit Mausrad an der Mausposition, Ziehen zum Verschieben, Shift+Mausrad, Knöpfe ＋/－/Alles, zwei Cursor mit Δt und 1/Δt; die Zeiten von A und B stehen auch im Zeitlineal, dazwischen Δt, wenn Platz ist
- **Dekoder:** UART (Baudrate auto oder fest, Datenbits, Parität, Stoppbits, Ruhepegel), I²C (Start, Stopp, Adresse, ACK/NACK), SPI (Modus auto oder 0–3, MSB/LSB, Wortbreite, CS), 1-Wire (Reset, Presence, ROM-Befehl mit Namen, Bytes; Standardgeschwindigkeit), WS2812/NeoPixel (Farbe je LED als #RRGGBB, Folge GRB, RGB, GRBW oder RGBW; ab 4 MHz). Option **Zeilen** je Dekoder (Doppelklick auf die Kopfzeile): nur Daten, + Bits, + Übertragung oder alle; mit Zusatzzeilen steht der Dekoder als Block unter den Signalen
- **Kanäle:** gezeigt werden die 8 Signale D0 bis D7; jede Zeile hat unter der Bezugslinie einen festen Platz, dort steht das dekodierte Datenpaket direkt unter seinem Signal (UART unter RX, I²C unter SDA, SPI unter MOSI und MISO). Ist die Leitung noch nicht gefunden, ausgeblendet oder schon belegt, steht der Dekoder als Block unter den Signalen (sendet die Firmware 16 Kanäle, bleiben D8 bis D15 weg); Doppelklick auf den Namen zum Umbenennen, Rechtsklick für Ausblenden und Trigger
- **Dateien:** eigenes Format `.lacap` mit Kanalnamen und Dekodern; Sitzungen von sigrok/PulseView (`.sr`) öffnet „Öffnen“, „Speichern“ schreibt sie auch (Kanalnamen und Samples, ohne Dekoder); Export als VCD und CSV (Signale, eine Zeile je Änderung, oder die dekodierten Daten aller Dekoder; Zeit in Sekunden wie auf der Zeitachse; Komma als Trenner und Punkt als Dezimalzeichen – in einem deutschen Excel über *Daten → Aus Text/CSV* öffnen, nicht per Doppelklick)
- **HTML für den Browser:** „HTML“ schreibt `name.json` (je Kanal Startpegel und alle Flanken als Sample-Nummer, dazu die dekodierten Daten) und `name.html`, eine Seite mit den Daten darin. Sie öffnet per Doppelklick, braucht kein Internet und bietet: Kanäle ein und aus (Knöpfe oder Tasten 0–9), scrollen und zoomen (Mausrad, Ziehen, Bildlaufleiste, Pfeiltasten), zwei Cursor mit Δt und 1/Δt und unten den Puls unter der Maus mit Breite, Periode, Frequenz und Tastgrad. Doppelklick setzt die Cursor auf diesen Puls. Andere JSON-Dateien dieses Formats öffnet „Öffnen …“ oder Hineinziehen.
- **Tasten:** Leertaste Start/Stopp, Strg+O/S/E, Strg+Umschalt+E = CSV, Strg+Umschalt+H = HTML, +/−, Pos1 = alles, C = Cursor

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

Systembild, Trägerplatine (KiCad), Pinbelegung und Eingangsschutz: [hardware/](../hardware/README.de.md). Gehäuse und Halterungen: [mechanic/](../mechanic/README.de.md).

[Anforderungen](anforderungen.md), [Nachweise](nachweise.md), [offene Fragen](offene-fragen.md), [Stand](stand.md), [Konzept Speicher](konzept-speicher.md).

## Branch-Namen
Neue Branches nur zweistufig als `xxx/yyy`: `xxx` = Präfix (`feat`, `fix`, `docs`, `chore`, `refactor`, `test`, `ci` oder der Windows-Benutzer in Kleinbuchstaben), `yyy` = funktionaler Name, z. B. `feat/logic-analyzer`. Flache Namen wie `fix-xyz` und tiefere wie `feat/a/b` werden beim Push abgelehnt.
- **Regeln:** `.githooks/branch-rules.json`
- **Einrichten:** einmal je Klon `tools\git_hooks_einrichten.bat` ausführen (oder `git config core.hooksPath .githooks`).
- Einzelnen Namen prüfen: `py .githooks/branch_check.py --name feat/beispiel`
- Die Prüfung läuft nur lokal über den pre-push-Hook; `.github/rulesets/branch-names.json` liegt nur zur Referenz im Repo.

## Lizenz
MIT, siehe [LICENSE](../LICENSE). Die Komponente in `logic_analyzer/` steht ebenfalls unter MIT, siehe [logic_analyzer/LICENSE](../logic_analyzer/LICENSE).
