// Prüfbefehl für den Tief-Modus (docs/en/memory-architecture.md, Schritt 2) über USB:
//   0xE0 "deep?\n"                                   → Zustand und Werte der letzten Tief-Aufnahme
//   0xE0 "deep <rate> <samples> <pre> [ch] [chk] [trig]\n"
//        rate     Abtastrate in Hz, samples/pre wie bei SUMP, ch = 8 oder 16
//        chk      Kanal, der intern (GPIO-Matrix) auf den PWM-Testpin gelegt und geprüft wird; -1 = keiner.
//                 Kein Draht nötig, kein Kanal-Pin wird getrieben: der Kanal liest für diese Aufnahme GPIO 38 statt seines Pins.
//                 Für die Aufnahme läuft die PWM mit 100 Samples Periode, danach wieder mit 1 kHz.
//                 Kanal-Pins werden nie getrieben (auf der Trägerplatine treibt sie der 74LVC245).
//        pin      Testpin der PWM, Standard der PWM-Pin des Entwicklermodus. Ist der Entwicklermodus aus, darf es jeder
//                 der freien Testpins sein; die PWM läuft dann nur während der Prüfaufnahme.
//        wire     1 = Kanal chk liest seinen eigenen Pin (Draht vom Testpin auf den Kanal), 0 = intern (Standard)
//        text     1 = Text-Trigger "packet 3" auf Kanal trig, intern vom UART-Testpin gelesen (Entwicklermodus).
//                 Prüft, wie weit das Ende der Zeichenfolge in den Daten vom Vorlauf-Punkt entfernt ist (text_end_diff).
//        trig     Kanal des Triggers (steigende Flanke); -1 = ohne Trigger. Standard: chk
//   Antwort: Werte der Aufnahme und die Prüfung jeder Flanke des Signals über die ganze Aufnahme
//   (vertauschte, fehlende oder alte Blöcke ergeben einen Phasensprung und damit einen falschen Abstand).
#include <string.h>
#include <stdio.h>
#include <stdlib.h>
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "freertos/semphr.h"
#include "driver/gpio.h"
#include "esp_heap_caps.h"
#include "esp_timer.h"
#include "cJSON.h"
#include "logic_analyzer_hal.h"
#include "la_ext.h"
#include "sdkconfig.h"

#define SIG_PERIOD 100 // Samples je Periode des Prüfsignals

static const int chan_pins[16] = {CONFIG_ANALYZER_CHAN_0, CONFIG_ANALYZER_CHAN_1, CONFIG_ANALYZER_CHAN_2, CONFIG_ANALYZER_CHAN_3,
                                  CONFIG_ANALYZER_CHAN_4, CONFIG_ANALYZER_CHAN_5, CONFIG_ANALYZER_CHAN_6, CONFIG_ANALYZER_CHAN_7,
                                  CONFIG_ANALYZER_CHAN_8, CONFIG_ANALYZER_CHAN_9, CONFIG_ANALYZER_CHAN_10, CONFIG_ANALYZER_CHAN_11,
                                  CONFIG_ANALYZER_CHAN_12, CONFIG_ANALYZER_CHAN_13, CONFIG_ANALYZER_CHAN_14, CONFIG_ANALYZER_CHAN_15};

static logic_analyzer_config_t cfg;
static SemaphoreHandle_t done;
static int g_sig = -1, g_pre = 0, g_sig_hz = 0, g_text_ch = -1, g_text_end = -1;
static double g_half = 0; // erwartete halbe Periode in Samples (aus der wirklichen Abtastrate)
static struct
{
    int got, samples, rate, edges, bad, first_bad, min_iv, max_iv, trig_ok, trig_level_before, trig_level_at;
    int bad_at[8], bad_iv[8]; // die ersten Abweichungen: Stelle und Abstand
    char dump[200];           // Bytes um die erste Abweichung (Fehlersuche)
} res;

static inline int bit_at(const uint8_t *buf, int i, int bit, int bps)
{
    return bps == 2 ? (((const uint16_t *)buf)[i] >> bit) & 1 : (buf[i] >> bit) & 1;
}

