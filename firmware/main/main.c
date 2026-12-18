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

void app_main(void)
{
    ESP_LOGI(TAG, "Logic Analyzer startet");
    status_led_start();          // gedimmte RGB-LED: Farbe zeigt USB oder WLAN
    la_testsig_start();          // Testsignale (UART, PWM, I2C, SPI), falls eingeschaltet
    logic_analyzer_sump();       // eigene Task, UART0 an GPIO43/44
#ifdef CONFIG_ANALYZER_USE_WS
    logic_analyzer_ws_server();  // WLAN verbinden, Weboberflaeche starten
    la_ext_start_discovery();    // PC-Software findet den ESP per Rundruf im WLAN
#endif
    while (1) {
        vTaskDelay(portMAX_DELAY);
    }
}
