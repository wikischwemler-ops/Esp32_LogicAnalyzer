# Esp32_LogicAnalyzer

[English](README.md) · **Deutsch**

Macht aus einem ESP32 einen Logic Analyzer. Die Windows-App nimmt 8 digitale Signale auf, zeigt sie als Kurven und dekodiert UART, I²C und SPI. Ein normaler ESP32 über USB genügt; der ESP32-S3 geht auch über WLAN und nimmt länger auf.

![Die App mit einer Demo-Aufnahme und drei Dekodern](docs/images/window-overview.png)

![I²C vergrößert](docs/images/window-i2c.png)

## Kurz gesagt

- Bis 40 MHz mit dem ESP32, bis 80 MHz und 5 Mio. Messpunkte mit dem ESP32-S3
- Trigger auf Flanke, Text oder Hex, mit Vorlauf
- Messen mit zwei Cursorn, Export als HTML-Seite
- Siebzehn Farbthemen, jeweils hell und dunkel
- Findet das Board selbst und aktualisiert seine Firmware

## Installation

1. `Esp32LogicAnalyzer-Setup-<Version>.exe` aus dem [neuesten Release](https://github.com/wikischwemler-ops/Esp32_LogicAnalyzer/releases/latest) laden, ohne Administratorrechte.
2. Ohne Hardware „Demo“ wählen und **Start** drücken.
3. Für echte Signale die Firmware auf einen ESP32 flashen, siehe [Handbuch](docs/handbuch.md).

> **Nur 3,3 V:** Die Eingänge vertragen keine 5 V. Für 5-V-Signale einen 74LVC245 an 3,3 V davorsetzen.

Bedienung, Pins, Firmware und Bauen: [Handbuch](docs/handbuch.md). Die Firmware beruht auf [ok-home/logic_analyzer](https://github.com/ok-home/logic_analyzer). Lizenz: [MIT](LICENSE).
