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
| `cap?` | Tabelle Rate → größte Tiefe (Schnell/Tief), Grenzrate des Kopierers (gebaut als `cap`, Abschnitt 15) |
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
Testsignale auf freien Pins aus. D0–D7 bleiben reine Eingänge, mit internem Pull-down (etwa 45 kΩ): offen gemessen am S3 0 Flanken in 2 s, vorher 50-Hz-Brummen.

| Signal | GPIO |
|---|---|
| I²C SDA / SCL | 1 / 2 (100 kHz, alle 50 ms Adresse 0x3C mit 0x00 und Zähler; per GPIO erzeugt, ACK nachgebildet) |
| SPI SCLK / MOSI / CS | 42 / 41 / 39 |
| PWM 1 kHz | 38 |
| UART TX 115200 | 47 |

Die Trägerplatine führt diese Pins nicht heraus; mit einem Draht auf einen Kanal legen. Später schaltet das
PC-Programm den Modus durch mehrmaliges Klicken auf die Firmware-Version.

## 15. Schritt 3: Auslesen auf Abruf – gebaut und gemessen

Die Befehle aus Abschnitt 9 heißen im Gerät so (Erweiterungszeile `0xE0 … \n`, Antwort `LA:{json}\n`, bei Daten folgen
genau `len` Byte):

| Befehl | Antwort |
|---|---|
| `cap` | `readout`, schneller Speicher (`fast8`/`fast16`), Tief-Modus (`deep`, `deep8`/`deep16`, `rate8`/`rate16`), Nummer der gehaltenen Aufnahme (`held`) |
| `hold <samples> <vorlauf> <wartezeit_ms>` | vor dem SUMP-Arm: die nächste Aufnahme meldet sich mit `{"done":1,"held":0/1,"id","n","rate","ch","pre"}` bzw. `{"done":0}` (kein Trigger, Abbruch) oder `{"done":0,"err":…}` (nicht gestartet). Vorlauf auch über 262 k Samples, Wartezeit = Trigger + Aufnahmedauer |
| `ovw <id> <von> <anzahl> <spalten>` | Übersicht: je Spalte Wert am Anfang und Wechselmaske, Kopf mit `len` und `crc` |
| `raw <id> <von> <anzahl> [1]` | Samples vorwärts, höchstens 1 MB (Schritt 3: 256 KB); mit `1` als Lauflänge (Abschnitt 16), Kopf mit `len` und `crc` (CRC-32 wie zlib) |

Liegt die Aufnahme im PSRAM-Ring (`held:1`), bleibt sie dort, bis eine neue Tief-Aufnahme den Ring beschreibt (Nummer
`logic_analyzer_deep_generation`); `ovw`/`raw` mit veralteter `id` bekommen `{"error":"range"}`. Eine schnelle
Aufnahme (`held:0`) schickt ihre Daten wie bei SUMP direkt nach der Kopfzeile. Der Abbruch (SUMP-Reset) wirkt wie
bisher; `raw` holt der PC in Stücken zu 32 KB (~0,4 s), so dass Stopp jederzeit schnell wirkt. Ältere PC-Programme
merken nichts davon (die Kennung bleibt `0.04-text-pre`).

PC-Programm: ab Firmware mit `cap` bietet es Speicher bis 2 M und Zeit/Feld bis 2 s an. Über den schnellen Speicher
hinaus wählt es höchstens die Grenzrate des Tief-Modus; über USB sind das 25 MHz, weil SUMP 100 MHz nur ganzzahlig
teilt (100/3 = 33 MHz liegt über 32 MHz). Es zeigt zuerst die Übersicht (4096 Spalten, links oben „Übersicht“, ohne
Dekoder) und lädt dann die Daten; ein Stück mit falscher Prüfsumme wird einzeln neu geholt.

Gemessen am ESP32-S3 (Draht GPIO38 → D7 mit 1 kHz, GPIO47 → D0):

