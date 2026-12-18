#pragma once

#include "stdint.h"
#include "esp_err.h"

#ifdef __cplusplus
extern "C"
{
#endif

    /**
     * @brief logic analyzer callback
     *
     * @param- uint8_t *samle_buf   -  return pointer of samples
     * @param- int samples          - count of samples in 4/8/16 bit word depending of sample width
     * @param- int sample_rate      - real sample rate in HZ
     * @param- int channels         - meashured channels
     * if param == 0 -> timeout detected
     *
     */
#define LA_TRIGGER_TEXT_MAX 32 // höchstens so viele Zeichen im Text-Trigger

    typedef void (*logic_analyzer_cb_t)(uint8_t *samle_buf, int samples, int sample_rate, int channels);

    typedef struct
    {
        int pin[16];                           // GPIO pin ESP32=>(0-39) ESP32S3=>(0-48) , -1 - disable , on 8bit mode use lower 8 pin [0,7]
        int pin_trigger;                       // trigger GPIO pin, -1 - disable
        int trigger_edge;                      // POS_EDGE/NEG_EDGE/ANY_EDGE
        int number_of_samples;                 // Number of samples in 8/16 bit word depending of sample width
        int sample_rate;                       // Sample rate in HZ ( 5000-80000000 ) depending of target, sample width, use psram
        int number_channels;                   // Meashured Channels  8-16 ( 16-esp32, 8/16 esp32s3, 1/2/4 esp32c3)
        int samples_to_psram;                  // Save sample to psram if it`s possible -> 0-ram, 1-psram (esp32s3)
        int meashure_timeout;                  // MAX meashured time in FreeRtos Tick - if timeout = 0 - stop&reset logic analyser
        logic_analyzer_cb_t logic_analyzer_cb; // logic analyzer callback
        int pretrigger_samples;                // Vorlauf: Samples vor dem Trigger (0 = keiner; nur ESP32, 16 Kanäle)
        int trigger_text_len;                  // Text-Trigger: Länge der Zeichenfolge, 0 = Trigger auf Flanke (nur mit Vorlauf)
        int trigger_text_baud;                 // Baudrate der UART-Leitung pin_trigger (8N1, Ruhepegel high)
        uint8_t trigger_text[LA_TRIGGER_TEXT_MAX];
        uint32_t trigger_holdoff_us;           // Hold-off: nach einer Flanke so lange nicht auslösen (0 = aus; nur mit Vorlauf oder Tief-Modus)
    } logic_analyzer_config_t;

    /**
     * @brief HW struct returned from logic_analyzer_get_hw_param( channels, psram )
     */
    typedef struct
    {
        int max_channels;     // out - max channels for target
        int min_channels;     // out - min channels for target
        int max_sample_rate;  // out - max sample rate for target & current channels & current psram
        int min_sample_rate;  // out - min sample rate for target & current channels & current psram
        int max_sample_cnt;   // out - max sample cnt for target & psram & free ram/psram
        int min_sample_cnt;   // out - min sample cnt for target & psram
        int available_psram;  // out - 1 psram, 0 ram
        int current_psram;    // in/out hw support psram ( 0/1 ) - return min psram ( ram ) if psram out of range
        int current_channels; // in/out return min channels if channels out of range (8/16)
    } logic_analyzer_hw_param_t;

    /*
     * @breif get current HW logic_analyzer param on dependency of target, free ram, psram, channels
     *
     * @param logic_analyzer_hw_param_t *hw in/out pointer to hw struct
     *                                   current_psram - in psram
     *                                   current_channels - in channels
     *
     * @return
     *     - ESP_OK                 Success
     *     - ESP_ERR_INVALID_ARG    Parameter error
     *     - ESP_FAIL               Initialize fail
     */
    esp_err_t logic_analyzer_get_hw_param(logic_analyzer_hw_param_t *hw);

    /**
     * @brief Start logic analyzer
     *
     * @param config Configurations - see logic_analyzer_config_t struct
     *
     * @return
     *     - ESP_OK                 Success
     *     - ESP_ERR_INVALID_ARG    Parameter error
     *     - ESP_ERR_NO_MEM         No memory to initialize logic_analyzer
     *     - ESP_ERR_INVALID_STATE  logic_analyzer already working
     *     - ESP_FAIL               Initialize fail
     */
    esp_err_t start_logic_analyzer(logic_analyzer_config_t *config);

    /**
     * @brief Wartet die Aufnahme noch auf den Text-Trigger, das Warten beenden (Callback mit NULL wie bei Timeout).
     *        Eine Aufnahme, die schon ausgelöst hat oder gerade gesendet wird, bleibt unberührt.
     */
    void logic_analyzer_abort_text_wait(void);

    /** @brief Einmal beim Start aufrufen, damit der Speicher für Aufnahmen in einem Stück bleibt. */
    void logic_analyzer_warmup(void);

    /** @brief Tief-Modus (ESP32-S3 mit PSRAM): Aufnahmen größer als der SRAM laufen über einen SRAM-Ring und einen
     *         GDMA-Kopierer in einen PSRAM-Ring. Zustand und Werte der letzten Aufnahme im Tief-Modus. */
    typedef struct
    {
        int ready;                 // PSRAM-Ring und Kopierer bereit
        uint32_t ring_bytes;       // Größe des PSRAM-Rings
        uint32_t max_samples_8;    // größte Aufnahme mit 8 Kanälen
        uint32_t max_samples_16;   // größte Aufnahme mit 16 Kanälen
        uint32_t ring_max_8;       // größte Aufnahme mit 8 Kanälen beim größten Ring (logic_analyzer_deep_set_ring)
        uint32_t ring_max_16;      // dto. 16 Kanäle
        int max_rate_8;            // höchste Abtastrate im Tief-Modus, 8 Kanäle
        int max_rate_16;           // dto. 16 Kanäle
        // letzte Aufnahme im Tief-Modus
        int used;                  // 1 = es gab eine
        uint32_t sram_blocks;      // Blöcke im SRAM-Ring (Stufe 1)
        uint32_t blocks_total;     // aufgenommene Blöcke bis zum Anhalten
        uint32_t copies;           // GDMA-Kopien
        uint32_t gaps;             // verlorene Blöcke (Kopierer zu langsam)
        uint32_t lag_max;          // größter Rückstand des Kopierers in Blöcken
        int err;                   // Fehler des Kopiertreibers
        int window_ok;             // 1 = alle Blöcke im Fenster gültig, 0 = Lücke, -1 = noch nicht fertig
        uint32_t first_bad_block;  // erste Lücke im Fenster
        uint32_t window_start;     // erstes Sample des Fensters (absolute Nummer)
        int trig_found;            // Trigger in den Daten gefunden
        int rotated;               // Fenster lief über das Ringende, CPU hat gedreht
        uint32_t drain_us;         // Warten auf die letzten Kopien nach dem Anhalten
        uint32_t extract_us;       // Suchen, Prüfen, Drehen
        int64_t t_start_us;        // Startzeit (esp_timer)
        int dma_cam;               // GDMA-Kanal der Erfassung
    } logic_analyzer_deep_info_t;
    void logic_analyzer_deep_info(logic_analyzer_deep_info_t *info);
    /** @brief Nummer der letzten Aufnahme im Tief-Modus; ändert sich, sobald eine neue den PSRAM-Ring beschreibt. */
    uint32_t logic_analyzer_deep_generation(void);
    /** @brief PSRAM-Ring neu anlegen, 1–5 MB (Standard 2 MB), nur wenn gerade nichts aufnimmt. Die gehaltene Aufnahme
     *         gilt danach nicht mehr. Klappt das Anlegen nicht, bleibt der Standard. Rückgabe: Größe in Byte, 0 = Fehler. */
    uint32_t logic_analyzer_deep_set_ring(uint32_t bytes);
    /** @brief 1, wenn der Bereich ganz im PSRAM-Ring liegt (die Daten bleiben dann bis zur nächsten Tief-Aufnahme). */
    int logic_analyzer_deep_owns(const void *p, uint32_t bytes);
    /** @brief Fehlersuche: Zählerstände und Ergebnis der letzten Trigger-Suche im Ring als Text. */
    const char *logic_analyzer_ring_debug(void);

    /** @brief 1, solange eine Aufnahme läuft oder auf den Trigger wartet (für die Status-LED). */
    int logic_analyzer_is_running(void);

    /** @brief Wer zuletzt mit dem Analysator gesprochen hat (für die Status-LED). */
    typedef enum { LA_SOURCE_USB = 1, LA_SOURCE_WEB = 2 } la_source_t;

    /** @brief Wird bei jedem Befehl über USB (SUMP) oder WLAN (Web) aufgerufen. Schwach definiert:
     *         die Firmware kann eine eigene Fassung mitbringen, sonst passiert nichts. */
    void la_status_activity(la_source_t source);

    /** @brief Erweiterter Befehl über USB (Textzeile ohne \n). Antwort als JSON nach reply, Rückgabe = Länge (0 = keine).
     *         Schwach definiert; die Firmware bringt die echte Fassung mit. */
    int la_ext_command(const char *line, char *reply, int max);

#ifdef __cplusplus
}
#endif
