/* logic analyzer sump example

   This example code is in the Public Domain (or CC0 licensed, at your option.)

   Unless required by applicable law or agreed to in writing, this
   software is distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR
   CONDITIONS OF ANY KIND, either express or implied.
*/
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "driver/uart.h"
#include "driver/gpio.h"
#include "esp_log.h"
#include "esp_rom_crc.h"
#include <stdio.h>
#include <string.h>
#include <stdlib.h>

#include "logic_analyzer_pin_definition.h"
#include "logic_analyzer_hal.h"

#include "logic_analyzer_const_definition.h"
#include "logic_analyzer_sump_definition.h"
#include "logic_analyzer_sump.h"
#include "logic_analyzer_serial.h"

static int first_trigger_pin = 0;
static int first_trigger_val = 0;
static int first_trigger_any = 0; // 1 = beide Flanken (Maske B mit demselben Bit, PC-App ab Firmware 0.3)
static int divider = 0;
static int readCount = 0;
static int delayCount = 0;

static void sump_write_data(uint8_t *buf, int len);
static void sump_writeByte(uint8_t byte);
static uint8_t sump_getCmd();
static void sump_cmd_parser(uint8_t cmdByte);
static void sump_get_metadata();
static void sump_capture_and_send_samples();
static void sump_la_cb(uint8_t *buf, int cnt, int clk, int channel);
static void sump_write_line(const char *s);
static int sump_readout_command(const char *line);

// Auslesen auf Abruf (Schritt 3, docs/konzept-speicher.md Abschnitt 6):
// "hold <samples> <vorlauf> <wartezeit_ms>" vor dem Arm: Die Aufnahme meldet sich mit einer Zeile
// "LA:{...}". Liegt sie im PSRAM-Ring (Tief-Modus), bleibt sie dort und der PC holt Übersicht ("ovw")
// und Ausschnitte ("raw") in Stücken mit Prüfsumme. Sonst folgen die Daten wie bei SUMP direkt danach.
static int hold_next = 0;          // nächstes Arm meldet sich mit Kopfzeile
static int hold_timeout_ms = 0;    // Wartezeit dieser Aufnahme (Trigger + Aufnahmedauer)
static int hold_pre = 0;           // Vorlauf dieser Aufnahme
static uint32_t hoff_next = 0;     // Hold-off der nächsten Aufnahme in µs ("hoff"), gilt nur für sie
static struct
{
    uint8_t *buf;                  // erstes Sample (vorwärts), im PSRAM-Ring
    int count;                     // Samples
    int bps;                       // Byte je Sample
    uint32_t gen;                  // Nummer der Tief-Aufnahme (logic_analyzer_deep_generation)
    uint32_t id;                   // Nummer für den PC
} held = {0};
static uint32_t held_id = 0;
// Schnelle Leitung nur fürs Auslesen ("baud <n>"): kommt 3 s lang nichts, gilt wieder die Grundeinstellung
// (PulseView und ein neu startendes PC-Programm finden das Gerät so immer auf der gewohnten Baudrate).
static int fast_baud = 0;
#define FAST_BAUD_IDLE_MS 3000

// for SUMP pin & cfg definition from menuconfig
static logic_analyzer_config_t la_cfg = {
    .pin = {LA_PIN_0, LA_PIN_1, LA_PIN_2, LA_PIN_3, LA_PIN_4, LA_PIN_5, LA_PIN_6, LA_PIN_7, LA_PIN_8, LA_PIN_9, LA_PIN_10, LA_PIN_11, LA_PIN_12, LA_PIN_13, LA_PIN_14, LA_PIN_15},
    .pin_trigger = LA_PIN_TRIGGER,
    .trigger_edge = LA_PIN_EDGE,
    .number_of_samples = LA_SAMPLE_COUNT,
    .sample_rate = LA_SAMPLE_RATE,
    .number_channels = LA_ANALYZER_CHANNELS,
    .samples_to_psram = LA_ANALYZER_PSRAM,
    .meashure_timeout = LA_DEFAULT_TiMEOUT,
    .logic_analyzer_cb = sump_la_cb};
