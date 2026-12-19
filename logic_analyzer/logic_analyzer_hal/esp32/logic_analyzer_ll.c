/* logic analyzer ll example

   This example code is in the Public Domain (or CC0 licensed, at your option.)

   Unless required by applicable law or agreed to in writing, this
   software is distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR
   CONDITIONS OF ANY KIND, either express or implied.
*/

#include "logic_analyzer_ll.h"
#include <string.h>
#include "driver/uart.h"
#include "hal/uart_ll.h"
#include "soc/uart_periph.h"
#include "esp_timer.h"
#include "hal/gpio_ll.h"

#define LA_TEXT_UART UART_NUM_2 // UART0 spricht mit dem PC, UART1 sendet das Testsignal
#define LA_RING_TEXT_MAX 32

// if define external logic analyzer - define pin as gpio input
// else - self diagnostic analyzer - define pin as defined on firmware + input to i2s

#ifdef CONFIG_ANALYZER_SEPARATE_MODE
#define SEPARATE_MODE_LOGIC_ANALIZER
#else
#undef SEPARATE_MODE_LOGIC_ANALIZER
#endif

#define gpio_matrix_in(a, b, c) esp_rom_gpio_connect_in_signal(a, b, c)

#define I2S_ISR_ENABLE(i)   \
    {                       \
        I2SX.int_clr.i = 1; \
        I2SX.int_ena.i = 1; \
    }
#define I2S_ISR_DISABLE(i)  \
    {                       \
        I2SX.int_ena.i = 0; \
        I2SX.int_clr.i = 1; \
    }

typedef struct div_68
{
    uint16_t div_8;
    uint16_t div_6;
} div_68_t;

