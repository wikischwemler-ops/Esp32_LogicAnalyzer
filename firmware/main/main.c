// Logic Analyzer auf dem diymore ESP32-S3: Weboberflaeche (WLAN) und PulseView (SUMP ueber Buchse "COM").
// Die Analyse selbst kommt aus der Komponente ok-home/logic_analyzer.
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "esp_log.h"
#include "logic_analyzer_sump.h"
#ifdef CONFIG_ANALYZER_USE_WS
#include "logic_analyzer_ws_server.h"
#endif

static const char *TAG = "la_main";

#ifdef CONFIG_LA_TESTSIGNAL
#include "driver/uart.h"
#include "driver/ledc.h"
#include "esp_rom_sys.h"

// Testsignale: UART1 sendet alle 500 ms zwei Pakete, "Hello" und 0,8 ms danach "World"; LEDC gibt 1 kHz aus.
// Per Drahtbruecke auf einen Analysatoreingang legen und in der PC-App ansehen.
static void test_uart_task(void *arg)
{
    uart_config_t cfg = { .baud_rate = 115200, .data_bits = UART_DATA_8_BITS, .parity = UART_PARITY_DISABLE,
                          .stop_bits = UART_STOP_BITS_1, .flow_ctrl = UART_HW_FLOWCTRL_DISABLE,
                          .source_clk = UART_SCLK_DEFAULT };
    uart_driver_install(UART_NUM_1, 256, 256, 0, NULL, 0);
    uart_param_config(UART_NUM_1, &cfg);
    uart_set_pin(UART_NUM_1, CONFIG_LA_TEST_UART_TX_PIN, UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE);
    while (1) {
        // Pause kurz genug, dass beide Pakete bei 200 us/Feld in ein Bild passen; der Trigger rastet auf "Hello" ein
        uart_write_bytes(UART_NUM_1, "Hello", 5);
        uart_wait_tx_done(UART_NUM_1, pdMS_TO_TICKS(100));
        esp_rom_delay_us(800);
        uart_write_bytes(UART_NUM_1, "World", 5);
        vTaskDelay(pdMS_TO_TICKS(500));
    }
}

static void test_signals_start(void)
{
    ledc_timer_config_t t = { .speed_mode = LEDC_HIGH_SPEED_MODE, .duty_resolution = LEDC_TIMER_8_BIT,
                              .timer_num = LEDC_TIMER_0, .freq_hz = 1000, .clk_cfg = LEDC_AUTO_CLK };
    ledc_timer_config(&t);
    ledc_channel_config_t c = { .gpio_num = CONFIG_LA_TEST_CLOCK_PIN, .speed_mode = LEDC_HIGH_SPEED_MODE,
                                .channel = LEDC_CHANNEL_0, .timer_sel = LEDC_TIMER_0, .duty = 128, .hpoint = 0 };
    ledc_channel_config(&c);
    xTaskCreate(test_uart_task, "test_uart", 2048, NULL, 3, NULL);
}
#endif

void app_main(void)
{
    ESP_LOGI(TAG, "Logic Analyzer startet");
#ifdef CONFIG_LA_TESTSIGNAL
    test_signals_start();
#endif
    logic_analyzer_sump();       // eigene Task, UART0 an GPIO43/44
#ifdef CONFIG_ANALYZER_USE_WS
    logic_analyzer_ws_server();  // WLAN verbinden, Weboberflaeche starten
#endif
    while (1) {
        vTaskDelay(portMAX_DELAY);
    }
}
