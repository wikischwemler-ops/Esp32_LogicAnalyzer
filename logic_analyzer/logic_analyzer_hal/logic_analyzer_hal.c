/* logic analyzer hal example

   This example code is in the Public Domain (or CC0 licensed, at your option.)

   Unless required by applicable law or agreed to in writing, this
   software is distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR
   CONDITIONS OF ANY KIND, either express or implied.
*/
#include "logic_analyzer_hal.h"
#include "logic_analyzer_ll.h"
#include "logic_analyzer_hi_level_interrupt.h"
#include "soc/soc.h"
#include "soc/dport_access.h"
#include "esp_log.h"
#include "string.h"
#include "rom/cache.h"
#include "esp_cache.h" //esp_mm
#include "esp_psram.h"
#include "hal/cache_hal.h"
#include "hal/cache_ll.h"


#define LA_TASK_STACK 2048
#define DMA_FRAME (4096-64) //3968

// frame buff & dma descripter
static la_frame_t la_frame = {
    .fb.buf = NULL,
    .fb.len = 0, // bytes *** one sample = 2 byte
    .dma = NULL};

static TaskHandle_t logic_analyzer_task_handle = 0; // main task handle
static volatile int la_abort = 0;                    // PC hat gestoppt: Warten beenden
static volatile int logic_analyzer_started = 0;              // flag start dma

#include <stdio.h>
static char la_ring_dbg[200];
const char *logic_analyzer_ring_debug(void) { return la_ring_dbg; }
#if defined(CONFIG_IDF_TARGET_ESP32) || defined(CONFIG_IDF_TARGET_ESP32S3)
#define LA_RING 1
#endif
#ifdef LA_RING
// Vorlauf (Pre-Trigger): die DMA schreibt im Kreis, danach wird das Fenster um den Trigger ausgeschnitten
#define RING_SPARE_DESC 4 // Reserve-Deskriptoren: Interrupt-Laufzeit, angebrochener Deskriptor beim Anhalten
typedef struct
{
    int active;       // 1 = diese Aufnahme läuft mit Vorlauf
    int ring_samples; // Samples im ganzen Ring
    int desc_samples; // Samples je Deskriptor
    int pre;          // gewünschte Samples vor dem Trigger
    int count;        // gewünschte Samples insgesamt
    int trig_bit;     // Kanal des Triggers (Bit im Sample)
    int rising;       // 1 = steigende Flanke
    int text;         // 1 = Trigger auf Zeichenfolge, Lage aus der Zeit statt aus der Flanke
    int rate;         // wirkliche Abtastrate
    int bps;          // Bytes je Sample (8 Kanäle = 1, 16 Kanäle = 2)
    int any;          // 1 = beide Flanken
} la_ring_t;
static la_ring_t la_ring = {0};