static intr_handle_t isr_handle;
//  trigger isr handle -> triggered start
void IRAM_ATTR la_ll_trigger_isr(void *pin)
{
    gpio_matrix_in(0x38, I2SXI_V_SYNC_IDX, false);
    gpio_intr_disable((int)pin);
}
// dma eof isr -> end transfer
static void IRAM_ATTR la_ll_dma_isr(void *handle)
{
    BaseType_t HPTaskAwoken = pdFALSE;
    typeof(I2SX.int_st) status = I2SX.int_st;
    if (status.val == 0)
    {
        return;
    }
    I2SX.int_clr.val = status.val;
    if (status.in_suc_eof)
    {
        vTaskNotifyGiveFromISR((TaskHandle_t)handle, &HPTaskAwoken);
    }
    if (HPTaskAwoken == pdTRUE)
    {
        portYIELD_FROM_ISR();
    }
}
// reset i2s & dma on config
static void logic_analyzer_ll_reset()
{
    I2SX.conf.rx_reset = 1;
    I2SX.conf.rx_reset = 0;
    I2SX.conf.rx_fifo_reset = 1;
    I2SX.conf.rx_fifo_reset = 0;
    I2SX.lc_conf.in_rst = 1;
    I2SX.lc_conf.in_rst = 0;
    I2SX.lc_conf.ahbm_fifo_rst = 1;
    I2SX.lc_conf.ahbm_fifo_rst = 0;
    I2SX.lc_conf.ahbm_rst = 1;
    I2SX.lc_conf.ahbm_rst = 0;
}
// set i2s mode lcd/cam mode, master receive, parallel 16 bit
static void logic_analyzer_ll_set_mode()
{
    I2SX.conf.val = 0;
    I2SX.conf2.lcd_en = 1;
    I2SX.conf2.camera_en = 1;

    I2SX.fifo_conf.dscr_en = 1;
    I2SX.fifo_conf.rx_fifo_mod = 1;
    I2SX.fifo_conf.rx_fifo_mod_force_en = 1;

    I2SX.conf_chan.rx_chan_mod = 1;
    I2SX.sample_rate_conf.rx_bits_mod = 0;
    I2SX.timing.val = 0;
}
//
// esp32 RefMan - 12.5
// In the LCD mode, the frequency of WS is half of fBCK
// LA_HW_CLK_SAMPLE_RATE = pll160/2 = 80 000 000 hz
// convert sample rate to i2s register dividers
//
static div_68_t logic_analyzer_ll_convert_sample_rate(int sample_rate)
{
    div_68_t ret = {
        .div_6 = 1, // div_6 > =2
        .div_8 = 1};

    int delta_div_6 = 0;
    int delta = 0;
    int mindelta = 32767;
    int cnt = LA_HW_CLK_SAMPLE_RATE / sample_rate;
    // extra div div_8+(div_8a/div_8b)
    // int div_8a = 1;
    // int div_8b = 0;
    if (cnt <= 2) // 40 mhz  !! hack !!! in RefMan div6 >=2  ((
    {
        ret.div_6 = 1;
        ret.div_8 = 2;
        return ret;
    }
    if (cnt > 255 * 63)
    {
        ret.div_6 = 63;
        ret.div_8 = 255;
        return ret;
    }
    while (ret.div_6++ < 63)
    {
        ret.div_8 = cnt / ret.div_6;
        if (ret.div_8 > 255 || ret.div_8 == 1)
            continue; // ==1 if div_8>=2 - 20 mHz
        delta = cnt - ret.div_6 * ret.div_8;
        if (delta == 0)
        {
            break;
        }
        if (mindelta > delta)
        {
            mindelta = delta;
            delta_div_6 = ret.div_6;
        }
    }
    if (delta)
    {
        ret.div_6 = delta_div_6;
        ret.div_8 = cnt / ret.div_6;
        //
        // extra div div_8+(div_8a/div_8b)
        //    div_8b = delta;
        //    div_8a = ret.div_6;
        //
    }
    return ret;
}
// set i2s dividers
static void logic_analyzer_ll_set_clock(int sample_rate)
{
    div_68_t ldiv = logic_analyzer_ll_convert_sample_rate(sample_rate);
    // Configure clock divider
    I2SX.clkm_conf.clkm_div_a = 0;
    I2SX.clkm_conf.clkm_div_b = 0;
    I2SX.clkm_conf.clkm_div_num = ldiv.div_8;          // clk div_8
    I2SX.sample_rate_conf.rx_bck_div_num = ldiv.div_6; // bclk div_6
}
// set i2s pins as input, vsync, hsync, henable as const to stop transfer mode
static void logic_analyzer_ll_set_pin(int *data_pins, int channels)
{

    // vTaskDelay(5);
#ifndef SEPARATE_MODE_LOGIC_ANALIZER

    for (int i = 0; i < channels; i++)
    {
        if (data_pins[i] < 0) // pin disable - already 0
        {
            gpio_matrix_in(0x30, I2SXI_DATA_IN0_IDX + i, false);
        }
        else
        {
            PIN_INPUT_ENABLE(GPIO_PIN_MUX_REG[data_pins[i]]);
            // offener Eingang: interner Pull-down (~45 kΩ), sonst fängt er Brummen auf und zeigt Scheinflanken
            if (GPIO_IS_VALID_OUTPUT_GPIO(data_pins[i])) // Pins ohne Ausgang (ESP32: 34–39) haben keinen Pull-Widerstand
                gpio_set_pull_mode(data_pins[i], GPIO_PULLDOWN_ONLY);
            gpio_matrix_in(data_pins[i], I2SXI_DATA_IN0_IDX + i, false); // connect pin to signal
        }
    }
#else
    // external not tested ??
    for (int i = 0; i < channels; i++)
    {
        if (data_pins[i] < 0) // pin disable - already 0
        {
            gpio_matrix_in(0x30, I2SXI_DATA_IN0_IDX + i, false);
        }
        else
        {
            gpio_reset_pin(data_pins[i]);
            gpio_set_pull_mode(data_pins[i], GPIO_FLOATING);
            gpio_set_direction(data_pins[i], GPIO_MODE_INPUT);
            gpio_matrix_in(data_pins[i], I2SXI_DATA_IN0_IDX + i, false); // connect pin to signal
        }
    }

#endif

    // v-sync - stop transfer - set to 0 - set to 1 on start function
    gpio_matrix_in(0x30, I2SXI_V_SYNC_IDX, false);
    // cam mode signals must be set to hight
    gpio_matrix_in(0x38, I2SXI_H_SYNC_IDX, false);
    gpio_matrix_in(0x38, I2SXI_H_ENABLE_IDX, false);
}
// start i2s module, set sample rate, sample count, set dma, prestart -> transfer started from vsync
void logic_analyzer_ll_config(int *data_pins, int sample_rate, int channels, la_frame_t *frame)
{
    // Enable and configure I2S peripheral
    periph_module_enable(PERIPH_I2SX_MODULE);

    I2SX.conf.rx_start = 0;
    logic_analyzer_ll_reset();
    logic_analyzer_ll_set_mode();
    logic_analyzer_ll_set_clock(sample_rate);
    logic_analyzer_ll_set_pin(data_pins, channels);
    // set dma descriptor
    I2SX.rx_eof_num = frame->fb.len / sizeof(uint32_t); // count in 32 bit word
    I2SX.in_link.addr = ((uint32_t) & (frame->dma[0]));
    // pre start
    I2SX.conf.rx_start = 0;
    I2S_ISR_ENABLE(in_suc_eof);
    I2SX.in_link.start = 1;
}
// no triggered start
void logic_analyzer_ll_start()
{
    I2SX.conf.rx_start = 1;                        // enable  transfer
    gpio_matrix_in(0x38, I2SXI_V_SYNC_IDX, false); // start transfer
}
// set triggers -> wait trigger event to start
void logic_analyzer_ll_triggered_start(int pin_trigger, int trigger_edge)
{
    I2SX.conf.rx_start = 1; // enable transfer
#ifdef CONFIG_ANALYZER_USE_HI_LEVEL_INTERRUPT
    ll_hi_level_triggered_isr_start(pin_trigger, trigger_edge);
#else
    gpio_install_isr_service(0); // default
    gpio_set_intr_type(pin_trigger, trigger_edge);
    gpio_isr_handler_add(pin_trigger, la_ll_trigger_isr, (void *)pin_trigger);
    gpio_intr_disable(pin_trigger);
    gpio_intr_enable(pin_trigger); // start transfer on irq
#endif
}
// stop i2s,isr,dma
void logic_analyzer_ll_stop()
{
    I2SX.conf.rx_start = 0;
    I2S_ISR_DISABLE(in_suc_eof);
    I2SX.in_link.stop = 1;
}
// sample rate may be different then cfg -> get real sample rate
int logic_analyzer_ll_get_sample_rate(int sample_rate)
{
    div_68_t ldiv = logic_analyzer_ll_convert_sample_rate(sample_rate);
    return LA_HW_CLK_SAMPLE_RATE / (ldiv.div_6 * ldiv.div_8);
}
esp_err_t logic_analyzer_ll_init_dma_eof_isr(TaskHandle_t task)
{
    return esp_intr_alloc(ETS_I2SX_INTR_SOURCE, ESP_INTR_FLAG_LOWMED | ESP_INTR_FLAG_IRAM, la_ll_dma_isr, (void *)task, &isr_handle);
}
void logic_analyzer_ll_deinit_dma_eof_isr()
{
    esp_intr_free(isr_handle);
}

