// Messversuch für den zweistufigen Speicher (docs/en/memory-architecture.md, Schritt 1):
// Wie schnell kopiert GDMA (esp_async_memcpy) 4-KB-Blöcke dauerhaft vom internen SRAM in einen PSRAM-Ring –
// im Leerlauf und während die Kamera-Erfassung mit 20/40/80 MHz in ihren SRAM-Ring schreibt?
// Aufruf über USB: 0xE0 "membench [burst 16|32|64]\n" → LA:{json}
#include <string.h>
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "freertos/semphr.h"
#include "sdkconfig.h"
#include "soc/soc_caps.h"
#if SOC_GDMA_SUPPORTED
#include "esp_async_memcpy.h"
#include "esp_heap_caps.h"
#include "esp_timer.h"
#include "esp_log.h"
#include "driver/gpio.h"
#include "cJSON.h"
#include "logic_analyzer_hal.h"
#include "sdkconfig.h"

#endif
#include <stdio.h>
#include "esp_err.h"

#if !SOC_GDMA_SUPPORTED
// Der normale ESP32 hat keine GDMA: Messung nicht möglich
int la_membench(int burst, char *reply, int max)
{
    (void)burst;
    return snprintf(reply, max, "{\"error\":\"no GDMA on this chip\"}");
}
#else
#define BLOCK 4096
#define SRC_BLOCKS 8
#define RING_BYTES (2 * 1024 * 1024)
#define COPY_BYTES (16 * 1024 * 1024)

static const char *TAG = "membench";
static SemaphoreHandle_t done_sem;

static bool IRAM_ATTR copy_done(async_memcpy_handle_t h, async_memcpy_event_t *e, void *arg)
{
    BaseType_t woken = pdFALSE;
    xSemaphoreGiveFromISR(done_sem, &woken);
    return woken == pdTRUE;
}

static void dummy_cb(uint8_t *buf, int samples, int rate, int ch) { (void)buf; (void)samples; (void)rate; (void)ch; }

// GDMA: COPY_BYTES in 4-KB-Blöcken, höchstens `backlog` gleichzeitig. Ergebnis MB/s, < 0 bei Fehler.
static double gdma_rate(async_memcpy_handle_t h, uint8_t *src, uint8_t *dst, int backlog)
{
    int blocks = COPY_BYTES / BLOCK, ring_blocks = RING_BYTES / BLOCK, inflight = 0;
    int64_t t0 = esp_timer_get_time();
    for (int i = 0; i < blocks; i++) {
        if (inflight >= backlog) { if (xSemaphoreTake(done_sem, pdMS_TO_TICKS(500)) != pdTRUE) return -1; inflight--; }
        esp_err_t err;
        while ((err = esp_async_memcpy(h, dst + (i % ring_blocks) * BLOCK, src + (i % SRC_BLOCKS) * BLOCK, BLOCK, copy_done, NULL)) == ESP_ERR_INVALID_STATE)
            vTaskDelay(1);
        if (err != ESP_OK) { ESP_LOGE(TAG, "async_memcpy: %s", esp_err_to_name(err)); return -2; }
        inflight++;
    }
    while (inflight-- > 0) if (xSemaphoreTake(done_sem, pdMS_TO_TICKS(500)) != pdTRUE) return -1;
    int64_t us = esp_timer_get_time() - t0;
    return (double)COPY_BYTES / us; // Byte/µs = MB/s
}

static double cpu_rate(uint8_t *src, uint8_t *dst)
{
    int blocks = COPY_BYTES / BLOCK, ring_blocks = RING_BYTES / BLOCK;
    int64_t t0 = esp_timer_get_time();
    for (int i = 0; i < blocks; i++) memcpy(dst + (i % ring_blocks) * BLOCK, src + (i % SRC_BLOCKS) * BLOCK, BLOCK);
    return (double)COPY_BYTES / (esp_timer_get_time() - t0);
}

