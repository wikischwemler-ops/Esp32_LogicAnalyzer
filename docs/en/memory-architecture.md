# System description: two-stage capture memory (ESP32-S3)

**English** · [Deutsch](../konzept-speicher.md)

Goal: long captures with pre-trigger history, without making the device any less responsive. A small, fast
memory captures; a large, slower memory holds the history – like the acquisition and deep memory of an
oscilloscope. Short, fast captures stay exactly as fast as they are today.

## 1. Overview

```
 Inputs D0–D7
      │  LCD_CAM, sample clock up to 80 MHz
      ▼
 Stage 1: SRAM ring  (internal, ~128 KB, 32 blocks × 4 KB)    ← trigger is found here, exact to the sample
      │  per full block: GDMA memory→memory (esp_async_memcpy), no CPU
      ▼
 Stage 2: PSRAM ring (1–5 MB, blocks with sequence numbers)   ← pre-trigger history and long captures
      │  on request: overview, window, full
      ▼
 Stage 3: PC (display, saving)
```

Today only stage 1 exists (`CONFIG_ANALYZER_PSRAM=0`): every capture lives in internal SRAM, at most about
127 k samples. Simply switching the existing PSRAM option on is not an option: it applies to every capture,
lowers the maximum rate to 20 MHz and disables the pre-trigger ring.

## 2. Modes – chosen automatically per capture

| Mode | When | Memory | Rate | Pre-trigger history |
|---|---|---|---|---|
| **Fast** | capture fits into stage 1 (up to ~127 k samples) | SRAM only | up to 80 MHz | ✔ as today |
| **Deep** | more samples, rate ≤ 32 MHz with 8 channels, ≤ 16 MHz with 16 (measured, section 12) | SRAM + PSRAM | up to the limit | ✔ from the PSRAM ring |

As on an oscilloscope, the memory depth follows the time base: **depth = 10 divisions × time/div × sample rate**.
The default is “Memory: Auto” – for the chosen time base the PC takes the highest sample rate whose depth still
fits into memory (SRAM first, then PSRAM). The user may limit the depth by hand (e.g. for faster transfer). The
firmware derives the mode from that. Combinations that cannot work (e.g. 2 M samples at 80 MHz) are never
offered: the firmware reports a table “rate → largest depth”.

Examples with a 2 MB ring, 8 channels:

| Time/div | Screen width | Memory | Sample rate |
|---|---|---|---|
| 1 µs | 10 µs | SRAM, 800 samples | 80 MHz |
| 100 µs | 1 ms | SRAM, 80 k | 80 MHz |
| 1 ms | 10 ms | PSRAM, 200 k | 20 MHz |
| 10 ms | 100 ms | PSRAM, 2 M | 20 MHz |
| 100 ms | 1 s | PSRAM, 2 M | 2 MHz |

## 3. Acquisition (stage 1)

- The camera DMA writes into a ring of 4 KB blocks in internal SRAM, as today.
- At the end of every block the DMA raises an interrupt; it only puts the block number into a queue
  (no work in the interrupt).
- Every block gets a running **sequence number**. This gives every sample an absolute 64-bit number:
  `block × block size + offset in block`. Trigger, history and windows only use this number – no matter in
  which stage the sample currently is.

## 4. Moving data (stage 1 → stage 2)

- A dedicated **copy task on core 1** takes block numbers from the queue and starts one GDMA memory→memory
  copy per block into the PSRAM ring. The CPU copies nothing itself.
- **Back-pressure guard:** if stage 1 is more than ¾ full, the copier is not keeping up. Nothing is dropped
  silently: the capture gets a **gap mark** (the sequence number jumps), the PC shows the gap, and the firmware
  lowers the reported rate limit.
- **Measure, don't guess:** the firmware measures how fast GDMA can write into PSRAM while the camera is running
  and reports a safe limit (with 30 % margin).

## 5. Trigger

- The GPIO interrupt arms as today; the firmware searches the exact edge in stage 1 while the block is still
  there (fast, internal memory).
