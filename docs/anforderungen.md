# Anforderungen – PC-Oberfläche „Esp32 LogicAnalyzer“

[English](en/requirements.md) · **Deutsch**

Nachbau einer Logic-Analyzer-Oberfläche nach den Clean-Room-Regeln: Vorbild ist PulseView aus dem
sigrok-Projekt, untersucht wird nur, was ein Nutzer sieht (Doku, Bedienung). Kein Code und keine
Grafiken des Vorbilds im Repo.

Status: **D** = aus Doku, **O** = am Original geprüft, **G** = geschätzt, **V** = Verbesserung.
Priorität: **jetzt** = Version 1, **später** = danach.

## Gerät und Verbindung (GER)

| Nr. | Anforderung | Prüfkriterium | Status | Prio |
|---|---|---|---|---|
| F-GER-001 | Geräteauswahl in der Werkzeugleiste: Demo-Gerät, jeder COM-Port, WLAN-Adresse | Liste zeigt „Demo“ und alle COM-Ports; Eingabe einer IP möglich | D | jetzt |
| F-GER-002 | SUMP über COM (921600 Baud, 8N1): Reset, Kennung `1ALS`, Metadaten lesen (Name, Speicher, max. Rate, Kanäle) | Test mit simuliertem Gerät liefert Name „ESP32“ und Kanalzahl | D | jetzt |
| F-GER-003 | WLAN über Websocket `ws://<adresse>/la/ws`: Einstellungen senden, `endcfg`, Rohdaten empfangen | Test der Nachrichten und des Entpackens (4/8/16 Kanäle) | V | jetzt |
| F-GER-005 | Kennung über USB: Befehl `0xE0 info` liefert Name, Seriennummer, Firmware-Version; App zeigt sie in der Geräteliste und unten rechts | Test mit nachgebildetem Gerät; am Board „COM18 – ESP32-LA-600D“ | D | jetzt |
| F-GER-006 | ESP32 im WLAN selbst finden (UDP-Port 48890, Rundruf und jede Adresse des eigenen Netzes) | Gerät erscheint als „ESP32-LA-xxxx (WLAN)“ | D | jetzt |
| F-GER-007 | WLAN des ESP32 über USB einrichten (Netze suchen, Passwort, speichern, vergessen); über USB schaltet er sein WLAN ab | Test der Befehle; am Board Suche, Speichern, Neustart, Verbindung | D | jetzt |
| F-GER-004 | Demo-Gerät mit erzeugten Signalen (UART, I²C, SPI, Takte) ohne Hardware | Aufnahme im Demo-Gerät zeigt alle Kanäle | V | jetzt |

## Aufnahme (AUF)

| Nr. | Anforderung | Prüfkriterium | Status | Prio |
|---|---|---|---|---|
| F-AUF-001 | Auswahl Sampleanzahl (Liste, z. B. 1k … 8M) | Auswahl wird an das Gerät geschickt | D | jetzt |
| F-AUF-002 | Auswahl Abtastrate (Liste, begrenzt durch Gerät) | Liste endet bei der max. Rate aus den Metadaten | D | jetzt |
| F-AUF-003 | Start/Stopp-Knopf, Fortschritt in der Statuszeile | Während der Aufnahme ist der Knopf „Stopp“ | D | jetzt |
| F-AUF-004 | Trigger auf einen Kanal: steigende oder fallende Flanke, Triggerzeitpunkt als Markierung | SUMP-Maske und -Wert stimmen; Markierung sichtbar | D | jetzt |
| F-AUF-005 | Kanäle umbenennen und ein-/ausblenden | Name erscheint links an der Spur | O | jetzt |
| F-AUF-006 | Hold-off wie am Oszilloskop: nach einer Flanke so lange nicht auslösen (aus, 100 µs … 1 s) | Bei Paketen beginnt jedes Bild am Paketanfang, wenn Paket < Hold-off < Abstand der Pakete | V | jetzt |

## Ansicht (ANS)

