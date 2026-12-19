/* logic analyzer ll example

   This example code is in the Public Domain (or CC0 licensed, at your option.)

   Unless required by applicable law or agreed to in writing, this
   software is distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR
   CONDITIONS OF ANY KIND, either express or implied.
*/

#include <stdio.h>
#include <string.h>
#include "soc/system_reg.h"
#include "soc/lcd_cam_struct.h"
#include "soc/lcd_cam_reg.h"
#include "soc/gdma_struct.h"
#include "soc/gdma_periph.h"
#include "soc/gdma_reg.h"
#include "esp_rom_gpio.h"
#include "esp_log.h"
#include "esp_timer.h"

#include "soc/gpio_sig_map.h"
#include "soc/gpio_periph.h"
#include "soc/io_mux_reg.h"
#define gpio_matrix_in(a, b, c) esp_rom_gpio_connect_in_signal(a, b, c)
#define gpio_matrix_out(a, b, c, d) esp_rom_gpio_connect_out_signal(a, b, c, d)

#if !defined(SOC_GDMA_PAIRS_PER_GROUP) && defined(SOC_GDMA_PAIRS_PER_GROUP_MAX)
#define SOC_GDMA_PAIRS_PER_GROUP SOC_GDMA_PAIRS_PER_GROUP_MAX
#endif

#ifdef CONFIG_ANALYZER_USE_LEDC_TIMER_FOR_PCLK
#include "driver/ledc.h"
#endif
// eof controls from dma -> EOF_CTRL undefined
// #define EOF_CTRL 1

#define TAG "esp32s3_ll"

#include "logic_analyzer_ll.h"

// if define external logic analyzer - define pin as gpio input
// else - self diagnostic analyzer - define pin as defined on firmware + input to cam

#ifdef CONFIG_ANALYZER_SEPARATE_MODE
#define SEPARATE_MODE_LOGIC_ANALIZER
#else
#undef SEPARATE_MODE_LOGIC_ANALIZER
#endif

static intr_handle_t isr_handle;
static int dma_num = 0;
//  trigger isr handle -> start transfer
void IRAM_ATTR la_ll_trigger_isr(void *pin)
{
    gpio_matrix_in(0x38, CAM_V_SYNC_IDX, false); // enable cam
    gpio_intr_disable((int)pin);
}
// transfer done -> eof isr from dma descr_empty
static void IRAM_ATTR la_ll_dma_isr(void *handle)
{
    BaseType_t HPTaskAwoken = pdFALSE;
    typeof(GDMA.channel[dma_num].in.int_st) status = GDMA.channel[dma_num].in.int_st;
    if (status.val == 0)
    {
        return;
    }
    GDMA.channel[dma_num].in.int_clr.val = status.val;
#ifndef EOF_CTRL
    if (status.in_dscr_empty)
    {
        vTaskNotifyGiveFromISR((TaskHandle_t)handle, &HPTaskAwoken);
    }
#endif
#ifdef EOF_CTRL
    if (status.in_suc_eof)
    {
        vTaskNotifyGiveFromISR((TaskHandle_t)handle, &HPTaskAwoken);
    }
#endif
    if (HPTaskAwoken == pdTRUE)
    {
        portYIELD_FROM_ISR();
    }
}

