// Logic Analyzer auf dem diymore ESP32-S3: Weboberflaeche (WLAN) und PulseView (SUMP ueber Buchse "COM").
// Die Analyse selbst kommt aus der Komponente ok-home/logic_analyzer.
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "esp_log.h"
#include "logic_analyzer_sump.h"
#include "status_led.h"
#include "la_ext.h"
#ifdef CONFIG_ANALYZER_USE_WS
#include "logic_analyzer_ws_server.h"
#endif

static const char *TAG = "la_main";

#ifdef CONFIG_LA_TESTSIGNAL
#include "driver/uart.h"
#include "driver/ledc.h"
#include <stdio.h>

// Testsignale: UART1 sendet alle 500 ms einen Satz mit Zaehler 0-9; LEDC gibt 1 kHz aus.
// Per Drahtbruecke auf einen Analysatoreingang legen und in der PC-App ansehen.
static void test_uart_task(void *arg)
{
    uart_config_t cfg = { .baud_rate = 115200, .data_bits = UART_DATA_8_BITS, .parity = UART_PARITY_DISABLE,
                          .stop_bits = UART_STOP_BITS_1, .flow_ctrl = UART_HW_FLOWCTRL_DISABLE,
                          .source_clk = UART_SCLK_DEFAULT };
    uart_driver_install(UART_NUM_1, 256, 256, 0, NULL, 0);
    uart_param_config(UART_NUM_1, &cfg);
    uart_set_pin(UART_NUM_1, CONFIG_LA_TEST_UART_TX_PIN, UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE);
    int packet = 0;
    while (1) {
        // Der Zaehler aendert sich jedes Mal: damit laesst sich der Trigger auf eine Zeichenfolge pruefen
        char text[48];
        int n = snprintf(text, sizeof(text), "Hello World, this is packet %d\r\n", packet);
        packet = (packet + 1) % 10;
        uart_write_bytes(UART_NUM_1, text, n);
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
    status_led_start();          // gedimmte RGB-LED: Farbe zeigt USB oder WLAN
#ifdef CONFIG_LA_TESTSIGNAL
    test_signals_start();
#endif
    logic_analyzer_sump();       // eigene Task, UART0 an GPIO43/44
#ifdef CONFIG_ANALYZER_USE_WS
    logic_analyzer_ws_server();  // WLAN verbinden, Weboberflaeche starten
    la_ext_start_discovery();    // PC-Software findet den ESP per Rundruf im WLAN
#endif
    while (1) {
        vTaskDelay(portMAX_DELAY);
    }
}