static void reverse8(uint8_t *a, int i, int j)
{
    while (i < j)
    {
        uint8_t t = a[i];
        a[i++] = a[j];
        a[j--] = t;
    }
}
// Ring um k Bytes nach links drehen (ohne zweiten Puffer); k ist ein Vielfaches der Samplegröße
static void rotate_left8(uint8_t *a, int n, int k)
{
    if (k <= 0 || k >= n)
        return;
    reverse8(a, 0, k - 1);
    reverse8(a, k, n - 1);
    reverse8(a, 0, n - 1);
}
static inline int ring_bit(const uint8_t *buf, uint32_t i, int bit)
{
    if (la_ring.bps == 2)
        return (((const uint16_t *)buf)[i] >> bit) & 1;
    return (buf[i] >> bit) & 1;
}
// Nach dem Anhalten: Trigger-Flanke in den Daten suchen und den Ring so drehen,
// dass ab Index 0 genau count Samples mit pre Samples vor dem Trigger stehen.
static int ring_extract(uint8_t *buf)
{
    uint32_t arm, trig, stop;
    logic_analyzer_ll_ring_result(&arm, &trig, &stop);
    const uint32_t n = la_ring.ring_samples, ds = la_ring.desc_samples;
    const uint32_t m = n / ds;
    // gültig: die letzten m-1 Deskriptoren (der älteste kann beim Anhalten angebrochen sein)
    uint32_t valid_hi = stop * ds;
    uint32_t valid_lo = stop >= m - 1 ? (stop - (m - 1)) * ds : 0;
    // Die Flanke liegt nach dem Scharfschalten und frühestens im Deskriptor vor dem gemeldeten
    uint32_t from = arm * ds;
    if (trig >= 1 && (trig - 1) * ds > from)
        from = (trig - 1) * ds;
    if (from < valid_lo + 1)
        from = valid_lo + 1;
    uint32_t to = (trig + 2) * ds;
    if (to > valid_hi)
        to = valid_hi;
    uint32_t t = trig * ds; // Ersatz, falls der Impuls kürzer als ein Sample war
    if (la_ring.text)
    {
        // Ende der Zeichenfolge, auf wenige µs genau; den Anfang sucht die PC-App in den Daten
        t += (uint32_t)((uint64_t)logic_analyzer_ll_ring_trigger_us() * la_ring.rate / 1000000);
        if (t > valid_hi)
            t = valid_hi;
        to = from; // keine Flanke suchen
    }
    int found = 0;
    if (!la_ring.text)
    {
        // Der Interrupt kann im WLAN-Betrieb spät kommen. Darum nicht nur um die gemeldete Stelle suchen, sondern
        // die erste steigende/fallende Flanke nach dem Scharfschalten nehmen, vor der der volle Vorlauf und nach der der
        // volle Nachlauf noch gültig im Speicher stehen. Das ist immer eine echte Flanke, auf das Sample genau.
        uint32_t lo = arm * ds;
        if (lo < valid_lo + (uint32_t)la_ring.pre)
            lo = valid_lo + la_ring.pre;
        if (lo < 1)
            lo = 1;
        uint32_t post = la_ring.count - la_ring.pre;
        uint32_t hi = valid_hi >= post ? valid_hi - post : 0;
        for (uint32_t a = lo; a <= hi; a++)
        {
            int prev = ring_bit(buf, (a - 1) % n, la_ring.trig_bit), cur = ring_bit(buf, a % n, la_ring.trig_bit);
            if (prev != cur && (la_ring.any || cur == la_ring.rising))
            {
                t = a;
                found = 1;
                break;
            }
        }
        if (!found)
            ESP_LOGW("LA", "Trigger-Flanke nicht in den Daten gefunden");
    }
    uint32_t w = t >= (uint32_t)la_ring.pre ? t - la_ring.pre : 0;
    if (w < valid_lo)
        w = valid_lo;
    if (w + la_ring.count > valid_hi)
        w = valid_hi - la_ring.count;
    snprintf(la_ring_dbg, sizeof(la_ring_dbg), "ring m=%lu ds=%lu arm=%lu trig=%lu stop=%lu t=%lu found=%d w=%lu lo=%lu hi=%lu %s",
             (unsigned long)m, (unsigned long)ds, (unsigned long)arm, (unsigned long)trig, (unsigned long)stop, (unsigned long)t, found,
             (unsigned long)w, (unsigned long)valid_lo, (unsigned long)valid_hi, logic_analyzer_ll_ring_debug());
    ESP_LOGD("LA", "%s", la_ring_dbg);
    rotate_left8(buf, n * la_ring.bps, (w % n) * la_ring.bps);
    return found || la_ring.text;
}
#endif