#ifdef CONFIG_ANALYZER_USE_LEDC_TIMER_FOR_PCLK
// for sample rate less then 1 MHz -> use ledc
static void logic_analyzer_ll_set_ledc_pclk(int sample_rate)
{
    // Prepare and then apply the LEDC PWM timer configuration
    ledc_timer_config_t ledc_timer = {
        .speed_mode = LEDC_LOW_SPEED_MODE,
        .timer_num = CONFIG_ANALYZER_LEDC_TIMER_NUMBER,
        .duty_resolution = LEDC_TIMER_4_BIT,
        .freq_hz = sample_rate, // Set output frequency at 5 kHz
        .clk_cfg = LEDC_AUTO_CLK};
    ledc_timer_config(&ledc_timer);

    // Prepare and then apply the LEDC PWM channel configuration
    ledc_channel_config_t ledc_channel = {
        .speed_mode = LEDC_LOW_SPEED_MODE,
        .channel = CONFIG_ANALYZER_LEDC_CHANNEL_NUMBER,
        .timer_sel = CONFIG_ANALYZER_LEDC_TIMER_NUMBER,
        .intr_type = LEDC_INTR_DISABLE,
        .gpio_num = CONFIG_ANALYZER_PCLK_PIN,
        .duty = 8, // Set duty to 50%
        .hpoint = 0};
    ledc_channel_config(&ledc_channel);
}
#endif
// sample rate may be not equal to config sample rate -> return real sample rate
int logic_analyzer_ll_get_sample_rate(int sample_rate)
{
    int ldiv = (LA_HW_CLK_SAMPLE_RATE / sample_rate);

#ifdef CONFIG_ANALYZER_USE_LEDC_TIMER_FOR_PCLK
    if (ldiv > 160)
    {
        return ((int)ledc_get_freq(LEDC_LOW_SPEED_MODE, CONFIG_ANALYZER_LEDC_TIMER_NUMBER));
    }
#endif
    if (ldiv > 160)
    {
        ldiv = 160;
    }
    return LA_HW_CLK_SAMPLE_RATE / ldiv;
}
// set cam pclk, clock & pin.  clock from cam clk or ledclk if clock < 1 MHz
static void logic_analyzer_ll_set_clock(int sample_rate)
{
    int ldiv = (LA_HW_CLK_SAMPLE_RATE / sample_rate);
    if (ldiv > 160) // > 1mHz
    {
        ldiv = 160;
    }
    // clk out xclk -> pclk=clk
    PIN_FUNC_SELECT(GPIO_PIN_MUX_REG[CONFIG_ANALYZER_PCLK_PIN], PIN_FUNC_GPIO);
    gpio_set_direction(CONFIG_ANALYZER_PCLK_PIN, GPIO_MODE_OUTPUT);
    gpio_set_pull_mode(CONFIG_ANALYZER_PCLK_PIN, GPIO_FLOATING);
    gpio_matrix_out(CONFIG_ANALYZER_PCLK_PIN, CAM_CLK_IDX, false, false);

#ifdef CONFIG_ANALYZER_USE_LEDC_TIMER_FOR_PCLK
    if ((LA_HW_CLK_SAMPLE_RATE / sample_rate) > 160)
    {
        ldiv = 8; // cam clk to 20 MHz
        logic_analyzer_ll_set_ledc_pclk(sample_rate);
    }
#endif
    // input clk pin  -> pclk
    PIN_INPUT_ENABLE(GPIO_PIN_MUX_REG[CONFIG_ANALYZER_PCLK_PIN]);
    gpio_matrix_in(CONFIG_ANALYZER_PCLK_PIN, CAM_PCLK_IDX, false);
    // Configure clock divider
    LCD_CAM.cam_ctrl.cam_clkm_div_b = 0;
    LCD_CAM.cam_ctrl.cam_clkm_div_a = 0;
    LCD_CAM.cam_ctrl.cam_clkm_div_num = ldiv;
    LCD_CAM.cam_ctrl.cam_clk_sel = 3; // Select Camera module source clock. 0: no clock. 2: APLL. 3: CLK160.
}
// set cam mode register -> 8/16 bit, eof control from dma,
static void logic_analyzer_ll_set_mode(int sample_rate, int channels)
{
    // attension !!
    // LCD_CAM.cam_ctrl1.cam_rec_data_bytelen -> logic_analyzer_ll_set_mode  clear len data
    LCD_CAM.cam_ctrl.val = 0;
    LCD_CAM.cam_ctrl1.val = 0;
    LCD_CAM.cam_rgb_yuv.val = 0; // disable converter

    logic_analyzer_ll_set_clock(sample_rate); // set clock divider

    LCD_CAM.cam_ctrl.cam_stop_en = 0;            // Camera stop enable signal, 1: camera stops when GDMA Rx FIFO is full. 0: Do not stop. (R/W)
    LCD_CAM.cam_ctrl.cam_vsync_filter_thres = 0; // Filter by LCD_CAM clock
    LCD_CAM.cam_ctrl.cam_byte_order = 0;         // 1: Invert data byte order, only valid in 16-bit mode. 0: Do not change. (R/W)
    LCD_CAM.cam_ctrl.cam_bit_order = 0;          // 1: Change data bit order, change CAM_DATA_in[7:0] to CAM_DATA_in[0:7] in 8-bit mode, and bits[15:0] to bits[0:15] in 16-bit mode. 0: Do not change. (R/W)
    LCD_CAM.cam_ctrl.cam_line_int_en = 0;        // 1: Enable to generate LCD_CAM_CAM_HS_INT. 0: Disable. (R/W)
#ifdef EOF_CTRL
    LCD_CAM.cam_ctrl.cam_vs_eof_en = 0; // 1: Enable CAM_VSYNC to generate in_suc_eof. 0: in_suc_eof is controlled by LCD_CAM_CAM_REC_DATA_BYTELEN. (R/W)
#else
    LCD_CAM.cam_ctrl.cam_vs_eof_en = 1; // 1: Enable CAM_VSYNC to generate in_suc_eof. 0: in_suc_eof is controlled by LCD_CAM_CAM_REC_DATA_BYTELEN. (R/W)
#endif
    LCD_CAM.cam_ctrl1.cam_line_int_num = 0;    // Configure line number. When the number of received lines reaches this value + 1, LCD_CAM_CAM_HS_INT is triggered. (R/W)
    LCD_CAM.cam_ctrl1.cam_clk_inv = 0;         // 1: Invert the input signal CAM_PCLK. 0: Do not invert. (R/W)
    LCD_CAM.cam_ctrl1.cam_vsync_filter_en = 0; // 1: Enable CAM_VSYNC filter function. 0: Bypass. (R/W)

    if (channels == 8)
    {
        LCD_CAM.cam_ctrl1.cam_2byte_en = 0;
    } // 1: The width of input data is 16 bits. 0: The width of input data is 8 bits. (R/W)
    else
    {
        LCD_CAM.cam_ctrl1.cam_2byte_en = 1;
    } // 1: The width of input data is 16 bits. 0: The width of input data is 8 bits. (R/W)

    LCD_CAM.cam_ctrl1.cam_de_inv = 0;        // CAM_DE invert enable signal, valid in high level. (R/W)
    LCD_CAM.cam_ctrl1.cam_hsync_inv = 0;     // CAM_HSYNC invert enable signal, valid in high level. (R/W)
    LCD_CAM.cam_ctrl1.cam_vsync_inv = 0;     // CAM_VSYNC invert enable signal, valid in high level. (R/W)
    LCD_CAM.cam_ctrl1.cam_vh_de_mode_en = 0; // 1: Input control signals are CAM_DE and CAM_HSYNC. CAM_VSYNC is 1. 0: Input control signals are CAM_DE and CAM_VSYNC. CAM_HSYNC and CAM_DE are all 1 at the the same time. (R/W)

    LCD_CAM.cam_ctrl.cam_update = 1; // 1: Update camera registers. This bit is cleared by hardware. 0: Do not care. (R/W)
    // cam reset, cam fifo reset
    LCD_CAM.cam_ctrl1.cam_reset = 1;
    LCD_CAM.cam_ctrl1.cam_reset = 0;
    LCD_CAM.cam_ctrl1.cam_afifo_reset = 1;
    LCD_CAM.cam_ctrl1.cam_afifo_reset = 0;
}
// set cam input pin & vsync, hsynk, henable to const to stop transfer
static void logic_analyzer_ll_set_pin(int *data_pins, int channels)
{
    // vTaskDelay(5); //??

#ifndef SEPARATE_MODE_LOGIC_ANALIZER

    for (int i = 0; i < channels; i++)
    {
        if (data_pins[i] < 0) // pin disable - already 0
        {
            gpio_matrix_in(0x3C, CAM_DATA_IN0_IDX + i, false);
        }
        else
        {
            PIN_INPUT_ENABLE(GPIO_PIN_MUX_REG[data_pins[i]]);
            // offener Eingang: interner Pull-down (~45 kΩ), sonst fängt er Brummen auf und zeigt Scheinflanken
            if (GPIO_IS_VALID_OUTPUT_GPIO(data_pins[i])) // Pins ohne Ausgang (ESP32: 34–39) haben keinen Pull-Widerstand
                gpio_set_pull_mode(data_pins[i], GPIO_PULLDOWN_ONLY);
            gpio_matrix_in(data_pins[i], CAM_DATA_IN0_IDX + i, false); // connect pin to signal
        }
    }
#else
    // external not tested ??
    for (int i = 0; i < channels; i++)
    {
        if (data_pins[i] < 0) // pin disable - already 0
        {
            gpio_matrix_in(0x3C, CAM_DATA_IN0_IDX + i, false);
        }
        else
        {
            gpio_reset_pin(data_pins[i]);
            gpio_set_pull_mode(data_pins[i], GPIO_FLOATING);
            gpio_set_direction(data_pins[i], GPIO_MODE_INPUT);
            gpio_matrix_in(data_pins[i], CAM_DATA_IN0_IDX + i, false); // connect pin to signal
        }
    }
#endif

    // CAM_V_SYNC_IDX - stop transfer - set to 0 - set to 1 on start function - other set to 1 enable transfer
    gpio_matrix_in(0x3C, CAM_V_SYNC_IDX, false);   // 0
    gpio_matrix_in(0x38, CAM_H_SYNC_IDX, false);   // 1
    gpio_matrix_in(0x38, CAM_H_ENABLE_IDX, false); // 1
}
/*
1. Set GDMA_IN_RST_CHn first to 1 and then to 0, to reset the state machine of GDMA’s receive channel and FIFO pointer;
2. Load an inlink, and configure GDMA_INLINK_ADDR_CHn with address of the first receive descriptor;
3. Configure GDMA_PERI_IN_SEL_CHn with the value corresponding to the peripheral to be connected, as shown in Table 3-1;
4. Set GDMA_INLINK_START_CHn to enable GDMA’s receive channel for data transfer;
5. Configure and enable the corresponding peripheral (SPI2, SPI3, UHCI0 (UART0, UART1, or UART2), I2S0,I2S1, AES, SHA, and ADC). See details in individual chapters of these peripherals;
6. Wait for GDMA_IN_SUC_EOF_CHn_INT interrupt, which indicates that a data frame or packet has been
received.
*/
// find free gdma channel, enable dma clock, set dma mode, connect to cam module
static esp_err_t logic_analyzer_ll_dma_init(void)
{
    for (int x = (SOC_GDMA_PAIRS_PER_GROUP - 1); x >= 0; x--)
    {
        if (GDMA.channel[x].in.link.addr == 0x0)
        {
            dma_num = x;
            break;
        }
        if (x == 0)
        {
            // cam_deinit();
            ESP_LOGE(TAG, "Can't found available GDMA channel");
            return ESP_FAIL;
        }
    }

    if (REG_GET_BIT(SYSTEM_PERIP_CLK_EN1_REG, SYSTEM_DMA_CLK_EN) == 0)
    {
        REG_CLR_BIT(SYSTEM_PERIP_CLK_EN1_REG, SYSTEM_DMA_CLK_EN);
        REG_SET_BIT(SYSTEM_PERIP_CLK_EN1_REG, SYSTEM_DMA_CLK_EN);
        REG_SET_BIT(SYSTEM_PERIP_RST_EN1_REG, SYSTEM_DMA_RST);
        REG_CLR_BIT(SYSTEM_PERIP_RST_EN1_REG, SYSTEM_DMA_RST);
    }

    GDMA.channel[dma_num].in.int_clr.val = ~0;
    GDMA.channel[dma_num].in.int_ena.val = 0;

    GDMA.channel[dma_num].in.conf0.val = 0;
    GDMA.channel[dma_num].in.conf1.val = 0;

    GDMA.channel[dma_num].in.conf0.in_rst = 1;
    GDMA.channel[dma_num].in.conf0.in_rst = 0;
#ifdef LA_HW_PSRAM
    GDMA.channel[dma_num].in.conf1.in_ext_mem_bk_size = GDMA_BURST_CONST; // 0-> 16 byte burst transfer, 1->32 byte burst transfer
#else
    GDMA.channel[dma_num].in.conf0.indscr_burst_en = 1;
    GDMA.channel[dma_num].in.conf0.in_data_burst_en = 1;
#endif

    // GDMA.channel[dma_num].in.pri.rx_pri = 15;//rx prio 0-15
    // GDMA.channel[dma_num].in.sram_size.in_size = 6;//This register is used to configure the size of L2 Tx FIFO for Rx channel. 0:16 bytes, 1:24 bytes, 2:32 bytes, 3: 40 bytes, 4: 48 bytes, 5:56 bytes, 6: 64 bytes, 7: 72 bytes, 8: 80 bytes.
    // GDMA.channel[dma_num].in.wight.rx_weight = 15;//The weight of Rx channel 0-15

    GDMA.channel[dma_num].in.conf1.in_check_owner = 0;
    GDMA.channel[dma_num].in.peri_sel.sel = 5;

    return ESP_OK;
}
/*
1. Configure clock according to Section 29.3.3. Note that in slave mode, the module clock frequency should be two times faster than the PCLK frequency of the image sensor.
2. Configure signal pins according to Table 29-1.
3. Set or clear LCD_CAM_CAM_VH_DE_MODE_EN according to the control signal HSYNC.
4. Set needed RX channel mode and RX data mode, then set the bit LCD_CAM_CAM_UPDATE.
5. Reset RX control unit (Camera_Ctrl) and Async Rx FIFO as described in Section 29.3.4.
6. Enable corresponding interrupts, see Section 29.5.
7. Configure GDMA inlink, and set the length of RX data in LCD_CAM_CAM_REC_DATA_BYTELEN.
8. Start receiving data:
• In master mode, when the slave is ready, set LCD_CAM_CAM_START to start receiving data.
• In slave mode, set LCD_CAM_CAM_START. Receiving data starts after the master provides clock
signal and control signal.
9. Receive data and store the data to the specified address of ESP32-S3 memory. Then corresponding
interrupts set in Step 6 will be generated.
*/
// enable cam module, set cam mode, pin mode, dma mode, dma descr, dma irq
void logic_analyzer_ll_config(int *data_pins, int sample_rate, int channels, la_frame_t *frame)
{
    // Enable and configure cam
    // enable CLK
    if (REG_GET_BIT(SYSTEM_PERIP_CLK_EN1_REG, SYSTEM_LCD_CAM_CLK_EN) == 0)
    {
        REG_CLR_BIT(SYSTEM_PERIP_CLK_EN1_REG, SYSTEM_LCD_CAM_CLK_EN);
        REG_SET_BIT(SYSTEM_PERIP_CLK_EN1_REG, SYSTEM_LCD_CAM_CLK_EN);
        REG_SET_BIT(SYSTEM_PERIP_RST_EN1_REG, SYSTEM_LCD_CAM_RST);
        REG_CLR_BIT(SYSTEM_PERIP_RST_EN1_REG, SYSTEM_LCD_CAM_RST);
    }
    logic_analyzer_ll_set_pin(data_pins, channels);
    logic_analyzer_ll_set_mode(sample_rate, channels);
    logic_analyzer_ll_dma_init();

    // set dma descriptor
    GDMA.channel[dma_num].in.link.addr = ((uint32_t) & (frame->dma[0])) & 0xfffff;
#ifdef EOF_CTRL
    LCD_CAM.cam_ctrl1.cam_rec_data_bytelen = frame->fb.len - 1; // count in byte
#else
    LCD_CAM.cam_ctrl1.cam_rec_data_bytelen = 64; // eof controlled to DMA linked list cam -> non stop, ( bytelen = any digit )
#endif
    LCD_CAM.cam_ctrl.cam_update = 1;
    //  pre start
    GDMA.channel[dma_num].in.int_ena.in_suc_eof = 1;
    GDMA.channel[dma_num].in.int_clr.in_suc_eof = 1;

    GDMA.channel[dma_num].in.int_ena.in_dscr_empty = 1;
    GDMA.channel[dma_num].in.int_clr.in_dscr_empty = 1;

    GDMA.channel[dma_num].in.link.stop = 0;
    GDMA.channel[dma_num].in.link.start = 1;
    LCD_CAM.cam_ctrl1.cam_start = 1; // enable  transfer
}
// start transfer without trigger -> v_sync to enable
void logic_analyzer_ll_start()
{
    gpio_matrix_in(0x38, CAM_V_SYNC_IDX, false); // 0
}
// start transfer with trigger -> set irq -> v_sync set to enable on irq handler
void logic_analyzer_ll_triggered_start(int pin_trigger, int trigger_edge)
{
#ifdef CONFIG_ANALYZER_USE_HI_LEVEL_INTERRUPT
    ll_hi_level_triggered_isr_start(pin_trigger, trigger_edge);
#else
    gpio_install_isr_service(0);                 // default
    gpio_set_intr_type(pin_trigger, trigger_edge);
    gpio_isr_handler_add(pin_trigger, la_ll_trigger_isr, (void *)pin_trigger);
    gpio_intr_disable(pin_trigger);
    gpio_intr_enable(pin_trigger); // start transfer on irq
#endif
}
// full stop cam, dma, int, pclk, reset pclk pin to default
void logic_analyzer_ll_stop()
{
    LCD_CAM.cam_ctrl1.cam_start = 0;
    GDMA.channel[dma_num].in.link.stop = 1; // ??
    GDMA.channel[dma_num].in.link.start = 0;
    GDMA.channel[dma_num].in.link.addr = 0x0;
    GDMA.channel[dma_num].in.int_ena.in_suc_eof = 0;
    GDMA.channel[dma_num].in.int_clr.in_suc_eof = 1;
    GDMA.channel[dma_num].in.int_ena.in_dscr_empty = 0;
    GDMA.channel[dma_num].in.int_clr.in_dscr_empty = 1;
#ifdef CONFIG_ANALYZER_USE_LEDC_TIMER_FOR_PCLK
    ledc_stop(LEDC_LOW_SPEED_MODE, CONFIG_ANALYZER_LEDC_CHANNEL_NUMBER, 0);
#endif
    gpio_set_direction(CONFIG_ANALYZER_PCLK_PIN, GPIO_MODE_DISABLE);
}