- The trigger is only armed once the requested history is in the ring (`FILL_PRE` → `WAIT_TRIGGER` → `FILL_POST`).
- After the trigger, acquisition runs until the post-trigger part is full; then it stops and the PSRAM ring is
  **frozen** – the data stays there until the PC has fetched it or a new capture starts.

## 6. Reading out – not everything at once

The link to the PC is the bottleneck (USB at 921 600 baud ≈ 90 KB/s; 6 MB would take ~65 s). Hence three requests:

1. **Overview:** the firmware reduces the capture to the screen width (e.g. 2000 columns). Per column and
   channel: value at the start and “has toggled”. That is ~6 KB → ~70 ms over USB, a few ms over Wi-Fi.
   A pulse narrower than a column always stays visible.
2. **Window:** when zooming in, the PC fetches only the samples of the visible range at full resolution.
3. **Full:** for saving/export, in the background, in chunks with progress; can be cancelled at any time.

Plus **lossless compression:** digital signals change rarely. Instead of every sample only the changes
(distance, new value) are sent. Slow signals shrink many times over; for dense signals the firmware falls back
to raw data per chunk (whichever is smaller wins).

Every chunk carries start number, length and checksum; if one is missing, the PC fetches exactly that chunk again.

## 7. The device stays responsive

- **Core 0:** Wi-Fi, USB, commands. **Core 1:** acquisition and copier. Commands are never blocked by a running
  capture or transfer.
- **Stop always works** within ~20 ms: copier and sender check the stop flag after every block or chunk.
- **While running** only the overview goes over the link per frame (a few KB) → 10–15 frames/s even over USB.
  Full data only on Stop/Single or when zooming in.
- Fast mode (short captures) is unchanged; the copier does not run at all there.
- No long interrupts, no waiting inside interrupts, watchdog-safe.

## 8. Memory plan (8 MB PSRAM)

| Area | Size |
|---|---|
| PSRAM ring | adjustable 1–5 MB, default 2 MB (reserved as one block at boot so it does not fragment) |
| Already used by the system (Wi-Fi, lwIP, web server, buffers) | ~1.7 MB (measured: 6.28 MB free, largest block 6.16 MB) |
| Reserve | ≥ 1 MB |
| Stage 1 in SRAM | ~128 KB as today |

**Less memory is often enough:** the ring only has to be as large as the longest capture wanted. Each capture also
only uses the part its depth needs – a capture of 500 k samples fills only 500 KB, and reading and transfer stay
short accordingly. The ring size is a device setting (PC: device settings); what stays free is available to
Wi-Fi and the web server.

| Ring | 8 channels at 20 MHz | at 1 MHz | at 100 kHz |
|---|---|---|---|
| 1 MB | 50 ms | 1 s | 10 s |
| 2 MB | 100 ms | 2 s | 20 s |
| 5 MB | 250 ms | 5 s | 50 s |

## 9. Protocol (backwards compatible)

New commands over the existing extension line (`0xE0 …`) or new Wi-Fi messages; old PC programs keep the
existing SUMP behaviour.

| Command | Reply |
|---|---|
| `cap?` | table rate → largest depth (fast/deep), copier rate limit (implemented as `cap`, section 15) |
| `ovw <from> <to> <columns>` | overview |
| `raw <from> <count>` | raw data of a window (compressed or raw, with checksum) |
| `stop` | stop acquisition, copier and transfer |

## 10. Steps

1. **Measurement:** sustained GDMA copy SRAM → PSRAM while the camera runs – gives the rate limit. No change to
   the acquisition.
