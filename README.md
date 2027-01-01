# Esp32_LogicAnalyzer

**English** · [Deutsch](README.de.md)

Turns an ESP32 into a logic analyzer. The Windows app captures 8 digital signals, shows them as waveforms and decodes UART, I²C and SPI. An ordinary ESP32 over USB is enough; the ESP32-S3 also works over Wi-Fi and captures longer.

![The app with a demo capture and three decoders](docs/images/window-overview.png)

![I²C zoomed in](docs/images/window-i2c.png)

## Key points

- Up to 40 MHz with the ESP32, up to 80 MHz and 5 million samples with the ESP32-S3
- Trigger on edges, text or hex, with samples before the trigger
- Measure with two cursors, export as an HTML page
- Seventeen color themes, each light and dark
- Finds the board by itself and updates its firmware

## Install

1. Get `Esp32LogicAnalyzer-Setup-<version>.exe` from the [latest release](https://github.com/wikischwemler-ops/Esp32_LogicAnalyzer/releases/latest), no administrator rights needed.
2. Without hardware choose "Demo" and press **Start**.
3. For real signals flash the firmware onto an ESP32, see the [manual](docs/en/manual.md).

> **3.3 V only:** the inputs do not tolerate 5 V. For 5 V signals put a 74LVC245 at 3.3 V in front.

Operation, pins, firmware and build: [manual](docs/en/manual.md). The firmware is based on [ok-home/logic_analyzer](https://github.com/ok-home/logic_analyzer). License: [MIT](LICENSE).