// ---------------------------------------------------------------------------------------------
// Vorlauf (Pre-Trigger): die DMA schreibt im Kreis. Jeder fertige Deskriptor löst in_done aus und
// wird gezählt. Ab arm_at ist der Trigger scharf (GPIO-Interrupt). Der Trigger merkt sich den
// Zählerstand; danach laufen noch post_desc + 1 Deskriptoren, dann hält die Aufnahme an.
// Wo genau die Flanke liegt, sucht die HAL hinterher in den Daten (die Interrupt-Laufzeit spielt
// deshalb keine Rolle).
// ---------------------------------------------------------------------------------------------
typedef struct
{
    volatile uint32_t eof_cnt;  // fertig beschriebene Deskriptoren seit Start
    volatile uint32_t arm_cnt;  // Zählerstand beim Scharfschalten
    volatile uint32_t trig_cnt; // Zählerstand beim Trigger
    volatile uint32_t stop_at;  // bei diesem Zählerstand anhalten
    volatile int armed;
    volatile int triggered;
    volatile int stopped;
    uint32_t arm_at;
    uint32_t post_desc;
    int pin;
    TaskHandle_t task;
    // Text-Trigger: UART2 liest die Triggerleitung mit, jedes Zeichen löst einen Interrupt aus
    int text_len;                 // 0 = Trigger auf Flanke
    uint8_t text[LA_RING_TEXT_MAX];
    uint8_t last[LA_RING_TEXT_MAX]; // die letzten text_len Zeichen, im Kreis
    int last_pos;
    int last_cnt;
    volatile int64_t eof_us;      // Zeitpunkt des letzten fertigen Deskriptors
    volatile uint32_t trig_us;    // Trigger so viele µs nach diesem Zeitpunkt
    uint32_t holdoff_us;          // Hold-off: Sperrzeit nach der ersten Flanke (0 = aus)
    volatile int hold_phase;      // 1 = auf die erste Flanke warten, 2 = Sperrzeit läuft, 0 = scharf
    uint32_t hold_end_cnt;        // Zählerstand am Ende der Sperrzeit
} la_ring_state_t;

