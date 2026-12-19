// Testsignale zum Prüfen mit Drahtbrücke auf einen Analysatoreingang (dauernd aktiv, CONFIG_LA_TESTSIGNAL):
//   UART  UART1 TX, 115200 8N1: alle 500 ms "Hello World, this is packet n" (n = 0–9, für den Text-Trigger)
//   PWM   LEDC, 1 kHz, 50 %  (la_testsig_pwm ändert die Frequenz für Prüfaufnahmen)
//   I2C   100 kHz, alle 50 ms Schreiben an Adresse 0x3C: 0x00, Zähler; per GPIO erzeugt, ACK nachgebildet
//         (der I2C-Treiber blieb ohne Empfänger nach dem ersten NACK mit ESP_ERR_INVALID_STATE stehen)
//   SPI   1 MHz, Modus 0, alle 50 ms 4 Byte A5 5A Zähler ~Zähler, CS aktiv low
// Nur im Entwicklermodus: dauerhaft im ESP gespeichert (NVS "la_dev"/"on"), Befehl "dev 0|1" (danach Neustart).
// Ohne gespeicherten Wert gilt CONFIG_LA_DEV_MODE_DEFAULT.
// Ein Pin mit -1 schaltet das Signal ab. I2C läuft im Gegentakt (ohne Pull-up am Draht klare Pegel);
// darum kein echtes I2C-Gerät an diese Pins hängen.
#include <stdio.h>
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "driver/uart.h"
#include "driver/ledc.h"
#include "driver/gpio.h"
#include "esp_log.h"
#include "nvs_flash.h"
#include "nvs.h"
#include "sdkconfig.h"
#include "la_ext.h"
#ifdef CONFIG_LA_TESTSIGNAL
#if CONFIG_LA_TEST_I2C_SDA_PIN >= 0 && CONFIG_LA_TEST_I2C_SCL_PIN >= 0
#define TS_I2C 1
#include "esp_rom_sys.h"
#endif
#if CONFIG_LA_TEST_SPI_CLK_PIN >= 0 && CONFIG_LA_TEST_SPI_MOSI_PIN >= 0
#define TS_SPI 1
#include "driver/spi_master.h"
#endif

#define TS_PWM_HZ 1000
#define TS_TIMER LEDC_TIMER_0
#define TS_CHANNEL LEDC_CHANNEL_0

static int pwm_hz = 0;
static volatile int ts_stage, ts_loops, ts_i2c_err, ts_spi_err; // Zustand für "dev" (Fehlersuche)

#ifdef TS_I2C
// I2C-Schreibzugriff per GPIO (Gegentakt), 100 kHz: Start, Adresse+W, Bytes je mit ACK (SDA low im 9. Takt), Stopp.
// Die Pausen dürfen sich durch Unterbrechungen dehnen: I2C ist getaktet, der Dekoder liest bei steigendem SCL.
#define TS_SDA CONFIG_LA_TEST_I2C_SDA_PIN
#define TS_SCL CONFIG_LA_TEST_I2C_SCL_PIN
static void ts_i2c_bit(int v)
{
    gpio_set_level(TS_SDA, v);
    esp_rom_delay_us(5);
    gpio_set_level(TS_SCL, 1);
    esp_rom_delay_us(5);
    gpio_set_level(TS_SCL, 0);
}
static void ts_i2c_write(uint8_t addr7, const uint8_t *data, int n)
{
    gpio_set_level(TS_SDA, 0); // Start: SDA fällt bei hohem SCL
    esp_rom_delay_us(5);
    gpio_set_level(TS_SCL, 0);
    for (int k = -1; k < n; k++)
    {
        uint8_t b = k < 0 ? (uint8_t)(addr7 << 1) : data[k];
        for (int i = 7; i >= 0; i--)
            ts_i2c_bit((b >> i) & 1);
        ts_i2c_bit(0); // ACK
    }
    gpio_set_level(TS_SDA, 0); // Stopp: SDA steigt bei hohem SCL
    esp_rom_delay_us(5);
    gpio_set_level(TS_SCL, 1);
    esp_rom_delay_us(5);
    gpio_set_level(TS_SDA, 1);
}
#endif