2. **Stage 2:** copier, sequence numbers, gap mark, trigger with history from PSRAM.
3. **Reading out:** overview and window; the PC shows the overview at once and loads detail when zooming.
4. **Compression** and a faster link (higher baud rate or the chip's native USB).

Every step is measured on the device; fast mode must stay as fast as before after every step.

## 11. Risks

- Copier, CPU cache and Wi-Fi share the PSRAM: the rate limit is measured under load, not idle.
- Cache and DMA: before the CPU reads PSRAM (overview, compression), sync the cache (`esp_cache_msync`).
- Block boundaries: the trigger search must work across two blocks.

## 12. Measurement results (step 1)

Board: ESP32-S3-DevKitC-1 N16R8 (8 MB octal PSRAM at 80 MHz), ESP-IDF 5.4.1. Firmware command over USB:
`0xE0 membench [burst]` (`firmware/main/la_membench.c`). It copies 16 MB in 4 KB blocks from internal SRAM into a
2 MB PSRAM ring with `esp_async_memcpy` (GDMA, 8 copies in flight), first idle, then while the camera acquisition
runs in ring mode at 10/20/40/80 MHz (8 channels, waiting for a trigger that never comes). Every copy was checked
byte for byte (`copy_ok`). Results were the same over two runs and with Wi-Fi connected but idle.

| Copy method | idle | camera 10 MHz | 20 MHz | 40 MHz | 80 MHz |
|---|---|---|---|---|---|
| GDMA, burst 16 bytes | 32 MB/s | 32 | 32 | 32 | 32 |
| GDMA, burst 32 bytes | 44 MB/s | 44 | 43 | 41 | 39.5 |
| **GDMA, burst 64 bytes** | **44 MB/s** | **47** | **48** | **44–48** | **47–48** |
| CPU `memcpy` (for comparison) | 34 MB/s | – | – | 33 (at 40 MHz) | – |

What this means:

- With 8 channels one sample is one byte, so the copier must move *rate* MB/s. GDMA with 64-byte bursts
  sustains **44–48 MB/s**, and the running camera does not slow it down.
- With the 30 % margin from section 4: **deep mode up to 32 MHz with 8 channels** (needs 32 MB/s of 44 MB/s),
  **up to 16 MHz with 16 channels**. 40 MHz would leave only 10–20 % margin and is not offered.
  The 20 MHz examples in section 2 are therefore on the safe side.
- The CPU must not copy: `memcpy` is slower (34 MB/s) and would block a core. GDMA leaves both cores free.
- Free PSRAM with the full firmware is 6.28 MB (largest block 6.16 MB), so the ring is limited to 5 MB to keep
  at least 1 MB in reserve.
- Still to measure in step 2: Wi-Fi under heavy traffic while copying (the measurement had Wi-Fi idle).

## 13. Step 2: implemented and measured

Stage 2 runs on the board (`logic_analyzer_hal.c`, block "Deep mode"). The PC does not offer deep captures yet
(SUMP metadata and the PC sample counts are unchanged); that comes with step 3.

How it works:

- The camera DMA writes into a small circular SRAM ring (28 blocks of 3,968 bytes on the board, at most 32).
- Each block end wakes the copier task (core 1, notification only, it never sleeps on the 10 ms tick). It copies
  finished blocks with `esp_async_memcpy` (GDMA, burst 64, up to 8 in flight) into a 2 MB PSRAM ring of 528 blocks.
- Every PSRAM slot has a tag with the sequence number of the block it holds. A block that would be overwritten in
  SRAM before it is copied is not copied and counts as a gap; the capture then fails instead of returning wrong data.
- The trigger is armed after the history is in the ring; the edge is searched in the PSRAM ring exactly as in
  fast mode, then the window is rotated in place if it wraps (CPU writes, followed by `esp_cache_msync`).
- `stop` (abort) halts the copier first, then the camera; tested 10 × in a row with no bytes after the abort and
  free DMA/PSRAM memory unchanged.

The important finding – the block counter is two blocks ahead. The GDMA register used to count finished
descriptors (`dscr_bf0`) already points past the descriptor being written, and the next descriptor is often
prefetched. Data of the last **two** counted blocks are not finished yet. Treating only one as unfinished gave
rare wrong samples (old data from the previous lap) in both modes: about 1,000 bad edges per 2 M samples in deep
mode, and about 1 of 3 short captures at 50 MHz in fast mode failed to find the trigger. With `RING_UNFINISHED = 2`
(valid range `stop − m … stop − 3`, one more block of post-trigger) every test below is clean.

Test: `0xE0 deep <rate> <samples> <pre> [ch] [chk] [trig] [pin] [wire] [text]` (`firmware/main/la_deeptest.c`).
The PWM test pin (GPIO 38) is routed internally to the checked channel, or over a wire (`wire = 1`); every edge
interval is checked against the expected period, and the trigger must be at exactly sample `pre`.

| Case | Mode | Result |
|---|---|---|
| 8 ch, 1 / 10 / 20 / 32 MHz, up to 2,070,000 samples, pre 5–97 % | deep | 0 bad edges, trigger sample-exact, 0 gaps, copier lag 1–2 blocks |
| 16 ch, 16 MHz, 1,035,000 samples, pre 10 / 50 / 90 % | deep | 0 bad, sample-exact |
| over the wire GPIO 38 → D7, 10 / 32 MHz, 2 M samples | deep | 0 bad, sample-exact |
| no trigger (immediate), 4 MHz, 1.5 M samples | deep | 0 bad |
| text trigger "packet 3" from the UART test pin, 4 / 20 MHz | deep | found; string end 23 / 62 samples after the marked point (the PC searches it in the data) |
| ring wraps (window rotated in place) | deep | 0 bad, next capture clean too |
| 50 MHz, 5,000 samples, 30 captures in a row | fast | 30 / 30 |
| 1 / 32 / 80 MHz, 100,000 samples | fast | 0 bad, sample-exact |
| SUMP `0x81`, 10 MHz 262,144 samples / 20 MHz 200,000 samples, with pre | fast via SUMP | correct, trigger at `pre` |
| PC library, 50 MHz, 5,000 samples, captures in 3 s | fast | 37–38 (before step 2: 34–37) |

Limits: deep mode is chosen when the count does not fit the fast ring and the rate is at most 32 MHz (8 ch) or
16 MHz (16 ch); the count must fit 2,080,512 (8 ch) or 1,040,256 (16 ch) samples. Anything else is refused with
`ESP_ERR_INVALID_ARG`.

Still open: Wi-Fi under heavy traffic while copying; ring size 1–5 MB configurable; step 3 (readout).

## 14. Test signals and developer mode (ESP32-S3)

With `CONFIG_LA_TESTSIGNAL` the firmware drives free pins that are not channel inputs. D0–D7 are never driven; they have an internal pull-down (about 45 kΩ): open on the S3, 0 edges in 2 s, previously 50 Hz hum.

| Signal | GPIO | Content |
|---|---|---|
| I²C SDA / SCL | 1 / 2 | 100 kHz, address 0x3C, 2 bytes every 50 ms (generated by GPIO in push-pull, ACK imitated; the I²C driver got stuck with ESP_ERR_INVALID_STATE after the first NACK) |
| SPI SCLK / MOSI / CS | 42 / 41 / 39 | 1 MHz, mode 0, 4 bytes every 50 ms, CS active low |
| PWM | 38 | 1 kHz, 50 % (the deep test changes the frequency for its run) |
| UART TX | 47 | "Hello World, this is packet n", 115200 baud, every 500 ms |

GPIO 40 (PCLK) is skipped. The carrier board does not route these pins; connect them with a wire to a channel.
The signals run only in **developer mode**, stored in NVS (namespace `la_dev`, key `on`; default from
`CONFIG_LA_DEV_MODE_DEFAULT`, currently on). `0xE0 dev` shows it, `0xE0 dev 0|1` stores it and restarts the device.
Later the PC app will switch it by clicking several times on the firmware version.

## 15. Step 3: read-out on request – implemented and measured

The commands from section 9 are named as follows in the device (extension line `0xE0 … \n`, reply `LA:{json}\n`;
for data exactly `len` bytes follow):

| Command | Reply |
|---|---|
| `cap` | `readout`, fast memory (`fast8`/`fast16`), deep mode (`deep`, `deep8`/`deep16`, `rate8`/`rate16`), id of the held capture (`held`) |
| `hold <samples> <pre> <wait_ms>` | before the SUMP arm: the next capture reports `{"done":1,"held":0/1,"id","n","rate","ch","pre"}`, or `{"done":0}` (no trigger, aborted) or `{"done":0,"err":…}` (not started). Pre-trigger also above 262 k samples, wait = trigger + capture duration |
| `ovw <id> <from> <count> <columns>` | overview: per column the first value and a changed mask, header with `len` and `crc` |
| `raw <id> <from> <count> [1]` | samples in forward order, at most 1 MB (step 3: 256 KB); with `1` run-length encoded (section 16), header with `len` and `crc` (CRC-32 as in zlib) |

When the capture lies in the PSRAM ring (`held:1`) it stays there until a new deep capture writes the ring
(`logic_analyzer_deep_generation`); `ovw`/`raw` with a stale `id` get `{"error":"range"}`. A fast capture (`held:0`)
sends its data right after the header, as with SUMP. Abort (SUMP reset) works as before; the PC fetches `raw` in 32 KB
blocks (~0.4 s), so Stop always acts quickly. Older PC programs see no difference (the ID stays `0.04-text-pre`).

PC app: with firmware that answers `cap` it offers memory up to 2 M and time/div up to 2 s. Beyond the fast memory it
picks at most the deep-mode rate limit; over USB that is 25 MHz, because SUMP divides 100 MHz by integers only
(100/3 = 33 MHz is above 32 MHz). It shows the overview first (4096 columns, “Overview” at the top left, no decoders)
and then loads the data; a block with a wrong checksum is fetched again on its own.

Measured on the ESP32-S3 (wire GPIO38 → D7 with 1 kHz, GPIO47 → D0):

| Capture | overview after | complete after | result |
|---|---|---|---|
| 2 M at 1 MHz, pre 1 M | 2.3 s (2 s capture + 0.2 s) | 24 s (89 KB/s) | 3999 edges, trigger exact, overview = own computation |
| 1 M at 25 MHz, pre 100 k | 0.2 s | 11 s | trigger exact |
| 2.07 M at 20 MHz, pre 2 M | – | – | trigger exact |
| 500 k at 100 kHz (5 s) | 5.3 s | 11 s | trigger exact |

Also: no trigger, abort while waiting (0.01 s), timeout (0.8 s), too fast for deep mode (refused), stale id (refused).
The fast mode is as fast as before (50 MHz: 38 frames in 3 s).

In continuous mode (Auto/Normal) every long capture is loaded completely; since step 4 (section 16) this usually takes 1–3 s.

## 16. Step 4: faster read-out – implemented and measured

Two levers, both only for reading out long captures (fast mode is unchanged):

1. **Run-length encoding per block.** `raw <id> <from> <count> 1` sends the samples as pairs “value, count”: the
   value with 1 or 2 bytes, the number of equal samples as LEB128 (7 bits per byte, the top bit means “another byte
   follows”). If that would be larger than raw, the firmware sends the block raw. The header says which with
   `"rle":0|1`; the CRC-32 always covers the unpacked samples. The PC sizes the blocks so that about the same number of
   bytes goes over the link per block (at most 1 MB of samples), so Stop still acts quickly.
2. **Faster link.** `baud <n>` (115200–5000000, 0 = default 921600) replies at the old baud rate and then switches.
   The new rate only counts once the PC sends `0xE0 ok\n` at it and “ok” comes back (handshake, 0.5 s). On the fast
   link the firmware only executes extension lines; garbled bytes, a SUMP reset or 3 s of silence switch it back to
   921600. The PC switches only for the read-out and back afterwards; if anything goes wrong it stays at 921600 for
   this connection.

`cap` reports `"readout":2` and `"baudmax"`. Firmware with `"readout":1` is still read raw at 921600.

Measured on the ESP32-S3 (CH343 bridge, wire GPIO38 → D7 at 1 kHz, GPIO47 → D0 with UART):

| Baud rate | Result |
|---|---|
| 2 Mbaud | error-free, raw 190 KB/s (921600: 89 KB/s) |
| 3 Mbaud | handshake works, longer data arrives garbled → not used |

| Capture | complete (step 3) | complete (step 4) | Check |
|---|---|---|---|
| 2 M at 1 MHz, pre 1 M | 24 s | 2.6 s (overview 2.3 s) | 3999 edges, period ±0, trigger exact |
| 2 M at 4 MHz, pre 1 M | – | 1.1 s | period ±0, trigger exact |
| 2 M at 25 MHz, pre 200 k | ≈ 22 s | 0.6 s | trigger exact; 471 bytes over the link |
| 1 M at 2 MHz | – | 0.9 s | period ±0, trigger exact |

Compressed and raw read-out give the same data (compared at 10, 20 and 25 MHz). Cancelling was tested on purpose,
3× each: as soon as the overview arrives and after the first block at 2 Mbaud. Afterwards a fast capture and a long
one (2 M at 1 MHz: trigger exact, period ±0) were clean every time. The switch itself cannot be cancelled (at most
1–2 s), so the PC and the device never stay on different baud rates.
Note on 25 MHz: the S3 actually samples at 26.67 MHz (160 MHz / 6), hence 26,666 instead of 25,000 samples per
period; the device reports the real rate.

Limit: a signal that changes at almost every sample does not get smaller; it goes raw at 190 KB/s
(2 M samples ≈ 11 s). Still open: read-out over Wi-Fi. Loading the visible window first: section 17.

## 17. Visible window first

While a long capture loads, the coarse overview (4096 columns) is shown. Zoomed in, it is no longer enough: pulses
appear too wide or in the wrong place. So before every block the PC asks what is visible (fraction of the capture and
columns = twice the width in pixels) and fetches exactly that part first:

- up to as many samples as columns: raw (`raw`),
- otherwise as an overview of just this window (`ovw <id> <from> <count> <columns>`, at most 8192 columns, about
  5 KB). It looks the same as the raw data, because every column carries the value and the change mask.

The view lays the fine window over the overview; outside it the overview stays. Then the blocks follow, starting at
the visible part, first to the right, then to the left. In the end the capture is still complete, because decoders,
saving and export need all of it. The firmware is unchanged. Without zoom (the overview is enough) and in continuous
mode after the first frame nothing changes.

Measured on the ESP32-S3, 2 M at 1 MHz (overview after 2.25 s):

| visible | window there | check |
|---|---|---|
| 0.2 ms | 2.28 s | raw, 200 samples, 0 wrong |
| 4 ms | 2.30 s | fine, D7 edges 7 of 7 |
| 100 ms | 2.32 s | fine, D7 edges 199 of 199 |
| 8 µs at 25 MHz | 0.33 s (overview 0.30 s) | raw, 0 wrong |

With the calm test signal the whole capture arrives 0.4 s after the overview; the priority pays off with dense
signals (raw up to about 11 s). No dense signal was connected during the measurement.

## 18. Ring size 1–5 MB

The PSRAM ring is 2 MB at start-up. `cap` also reports `deepmax8`/`deepmax16` (largest capture with the largest ring,
5 MB) and `ring` (current size in bytes). If more memory is chosen than the current ring holds, the PC sends
`ring <MB>` (1–5) before the capture; the firmware frees the old ring and allocates the new one (only while nothing
is capturing; the held capture is no longer valid; if it fails, 2 MB stays). The larger ring stays until a restart.
The app's memory list therefore also offers 5 M.

Measured on the ESP32-S3: 5 M at 1 MHz (pre-trigger 2.5 M) complete after 6.5 s, at 4 MHz (pre-trigger 4.5 M)
2.6 s, at 25 MHz 1.5 s; trigger exact, period ±0 each time. Afterwards 2 M and fast mode unchanged.