esp_err_t logic_analyzer_get_hw_param(logic_analyzer_hw_param_t *hw)
{
#ifdef LA_HW_PSRAM
    if (esp_psram_is_initialized())
    {
        hw->available_psram = 1;
    }
    else
    {
        hw->available_psram = 0;
        hw->current_psram = 0;
    }
#else
    hw->available_psram = 0;
    hw->current_psram = 0;
#endif
    if (hw->current_psram > hw->available_psram)
    {
        hw->current_psram = hw->available_psram;
    }
    if (hw->current_psram < 0)
    {
        hw->current_psram = 0;
    }

    hw->max_channels = LA_HW_MAX_CHANNELS;
    hw->min_channels = LA_HW_MIN_CHANNELS;
    if (hw->current_channels > LA_HW_MAX_CHANNELS)
    {
        hw->current_channels = LA_HW_MAX_CHANNELS;
    }
    if (hw->current_channels < LA_HW_MIN_CHANNELS)
    {
        hw->current_channels = LA_HW_MIN_CHANNELS;
    }

    int max_ram = 0;
    if (hw->current_psram) // psram
    {
        max_ram = (int)heap_caps_get_largest_free_block(MALLOC_CAP_SPIRAM);
        if (hw->current_channels > 4)
        {
            hw->max_sample_rate = (hw->current_channels == 8 ? LA_HW_MAX_PSRAM_8_SAMPLE_RATE : LA_HW_MAX_PSRAM_16_SAMPLE_RATE);
            hw->min_sample_rate = (hw->current_channels == 8 ? LA_HW_MIN_8_SAMPLE_RATE : LA_HW_MIN_16_SAMPLE_RATE);
            hw->max_sample_cnt = (hw->current_channels == 8 ? max_ram : max_ram / 2);
            hw->min_sample_cnt = (hw->current_channels == 8 ? LA_HW_MIN_8_SAMPLE_CNT : LA_HW_MIN_16_SAMPLE_CNT);
        }
        else // channels = 4
        {
            hw->max_sample_rate = LA_HW_MAX_PSRAM_8_SAMPLE_RATE; // 4
            hw->min_sample_rate = LA_HW_MIN_8_SAMPLE_RATE;       // 4
            hw->max_sample_cnt = LA_HW_MAX_PSRAM_8_SAMPLE_CNT;   // 4
            hw->min_sample_cnt = LA_HW_MIN_8_SAMPLE_CNT;         // 4
        }
    }
    else // ram
    {
        max_ram = (int)heap_caps_get_largest_free_block(MALLOC_CAP_DMA);
        if (hw->current_channels > 4)
        {
            hw->max_sample_rate = (hw->current_channels == 8 ? LA_HW_MAX_RAM_8_SAMPLE_RATE : LA_HW_MAX_RAM_16_SAMPLE_RATE);
            hw->min_sample_rate = (hw->current_channels == 8 ? LA_HW_MIN_8_SAMPLE_RATE : LA_HW_MIN_16_SAMPLE_RATE);
            hw->max_sample_cnt = (hw->current_channels == 8 ? max_ram : max_ram / 2);
            hw->min_sample_cnt = (hw->current_channels == 8 ? LA_HW_MIN_8_SAMPLE_CNT : LA_HW_MIN_16_SAMPLE_CNT);
        }
        else
        {
            hw->max_sample_rate = LA_HW_MAX_RAM_8_SAMPLE_RATE; // 4
            hw->min_sample_rate = LA_HW_MIN_8_SAMPLE_RATE;     // 4
            hw->max_sample_cnt = LA_HW_MAX_RAM_8_SAMPLE_CNT;   // 4
            hw->min_sample_cnt = LA_HW_MIN_8_SAMPLE_CNT;       // 4
        }
    }
#ifdef LA_RING
    // Reserve für den Vorlauf-Ring, damit jede Sampleanzahl auch mit Vorlauf passt
    hw->max_sample_cnt -= RING_SPARE_DESC * (DMA_FRAME / (hw->current_channels > 8 ? 2 : 1));
#endif
    return ESP_OK;
}

#ifdef CONFIG_IDF_TARGET_ESP32
//
// esp32 only
// sample sequence in 32 word - adr0=sample1, adr1=sample0
// swap sample sequence
//
static inline void swap_buf(uint16_t *buf, int cnt)
{
    uint16_t tmp;
    for (int i = 0; i < cnt; i += 2)
    {
        tmp = buf[i];
        buf[i] = buf[i + 1];
        buf[i + 1] = tmp;
    }
}
#endif

/**
 * @brief allocate dma descriptor
 *
 * @param uint32_t size - size of sample frame buffer (bytes)
 * @param uint8_t *buffer - pointer of sample frame buffer
 *
 * @return
 *     - dma descriptor ( NULL if no mem )
 */