void la_testsig_status(int *v)
{
    v[0] = ts_stage;
    v[1] = ts_loops;
    v[2] = ts_i2c_err;
    v[3] = ts_spi_err;
}

int la_testsig_pwm(int hz)
{
    return la_testsig_pwm_pin(CONFIG_LA_TEST_CLOCK_PIN, hz);
}

void la_testsig_pwm_off(int pin)
{
    ledc_stop(LEDC_LOW_SPEED_MODE, TS_CHANNEL, 0);
    if (pin >= 0)
    {
        gpio_reset_pin(pin); // wieder Eingang, ohne Pull-up
        gpio_pullup_dis(pin);
    }
}

int la_testsig_pwm_pin(int pin, int hz)
{
    if (pin < 0)
        return 0;
    if (hz <= 0)
        hz = TS_PWM_HZ;
    ledc_timer_config_t t = {.speed_mode = LEDC_LOW_SPEED_MODE, .timer_num = TS_TIMER, .freq_hz = hz, .clk_cfg = LEDC_USE_APB_CLK};
    t.duty_resolution = ledc_find_suitable_duty_resolution(APB_CLK_FREQ, hz);
    if (t.duty_resolution < 1)
        t.duty_resolution = 1;
    if (t.duty_resolution > LEDC_TIMER_14_BIT)
        t.duty_resolution = LEDC_TIMER_14_BIT;
    if (ledc_timer_config(&t) != ESP_OK)
        return 0;
    ledc_channel_config_t c = {.gpio_num = pin, .speed_mode = LEDC_LOW_SPEED_MODE, .channel = TS_CHANNEL,
                               .timer_sel = TS_TIMER, .duty = 1u << (t.duty_resolution - 1), .hpoint = 0};
    if (ledc_channel_config(&c) != ESP_OK)
        return 0;
    pwm_hz = (int)ledc_get_freq(LEDC_LOW_SPEED_MODE, TS_TIMER);
    return pwm_hz;
}

