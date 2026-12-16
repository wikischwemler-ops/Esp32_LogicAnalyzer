# Offene Fragen

[English](en/open-questions.md) · **Deutsch**

| Frage | Bedeutung | Was klärt sie | Annahme bis dahin |
|---|---|---|---|
| Welche Tastenkürzel hat das Vorbild? | gering | Bedienung am Original (beim Vergleich am 14.12.2026 nicht geprüft) | Leertaste = Start/Stopp, Strg+O/S, +/- = Zoom |
| Verträgt der ESP32 die SUMP-Befehle 0x82/0xC2 ohne Fehler? | hoch | Test am Board | Firmware liest sie und ignoriert sie (Quelltext der Komponente) |
| Wie lange dauert die Übertragung von 140k Samples über 921600 Baud bzw. WLAN? | mittel | Test am Board | ca. 1,5 s über COM bei 8 Kanälen |
| Sendet der ESP32 nach dem Websocket-Verbinden die Einstellungen selbst oder erst nach `clrdiv`? | mittel | Test am Board | App schickt `clrdiv` und liest, was kommt |

Geklärt am 14.12.2026: Aussehen des Vorbilds bei gleicher Aufnahme, siehe `nachweise.md`, Abschnitt „Vergleich mit dem Vorbild“.