static dmadesc_t *allocate_dma_descriptors(uint32_t size, uint8_t *buffer)
{
    uint32_t count = size / DMA_FRAME;     //  dma frames count
    uint32_t last_size = size % DMA_FRAME; // last frame bytes

#ifdef CONFIG_IDF_TARGET_ESP32P4
    uint32_t cache_line_size = cache_hal_get_cache_line_size(CACHE_LL_LEVEL_INT_MEM, CACHE_TYPE_DATA);
    size_t alignment = MAX(cache_line_size, DMA_ALIGN);
    uint32_t cache_line_cnt = ((count + 1) * sizeof(dmadesc_t) + alignment)/alignment;
    dmadesc_t *dma = (dmadesc_t *)heap_caps_aligned_calloc(alignment,cache_line_cnt ,alignment, MALLOC_CAP_DMA);
#else
    dmadesc_t *dma = (dmadesc_t *)heap_caps_calloc((count + 1) , sizeof(dmadesc_t), MALLOC_CAP_DMA);
#endif
    if (dma == NULL)
    {
        return dma;
    }
    int x = 0;
    for (; x < count; x++)
    {
        dma[x].dw0.size = DMA_FRAME;
        dma[x].dw0.length = DMA_FRAME;
        dma[x].dw0.suc_eof = 0;
        dma[x].dw0.owner = 1;
        dma[x].buffer = buffer + DMA_FRAME * x;
        dma[x].next = &dma[(x + 1)];
    }

    dma[x].dw0.size = last_size;
    dma[x].dw0.length = last_size;
    dma[x].dw0.suc_eof = 0;
    dma[x].dw0.owner = 1;
    dma[x].buffer = buffer + DMA_FRAME * x;
    dma[x].next = NULL;

#ifdef CONFIG_IDF_TARGET_ESP32P4
    esp_cache_msync ( (void*)dma , alignment*cache_line_cnt , ESP_CACHE_MSYNC_FLAG_DIR_C2M ) ;
#endif


    return dma;
}
/**
 *  @brief  full stop & free all
 */
static void logic_analyzer_stop(void)
{
    // stop dma transfer
    logic_analyzer_ll_stop();
    // deinit dma isr
#ifdef LA_RING
    if (la_ring.active)
    {
        logic_analyzer_ll_deinit_ring_isr();
        la_ring.active = 0;
    }
    else
#endif
        logic_analyzer_ll_deinit_dma_eof_isr();
    // free allocated mem
    if (la_frame.dma)
    {
        free(la_frame.dma);
        la_frame.dma = NULL;
    }
    if (la_frame.fb.buf)
    {
        free(la_frame.fb.buf);
        la_frame.fb.buf = NULL;
        la_frame.fb.len = 0;
    }
    // la status - stopped -> ready to new start
    logic_analyzer_started = 0;
}
/**
 *  @brief main logic analyzer task
 *       call callback function after dma transfer
 *       callback param = 0 if timeout or reset
 *  @param *arg - pointer to callback function from cfg
 */
