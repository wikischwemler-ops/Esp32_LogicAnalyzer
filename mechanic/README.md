# Mechanic

**English** · [Deutsch](README.de.md)

Enclosure and mounting parts for the logic analyzer.

## Enclosure
![Closed enclosure](../docs/images/hardware/device-closed.png)
![Open enclosure](../docs/images/hardware/device-open.png)

Two parts, 47.1 × 66.3 × 20.1 mm: black lower part, gray upper part. The ESP32-S3 board plugs into socket strips on the carrier board. Both USB-C sockets and the box header end flush with the outside; below the USB sockets a narrow slot shows the edge of the ESP32-S3 board. **Not printed yet.** The ESP32-S3 board was measured. One value is still open: plug the board into the sockets and measure from the top of the carrier board to the underside of the ESP32-S3 board (expected 8.4 mm). If it differs, change `seatGap` in `make_enclosure.py` and create the files again.

| File in [`enclosure/`](enclosure) | Purpose |
|---|---|
| `logic-analyzer-enclosure.3mf` | Bambu Studio project for the X1 Carbon, 0.4 mm nozzle, PETG: plate 1 black lower part, plate 2 gray upper part with black lettering. Includes small supports in the two screw recesses |
| `print-lower.stl`, `print-upper.stl` | 3D printing, already in printing position |
| `print-lettering.stl` | Lid lettering as an inlay for multi-colour printers; load it together with the upper part |
| `logic-analyzer.sc`, `logic-analyzer.step` | Editable design (SolidCraft) and exchange format |
| `make_enclosure.py`, `print_files.py` | Create the design and the print files; values marked `NACHMESSEN` (measure) must be checked before printing |

**Parts:** 2 screws M3 × 10 ISO 7380-1 and 2 heat-set inserts M3, 5.7 mm long, for a 4.0 mm hole.

**Socket strips for the pluggable ESP32-S3 board.** Per row one 1 × 10 and one 1 × 12, so 22 contacts; 5.7 mm high, 2.54 mm pitch, gold-plated:

| Part | Per device | Source |
|---|---|---|
| BKL 10120950, socket strip 1 × 10, straight | 2 | [reichelt](https://www.reichelt.de/de/de/shop/produkt/buchsenleiste_2_54mm_1x10_gerade-266675) |
| BKL 10120951, socket strip 1 × 12, straight | 2 | [reichelt](https://www.reichelt.de/de/de/shop/produkt/buchsenleiste_2_54mm_1x12_gerade-266676) |

Each strip is 0.5 mm longer than its pitch (2.54 mm × contacts + 0.5 mm). Placed end to end, sand the two touching ends by about 0.25 mm each so all 22 contacts sit on the 2.54 mm grid.

**Assembly**
1. Melt the inserts into the two columns of the upper part.
2. Solder the socket strips onto the carrier board (J1, J2) and trim their pins below to about 1.5 mm. Plug in the ESP32-S3 board: antenna away from the USB end.
3. Put the carrier board onto the two support pins, its USB end into the groove of the wall. Put the upper part on and screw it together from below. The screws clamp the carrier board, the lid holds the ESP32-S3 board in its sockets.

**Limits:** RST and BOOT have no openings of their own; a vent slot lies roughly above them, for a thin pin. There is no room for the input stage with the 74LVC245, so the inputs take 3.3 V at most.

## What belongs here
| File type | Purpose |
|---|---|
| `.sc`, `.step` | Editable design |
| `.stl`, `.3mf` | 3D printing |
| `.pdf`, `.png` | Drawings and pictures |