// hw parametrs
static logic_analyzer_hw_param_t la_hw;

static void sump_capture_and_send_samples()
{
    la_cfg.number_of_samples = readCount;
    la_cfg.sample_rate = PULSEVIEW_MAX_SAMPLE_RATE / (divider + 1);
    if (first_trigger_pin >= 0)
    {
        la_cfg.pin_trigger = la_cfg.pin[first_trigger_pin];
    }
    else
    {
        la_cfg.pin_trigger = -1;
    }

    la_cfg.trigger_edge = first_trigger_any ? GPIO_INTR_ANYEDGE : first_trigger_val ? GPIO_INTR_POSEDGE : GPIO_INTR_NEGEDGE;
    // SUMP: delayCount = Samples nach dem Trigger, der Rest ist Vorlauf
    la_cfg.pretrigger_samples = (first_trigger_pin >= 0 && delayCount > 0 && delayCount < readCount) ? readCount - delayCount : 0;
    // Text-Trigger: beliebig lange warten, der PC bricht mit SUMP_RESET ab
    la_cfg.meashure_timeout = (la_cfg.trigger_text_len > 0 && la_cfg.pretrigger_samples > 0) ? portMAX_DELAY : LA_DEFAULT_TiMEOUT;
    if (hold_next)
    {
        // lange Aufnahmen: Vorlauf auch über 262 k Samples, Wartezeit passend zur Aufnahmedauer
        la_cfg.pretrigger_samples = (first_trigger_pin >= 0 && hold_pre > 0 && hold_pre < readCount) ? hold_pre : 0;
        if (la_cfg.meashure_timeout != portMAX_DELAY && hold_timeout_ms > 0)
            la_cfg.meashure_timeout = pdMS_TO_TICKS(hold_timeout_ms) > 0 ? pdMS_TO_TICKS(hold_timeout_ms) : 1;
    }
    la_cfg.trigger_holdoff_us = la_cfg.trigger_text_len > 0 ? 0 : hoff_next; // nur beim Flanken-Trigger
    hoff_next = 0;
    // SUMP ohne "hold" wartet sonst nur 1 s: die Sperrzeit und eine Wiederholung des Signals passen dann nicht hinein
    if (la_cfg.trigger_holdoff_us > 0 && !hold_next && la_cfg.meashure_timeout != portMAX_DELAY)
        la_cfg.meashure_timeout += pdMS_TO_TICKS(2 * (la_cfg.trigger_holdoff_us / 1000) + 1000);
    held.buf = NULL; // die vorige Aufnahme gilt nicht mehr
    int err = start_logic_analyzer(&la_cfg);
    if (err)
    {
        if (hold_next)
        {
            hold_next = 0;
            char l[64];
            snprintf(l, sizeof(l), "LA:{\"done\":0,\"err\":%d}\n", err);
            sump_write_line(l);
        }
        return;
    }
}
static void sump_la_cb(uint8_t *buf, int cnt, int clk, int channels)
{
    if (hold_next)
    {
        hold_next = 0;
        char l[160];
        if (buf == NULL)
        {
            sump_write_line("LA:{\"done\":0}\n");
            return;
        }
        int bps = channels == 16 ? 2 : 1;
        int keep = channels != 4 && logic_analyzer_deep_owns(buf, (uint32_t)cnt * bps);
        if (keep)
        {
            held.buf = buf;
            held.count = cnt;
            held.bps = bps;
            held.gen = logic_analyzer_deep_generation();
            held.id = ++held_id;
        }
        snprintf(l, sizeof(l), "LA:{\"done\":1,\"held\":%d,\"id\":%lu,\"n\":%d,\"rate\":%d,\"ch\":%d,\"pre\":%d}\n",
                 keep, (unsigned long)(keep ? held.id : 0), cnt, clk, channels, la_cfg.pretrigger_samples);
        sump_write_line(l);
        if (keep)
            return;
        // sonst folgen die Daten wie bei SUMP
    }
    if (buf == NULL)
    {
        return;
    }
    // sigrok - data send on reverse order
    // psram - burst align - cnt may be less then readCnt -> send zero sample
    int zero_sample = 0;
    int diff = readCount - cnt;
    if (channels == 8)
    {
        uint8_t *bufff = (uint8_t *)buf + readCount - 1 - diff;
        for (int i = 0; i < readCount; i++)
        {
            if (i < diff) // zero sample
            {
                sump_write_data((uint8_t *)(&zero_sample), 1);
            }
            else
            {
                sump_write_data((uint8_t *)(bufff), 1);
                bufff--;
            }
        }
    }
    else if (channels == 16) // 16 channels
    {
        uint16_t *bufff = (uint16_t *)buf + readCount - 1 - diff;
        for (int i = 0; i < readCount; i++)
        {
            if (i < diff) // zero sample
            {
                sump_write_data((uint8_t *)(&zero_sample), 2);
            }
            else
            {
                sump_write_data((uint8_t *)(bufff), 2);
                bufff--;
            }
        }
    }
    else // 4 channels
    {
        uint8_t *bufff = (uint8_t *)buf + (readCount / 2) - 1 - diff;
        for (int i = 0; i < readCount; i++)
        {
            if (i < diff) // zero sample
            {
                sump_write_data((uint8_t *)(&zero_sample), 1);
            }
            else
            {
                if (i & 1)
                {
                    sump_writeByte(*bufff & 0xf);
                    bufff--;
                }
                else
                {
                    sump_writeByte((*bufff >> 4) & 0xf);
                }
            }
        }
    }
}

