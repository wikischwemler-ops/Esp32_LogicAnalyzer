# Konzept: zweistufiger Erfassungsspeicher (ESP32-S3)

[English](en/memory-architecture.md) · **Deutsch**

Ziel: lange Aufnahmen mit Vorgeschichte, ohne dass das Gerät langsamer reagiert. Ein schneller kleiner Speicher
erfasst, ein großer langsamer Speicher hält die Geschichte – wie die Erfassungs- und Tiefenspeicher eines
Oszilloskops. Kurze, schnelle Aufnahmen bleiben genau so schnell wie heute.

## 1. Überblick

```
 Eingänge D0–D7
      │  LCD_CAM, Abtasttakt bis 80 MHz
      ▼
 Stufe 1: SRAM-Ring  (intern, ~128 KB, 32 Blöcke × 4 KB)      ← Trigger wird hier auf das Sample genau gefunden
      │  je voller Block: GDMA Speicher→Speicher (esp_async_memcpy), ohne CPU
      ▼
 Stufe 2: PSRAM-Ring (1–5 MB, Blöcke mit Folgenummer)          ← Vorgeschichte und Verlauf für lange Aufnahmen
      │  auf Abruf: Übersicht, Ausschnitt, ganz
      ▼
 Stufe 3: PC (Anzeige, Speichern)
```

## 2. Betriebsarten – automatisch je Aufnahme

| Art | Wann | Speicher | Rate | Vorgeschichte |
|---|---|---|---|---|
| **Schnell** | Aufnahme passt in Stufe 1 (bis ~127 k Samples) | nur SRAM | bis 80 MHz | ✔ wie heute |
| **Tief** | mehr Samples, Rate ≤ 32 MHz bei 8 Kanälen, ≤ 16 MHz bei 16 (gemessen, Abschnitt 12) | SRAM + PSRAM | bis zur Grenze | ✔ aus dem PSRAM-Ring |

Wie am Oszilloskop folgt die Speichertiefe der Zeitbasis: **Tiefe = 10 Felder × Zeit/Feld × Abtastrate**.
Standard ist „Speicher: Auto“ – zur gewählten Zeitbasis nimmt der PC die höchste Abtastrate, für die die Tiefe noch
in den Speicher passt (erst SRAM, dann PSRAM). Wer will, begrenzt die Tiefe von Hand (z. B. für schnellere
Übertragung). Die Firmware entscheidet daraus die Art. Was nicht geht (z. B. 2 M Samples
bei 80 MHz), bietet der PC gar nicht erst an: Die Firmware meldet eine Tabelle „Rate → größte Tiefe“.

## 3. Erfassung (Stufe 1)

- Kamera-DMA schreibt wie heute in einen Ring aus 4-KB-Blöcken im internen SRAM.
- Am Ende jedes Blocks löst der DMA eine Unterbrechung aus; sie legt nur die Blocknummer in eine Warteschlange
  (keine Arbeit in der Unterbrechung).
- Jeder Block bekommt eine fortlaufende **Folgenummer**. Daraus ergibt sich für jedes Sample eine absolute
  Nummer (64 Bit): `Block × Blockgröße + Lage im Block`. Trigger, Vorgeschichte und Ausschnitte rechnen nur noch
  mit dieser Nummer – egal, in welcher Stufe das Sample gerade liegt.

## 4. Umschaufeln (Stufe 1 → Stufe 2)

- Ein eigener **Kopier-Task auf Kern 1** holt die Blocknummern aus der Warteschlange und startet je Block eine
  GDMA-Kopie Speicher→Speicher in den PSRAM-Ring. Die CPU kopiert nichts selbst.
- **Rückstau-Wächter:** Ist Stufe 1 zu mehr als ¾ voll, kommt der Kopierer nicht nach. Dann wird nichts still
  verworfen: Die Aufnahme bekommt eine **Lückenmarke** (Folgenummer springt), der PC zeigt die Lücke an, und die
  Firmware senkt die gemeldete Grenzrate.
- **Grenzrate messen statt raten:** Beim Start misst die Firmware einmal, wie schnell GDMA dauerhaft in den PSRAM
  schreibt, während die Kamera läuft, und meldet die sichere Grenze (mit 30 % Reserve).

## 5. Trigger

- Der GPIO-Interrupt schärft wie heute; die genaue Flanke sucht die Firmware in Stufe 1, solange der Block dort
  noch liegt (schnell, im internen Speicher).
- Der Trigger wird erst scharf, wenn die gewünschte Vorgeschichte im Ring liegt (`FILL_PRE` → `WAIT_TRIGGER` → `FILL_POST`).
- Nach dem Trigger läuft die Erfassung, bis der Nachlauf voll ist; dann wird angehalten und der PSRAM-Ring
  **eingefroren** – die Daten bleiben dort, bis der PC sie abgeholt hat oder neu gestartet wird.

