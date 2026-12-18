# Offene Fragen

[English](en/open-questions.md) · **Deutsch**

| Frage | Bedeutung | Was klärt sie | Annahme bis dahin |
|---|---|---|---|
| Welche Tastenkürzel hat das Vorbild? | gering | Bedienung am Original (beim Vergleich nicht geprüft) | Leertaste = Start/Stopp, Strg+O/S, +/- = Zoom |
| Wie schnell geht das Auslesen über WLAN, und stört der Kopierer des Tief-Modus das WLAN? | mittel | Test am Board unter Last | WLAN reicht für Übersicht und Ausschnitte; ganze lange Aufnahmen vorerst über USB |
| Schafft eine andere USB-Brücke (z. B. CH340 am normalen ESP32) die 2 Mbaud beim Auslesen? | gering | Test am Board | Der PC prüft es per Handschlag und bleibt sonst bei 921600 Baud |

Geklärt:
- Aussehen des Vorbilds bei gleicher Aufnahme, siehe `nachweise.md`, Abschnitt „Vergleich mit dem Vorbild“.
- Die SUMP-Befehle 0x82/0xC2 verträgt die Firmware (bei jeder Aufnahme gesendet, am Board geprüft).
- Übertragung über USB: 921600 Baud ≈ 89 KB/s, 140 k Samples ≈ 1,6 s. Lange Aufnahmen gehen seit Schritt 4 verdichtet und mit 2 Mbaud (190 KB/s) über die Leitung.
- Websocket: Die App schickt nach dem Verbinden `clrdiv` und liest die Einstellungen; Aufnahmen über WLAN laufen.
- Mit „25 MHz“ tastet der ESP32-S3 in Wahrheit mit 26,67 MHz ab (Takt 160 MHz / 6); das Gerät meldet die echte Rate, die App rechnet damit.
