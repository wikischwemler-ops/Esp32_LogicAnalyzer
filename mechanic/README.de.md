# Mechanik

[English](README.md) · **Deutsch**

Gehäuse und Halterungen für den Logic Analyzer.

## Gehäuse
![Gehäuse geschlossen](../docs/images/hardware/device-closed.png)
![Gehäuse offen](../docs/images/hardware/device-open.png)

Zwei Teile, 47,1 × 67,4 × 15,7 mm: Unterteil schwarz, Oberteil grau. Beide USB-C-Buchsen und der Wannenstecker schließen außen bündig ab. **Noch nicht gedruckt. Die Maße des ESP32-S3-Boards stammen aus Fotos: vor dem Drucken nachmessen.**

| Datei in [`enclosure/`](enclosure) | Zweck |
|---|---|
| `logic-analyzer-enclosure.3mf` | Bambu-Studio-Projekt für den X1 Carbon, Düse 0,4 mm, PETG: Platte 1 Unterteil schwarz, Platte 2 Oberteil grau mit schwarzer Schrift. Mit kleinen Stützen in den beiden Schraubensenkungen |
| `print-lower.stl`, `print-upper.stl` | 3D-Druck, schon in Drucklage |
| `print-lettering.stl` | Deckelschrift als Einlage für Mehrfarbdrucker, zusammen mit dem Oberteil laden |
| `logic-analyzer.sc`, `logic-analyzer.step` | Bearbeitbare Konstruktion (SolidCraft) und Austauschformat |
| `make_enclosure.py`, `print_files.py` | Erzeugen Konstruktion und Druckdateien; Werte mit `NACHMESSEN` stammen aus Fotos |

**Teile:** 2 Schrauben M3 × 10 ISO 7380-1 und 2 Gewindeeinsätze M3, 5,7 mm lang, für Bohrung 4,0 mm.

**Zusammenbau**
1. Einsätze in die beiden Säulen des Oberteils einschmelzen.
2. ESP32-S3-Board direkt auf die Trägerplatine löten, Pins unten auf etwa 1,5 mm kürzen.
3. Trägerplatine auf die beiden Stützzapfen legen, Oberteil aufsetzen und von unten verschrauben. Die Schrauben klemmen die Platine.

**Grenzen:** RST und BOOT haben keine eigenen Öffnungen; ein Lüftungsschlitz liegt ungefähr darüber, für einen dünnen Stift. Für die Eingangsstufe mit dem 74LVC245 ist kein Platz, deshalb vertragen die Eingänge höchstens 3,3 V.

## Was hierher gehört
| Dateityp | Zweck |
|---|---|
| `.sc`, `.step` | Bearbeitbare Konstruktion |
| `.stl`, `.3mf` | 3D-Druck |
| `.pdf`, `.png` | Zeichnungen und Bilder |