| Aufnahme | Übersicht da | ganz da | Ergebnis |
|---|---|---|---|
| 2 M bei 1 MHz, Vorlauf 1 M | nach 2,3 s (2 s Aufnahme + 0,2 s) | nach 24 s (89 KB/s) | 3999 Flanken, Trigger genau, Übersicht = eigene Rechnung |
| 1 M bei 25 MHz, Vorlauf 100 k | 0,2 s | 11 s | Trigger genau |
| 2,07 M bei 20 MHz, Vorlauf 2 M | – | – | Trigger genau |
| 500 k bei 100 kHz (5 s) | 5,3 s | 11 s | Trigger genau |

Außerdem: ohne Trigger, Abbruch beim Warten (0,01 s), Zeitablauf (0,8 s), zu schnell für den Tief-Modus (abgelehnt),
veraltete Nummer (abgelehnt). Die schnelle Art bleibt gleich schnell (50 MHz: 38 Bilder in 3 s).

Im Dauerlauf (Auto/Normal) lädt jede lange Aufnahme ganz; seit Schritt 4 (Abschnitt 16) dauert das meist 1–3 s.

## 16. Schritt 4: schneller auslesen – umgesetzt und gemessen

Zwei Hebel, beide nur beim Auslesen langer Aufnahmen (die schnelle Art bleibt unverändert):

1. **Lauflänge je Stück.** `raw <id> <von> <anzahl> 1` schickt die Samples als Folge „Wert, Anzahl“: der Wert mit
   1 oder 2 Byte, die Anzahl gleicher Samples als LEB128 (7 Bit je Byte, das höchste Bit heißt „es folgt noch ein
   Byte“). Wäre das größer als roh, schickt die Firmware das Stück roh. Die Kopfzeile sagt es mit `"rle":0|1`; die
   CRC-32 gilt immer für die ausgepackten Samples. Der PC macht die Stücke so groß, dass je Stück etwa gleich viele
   Bytes über die Leitung gehen (höchstens 1 MB Samples) – ein Stopp wirkt also weiter schnell.
2. **Schnellere Leitung.** `baud <n>` (115200–5000000, 0 = Grundeinstellung 921600) antwortet noch mit der alten
   Baudrate und schaltet dann um. Erst wenn der PC auf der neuen Baudrate `0xE0 ok\n` schickt und „ok“ zurückkommt,
   gilt sie (Handschlag, 0,5 s Zeit). Auf der schnellen Leitung führt die Firmware nur Erweiterungszeilen aus;
   verstümmelte Bytes, ein SUMP-Reset oder 3 s Ruhe schalten sie auf 921600 zurück. Der PC schaltet nur für das
   Auslesen um und danach zurück; geht etwas schief, bleibt er in dieser Verbindung bei 921600.

`cap` meldet `"readout":2` und `"baudmax"`. Firmware mit `"readout":1` wird weiter roh mit 921600 gelesen.

Gemessen am ESP32-S3 (CH343-Brücke, Draht GPIO38 → D7 mit 1 kHz, GPIO47 → D0 mit UART):

| Baudrate | Ergebnis |
|---|---|
| 2 Mbaud | fehlerfrei, roh 190 KB/s (921600: 89 KB/s) |
| 3 Mbaud | Handschlag klappt, längere Daten kommen verstümmelt an → nicht genutzt |

| Aufnahme | ganz da (Schritt 3) | ganz da (Schritt 4) | Prüfung |
|---|---|---|---|
| 2 M bei 1 MHz, Vorlauf 1 M | 24 s | 2,6 s (Übersicht 2,3 s) | 3999 Flanken, Periode ±0, Trigger genau |
| 2 M bei 4 MHz, Vorlauf 1 M | – | 1,1 s | Periode ±0, Trigger genau |
| 2 M bei 25 MHz, Vorlauf 200 k | ≈ 22 s | 0,6 s | Trigger genau; 471 Byte über die Leitung |
| 1 M bei 2 MHz | – | 0,9 s | Periode ±0, Trigger genau |

