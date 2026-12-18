# Status of the PC interface

**English** · [Deutsch](../stand.md)

As of version 0.1.1.

## Done
- Solution `pc/Esp32LogicAnalyzer.slnx`: core (`LogicAnalyzer.Core`), app (`Esp32LogicAnalyzer`, WPF), tests (xUnit, 77 passing)
- Devices: demo, SUMP over COM, websocket over Wi-Fi
- View with ruler, zoom, panning, cursors, trigger marker, decoder rows
- UART, I²C and SPI decoders; channels are suggested by name when adding one
- Save/load `.lacap`, VCD export
- Start options for demos and images: `--demo`, `--view from to`, `--cursor a b`, `--snapshot image.png` (seconds), `--run --wait s` (image from a live run after s seconds), `--select a b`, `--trigger-text`/`--trigger-hex`, `--export-vcd file.vcd`
- README images generated from `--demo` and real captures (`docs/images/`)
- Finds the device on the COM port by itself (SUMP ID “1ALS”, from firmware 0.2 with name, serial number and version) and searches for it in Wi-Fi
- Set up the ESP32-S3's Wi-Fi over USB; over USB it switches its Wi-Fi off; dimmed status LED with one colour per mode
- Operation like an oscilloscope: mode Auto/Normal/Single, trigger position (0–90 % before the trigger), trigger line, Autoscale, zooming/panning while running, time base with time/div (10 divisions, 1-2-5), a capture every 5 s, a dot on the trace when the signal is unchanged, run indicator
- Trigger on a character sequence (text or hex); on the ordinary ESP32 the firmware triggers by itself. Characters can be taken from the UART packet
- Zooming out beyond the capture makes it longer; lost bytes are noticed after 1 s and the capture is repeated
- Samples before the trigger in the firmware (ordinary ESP32): circular DMA, find the edge in the data, cut out the window; checked on the board at 0/10/50/90 %
- Automatic detection of UART (channel, baud rate), I²C (SCL/SDA) and SPI (CLK/MOSI/MISO/CS, mode); single pins can be fixed; a search for lines with long pauses sets the trigger by itself
- Light interface: channel flags, tinted traces with the area below high filled, a header per decoder, two-row toolbar
- Firmware profile `esp32-4mb` for the ordinary ESP32 with built-in test signals (GPIO23 UART, GPIO22 clock), switched off with `CONFIG_LA_TESTSIGNAL=n`
- Release 0.1.1 with an installer for Windows
- ESP32-S3: deep mode (stage 2 of the memory concept) with a 2 MB PSRAM ring, up to 2 million samples with pre-trigger, tested on the board
- ESP32-S3: read-out on request (step 3): the capture stays in the device, the PC shows the overview at once and loads the data in blocks with CRC-32; memory up to 2 M, time/div up to 2 s; tested on the board
- ESP32-S3: test signals I²C/SPI/PWM/UART on free pins in developer mode (stored in the device, `dev 0|1`)

## Open
1. ~~Comparison with the original~~: done ([evidence.md](evidence.md)). Same decoder results; remaining differences are listed as F-ANS-007 and F-DEK-007 (later).
2. **Test on the board:** ordinary ESP32 over USB done (COM search, capture, UART detection, continuous run, still image). ESP32-S3 (firmware 0.2.0) first tests over USB and Wi-Fi done (identity, search, capture over Wi-Fi). Open: running on a power bank, Wi-Fi dialog by hand.
   Known: in one triggered capture the first characters were garbled; not investigated yet.
3. ~~Installer~~: done (`tools/build_installer.ps1`, `packaging/`). Silent installation, start and uninstallation tested; file association and start menu are removed cleanly. The wizard pages still need to be clicked through by hand.
4. Go through the operation with the mouse once by hand (mouse wheel zoom, decoder dialog, marking characters, right-click menu); checked so far: start with the demo device, zoom/cursors through start options.
5. Later: more decoders, bit and transfer rows (F-DEK-007), Quad SPI, cursor times in the ruler (F-ANS-007), CSV export, `.sr` import.

## Next step
Flash and test the ESP32-S3. Note: PulseView on Windows needs the Visual C++ 2010 runtime x64 (`MSVCR100.dll`).
