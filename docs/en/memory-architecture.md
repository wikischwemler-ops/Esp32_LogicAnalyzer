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
| `cap?` | table rate → largest depth (fast/deep), copier rate limit |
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