static void sump_write_line(const char *s)
{
    sump_write_data((uint8_t *)s, strlen(s));
}

// Gehört die Aufnahme noch zu dieser Nummer und liegt unverändert im Ring?
static int held_valid(uint32_t id)
{
    return held.buf && held.id == id && held.gen == logic_analyzer_deep_generation();
}

// Übersicht: Samples [from, from+count) auf cols Spalten. Je Spalte Wert am Anfang und Maske "hat gewechselt"
// (je bps Byte). Ein Puls bleibt so sichtbar, auch wenn er schmaler als eine Spalte ist.
static void sump_overview(uint32_t id, int from, int count, int cols)
{
    char l[120];
    if (!held_valid(id) || from < 0 || count <= 0 || from + count > held.count || cols <= 0 || cols > 8192 || cols > count)
    {
        sump_write_line("LA:{\"error\":\"range\"}\n");
        return;
    }
    const int bps = held.bps;
    static uint8_t out[512];
    const int per = 2 * bps, step = (int)sizeof(out) / per;
    // erst die Prüfsumme über alles, dann senden: zweimal rechnen ist billiger als die ganze Übersicht zu puffern
    uint32_t crc = 0;
    for (int pass = 0; pass < 2; pass++)
    {
        if (pass == 1)
        {
            snprintf(l, sizeof(l), "LA:{\"ovw\":%d,\"len\":%d,\"crc\":%lu}\n", cols, cols * per, (unsigned long)crc);
            sump_write_line(l);
        }
        for (int c0 = 0; c0 < cols; c0 += step)
        {
            int k = 0;
            for (int c = c0; c < cols && c < c0 + step; c++, k++)
            {
                int a = from + (int)((int64_t)count * c / cols), b = from + (int)((int64_t)count * (c + 1) / cols);
                if (bps == 1)
                {
                    const uint8_t *p = held.buf;
                    uint8_t f = p[a], acc = 0;
                    int i = a;
                    // vier Samples auf einmal, sobald ausgerichtet
                    while (i < b && ((uintptr_t)(p + i) & 3)) acc |= p[i++] ^ f;
                    uint32_t f4 = f * 0x01010101u, acc4 = 0;
                    for (; i + 4 <= b; i += 4) acc4 |= *(const uint32_t *)(p + i) ^ f4;
                    while (i < b) acc |= p[i++] ^ f;
                    acc |= (uint8_t)(acc4 | acc4 >> 8 | acc4 >> 16 | acc4 >> 24);
                    out[k * 2] = f;
                    out[k * 2 + 1] = acc;
                }
                else
                {
                    const uint16_t *p = (const uint16_t *)held.buf;
                    uint16_t f = p[a], acc = 0;
                    for (int i = a; i < b; i++) acc |= p[i] ^ f;
                    memcpy(out + k * 4, &f, 2);
                    memcpy(out + k * 4 + 2, &acc, 2);
                }
            }
            if (pass == 0)
                crc = esp_rom_crc32_le(crc, out, k * per);
            else
                sump_write_data(out, k * per);
        }
    }
}