esp_err_t logic_analyzer_ll_init_dma_eof_isr(TaskHandle_t task)
{
    esp_err_t ret = ESP_OK;

    /*    ret = esp_intr_alloc_intrstatus(gdma_periph_signals.groups[0].pairs[dma_num].rx_irq_id,
                                         ESP_INTR_FLAG_LOWMED | ESP_INTR_FLAG_SHARED | ESP_INTR_FLAG_IRAM,
                                         (uint32_t)&GDMA.channel[dma_num].in.int_st, GDMA_IN_SUC_EOF_CH0_INT_ST_M,
                                         la_ll_dma_isr, (void *)task, &isr_handle);
    */
    ret = esp_intr_alloc(gdma_periph_signals.groups[0].pairs[dma_num].rx_irq_id,
                         ESP_INTR_FLAG_LOWMED | ESP_INTR_FLAG_SHARED | ESP_INTR_FLAG_IRAM,
                         la_ll_dma_isr, (void *)task, &isr_handle);

    if (ret != ESP_OK)
    {
        ESP_LOGE(TAG, "DMA interrupt allocation of analyzer failed");
        return ret;
    }
    return ret;
}
void logic_analyzer_ll_deinit_dma_eof_isr()
{
    esp_intr_free(isr_handle);
}

// ---------------------------------------------------------------------------------------------
// Vorlauf (Pre-Trigger) auf dem ESP32-S3: die GDMA schreibt im Kreis über alle Deskriptoren.
// Wie beim ESP32, aber gezählt wird über die Adresse des zuletzt fertigen Deskriptors: kommen
// zwei Deskriptoren in einem Interrupt (WLAN hält die CPU kurz auf), stimmt der Zähler trotzdem.
// ---------------------------------------------------------------------------------------------
#include "driver/uart.h"
#include "hal/uart_ll.h"
#include "soc/uart_periph.h"
#include "esp_timer.h"
#include "hal/gpio_ll.h"

