// Erweiterte Befehle der PC-Software (über USB) und Suche im WLAN.
//
// USB: Byte 0xE0, dann eine Textzeile bis \n. Antwort: eine Zeile "LA:{json}\n".
//   info              Name, Seriennummer, Version, WLAN-Zustand
//   scan              WLAN-Netze in Reichweite
//   wifi {"ssid":"..","pass":".."}   WLAN im ESP speichern, danach Neustart und Verbinden
//   forget            gespeichertes WLAN löschen, danach Neustart
//   membench          Messversuch: GDMA-Kopie SRAM → PSRAM mit und ohne laufende Erfassung
//   deep? / deep ...  Tief-Modus: Zustand bzw. Prüfaufnahme mit Prüfsignal (la_deeptest.c)
//   dev [0|1]         Entwicklermodus (Testsignale) abfragen bzw. dauerhaft setzen, danach Neustart
//   usb               PC arbeitet über USB: WLAN aus (spart Strom, stört nicht). Gilt bis zum nächsten Start.
// WLAN: UDP-Rundruf "LA-DISCOVER" an Port 48890, der ESP antwortet mit derselben Info wie "info".
#include <string.h>
#include <stdlib.h>
#include <stdio.h>
#include <stdbool.h>
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "esp_app_desc.h"
#include "esp_mac.h"
#include "esp_wifi.h"
#include "esp_netif.h"
#include "esp_system.h"
#include "esp_log.h"
#include "nvs_flash.h"
#include "nvs.h"
#include "cJSON.h"
#include "driver/gpio.h"
#include "esp_rom_sys.h"
#include "lwip/sockets.h"
#include "logic_analyzer_hal.h"
#include "la_ext.h"

#define DISCOVER_PORT 48890
static const char *TAG = "la_ext";
static int la_dev_mode_now = -1; // Zustand beim Start (Testsignale laufen oder nicht)
#ifdef CONFIG_ANALYZER_USE_WS
extern bool la_wifi_radio_off; // logic_analyzer_wifi_connect.c
#else
bool la_wifi_radio_off = true; // Firmware ohne WLAN (z. B. esp32-4mb): Funk immer aus
#endif
#ifndef CONFIG_ANALYZER_AP_SSID
#define CONFIG_ANALYZER_AP_SSID "ESP32-LA"
#endif

// Name wie das eigene WLAN (ESP32-LA-xxxx), Seriennummer = MAC-Adresse des Chips
static void ids(char *name, size_t nl, char *serial, size_t sl)
{
    uint8_t ap[6], base[6];
    esp_read_mac(ap, ESP_MAC_WIFI_SOFTAP);
    esp_efuse_mac_get_default(base);
    snprintf(name, nl, "%s-%02X%02X", CONFIG_ANALYZER_AP_SSID, ap[4], ap[5]);
    snprintf(serial, sl, "%02X%02X%02X%02X%02X%02X", base[0], base[1], base[2], base[3], base[4], base[5]);
}

static void add_wifi(cJSON *o)
{
    const char *state = "off";
    char ip[16] = "", ssid[33] = "";
    wifi_mode_t mode;
    if (!la_wifi_radio_off && esp_wifi_get_mode(&mode) == ESP_OK) {
        esp_netif_ip_info_t info = {0};
        if (mode == WIFI_MODE_AP) {
            state = "own";
            wifi_config_t c;
            if (esp_wifi_get_config(WIFI_IF_AP, &c) == ESP_OK) strlcpy(ssid, (char *)c.ap.ssid, sizeof(ssid));
            esp_netif_get_ip_info(esp_netif_get_handle_from_ifkey("WIFI_AP_DEF"), &info);
        } else {
            wifi_ap_record_t ap;
            if (esp_wifi_sta_get_ap_info(&ap) == ESP_OK) {
                state = "home";
                strlcpy(ssid, (char *)ap.ssid, sizeof(ssid));
                esp_netif_get_ip_info(esp_netif_get_handle_from_ifkey("WIFI_STA_DEF"), &info);
            } else state = "connecting";
        }
        if (info.ip.addr) esp_ip4addr_ntoa(&info.ip, ip, sizeof(ip));
    }
    cJSON_AddStringToObject(o, "wifi", state);
    cJSON_AddStringToObject(o, "ssid", ssid);
    cJSON_AddStringToObject(o, "ip", ip);
}