static void testsig_task(void *arg)
{
#if CONFIG_LA_TEST_UART_TX_PIN >= 0
    uart_config_t cfg = {.baud_rate = 115200, .data_bits = UART_DATA_8_BITS, .parity = UART_PARITY_DISABLE,
                         .stop_bits = UART_STOP_BITS_1, .flow_ctrl = UART_HW_FLOWCTRL_DISABLE, .source_clk = UART_SCLK_DEFAULT};
    uart_driver_install(UART_NUM_1, 256, 256, 0, NULL, 0);
    uart_param_config(UART_NUM_1, &cfg);
    uart_set_pin(UART_NUM_1, CONFIG_LA_TEST_UART_TX_PIN, UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE);
#endif
    ts_stage = 1;
#ifdef TS_I2C
    gpio_config_t io = {.pin_bit_mask = (1ULL << TS_SDA) | (1ULL << TS_SCL), .mode = GPIO_MODE_OUTPUT};
    ts_i2c_err = gpio_config(&io) == ESP_OK ? 0 : -1; // Gegentakt: steile Flanken auch gegen 100 kΩ am Eingang
    gpio_set_level(TS_SDA, 1); // Ruhe: beide High
    gpio_set_level(TS_SCL, 1);
#endif
    ts_stage = 2;
#ifdef TS_SPI
    spi_device_handle_t spi = NULL;
    spi_bus_config_t sb = {.mosi_io_num = CONFIG_LA_TEST_SPI_MOSI_PIN, .miso_io_num = -1, .sclk_io_num = CONFIG_LA_TEST_SPI_CLK_PIN,
                           .quadwp_io_num = -1, .quadhd_io_num = -1, .max_transfer_sz = 16};
    spi_device_interface_config_t sd = {.clock_speed_hz = 1000000, .mode = 0, .spics_io_num = CONFIG_LA_TEST_SPI_CS_PIN, .queue_size = 1};
    // ohne DMA: die Erfassung sucht sich einen freien GDMA-Kanal selbst
    if (spi_bus_initialize(SPI2_HOST, &sb, SPI_DMA_DISABLED) != ESP_OK || spi_bus_add_device(SPI2_HOST, &sd, &spi) != ESP_OK)
        spi = NULL;
    ts_spi_err = spi ? 0 : -1;
#endif
    ts_stage = 3;
    uint8_t cnt = 0;
    TickType_t next = xTaskGetTickCount(); // fester 50-ms-Takt, unabhängig von der Dauer der Übertragungen
    for (int tick = 0;; tick++)
    {
#ifdef TS_I2C
        if (ts_i2c_err == 0)
        {
            uint8_t b[2] = {0x00, cnt};
            ts_stage = 4;
            ts_i2c_write(0x3C, b, sizeof(b));
        }
#endif
#ifdef TS_SPI
        if (spi)
        {
            spi_transaction_t t = {.length = 32, .flags = SPI_TRANS_USE_TXDATA, .tx_data = {0xA5, 0x5A, cnt, (uint8_t)~cnt}};
            ts_stage = 5;
            esp_err_t e = spi_device_polling_transmit(spi, &t);
            if (e != ESP_OK)
                ts_spi_err = e;
        }
#endif
#if CONFIG_LA_TEST_UART_TX_PIN >= 0
        if (tick % 10 == 0)
        {
            // Der Zähler ändert sich jedes Mal: damit lässt sich der Trigger auf eine Zeichenfolge prüfen
            char text[48];
            int n = snprintf(text, sizeof(text), "Hello World, this is packet %d\r\n", (tick / 10) % 10);
            uart_write_bytes(UART_NUM_1, text, n);
        }
#endif
        cnt++;
        ts_stage = 6;
        ts_loops++;
        xTaskDelayUntil(&next, pdMS_TO_TICKS(50));
    }
}

int la_dev_mode(void)
{
    uint8_t on = CONFIG_LA_DEV_MODE_DEFAULT ? 1 : 0;
    nvs_handle_t h;
    nvs_flash_init();
    if (nvs_open("la_dev", NVS_READONLY, &h) == ESP_OK)
    {
        nvs_get_u8(h, "on", &on);
        nvs_close(h);
    }
    return on;
}

int la_dev_mode_set(int on)
{
    nvs_handle_t h;
    esp_err_t err = nvs_open("la_dev", NVS_READWRITE, &h);
    if (err == ESP_OK)
    {
        err = nvs_set_u8(h, "on", on ? 1 : 0);
        if (err == ESP_OK)
            err = nvs_commit(h);
        nvs_close(h);
    }
    return err == ESP_OK;
}

void la_testsig_start(void)
{
    if (!la_dev_mode())
    {
        // Ein Software-Neustart setzt die LEDC nicht zurück: eine PWM von vorher ausdrücklich abschalten
        la_testsig_pwm_off(CONFIG_LA_TEST_CLOCK_PIN);
        return;
    }
    la_testsig_pwm(0);
    xTaskCreatePinnedToCore(testsig_task, "la_testsig", 3072, NULL, 2, NULL, 0); // Kern 0: Kern 1 gehört der Erfassung
}
#else
int la_testsig_pwm_pin(int pin, int hz)
{
    (void)pin;
    (void)hz;
    return 0;
}
void la_testsig_pwm_off(int pin) { (void)pin; }
int la_testsig_pwm(int hz)
{
    (void)hz;
    return 0;
}
void la_testsig_start(void) {}
int la_dev_mode(void) { return 0; }
void la_testsig_status(int *v) { v[0] = v[1] = v[2] = v[3] = 0; }
int la_dev_mode_set(int on)
{
    (void)on;
    return 0;
}
#endif
