# Nachweise

[English](en/evidence.md) · **Deutsch**

| Anforderung | Ergebnis | Beleg |
|---|---|---|
| F-GER-001 | erfüllt | Geräteauswahl zeigt Demo, COM-Ports, WLAN (App) |
| F-GER-002 | erfüllt (nachgebildetes Gerät) | Test `Verbinden_liest_Kennung_und_Metadaten` mit `FakeSumpStream`, der die SUMP-Seite der Firmware nachspielt |
| F-GER-003 | teilweise | Test `Websocket_Nachrichten_fuer_Aufnahme`, `Entpacken_4_8_16_Kanaele`, `Websocket_Tief_Modus_und_Ringgroesse`; am S3 über WLAN 0,2 / 2 / 5 Mio. Samples bei 10 und 20 MHz vollständig (Tief-Modus, Ring auf 5 MB vergrößert). Mit gestecktem Prüfsignal noch zu vergleichen |
| F-GER-005 | erfüllt | Tests `Kennung_wird_gelesen`, `Befehl_geht_mit_0xE0_raus_und_Antwort_kommt_ohne_Vorsatz`, `Fremdes_Geraet_ist_kein_Logic_Analyzer`; am ESP32-S3: Name, Seriennummer und Version über COM18 |
| F-GER-006 | erfüllt (am Board) | ESP32-S3 im Gastnetz in etwa 2 s gefunden; Aufnahme über WLAN mit 20.000 Samples bei 1 MHz |
| F-GER-007 | teilweise | Tests `WLAN_Befehl_maskiert_Sonderzeichen`, `Netzliste_und_Ergebnis`; am Board Suche auch bei abgeschaltetem WLAN, `usb` schaltet WLAN ab. Dialog in der App noch von Hand durchgehen |
| F-GER-004 | erfüllt | Test `Demo_Signale_lassen_sich_dekodieren`, Bild `images/uebersicht.png` |
| F-AUF-001/002/004 | erfüllt (nachgebildetes Gerät) | Test `Aufnahme_kommt_in_richtiger_Reihenfolge` (Teiler 9 bei 10 MHz, Triggermaske D3, fallend) |
| F-AUF-003 | erfüllt | Knopf wechselt auf „Stopp“ während der Aufnahme (App) |
| F-AUF-005 | erfüllt | Kanalnamen im Demo, Umbenennen per Doppelklick/Rechtsklick |
| F-AUF-006 | erfüllt | Test `Holdoff_geht_vor_dem_Start_ans_Geraet`; am ESP32-S3 UART-Paket an D0, fallende Flanke, 20 k Samples, 50 % Vorlauf: mit 50 und 200 ms Hold-off 24 von 24 Aufnahmen am Paketanfang, mit 1 ms (kürzer als das Paket) wie erwartet mitten im Paket |
| F-ANS-001/002 | erfüllt | Bilder `images/*.png` |
| F-ANS-003/004 | teilweise | Zoom-Bereich über `--view` geprüft (`images/i2c.png`); Mausrad und Ziehen noch von Hand prüfen |
| F-ANS-005 | erfüllt | `images/uart-cursor.png`: Δt 87 µs, 1/Δt 11,494 kHz (eine UART-Bitzeit bei 115200 Baud = 8,68 µs × 10) |
| F-ANS-007 | erfüllt | `images/uart-cursor.png`: Schilder „−4,5 ms“ (A) und „−4,413 ms“ (B) im Lineal, dazwischen „Δt 86,8 µs“; dicht beieinander weichen die Schilder aus, verdeckte Feldzahlen fallen weg |
| F-ANS-008 | erfüllt | `images/dunkel.png`; Leisten hell und dunkel: jedes Bedienelement an derselben Stelle (Kantenvergleich der Bilder); Klappliste, Menü, Dialogknöpfe, Eingabefeld und Bildlaufleiste in beiden Farben gerendert und angesehen. Titelleiste nur im Code (DWM) |
| F-ANS-006 | teilweise | Flanken für 16 Kanäle × 1M Samples in < 1,5 s (Test); Zeichenzeit nicht gemessen |
| F-DEK-002 | erfüllt | Tests `Uart_dekodiert_Text` (9600/115200/1M Baud), `Uart_meldet_Paritaetsfehler` |
| F-DEK-003 | erfüllt | Test `I2c_dekodiert_Schreibzugriff`, Bild `images/i2c.png` |
| F-DEK-004 | erfüllt | Test `Spi_dekodiert_MOSI_und_MISO` |
| F-DAT-001 | erfüllt | Test `Speichern_und_Laden_ergibt_dasselbe` |
| F-DAT-002 | erfüllt | Test `Vcd_Export_enthaelt_Kanaele_und_Wechsel`; die exportierte Demo-Datei öffnet das Vorbild ohne Fehler (alle 8 Kanäle, gleiche Zeiten) |
| F-DAT-003 | erfüllt | Tests `Sigrok_Speichern_und_Laden_ergibt_dasselbe`, `Sigrok_Version1_mit_zwei_Bytes_je_Sample`, `Sigrok_Abtastrate_lesen`; Probedatei (1 MHz, 200 000 Samples, zwei Stücke) öffnet in der App mit Namen, 10-kHz-Takt und 25-%-PWM richtig. Mit einer von PulseView selbst gespeicherten Datei noch nicht geprüft |
| F-DAT-004 | erfüllt | Tests `Html_Export_JSON_mit_Flanken_und_Dekodern`, `Html_Export_bettet_JSON_sicher_ein`; Demo-Export im Browser: 8 Kanäle mit UART-, I²C- und SPI-Zeilen, Doppelklick auf den 5-kHz-Takt misst 100 µs, Anzeige „Periode 200 µs · 5 kHz · Tastgrad 50 %“, Ausblenden und Hell/Dunkel geprüft |
| F-DEK-007 | erfüllt | Option „Zeilen“ je Dekoder; Tests `Spi_zeigt_Bits_und_Uebertragung` („9F 12“ je CS-Rahmen), `Uart_zeigt_Bits_und_Uebertragung`, `Uart_nur_Uebertragung_ohne_Bits`, `I2c_zeigt_Bits_und_Uebertragung`, `Zusatzzeilen_sind_aus_wenn_nicht_gewaehlt`; Demo-Bild `images/bits.png`. Export (CSV, HTML) enthält weiter nur die Daten |
| F-DEK-005 | teilweise | 1-Wire und WS2812: Tests `OneWire_dekodiert_Reset_Presence_und_Bytes`, `OneWire_ohne_Presence_und_Erkennen`, `Ws2812_dekodiert_Farben_und_findet_Leitung`, `Ws2812_erkennt_keinen_Dauertakt_und_meldet_kleine_Abtastrate` (erzeugte Signale); Demo erkennt weiter genau I²C, SPI, UART. Mit echtem Sensor/LED-Streifen noch nicht geprüft; CAN fehlt |
| F-DEK-006 | erfüllt | Tests `Kanaele_werden_nach_Namen_zugeordnet`, `Ohne_passende_Namen_der_Reihe_nach` |

