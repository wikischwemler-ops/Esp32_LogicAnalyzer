# Hardware

**English** · [Deutsch](README.de.md)

Board, carrier board, pin assignment and input protection of the logic analyzer.

Full documentation: [`index.html`](index.html) with system picture, block diagram and board preview. GitHub shows only its source text; download the repository and open the file in a browser.

## System
![System overview](../docs/images/hardware/system.svg)

Use one USB-C cable at a time: “COM” to the PC for capturing without radio, or “USB” to a power bank while the data goes over Wi-Fi. Wi-Fi capture has not been tested on hardware yet.

![Block diagram](../docs/images/hardware/block-diagram.svg)

## Carrier board
![Carrier board](../docs/images/hardware/board-persp.png)

43 × 65 mm, two layers, four M3 holes (28 × 47 mm apart; two of them are under the ESP32-S3 board). The box header sits at the side, away from the antenna, and sticks out 2 mm to end flush with an enclosure. The ESP32-S3 board plugs into two female headers. The 2 × 8 box header J3 carries D0–D7 on the odd pins and GND0–GND7 on the even pins.

In the header, the signals are in the upper row and the grounds in the lower row:

![Front view of J3](../docs/images/hardware/j3-front.svg)

![Dimensions](../docs/images/hardware/dimensions.svg)

![Schematic](../docs/images/hardware/schematic.svg)

| File in [`carrier-board/`](carrier-board) | Purpose |
|---|---|
| `carrier-board.kicad_sch`, `carrier-board.kicad_pcb` | Schematic and board for KiCad |
| `make_board.py` | Generates both files; run it with KiCad's Python. It overwrites changes made by hand. |
| `check_board.py` | Checks every connection against the table |

KiCad reports one expected warning: the printed outline of J3 was shortened and therefore differs from the library.

**Measure before ordering:** the distance of 25.4 mm between the pin rows comes from a product photo. The board has not been manufactured yet, and its inputs accept 3.3 V only.

## Board: diymore ESP32-S3-DevKitC-1 N16R8
![Components of the board](../docs/images/board/components.png)

| Part | Description |
|---|---|
| Module | ESP32-S3 with 16 MB flash and 8 MB PSRAM (N16R8), IPEX connector for an external antenna |
| “COM” socket | USB-C through the CH343P USB-to-serial chip: flashing and capturing over SUMP |
| “USB” socket | USB-C directly to the ESP32-S3 (GPIO19/20): supply from a power bank, log messages |
| Buttons | RST and BOOT |
| LEDs | PWR, TX, RX and one RGB LED |

![Pin assignment](../docs/images/board/pinout.png)

## External antenna
The carrier board keeps 10 × 20 mm free next to the antenna end for an SMA socket in the enclosure wall, with a short cable to the IPEX connector of the module. The supplied rod antenna goes outside; it is longer than the board. On boards with a printed antenna and an IPEX connector, a tiny resistor next to the connector often selects which one is used; check it before relying on the external antenna.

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