#define LA_TEXT_UART UART_NUM_2 // UART0 spricht mit dem PC
#define LA_RING_TEXT_MAX 32

typedef struct
{
    volatile uint32_t eof_cnt; // fertige Deskriptoren seit dem Start
    uint32_t arm_cnt;
    uint32_t trig_cnt;
    uint32_t stop_at;
    volatile int armed;
    volatile int triggered;
    volatile int stopped;
    uint32_t arm_at;
    uint32_t post_desc;
    int pin;
    TaskHandle_t task;
    uint32_t base;  // Adresse des ersten Deskriptors (untere 20 Bit)
    int m;          // Anzahl Deskriptoren im Kreis
    int last_idx;   // zuletzt gezählter fertiger Deskriptor
    int text_len;
    uint8_t text[LA_RING_TEXT_MAX];
    uint8_t last[LA_RING_TEXT_MAX];
    int last_pos;
    int last_cnt;
    volatile int64_t eof_us;
    volatile uint32_t trig_us;
    uint32_t dbg[8]; // Registerstände beim Trigger und beim Anhalten (Fehlersuche)
    TaskHandle_t copier; // Tief-Modus: Kopierer, der nach jedem fertigen Block geweckt wird (sonst NULL)
    uint32_t holdoff_us;          // Hold-off: Sperrzeit nach der ersten Flanke (0 = aus)
    volatile int hold_phase;      // 1 = auf die erste Flanke warten, 2 = Sperrzeit läuft, 0 = scharf
    uint32_t hold_end_cnt;        // Zählerstand am Ende der Sperrzeit
} la_ring_state_t;

