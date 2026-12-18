# Vorgabe: Bedienung wie am Oszilloskop (8 Kanäle D0–D7)

Zusammenfassung der Wünsche des Nutzers für die PC-Oberfläche. Rein digital: keine Spannungsachse, kein
Trigger-Pegel, nur 0 und 1 über der Zeit. Die Punkte werden Schritt für Schritt umgesetzt (Reihenfolge unten).

## A. Ablauf und Stabilität

1. **COM-Port nicht überlasten:** Zwischen den Aufnahmen bleibt die Leitung frei, Befehle (Stopp, Umstellen)
   kommen sofort durch.
2. **Run / Stop / Reset zuverlässig:** Stopp wirkt sofort, das Programm hängt nie, Start geht danach wieder –
   beliebig oft. Reset setzt Single zurück.

## B. Bildschirm

3. **Statusleiste oben:** links Zustand `AUTO` / `WAIT` / `TRIG'D` / `STOP` als farbiges Feld mit Blitz und
   Zähler `Acq: 142`; Mitte `Trigger: D0 ↑ | Pre: 20 %`; rechts `Timebase: 100 µs/div`. Feste Breiten, nichts
   springt.
4. **Signalfläche (ca. 75 % Breite):** 10 senkrechte Rasterlinien, keine waagrechten, nur feine Trennlinien
   zwischen den Spuren.
5. **Spuren:** Name links, kleine Aktivitätsanzeige bei Flanken; Kanäle ohne Wechsel abgedunkelt mit `LOW`/`HIGH`.
6. **Seitenmenü rechts (ca. 25 %):** Autoscale groß oben, Zeitbasis +/−, Trigger-Kanal, Flanke ↑ ↓ ↕,
   Modus Auto / Normal / Single, Run / Stop / Reset.
7. **Aussehen umschaltbar:** hell und dunkel (dunkel: Hintergrund `#111111`, Raster `#2a2a2a`); die Wahl bleibt.
8. **Zeitachse unten** mit Zeitwerten, 0 am Trigger, Dreieck bei 0.

## C. Trigger und Zeit

9. **Zeitbasis steht still**, solange Run läuft.
10. **Trigger-Linie t = 0:** durchgehend, orange/gelb, Griff oben, auf das Sample genau auf der Flanke.
    Standard 20 %, ziehbar 5–95 %; der Wert gilt für die nächste Aufnahme und bleibt.
11. **Ringspeicher** im Gerät: `FILL_PRE` → `WAIT_TRIGGER` → `FILL_POST`; links von t = 0 ist nie leer.
12. **Modi:** Auto läuft immer (ohne Flanke freier Lauf); Normal zeigt nur bei Flanke ein neues Bild, sonst
    bleibt das letzte stehen und der Zustand ist `WAIT`; Single wartet auf eine Flanke, friert ein, dann `STOP`.
13. **Flanken:** steigend, fallend und beide.
14. **Trigger-Spalte je Kanal** (↑ ↓ ↕ X) zusätzlich zum Seitenmenü; beide zeigen dasselbe.
15. **Verschieben:** Leiste unter der letzten Spur, Ziehen oder Mausrad. Die Trigger-Linie bleibt auf ihrem
    Sample und wandert mit. Bei Auto/Normal springt jede neue Aufnahme zurück auf t = 0, außer `Lock View` ist
    an (hält Ausschnitt und Zeitbasis fest).

## D. Lebt das Bild?

16. Bei jedem Trigger blitzt `TRIG'D` kurz grün; der Zähler zählt hoch. `STOP` ist eindeutig rot, der Zähler
    steht. Der laufende Punkt auf den Kennlinien entfällt.

## E. Autoscale

17. 50–100 ms frei aufnehmen, je Kanal Flanken und kürzesten Puls zählen, Trigger auf den niedrigsten aktiven
    Kanal (↑, Auto), Zeitbasis so, dass 2–4 Perioden zu sehen sind, Trigger-Linie in die Mitte.
    Ohne Signal kurz `No activity detected`.

## F. Messen und Protokolle

18. **Messung beim Darüberfahren:** Zeit, Periode, Frequenz, Duty, Pulsbreite.
19. **Kanäle benennen, gruppieren** (z. B. SPI, I²C, UART), ein- und ausblenden; dekodierte Werte in der
    Gruppenzeile; Sprung zum nächsten Ereignis. Die vorhandenen Dekoder bleiben.

## G. Testdaten

20. Eingebauter Generator: D0–D1 ruhig oder langsam, D2 Takt, D3–D4 Zähler, D5–D7 Pakete mit Pausen.

## Reihenfolge

1. Stabilität (1, 2)
2. Modi und Statusleiste (3, 12, 16)
3. Trigger-Linie und Verschieben (10, 15)
4. Autoscale (17)
5. Aussehen (4–8, 14)
6. Testdaten (20), Messen und Protokolle (18, 19)