## 6. Auslesen – nicht alles auf einmal

Die Leitung zum PC ist der Engpass (USB 921 600 Baud ≈ 90 KB/s; 6 MB brauchten ~65 s). Deshalb drei Abrufe:

1. **Übersicht:** Die Firmware rechnet die Aufnahme auf die Bildbreite herunter (z. B. 2000 Spalten). Je Spalte
   und Kanal: Wert am Anfang und „hat gewechselt“. Das sind ~6 KB → über USB ~70 ms, über WLAN wenige ms.
   Ein Puls bleibt so immer sichtbar, auch wenn er schmaler als eine Spalte ist.
2. **Ausschnitt:** Beim Hineinzoomen holt der PC nur die Samples des sichtbaren Bereichs in voller Auflösung.
3. **Ganz:** Für Speichern/Export im Hintergrund in Stücken mit Fortschritt; jederzeit abbrechbar.

Dazu **verlustfreie Verdichtung:** Digitale Signale wechseln selten. Statt jedes Sample gehen nur Wechsel
(Abstand, neuer Wert) über die Leitung. Bei langsamen Signalen schrumpft das um ein Vielfaches; bei dichten
Signalen schaltet die Firmware je Stück auf Rohdaten zurück (das Kleinere gewinnt).

Jedes Stück trägt Startnummer, Länge und Prüfsumme; fehlt etwas, holt der PC genau dieses Stück neu.

## 7. Das Gerät bleibt flink

- **Kern 0:** WLAN, USB, Befehle. **Kern 1:** Erfassung und Kopierer. Befehle werden nie durch eine laufende
  Aufnahme oder Übertragung blockiert.
- **Stopp wirkt immer** binnen ~20 ms: Kopierer und Sender prüfen das Stopp-Merkmal nach jedem Block bzw. Stück.
- **Im Lauf** geht je Bild nur die Übersicht über die Leitung (wenige KB) → auch über USB 10–15 Bilder/s.
  Volle Daten erst bei Stopp/Single oder beim Hineinzoomen.
- Die Schnell-Art (kurze Aufnahmen) bleibt unverändert; der Kopierer läuft dort gar nicht.
- Keine langen Unterbrechungen, kein Warten in Unterbrechungen, Watchdog-sicher.

## 8. Speicherplan (8 MB PSRAM)

| Bereich | Größe |
|---|---|
| PSRAM-Ring | einstellbar 1–5 MB, Standard 2 MB (als ein Block beim Start reserviert, damit er nicht zerstückelt) |
| schon vom System belegt (WLAN, lwIP, Webserver, Puffer) | ~1,7 MB (gemessen: 6,28 MB frei, größter Block 6,16 MB) |
| Reserve | ≥ 1 MB |
| Stufe 1 im SRAM | ~128 KB wie heute |

**Weniger Speicher genügt oft:** Der Ring muss nur so groß sein wie die längste gewünschte Aufnahme. Je Aufnahme
wird außerdem nur der Teil benutzt, den die gewählte Tiefe braucht – eine Aufnahme mit 500 k Samples füllt auch
nur 500 KB, und Auslesen und Übertragen bleiben entsprechend kurz. Die Ringgröße ist eine Einstellung des Geräts
(PC: Geräteeinstellungen); was frei bleibt, steht WLAN und Webserver zur Verfügung.

| Ring | 8 Kanäle bei 20 MHz | bei 1 MHz | bei 100 kHz |
|---|---|---|---|
| 1 MB | 50 ms | 1 s | 10 s |
| 2 MB | 100 ms | 2 s | 20 s |
| 5 MB | 250 ms | 5 s | 50 s |

## 9. Protokoll (abwärtskompatibel)

Neue Befehle über die vorhandene Zusatzzeile (`0xE0 …`) bzw. neue WLAN-Zeilen; alte PC-Programme bekommen das
bisherige SUMP-Verhalten.

| Befehl | Antwort |
|---|---|
| `cap?` | Tabelle Rate → größte Tiefe (Schnell/Tief), Grenzrate des Kopierers |
| `ovw <von> <bis> <spalten>` | Übersicht |
| `raw <von> <anzahl>` | Rohdaten eines Ausschnitts (verdichtet oder roh, mit Prüfsumme) |
| `stop` | Lauf, Kopierer und Senden beenden |

## 10. Schritte

1. **Messversuch:** GDMA-Kopie SRAM → PSRAM dauerhaft bei laufender Kamera (20/40/60/80 MHz) – ergibt die
   Grenzrate. Ohne Umbau der Aufnahme.
