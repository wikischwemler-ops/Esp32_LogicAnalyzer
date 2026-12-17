/*
   This example code is in the Public Domain (or CC0 licensed, at your option.)

   Unless required by applicable law or agreed to in writing, this
   software is distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR
   CONDITIONS OF ANY KIND, either express or implied.
*/

#include <string.h>
#include <stdio.h>
#include "esp_wifi.h"
#include "esp_mac.h"
#include "esp_event.h"
#include "freertos/event_groups.h"
#include <esp_log.h>
#include <nvs_flash.h>
#include <nvs.h>
#include <stdbool.h>
#include "esp_netif.h"
#include "esp_http_server.h"

#define STA_ESP_MAXIMUM_RETRY 5

/* FreeRTOS event group to signal when we are connected*/
static EventGroupHandle_t s_wifi_event_group;

/* The event group allows multiple bits for each event, but we only care about two events:
 * - we are connected to the AP with an IP
 * - we failed to connect after the maximum amount of retries */
#define WIFI_CONNECTED_BIT BIT0
#define WIFI_FAIL_BIT BIT1

static const char *TAG = "la_wifi_connect";

static int short_retry_num = 0;

static void event_handler_sta(void *arg, esp_event_base_t event_base,
                              int32_t event_id, void *event_data)
{
    if (event_base == WIFI_EVENT && event_id == WIFI_EVENT_STA_START)
    {
        esp_wifi_connect();
    }
    else if (event_base == WIFI_EVENT && event_id == WIFI_EVENT_STA_DISCONNECTED)
    {
        if (short_retry_num < STA_ESP_MAXIMUM_RETRY)
        {
            esp_wifi_connect();
            short_retry_num++;
            ESP_LOGI(TAG, "retry to connect to the AP");
        }
        else
        {
            // check long retry
            xEventGroupSetBits(s_wifi_event_group, WIFI_FAIL_BIT);
        }
        ESP_LOGI(TAG, "connect to the AP fail");
    }
    else if (event_base == IP_EVENT && event_id == IP_EVENT_STA_GOT_IP)
    {
        ip_event_got_ip_t *event = (ip_event_got_ip_t *)event_data;
        ESP_LOGI(TAG, "got ip:" IPSTR, IP2STR(&event->ip_info.ip));
        short_retry_num = 0;
        xEventGroupSetBits(s_wifi_event_group, WIFI_CONNECTED_BIT);
    }
}

// Kein Heimnetz: eigenes WLAN aufmachen, z. B. für den Betrieb an der Powerbank. Weboberfläche dann unter 192.168.4.1
// Nach Verbindungsverlust neu versuchen, außer das WLAN wurde absichtlich abgeschaltet (USB-Betrieb)
bool la_wifi_radio_off = false;
static void reconnect(void *arg, esp_event_base_t base, int32_t id, void *data)
{
    if (!la_wifi_radio_off)
        esp_wifi_connect(); // ein Versuch dauert einige Sekunden, danach kommt wieder dieses Ereignis
}

static esp_err_t start_softap(void)
{
    esp_netif_create_default_wifi_ap();
    uint8_t mac[6];
    esp_read_mac(mac, ESP_MAC_WIFI_SOFTAP);
    wifi_config_t ap = {0};
    int n = snprintf((char *)ap.ap.ssid, sizeof(ap.ap.ssid), "%s-%02X%02X", CONFIG_ANALYZER_AP_SSID, mac[4], mac[5]);
    ap.ap.ssid_len = n;
    ap.ap.channel = 6;
    ap.ap.max_connection = 2;
    strlcpy((char *)ap.ap.password, CONFIG_ANALYZER_AP_PASS, sizeof(ap.ap.password));
    ap.ap.authmode = strlen(CONFIG_ANALYZER_AP_PASS) >= 8 ? WIFI_AUTH_WPA2_PSK : WIFI_AUTH_OPEN;
    ESP_ERROR_CHECK(esp_wifi_set_mode(WIFI_MODE_AP));
    ESP_ERROR_CHECK(esp_wifi_set_config(WIFI_IF_AP, &ap));
    ESP_ERROR_CHECK(esp_wifi_start());
    ESP_LOGI(TAG, "Eigenes WLAN \"%s\" offen, Weboberflaeche http://192.168.4.1", (char *)ap.ap.ssid);
    return ESP_OK;
}