// Kamera im Ring-Betrieb starten: Text-Trigger, der nie kommt, ohne Zeitgrenze → läuft bis zum Abbruch.
static logic_analyzer_config_t load_cfg;
static int camera_start(int rate)
{
    memset(&load_cfg, 0, sizeof(load_cfg));
    int pins[8] = {CONFIG_ANALYZER_CHAN_0, CONFIG_ANALYZER_CHAN_1, CONFIG_ANALYZER_CHAN_2, CONFIG_ANALYZER_CHAN_3,
                   CONFIG_ANALYZER_CHAN_4, CONFIG_ANALYZER_CHAN_5, CONFIG_ANALYZER_CHAN_6, CONFIG_ANALYZER_CHAN_7};
    for (int i = 0; i < 16; i++) load_cfg.pin[i] = i < 8 ? pins[i] : -1;
    load_cfg.pin_trigger = pins[7];
    load_cfg.trigger_edge = GPIO_INTR_NEGEDGE;
    load_cfg.number_of_samples = 60000;
    load_cfg.pretrigger_samples = 30000;
    load_cfg.sample_rate = rate;
    load_cfg.number_channels = 8;
    load_cfg.meashure_timeout = portMAX_DELAY;
    load_cfg.logic_analyzer_cb = dummy_cb;
    load_cfg.trigger_text_len = 8;
    load_cfg.trigger_text_baud = 115200;
    memcpy(load_cfg.trigger_text, "\x01\xfe\x02\xfd\x03\xfc\x04\xfb", 8);
    if (start_logic_analyzer(&load_cfg) != ESP_OK) return 0;
    vTaskDelay(pdMS_TO_TICKS(20));
    return logic_analyzer_is_running();
}

static void camera_stop(void)
{
    logic_analyzer_abort_text_wait();
    for (int i = 0; i < 50 && logic_analyzer_is_running(); i++) vTaskDelay(pdMS_TO_TICKS(10));
}

int la_membench(int burst, char *reply, int max)
{
    cJSON *o = cJSON_CreateObject();
    uint8_t *src = heap_caps_aligned_alloc(64, SRC_BLOCKS * BLOCK, MALLOC_CAP_DMA | MALLOC_CAP_INTERNAL);
    uint8_t *dst = heap_caps_aligned_alloc(64, RING_BYTES, MALLOC_CAP_SPIRAM);
    cJSON_AddNumberToObject(o, "psram_free", heap_caps_get_free_size(MALLOC_CAP_SPIRAM));
    cJSON_AddNumberToObject(o, "psram_block", heap_caps_get_largest_free_block(MALLOC_CAP_SPIRAM));
    async_memcpy_handle_t h = NULL;
    async_memcpy_config_t cfg = ASYNC_MEMCPY_DEFAULT_CONFIG();
    cfg.backlog = 16;
    cfg.dma_burst_size = burst;
    cJSON_AddNumberToObject(o, "burst", burst);
    done_sem = xSemaphoreCreateCounting(64, 0);
    esp_err_t err = (src && dst) ? esp_async_memcpy_install(&cfg, &h) : ESP_ERR_NO_MEM;
    if (err != ESP_OK) {
        cJSON_AddStringToObject(o, "error", esp_err_to_name(err));
    } else {
        for (int i = 0; i < SRC_BLOCKS * BLOCK; i++) src[i] = (uint8_t)(i * 7 + (i >> 12));
        // Prüfen, ob die Kopie stimmt (Cache gegen PSRAM)
        memset(dst, 0, BLOCK * SRC_BLOCKS);
        for (int b = 0; b < SRC_BLOCKS; b++) esp_async_memcpy(h, dst + b * BLOCK, src + b * BLOCK, BLOCK, copy_done, NULL);
        for (int b = 0; b < SRC_BLOCKS; b++) xSemaphoreTake(done_sem, pdMS_TO_TICKS(500));
        cJSON_AddBoolToObject(o, "copy_ok", memcmp(dst, src, SRC_BLOCKS * BLOCK) == 0);

        cJSON_AddNumberToObject(o, "cpu_idle", cpu_rate(src, dst));
        cJSON *g = cJSON_AddObjectToObject(o, "gdma");
        cJSON_AddNumberToObject(g, "idle", gdma_rate(h, src, dst, 8));
        static const int rates[] = {10000000, 20000000, 40000000, 80000000};
        for (int r = 0; r < 4; r++) {
            char key[16];
            snprintf(key, sizeof(key), "cam%d", rates[r] / 1000000);
            if (!camera_start(rates[r])) { cJSON_AddStringToObject(g, key, "camera did not start"); camera_stop(); continue; }
            double mbs = gdma_rate(h, src, dst, 8);
            int still = logic_analyzer_is_running();
            camera_stop();
            cJSON_AddNumberToObject(g, key, still ? mbs : -3); // -3: Kamera lief nicht die ganze Zeit
        }
        if (camera_start(40000000)) { cJSON_AddNumberToObject(o, "cpu_cam40", cpu_rate(src, dst)); camera_stop(); }
        esp_async_memcpy_uninstall(h);
    }
    vSemaphoreDelete(done_sem);
    free(src);
    free(dst);
    if (!cJSON_PrintPreallocated(o, reply, max, false)) reply[0] = 0;
    cJSON_Delete(o);
    return strlen(reply);
}
#endif // SOC_GDMA_SUPPORTED
