# Open questions

**English** · [Deutsch](../offene-fragen.md)

| Question | Importance | What will answer it | Assumption until then |
|---|---|---|---|
| Which keyboard shortcuts does the original have? | low | Using the original (not checked in the comparison) | Space = start/stop, Ctrl+O/S, +/− = zoom |
| How fast is read-out over Wi-Fi, and does the deep-mode copier disturb Wi-Fi? | medium | Test on the board under load | Wi-Fi is enough for the overview and windows; complete long captures over USB for now |
| Does another USB bridge (e.g. the CH340 of the ordinary ESP32) manage 2 Mbaud for read-out? | low | Test on the board | The PC checks it with a handshake and otherwise stays at 921600 baud |

Settled:
- How the original looks with the same capture, see [evidence.md](evidence.md), section “Comparison with the original”.
- The firmware accepts the SUMP commands 0x82/0xC2 (sent with every capture, tested on the board).
- Transfer over USB: 921600 baud ≈ 89 KB/s, 140 k samples ≈ 1.6 s. Since step 4, long captures go over the link compressed and at 2 Mbaud (190 KB/s).
- Websocket: after connecting the app sends `clrdiv` and reads the settings; captures over Wi-Fi work.
- At “25 MHz” the ESP32-S3 actually samples at 26.67 MHz (clock 160 MHz / 6); the device reports the real rate and the app uses it.