static void logic_analyzer_task(void *arg)
{
    int noTimeout;
    logic_analyzer_config_t *cfg = (logic_analyzer_config_t *)arg;

    while (1)
    {
        // in kurzen Stücken warten, damit ein Stopp vom PC (la_abort) schnell wirkt
        TickType_t waited = 0;
        const TickType_t slice = pdMS_TO_TICKS(20) > 0 ? pdMS_TO_TICKS(20) : 1;
        while (!(noTimeout = ulTaskNotifyTake(pdFALSE, slice)))
        {
            waited += slice;
            if (la_abort || (cfg->meashure_timeout != portMAX_DELAY && waited >= cfg->meashure_timeout))
                break;
        }
        if (noTimeout)                                                // dma data ready
        {
            // dma data ready
#ifdef CONFIG_IDF_TARGET_ESP32
            // esp32 -> sample sequence in 32 word - adr0=sample1, adr1=sample0
            // swap sample sequence on esp32.
            swap_buf((uint16_t *)la_frame.fb.buf, la_frame.fb.len / (cfg->number_channels / 8)); // 16 channels only on esp32
#endif
#ifdef LA_RING
            if (la_ring.active)
            {
                if (ring_extract((uint8_t *)la_frame.fb.buf))
                    cfg->logic_analyzer_cb((uint8_t *)la_frame.fb.buf, la_ring.count, logic_analyzer_ll_get_sample_rate(cfg->sample_rate), cfg->number_channels);
                else
                    cfg->logic_analyzer_cb(NULL, 0, 0, 0); // keine echte Flanke: wie Zeitüberschreitung, die App nimmt neu auf
                logic_analyzer_stop();
                vTaskDelete(logic_analyzer_task_handle);
            }
#endif
            // synchronize cpu cache and psram after dma transfer, psram -> cache
            // !!Attention -> ESP_CACHE_MSYNC_FLAG_DIR_M2C defined on IDF version 5.2.X, current compile on master branch
#ifdef LA_HW_PSRAM
            if (cfg->samples_to_psram)
            {
                int err = esp_cache_msync(la_frame.fb.buf, la_frame.fb.len, ESP_CACHE_MSYNC_FLAG_DIR_M2C);
                if (err)
                    {ESP_LOGE("CACHE", "ERR %x", err);}
            }
#endif
#ifdef CONFIG_IDF_TARGET_ESP32P4
    esp_cache_msync(la_frame.fb.buf, la_frame.fb.len, ESP_CACHE_MSYNC_FLAG_DIR_M2C);
#endif

            int l_samples = (cfg->number_channels > 4) ? (la_frame.fb.len / (cfg->number_channels / 8)) : la_frame.fb.len * 2; // (8/16)/(4)
            cfg->logic_analyzer_cb((uint8_t *)la_frame.fb.buf, l_samples, logic_analyzer_ll_get_sample_rate(cfg->sample_rate), cfg->number_channels);
            logic_analyzer_stop();
            vTaskDelete(logic_analyzer_task_handle);
        }
        else // timeout detected
        {
#ifdef CONFIG_ANALYZER_USE_HI_LEVEL_INTERRUPT
            ll_hi_level_triggered_isr_timeout_stop(); // restore gpio irq reg
#endif
            cfg->logic_analyzer_cb(NULL, 0, 0, 0); // timeout
            logic_analyzer_stop();
            vTaskDelete(logic_analyzer_task_handle);
        }
    }
}
int logic_analyzer_is_running(void)
{
    return logic_analyzer_started;
}
__attribute__((weak)) void la_status_activity(la_source_t source)
{
    (void)source;
}
__attribute__((weak)) int la_ext_command(const char *line, char *reply, int max)
{
    (void)line; (void)reply; (void)max;
    return 0;
}
void logic_analyzer_warmup(void)
{
#ifdef LA_RING
    logic_analyzer_ll_warmup();
#endif
}
// SUMP-Reset vom PC (Stopp): das Warten auf Trigger, Zeichenfolge oder Daten endet beim nächsten Nachsehen
// (alle 20 ms) wie bei einer Zeitüberschreitung, ohne zu senden. Werden die Daten schon gesendet, laufen sie fertig.
void logic_analyzer_abort_text_wait(void)
{
    la_abort = 1;
}
/**
 * @brief Start logic analyzer
 *
 * @param config Configurations - see logic_analyzer_config_t struct
 *
 * @return
 *     - ESP_OK                 Success
 *     - ESP_ERR_INVALID_ARG    Parameter error
 *     - ESP_ERR_NO_MEM         No memory to initialize logic_analyzer
 *     - ESP_ERR_INVALID_STATE  Logic_analyzer already working
 *     - ESP_FAIL               Initialize fail
 */
