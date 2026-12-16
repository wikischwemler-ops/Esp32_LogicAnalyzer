# Open questions

**English** · [Deutsch](../offene-fragen.md)

| Question | Importance | What will answer it | Assumption until then |
|---|---|---|---|
| Which keyboard shortcuts does the original have? | low | Using the original (not checked in the comparison on 14 Dec 2026) | Space = start/stop, Ctrl+O/S, +/− = zoom |
| Does the ESP32 accept the SUMP commands 0x82/0xC2 without errors? | high | Test on the board | The firmware reads and ignores them (source code of the component) |
| How long does it take to transfer 140k samples at 921600 baud or over Wi-Fi? | medium | Test on the board | about 1.5 s over COM with 8 channels |
| Does the ESP32 send its settings by itself after the websocket connects, or only after `clrdiv`? | medium | Test on the board | The app sends `clrdiv` and reads what arrives |

Settled on 14 Dec 2026: how the original looks with the same capture, see [evidence.md](evidence.md), section “Comparison with the original”.
