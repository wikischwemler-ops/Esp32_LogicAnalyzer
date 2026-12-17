// Status-LED (RGB, WS2812) des ESP32-S3-Boards: gedimmt, weiche Übergänge, Farbe = Verbindung.
//
//   Weiß, einmal weich auf und ab   Start
//   Blau, schnelles Blinken          verbindet mit dem Heimnetz
//   Blau, Doppelblitz                WLAN (Heimnetz) bereit
//   Türkis, Doppelblitz              eigenes WLAN „ESP32-LA-xxxx“ offen (z. B. an der Powerbank)
//   Grün, Doppelblitz                USB: PC-Software arbeitet über die Buchse „COM“ (WLAN dann aus)
//   Farbe pulsiert schnell           Aufnahme läuft oder wartet auf den Trigger
//   Kurzer weißer Blitz              Aufnahme fertig, Daten gehen an den PC
//
// Helligkeit: CONFIG_LA_STATUS_LED_BRIGHTNESS (1-255), der Werksstand des Boards ist viel heller.
#include <math.h>
#include <stdbool.h>
#include "sdkconfig.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "esp_timer.h"
#include "esp_wifi.h"
#include "esp_log.h"
#include "driver/rmt_tx.h"
#include "logic_analyzer_hal.h"
#include "status_led.h"

#if CONFIG_LA_STATUS_LED

static const char *TAG = "status_led";
extern bool la_wifi_radio_off; // logic_analyzer_wifi_connect.c
static rmt_channel_handle_t s_chan;
static rmt_encoder_handle_t s_enc;
static volatile int64_t s_usb_ms = -1000000; // letzter Befehl über USB
static volatile int64_t s_web_ms = -1000000; // letzter Befehl über WLAN

typedef struct { float r, g, b; } rgb_t;
static const rgb_t WHITE = {1, 1, 1}, BLUE = {0, 0.15f, 1}, CYAN = {0, 0.8f, 0.8f}, GREEN = {0, 1, 0.1f};

static int64_t now_ms(void) { return esp_timer_get_time() / 1000; }

// Wird aus SUMP (USB) und der Weboberfläche (WLAN) bei jedem Befehl aufgerufen
void la_status_activity(la_source_t source)
{
    if (source == LA_SOURCE_USB) s_usb_ms = now_ms();
    else s_web_ms = now_ms();
}

// Weicher Puls (Kosinus) von 0 auf 1 und zurück, Dauer len ab Zeitpunkt start
static float pulse(int64_t t, int64_t start, int64_t len)
{
    if (t < start || t >= start + len) return 0;
    return 0.5f - 0.5f * cosf(2.0f * (float)M_PI * (float)(t - start) / (float)len);
}
static float double_flash(int64_t t) { int64_t p = t % 2400; return fmaxf(pulse(p, 0, 260), pulse(p, 360, 260)); }
static float breathe(int64_t t, int64_t period, float low) { return low + (1 - low) * pulse(t % period, 0, period); }
static float blink(int64_t t, int64_t period) { return pulse(t % period, 0, period / 2); }

static void send(rgb_t c, float level)
{
    // Gammakorrektur, damit schwache Stufen gleichmäßig wirken
    float k = powf(fminf(fmaxf(level, 0), 1), 2.2f) * CONFIG_LA_STATUS_LED_BRIGHTNESS;
    uint8_t r = (uint8_t)lroundf(c.r * k), g = (uint8_t)lroundf(c.g * k), b = (uint8_t)lroundf(c.b * k);
#if CONFIG_LA_STATUS_LED_ORDER_RGB
    uint8_t px[3] = {r, g, b};
#else
    uint8_t px[3] = {g, r, b}; // WS2812: grün, rot, blau
#endif
    static uint8_t last[3] = {1, 1, 1};
    if (px[0] == last[0] && px[1] == last[1] && px[2] == last[2]) return;
    last[0] = px[0]; last[1] = px[1]; last[2] = px[2];
    rmt_transmit_config_t tx = {.loop_count = 0};
    rmt_transmit(s_chan, s_enc, px, sizeof(px), &tx);
    rmt_tx_wait_all_done(s_chan, 20);
}

typedef enum { NET_NONE, NET_CONNECTING, NET_HOME, NET_OWN } net_t;
static net_t wifi_state(void)
{
    wifi_mode_t mode;
    if (esp_wifi_get_mode(&mode) != ESP_OK) return NET_NONE;
    if (mode == WIFI_MODE_AP) return NET_OWN;
    wifi_ap_record_t ap;
    return esp_wifi_sta_get_ap_info(&ap) == ESP_OK ? NET_HOME : NET_CONNECTING;
}

static void status_led_task(void *arg)
{
    int was_running = 0;
    int64_t flash_until = 0, t0 = now_ms();
    while (1) {
        int64_t t = now_ms(), up = t - t0;
        int running = logic_analyzer_is_running();
        if (was_running && !running) flash_until = t + 150;
        was_running = running;

        net_t net = wifi_state();
        // USB-Betrieb (WLAN aus) oder zuletzt über USB angesprochen: grün
        bool usb = la_wifi_radio_off || (t - s_usb_ms < 20000 && s_usb_ms >= s_web_ms);
        rgb_t c = usb ? GREEN : net == NET_OWN ? CYAN : net == NET_NONE ? GREEN : BLUE;

        if (up < 1600) send(WHITE, pulse(up, 0, 1600));                         // Start
        else if (t < flash_until) send(WHITE, 1);                                  // Aufnahme fertig
        else if (running) send(c, breathe(t, 500, 0.15f));                        // Aufnahme läuft
        else if (!usb && net == NET_CONNECTING) send(BLUE, blink(t, 400));         // verbindet
        else send(c, double_flash(t));                                             // bereit
        vTaskDelay(pdMS_TO_TICKS(20));
    }
}

void status_led_start(void)
{
    rmt_tx_channel_config_t cc = {
        .gpio_num = CONFIG_LA_STATUS_LED_GPIO, .clk_src = RMT_CLK_SRC_DEFAULT,
        .resolution_hz = 10 * 1000 * 1000, .mem_block_symbols = 48, .trans_queue_depth = 2};
    // WS2812: 0 = 0,3 µs hoch + 0,9 µs tief, 1 = 0,9 µs hoch + 0,3 µs tief (Takt 0,1 µs)
    rmt_bytes_encoder_config_t ec = {
        .bit0 = {.level0 = 1, .duration0 = 3, .level1 = 0, .duration1 = 9},
        .bit1 = {.level0 = 1, .duration0 = 9, .level1 = 0, .duration1 = 3},
        .flags.msb_first = 1};
    if (rmt_new_tx_channel(&cc, &s_chan) != ESP_OK || rmt_new_bytes_encoder(&ec, &s_enc) != ESP_OK || rmt_enable(s_chan) != ESP_OK) {
        ESP_LOGW(TAG, "Status-LED an GPIO%d nicht verfuegbar", CONFIG_LA_STATUS_LED_GPIO);
        return;
    }
    xTaskCreate(status_led_task, "status_led", 3072, NULL, 2, NULL);
}

#else
void status_led_start(void) {}
#endif