static inline uint32_t held_at(const uint8_t *p, int i, int bps)
{
    return bps == 2 ? ((const uint16_t *)p)[i] : p[i];
}

// Lauflänge: je Abschnitt gleicher Samples der Wert (bps Byte) und die Länge (LEB128, 7 Bit je Byte).
// out == NULL: nur zählen. Digitale Signale wechseln selten; so schrumpft eine ruhige Aufnahme um ein Vielfaches.
static int rle_encode(const uint8_t *p, int count, int bps, int limit, void (*emit)(const uint8_t *, int))
{
    static uint8_t out[512];
    int n = 0, total = 0;
    for (int i = 0; i < count;)
    {
        uint32_t v = held_at(p, i, bps);
        int j = i + 1;
        if (bps == 1)
        {
            // schnell über gleiche Bytes: 4 auf einmal, sobald ausgerichtet
            while (j < count && ((uintptr_t)(p + j) & 3) && p[j] == v) j++;
            uint32_t v4 = v * 0x01010101u;
            while (j + 4 <= count && *(const uint32_t *)(p + j) == v4) j += 4;
            while (j < count && p[j] == v) j++;
        }
        else
            while (j < count && held_at(p, j, 2) == v) j++;
        uint32_t run = (uint32_t)(j - i);
        uint8_t rec[8];
        int k = 0;
        rec[k++] = (uint8_t)v;
        if (bps == 2) rec[k++] = (uint8_t)(v >> 8);
        do { rec[k++] = (uint8_t)((run & 0x7F) | (run > 0x7F ? 0x80 : 0)); run >>= 7; } while (run);
        total += k;
        if (total > limit) return -1; // größer als roh: lieber roh senden
        if (emit)
        {
            if (n + k > (int)sizeof(out)) { emit(out, n); n = 0; }
            memcpy(out + n, rec, k);
            n += k;
        }
        i = j;
    }
    if (emit && n) emit(out, n);
    return total;
}

static void emit_serial(const uint8_t *b, int n)
{
    sump_write_data((uint8_t *)b, n);
}

// Ausschnitt: Samples [from, from+count) vorwärts, Kopfzeile mit Länge und CRC-32 der Samples.
// "rle":1 = Lauflänge (nur wenn kleiner), sonst die Samples roh.
static void sump_raw(uint32_t id, int from, int count, int allow_rle)
{
    char l[140];
    if (!held_valid(id) || from < 0 || count <= 0 || from + count > held.count || count * held.bps > 1024 * 1024)
    {
        sump_write_line("LA:{\"error\":\"range\"}\n");
        return;
    }
    const uint8_t *p = held.buf + (size_t)from * held.bps;
    int len = count * held.bps;
    uint32_t crc = esp_rom_crc32_le(0, p, len);
    int rle = allow_rle ? rle_encode(p, count, held.bps, len - 1, NULL) : -1;
    snprintf(l, sizeof(l), "LA:{\"raw\":%d,\"len\":%d,\"crc\":%lu,\"rle\":%d}\n", count, rle >= 0 ? rle : len, (unsigned long)crc, rle >= 0);
    sump_write_line(l);
    if (rle >= 0)
        rle_encode(p, count, held.bps, len - 1, emit_serial);
    else
        sump_write_data((uint8_t *)p, len);
}