esp_err_t start_logic_analyzer(logic_analyzer_config_t *config)
{
    esp_err_t ret = 0;
    logic_analyzer_hw_param_t hw_param;
    // runtime get HW params
    hw_param.current_channels = config->number_channels;
    hw_param.current_psram = config->samples_to_psram;
    logic_analyzer_get_hw_param(&hw_param);

    if (config->meashure_timeout == 0) // restart
    {
        if (logic_analyzer_started)
        {
#ifdef CONFIG_ANALYZER_USE_HI_LEVEL_INTERRUPT
            ll_hi_level_triggered_isr_timeout_stop(); // restore gpio irq reg
#endif
            config->logic_analyzer_cb(NULL, 0, 0, 0); // timeout or restart
            logic_analyzer_stop();                    // todo stop & clear on task or external ??
            vTaskDelete(logic_analyzer_task_handle);
        }
        else
        {
            config->logic_analyzer_cb(NULL, 0, 0, 0); // timeout or restart
        }
        ret = ESP_OK;
        goto _retcode;
    }
    // check la status: die vorige Aufnahme räumt nach dem Senden noch kurz auf (Vorlauf-Ring), darauf warten
    for (int i = 0; i < 30 && logic_analyzer_started; i++)
        vTaskDelay(pdMS_TO_TICKS(10));
    if (logic_analyzer_started)
    {
        return ESP_ERR_INVALID_STATE;
    }
    logic_analyzer_started = 1;
    la_abort = 0;
    // check cb pointer
    if (config->logic_analyzer_cb == NULL)
    {
        goto _ret;
    }
    if (config->number_channels > hw_param.max_channels || config->number_channels < hw_param.min_channels)
    {
        goto _ret;
    }
    // check GPIO num - 0-MAX_GPIO or num < 0 // todo use macros to legal pin definition // now it controlled from WS headers
    for (int i = 0; i < config->number_channels; i++)
    {
        if (config->pin[i] > LA_HW_MAX_GPIO || config->pin[i] < LA_HW_MIN_GPIO)
        {
            goto _ret;
        }
    }
    if (config->pin_trigger > LA_HW_MAX_GPIO || config->pin_trigger < LA_HW_MIN_GPIO)
    {
        goto _ret;
    }
    // check intr edge
    else if ((config->trigger_edge >= 0 && config->trigger_edge < GPIO_INTR_MAX) == 0)
    {
        goto _ret;
    }
    // check sample rate
    if (config->sample_rate > hw_param.max_sample_rate || config->sample_rate < hw_param.min_sample_rate)
    {
        goto _ret;
    }
    // check number of samples
    if (config->number_of_samples > hw_param.max_sample_cnt || config->number_of_samples < hw_param.min_sample_cnt)
    {
        goto _ret;
    }
    // check psram mode
    if (config->samples_to_psram > hw_param.available_psram || config->samples_to_psram < 0)
    {
        goto _ret;
    }

#ifdef LA_RING
    // Vorlauf: nur mit Trigger und Vorlauf kleiner als die Aufnahme (ESP32: 16 Kanäle, S3: 8 oder 16)
    la_ring.active = 0;
#ifdef CONFIG_IDF_TARGET_ESP32
    const int ring_channels_ok = config->number_channels == 16;
#else
    const int ring_channels_ok = config->number_channels == 8 || config->number_channels == 16;
#endif
    if (config->pin_trigger >= 0 && config->pretrigger_samples > 0 && ring_channels_ok &&
        config->pretrigger_samples < config->number_of_samples && config->samples_to_psram == 0)
    {
        int trig_bit = -1;
        for (int i = 0; i < config->number_channels; i++)
            if (config->pin[i] == config->pin_trigger)
            {
                trig_bit = i;
                break;
            }
        int bps = config->number_channels / 8;
        int ds = DMA_FRAME / bps; // Samples je Deskriptor
        int m = (config->number_of_samples + ds - 1) / ds + RING_SPARE_DESC;
        uint32_t bytes = (uint32_t)m * DMA_FRAME;
        if (trig_bit >= 0 && heap_caps_get_largest_free_block(MALLOC_CAP_DMA) > bytes + (m + 2) * sizeof(dmadesc_t))
        {
            la_frame.fb.len = bytes;
            la_frame.fb.buf = heap_caps_aligned_alloc(DMA_ALIGN, bytes, MALLOC_CAP_DMA);
            la_frame.dma = la_frame.fb.buf ? (dmadesc_t *)heap_caps_calloc(m, sizeof(dmadesc_t), MALLOC_CAP_DMA) : NULL;
            if (la_frame.dma)
            {
                for (int x = 0; x < m; x++)
                {
                    la_frame.dma[x].dw0.size = DMA_FRAME;
                    la_frame.dma[x].dw0.length = DMA_FRAME;
                    la_frame.dma[x].dw0.owner = 1;
                    la_frame.dma[x].buffer = la_frame.fb.buf + DMA_FRAME * x;
                    la_frame.dma[x].next = &la_frame.dma[(x + 1) % m]; // im Kreis
                }
                la_ring.active = 1;
                la_ring.ring_samples = m * ds;
                la_ring.desc_samples = ds;
                la_ring.pre = config->pretrigger_samples;
                la_ring.count = config->number_of_samples;
                la_ring.trig_bit = trig_bit;
                la_ring.rising = config->trigger_edge == GPIO_INTR_POSEDGE;
                la_ring.any = config->trigger_edge == GPIO_INTR_ANYEDGE;
                la_ring.text = config->trigger_text_len > 0 && config->trigger_text_len <= LA_TRIGGER_TEXT_MAX;
                la_ring.rate = logic_analyzer_ll_get_sample_rate(config->sample_rate);
                la_ring.bps = bps;
                int post = config->number_of_samples - config->pretrigger_samples;
                uint32_t arm_at = (config->pretrigger_samples + ds - 1) / ds + 2; // genug Vorlauf im Ring
                uint32_t post_desc = (post + ds - 1) / ds;
                logic_analyzer_ll_config_ring(config->pin, config->sample_rate, config->number_channels, &la_frame, DMA_FRAME);
                if (pdPASS != xTaskCreate(logic_analyzer_task, "la_task", LA_TASK_STACK * 4, config, uxTaskPriorityGet(NULL), &logic_analyzer_task_handle))
                {
                    ret = ESP_ERR_NO_MEM;
                    la_ring.active = 0;
                    goto _freedma_ret;
                }
                ret = logic_analyzer_ll_init_ring_isr(logic_analyzer_task_handle, config->pin_trigger, config->trigger_edge, arm_at, post_desc,
                                                      config->trigger_text, la_ring.text ? config->trigger_text_len : 0, config->trigger_text_baud);
                if (ret != ESP_OK)
                {
                    la_ring.active = 0;
                    goto _freetask_ret;
                }
                logic_analyzer_ll_start(); // sofort aufnehmen, der Trigger wird später scharf
                return ESP_OK;
            }
            if (la_frame.fb.buf)
            {
                free(la_frame.fb.buf);
                la_frame.fb.buf = NULL;
            }
            la_frame.fb.len = 0;
        }
        // kein Platz oder Triggerpin nicht unter den Kanälen: ohne Vorlauf weiter
    }
#endif
    // allocate frame buffer
    uint32_t cache_line_size = cache_hal_get_cache_line_size(CACHE_LL_LEVEL_INT_MEM, CACHE_TYPE_DATA);
    size_t alignment = cache_line_size > DMA_ALIGN ? cache_line_size : DMA_ALIGN ;

    uint32_t bytes_to_alloc = config->number_channels > 4 ? (config->number_of_samples * (config->number_channels / 8)) : (config->number_of_samples / 2);
    if (config->samples_to_psram == 0)
    {
        // alloc on RAM
        uint32_t largest_free_block = heap_caps_get_largest_free_block(MALLOC_CAP_DMA); // byte
        if (largest_free_block < bytes_to_alloc + ((bytes_to_alloc / DMA_FRAME) + 1) * sizeof(dmadesc_t))
        {
            bytes_to_alloc = largest_free_block - ((bytes_to_alloc / DMA_FRAME) + 2) * sizeof(dmadesc_t); // free space with dma lldesc size
        }
        ESP_LOGD("DMA HEAP Before", "All_dma_heap=%d Largest_dma_heap_block=%d", heap_caps_get_free_size(MALLOC_CAP_DMA), heap_caps_get_largest_free_block(MALLOC_CAP_DMA));
        la_frame.fb.len = bytes_to_alloc & ~(alignment - 1); // 16-32 bytes align // for P4
        //la_frame.fb.buf = heap_caps_aligned_calloc(alignment,la_frame.fb.len, 1, MALLOC_CAP_DMA);
          la_frame.fb.buf = heap_caps_aligned_alloc(alignment,la_frame.fb.len, MALLOC_CAP_DMA);
        ESP_LOGD("DMA HEAP After", "All_dma_heap=%d Largest_dma_heap_block=%d", heap_caps_get_free_size(MALLOC_CAP_DMA), heap_caps_get_largest_free_block(MALLOC_CAP_DMA));
    }
    else
    {
        // alloc on PSRAM ->  todo check free ram for lldescr ???
        // PSRAM - only esp32s3/P4 - 8/16 channels
        uint32_t largest_free_block = heap_caps_get_largest_free_block(MALLOC_CAP_SPIRAM);
        if (largest_free_block < bytes_to_alloc)
        {
            bytes_to_alloc = largest_free_block; // max free spiram
        }
        ESP_LOGD("DMA PSRAM HEAP Before", "All_dma_heap=%d Largest_dma_heap_block=%d", heap_caps_get_free_size(MALLOC_CAP_SPIRAM), heap_caps_get_largest_free_block(MALLOC_CAP_SPIRAM));
        la_frame.fb.len = bytes_to_alloc & ~(alignment - 1); // 16-32 bytes align
          la_frame.fb.buf = heap_caps_aligned_alloc(alignment, la_frame.fb.len, MALLOC_CAP_SPIRAM);
        //la_frame.fb.buf = heap_caps_aligned_calloc(alignment, la_frame.fb.len, 1, MALLOC_CAP_SPIRAM);
        ESP_LOGD("DMA PSRAM HEAP After", "All_dma_heap=%d Largest_dma_heap_block=%d", heap_caps_get_free_size(MALLOC_CAP_SPIRAM), heap_caps_get_largest_free_block(MALLOC_CAP_SPIRAM));
    }
    if (la_frame.fb.buf == NULL)
    {
        ret = ESP_ERR_NO_MEM;
        goto _retcode;
    }
    // FOR CALLOC !!!!!!!!!!!!!!!
    esp_cache_msync(la_frame.fb.buf, la_frame.fb.len, ESP_CACHE_MSYNC_FLAG_DIR_C2M);

    ESP_LOGD("DMA HEAP", "Allocated %d bytes", la_frame.fb.len);
    //  allocate dma descriptor buffer
    la_frame.dma = allocate_dma_descriptors(la_frame.fb.len, la_frame.fb.buf);
    if (la_frame.dma == NULL)
    {
        ret = ESP_ERR_NO_MEM;
        goto _freebuf_ret;
    }
    // configure   - pin definition, pin trigger, sample frame & dma frame, clock divider
    logic_analyzer_ll_config(config->pin, config->sample_rate, config->number_channels, &la_frame);
    // start main task - check logic analyzer get data & call cb // todo -> test priority change
    if (pdPASS != xTaskCreate(logic_analyzer_task, "la_task", LA_TASK_STACK * 4, config, uxTaskPriorityGet(NULL) /*configMAX_PRIORITIES - 5*/, &logic_analyzer_task_handle))
    {
        ret = ESP_ERR_NO_MEM;
        goto _freedma_ret;
    }
    // init dma eof isr
    ret = logic_analyzer_ll_init_dma_eof_isr(logic_analyzer_task_handle);
    if (ret != ESP_OK)
    {
        goto _freetask_ret;
    }
    // start meashure
    if (config->pin_trigger < 0)
    {
        logic_analyzer_ll_start();
    }
    else // triggered start
    {
        logic_analyzer_ll_triggered_start(config->pin_trigger, config->trigger_edge);
    }
    return ESP_OK;

_freetask_ret:
    vTaskDelete(logic_analyzer_task_handle);
_freedma_ret:
    free(la_frame.dma);
_freebuf_ret:
    free(la_frame.fb.buf);
_retcode:
    logic_analyzer_started = 0;
    return ret;
_ret:
    logic_analyzer_started = 0;
    return ESP_ERR_INVALID_ARG;
}