static cJSON *info_json(void)
{
    char name[24], serial[16];
    ids(name, sizeof(name), serial, sizeof(serial));
    cJSON *o = cJSON_CreateObject();
    cJSON_AddStringToObject(o, "device", "ESP32 Logic Analyzer");
    cJSON_AddStringToObject(o, "name", name);
    cJSON_AddStringToObject(o, "serial", serial);
    cJSON_AddStringToObject(o, "version", esp_app_get_description()->version);
    add_wifi(o);
    cJSON_AddNumberToObject(o, "dev", la_dev_mode());
    return o;
}

static int out(cJSON *o, char *reply, int max)
{
    bool ok = cJSON_PrintPreallocated(o, reply, max, false);
    cJSON_Delete(o);
    return ok ? (int)strlen(reply) : 0;
}

static void restart_later(void *arg)
{
    vTaskDelay(pdMS_TO_TICKS(400)); // Antwort erst noch hinausschicken
    esp_restart();
}

static int scan(char *reply, int max)
{
    wifi_mode_t mode;
    cJSON *o = cJSON_CreateObject(), *list = cJSON_AddArrayToObject(o, "nets");
    if (esp_wifi_get_mode(&mode) != ESP_OK) {
        cJSON_AddStringToObject(o, "error", "wifi not started");
        return out(o, reply, max);
    }
    bool off = la_wifi_radio_off; // USB-Betrieb: Funk nur für die Suche kurz einschalten
    if (off) { esp_wifi_set_mode(WIFI_MODE_STA); esp_wifi_start(); }
    else if (mode == WIFI_MODE_AP) esp_wifi_set_mode(WIFI_MODE_APSTA); // eigenes WLAN bleibt offen
    wifi_scan_config_t sc = {0};
    if (esp_wifi_scan_start(&sc, true) == ESP_OK) {
        uint16_t n = 20;
        wifi_ap_record_t recs[20];
        esp_wifi_scan_get_ap_records(&n, recs);
        for (int i = 0; i < n; i++) {
            if (!recs[i].ssid[0]) continue;
            bool dup = false; // jedes Netz nur einmal (stärkster Sender zuerst)
            for (int k = 0; k < i; k++) dup |= strcmp((char *)recs[k].ssid, (char *)recs[i].ssid) == 0;
            if (dup) continue;
            cJSON *e = cJSON_CreateObject();
            cJSON_AddStringToObject(e, "ssid", (char *)recs[i].ssid);
            cJSON_AddNumberToObject(e, "rssi", recs[i].rssi);
            cJSON_AddBoolToObject(e, "lock", recs[i].authmode != WIFI_AUTH_OPEN);
            cJSON_AddItemToArray(list, e);
        }
    }
    if (off) esp_wifi_stop();
    else if (mode == WIFI_MODE_AP) esp_wifi_set_mode(WIFI_MODE_AP);
    return out(o, reply, max);
}