static la_ring_state_t ring;
static esp_timer_handle_t hold_timer; // Hold-off: Ende der Sperrzeit
static intr_handle_t text_isr_handle;
static portMUX_TYPE ring_mux = portMUX_INITIALIZER_UNLOCKED;

static void IRAM_ATTR la_ll_text_isr(void *arg)
{
    uart_dev_t *hw = UART_LL_GET_HW(LA_TEXT_UART);
    uart_ll_clr_intsts_mask(hw, uart_ll_get_intsts_mask(hw));
    while (uart_ll_get_rxfifo_len(hw) > 0)
    {
        uint8_t b;
        uart_ll_read_rxfifo(hw, &b, 1);
        ring.last[ring.last_pos] = b;
        ring.last_pos = (ring.last_pos + 1) % ring.text_len;
        if (ring.last_cnt < ring.text_len)
            ring.last_cnt++;
        if (!ring.armed || ring.triggered || ring.last_cnt < ring.text_len)
            continue;
        int i = 0;
        while (i < ring.text_len && ring.last[(ring.last_pos + i) % ring.text_len] == ring.text[i])
            i++;
        if (i < ring.text_len)
            continue;
        portENTER_CRITICAL_ISR(&ring_mux);
        ring.trig_cnt = ring.eof_cnt;
        ring.trig_us = (uint32_t)(esp_timer_get_time() - ring.eof_us);
        ring.stop_at = ring.trig_cnt + 1 + ring.post_desc;
        ring.triggered = 1;
        portEXIT_CRITICAL_ISR(&ring_mux);
    }
}

static void IRAM_ATTR la_ll_ring_trigger_isr(void *arg)
{
    if (!ring.armed || ring.triggered)
        return;
    if (ring.hold_phase)
    {
        // Hold-off: die erste Flanke startet die Sperrzeit; bis zu ihrem Ende schweigt der Interrupt
        if (ring.hold_phase == 1)
        {
            ring.hold_phase = 2;
            gpio_intr_disable(ring.pin);
            esp_timer_start_once(hold_timer, ring.holdoff_us);
        }
        return;
    }
    ring.trig_cnt = ring.eof_cnt;
    ring.stop_at = ring.trig_cnt + 1 + ring.post_desc;
    ring.triggered = 1;
    gpio_intr_disable(ring.pin);
}

static void IRAM_ATTR la_ll_ring_isr(void *arg)
{
    BaseType_t HPTaskAwoken = pdFALSE;
    typeof(I2SX.int_st) status = I2SX.int_st;
    if (status.val == 0)
        return;
    I2SX.int_clr.val = status.val;
    if (status.in_done && !ring.stopped)
    {
        portENTER_CRITICAL_ISR(&ring_mux);
        uint32_t cnt = ++ring.eof_cnt;
        ring.eof_us = esp_timer_get_time();
        portEXIT_CRITICAL_ISR(&ring_mux);
        if (ring.triggered && cnt >= ring.stop_at)
        {
            I2SX.conf.rx_start = 0;
            gpio_matrix_in(0x30, I2SXI_V_SYNC_IDX, false); // vsync low -> keine weiteren Samples
            ring.stopped = 1;
            vTaskNotifyGiveFromISR(ring.task, &HPTaskAwoken);
        }
        else if (!ring.armed && cnt >= ring.arm_at)
        {
            ring.arm_cnt = cnt;
            ring.armed = 1;
            if (ring.text_len == 0)
                gpio_intr_enable(ring.pin);
        }
    }
    if (HPTaskAwoken == pdTRUE)
        portYIELD_FROM_ISR();
}