static esp_err_t init_sta(char *sta_ssid, char *sta_pass)
{
    esp_err_t err = ESP_OK;
    s_wifi_event_group = xEventGroupCreate();

    // ESP_ERROR_CHECK(esp_netif_init());
    // ESP_ERROR_CHECK(esp_event_loop_create_default());


    esp_event_handler_instance_t instance_any_id;
    esp_event_handler_instance_t instance_got_ip;
    ESP_ERROR_CHECK(esp_event_handler_instance_register(WIFI_EVENT,
                                                        ESP_EVENT_ANY_ID,
                                                        &event_handler_sta,
                                                        NULL,
                                                        &instance_any_id));
    ESP_ERROR_CHECK(esp_event_handler_instance_register(IP_EVENT,
                                                        IP_EVENT_STA_GOT_IP,
                                                        &event_handler_sta,
                                                        NULL,
                                                        &instance_got_ip));

    wifi_config_t wifi_config = {
        .sta = {
            .threshold.authmode = WIFI_AUTH_WPA2_PSK,
            .pmf_cfg = {
                .capable = true,
                .required = false},
        },
    };
    strcpy((char *)wifi_config.sta.ssid, sta_ssid);
    strcpy((char *)wifi_config.sta.password, sta_pass);

    ESP_ERROR_CHECK(esp_wifi_set_mode(WIFI_MODE_STA));
    ESP_ERROR_CHECK(esp_wifi_set_config(WIFI_IF_STA, &wifi_config));
    ESP_ERROR_CHECK(esp_wifi_start());

    ESP_LOGI(TAG, "wifi_init_sta finished.");

    /* Waiting until either the connection is established (WIFI_CONNECTED_BIT) or connection failed for the maximum
     * number of re-tries (WIFI_FAIL_BIT). The bits are set by event_handler() (see above) */
    EventBits_t bits = xEventGroupWaitBits(s_wifi_event_group,
                                           WIFI_CONNECTED_BIT | WIFI_FAIL_BIT,
                                           pdFALSE,
                                           pdFALSE,
                                           portMAX_DELAY);

    /* xEventGroupWaitBits() returns the bits before the call returned, hence we can test which event actually
     * happened. */
    if (bits & WIFI_CONNECTED_BIT)
    {
        ESP_LOGI(TAG, "connected to ap SSID:%s", sta_ssid); // Passwort nie ausgeben
        err = ESP_OK;
    }
    else if (bits & WIFI_FAIL_BIT)
    {
        ESP_LOGI(TAG, "Failed to connect to SSID:%s", sta_ssid);
        err = ESP_FAIL;
    }
    else
    {
        ESP_LOGE(TAG, "UNEXPECTED EVENT");
        err = ESP_FAIL;
    }

    /* The event will not be processed after unregister */
    ESP_ERROR_CHECK(esp_event_handler_instance_unregister(IP_EVENT, IP_EVENT_STA_GOT_IP, instance_got_ip));
    ESP_ERROR_CHECK(esp_event_handler_instance_unregister(WIFI_EVENT, ESP_EVENT_ANY_ID, instance_any_id));
    vEventGroupDelete(s_wifi_event_group);
    return err;
}

esp_err_t logic_analyzer_wifi_connect()
{
    esp_err_t err = nvs_flash_init();
    if (err == ESP_ERR_NVS_NO_FREE_PAGES || err == ESP_ERR_NVS_NEW_VERSION_FOUND)
    {
        ESP_ERROR_CHECK(nvs_flash_erase());
        err = nvs_flash_init();
    }
    ESP_ERROR_CHECK(err);
    ESP_ERROR_CHECK(esp_netif_init());
    ESP_ERROR_CHECK(esp_event_loop_create_default());

    esp_netif_create_default_wifi_sta();
    wifi_init_config_t cfg = WIFI_INIT_CONFIG_DEFAULT();
    ESP_ERROR_CHECK(esp_wifi_init(&cfg));

    // Zuerst das über USB eingerichtete WLAN (im ESP gespeichert), sonst das beim Bauen eingetragene
    static char ssid[33], pass[65];
    size_t ls = sizeof(ssid), lp = sizeof(pass);
    nvs_handle_t h;
    bool stored = false;
    if (nvs_open("la_wifi", NVS_READONLY, &h) == ESP_OK)
    {
        stored = nvs_get_str(h, "ssid", ssid, &ls) == ESP_OK && nvs_get_str(h, "pass", pass, &lp) == ESP_OK && ssid[0];
        nvs_close(h);
    }
    if (!stored)
    {
        strlcpy(ssid, CONFIG_ANALYZER_WIFI_SSID, sizeof(ssid));
        strlcpy(pass, CONFIG_ANALYZER_WIFI_PASS, sizeof(pass));
    }
    // Heimnetz nur versuchen, wenn echte Zugangsdaten da sind (nicht die Platzhalter)
    if (ssid[0] && strcmp(ssid, "myssid") != 0 && strcmp(ssid, "mein-wlan") != 0)
    {
        if (init_sta(ssid, pass) == ESP_OK)
        {
            // Verbindung später verloren (Router neu gestartet): selbst wieder verbinden
            esp_event_handler_register(WIFI_EVENT, WIFI_EVENT_STA_DISCONNECTED, &reconnect, NULL);
            esp_wifi_set_ps(WIFI_PS_NONE); // kein Stromsparen: schnelle Antwort und volle Datenrate
            return ESP_OK;
        }
        esp_wifi_stop();
    }
    return start_softap();
}
