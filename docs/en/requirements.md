# Requirements – PC interface “Esp32_LogicAnalyzer”

**English** · [Deutsch](../anforderungen.md)

A logic analyzer interface rebuilt under clean-room rules: the model is PulseView from the sigrok project, and only what a user can see was examined (documentation, operation). The repository contains no code and no graphics of the original.

Status: **D** = from the documentation, **O** = checked against the original, **E** = estimated, **I** = improvement.
Priority: **now** = version 1, **later** = afterwards.

## Device and connection (GER)

| No. | Requirement | Acceptance criterion | Status | Prio |
|---|---|---|---|---|
| F-GER-001 | Device selection in the toolbar: demo device, every COM port, Wi-Fi address | List shows “Demo” and all COM ports; an IP address can be entered | D | now |
| F-GER-002 | SUMP over COM (921600 baud, 8N1): reset, ID `1ALS`, read metadata (name, memory, max. rate, channels) | Test with a simulated device returns the name “ESP32” and the number of channels | D | now |
| F-GER-003 | Wi-Fi over websocket `ws://<address>/la/ws`: send settings, `endcfg`, receive raw data | Test of the messages and of unpacking (4/8/16 channels) | I | now |
| F-GER-005 | Identity over USB: command `0xE0 info` returns name, serial number, firmware version; the app shows them in the device list and at the bottom right | Test with a simulated device; on the board “COM18 – ESP32-LA-600D” | D | now |
| F-GER-006 | Find the ESP32 in Wi-Fi by itself (UDP port 48890, broadcast and every address of the own network) | Device appears as “ESP32-LA-xxxx (WLAN)” | D | now |
| F-GER-007 | Set up the ESP32's Wi-Fi over USB (search networks, password, save, forget); over USB it switches its Wi-Fi off | Test of the commands; on the board search, save, restart, connect | D | now |
| F-GER-004 | Demo device with generated signals (UART, I²C, SPI, clocks), no hardware | A capture with the demo device shows all channels | I | now |

## Capture (AUF)

| No. | Requirement | Acceptance criterion | Status | Prio |
|---|---|---|---|---|
| F-AUF-001 | Select the number of samples (list, e.g. 1k … 8M) | Selection is sent to the device | D | now |
| F-AUF-002 | Select the sample rate (list, limited by the device) | List ends at the max. rate from the metadata | D | now |
| F-AUF-003 | Start/stop button, progress in the status bar | The button reads “Stop” during a capture | D | now |
| F-AUF-004 | Trigger on one channel: rising or falling edge, trigger time shown as a marker | SUMP mask and value are correct; marker visible | D | now |
| F-AUF-005 | Rename channels, show and hide them | Name appears to the left of the trace | O | now |
| F-AUF-006 | Hold-off as on an oscilloscope: do not trigger for this long after an edge (off, 100 µs … 1 s) | With packets, every screen starts at the start of a packet when packet < hold-off < gap between packets | V | now |

## View (ANS)

| No. | Requirement | Acceptance criterion | Status | Prio |
|---|---|---|---|---|
| F-ANS-001 | Channel traces stacked, channel name on the left, a colour mark per channel | 8 or 16 traces visible | O | now |
| F-ANS-002 | Time ruler at the top with units (s, ms, µs, ns) | Labels match the zoom level | O | now |
| F-ANS-003 | Zoom with the mouse wheel at the mouse position, buttons zoom in/zoom out/all | The point under the mouse stays in place | O | now |
| F-ANS-004 | Pan by dragging and with the scroll bar | View follows the mouse | O | now |
| F-ANS-005 | Two cursors with time difference and frequency | Δt and 1/Δt in the status bar | O | now |
| F-ANS-006 | Smooth with 1 million samples and more | Redraw < 50 ms with 1M samples, 16 channels | I | now |
| F-ANS-007 | Cursor times additionally as marks in the time ruler | Times of A and B can be read from the ruler | O | now |
| F-ANS-008 | Light or dark interface (light by default), also following Windows, six color themes; switch while running | All parts (toolbars, view, lists, menus, dialogs, title bar) match; nothing moves | V | now |

## Decoders (DEK)

| No. | Requirement | Acceptance criterion | Status | Prio |
|---|---|---|---|---|
| F-DEK-001 | Add and remove decoders, channels and options in a dialog | Decoder row appears below the traces | O | now |
| F-DEK-002 | UART: baud rate, data bits, parity, stop bits, idle level | Test decodes “Hallo” without errors | O | now |
| F-DEK-003 | I²C: start, stop, address with R/W, ACK/NACK, data bytes | Test decodes a write access to 0x3C | O | now |
| F-DEK-004 | SPI: CLK, MOSI, MISO, CS (optional), mode 0–3, MSB/LSB first | Test decodes MOSI and MISO bytes | O | now |
| F-DEK-005 | More decoders (1-Wire, CAN, WS2812 …) | 1-Wire and WS2812 decoded and detected | D | now (1-Wire, WS2812), CAN later |
| F-DEK-006 | Suggest channels by name when adding a decoder (e.g. “SCK” → CLK, “UART TX” → RX, “CS” → CS) | Demo: all three decoders assigned correctly without rework | O | now |
| F-DEK-007 | Additional decoder rows for single bits and whole transfers (e.g. SPI “FF EF 40” per CS frame), start/stop/ACK as separate marks | Bit row shows 8 bits per byte | O | now |

## Files (DAT)

| No. | Requirement | Acceptance criterion | Status | Prio |
|---|---|---|---|---|
| F-DAT-001 | Save and load captures (own format `.lacap`, with decoders) | Loading gives the same samples and decoders | I | now |
| F-DAT-002 | Export as VCD | File is valid VCD with all channels | O | now |
| F-DAT-003 | Import `.sr` (sigrok session, version 1 and 2), save as `.sr`, export CSV | Channel names, sample rate and samples arrive unchanged; disabled channels stay off | D | now |
| F-DAT-004 | Export as JSON and an HTML page: choose channels, scroll, zoom and measure in the browser; the page reads JSON files | Page opens without internet, shows all channels and decoder rows, measures width and period | V | now |
