# Mechanik

[English](README.md) · **Deutsch**

Gehäuse und Halterungen für den Logic Analyzer.

## Gehäuse
![Gehäuse geschlossen](../docs/images/hardware/device-closed.png)
![Gehäuse offen](../docs/images/hardware/device-open.png)

Zwei Teile, 47,1 × 66,3 × 20,1 mm: Unterteil schwarz, Oberteil grau. Das ESP32-S3-Board steckt in Buchsenleisten auf der Trägerplatine. Beide USB-C-Buchsen und der Wannenstecker schließen außen bündig ab; unter den USB-Buchsen zeigt ein schmaler Schlitz die Kante des ESP32-S3-Boards. **Noch nicht gedruckt.** Das ESP32-S3-Board ist ausgemessen. Offen ist noch ein Wert: Board in die Buchsen stecken und von der Oberseite der Trägerplatine bis zur Unterseite des ESP32-S3-Boards messen (erwartet 8,4 mm). Weicht er ab, `seatGap` in `make_enclosure.py` ändern und die Dateien neu erzeugen.

| Datei in [`enclosure/`](enclosure) | Zweck |
|---|---|
| `logic-analyzer-enclosure.3mf` | Bambu-Studio-Projekt für den X1 Carbon, Düse 0,4 mm, PETG: Platte 1 Unterteil schwarz, Platte 2 Oberteil grau mit schwarzer Schrift. Mit kleinen Stützen in den beiden Schraubensenkungen |
| `print-lower.stl`, `print-upper.stl` | 3D-Druck, schon in Drucklage |
| `print-lettering.stl` | Deckelschrift als Einlage für Mehrfarbdrucker, zusammen mit dem Oberteil laden |
| `logic-analyzer.sc`, `logic-analyzer.step` | Bearbeitbare Konstruktion (SolidCraft) und Austauschformat |
| `make_enclosure.py`, `print_files.py` | Erzeugen Konstruktion und Druckdateien; Werte mit `NACHMESSEN` vor dem Druck prüfen |

**Teile:** 2 Schrauben M3 × 10 ISO 7380-1 und 2 Gewindeeinsätze M3, 5,7 mm lang, für Bohrung 4,0 mm.

**Buchsenleisten für das steckbare ESP32-S3-Board.** Je Reihe eine 1 × 10 und eine 1 × 12, also 22 Kontakte; 5,7 mm hoch, Raster 2,54 mm, vergoldet:

| Teil | Pro Gerät | Bezugsquelle |
|---|---|---|
| BKL 10120950, Buchsenleiste 1 × 10, gerade | 2 | [reichelt](https://www.reichelt.de/de/de/shop/produkt/buchsenleiste_2_54mm_1x10_gerade-266675) |
| BKL 10120951, Buchsenleiste 1 × 12, gerade | 2 | [reichelt](https://www.reichelt.de/de/de/shop/produkt/buchsenleiste_2_54mm_1x12_gerade-266676) |

Jede Leiste ist 0,5 mm länger als ihr Raster (2,54 mm × Kontakte + 0,5 mm). Hintereinander gesetzt die beiden Stoßenden je etwa 0,25 mm abschleifen, damit alle 22 Kontakte im 2,54-mm-Raster sitzen.

**Zusammenbau**
1. Einsätze in die beiden Säulen des Oberteils einschmelzen.
2. Buchsenleisten auf die Trägerplatine löten (J1, J2), Pins unten auf etwa 1,5 mm kürzen. ESP32-S3-Board einstecken: Antenne weg vom USB-Ende.
3. Trägerplatine auf die beiden Stützzapfen legen, das USB-Ende in die Nut der Wand. Oberteil aufsetzen und von unten verschrauben. Die Schrauben klemmen die Trägerplatine, der Deckel hält das ESP32-S3-Board in den Buchsen.

**Grenzen:** RST und BOOT haben keine eigenen Öffnungen; ein Lüftungsschlitz liegt ungefähr darüber, für einen dünnen Stift. Für die Eingangsstufe mit dem 74LVC245 ist kein Platz, deshalb vertragen die Eingänge höchstens 3,3 V.

## Was hierher gehört
| Dateityp | Zweck |
|---|---|
| `.sc`, `.step` | Bearbeitbare Konstruktion |
| `.stl`, `.3mf` | 3D-Druck |
| `.pdf`, `.png` | Zeichnungen und Bilder |
