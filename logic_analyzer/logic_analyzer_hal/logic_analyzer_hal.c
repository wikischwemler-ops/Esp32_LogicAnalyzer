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
#if defined(CONFIG_IDF_TARGET_ESP32S3) && defined(LA_HW_PSRAM)
#define LA_DEEP 1 // Tief-Modus: SRAM-Ring + GDMA-Kopierer in einen PSRAM-Ring (docs/en/memory-architecture.md)
#endif
#ifdef LA_RING
// Der Zähler der fertigen Deskriptoren (GDMA-Register dscr_bf0) schließt den Deskriptor ein, in den die GDMA gerade
// schreibt, und den schon vorgeladenen danach (am Board gemessen: deren Daten sind noch alt). Wirklich fertig sind
// nur die Deskriptoren bis Zähler − RING_UNFINISHED.
#define RING_UNFINISHED 2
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
    int immediate;    // 1 = ohne Trigger (nur Tief-Modus): Aufnahme beginnt beim Start
    int hold;         // 1 = Hold-off an: die Flanke erst nach dem Ende der Sperrzeit suchen
} la_ring_t;
static la_ring_t la_ring = {0};

// Hold-off an (nicht beim Text-Trigger und nicht ohne Trigger)
static int hold_on(const logic_analyzer_config_t *c, int off)
{
    return !off && c->pin_trigger >= 0 && c->trigger_holdoff_us > 0;
}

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
// Nach dem Anhalten: Trigger-Flanke in den Daten suchen. *win = absolute Samplenummer, ab der count Samples
// mit pre Samples vor dem Trigger stehen (Index im Ring: *win % ring_samples).
static int ring_extract(uint8_t *buf, uint32_t *win)
{
    uint32_t arm, trig, stop;
    logic_analyzer_ll_ring_result(&arm, &trig, &stop);
    const uint32_t n = la_ring.ring_samples, ds = la_ring.desc_samples;
    const uint32_t m = n / ds;
    // Beim Anhalten schreibt die GDMA in Deskriptor stop−1 oder stop−2 (je nachdem, ob der nächste schon vorgeladen ist);
    // dessen Platz im Ring hielt den Deskriptor eine Runde davor. Sicher gültig sind darum stop−m … stop−3.
    // Damit der Nachlauf reicht, hält die Aufnahme entsprechend später an (post_desc).
    uint32_t valid_hi = stop >= RING_UNFINISHED ? (stop - RING_UNFINISHED) * ds : 0;
    uint32_t valid_lo = stop >= m ? (stop - m) * ds : 0;
    // Die Flanke liegt nach dem Scharfschalten und frühestens im Deskriptor vor dem gemeldeten
    uint32_t from = arm * ds;
    if (trig >= 1 && (trig - 1) * ds > from)
        from = (trig - 1) * ds;
    if (from < valid_lo + 1)
        from = valid_lo + 1;
    uint32_t to = (trig + 2) * ds;
    if (to > valid_hi)
        to = valid_hi;
    // Zählerstand → Sample: beim Stand c schreibt die GDMA gerade Deskriptor c − RING_UNFINISHED (ab dessen Anfang)
#define RING_POS(c) ((c) >= RING_UNFINISHED ? ((c) - RING_UNFINISHED) * ds : 0)
    uint32_t t = RING_POS(trig); // Ersatz, falls der Impuls kürzer als ein Sample war
    if (la_ring.text || la_ring.immediate)
    {
        // Ende der Zeichenfolge, auf wenige µs genau (Zeit seit dem Zählerstand trig); den Anfang sucht die PC-App
        t += (uint32_t)((uint64_t)logic_analyzer_ll_ring_trigger_us() * la_ring.rate / 1000000);
        if (t > valid_hi)
            t = valid_hi;
        to = from; // keine Flanke suchen
    }
    int found = 0;
    uint32_t he = 0; // Ende der Sperrzeit (Hold-off), 0 = keine
    if (!la_ring.text && !la_ring.immediate)
    {
        // Der Interrupt kann im WLAN-Betrieb spät kommen. Darum nicht nur um die gemeldete Stelle suchen, sondern
        // die erste steigende/fallende Flanke nach dem Scharfschalten nehmen, vor der der volle Vorlauf und nach der der
        // volle Nachlauf noch gültig im Speicher stehen. Das ist immer eine echte Flanke, auf das Sample genau.
        uint32_t lo = RING_POS(arm); // tatsächlich scharf ab hier
        if (lo < valid_lo + (uint32_t)la_ring.pre)
            lo = valid_lo + la_ring.pre;
        if (lo < 1)
            lo = 1;
        uint32_t post = la_ring.count - la_ring.pre;
        uint32_t hi = valid_hi >= post ? valid_hi - post : 0;
        // Hold-off: gesucht wird erst ab dem Ende der Sperrzeit (Stand beim Wieder-Scharfschalten im Interrupt). Die
        // Sperrzeit kann länger sein als der Ring, darum nicht aus den Daten nachrechnen.
        if (la_ring.hold)
        {
            he = RING_POS(logic_analyzer_ll_ring_hold_end());
            if (lo < he)
                lo = he;
        }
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
    snprintf(la_ring_dbg, sizeof(la_ring_dbg), "ring m=%lu ds=%lu arm=%lu trig=%lu stop=%lu t=%lu found=%d w=%lu lo=%lu hi=%lu he=%lu %s",
             (unsigned long)m, (unsigned long)ds, (unsigned long)arm, (unsigned long)trig, (unsigned long)stop, (unsigned long)t, found,
             (unsigned long)w, (unsigned long)valid_lo, (unsigned long)valid_hi, (unsigned long)he, logic_analyzer_ll_ring_debug());
    ESP_LOGD("LA", "%s", la_ring_dbg);
    *win = w;
#undef RING_POS
    return found || la_ring.text || la_ring.immediate;
}
#endif

#ifdef LA_DEEP
// ---------------------------------------------------------------------------------------------
// Tief-Modus (Stufe 2 des Speicherkonzepts, docs/en/memory-architecture.md):
// Die Kamera-DMA schreibt wie beim Vorlauf im Kreis in einen kleinen SRAM-Ring (Stufe 1). Nach jedem fertigen Block
// weckt der Interrupt den Kopierer; der kopiert den Block per GDMA (esp_async_memcpy, ohne CPU) in den großen
// PSRAM-Ring (Stufe 2). Jeder Block hat eine fortlaufende Nummer (Zähler der fertigen Deskriptoren); im PSRAM-Ring
// steht zu jedem Platz, welche Nummer dort gültig liegt. Kommt der Kopierer nicht mit, wird der Block als Lücke
// markiert statt stillschweigend falsch. Trigger, Scharfschalten und Anhalten bleiben wie beim Vorlauf.
#include "esp_async_memcpy.h"
#include "esp_timer.h"

#define DEEP_RING_BYTES (2 * 1024 * 1024) // Standard 2 MB; der PC vergrößert ihn bei Bedarf (logic_analyzer_deep_set_ring)
#define DEEP_RING_MIN (1 * 1024 * 1024)
#define DEEP_RING_MAX (5 * 1024 * 1024)
#define DEEP_SRAM_BLOCKS 32               // Stufe 1: 32 × 3968 Byte ≈ 124 KB, bei 32 MHz ≈ 4 ms Puffer
#define DEEP_SRAM_MIN_BLOCKS 12
#define DEEP_INFLIGHT 8                   // gleichzeitig laufende Kopien (gemessen: 44–48 MB/s)
#define DEEP_QUEUE 16
#define DEEP_BAD 0xFFFFFFFFu
#define DEEP_MAX_RATE_8 32000000          // gemessen 44–48 MB/s, 30 % Reserve
#define DEEP_MAX_RATE_16 16000000
#define DEEP_SPARE 4                      // Blöcke Reserve im PSRAM-Ring (Anhalten, Suche über Blockgrenzen)

typedef struct
{
    uint8_t *ring;                // PSRAM-Ring (Stufe 2)
    uint32_t blocks;              // Plätze im PSRAM-Ring
    uint32_t *tag;                // je Platz: Nummer des gültigen Blocks oder DEEP_BAD
    async_memcpy_handle_t mcp;
    TaskHandle_t task;
    int ready;
    volatile int active;          // eine Aufnahme läuft im Tief-Modus
    volatile int run;             // Kopierer soll kopieren
    volatile int busy;            // Kopierer hat noch Kopien unterwegs oder kopiert
    uint32_t sram_blocks;         // Blöcke im SRAM-Ring dieser Aufnahme
    uint32_t next;                // nächster zu kopierender Block
    uint32_t issued;              // gestartete Kopien
    volatile uint32_t completed;  // fertige Kopien (Interrupt)
    uint32_t checked;             // geprüfte Kopien
    uint32_t queue[DEEP_QUEUE];   // Blocknummern der laufenden Kopien (in Reihenfolge)
    logic_analyzer_deep_info_t info;
    volatile uint32_t gen;        // zählt jede Aufnahme im Tief-Modus (Daten im Ring gehören zu dieser Nummer)
} la_deep_t;
static la_deep_t deep = {0};

static void logic_analyzer_task(void *arg);
static void logic_analyzer_stop(void);

static bool IRAM_ATTR deep_copy_done(async_memcpy_handle_t h, async_memcpy_event_t *e, void *arg)
{
    BaseType_t woken = pdFALSE;
    deep.completed++;
    vTaskNotifyGiveFromISR(deep.task, &woken);
    return woken == pdTRUE;
}

// Ist der SRAM-Platz von Block s schon (oder gleich) wieder beschrieben? Die Kamera schreibt gerade Block cnt.
static inline int deep_overrun(uint32_t s, uint32_t cnt)
{
    return cnt + 2 >= s + deep.sram_blocks;
}

// Fertige Kopien prüfen: Wurde die Quelle während der Kopie schon überschrieben, ist der Block eine Lücke.
static void deep_check_done(void)
{
    uint32_t done = deep.completed;
    while (deep.checked != done)
    {
        uint32_t s = deep.queue[deep.checked % DEEP_QUEUE];
        if (deep_overrun(s, logic_analyzer_ll_ring_count()))
            deep.info.gaps++;
        else
            deep.tag[s % deep.blocks] = s;
        deep.checked++;
    }
}

static void deep_issue(void)
{
    // Der Zähler schließt den Block ein, den die Kamera gerade schreibt: fertig sind nur die Blöcke davor
    uint32_t cnt = logic_analyzer_ll_ring_count();
    uint32_t ready = cnt >= RING_UNFINISHED ? cnt - RING_UNFINISHED : 0;
    if (ready - deep.next > deep.info.lag_max && ready >= deep.next)
        deep.info.lag_max = ready - deep.next;
    while (deep.next < ready && deep.issued - deep.completed < DEEP_INFLIGHT)
    {
        uint32_t s = deep.next;
        deep.tag[s % deep.blocks] = DEEP_BAD; // der Platz wird neu beschrieben
        if (deep_overrun(s, cnt))
        {
            deep.info.gaps++; // zu spät, die Quelle ist schon überschrieben: Lücke, weiter mit dem nächsten Block
            deep.next++;
            continue;
        }
        deep.queue[deep.issued % DEEP_QUEUE] = s;
        esp_err_t err = esp_async_memcpy(deep.mcp, deep.ring + (s % deep.blocks) * DMA_FRAME,
                                         la_frame.fb.buf + (s % deep.sram_blocks) * DMA_FRAME, DMA_FRAME, deep_copy_done, NULL);
        if (err == ESP_ERR_INVALID_STATE)
            break; // Warteschlange des Treibers voll: weiter, sobald eine Kopie fertig ist
        if (err != ESP_OK)
        {
            deep.info.err = err;
            deep.run = 0;
            break;
        }
        deep.issued++;
        deep.next++;
        deep.info.copies++;
    }
}

// Kopierer auf Kern 1: wird nur durch Interrupts geweckt (neuer Block, Kopie fertig), schläft nie in Ticks
static void deep_task(void *arg)
{
    while (1)
    {
        ulTaskNotifyTake(pdTRUE, deep.run ? 1 : portMAX_DELAY);
        deep_check_done();
        if (deep.run)
            deep_issue();
        deep.busy = deep.run || deep.issued != deep.completed || deep.checked != deep.completed;
    }
}

static void deep_init(void)
{
    if (deep.ready || !esp_psram_is_initialized())
        return;
    deep.blocks = DEEP_RING_BYTES / DMA_FRAME;
    deep.ring = heap_caps_aligned_alloc(64, deep.blocks * DMA_FRAME, MALLOC_CAP_SPIRAM);
    deep.tag = heap_caps_malloc(deep.blocks * sizeof(uint32_t), MALLOC_CAP_INTERNAL);
    async_memcpy_config_t mc = ASYNC_MEMCPY_DEFAULT_CONFIG();
    mc.backlog = DEEP_QUEUE;
    mc.dma_burst_size = 64; // gemessen: 64-Byte-Bursts schaffen 44–48 MB/s, 16 Byte nur 32 MB/s
    if (!deep.ring || !deep.tag || esp_async_memcpy_install(&mc, &deep.mcp) != ESP_OK ||
        xTaskCreatePinnedToCore(deep_task, "la_deep", 3072, NULL, configMAX_PRIORITIES - 2, &deep.task, 1) != pdPASS)
    {
        ESP_LOGW("LA", "Tief-Modus nicht verfuegbar (PSRAM-Ring %lu Byte)", (unsigned long)(deep.blocks * DMA_FRAME));
        if (deep.mcp)
            esp_async_memcpy_uninstall(deep.mcp);
        free(deep.ring);
        free(deep.tag);
        memset(&deep, 0, sizeof(deep));
        return;
    }
    deep.ready = 1;
    deep.info.ready = 1;
    deep.info.ring_bytes = deep.blocks * DMA_FRAME;
    deep.info.max_rate_8 = DEEP_MAX_RATE_8;
    deep.info.max_rate_16 = DEEP_MAX_RATE_16;
}

static uint32_t deep_capacity(int channels)
{
    return deep.ready ? (deep.blocks - DEEP_SPARE) * (DMA_FRAME / (channels / 8)) : 0;
}

static int deep_possible(const logic_analyzer_config_t *c)
{
    if (!deep.ready || c->samples_to_psram || (c->number_channels != 8 && c->number_channels != 16))
        return 0;
    if (logic_analyzer_ll_get_sample_rate(c->sample_rate) > (c->number_channels == 8 ? DEEP_MAX_RATE_8 : DEEP_MAX_RATE_16))
        return 0;
    if ((uint32_t)c->number_of_samples > deep_capacity(c->number_channels) || c->pretrigger_samples >= c->number_of_samples)
        return 0;
    if (c->pin_trigger >= 0)
    {
        for (int i = 0; i < c->number_channels; i++)
            if (c->pin[i] == c->pin_trigger)
                return 1;
        return 0; // Trigger muss unter den Kanälen sein (Flanke wird in den Daten gesucht)
    }
    return c->pretrigger_samples == 0;
}

static esp_err_t deep_start(logic_analyzer_config_t *c)
{
    int bps = c->number_channels / 8;
    int ds = DMA_FRAME / bps;
    // Stufe 1: SRAM-Ring, so groß wie möglich bis DEEP_SRAM_BLOCKS
    int m = DEEP_SRAM_BLOCKS;
    while (m >= DEEP_SRAM_MIN_BLOCKS && heap_caps_get_largest_free_block(MALLOC_CAP_DMA) < (size_t)m * DMA_FRAME + (m + 2) * sizeof(dmadesc_t) + 4096)
        m--;
    if (m < DEEP_SRAM_MIN_BLOCKS)
        return ESP_ERR_NO_MEM;
    la_frame.fb.len = (uint32_t)m * DMA_FRAME;
    la_frame.fb.buf = heap_caps_aligned_alloc(DMA_ALIGN, la_frame.fb.len, MALLOC_CAP_DMA);
    la_frame.dma = la_frame.fb.buf ? (dmadesc_t *)heap_caps_calloc(m, sizeof(dmadesc_t), MALLOC_CAP_DMA) : NULL;
    if (!la_frame.dma)
    {
        free(la_frame.fb.buf);
        la_frame.fb.buf = NULL;
        la_frame.fb.len = 0;
        return ESP_ERR_NO_MEM;
    }
    for (int x = 0; x < m; x++)
    {
        la_frame.dma[x].dw0.size = DMA_FRAME;
        la_frame.dma[x].dw0.length = DMA_FRAME;
        la_frame.dma[x].dw0.owner = 1;
        la_frame.dma[x].buffer = la_frame.fb.buf + DMA_FRAME * x;
        la_frame.dma[x].next = &la_frame.dma[(x + 1) % m]; // im Kreis
    }
    // Hat die CPU nach der letzten Aufnahme in den PSRAM-Ring geschrieben (Drehen), stehen dort schmutzige
    // Cache-Zeilen: zurückschreiben und verwerfen, sonst überschreiben sie später die neuen GDMA-Daten.
    esp_cache_msync(deep.ring, deep.blocks * DMA_FRAME, ESP_CACHE_MSYNC_FLAG_DIR_C2M | ESP_CACHE_MSYNC_FLAG_INVALIDATE);
    for (uint32_t i = 0; i < deep.blocks; i++)
        deep.tag[i] = DEEP_BAD;
    deep.gen++; // ab hier gehören die Daten im Ring nicht mehr zur vorigen Aufnahme
    deep.sram_blocks = m;
    deep.next = deep.issued = deep.checked = 0;
    deep.completed = 0;
    logic_analyzer_deep_info_t keep = deep.info;
    memset(&deep.info, 0, sizeof(deep.info));
    deep.info.ready = keep.ready;
    deep.info.ring_bytes = keep.ring_bytes;
    deep.info.max_rate_8 = keep.max_rate_8;
    deep.info.max_rate_16 = keep.max_rate_16;
    deep.info.used = 1;
    deep.info.sram_blocks = m;
    deep.info.window_ok = -1;
    deep.info.t_start_us = esp_timer_get_time();

    int trig_bit = -1;
    for (int i = 0; c->pin_trigger >= 0 && i < c->number_channels; i++)
        if (c->pin[i] == c->pin_trigger)
        {
            trig_bit = i;
            break;
        }
    la_ring.active = 1;
    la_ring.ring_samples = deep.blocks * ds; // gesucht und ausgeschnitten wird im PSRAM-Ring
    la_ring.desc_samples = ds;
    la_ring.pre = c->pretrigger_samples;
    la_ring.count = c->number_of_samples;
    la_ring.trig_bit = trig_bit < 0 ? 0 : trig_bit;
    la_ring.rising = c->trigger_edge == GPIO_INTR_POSEDGE;
    la_ring.any = c->trigger_edge == GPIO_INTR_ANYEDGE;
    la_ring.text = c->pin_trigger >= 0 && c->trigger_text_len > 0 && c->trigger_text_len <= LA_TRIGGER_TEXT_MAX;
    la_ring.immediate = c->pin_trigger < 0;
    la_ring.rate = logic_analyzer_ll_get_sample_rate(c->sample_rate);
    la_ring.bps = bps;
    la_ring.hold = hold_on(c, la_ring.text || la_ring.immediate);
    int post = c->number_of_samples - c->pretrigger_samples;
    uint32_t arm_at = (c->pretrigger_samples + ds - 1) / ds + 2; // genug Vorlauf im PSRAM-Ring
    uint32_t post_desc = (post + ds - 1) / ds + 1; // +1: die letzten RING_UNFINISHED gezählten sind noch nicht fertig
    deep.active = 1;
    deep.busy = 1;
    deep.run = 1;
    logic_analyzer_ll_config_ring(c->pin, c->sample_rate, c->number_channels, &la_frame, DMA_FRAME);
    deep.info.dma_cam = logic_analyzer_ll_dma_channel();
    esp_err_t ret = ESP_ERR_NO_MEM;
    if (pdPASS != xTaskCreate(logic_analyzer_task, "la_task", LA_TASK_STACK * 4, c, uxTaskPriorityGet(NULL), &logic_analyzer_task_handle))
        goto fail;
    ret = logic_analyzer_ll_init_ring_isr(logic_analyzer_task_handle, c->pin_trigger, c->trigger_edge, arm_at, post_desc,
                                          c->trigger_text, la_ring.text ? c->trigger_text_len : 0, c->trigger_text_baud);
    if (ret != ESP_OK)
    {
        vTaskDelete(logic_analyzer_task_handle);
        goto fail;
    }
    logic_analyzer_ll_ring_holdoff(la_ring.hold ? c->trigger_holdoff_us : 0);
    logic_analyzer_ll_ring_set_copier(deep.task);
    logic_analyzer_ll_start(); // sofort aufnehmen, der Trigger wird später scharf
    return ESP_OK;
fail:
    logic_analyzer_ll_stop();
    deep.run = 0;
    deep.active = 0;
    la_ring.active = 0;
    la_ring.immediate = 0;
    free(la_frame.dma);
    la_frame.dma = NULL;
    free(la_frame.fb.buf);
    la_frame.fb.buf = NULL;
    la_frame.fb.len = 0;
    return ret;
}

// Kopierer anhalten und warten, bis keine Kopie mehr unterwegs ist (vor dem Freigeben des SRAM-Rings)
static void deep_halt(void)
{
    deep.run = 0;
    for (int i = 0; i < 100 && deep.busy; i++)
    {
        xTaskNotifyGive(deep.task);
        vTaskDelay(1);
    }
    if (deep.busy)
        ESP_LOGE("LA", "Tief-Modus: Kopierer haelt nicht an");
    deep.active = 0;
    la_ring.immediate = 0;
}

// Aufnahme hat angehalten: letzte Blöcke kopieren lassen, Trigger im PSRAM-Ring suchen, Lücken prüfen, senden
static void deep_finish(logic_analyzer_config_t *cfg)
{
    int64_t t0 = esp_timer_get_time();
    uint32_t stop = logic_analyzer_ll_ring_count();
    uint32_t ready = stop >= RING_UNFINISHED ? stop - RING_UNFINISHED : 0; // die letzten gezählten Blöcke sind noch nicht fertig
    for (int i = 0; i < 100 && (deep.next < ready || deep.issued != deep.checked); i++)
    {
        xTaskNotifyGive(deep.task);
        vTaskDelay(1);
    }
    deep.run = 0;
    deep.info.drain_us = (uint32_t)(esp_timer_get_time() - t0);
    deep.info.blocks_total = stop;
    if (deep.next < ready || deep.info.err)
    {
        deep.info.window_ok = 0;
        cfg->logic_analyzer_cb(NULL, 0, 0, 0);
        return;
    }
    t0 = esp_timer_get_time();
    uint32_t w = 0;
    int ok = ring_extract(deep.ring, &w);
    const uint32_t n = la_ring.ring_samples, ds = la_ring.desc_samples;
    // jeder Block im Fenster muss vollständig und mit der richtigen Nummer im PSRAM-Ring liegen
    for (uint32_t b = w / ds; ok && b <= (w + la_ring.count - 1) / ds; b++)
        if (deep.tag[b % deep.blocks] != b)
        {
            ok = 0;
            deep.info.window_ok = 0;
            deep.info.first_bad_block = b;
        }
    if (ok)
        deep.info.window_ok = 1;
    deep.info.window_start = w;
    deep.info.trig_found = ok;
    uint8_t *buf = deep.ring + (w % n) * la_ring.bps;
    if (ok && (w % n) + la_ring.count > n) // Fenster läuft über das Ende des Rings: drehen (CPU schreibt), dann zurückschreiben
    {
        rotate_left8(deep.ring, n * la_ring.bps, (w % n) * la_ring.bps);
        esp_cache_msync(deep.ring, n * la_ring.bps, ESP_CACHE_MSYNC_FLAG_DIR_C2M);
        buf = deep.ring;
        deep.info.rotated = 1;
    }
    deep.info.extract_us = (uint32_t)(esp_timer_get_time() - t0);
    if (ok)
        cfg->logic_analyzer_cb(buf, la_ring.count, logic_analyzer_ll_get_sample_rate(cfg->sample_rate), cfg->number_channels);
    else
        cfg->logic_analyzer_cb(NULL, 0, 0, 0);
}

void logic_analyzer_deep_info(logic_analyzer_deep_info_t *info)
{
    *info = deep.info;
    info->max_samples_8 = deep_capacity(8);
    info->max_samples_16 = deep_capacity(16);
    info->ring_max_8 = deep.ready ? (DEEP_RING_MAX / DMA_FRAME - DEEP_SPARE) * DMA_FRAME : 0;
    info->ring_max_16 = info->ring_max_8 / 2;
}

static int deep_alloc(uint32_t blocks)
{
    deep.ring = heap_caps_aligned_alloc(64, blocks * DMA_FRAME, MALLOC_CAP_SPIRAM);
    deep.tag = heap_caps_malloc(blocks * sizeof(uint32_t), MALLOC_CAP_INTERNAL);
    if (deep.ring && deep.tag)
    {
        deep.blocks = blocks;
        deep.info.ring_bytes = blocks * DMA_FRAME;
        return 1;
    }
    free(deep.ring);
    free(deep.tag);
    deep.ring = NULL;
    deep.tag = NULL;
    return 0;
}

uint32_t logic_analyzer_deep_set_ring(uint32_t bytes)
{
    if (!deep.ready || deep.active || deep.busy)
        return 0;
    if (bytes < DEEP_RING_MIN)
        bytes = DEEP_RING_MIN;
    if (bytes > DEEP_RING_MAX)
        bytes = DEEP_RING_MAX;
    uint32_t blocks = bytes / DMA_FRAME;
    if (blocks == deep.blocks)
        return deep.blocks * DMA_FRAME;
    deep.gen++; // die gehaltene Aufnahme liegt im alten Ring: gilt nicht mehr
    // erst freigeben: 2 + 5 MB passen nicht gleichzeitig in den PSRAM
    free(deep.ring);
    free(deep.tag);
    deep.ring = NULL;
    deep.tag = NULL;
    if (deep_alloc(blocks))
        return deep.blocks * DMA_FRAME;
    if (!deep_alloc(DEEP_RING_BYTES / DMA_FRAME))
    {
        ESP_LOGW("LA", "Tief-Modus: PSRAM-Ring nicht mehr anzulegen");
        deep.ready = 0;
        deep.info.ready = 0;
    }
    return 0;
}
uint32_t logic_analyzer_deep_generation(void)
{
    return deep.gen;
}
int logic_analyzer_deep_owns(const void *p, uint32_t bytes)
{
    const uint8_t *b = (const uint8_t *)p;
    return deep.ready && b >= deep.ring && b + bytes <= deep.ring + deep.blocks * DMA_FRAME;
}
#else
void logic_analyzer_deep_info(logic_analyzer_deep_info_t *info)
{
    memset(info, 0, sizeof(*info));
}
uint32_t logic_analyzer_deep_generation(void)
{
    return 0;
}
uint32_t logic_analyzer_deep_set_ring(uint32_t bytes)
{
    (void)bytes;
    return 0;
}
int logic_analyzer_deep_owns(const void *p, uint32_t bytes)
{
    (void)p; (void)bytes;
    return 0;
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
#ifdef LA_DEEP
    if (deep.active)
        deep_halt(); // laufende Kopien abwarten, bevor der SRAM-Ring frei wird
#endif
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
#ifdef LA_DEEP
            if (la_ring.active && deep.active)
            {
                deep_finish(cfg);
                logic_analyzer_stop();
                vTaskDelete(logic_analyzer_task_handle);
            }
#endif
            if (la_ring.active)
            {
                uint32_t w = 0;
                int ok = ring_extract((uint8_t *)la_frame.fb.buf, &w);
                rotate_left8((uint8_t *)la_frame.fb.buf, la_ring.ring_samples * la_ring.bps, (w % la_ring.ring_samples) * la_ring.bps);
                if (ok)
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
#ifdef LA_DEEP
    deep_init(); // PSRAM-Ring früh in einem Stück anlegen, GDMA-Kopierer installieren, solange nichts aufnimmt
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
    // check number of samples (mehr als in den SRAM passt: nur im Tief-Modus)
    int use_deep = 0;
#ifdef LA_DEEP
    if (config->number_of_samples > hw_param.max_sample_cnt)
        use_deep = deep_possible(config);
#endif
    if ((config->number_of_samples > hw_param.max_sample_cnt && !use_deep) || config->number_of_samples < hw_param.min_sample_cnt)
    {
        goto _ret;
    }
    // check psram mode
    if (config->samples_to_psram > hw_param.available_psram || config->samples_to_psram < 0)
    {
        goto _ret;
    }

#ifdef LA_DEEP
    if (use_deep)
    {
        ret = deep_start(config);
        if (ret == ESP_OK)
            return ESP_OK;
        goto _retcode;
    }
#endif
#ifdef LA_RING
    // Vorlauf: nur mit Trigger und Vorlauf kleiner als die Aufnahme (ESP32: 16 Kanäle, S3: 8 oder 16)
    la_ring.active = 0;
    la_ring.immediate = 0;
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
        // Die Flanke liegt irgendwo im Deskriptor, den die GDMA beim Trigger schreibt: Vorlauf und Nachlauf getrennt
        // aufrunden, sonst fehlt bei einer Flanke am Anfang des Deskriptors ein Stück Vorlauf
        int pre_d = (config->pretrigger_samples + ds - 1) / ds, post_d = (config->number_of_samples - config->pretrigger_samples + ds - 1) / ds;
        int m = pre_d + post_d + RING_SPARE_DESC;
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
                la_ring.hold = hold_on(config, la_ring.text);
                int post = config->number_of_samples - config->pretrigger_samples;
                uint32_t arm_at = (config->pretrigger_samples + ds - 1) / ds + 2; // genug Vorlauf im Ring
                uint32_t post_desc = (post + ds - 1) / ds + 1; // +1: die letzten RING_UNFINISHED gezählten sind noch nicht fertig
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
                logic_analyzer_ll_ring_holdoff(la_ring.hold ? config->trigger_holdoff_us : 0);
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
