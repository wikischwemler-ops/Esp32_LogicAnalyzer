# Hardware

**English** · [Deutsch](README.de.md)

Board, pin assignment and input protection of the logic analyzer. Schematics and board files belong in this folder; there are none yet.

## Board: diymore ESP32-S3-DevKitC-1 N16R8
![Components of the board](../docs/images/board/components.png)

| Part | Description |
|---|---|
| Module | ESP32-S3 with 16 MB flash and 8 MB PSRAM (N16R8), IPEX connector for an external antenna |
| “COM” socket | USB-C through the CH343P USB-to-serial chip: flashing and capturing over SUMP |
| “USB” socket | USB-C directly to the ESP32-S3 (GPIO19/20): log messages |
| Buttons | RST and BOOT |
| LEDs | PWR, TX, RX and one RGB LED |

![Pin assignment](../docs/images/board/pinout.png)

## Channels
| Channel | D0 | D1 | D2 | D3 | D4 | D5 | D6 | D7 |
|---|---|---|---|---|---|---|---|---|
| GPIO | 4 | 5 | 6 | 7 | 15 | 16 | 17 | 18 |

- Connect the GND of the circuit under test to GND of the board.
- Leave GPIO40 unconnected (internal sampling clock).
- GPIO35–37 are used by the PSRAM on the N16R8 module and are not available as inputs.

## Input stage for 5 V signals (design, not built yet)
The ESP32-S3 tolerates 3.3 V only. A 74LVC245 powered from 3.3 V accepts 5 V at its inputs and passes 3.3 V on to the ESP32-S3.

| 74LVC245 pin | Connect to |
|---|---|
| 20 (VCC) | 3.3 V, with 100 nF to GND close to the chip |
| 10 (GND) | GND |
| 1 (DIR) | 3.3 V (direction A → B) |
| 19 (/OE) | GND (outputs always on) |

| Signal | Input | Output | GPIO |
|---|---|---|---|
| D0 | A1 (pin 2) | B1 (pin 18) | 4 |
| D1 | A2 (pin 3) | B2 (pin 17) | 5 |
| D2 | A3 (pin 4) | B3 (pin 16) | 6 |
| D3 | A4 (pin 5) | B4 (pin 15) | 7 |
| D4 | A5 (pin 6) | B5 (pin 14) | 15 |
| D5 | A6 (pin 7) | B6 (pin 13) | 16 |
| D6 | A7 (pin 8) | B7 (pin 12) | 17 |
| D7 | A8 (pin 9) | B8 (pin 11) | 18 |

Do not leave unused inputs open; pull each input to GND with about 100 kΩ. Check the pins against the data sheet of the chip you use before building.

## More images
![Front and back](../docs/images/board/front-back.png)
![Details](../docs/images/board/details.png)
![Boards with antennas and cables](../docs/images/board/kit.png)
![Block diagram](../docs/images/board/block-diagram.png)

The block diagram mentions 8 MB of flash. The N16R8 module has 16 MB, and the firmware is configured for that.

Image source: product images from the seller of the board. They are not covered by the MIT license of this repository.
