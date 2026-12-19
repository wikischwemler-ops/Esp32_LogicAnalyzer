# Test evidence

**English** · [Deutsch](../nachweise.md)

The test names are German because they are named that way in the source code.

| Requirement | Result | Evidence |
|---|---|---|
| F-GER-001 | met | Device selection shows demo, COM ports, Wi-Fi (app) |
| F-GER-002 | met (simulated device) | Test `Verbinden_liest_Kennung_und_Metadaten` with `FakeSumpStream`, which simulates the SUMP side of the firmware |
| F-GER-003 | partly | Tests `Websocket_Nachrichten_fuer_Aufnahme`, `Entpacken_4_8_16_Kanaele`, `Websocket_Tief_Modus_und_Ringgroesse`; on the S3 over Wi-Fi 0.2 / 2 / 5 million samples at 10 and 20 MHz complete (deep mode, ring enlarged to 5 MB). Still to compare with a connected test signal |
| F-GER-005 | met | Tests `Kennung_wird_gelesen`, `Befehl_geht_mit_0xE0_raus_und_Antwort_kommt_ohne_Vorsatz`, `Fremdes_Geraet_ist_kein_Logic_Analyzer`; on the ESP32-S3: name, serial number and version over COM18 |
| F-GER-006 | met (on the board) | ESP32-S3 found in the guest network in about 2 s; capture over Wi-Fi with 20,000 samples at 1 MHz |
| F-GER-007 | partly | Tests `WLAN_Befehl_maskiert_Sonderzeichen`, `Netzliste_und_Ergebnis`; on the board search also with Wi-Fi switched off, `usb` switches Wi-Fi off. Go through the dialog in the app by hand |
| F-GER-004 | met | Test `Demo_Signale_lassen_sich_dekodieren`, image `images/uebersicht.png` |
| F-AUF-001/002/004 | met (simulated device) | Test `Aufnahme_kommt_in_richtiger_Reihenfolge` (divider 9 at 10 MHz, trigger mask D3, falling) |
| F-AUF-003 | met | Button changes to “Stop” during a capture (app) |
| F-AUF-005 | met | Channel names in the demo, renaming by double-click/right-click |
| F-AUF-006 | met | Test `Holdoff_geht_vor_dem_Start_ans_Geraet`; on the ESP32-S3, UART packet on D0, falling edge, 20 k samples, 50 % pre-trigger: with 50 and 200 ms hold-off 24 of 24 captures at the start of the packet, with 1 ms (shorter than the packet) in the middle of the packet as expected |
| F-ANS-001/002 | met | Images `images/*.png` |
| F-ANS-003/004 | partly | Zoom range checked with `--view` (`images/i2c.png`); mouse wheel and dragging still to be checked by hand |
| F-ANS-005 | met | `images/uart-cursor.png`: Δt 87 µs, 1/Δt 11.494 kHz (one UART character at 115200 baud = 8.68 µs × 10) |
| F-ANS-007 | met | `images/uart-cursor.png`: labels “−4.5 ms” (A) and “−4.413 ms” (B) in the ruler, “Δt 86.8 µs” between them; close together the labels move apart, covered division numbers are left out |
| F-ANS-008 | met | `images/dunkel.png`; toolbars light and dark: every control in the same place (edge comparison of the images); drop-down list, menu, dialog buttons, input field and scroll bar rendered and checked in both; title bar in code only (DWM) |
| F-ANS-006 | partly | Edges for 16 channels × 1M samples in < 1.5 s (test); drawing time not measured |
| F-DEK-002 | met | Tests `Uart_dekodiert_Text` (9600/115200/1M baud), `Uart_meldet_Paritaetsfehler` |
| F-DEK-003 | met | Test `I2c_dekodiert_Schreibzugriff`, image `images/i2c.png` |
| F-DEK-004 | met | Test `Spi_dekodiert_MOSI_und_MISO` |
| F-DAT-001 | met | Test `Speichern_und_Laden_ergibt_dasselbe` |
| F-DAT-002 | met | Test `Vcd_Export_enthaelt_Kanaele_und_Wechsel`; the original opens the exported demo file without errors (all 8 channels, same times) |
| F-DAT-003 | met | Tests `Sigrok_Speichern_und_Laden_ergibt_dasselbe`, `Sigrok_Version1_mit_zwei_Bytes_je_Sample`, `Sigrok_Abtastrate_lesen`; a test file (1 MHz, 200,000 samples, two chunks) opens in the app with the right names, 10 kHz clock and 25 % PWM. Not yet checked with a file saved by PulseView itself |
| F-DAT-004 | met | Tests `Html_Export_JSON_mit_Flanken_und_Dekodern`, `Html_Export_bettet_JSON_sicher_ein`; demo export in the browser: 8 channels with UART, I²C and SPI rows, double-click on the 5 kHz clock measures 100 µs, readout “period 200 µs · 5 kHz · duty 50 %”, hiding channels and light/dark checked |
| F-DEK-007 | met | Option “Rows” per decoder; tests `Spi_zeigt_Bits_und_Uebertragung` (“9F 12” per CS frame), `Uart_zeigt_Bits_und_Uebertragung`, `Uart_nur_Uebertragung_ohne_Bits`, `I2c_zeigt_Bits_und_Uebertragung`, `Zusatzzeilen_sind_aus_wenn_nicht_gewaehlt`; demo image `images/bits.png`. Exports (CSV, HTML) still contain the data only |
| F-DEK-005 | partly | 1-Wire and WS2812: tests `OneWire_dekodiert_Reset_Presence_und_Bytes`, `OneWire_ohne_Presence_und_Erkennen`, `Ws2812_dekodiert_Farben_und_findet_Leitung`, `Ws2812_erkennt_keinen_Dauertakt_und_meldet_kleine_Abtastrate` (generated signals); the demo still detects exactly I²C, SPI, UART. Not yet checked with a real sensor/LED strip; CAN missing |
| F-DEK-006 | met | Tests `Kanaele_werden_nach_Namen_zugeordnet`, `Ohne_passende_Namen_der_Reihe_nach` |

