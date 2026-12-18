#pragma once

#include "logic_analyzer_const_definition.h"
#include "logic_analyzer_pin_definition.h"

#ifdef __cplusplus
extern "C"
{
#endif

typedef struct dma_descriptor_align8_s dmadesc_t;
struct dma_descriptor_align8_s {
    struct {
        uint32_t size : 12;         /*!< Buffer size */
        uint32_t length : 12;       /*!< Number of valid bytes in the buffer */
        uint32_t reversed24_27 : 4; /*!< Reserved */
        uint32_t err_eof : 1;       /*!< Whether the received buffer contains error */
        uint32_t reserved29 : 1;    /*!< Reserved */
        uint32_t suc_eof : 1;       /*!< Whether the descriptor is the last one in the link */
        uint32_t owner : 1;         /*!< Who is allowed to access the buffer that this descriptor points to */
    } dw0;                          /*!< Descriptor Word 0 */
    void *buffer;                   /*!< Pointer to the buffer */
    dmadesc_t *next;  /*!< Pointer to the next descriptor (set to NULL if the descriptor is the last one, e.g. suc_eof=1) */
    uint32_t free;
}; //__attribute__((aligned(8)));
ESP_STATIC_ASSERT(sizeof(dmadesc_t) == 16, "dma_descriptor_align8_t should occupy 16 bytes in memory");



    /**
     * @brief Data structure of logic analyzer frame buffer
     */
    typedef struct
    {
        uint8_t *buf; // Pointer to the sample data
        size_t len;   // Length of the buffer in bytes
    } la_fb_t;

    typedef struct
    {
        la_fb_t fb;
        dmadesc_t *dma; // Pointer of dma frame
    } la_frame_t;

    /**
     *  @brief logic analyzer config i2s
     *        configure all i2s struct,before stert
     *
     *  @param- int data_pins   - pointer of data GPIO array pin[16] ( 0-15 )
     *  @param- int pin_trigger - trigger GPIO ( -1 disable )
     *  @param- int sample_rate - real sample rate in HZ
     *  @param- la_frame_t *frame - pointer of dma frame ( dma desriptor, sample buffer, sample buffer len )
     *
     *  @return
     */
    void logic_analyzer_ll_config(int *data_pins, int sample_rate, int channels, la_frame_t *frame);
    /**
     *  @brief logic analyzer start meashure
     *
     */
    void logic_analyzer_ll_start();

    void logic_analyzer_ll_triggered_start(int pin_trigger, int trigger_edge);

    /**
     *  @brief logic analyzer stop meashure
     *
     */
    void logic_analyzer_ll_stop();
    /**
     *  @brief logic analyzer init dma eof isr
     *          isr after full dma transfer
     *  @param-  TaskHandle_t task  - notify main task after full dma transfer
     *
     *  @return
     */
    esp_err_t logic_analyzer_ll_init_dma_eof_isr(TaskHandle_t task);
    /**
     *  @brief logic analyzer free dma eof isr
     *
     *  @return
     */
    void logic_analyzer_ll_deinit_dma_eof_isr();
    /**
     *  @brief logic analyzer return real sample rate
     *
     *  @param  int sample_rate  - config sample rate
     *
     *  @return  real sample rate
     */
    int logic_analyzer_ll_get_sample_rate(int sample_rate);

    /**
     *  Vorlauf (Pre-Trigger), nur ESP32: die DMA schreibt im Kreis über alle Deskriptoren.
     *  Ab arm_at fertigen Deskriptoren ist der Trigger scharf; nach dem Trigger laufen noch
     *  post_desc + 1 Deskriptoren, dann hält die Aufnahme an und der Task wird geweckt.
     */
    void logic_analyzer_ll_config_ring(int *data_pins, int sample_rate, int channels, la_frame_t *frame, int desc_bytes);
    esp_err_t logic_analyzer_ll_init_ring_isr(TaskHandle_t task, int pin_trigger, int trigger_edge, uint32_t arm_at, uint32_t post_desc,
                                              const uint8_t *text, int text_len, int text_baud);
    void logic_analyzer_ll_warmup(void);               // einmal vor der ersten Aufnahme
    int logic_analyzer_ll_ring_triggered(void);        // 1 = Trigger war schon da
    uint32_t logic_analyzer_ll_ring_trigger_us(void);  // Text-Trigger: µs nach dem Deskriptor trig_cnt
    void logic_analyzer_ll_deinit_ring_isr(void);
    /** Hold-off (Sperrzeit) wie am Oszilloskop, nur beim Flanken-Trigger: Die erste Flanke nach dem Scharfschalten
     *  startet die Sperrzeit, ausgelöst wird erst auf die erste Flanke danach. 0 = aus. Nach init_ring_isr setzen. */
    void logic_analyzer_ll_ring_holdoff(uint32_t us);
    uint32_t logic_analyzer_ll_ring_hold_end(void); // Zählerstand am Ende der Sperrzeit (ab da wird die Flanke gesucht)
    /** Zählerstände (fertige Deskriptoren) beim Scharfschalten, beim Trigger und beim Anhalten */
    void logic_analyzer_ll_ring_result(uint32_t *arm_cnt, uint32_t *trig_cnt, uint32_t *stop_cnt);
    const char *logic_analyzer_ll_ring_debug(void); // Fehlersuche: Registerstände als Text
    /** Tief-Modus (nur ESP32-S3): Kopierer-Task, der nach jedem fertigen Block geweckt wird (NULL = keiner).
     *  Erst nach logic_analyzer_ll_init_ring_isr setzen. pin_trigger < 0 dort heißt: ohne Trigger, sofort ausgelöst. */
    void logic_analyzer_ll_ring_set_copier(TaskHandle_t copier);
    uint32_t logic_analyzer_ll_ring_count(void); // fertige Blöcke seit dem Start, frisch aus der GDMA
    int logic_analyzer_ll_ring_stopped(void);    // 1 = Aufnahme hat angehalten, der Zähler steht
    int logic_analyzer_ll_dma_channel(void);     // GDMA-Kanal der Erfassung (Fehlersuche)

    // from hi-level nterrupt
    void ll_hi_level_triggered_isr_start(int pin_trigger, int trigger_edge);
    void ll_hi_level_triggered_isr_timeout_stop(void);

#ifdef __cplusplus
}
#endif