# Hardware

[English](README.md) · **Deutsch**

Board, Trägerplatine, Pinbelegung und Eingangsschutz des Logic Analyzers.

Vollständige Dokumentation (englisch): [`index.html`](index.html) mit Systembild, Blockschaltbild und Platinenvorschau. GitHub zeigt davon nur den Quelltext; das Repository herunterladen und die Datei im Browser öffnen.

## System
![Systembild](../docs/images/hardware/system.svg)

Immer nur ein USB-C-Kabel verwenden: „COM“ am PC zum Aufnehmen ohne Funk, oder „USB“ an der Powerbank, während die Daten über WLAN laufen. Die Aufnahme über WLAN ist noch nicht an Hardware getestet.

![Blockschaltbild](../docs/images/hardware/block-diagram.svg)

## Trägerplatine
![Trägerplatine](../docs/images/hardware/board-persp.png)

43 × 65 mm, zwei Lagen, vier M3-Bohrungen (Abstand 28 × 47 mm, zwei davon unter dem ESP32-S3-Board). Der Wannenstecker sitzt seitlich, weg von der Antenne, und ragt 2 mm heraus, damit er mit einem Gehäuse bündig abschließt. Das ESP32-S3-Board steckt in zwei Buchsenleisten. Der 2 × 8-Wannenstecker J3 führt D0–D7 auf den ungeraden und GND0–GND7 auf den geraden Pins.

Im Stecker liegen die Signale in der oberen und die Massen in der unteren Reihe:

![Frontansicht von J3](../docs/images/hardware/j3-front.svg)

![Maße](../docs/images/hardware/dimensions.svg)

![Schaltplan](../docs/images/hardware/schematic.svg)

| Datei in [`carrier-board/`](carrier-board) | Zweck |
|---|---|
| `carrier-board.kicad_sch`, `carrier-board.kicad_pcb` | Schaltplan und Platine für KiCad |
| `make_board.py` | Erzeugt beide Dateien, mit dem Python von KiCad starten. Überschreibt Änderungen von Hand. |
| `check_board.py` | Prüft jede Verbindung gegen die Tabelle |

KiCad meldet einen erwarteten Hinweis: Der Aufdruck von J3 wurde gekürzt und weicht deshalb von der Bibliothek ab.

**Vor dem Bestellen messen:** Der Abstand von 25,4 mm zwischen den Stiftreihen stammt aus einem Produktbild. Die Platine ist noch nicht gefertigt, und ihre Eingänge vertragen nur 3,3 V.

## Board: diymore ESP32-S3-DevKitC-1 N16R8
![Bauteile des Boards](../docs/images/board/components.png)

| Teil | Beschreibung |
|---|---|
| Modul | ESP32-S3 mit 16 MB Flash und 8 MB PSRAM (N16R8), IPEX-Anschluss für eine externe Antenne |
| Buchse „COM“ | USB-C über den USB-Seriell-Chip CH343P: Flashen und Aufnehmen über SUMP |
| Buchse „USB“ | USB-C direkt am ESP32-S3 (GPIO19/20): Versorgung aus der Powerbank, Meldungen |
| Tasten | RST und BOOT |
| LEDs | PWR, TX, RX und eine RGB-LED |

![Pinbelegung](../docs/images/board/pinout.png)

## Externe Antenne
Neben der Antennenseite bleiben auf der Trägerplatine 10 × 20 mm frei für eine SMA-Buchse in der Gehäusewand, mit kurzem Kabel zum IPEX-Anschluss des Moduls. Die mitgelieferte Stabantenne kommt nach außen; sie ist länger als die Platine. Bei Boards mit gedruckter Antenne und IPEX-Anschluss legt oft ein winziger Widerstand neben dem Anschluss fest, welche benutzt wird; vor der Verwendung der externen Antenne prüfen.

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