static void cb(uint8_t *buf, int samples, int rate, int channels)
{
    memset(&res, 0, sizeof(res));
    res.first_bad = -1;
    if (buf)
    {
        res.got = 1;
        res.samples = samples;
        res.rate = rate;
        int bps = channels / 8;
        if (g_sig >= 0 && g_sig_hz > 0)
        {
            g_half = (double)rate / g_sig_hz / 2;
            res.min_iv = 1 << 30;
            int prev = bit_at(buf, 0, g_sig, bps), last_edge = -1;
            for (int i = 1; i < samples; i++)
            {
                int cur = bit_at(buf, i, g_sig, bps);
                if (cur == prev)
                    continue;
                prev = cur;
                if (last_edge >= 0)
                {
                    int iv = i - last_edge;
                    if (iv < res.min_iv)
                        res.min_iv = iv;
                    if (iv > res.max_iv)
                        res.max_iv = iv;
                    if (iv < g_half - 2 || iv > g_half + 2)
                    {
                        if (res.bad < 8)
                        {
                            res.bad_at[res.bad] = i;
                            res.bad_iv[res.bad] = iv;
                        }
                        res.bad++;
                        if (res.first_bad < 0)
                            res.first_bad = i;
                    }
                }
                last_edge = i;
                res.edges++;
            }
            if (res.bad > 0)
            {
                int from = (res.bad_at[0] - 16) * bps, len = 0;
                if (from < 0)
                    from = 0;
                for (int k = 0; k < 64 && from + k < samples * bps; k++)
                    len += snprintf(res.dump + len, sizeof(res.dump) - len, "%02x", buf[from + k]);
            }
            if (g_pre > 0 && g_pre < samples)
            {
                res.trig_level_before = bit_at(buf, g_pre - 1, g_sig, bps);
                res.trig_level_at = bit_at(buf, g_pre, g_sig, bps);
                res.trig_ok = res.trig_level_before == 0 && res.trig_level_at == 1;
            }
        }
    }
    // Text-Trigger: UART (115200, 8N1) auf Kanal g_text_ch entschlüsseln, Ende von "packet 3" suchen
    g_text_end = -1;
    if (buf && g_text_ch >= 0)
    {
        int bps = channels / 8;
        double bit = (double)rate / 115200;
        const char *pat = "packet 3";
        int matched = 0;
        for (int i = 1; i + (int)(10 * bit) < samples;)
        {
            if (!(bit_at(buf, i - 1, g_text_ch, bps) == 1 && bit_at(buf, i, g_text_ch, bps) == 0))
            {
                i++;
                continue;
            }
            int c = 0;
            for (int b = 0; b < 8; b++)
                c |= bit_at(buf, i + (int)((1.5 + b) * bit), g_text_ch, bps) << b;
            int end = i + (int)(10 * bit); // Ende des Stoppbits
            matched = (c == pat[matched]) ? matched + 1 : (c == pat[0] ? 1 : 0);
            if (matched == 8)
            {
                g_text_end = end;
                if (end >= g_pre)
                    break; // das erste Vorkommen ab dem Vorlauf-Punkt
                matched = 0;
            }
            i = i + (int)(9.5 * bit);
        }
    }
    xSemaphoreGive(done);
}

static void add_info(cJSON *o)
{
    logic_analyzer_deep_info_t d;
    logic_analyzer_deep_info(&d);
    cJSON_AddNumberToObject(o, "ready", d.ready);
    cJSON_AddNumberToObject(o, "ring_bytes", d.ring_bytes);
    cJSON_AddNumberToObject(o, "max_samples_8", d.max_samples_8);
    cJSON_AddNumberToObject(o, "max_samples_16", d.max_samples_16);
    cJSON_AddNumberToObject(o, "max_rate_8", d.max_rate_8);
    cJSON_AddNumberToObject(o, "max_rate_16", d.max_rate_16);
    cJSON_AddNumberToObject(o, "used", d.used);
    cJSON_AddNumberToObject(o, "sram_blocks", d.sram_blocks);
    cJSON_AddNumberToObject(o, "blocks", d.blocks_total);
    cJSON_AddNumberToObject(o, "copies", d.copies);
    cJSON_AddNumberToObject(o, "gaps", d.gaps);
    cJSON_AddNumberToObject(o, "lag_max", d.lag_max);
    cJSON_AddNumberToObject(o, "err", d.err);
    cJSON_AddNumberToObject(o, "window_ok", d.window_ok);
    cJSON_AddNumberToObject(o, "first_bad_block", d.first_bad_block);
    cJSON_AddNumberToObject(o, "window_start", d.window_start);
    cJSON_AddNumberToObject(o, "rotated", d.rotated);
    cJSON_AddNumberToObject(o, "drain_us", d.drain_us);
    cJSON_AddNumberToObject(o, "extract_us", d.extract_us);
    cJSON_AddNumberToObject(o, "dma_cam", d.dma_cam);
    cJSON_AddStringToObject(o, "dbg", logic_analyzer_ring_debug());
    cJSON_AddNumberToObject(o, "dma_free", heap_caps_get_free_size(MALLOC_CAP_DMA));
    cJSON_AddNumberToObject(o, "psram_free", heap_caps_get_free_size(MALLOC_CAP_SPIRAM));
}

