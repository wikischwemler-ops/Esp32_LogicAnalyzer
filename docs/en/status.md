# Status of the PC interface

**English** · [Deutsch](../stand.md)

As of PC app 0.5.0 (latest release), firmware 0.5.0.

## Done
- Solution `pc/Esp32LogicAnalyzer.slnx`: core (`LogicAnalyzer.Core`), app (`Esp32LogicAnalyzer`, WPF), tests (xUnit, 128 passing)
- Devices: demo, SUMP over COM, websocket over Wi-Fi; over Wi-Fi also long deep-mode captures up to about 5 million samples (8 channels, up to 32 MHz): the firmware reports it with `dep00` and enlarges the ring on `drg00`; on the S3 8 of 8 captures from 0.2 to 5 million samples complete, 1.3–1.4 MB/s (5 million in 3.5–3.9 s) with 64 KB pieces instead of 2 KB
- View with ruler, zoom, panning, cursors (times also in the ruler), trigger marker, decoder rows
- UART, I²C, SPI, 1-Wire and WS2812 decoders; channels are suggested by name when adding one; bit and transfer rows on request (option “Rows”, F-DEK-007)
- Save/load `.lacap`, open and save `.sr` from sigrok/PulseView, VCD and CSV export (signals or decoded data), HTML export: JSON data and a browser page with channel selection, scrolling, zoom, cursors and pulse measurement (start option `--export-html file.html`)
- Start options for demos and images: `--demo`, `--view from to`, `--cursor a b`, `--snapshot image.png` (seconds), `--run --wait s` (image from a live run after s seconds), `--select a b`, `--trigger-text`/`--trigger-hex`, `--export-vcd file.vcd`, `--export-csv file.csv` (signals), `--export-decoded file.csv` (decoded data), `--rows alle` (decoder rows), `--show 1,2` (only these channels)
- README images generated from `--demo` and real captures (`docs/images/`)
- Finds the device on the COM port by itself (SUMP ID “1ALS”, from firmware 0.2 with name, serial number and version) and searches for it in Wi-Fi
- Set up the ESP32-S3's Wi-Fi over USB; over USB it switches its Wi-Fi off; dimmed status LED with one colour per mode
- Operation like an oscilloscope: mode Auto/Normal/Single, trigger position (0–90 % before the trigger), trigger line, Autoscale, zooming/panning while running, time base with time/div (10 divisions, 1-2-5), a capture every 5 s, a dot on the trace when the signal is unchanged, run indicator
- Trigger on a character sequence (text or hex); on the ordinary ESP32 the firmware triggers by itself. Characters can be taken from the UART packet
- Zooming out beyond the capture makes it longer; lost bytes are noticed after 1 s and the capture is repeated
- Samples before the trigger in the firmware (ordinary ESP32): circular DMA, find the edge in the data, cut out the window; checked on the board at 0/10/50/90 %
- Automatic detection of UART (channel, baud rate), I²C (SCL/SDA) and SPI (CLK/MOSI/MISO/CS, mode); single pins can be fixed; a search for lines with long pauses sets the trigger by itself
- Light or dark interface (Light by default, also Dark and System; Ctrl+Shift+L; six color themes in the Settings menu; start options `--theme light|dark|system`, `--colors graphit`): channel flags, tinted traces with the area below high filled, a header per decoder, two-row toolbar
- Firmware profile `esp32-4mb` for the ordinary ESP32 with built-in test signals (GPIO23 UART, GPIO22 clock), switched off with `CONFIG_LA_TESTSIGNAL=n`
- Release 0.5.0 with an installer for Windows that includes firmware 0.5.0 for the ESP32-S3 and ESP32 (before: 0.4.1, 0.4.0, 0.3.0, 0.2.0 and 0.1.1)
- App updater: at start the app asks GitHub for a newer release, shows it in the status line and downloads and checks (SHA-256) the setup on a click, via “Update ▾” or Ctrl+U
- Firmware update from the app through the ROM bootloader, on the “COM” socket and on the S3's native USB socket: only the app at 0x10000, checked by MD5, then the app asks the restarted ESP32 for its version; progress bar in the status line. The firmware in the installer is built without Wi-Fi credentials (`tools/build_firmware.ps1`)
- Menus “Settings ▾” (set up Wi-Fi, developer mode) and “Update ▾”; the app finds the COM port even when Wi-Fi is selected as the device
- ESP32-S3: deep mode (stage 2 of the memory concept) with a 2 MB PSRAM ring, up to 2 million samples with pre-trigger, tested on the board
- ESP32-S3: read-out on request (step 3): the capture stays in the device, the PC shows the overview at once and loads the data in blocks with CRC-32; memory up to 2 M, time/div up to 2 s; tested on the board
- ESP32-S3: faster read-out (step 4): run-length encoding per block, only when smaller, and 2 Mbaud with a handshake during the read-out; 2 million samples in 0.6–2.6 s instead of 24 s; tested on the board
- ESP32-S3: visible window first: when zooming while loading, the part shown arrives in full detail in 0.03–0.07 s, the rest afterwards
- ESP32-S3: switch developer mode in the app: “Settings ▾”, Ctrl+Shift+D or five clicks on the device line; the app asks the device first, a badge in the status line shows “Developer mode on” (amber) or “off” (grey)
- Garbled first characters after a triggered capture: did not occur again in 78 captures on the S3 (falling/rising edge, pre-trigger 0–50 %, 1–10 MHz, deep mode 2 M, text trigger), every character correct
- ESP32-S3: deep mode up to 5 million samples: the app enlarges the PSRAM ring to up to 5 MB when needed
- ESP32-S3: test signals I²C/SPI/PWM/UART on free pins in developer mode (stored in the device, `dev 0|1`)
- Hold-off as on an oscilloscope (“Hold-off” box next to the trigger position, command `hoff`): the first edge after arming starts the hold-off time, the trigger fires on the first edge after it. On the S3 with the UART packet (2.7 ms, every 500 ms), 50 and 200 ms hold-off gave 24 of 24 captures at the start of the packet; without hold-off mostly in the middle of a packet. Fixed along the way: the fast ring was one block too small at 50 % pre-trigger
- Start options `--trigger <channel> rise|fall`, `--holdoff <s>` and `--mode auto|normal|single`; Auto with 0.2 and 0.5 s and Normal with 50 ms hold-off tested on the S3, every screen at the start of a packet. If the device has no hold-off (Wi-Fi, older firmware), the box is disabled
- Long Wi-Fi capture with a connected test signal compared against USB (S3, SPI and 1 kHz PWM test signals, 5 M samples at 1, 10 and 20 MHz): over Wi-Fi as over USB every PWM period exactly 1000 µs up to the end of the capture and every SPI packet with a running counter, no gap; 5 M samples over Wi-Fi at 10 and 20 MHz in 5–6 s, at 1 MHz in 11–16 s (the capture itself takes 5 s there), over USB in 1.3–1.7 s
- Checked by hand on the S3 over USB: mouse wheel zoom, panning, cursors, dragging the trigger line, renaming a channel, right-click menus of channel and decoder, decoder dialog, marking, copying and using characters as a trigger, all installer pages
- First USB connection after plugging in: opening the COM port restarts the board; the app now repeats the ID request for up to 4 s instead of waiting once for 2 s (before: "No reply" or "Unknown reply to ID request")

## Open
Order: interface and USB first, Wi-Fi afterwards.

**Interface and USB**
1. Ordinary ESP32: the firmware with the new commands builds, but has not been tested on the board again.

**Wi-Fi afterwards**
2. Running on a power bank, Wi-Fi dialog by hand.

**Hardware**
3. Enclosure: measure the seat height of the ESP32-S3 board in its sockets (expected 8.4 mm), then print.
4. Manufacture the carrier board.

**Later**
5. More decoders (CAN), Quad SPI; check 1-Wire and WS2812 on real hardware.

Done and therefore removed here: comparison with the original ([evidence.md](evidence.md)), installer (`tools/build_installer.ps1`), first tests of the ESP32-S3 over USB and Wi-Fi, checking the operation and the installer by hand.

## Next step
Item 1 of the list: connect the ordinary ESP32. Note: PulseView on Windows needs the Visual C++ 2010 runtime x64 (`MSVCR100.dll`).