## Vergleich mit dem Vorbild

Vorgehen: Demo-Aufnahme mit `Esp32LogicAnalyzer.exe --demo --export-vcd demo.vcd` geschrieben, dieselbe Datei
im Vorbild (PulseView 0.5.0-git, Windows) mit `-i demo.vcd -I vcd` geöffnet. Dekoder UART, I²C und SPI dort
hinzugefügt, gleiche Ausschnitte angesehen: ganze Aufnahme, 0,69–1,55 ms (UART und I²C, mit Cursor
1,02–1,195 ms) und 1,975–2,09 ms (SPI). Den Nachbau in denselben Ausschnitten mit `--view`, `--cursor` und
`--snapshot` aufgenommen. Bilder des Vorbilds liegen nicht im Repo.

| Punkt | Vorbild | Nachbau | Ergebnis |
|---|---|---|---|
| Signale, Zeitachse | 8 Spuren, Zeiten wie im Nachbau (UART 0,5–1,7 ms, I²C 1,0–1,37 ms, SPI ab 2,0 ms) | gleich | erfüllt |
| UART | Bytes 6C 6C 6F 20 45 53 50 33 …, Zeile für Bits und Daten | gleiche Bytes, zusätzlich Zeichen ('l', 'o', …) | erfüllt |
| I²C | S, Adresse 3C schreiben, ACK, Daten 00 / AF / 81 mit ACK, P | Adr. 0x3C W, Schreiben 0x00 / 0xAF / 0x81, ACK-Marken | erfüllt |
| SPI | MOSI 9F 00 00, MISO FF EF 40 | gleich | erfüllt |
| Cursor | zwei Cursor, Fläche dazwischen, Zeiten im Lineal, Mitte „5,695 kHz / 175,58 µs“ | Fläche, Marken A/B, Statuszeile „Δt 175 µs, 1/Δt 5,714 kHz“ | erfüllt (Zeiten im Lineal seit F-ANS-007; Δt im Lineal, 1/Δt in der Statuszeile) |
| Zoom/Verschieben | Mausrad zoomt an der Mausposition, Ziehen verschiebt, auch vor den Anfang (negative Zeit) | Mausrad und Ziehen, begrenzt auf die Aufnahme | erfüllt; Begrenzung bewusst |
| Dekoder hinzufügen | Auswahlliste mit Suche; Klick auf den Dekodernamen öffnet ein Feld mit Name, Farbe, Kanälen, Optionen | Menü „Dekoder ▾“, Dialog mit Kanälen und Optionen | erfüllt (andere Bedienung) |
| Kanalzuordnung | ordnet nach Namen zu: UART TX, SCL/SDA, MOSI/MISO; „SCK“ und „CS“ blieben leer, SPI meldete fehlende Kanäle | jetzt ebenfalls nach Namen, einschließlich SCK → CLK und CS | erfüllt (F-DEK-006, hier etwas weiter) |
| Dekoderzeilen | je Dekoder mehrere Zeilen (Bits, Daten, Übertragungen), Zeilen ohne Treffer klappen zusammen | Daten, auf Wunsch Bits und Übertragungen (Option „Zeilen“); Zeilen klappen nicht zusammen | erfüllt (F-DEK-007) |
| Gestaltung | heller Hintergrund, farbige Kanalschilder, Spurflächen in Kanalfarbe | dunkles Thema, Farbmarke je Kanal | Abweichung gewollt |

