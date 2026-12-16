# Mechanic

**English** · [Deutsch](README.de.md)

Enclosure and mounting parts for the logic analyzer.

## Enclosure
![Closed enclosure](../docs/images/hardware/device-closed.png)
![Open enclosure](../docs/images/hardware/device-open.png)

Two parts, 47.1 × 67.4 × 15.7 mm: black lower part, gray upper part. Both USB-C sockets and the box header end flush with the outside. **Not printed yet. The dimensions of the ESP32-S3 board come from photos: measure before printing.**

| File in [`enclosure/`](enclosure) | Purpose |
|---|---|
| `logic-analyzer-enclosure.3mf` | Bambu Studio project for the X1 Carbon, 0.4 mm nozzle, PETG: plate 1 black lower part, plate 2 gray upper part with black lettering. Includes small supports in the two screw recesses |
| `print-lower.stl`, `print-upper.stl` | 3D printing, already in printing position |
| `print-lettering.stl` | Lid lettering as an inlay for multi-colour printers; load it together with the upper part |
| `logic-analyzer.sc`, `logic-analyzer.step` | Editable design (SolidCraft) and exchange format |
| `make_enclosure.py`, `print_files.py` | Create the design and the print files; values marked `NACHMESSEN` (measure) come from photos |

**Parts:** 2 screws M3 × 10 ISO 7380-1 and 2 heat-set inserts M3, 5.7 mm long, for a 4.0 mm hole.

**Assembly**
1. Melt the inserts into the two columns of the upper part.
2. Solder the ESP32-S3 board directly onto the carrier board and trim the pins below to about 1.5 mm.
3. Put the carrier board onto the two support pins, close the upper part and screw it together from below. The screws clamp the board.

**Limits:** RST and BOOT have no openings of their own; a vent slot lies roughly above them, for a thin pin. There is no room for the input stage with the 74LVC245, so the inputs take 3.3 V at most.

## What belongs here
| File type | Purpose |
|---|---|
| `.sc`, `.step` | Editable design |
| `.stl`, `.3mf` | 3D printing |
| `.pdf`, `.png` | Drawings and pictures |