static la_ring_state_t ring;
static esp_timer_handle_t hold_timer; // Hold-off: Ende der Sperrzeit
static intr_handle_t text_isr_handle;
static portMUX_TYPE ring_mux = portMUX_INITIALIZER_UNLOCKED;

// Zähler an die Hardware angleichen: Index des zuletzt fertigen Deskriptors aus der GDMA lesen
static inline void IRAM_ATTR ring_sync(void)
{
    int idx = (int)(((GDMA.channel[dma_num].in.dscr_bf0 & 0xfffff) - ring.base) / sizeof(dmadesc_t));
    if (idx < 0 || idx >= ring.m)
        return;
    int delta = (idx - ring.last_idx + ring.m) % ring.m;
    if (delta == 0)
        return;
    ring.last_idx = idx;
    ring.eof_cnt += delta;
    ring.eof_us = esp_timer_get_time();
}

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
        ring_sync();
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
    portENTER_CRITICAL_ISR(&ring_mux);
    ring_sync();
    ring.trig_cnt = ring.eof_cnt;
    ring.stop_at = ring.trig_cnt + 1 + ring.post_desc;
    ring.triggered = 1;
    ring.dbg[0] = GDMA.channel[dma_num].in.dscr & 0xfffff;
    ring.dbg[1] = GDMA.channel[dma_num].in.dscr_bf0 & 0xfffff;
    ring.dbg[2] = GDMA.channel[dma_num].in.dscr_bf1 & 0xfffff;
    portEXIT_CRITICAL_ISR(&ring_mux);
    gpio_intr_disable(ring.pin);
}