// Befehle des Auslesens; 0 = nicht zuständig (dann beantwortet die Firmware die Zeile)
static int sump_readout_command(const char *line)
{
    if (strcmp(line, "cap") == 0)
    {
        logic_analyzer_hw_param_t hw8 = {.current_channels = 8}, hw16 = {.current_channels = 16};
        logic_analyzer_get_hw_param(&hw8);
        logic_analyzer_get_hw_param(&hw16);
        logic_analyzer_deep_info_t d;
        logic_analyzer_deep_info(&d);
        char l[340];
        snprintf(l, sizeof(l), "LA:{\"readout\":2,\"fast8\":%d,\"fast16\":%d,\"deep\":%d,\"deep8\":%lu,\"deep16\":%lu,\"rate8\":%d,\"rate16\":%d,\"held\":%lu,\"baudmax\":%d,\"deepmax8\":%lu,\"deepmax16\":%lu,\"ring\":%lu,\"hoff\":1}\n",
                 hw8.max_sample_cnt, hw16.max_sample_cnt, d.ready, (unsigned long)d.max_samples_8, (unsigned long)d.max_samples_16,
                 d.max_rate_8, d.max_rate_16, (unsigned long)(held_valid(held.id) ? held.id : 0),
#ifdef LA_SERIAL_CAN_SET_BAUD
                 5000000,
#else
                 0,
#endif
                 (unsigned long)d.ring_max_8, (unsigned long)d.ring_max_16, (unsigned long)d.ring_bytes);
        sump_write_line(l);
        return 1;
    }
    if (strncmp(line, "hoff ", 5) == 0)
    {
        // Hold-off (Sperrzeit) in µs für die nächste Aufnahme, höchstens 10 s
        long us = atol(line + 5);
        hoff_next = us > 0 ? (us > 10000000 ? 10000000 : (uint32_t)us) : 0;
        char l[48];
        snprintf(l, sizeof(l), "LA:{\"ok\":1,\"hoff\":%lu}\n", (unsigned long)hoff_next);
        sump_write_line(l);
        return 1;
    }
    if (strncmp(line, "hold ", 5) == 0)
    {
        int n = 0, pre = 0, ms = 0;
        if (sscanf(line + 5, "%d %d %d", &n, &pre, &ms) >= 1 && n > 0)
        {
            readCount = n;
            delayCount = n - (pre > 0 && pre < n ? pre : 0);
            hold_pre = pre > 0 && pre < n ? pre : 0;
            hold_timeout_ms = ms;
            hold_next = 1;
            sump_write_line("LA:{\"ok\":1}\n");
        }
        else
            sump_write_line("LA:{\"ok\":0}\n");
        return 1;
    }
    if (strncmp(line, "ovw ", 4) == 0)
    {
        unsigned long id = 0;
        int from = 0, count = 0, cols = 0;
        sscanf(line + 4, "%lu %d %d %d", &id, &from, &count, &cols);
        sump_overview((uint32_t)id, from, count, cols);
        return 1;
    }
    if (strncmp(line, "raw ", 4) == 0)
    {
        unsigned long id = 0;
        int from = 0, count = 0, rle = 0;
        sscanf(line + 4, "%lu %d %d %d", &id, &from, &count, &rle); // 4. Wert 1: Lauflänge erlaubt
        sump_raw((uint32_t)id, from, count, rle);
        return 1;
    }
    if (strncmp(line, "ring ", 5) == 0)
    {
        // PSRAM-Ring in MB (1–5): der PC vergrößert ihn, wenn eine längere Aufnahme gewünscht ist
        int mb = atoi(line + 5);
        uint32_t got = mb >= 1 && mb <= 5 ? logic_analyzer_deep_set_ring((uint32_t)mb * 1024 * 1024) : 0;
        if (got)
            held.buf = NULL;
        logic_analyzer_deep_info_t d;
        logic_analyzer_deep_info(&d);
        char l[120];
        snprintf(l, sizeof(l), "LA:{\"ok\":%d,\"ring\":%lu,\"deep8\":%lu,\"deep16\":%lu}\n", got ? 1 : 0,
                 (unsigned long)d.ring_bytes, (unsigned long)d.max_samples_8, (unsigned long)d.max_samples_16);
        sump_write_line(l);
        return 1;
    }
    if (strncmp(line, "baud ", 5) == 0)
    {
        int b = atoi(line + 5);
        if (b != 0 && (b < 115200 || b > 5000000))
        {
            sump_write_line("LA:{\"ok\":0}\n");
            return 1;
        }
        sump_write_line("LA:{\"ok\":1}\n"); // noch mit der alten Baudrate
        if (b == 0)
        {
            logic_analyzer_serial_set_baud(0);
            fast_baud = 0;
            return 1;
        }
        if (!logic_analyzer_serial_set_baud(b))
            return 1;
        // Handschlag: Erst wenn der PC auf der neuen Baudrate sauber "0xE0 ok\n" schickt, gilt sie. Verstümmelte
        // Bytes werden hier nur gesammelt, nie als Befehl ausgeführt; sonst sofort zurück zur Grundeinstellung.
        char got[16];
        int n = 0;
        TickType_t end = xTaskGetTickCount() + pdMS_TO_TICKS(500);
        while (n < (int)sizeof(got) && xTaskGetTickCount() < end)
        {
            if (logic_analyzer_serial_read_timeout(got + n, 1, end - xTaskGetTickCount()) != 1)
                break;
            if (got[n++] == '\n')
                break;
        }
        if (n == 4 && memcmp(got, "\xE0ok\n", 4) == 0)
        {
            fast_baud = b;
            sump_write_line("LA:{\"ok\":1}\n");
        }
        else
        {
            logic_analyzer_serial_set_baud(0);
            fast_baud = 0;
        }
        return 1;
    }
    return 0;
}