## Comparison with the original

Procedure: a demo capture was written with `Esp32LogicAnalyzer.exe --demo --export-vcd demo.vcd`, and the same file was opened in the original (PulseView 0.5.0-git, Windows) with `-i demo.vcd -I vcd`. The UART, I²C and SPI decoders were added there and the same sections viewed: the whole capture, 0.69–1.55 ms (UART and I²C, with cursors at 1.02–1.195 ms) and 1.975–2.09 ms (SPI). This app was captured in the same sections with `--view`, `--cursor` and `--snapshot`. Images of the original are not in the repository.

| Item | Original | This app | Result |
|---|---|---|---|
| Signals, time axis | 8 traces, times as in this app (UART 0.5–1.7 ms, I²C 1.0–1.37 ms, SPI from 2.0 ms) | same | met |
| UART | Bytes 6C 6C 6F 20 45 53 50 33 …, rows for bits and data | same bytes, plus characters ('l', 'o', …) | met |
| I²C | S, address 3C write, ACK, data 00 / AF / 81 with ACK, P | Addr 0x3C W, write 0x00 / 0xAF / 0x81, ACK marks | met |
| SPI | MOSI 9F 00 00, MISO FF EF 40 | same | met |
| Cursors | two cursors, area between them, times in the ruler, centre “5.695 kHz / 175.58 µs” | area, marks A/B, status bar “Δt 175 µs, 1/Δt 5.714 kHz” | met (times in the ruler since F-ANS-007; Δt in the ruler, 1/Δt in the status bar) |
| Zoom/pan | Mouse wheel zooms at the mouse position, dragging pans, also before the start (negative time) | Mouse wheel and dragging, limited to the capture | met; limit is intentional |
| Adding decoders | Selection list with search; clicking the decoder name opens a panel with name, colour, channels, options | Menu “Decoders ▾”, dialog with channels and options | met (different operation) |
| Channel assignment | assigns by name: UART TX, SCL/SDA, MOSI/MISO; “SCK” and “CS” stayed empty, SPI reported missing channels | also by name, including SCK → CLK and CS | met (F-DEK-006, goes slightly further) |
| Decoder rows | several rows per decoder (bits, data, transfers), rows without hits collapse | data, on request bits and transfers (option “Rows”); rows do not collapse | met (F-DEK-007) |
| Design | light background, coloured channel labels, trace areas in the channel colour | dark theme at the time of the comparison, colour mark per channel (the interface is light now) | intentional deviation |
