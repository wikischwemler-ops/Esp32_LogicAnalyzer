# Esp32_LogicAnalyzer

Full manual. Short version: [README.md](../../README.md)

**English** · [Deutsch](../../README.de.md)

Turn an ESP32 into a logic analyzer: a Windows app that captures 8 digital signals, shows them as waveforms and decodes UART, I²C and SPI. It works with an ordinary ESP32 over USB. The firmware is based on the open-source project [ok-home/logic_analyzer](https://github.com/ok-home/logic_analyzer).

![Overview with a demo capture and three decoders](../images/uebersicht.png)
*Demo capture: the app found I²C, SPI and UART by itself. Data packets appear directly below their signal; pins, baud rate and SPI mode are shown in the status bar.*

## Download and first steps
1. Download the installer `Esp32LogicAnalyzer-Setup-<version>.exe` from the [latest release](https://github.com/wikischwemler-ops/Esp32_LogicAnalyzer/releases/latest) (Windows x64, no administrator rights, no .NET installation needed). The installer is not code-signed, so Windows SmartScreen may show a warning.
2. No hardware at hand? Choose “Demo” as the device and press **▶ Start**.
3. For real signals, flash the firmware onto an ESP32 (see [Build the firmware](#build-the-firmware-windows-powershell)), connect it over USB and press **▶ Start**. The app finds the board by itself. Later firmware updates come with the installer and are written from the app (**Update ▾**).

> **3.3 V only:** the inputs of the ESP32 and ESP32-S3 do not tolerate 5 V. For 5 V signals, put a 74LVC245 powered from 3.3 V in front.

## What works
| | Ordinary ESP32 (`esp32-4mb`) | ESP32-S3 N16R8 (`diymore-s3-n16r8`) |
|---|---|---|
| Status | tested on hardware over USB | tested on hardware over USB and Wi-Fi (first tests) |
| Sample rate | up to 40 MHz | up to 80 MHz (according to the firmware project) |
| Memory | about 69,000 samples | about 90,000 samples at any rate; deep mode in PSRAM: up to 5 million samples, up to 25 MHz over USB |
| Samples before the trigger | yes | yes, also in deep mode |
| Trigger on text/hex | in the firmware, no packet is missed while waiting | in the firmware, no packet is missed while waiting |


### Wi-Fi, USB and the status LED (ESP32-S3, firmware 0.2)
- **One device, two ways:** over USB (“COM” socket) the app tells the ESP32 that it is in use; the ESP32 then switches its Wi-Fi off. With a power bank on a USB socket it stays in Wi-Fi mode.
- **Wi-Fi setup over USB:** plug the ESP32 into its “COM” socket and choose **Settings ▾ → Set up the ESP32's Wi-Fi …** (the app finds the COM port itself, also when Wi-Fi is selected as the device): search for networks, pick one, enter the password, **Save**. The ESP32 stores it, restarts and from then on connects by itself. **Forget** deletes it again.
- **No home network:** the ESP32 opens its own Wi-Fi `ESP32-LA-xxxx` (password `analyzer`, address 192.168.4.1). `xxxx` are the last digits of its MAC address, so two devices never have the same name.
- **Finding devices:** over USB each ESP32 answers with its name, serial number (MAC address) and firmware version, so it can be told apart from other COM ports. In Wi-Fi the app finds it by itself (UDP port 48890) and lists it as “Wi-Fi – ESP32-LA-xxxx (IP)”. Name, serial number and version of the connected device are shown at the bottom right.
- **Long captures over Wi-Fi:** up to about 5 million samples (8 channels, up to 32 MHz) also over Wi-Fi; the ESP32 sends them in one piece after the capture, about 1.3 MB/s (5 million samples in about 4 s).
- **Status LED (dimmed):** blue = home Wi-Fi, turquoise = own Wi-Fi, green = USB. A short double flash every 2.4 s means ready, slow blinking means connecting, fast breathing means a capture is running, and a white flash means it is finished.

## The Windows app
Written in C# (WPF, .NET 10) in `pc/`, modelled on the well-known open-source logic analyzer interfaces. No third-party code, own design.

![I²C zoomed in](../images/i2c.png)
*Zoomed in: I²C write access to address 0x3C with ACKs.*

![Measuring cursors](../images/uart-cursor.png)
*Two cursors measure one UART character: 86.8 µs = 10 bits at 115200 baud. Their times are in the ruler too.*

![Whole sentence from the ESP32-S3](../images/esp32-satz.png)
*Live capture from the ESP32-S3 (UART test signal GPIO47 wired to D0, 1 kHz test clock on D7), trigger on the falling edge with 50 % pre-trigger and 50 ms hold-off, so every screen starts with the “H” of the packet: 8 signals, each with a dotted reference line at low, and the UART data (115200 baud) directly below D0.*

![Trigger on a character sequence](../images/esp32-board.png)
*The same signal with the trigger set to “Text” and “packet 7”: only this packet is shown, and the trigger line marks the start of the sequence.*

![Characters marked in the packet](../images/trigger-hex.png)
*“rld” marked in the packet; the trigger is set to the same characters as hex.*

![Dark mode](../images/dunkel.png)
*Dark mode with I²C and the cursors: the channel colors are lighter, everything else keeps its place.*

![HTML export in the browser](../images/html.png)
*HTML export of the demo capture in the browser: channels on or off at the top, the pulse under the mouse is measured at the bottom.*

![Bit and transfer rows](../images/bits.png)
*Decoder rows “all”: under the I²C and UART data each bit (start, R/W, stop as marks) and the whole transfer, e.g. `Addr 0x3C W: 00 AF 81` or `"Hallo ESP32!" (12 B)`.*

### Capturing
- **Devices:** demo device without hardware, ESP32 over a COM port (SUMP, 921600 baud) or over Wi-Fi (websocket `ws://<IP>/la/ws`). At start-up and when the device list is opened, the app queries all COM ports and the Wi-Fi network and selects a logic analyzer it finds.
- **Time/div:** 5 µs to 50 ms, with the ESP32-S3 up to 2 s; the screen is 10 divisions wide. The highest suitable sample rate is chosen automatically.
- **Memory:** the maximum number of samples per screen. More memory means a higher sample rate but a longer transfer. With the ESP32-S3 up to 5 M (the device enlarges its PSRAM ring from 2 to up to 5 MB when needed): such a long capture stays in the device; the app shows an overview at once (on the left it says “Overview”) and then loads the details in blocks with a checksum. Since firmware 0.4 the blocks are compressed and go over USB at 2 Mbaud: 2 M samples usually take 1–3 s; a signal that changes at almost every sample about 11 s. Zooming in while it loads shows the visible part in full detail right away. **■ Stop** works at any time.
- **Mode:**
  - **Auto** captures continuously. If no edge arrives within about 1 s, it captures anyway.
  - **Normal** captures continuously, but only when triggered.
  - **Single** captures once when triggered.
- **While running:** a new capture is taken every 5 s. A ring turns below the selected mode, and “● running · n” counts the captures. If the signal stays the same, a small dot moves slowly along each trace to show that the app is still capturing; its speed is set in the second toolbar. Changed settings take effect immediately, and transfer errors do not stop the run.

### Triggering
- **Edge:** rising or falling, on one channel. The **trigger position** puts 0–90 % of the capture before the trigger. The time axis counts from the trigger (red line marked “T”).
- **Hold-off:** as on an oscilloscope: after an edge the trigger does not fire for this long. For packets (UART, I²C, SPI) choose a little longer than one packet and shorter than the gap to the next one; then every screen starts at the beginning of a packet. Example: the UART test packet takes 2.7 ms and comes every 500 ms, so 10–250 ms works, e.g. 50 ms. Too short: the trigger lands inside a packet and the picture jumps. Too long: packets are skipped.
- **Text or hex:** choose “Text” or “Hex” in the trigger menu, type the sequence and press Enter (32 characters at most).
  - Text: `rld`, also `\r`, `\n` and `\x41`; case matters.
  - Hex: `72 6C 64`. Switching between the two converts the input.
  - Or mark characters in the decoded UART packet with the mouse and right-click to trigger on them or copy them as text or hex.
  - This needs a detected UART on the trigger channel (8 data bits, no parity, idle high).

### Decoding and viewing
- **Detect** finds UART, I²C, SPI, 1-Wire and WS2812 in the capture, including pins, baud rate and SPI mode (up to 8 decoders). In a continuous run this happens by itself. If a line sends only now and then, the app listens on all channels for half a second and sets the trigger to the line it found. Pins can be fixed by double-clicking the decoder header.
- **Decoders:** UART (baud rate automatic or fixed, data bits, parity, stop bits, idle level), I²C (start, stop, address, ACK/NACK), SPI (mode automatic or 0–3, MSB/LSB first, word size, CS), 1-Wire (reset, presence, ROM command by name, bytes; standard speed), WS2812/NeoPixel (color per LED as #RRGGBB, order GRB, RGB, GRBW or RGBW; at least 4 MHz). Option **Rows** per decoder (double-click its header): data only, + bits, + transfers or all; with extra rows the decoder is shown as a block below the signals.
- **View:** zoom with the mouse wheel, drag to move, two cursors with Δt and 1/Δt; the times of A and B are also in the time ruler, Δt between them when there is room. **Autoscale** shows every capture in full; zooming switches it off. If a channel is sampled too coarsely (many levels only 1 sample long, e.g. 1 MHz SPI at 2 MHz), the status line and the decoder row say so with the rate needed, and Autoscale shortens Time/div until the memory reaches four times the rate. Zooming out beyond the capture makes the next capture longer, as long as the sample rate is still sufficient for the decoders.
- **Channels:** D0 to D7. Double-click a name to rename it, right-click to hide it or set the trigger.
- **Files:** own format `.lacap` with channel names and decoders; sigrok/PulseView sessions `.sr` open with “Open” and can be saved with “Save” (channel names and samples, without decoders); export as VCD and CSV (signals, one row per change, or the decoded data of all decoders; time in seconds as on the time axis; comma separator and decimal point – in Excel with a comma-decimal locale use *Data → From Text/CSV*).
- **HTML for the browser:** “HTML” writes `name.json` (per channel the start level and every edge as a sample index, plus the decoded data) and `name.html`, a page with the data built in. It opens with a double-click, needs no internet and shows: channels on or off (buttons or keys 0–9), scrolling and zooming (wheel, drag, scroll bar, arrow keys), two cursors with Δt and 1/Δt, and below the view the pulse under the mouse with width, period, frequency and duty cycle. Double-click puts the cursors on that pulse. Other JSON files of this format open with “Open …” or by dragging them in.
- **Language:** English (default) or German, switchable at the top right at any time.
- **Light or dark:** next to the language, “Light” (default), “Dark” or “System” (follows the Windows setting, also when it changes); Ctrl+Shift+L switches through them. **Settings ▾ → Color theme** offers seventeen themes, each light and dark: Graphite, Instrument, Steel blue, Windows 11, Monochrome, Petrol, Arctic, One Dark Pro, Harbor, Islands, Flow, Mint, Blue, Gold, Coral, Plum, Nova. In Flow windows and menus fade in softly. Only the colors change, nothing moves; the title bar and the dialogs follow.
- **Any display size:** the window opens completely inside the primary display (13 to 27 inches) and its content scales in proportion; after a display change it comes back by itself. Dialogs follow the same scale.
- **Updates:** at start the app asks GitHub for a newer release (only when started normally, not with start options). If there is one, “Update x.y.z available” appears at the bottom right; a click, **Update ▾** or Ctrl+U downloads the setup, checks its SHA-256 and starts it. Without a known update, Ctrl+U looks for one. Nothing pops up by itself.

- **Firmware update:** the installer includes the firmware for the ESP32-S3 and the ordinary ESP32 (built without Wi-Fi credentials). If the connected device has an older version, the status line says so. **Update ▾ → Update the ESP32's firmware …** (Ctrl+Shift+F; the app picks the COM port itself, changeable in the dialog) writes it over USB through the ESP32's ROM bootloader, no further tools needed, on the “COM” socket or on the S3's native USB socket: only the app at 0x10000 is written, bootloader, partition table and the stored settings (Wi-Fi, developer mode) are kept; the result is checked by MD5, then the ESP32 restarts (about 20 s). The app checks the chip type and that the partition table in the device matches, otherwise it writes nothing. “Other file …” writes your own `firmware.bin` (e.g. from `firmware\.pio\build\<env>\`). If you entered the Wi-Fi in `sdkconfig.secrets` instead of via the menu, set it up again via **Settings ▾ → Set up the ESP32's Wi-Fi …** after the update.
| Key | Action |
|---|---|
| Space | Start/stop |
| Ctrl+O / Ctrl+S / Ctrl+E | Open / save / export VCD |
| Ctrl+Shift+E | Export CSV (signals or decoded data) |
| Ctrl+Shift+H | Export HTML page with JSON data |
| + / − | Zoom |
| Home | Show everything |
| C | Cursors on/off |

## Build the firmware (Windows, PowerShell)
The build project is in `firmware/` (PlatformIO, ESP-IDF 5.4.1). Do not build from Git Bash.

**Ordinary ESP32** (4 MB flash, e.g. an ESP32 DevKit with CH340):
```powershell
cd firmware
$env:PYTHONIOENCODING = 'utf-8'
pio run -e esp32-4mb -t upload --upload-port COMx
```

**ESP32-S3** (diymore ESP32-S3-DevKitC-1 N16R8), flashed through the “COM” socket:
```powershell
cd firmware
$env:PYTHONIOENCODING = 'utf-8'
pio run -e diymore-s3-n16r8 -t upload --upload-port COMx
```

For Wi-Fi, copy `sdkconfig.secrets.example` to `sdkconfig.secrets` and fill it in. Git ignores this file and the generated `sdkconfig.*` files.

### Pins of the ordinary ESP32
The firmware captures 16 channels; the app shows the first 8.

| Channel | 0 | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 | 11 | 12 | 13 | 14 | 15 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| GPIO | 4 | 5 | 13 | 14 | 16 | 17 | 18 | 19 | 21 | 22 | 23 | 25 | 26 | 27 | 32 | 33 |

**Test signals without a circuit:** GPIO23 sends “Hello World, this is packet 0” every 500 ms at 115200 baud, with the number counting from 0 to 9. Connect GPIO23 to GPIO4 (D0) with a wire to see it. GPIO22 outputs a 1 kHz clock. To switch them off, set `CONFIG_LA_TESTSIGNAL=n` in `firmware/sdkconfig.defaults.esp32` and delete the generated `firmware/sdkconfig.esp32-4mb`.

### Pins of the ESP32-S3
![Pins of the ESP32-S3 board](../images/board/pinout.png)

| Channel | 0 | 1 | 2 | 3 | 4 | 5 | 6 | 7 |
|---|---|---|---|---|---|---|---|---|
| GPIO | 4 | 5 | 6 | 7 | 15 | 16 | 17 | 18 |

- Pinout with test signals as a page to print or download: [docs/en/pinout.html](pinout.html)
- Leave GPIO40 unconnected (internal sampling clock PCLK).
- **Test signals (developer mode):** I²C on GPIO1 (SDA) / GPIO2 (SCL), SPI on GPIO42 (SCLK) / GPIO41 (MOSI) / GPIO39 (CS), a 1 kHz clock on GPIO38 and “Hello World, this is packet n” at 115200 baud on GPIO47. Connect one of them to a channel with a wire. The channel pins D0–D7 are never driven. Each has an internal pull-down (about 45 kΩ), so an unconnected channel shows a quiet low line instead of picked-up mains hum. Developer mode is stored in the device. The badge at the bottom right shows “Developer mode on” (amber) or “Developer mode off” (grey). Switch it in the app over USB with **Settings ▾ → Turn developer mode on/off** (or Ctrl+Shift+D, or click five times on the device line); the app asks the device first, which then restarts. The extension command is `dev 0` / `dev 1` (see [memory architecture](memory-architecture.md), section 14).
- “COM” socket (UART0, GPIO43/44, 921600 baud): SUMP for this app or Sigrok PulseView (driver “Openbench Logic Sniffer & SUMP”)
- “USB” socket (USB-Serial-JTAG): log messages of the ESP32
- The firmware also provides a web interface for capturing in the browser over Wi-Fi.

## Build the Windows app (PowerShell, .NET 10 SDK)
```powershell
cd pc
dotnet test tests\LogicAnalyzer.Tests
dotnet run --project src\Esp32LogicAnalyzer -- --demo
```

Build the installer (also needs Inno Setup 6), from the repository folder:
```powershell
powershell -ExecutionPolicy Bypass -File tools\build_installer.ps1
```
The result is `artifacts\installer\Esp32LogicAnalyzer-Setup-<version>.exe`. It installs to `%LOCALAPPDATA%\Programs\Esp32LogicAnalyzer`, with an optional desktop icon and `.lacap` file association.

## Repository
| Folder | Contents |
|---|---|
| `pc/` | Windows app, core library and tests |
| `firmware/` | PlatformIO project for the ESP32 and ESP32-S3 |
| `logic_analyzer/` | Source of [ok-home/logic_analyzer](https://github.com/ok-home/logic_analyzer) as a Git subtree (as of `bfb15c2`) with our own changes |
| [`hardware/`](../../hardware/README.md) | System picture, block diagram, carrier board (KiCad), pin assignment, 5 V input stage |
| [`mechanic/`](../../mechanic/README.md) | Enclosure and mounting parts |
| `packaging/`, `tools/` | Installer and build scripts |
| `docs/en/` | [Requirements](requirements.md), [test evidence](evidence.md), [open questions](open-questions.md), [status](status.md), [memory architecture](memory-architecture.md) |

Our changes in `logic_analyzer/`, to watch for conflicts when updating: samples before the trigger and the text trigger for the ESP32 (`logic_analyzer_hal/esp32/logic_analyzer_ll.c`, `logic_analyzer_hal/logic_analyzer_hal.c`), pre-trigger ring and deep mode for the ESP32-S3 (`logic_analyzer_hal/esp32s3/logic_analyzer_ll.c`, `logic_analyzer_hal/logic_analyzer_hal.c`, `include/logic_analyzer_hal.h`), and the additional SUMP commands with the firmware ID `0.04-text-pre` plus the read-out commands `cap`, `hold`, `ovw`, `raw`, `ring` and the hold-off `hoff` (`logic_analyzer_sump/logic_analyzer_sump.c`).
```
git remote add upstream-okhome https://github.com/ok-home/logic_analyzer.git
git subtree pull --prefix=logic_analyzer upstream-okhome master --squash
```

### Branch names
New branches use exactly two levels, `xxx/yyy`: a prefix (`feat`, `fix`, `docs`, `chore`, `refactor`, `test`, `ci` or the Windows user name) and a functional name, e.g. `feat/logic-analyzer`. Run `tools\git_hooks_einrichten.bat` once per clone; the pre-push hook then rejects other names. The rules are in `.githooks/branch-rules.json`.

## License
MIT, see [LICENSE](../../LICENSE). The component in `logic_analyzer/` is also MIT-licensed, see [logic_analyzer/LICENSE](../../logic_analyzer/LICENSE).
