# Offene Fragen

| Frage | Bedeutung | Was klärt sie | Annahme bis dahin |
|---|---|---|---|
| Wie sieht das Vorbild bei gleicher Aufnahme genau aus (Abstände, Farben, Spurhöhe)? | mittel | PulseView installieren, gleiche VCD-Datei in beiden öffnen | Eigene, ruhige Gestaltung mit dunklem Hintergrund |
| Welche Tastenkürzel hat das Vorbild? | gering | Bedienung am Original | Leertaste = Start/Stopp, Strg+O/S, +/- = Zoom |
| Verträgt der ESP32 die SUMP-Befehle 0x82/0xC2 ohne Fehler? | hoch | Test am Board | Firmware liest sie und ignoriert sie (Quelltext der Komponente) |
| Wie lange dauert die Übertragung von 140k Samples über 921600 Baud bzw. WLAN? | mittel | Test am Board | ca. 1,5 s über COM bei 8 Kanälen |
| Sendet der ESP32 nach dem Websocket-Verbinden die Einstellungen selbst oder erst nach `clrdiv`? | mittel | Test am Board | App schickt `clrdiv` und liest, was kommt |