void logic_analyzer_ll_config_ring(int *data_pins, int sample_rate, int channels, la_frame_t *frame, int desc_bytes)
{
    periph_module_enable(PERIPH_I2SX_MODULE);
    I2SX.conf.rx_start = 0;
    logic_analyzer_ll_reset();
    logic_analyzer_ll_set_mode();
    logic_analyzer_ll_set_clock(sample_rate);
    logic_analyzer_ll_set_pin(data_pins, channels);
    I2SX.lc_conf.check_owner = 0;               // Deskriptoren im Kreis wiederverwenden
    I2SX.rx_eof_num = desc_bytes / sizeof(uint32_t);
    I2SX.in_link.addr = ((uint32_t) & (frame->dma[0]));
    I2SX.conf.rx_start = 0;
    I2S_ISR_ENABLE(in_done);
    I2SX.in_link.start = 1;
}

// Text-Trigger: UART2 zusätzlich an die Triggerleitung hängen. Der Pin selbst bleibt unverändert.
static esp_err_t la_ll_text_start(int pin, int baud)
{
    uart_config_t cfg = {.baud_rate = baud, .data_bits = UART_DATA_8_BITS, .parity = UART_PARITY_DISABLE,
                         .stop_bits = UART_STOP_BITS_1, .flow_ctrl = UART_HW_FLOWCTRL_DISABLE, .source_clk = UART_SCLK_DEFAULT};
    esp_err_t err = uart_param_config(LA_TEXT_UART, &cfg);
    if (err != ESP_OK)
        return err;
    uart_dev_t *hw = UART_LL_GET_HW(LA_TEXT_UART);
    uart_ll_disable_intr_mask(hw, UART_LL_INTR_MASK);
    gpio_matrix_in(pin, U2RXD_IN_IDX, false);
    uart_ll_rxfifo_rst(hw);
    uart_ll_set_rxfifo_full_thr(hw, 1); // Interrupt nach jedem Zeichen
    uart_ll_clr_intsts_mask(hw, UART_LL_INTR_MASK);
    err = esp_intr_alloc(ETS_UART2_INTR_SOURCE, ESP_INTR_FLAG_LOWMED | ESP_INTR_FLAG_IRAM, la_ll_text_isr, NULL, &text_isr_handle);
    if (err == ESP_OK)
        uart_ll_ena_intr_mask(hw, UART_INTR_RXFIFO_FULL);
    return err;
}

static void la_ll_text_stop(void)
{
    if (text_isr_handle == NULL)
        return;
    uart_ll_disable_intr_mask(UART_LL_GET_HW(LA_TEXT_UART), UART_LL_INTR_MASK);
    esp_intr_free(text_isr_handle);
    text_isr_handle = NULL;
    gpio_matrix_in(0x38, U2RXD_IN_IDX, false); // Ruhepegel
}

// Die Interrupt-Verwaltung behält beim ersten Anmelden kleine Blöcke für immer. Kämen sie während einer Aufnahme,
// lägen sie mitten im Heap und der größte freie Block wäre danach viel kleiner. Deshalb einmal vorab anmelden.
void logic_analyzer_ll_warmup(void)
{
    intr_handle_t i2s = NULL, uart = NULL;
    uart_config_t cfg = {.baud_rate = 115200, .data_bits = UART_DATA_8_BITS, .stop_bits = UART_STOP_BITS_1, .source_clk = UART_SCLK_DEFAULT};
    uart_param_config(LA_TEXT_UART, &cfg);
    if (gpio_install_isr_service(ESP_INTR_FLAG_IRAM) != ESP_OK)
        return;
    esp_intr_alloc(ETS_UART2_INTR_SOURCE, ESP_INTR_FLAG_LOWMED | ESP_INTR_FLAG_IRAM | ESP_INTR_FLAG_INTRDISABLED, la_ll_text_isr, NULL, &uart);
    esp_intr_alloc(ETS_I2SX_INTR_SOURCE, ESP_INTR_FLAG_LOWMED | ESP_INTR_FLAG_IRAM | ESP_INTR_FLAG_INTRDISABLED, la_ll_ring_isr, NULL, &i2s);
    if (i2s)
        esp_intr_free(i2s);
    if (uart)
        esp_intr_free(uart);
    gpio_uninstall_isr_service();
}

int logic_analyzer_ll_ring_triggered(void)
{
    return ring.triggered;
}