Verdichtet und roh ausgelesen ergeben dieselben Daten (bei 10, 20 und 25 MHz verglichen). Abbruch gezielt geprüft,
je 3×: sobald die Übersicht da ist und nach dem ersten Stück auf 2 Mbaud. Danach waren eine schnelle Aufnahme und eine
lange (2 M bei 1 MHz: Trigger genau, Periode ±0) jedes Mal sauber. Die Umschaltung selbst lässt sich nicht abbrechen
(höchstens 1–2 s), damit PC und Gerät nie auf verschiedenen Baudraten stehen bleiben.
Gilt bei 25 MHz: Der S3 tastet in Wahrheit mit 26,67 MHz ab (160 MHz / 6), darum 26 666 statt 25 000 Samples je
Periode; das Gerät meldet die echte Rate.

Grenze: Ein Signal, das sich bei fast jedem Sample ändert, wird nicht kleiner; es geht roh mit 190 KB/s
(2 M Samples ≈ 11 s). Noch offen: Auslesen über WLAN. Den sichtbaren Ausschnitt zuerst laden: Abschnitt 17.

## 17. Sichtbarer Ausschnitt zuerst

Solange eine lange Aufnahme lädt, steht die grobe Übersicht (4096 Spalten). Zoomt man hinein, reicht sie nicht mehr:
Pulse erscheinen zu breit oder an falscher Stelle. Darum fragt der PC vor jedem Stück, was gerade zu sehen ist
(Anteil der Aufnahme und Spalten = doppelte Bildbreite in Pixeln), und holt genau diesen Teil zuerst:

- bis zu so vielen Samples wie Spalten: roh (`raw`),
- sonst als Übersicht nur dieses Ausschnitts (`ovw <id> <von> <anzahl> <spalten>`, höchstens 8192 Spalten, etwa
  5 KB). Sie sieht gleich aus wie die Rohdaten, weil jede Spalte Wert und Wechselmaske trägt.

Die Ansicht legt den feinen Ausschnitt über die Übersicht; außerhalb bleibt die Übersicht. Danach kommen die Stücke
ab dem sichtbaren Teil, erst nach rechts, dann nach links. Am Ende ist die Aufnahme trotzdem ganz da, denn Dekoder,
Speichern und Export brauchen alles. Die Firmware bleibt unverändert. Ohne Zoom (die Übersicht reicht) und im
Dauerlauf nach dem ersten Bild ändert sich nichts.

Gemessen am ESP32-S3, 2 M bei 1 MHz (Übersicht nach 2,25 s):

| sichtbar | Ausschnitt da | Prüfung |
|---|---|---|
| 0,2 ms | 2,28 s | roh, 200 Samples, 0 falsch |
| 4 ms | 2,30 s | fein, D7-Flanken 7 von 7 |
| 100 ms | 2,32 s | fein, D7-Flanken 199 von 199 |
| 8 µs bei 25 MHz | 0,33 s (Übersicht 0,30 s) | roh, 0 falsch |

Mit dem ruhigen Prüfsignal ist die ganze Aufnahme 0,4 s nach der Übersicht da; spürbar wird der Vorrang bei
dichten Signalen (roh bis etwa 11 s). Ein dichtes Signal war beim Messen nicht angeschlossen.

## 18. Ringgröße 1–5 MB

Der PSRAM-Ring ist beim Start 2 MB groß. `cap` meldet zusätzlich `deepmax8`/`deepmax16` (größte Aufnahme beim
größten Ring, 5 MB) und `ring` (aktuelle Größe in Byte). Wählt man mehr Speicher, als der aktuelle Ring fasst,
schickt der PC vor der Aufnahme `ring <MB>` (1–5); die Firmware gibt den alten Ring frei und legt den neuen an
(nur wenn nichts aufnimmt; gehaltene Aufnahme gilt danach nicht mehr; klappt es nicht, bleibt 2 MB). Der größere
Ring bleibt bis zum Neustart. Die Speicher-Auswahl der App bietet damit auch 5 M an.

Gemessen am ESP32-S3: 5 M bei 1 MHz (Vorlauf 2,5 M) ganz da nach 6,5 s, bei 4 MHz (Vorlauf 4,5 M) 2,6 s, bei
25 MHz 1,5 s; jeweils Trigger genau, Periode ±0. Danach 2 M und die schnelle Aufnahme unverändert.