static void IRAM_ATTR la_ll_ring_isr(void *arg)
{
    BaseType_t HPTaskAwoken = pdFALSE;
    typeof(GDMA.channel[dma_num].in.int_st) status = GDMA.channel[dma_num].in.int_st;
    if (status.val == 0)
        return;
    GDMA.channel[dma_num].in.int_clr.val = status.val;
    if (status.in_done && !ring.stopped)
    {
        portENTER_CRITICAL_ISR(&ring_mux);
        ring_sync();
        uint32_t cnt = ring.eof_cnt;
        portEXIT_CRITICAL_ISR(&ring_mux);
        if (ring.copier)
            vTaskNotifyGiveFromISR(ring.copier, &HPTaskAwoken); // Tief-Modus: neuer Block zum Kopieren
        if (ring.triggered && cnt >= ring.stop_at)
        {
            gpio_matrix_in(0x3C, CAM_V_SYNC_IDX, false); // vsync low -> keine weiteren Samples
            LCD_CAM.cam_ctrl1.cam_start = 0;
            ring.dbg[3] = GDMA.channel[dma_num].in.dscr & 0xfffff;
            ring.dbg[4] = GDMA.channel[dma_num].in.dscr_bf0 & 0xfffff;
            ring.dbg[5] = GDMA.channel[dma_num].in.dscr_bf1 & 0xfffff;
            ring.stopped = 1;
            vTaskNotifyGiveFromISR(ring.task, &HPTaskAwoken);
        }
        else if (!ring.armed && cnt >= ring.arm_at)
        {
            ring.arm_cnt = cnt;
            ring.armed = 1;
            if (ring.text_len == 0)
            {
                // Flanken vor dem Scharfschalten sind im GPIO noch gemerkt: löschen, sonst löst er sofort aus
                if (ring.pin < 32)
                    gpio_ll_clear_intr_status(&GPIO, 1UL << ring.pin);
                else
                    gpio_ll_clear_intr_status_high(&GPIO, 1UL << (ring.pin - 32));
                gpio_intr_enable(ring.pin);
            }
        }
    }
    if (HPTaskAwoken == pdTRUE)
        portYIELD_FROM_ISR();
}