2. **Stufe 2:** Kopierer, Folgenummern, Lückenmarke, Trigger mit Vorgeschichte aus dem PSRAM.
3. **Auslesen:** Übersicht und Ausschnitt; PC-Programm zeigt Übersicht sofort und lädt Details beim Zoomen nach.
4. **Verdichtung** und schnellere Leitung (höhere Baudrate oder Chip-USB).

Jeder Schritt wird am Gerät gemessen; die Schnell-Art muss nach jedem Schritt so schnell bleiben wie vorher.

## 11. Risiken

- PSRAM teilen sich Kopierer, CPU-Cache und WLAN: die Grenzrate wird unter Last gemessen, nicht im Leerlauf.
- Cache und DMA: Bevor die CPU im PSRAM liest (Übersicht, Verdichtung), Cache abgleichen (`esp_cache_msync`).
- Blockgrenzen: Die Trigger-Suche muss über zwei Blöcke hinweg funktionieren.

## 12. Messergebnis (Schritt 1)

Befehl über USB: `0xE0 membench [burst]` (`firmware/main/la_membench.c`). Kopiert 16 MB in 4-KB-Blöcken per GDMA
vom SRAM in einen 2-MB-PSRAM-Ring, im Leerlauf und bei laufender Erfassung (8 Kanäle). Jede Kopie geprüft.

| Kopierart | Leerlauf | Erfassung 10 MHz | 20 MHz | 40 MHz | 80 MHz |
|---|---|---|---|---|---|
| GDMA, Burst 16 Byte | 32 MB/s | 32 | 32 | 32 | 32 |
| GDMA, Burst 32 Byte | 44 MB/s | 44 | 43 | 41 | 39,5 |
| **GDMA, Burst 64 Byte** | **44 MB/s** | **47** | **48** | **44–48** | **47–48** |
| CPU `memcpy` (Vergleich) | 34 MB/s | – | – | 33 (bei 40 MHz) | – |

Folgerung: Tief-Modus bis **32 MHz bei 8 Kanälen**, bis **16 MHz bei 16 Kanälen** (30 % Reserve). Die laufende
Erfassung bremst den Kopierer nicht; die CPU kopiert nicht (langsamer und blockiert einen Kern). Noch zu messen:
WLAN unter Last während des Kopierens. Ausführlich: [en/memory-architecture.md](en/memory-architecture.md).

## 13. Schritt 2: gebaut und gemessen

Stufe 2 läuft am Board: kleiner SRAM-Ring (28 Blöcke), Kopierer per GDMA in einen 2-MB-PSRAM-Ring (528 Blöcke),
Folgenummer je Block, Lücken werden gezählt und lassen die Aufnahme scheitern statt falsche Daten zu liefern.
Trigger mit Vorgeschichte aus dem PSRAM, auf das Sample genau. Das PC-Programm bietet die großen Tiefen noch
nicht an (Schritt 3).

Wichtigster Befund: Der Blockzähler der GDMA läuft **zwei** Blöcke voraus. Die Daten der letzten zwei gezählten
Blöcke sind noch nicht fertig. Mit nur einem Block Abstand gab es seltene falsche Samples (alte Daten der vorigen
Runde), auch in der Schnell-Art: bei 50 MHz fand jede dritte kurze Aufnahme den Trigger nicht.

Messung mit `0xE0 deep …` (`firmware/main/la_deeptest.c`): 8 Kanäle bei 1/10/20/32 MHz bis 2.070.000 Samples und
16 Kanäle bei 16 MHz bis 1.035.000 Samples, Vorlauf 5–97 %, intern und über Draht: 0 Fehler, Trigger genau, keine
Lücke. Schnell-Art: 30 von 30 Aufnahmen bei 50 MHz, über die PC-Bibliothek 37–38 Bilder in 3 s (vorher 34–37).
Abbrechen: 10 × ohne Restdaten, Speicher unverändert. Einzelheiten: [en/memory-architecture.md](en/memory-architecture.md),
Abschnitt 13.

## 14. Testsignale und Entwicklermodus (ESP32-S3)

Nur im Entwicklermodus (gespeichert im NVS, `0xE0 dev 0|1`, startet neu; Grundwert jetzt an) gibt die Firmware
Testsignale auf freien Pins aus. D0–D7 bleiben reine Eingänge.

| Signal | GPIO |
|---|---|
| I²C SDA / SCL | 1 / 2 |
| SPI SCLK / MOSI / CS | 42 / 41 / 39 |
| PWM 1 kHz | 38 |
| UART TX 115200 | 47 |

Die Trägerplatine führt diese Pins nicht heraus; mit einem Draht auf einen Kanal legen. Später schaltet das
PC-Programm den Modus durch mehrmaliges Klicken auf die Firmware-Version.