// Nur die freien Testpins (nie Kanal-, Flash-, PSRAM-, USB-, UART0-, Strapping-, LED- oder Taktpins)
static int test_pin_ok(int pin, int dev)
{
#if CONFIG_LA_TESTSIGNAL
    if (dev)
        return pin == CONFIG_LA_TEST_CLOCK_PIN; // die übrigen Testpins senden gerade I2C, SPI und UART
    const int pins[] = {CONFIG_LA_TEST_CLOCK_PIN, CONFIG_LA_TEST_UART_TX_PIN, CONFIG_LA_TEST_I2C_SDA_PIN, CONFIG_LA_TEST_I2C_SCL_PIN,
                        CONFIG_LA_TEST_SPI_CLK_PIN, CONFIG_LA_TEST_SPI_MOSI_PIN, CONFIG_LA_TEST_SPI_CS_PIN};
    for (int i = 0; i < (int)(sizeof(pins) / sizeof(pins[0])); i++)
        if (pin >= 0 && pins[i] == pin)
            return 1;
#endif
    (void)pin;
    (void)dev;
    return 0;
}

int la_deeptest(const char *args, char *reply, int max)
{
    cJSON *o = cJSON_CreateObject();
    if (args[0] == '?')
    {
        add_info(o);
        goto out;
    }
    int rate = 0, samples = 0, pre = 0, ch = 8, sig = -1, trig = -2, pwm_pin = -1, wire = 0, text = 0;
#if CONFIG_LA_TESTSIGNAL
    pwm_pin = CONFIG_LA_TEST_CLOCK_PIN;
#endif
    int n = sscanf(args, "%d %d %d %d %d %d %d %d %d", &rate, &samples, &pre, &ch, &sig, &trig, &pwm_pin, &wire, &text);
    if (n < 3 || (ch != 8 && ch != 16) || sig >= ch || trig >= ch)
    {
        cJSON_AddStringToObject(o, "error", "usage: deep <rate> <samples> <pre> [ch] [chk] [trig]");
        goto out;
    }
    if (trig == -2)
        trig = sig;
    int dev = la_dev_mode();
    if (sig >= 0 && !test_pin_ok(pwm_pin, dev))
    {
        cJSON_AddStringToObject(o, "error", "pin: only a free test pin; with developer mode on only its PWM pin");
        goto out;
    }
    if (!done)
        done = xSemaphoreCreateBinary();
    xSemaphoreTake(done, 0);
    memset(&cfg, 0, sizeof(cfg));
    for (int i = 0; i < 16; i++)
        cfg.pin[i] = i < ch ? chan_pins[i] : -1;
    if (sig >= 0 && !wire)
        cfg.pin[sig] = pwm_pin; // intern über die GPIO-Matrix: Kanal sig liest den PWM-Testpin
#if CONFIG_LA_TESTSIGNAL
    if (text && trig >= 0 && trig != sig)
    {
        cfg.pin[trig] = CONFIG_LA_TEST_UART_TX_PIN; // intern: Kanal trig liest den UART-Testpin
        static const char pat[] = "packet 3";
        cfg.trigger_text_len = sizeof(pat) - 1;
        memcpy(cfg.trigger_text, pat, cfg.trigger_text_len);
        cfg.trigger_text_baud = 115200;
    }
#endif
    g_text_ch = cfg.trigger_text_len ? trig : -1;
    cfg.pin_trigger = trig >= 0 ? cfg.pin[trig] : -1;
    cfg.trigger_edge = GPIO_INTR_POSEDGE;
    cfg.number_of_samples = samples;
    cfg.pretrigger_samples = trig >= 0 ? pre : 0;
    cfg.sample_rate = rate;
    cfg.number_channels = ch;
    cfg.logic_analyzer_cb = cb;
    int64_t wait_ms = (int64_t)samples * 1000 / (rate > 0 ? rate : 1) * 2 + 3000;
    if (cfg.trigger_text_len)
        wait_ms += 6000; // "packet 3" kommt alle 5 s
    cfg.meashure_timeout = pdMS_TO_TICKS(wait_ms);
    g_sig = sig;
    g_sig_hz = 0;
    g_pre = cfg.pretrigger_samples;
    int sig_hz = 0;
    if (sig >= 0)
    {
        sig_hz = la_testsig_pwm_pin(pwm_pin, rate / SIG_PERIOD);
        g_sig_hz = sig_hz;
        if (!sig_hz)
        {
            cJSON_AddStringToObject(o, "error", "PWM test signal did not start");
            goto out;
        }
    }
    int64_t t0 = esp_timer_get_time();
    esp_err_t err = start_logic_analyzer(&cfg);
    cJSON_AddStringToObject(o, "start", esp_err_to_name(err));
    if (err == ESP_OK)
    {
        if (xSemaphoreTake(done, pdMS_TO_TICKS(wait_ms + 2000)) != pdTRUE)
            cJSON_AddStringToObject(o, "error", "no callback");
        cJSON_AddNumberToObject(o, "ms", (double)(esp_timer_get_time() - t0) / 1000.0);
        for (int i = 0; i < 50 && logic_analyzer_is_running(); i++)
            vTaskDelay(pdMS_TO_TICKS(10));
    }
    if (sig >= 0)
    {
        if (dev && pwm_pin == CONFIG_LA_TEST_CLOCK_PIN)
            la_testsig_pwm(0); // wieder 1 kHz
        else
            la_testsig_pwm_off(pwm_pin);
    }
    if (err == ESP_OK)
    {
        cJSON *r = cJSON_AddObjectToObject(o, "data");
        cJSON_AddNumberToObject(r, "got", res.got);
        cJSON_AddNumberToObject(r, "samples", res.samples);
        cJSON_AddNumberToObject(r, "rate", res.rate);
        if (sig >= 0)
        {
            cJSON_AddNumberToObject(r, "sig_hz", sig_hz);
            cJSON_AddNumberToObject(r, "half", g_half);
            cJSON_AddNumberToObject(r, "edges", res.edges);
            cJSON_AddNumberToObject(r, "bad", res.bad);
            cJSON_AddNumberToObject(r, "first_bad", res.first_bad);
            cJSON_AddNumberToObject(r, "min_iv", res.min_iv);
            cJSON_AddNumberToObject(r, "max_iv", res.max_iv);
            cJSON_AddNumberToObject(r, "trig_ok", res.trig_ok);
            if (g_text_ch >= 0)
                cJSON_AddNumberToObject(r, "text_end_diff", g_text_end >= 0 ? g_text_end - g_pre : -999999);
            cJSON_AddStringToObject(r, "dump", res.dump);
            cJSON *ba = cJSON_AddArrayToObject(r, "bad_at"), *bi = cJSON_AddArrayToObject(r, "bad_iv");
            for (int i = 0; i < res.bad && i < 8; i++)
            {
                cJSON_AddItemToArray(ba, cJSON_CreateNumber(res.bad_at[i]));
                cJSON_AddItemToArray(bi, cJSON_CreateNumber(res.bad_iv[i]));
            }
        }
    }
    add_info(cJSON_AddObjectToObject(o, "deep"));
out:
    if (!cJSON_PrintPreallocated(o, reply, max, false))
        reply[0] = 0;
    cJSON_Delete(o);
    return strlen(reply);
}
