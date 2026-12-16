# Hardware

[English](README.md) · **Deutsch**

Board, Pinbelegung und Eingangsschutz des Logic Analyzers. Schaltpläne und Platinendaten kommen in diesen Ordner; bisher gibt es noch keine.

## Board: diymore ESP32-S3-DevKitC-1 N16R8
![Bauteile des Boards](../docs/images/board/components.png)

| Teil | Beschreibung |
|---|---|
| Modul | ESP32-S3 mit 16 MB Flash und 8 MB PSRAM (N16R8), IPEX-Anschluss für eine externe Antenne |
| Buchse „COM“ | USB-C über den USB-Seriell-Chip CH343P: Flashen und Aufnehmen über SUMP |
| Buchse „USB“ | USB-C direkt am ESP32-S3 (GPIO19/20): Meldungen |
| Tasten | RST und BOOT |
| LEDs | PWR, TX, RX und eine RGB-LED |

![Pinbelegung](../docs/images/board/pinout.png)

## Kanäle
| Kanal | D0 | D1 | D2 | D3 | D4 | D5 | D6 | D7 |
|---|---|---|---|---|---|---|---|---|
| GPIO | 4 | 5 | 6 | 7 | 15 | 16 | 17 | 18 |

- GND der untersuchten Schaltung mit GND des Boards verbinden.
- GPIO40 bleibt frei (interner Abtasttakt).
- GPIO35–37 belegt beim Modul N16R8 das PSRAM, sie sind nicht als Eingänge nutzbar.

## Eingangsstufe für 5-V-Signale (Entwurf, noch nicht aufgebaut)
Der ESP32-S3 verträgt nur 3,3 V. Ein 74LVC245 an 3,3 V nimmt an seinen Eingängen 5 V an und gibt 3,3 V an den ESP32-S3 weiter.

| Pin am 74LVC245 | Verbinden mit |
|---|---|
| 20 (VCC) | 3,3 V, mit 100 nF nach GND direkt am Chip |
| 10 (GND) | GND |
| 1 (DIR) | 3,3 V (Richtung A → B) |
| 19 (/OE) | GND (Ausgänge immer an) |

| Signal | Eingang | Ausgang | GPIO |
|---|---|---|---|
| D0 | A1 (Pin 2) | B1 (Pin 18) | 4 |
| D1 | A2 (Pin 3) | B2 (Pin 17) | 5 |
| D2 | A3 (Pin 4) | B3 (Pin 16) | 6 |
| D3 | A4 (Pin 5) | B4 (Pin 15) | 7 |
| D4 | A5 (Pin 6) | B5 (Pin 14) | 15 |
| D5 | A6 (Pin 7) | B6 (Pin 13) | 16 |
| D6 | A7 (Pin 8) | B7 (Pin 12) | 17 |
| D7 | A8 (Pin 9) | B8 (Pin 11) | 18 |

Unbenutzte Eingänge nicht offen lassen; jeden Eingang mit etwa 100 kΩ nach GND ziehen. Vor dem Aufbau die Pins mit dem Datenblatt des verwendeten Chips vergleichen.

## Weitere Bilder
![Vorder- und Rückseite](../docs/images/board/front-back.png)
![Details](../docs/images/board/details.png)
![Boards mit Antennen und Kabeln](../docs/images/board/kit.png)
![Blockschaltbild](../docs/images/board/block-diagram.png)

Im Blockschaltbild stehen 8 MB Flash. Das Modul N16R8 hat 16 MB, und darauf ist die Firmware eingestellt.

Bildquelle: Produktbilder vom Verkäufer des Boards. Sie fallen nicht unter die MIT-Lizenz dieses Repositorys.