static void sump_getCmd4(uint8_t *cmd)
{
    for (int i = 0; i < 4; i++)
        cmd[i] = sump_getCmd();
}
// Auf der schnellen Leitung nie ewig warten: bleibt sie 3 s still (auch mitten in einem Befehl, z. B. nach
// verstümmelten Bytes), gilt wieder die Grundeinstellung. Dann kommt 0 = SUMP-Reset zurück, das stört nicht.
static uint8_t sump_getCmd()
{
    uint8_t buf = 0;
    if (fast_baud)
    {
        if (logic_analyzer_serial_read_timeout((char *)&buf, 1, pdMS_TO_TICKS(FAST_BAUD_IDLE_MS)) != 1)
        {
            logic_analyzer_serial_set_baud(0);
            fast_baud = 0;
            return 0;
        }
        return buf;
    }
    logic_analyzer_serial_read_bytes((char *) &buf, 1);
    return buf;
}
static void sump_write_data(uint8_t *buf, int len)
{
    logic_analyzer_serial_write_bytes( (const char *)buf, len);
}
static void sump_writeByte(uint8_t byte)
{
    logic_analyzer_serial_write_bytes( (const char *) &byte, 1);
}

// loop read sump command
static void logic_analyzer_sump_task(void *arg)
{
    // read hw parametrs -> remove -> may by on metadata
    la_hw.current_channels = la_cfg.number_channels;
    la_hw.current_psram = la_cfg.samples_to_psram;
    logic_analyzer_get_hw_param(&la_hw);

    logic_analyzer_serial_init();
    logic_analyzer_warmup();

    while (1)
    {
        uint8_t cmd = sump_getCmd();
        sump_cmd_parser(cmd);
    }
}
void logic_analyzer_sump(void)
{
    xTaskCreate(logic_analyzer_sump_task, "sump_task", 2048 * 4, NULL, 1, NULL);
}

/*
 *   @brief main sump command loop
 *   @param cmdByte - data byte from uart
 */
