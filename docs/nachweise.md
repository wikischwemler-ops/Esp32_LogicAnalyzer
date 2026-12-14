# Nachweise

| Anforderung | Ergebnis | Beleg |
|---|---|---|
| F-GER-001 | erfüllt | Geräteauswahl zeigt Demo, COM-Ports, WLAN (App, 14.12.2026) |
| F-GER-002 | erfüllt (nachgebildetes Gerät) | Test `Verbinden_liest_Kennung_und_Metadaten` mit `FakeSumpStream`, der die SUMP-Seite der Firmware nachspielt |
| F-GER-003 | teilweise | Test `Websocket_Nachrichten_fuer_Aufnahme`, `Entpacken_4_8_16_Kanaele`; echter Verbindungsaufbau erst am Board |
| F-GER-004 | erfüllt | Test `Demo_Signale_lassen_sich_dekodieren`, Bild `images/uebersicht.png` |
| F-AUF-001/002/004 | erfüllt (nachgebildetes Gerät) | Test `Aufnahme_kommt_in_richtiger_Reihenfolge` (Teiler 9 bei 10 MHz, Triggermaske D3, fallend) |
| F-AUF-003 | erfüllt | Knopf wechselt auf „Stopp“ während der Aufnahme (App) |
| F-AUF-005 | erfüllt | Kanalnamen im Demo, Umbenennen per Doppelklick/Rechtsklick |
| F-ANS-001/002 | erfüllt | Bilder `images/*.png` |
| F-ANS-003/004 | teilweise | Zoom-Bereich über `--view` geprüft (`images/i2c.png`); Mausrad und Ziehen noch von Hand prüfen |
| F-ANS-005 | erfüllt | `images/uart-cursor.png`: Δt 87 µs, 1/Δt 11,494 kHz (eine UART-Bitzeit bei 115200 Baud = 8,68 µs × 10) |
| F-ANS-006 | teilweise | Flanken für 16 Kanäle × 1M Samples in < 1,5 s (Test); Zeichenzeit nicht gemessen |
| F-DEK-002 | erfüllt | Tests `Uart_dekodiert_Text` (9600/115200/1M Baud), `Uart_meldet_Paritaetsfehler` |
| F-DEK-003 | erfüllt | Test `I2c_dekodiert_Schreibzugriff`, Bild `images/i2c.png` |
| F-DEK-004 | erfüllt | Test `Spi_dekodiert_MOSI_und_MISO` |
| F-DAT-001 | erfüllt | Test `Speichern_und_Laden_ergibt_dasselbe` |
| F-DAT-002 | erfüllt | Test `Vcd_Export_enthaelt_Kanaele_und_Wechsel` |

Vergleich mit dem Vorbild: noch nicht gemacht (Vorbild nicht installiert).