void logic_analyzer_ll_config_ring(int *data_pins, int sample_rate, int channels, la_frame_t *frame, int desc_bytes)
{
    if (REG_GET_BIT(SYSTEM_PERIP_CLK_EN1_REG, SYSTEM_LCD_CAM_CLK_EN) == 0)
    {
        REG_CLR_BIT(SYSTEM_PERIP_CLK_EN1_REG, SYSTEM_LCD_CAM_CLK_EN);
        REG_SET_BIT(SYSTEM_PERIP_CLK_EN1_REG, SYSTEM_LCD_CAM_CLK_EN);
        REG_SET_BIT(SYSTEM_PERIP_RST_EN1_REG, SYSTEM_LCD_CAM_RST);
        REG_CLR_BIT(SYSTEM_PERIP_RST_EN1_REG, SYSTEM_LCD_CAM_RST);
    }
    logic_analyzer_ll_set_pin(data_pins, channels);
    logic_analyzer_ll_set_mode(sample_rate, channels);
    logic_analyzer_ll_dma_init();
    ring.base = ((uint32_t) & (frame->dma[0])) & 0xfffff;
    ring.m = frame->fb.len / desc_bytes;
    ring.last_idx = ring.m - 1; // der erste fertige Deskriptor ist Nummer 0
    GDMA.channel[dma_num].in.link.addr = ring.base;
    LCD_CAM.cam_ctrl1.cam_rec_data_bytelen = 64; // Ende bestimmt die Kette, die nie endet
    LCD_CAM.cam_ctrl.cam_update = 1;
    GDMA.channel[dma_num].in.int_clr.val = ~0;
    GDMA.channel[dma_num].in.int_ena.in_done = 1;
    GDMA.channel[dma_num].in.link.stop = 0;
    GDMA.channel[dma_num].in.link.start = 1;
    LCD_CAM.cam_ctrl1.cam_start = 1; // läuft los, sobald vsync frei ist (logic_analyzer_ll_start)
}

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
    uart_ll_set_rxfifo_full_thr(hw, 1);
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
    gpio_matrix_in(0x38, U2RXD_IN_IDX, false);
}