static void sump_cmd_parser(uint8_t cmdByte)
{
    static int trigger = 0;
    static int trigger_values = 0;
    union ucmd
    {
        uint32_t u_cmd32;
        uint16_t u_cmd16[2];
        uint8_t u_cmd8[4];
    } cmd;
    la_status_activity(LA_SOURCE_USB);
    if (fast_baud && cmdByte != SUMP_EXT_LINE)
    {
        // Auf der schnellen Leitung schickt der PC nur Erweiterungszeilen. Alles andere ist verstümmelt
        // (falsche Baudrate) oder ein Abbruch: zurück zur Grundeinstellung, verstümmelte Bytes nicht ausführen.
        logic_analyzer_serial_set_baud(0);
        fast_baud = 0;
        if (cmdByte != SUMP_RESET)
            return;
    }
    switch (cmdByte)
    {
    case SUMP_RESET:
        logic_analyzer_abort_text_wait();
        if (!logic_analyzer_is_running())
        {
            hoff_next = 0;
            hold_next = 0; // "hold" ohne Arm verworfen: die nächste SUMP-Aufnahme (z. B. PulseView) bleibt ohne Kopfzeile
        }
        break;
    case SUMP_SET_TEXT_BAUD:
        sump_getCmd4(cmd.u_cmd8);
        la_cfg.trigger_text_baud = cmd.u_cmd32;
        la_cfg.trigger_text_len = 0;
        break;
    case SUMP_ADD_TEXT_BYTES:
        sump_getCmd4(cmd.u_cmd8);
        for (int i = 1; i <= cmd.u_cmd8[0] && i < 4; i++)
            if (la_cfg.trigger_text_baud > 0 && la_cfg.trigger_text_len < LA_TRIGGER_TEXT_MAX)
                la_cfg.trigger_text[la_cfg.trigger_text_len++] = cmd.u_cmd8[i];
        break;
    case SUMP_QUERY:
        sump_write_data((uint8_t *)"1ALS", 4);
        break;
    case SUMP_ARM:
        sump_capture_and_send_samples();
        break;
    case SUMP_TRIGGER_MASK_CH_A:
        sump_getCmd4(cmd.u_cmd8);
        trigger = cmd.u_cmd32 & 0xffff;
        first_trigger_any = 0;
        first_trigger_pin = -1; // trigger not defined
        if (trigger)
        {
            for (int i = 0; i < 16; i++)
                if ((trigger >> i) & 0x1)
                {
                    first_trigger_pin = i; // only one trigger pin
                    break;
                }
        }
        break;
    case SUMP_TRIGGER_VALUES_CH_A:
        sump_getCmd4(cmd.u_cmd8);
        trigger_values = cmd.u_cmd32 & 0xffff;
        first_trigger_val = 0;
        if (trigger)
        {
            first_trigger_val = (trigger_values >> first_trigger_pin) & 1; // 0/1 value trigger
        }
        break;
    case SUMP_TRIGGER_MASK_CH_B:
        sump_getCmd4(cmd.u_cmd8);
        first_trigger_any = first_trigger_pin >= 0 && ((cmd.u_cmd32 >> first_trigger_pin) & 1);
        break;
    case SUMP_TRIGGER_MASK_CH_C:
    case SUMP_TRIGGER_MASK_CH_D:
    case SUMP_TRIGGER_VALUES_CH_B:
    case SUMP_TRIGGER_VALUES_CH_C:
    case SUMP_TRIGGER_VALUES_CH_D:
    case SUMP_TRIGGER_CONFIG_CH_A:
    case SUMP_TRIGGER_CONFIG_CH_B:
    case SUMP_TRIGGER_CONFIG_CH_C:
    case SUMP_TRIGGER_CONFIG_CH_D:
        sump_getCmd4(cmd.u_cmd8);
        break;
    case SUMP_SET_DIVIDER: // divider from freq ????
        sump_getCmd4(cmd.u_cmd8);
        divider = cmd.u_cmd32 & 0xffffff;
        break;
    case SUMP_SET_READ_DELAY_COUNT: // samples or bytes ??????
        sump_getCmd4(cmd.u_cmd8);
        readCount = ((cmd.u_cmd16[0] & 0xffff) + 1) * 4;
        delayCount = ((cmd.u_cmd16[1] & 0xffff) + 1) * 4;
        break;
    case SUMP_SET_BIG_READ_CNT: // samples or bytes ??????
        sump_getCmd4(cmd.u_cmd8);
        readCount = (cmd.u_cmd32 + 1) * 4;
        delayCount = readCount; // großer Zähler: ohne Vorlauf
        break;

    case SUMP_SET_FLAGS:
        sump_getCmd4(cmd.u_cmd8);
        break;
    case SUMP_GET_METADATA:
        sump_get_metadata();
        break;
    case SUMP_EXT_LINE: // Geräteinfo, WLAN einrichten usw. (Firmware beantwortet es)
    {
        char line[200];
        int n = 0;
        uint8_t c;
        int was_fast = fast_baud;
        while ((c = sump_getCmd()) != '\n')
        {
            if (was_fast && !fast_baud)
                break; // Zeile auf der schnellen Leitung abgerissen (3 s Ruhe): verwerfen, nicht auf ihr Ende warten
            if (n < (int)sizeof(line) - 1) line[n++] = (char)c;
        }
        if (was_fast && !fast_baud)
            break;
        line[n] = 0;
        if (sump_readout_command(line))
            break;
        if (fast_baud)
        {
            logic_analyzer_serial_set_baud(0); // unbekannte Zeile auf der schnellen Leitung: verstümmelt
            fast_baud = 0;
            break;
        }
        static char reply[1024];
        int len = la_ext_command(line, reply, sizeof(reply));
        if (len > 0)
        {
            sump_write_data((uint8_t *)"LA:", 3);
            sump_write_data((uint8_t *)reply, len);
            sump_writeByte('\n');
        }
        break;
    }
    case SUMP_SELF_TEST:
        break;
    default:
        break;
    }
}