int la_ext_command(const char *line, char *reply, int max)
{
    nvs_flash_init(); // schon erledigt, falls das WLAN lief; sonst hier
    if (la_dev_mode_now < 0) la_dev_mode_now = la_dev_mode();
    if (strcmp(line, "info") == 0) return out(info_json(), reply, max);
    if (strcmp(line, "scan") == 0) return scan(reply, max);
    if (strncmp(line, "membench", 8) == 0) return la_membench(line[8] == ' ' ? atoi(line + 9) : 32, reply, max); // Messversuch PSRAM-Ring
    if (strncmp(line, "deep", 4) == 0) return la_deeptest(line[4] == ' ' ? line + 5 : line + 4, reply, max); // Tief-Modus prüfen
    if (strncmp(line, "dev", 3) == 0 && (line[3] == 0 || line[3] == ' ')) {
        cJSON *o = cJSON_CreateObject();
        if (line[3] == ' ') {
            int on = atoi(line + 4) != 0;
            bool ok = on == la_dev_mode() || la_dev_mode_set(on);
            cJSON_AddBoolToObject(o, "ok", ok);
            if (ok && on != la_dev_mode_now) xTaskCreate(restart_later, "restart", 2048, NULL, 5, NULL); // Testsignale an/aus beim Start
        }
        cJSON_AddNumberToObject(o, "dev", la_dev_mode());
        int st[4];
        la_testsig_status(st);
        cJSON_AddNumberToObject(o, "stage", st[0]);
        cJSON_AddNumberToObject(o, "loops", st[1]);
        cJSON_AddNumberToObject(o, "i2c_err", st[2]);
        cJSON_AddNumberToObject(o, "spi_err", st[3]);
        return out(o, reply, max);
    }
    if (strncmp(line, "probe ", 6) == 0) { // Fehlersuche: Pegelwechsel an einem GPIO zählen (liest nur)
        int pin = atoi(line + 6), toggles = 0, high = 0;
        cJSON *o = cJSON_CreateObject();
        if (pin >= 0 && pin <= 48) {
            gpio_input_enable(pin);
            int prev = gpio_get_level(pin);
            for (int i = 0; i < 20000; i++) {
                int v = gpio_get_level(pin);
                high += v;
                if (v != prev) toggles++;
                prev = v;
                esp_rom_delay_us(5);
            }
        }
        cJSON_AddNumberToObject(o, "pin", pin);
        cJSON_AddNumberToObject(o, "toggles", toggles);
        cJSON_AddNumberToObject(o, "high", high);
        return out(o, reply, max);
    }
    if (strcmp(line, "usb") == 0) {
        if (!la_wifi_radio_off) { la_wifi_radio_off = true; esp_wifi_stop(); ESP_LOGI(TAG, "USB-Betrieb: WLAN aus"); }
        return out(info_json(), reply, max);
    }
    bool forget = strcmp(line, "forget") == 0;
    if (forget || strncmp(line, "wifi ", 5) == 0) {
        cJSON *o = cJSON_CreateObject();
        nvs_handle_t h;
        esp_err_t err = nvs_open("la_wifi", NVS_READWRITE, &h);
        if (err == ESP_OK) {
            if (forget) nvs_erase_all(h);
            else {
                cJSON *in = cJSON_Parse(line + 5);
                const cJSON *s = cJSON_GetObjectItem(in, "ssid"), *p = cJSON_GetObjectItem(in, "pass");
                if (cJSON_IsString(s) && cJSON_IsString(p) && strlen(s->valuestring) > 0 && strlen(s->valuestring) <= 32 && strlen(p->valuestring) <= 64) {
                    err = nvs_set_str(h, "ssid", s->valuestring);
                    if (err == ESP_OK) err = nvs_set_str(h, "pass", p->valuestring);
                } else err = ESP_ERR_INVALID_ARG;
                cJSON_Delete(in);
            }
            if (err == ESP_OK) err = nvs_commit(h);
            nvs_close(h);
        }
        cJSON_AddBoolToObject(o, "ok", err == ESP_OK);
        if (err == ESP_OK) xTaskCreate(restart_later, "restart", 2048, NULL, 5, NULL); // neu starten und verbinden
        else cJSON_AddStringToObject(o, "error", esp_err_to_name(err));
        return out(o, reply, max);
    }
    cJSON *o = cJSON_CreateObject();
    cJSON_AddStringToObject(o, "error", "unknown command");
    return out(o, reply, max);
}

// Antwortet im WLAN auf den Rundruf der PC-Software
static void discover_task(void *arg)
{
    int s = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    struct sockaddr_in a = {.sin_family = AF_INET, .sin_port = htons(DISCOVER_PORT), .sin_addr.s_addr = htonl(INADDR_ANY)};
    if (s < 0 || bind(s, (struct sockaddr *)&a, sizeof(a)) < 0) {
        ESP_LOGW(TAG, "Suche im WLAN nicht verfuegbar");
        if (s >= 0) close(s);
        vTaskDelete(NULL);
    }
    char buf[32], reply[400];
    while (1) {
        struct sockaddr_in from;
        socklen_t fl = sizeof(from);
        int n = recvfrom(s, buf, sizeof(buf) - 1, 0, (struct sockaddr *)&from, &fl);
        if (n <= 0) continue;
        buf[n] = 0;
        if (strncmp(buf, "LA-DISCOVER", 11) != 0) continue;
        int len = out(info_json(), reply, sizeof(reply));
        if (len > 0) sendto(s, reply, len, 0, (struct sockaddr *)&from, fl);
    }
}

void la_ext_start_discovery(void)
{
    xTaskCreate(discover_task, "la_discover", 4096, NULL, 3, NULL);
}