void logic_analyzer_ll_warmup(void)
{
    intr_handle_t uart = NULL;
    uart_config_t cfg = {.baud_rate = 115200, .data_bits = UART_DATA_8_BITS, .stop_bits = UART_STOP_BITS_1, .source_clk = UART_SCLK_DEFAULT};
    uart_param_config(LA_TEXT_UART, &cfg);
    if (gpio_install_isr_service(ESP_INTR_FLAG_IRAM) != ESP_OK)
        return;
    esp_intr_alloc(ETS_UART2_INTR_SOURCE, ESP_INTR_FLAG_LOWMED | ESP_INTR_FLAG_IRAM | ESP_INTR_FLAG_INTRDISABLED, la_ll_text_isr, NULL, &uart);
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
    uint32_t base = ring.base;
    int m = ring.m, last_idx = ring.last_idx; // aus logic_analyzer_ll_config_ring
    memset((void *)&ring, 0, sizeof(ring));
    ring.base = base;
    ring.m = m;
    ring.last_idx = last_idx;
    ring.task = task;
    ring.pin = pin_trigger;
    ring.arm_at = arm_at;
    ring.post_desc = post_desc;
    ring.eof_us = esp_timer_get_time();
    ring.text_len = text_len;
    for (int i = 0; i < text_len; i++)
        ring.text[i] = text[i];
    esp_err_t err;
    if (pin_trigger < 0)
    {
        // ohne Trigger (nur Tief-Modus): gilt als sofort ausgelöst, die Aufnahme endet nach post_desc + 1 Blöcken
        ring.armed = 1;
        ring.triggered = 1;
        ring.stop_at = 1 + post_desc;
        goto alloc_dma_isr;
    }
    err = gpio_install_isr_service(ESP_INTR_FLAG_IRAM);
    if (err != ESP_OK && err != ESP_ERR_INVALID_STATE)
        return err;
    gpio_set_intr_type(pin_trigger, trigger_edge);
    gpio_intr_disable(pin_trigger);
    err = gpio_isr_handler_add(pin_trigger, la_ll_ring_trigger_isr, NULL);
    if (err != ESP_OK)
        return err;
    gpio_intr_disable(pin_trigger); // scharf erst mit genug Vorlauf, beim Text-Trigger nie
    if (text_len > 0)
    {
        err = la_ll_text_start(pin_trigger, text_baud);
        if (err != ESP_OK)
            return err;
    }
alloc_dma_isr:
    err = esp_intr_alloc(gdma_periph_signals.groups[0].pairs[dma_num].rx_irq_id,
                         ESP_INTR_FLAG_LOWMED | ESP_INTR_FLAG_SHARED | ESP_INTR_FLAG_IRAM, la_ll_ring_isr, NULL, &isr_handle);
    if (err != ESP_OK)
        la_ll_text_stop();
    return err;
}

void logic_analyzer_ll_deinit_ring_isr(void)
{
    ring.hold_phase = 0;
    if (hold_timer)
        esp_timer_stop(hold_timer);
    GDMA.channel[dma_num].in.int_ena.in_done = 0;
    GDMA.channel[dma_num].in.int_clr.in_done = 1;
    ring.copier = NULL;
    la_ll_text_stop();
    if (ring.pin >= 0)
    {
        gpio_intr_disable(ring.pin);
        gpio_isr_handler_remove(ring.pin);
        gpio_set_intr_type(ring.pin, GPIO_INTR_DISABLE);
        gpio_uninstall_isr_service(); // damit der schnelle Trigger (Hi-Level-Interrupt) wieder frei ist
    }
    esp_intr_free(isr_handle);
}

// Hold-off: Ende der Sperrzeit (Task des esp_timer). Flanken währenddessen sind im GPIO gemerkt: löschen, dann scharf.
static void la_ll_hold_end(void *arg)
{
    if (ring.hold_phase != 2 || !ring.armed || ring.triggered || ring.pin < 0)
        return;
    portENTER_CRITICAL(&ring_mux);
    ring_sync();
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

void logic_analyzer_ll_ring_set_copier(TaskHandle_t copier)
{
    ring.copier = copier;
}

uint32_t logic_analyzer_ll_ring_count(void)
{
    // frisch aus der GDMA gelesen, nicht erst beim nächsten Interrupt (der Kopierer prüft damit, ob ein Block schon überschrieben wird)
    portENTER_CRITICAL(&ring_mux);
    if (!ring.stopped)
        ring_sync();
    uint32_t cnt = ring.eof_cnt;
    portEXIT_CRITICAL(&ring_mux);
    return cnt;
}

int logic_analyzer_ll_ring_stopped(void)
{
    return ring.stopped;
}

int logic_analyzer_ll_dma_channel(void)
{
    return dma_num;
}

const char *logic_analyzer_ll_ring_debug(void)
{
    static char s[96];
    // Deskriptor-Nummern: beim Trigger dscr/bf0/bf1, beim Anhalten dscr/bf0/bf1, jetzt dscr
    int b = ring.base;
#define DI(x) ((int)((x) - b) / (int)sizeof(dmadesc_t))
    snprintf(s, sizeof(s), "T:%d/%d/%d S:%d/%d/%d N:%d", DI(ring.dbg[0]), DI(ring.dbg[1]), DI(ring.dbg[2]), DI(ring.dbg[3]), DI(ring.dbg[4]),
             DI(ring.dbg[5]), DI(GDMA.channel[dma_num].in.dscr & 0xfffff));
#undef DI
    return s;
}

void logic_analyzer_ll_ring_result(uint32_t *arm_cnt, uint32_t *trig_cnt, uint32_t *stop_cnt)
{
    *arm_cnt = ring.arm_cnt;
    *trig_cnt = ring.trig_cnt;
    *stop_cnt = ring.eof_cnt;
}