static void sump_get_metadata()
{
    // read hw parametrs
    la_hw.current_channels = la_cfg.number_channels;
    la_hw.current_psram = la_cfg.samples_to_psram;
    logic_analyzer_get_hw_param(&la_hw);
    /* device name */
    sump_writeByte((uint8_t)0x01);
    sump_write_data((uint8_t *)"ESP32", 6);
    /* firmware version */
    sump_writeByte((uint8_t)0x02);
#if defined(CONFIG_IDF_TARGET_ESP32) || defined(CONFIG_IDF_TARGET_ESP32S3)
    sump_write_data((uint8_t *)"0.04-text-pre", 14); // "-pre": kann Vorlauf (delayCount < readCount), "-text": Text-Trigger; ab 0.04 bricht Reset jedes Warten ab
#else
    sump_write_data((uint8_t *)"0.00", 5);
#endif
    /* sample memory */
    uint32_t capture_size = (la_hw.current_channels > 4) ? (la_hw.max_sample_cnt * (la_hw.current_channels / 8)) : la_hw.max_sample_cnt; // buff size bytes. 4 channels send as 8 channels
    sump_writeByte((uint8_t)0x21);
    sump_writeByte((uint8_t)(capture_size >> 24) & 0xFF);
    sump_writeByte((uint8_t)(capture_size >> 16) & 0xFF);
    sump_writeByte((uint8_t)(capture_size >> 8) & 0xFF);
    sump_writeByte((uint8_t)(capture_size >> 0) & 0xFF);
    /* sample rate defined on HW */
    uint32_t capture_speed = la_hw.max_sample_rate;
    sump_writeByte((uint8_t)0x23);
    sump_writeByte((uint8_t)(capture_speed >> 24) & 0xFF);
    sump_writeByte((uint8_t)(capture_speed >> 16) & 0xFF);
    sump_writeByte((uint8_t)(capture_speed >> 8) & 0xFF);
    sump_writeByte((uint8_t)(capture_speed >> 0) & 0xFF);
    /* number of probes */
    sump_writeByte((uint8_t)0x40);
    sump_writeByte((la_hw.current_channels > 4) ? ((uint8_t)la_hw.current_channels & 0xff) : 8); // 8/16 -> 4 channels send as 8 channels
    /* protocol version (2) */
    sump_writeByte((uint8_t)0x41);
    sump_writeByte((uint8_t)0x02);
    /* end of data */
    sump_writeByte((uint8_t)0x00);
}
