// Logic Analyzer auf dem diymore ESP32-S3: Weboberflaeche (WLAN) und PulseView (SUMP ueber Buchse "COM").
// Die Analyse selbst kommt aus der Komponente ok-home/logic_analyzer.
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "esp_log.h"
#include "logic_analyzer_sump.h"
#include "logic_analyzer_ws_server.h"

static const char *TAG = "la_main";

void app_main(void)
{
    ESP_LOGI(TAG, "Logic Analyzer startet");
    logic_analyzer_sump();       // eigene Task, UART0 an GPIO43/44
    logic_analyzer_ws_server();  // WLAN verbinden, Weboberflaeche starten
    while (1) {
        vTaskDelay(portMAX_DELAY);
    }
}