| Nr. | Anforderung | Prüfkriterium | Status | Prio |
|---|---|---|---|---|
| F-ANS-001 | Kanalspuren untereinander, Kanalname links, Farbmarke je Kanal | 8 bzw. 16 Spuren sichtbar | O | jetzt |
| F-ANS-002 | Zeitlineal oben mit Einheiten (s, ms, µs, ns) | Beschriftung passt zur Zoomstufe | O | jetzt |
| F-ANS-003 | Zoomen mit Mausrad an der Mausposition, Knöpfe Vergrößern/Verkleinern/Alles | Punkt unter der Maus bleibt stehen | O | jetzt |
| F-ANS-004 | Verschieben durch Ziehen und mit Bildlaufleiste | Ansicht folgt der Maus | O | jetzt |
| F-ANS-005 | Zwei Cursor mit Zeitdifferenz und Frequenz | Δt und 1/Δt in der Statuszeile | O | jetzt |
| F-ANS-006 | Flüssig bei 1 Mio. Samples und mehr | Neuzeichnen < 50 ms bei 1M Samples, 16 Kanälen | V | jetzt |
| F-ANS-007 | Cursorzeiten zusätzlich als Marken im Zeitlineal | Zeit von A und B am Lineal ablesbar | O | jetzt |
| F-ANS-008 | Helle oder dunkle Oberfläche (Standard hell), auch wie Windows, sechs Farbthemen; Umschalten im Betrieb | Alle Teile (Leisten, Ansicht, Listen, Menüs, Dialoge, Titelleiste) passen; nichts verschiebt sich | V | jetzt |

## Dekoder (DEK)

| Nr. | Anforderung | Prüfkriterium | Status | Prio |
|---|---|---|---|---|
| F-DEK-001 | Dekoder hinzufügen und entfernen, Kanäle und Optionen im Dialog | Dekoderzeile erscheint unter den Spuren | O | jetzt |
| F-DEK-002 | UART: Baudrate, Datenbits, Parität, Stoppbits, Ruhepegel | Test dekodiert „Hallo“ fehlerfrei | O | jetzt |
| F-DEK-003 | I²C: Start, Stopp, Adresse mit R/W, ACK/NACK, Datenbytes | Test dekodiert Schreibzugriff auf 0x3C | O | jetzt |
| F-DEK-004 | SPI: CLK, MOSI, MISO, CS (optional), Modus 0–3, MSB/LSB zuerst | Test dekodiert MOSI- und MISO-Bytes | O | jetzt |
| F-DEK-005 | Weitere Dekoder (1-Wire, CAN, WS2812 …) | 1-Wire und WS2812 dekodiert und erkannt | D | jetzt (1-Wire, WS2812), CAN später |
| F-DEK-006 | Beim Hinzufügen Kanäle nach Namen vorschlagen (z. B. „SCK“ → CLK, „UART TX“ → RX, „CS“ → CS) | Demo: alle drei Dekoder ohne Nacharbeit richtig zugeordnet | O | jetzt |
| F-DEK-007 | Zusätzliche Dekoderzeilen für Einzelbits und ganze Übertragungen (z. B. SPI „FF EF 40“ je CS-Rahmen), Start/Stopp/ACK als eigene Marken | Bitzeile zeigt 8 Bits je Byte | O | jetzt |

## Dateien (DAT)

| Nr. | Anforderung | Prüfkriterium | Status | Prio |
|---|---|---|---|---|
| F-DAT-001 | Aufnahme speichern und laden (eigenes Format `.lacap`, mit Dekodern) | Laden ergibt dieselben Samples und Dekoder | V | jetzt |
| F-DAT-002 | Export als VCD | Datei ist gültiges VCD mit allen Kanälen | O | jetzt |
| F-DAT-003 | Import `.sr` (sigrok-Sitzung, Version 1 und 2), Speichern als `.sr`, CSV-Export | Kanalnamen, Abtastrate und Samples kommen gleich an; ausgeschaltete Kanäle bleiben aus | D | jetzt |
| F-DAT-004 | Export als JSON und HTML-Seite: im Browser Kanäle wählen, scrollen, zoomen und messen; die Seite liest JSON-Dateien | Seite öffnet ohne Internet, zeigt alle Kanäle und Dekoderzeilen, misst Breite und Periode | V | jetzt |