uint32_t logic_analyzer_ll_ring_trigger_us(void)
{
    return ring.trig_us;
}

esp_err_t logic_analyzer_ll_init_ring_isr(TaskHandle_t task, int pin_trigger, int trigger_edge, uint32_t arm_at, uint32_t post_desc,
                                          const uint8_t *text, int text_len, int text_baud)
{
    memset((void *)&ring, 0, sizeof(ring));
    ring.task = task;
    ring.pin = pin_trigger;
    ring.arm_at = arm_at;
    ring.post_desc = post_desc;
    ring.eof_us = esp_timer_get_time();
    ring.text_len = text_len;
    for (int i = 0; i < text_len; i++)
        ring.text[i] = text[i];
    esp_err_t err = gpio_install_isr_service(ESP_INTR_FLAG_IRAM);
    if (err != ESP_OK && err != ESP_ERR_INVALID_STATE) // schon installiert ist in Ordnung
        return err;
    gpio_set_intr_type(pin_trigger, trigger_edge);
    gpio_intr_disable(pin_trigger);
    err = gpio_isr_handler_add(pin_trigger, la_ll_ring_trigger_isr, NULL);
    if (err != ESP_OK)
        return err;
    gpio_intr_disable(pin_trigger); // gpio_isr_handler_add schaltet ihn ein; scharf wird er erst mit genug Vorlauf, beim Text-Trigger nie
    if (text_len > 0)
    {
        err = la_ll_text_start(pin_trigger, text_baud);
        if (err != ESP_OK)
            return err;
    }
    err = esp_intr_alloc(ETS_I2SX_INTR_SOURCE, ESP_INTR_FLAG_LOWMED | ESP_INTR_FLAG_IRAM, la_ll_ring_isr, NULL, &isr_handle);
    if (err != ESP_OK)
        la_ll_text_stop();
    return err;
}

void logic_analyzer_ll_deinit_ring_isr(void)
{
    ring.hold_phase = 0;
    if (hold_timer)
        esp_timer_stop(hold_timer);
    I2S_ISR_DISABLE(in_done);
    la_ll_text_stop();
    gpio_intr_disable(ring.pin);
    gpio_isr_handler_remove(ring.pin);
    gpio_set_intr_type(ring.pin, GPIO_INTR_DISABLE);
    gpio_uninstall_isr_service(); // damit der schnelle Trigger (Hi-Level-Interrupt) wieder frei ist
    esp_intr_free(isr_handle);
}

// Hold-off: Ende der Sperrzeit (Task des esp_timer). Flanken währenddessen sind im GPIO gemerkt: löschen, dann scharf.
static void la_ll_hold_end(void *arg)
{
    if (ring.hold_phase != 2 || !ring.armed || ring.triggered || ring.pin < 0)
        return;
    portENTER_CRITICAL(&ring_mux);
    ring.hold_end_cnt = ring.eof_cnt;
    portEXIT_CRITICAL(&ring_mux);
    ring.hold_phase = 0;
    if (ring.pin < 32)
        gpio_ll_clear_intr_status(&GPIO, 1UL << ring.pin);
    else
        gpio_ll_clear_intr_status_high(&GPIO, 1UL << (ring.pin - 32));
    gpio_intr_enable(ring.pin);
}

uint32_t logic_analyzer_ll_ring_hold_end(void)
{
    return ring.hold_end_cnt;
}

void logic_analyzer_ll_ring_holdoff(uint32_t us)
{
    if (us > 0 && hold_timer == NULL)
    {
        const esp_timer_create_args_t a = {.callback = la_ll_hold_end, .name = "la_hold"};
        if (esp_timer_create(&a, &hold_timer) != ESP_OK)
            hold_timer = NULL;
    }
    ring.holdoff_us = hold_timer ? us : 0;
    ring.hold_phase = ring.holdoff_us > 0 && ring.text_len == 0 && ring.pin >= 0 ? 1 : 0;
}

const char *logic_analyzer_ll_ring_debug(void)
{
    return "";
}

void logic_analyzer_ll_ring_result(uint32_t *arm_cnt, uint32_t *trig_cnt, uint32_t *stop_cnt)
{
    *arm_cnt = ring.arm_cnt;
    *trig_cnt = ring.trig_cnt;
    *stop_cnt = ring.eof_cnt;
}
