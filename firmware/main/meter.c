#include <math.h>
#include <string.h>
#include "freertos/FreeRTOS.h"
#include "freertos/semphr.h"
#include "freertos/task.h"
#include "driver/gpio.h"
#include "driver/temperature_sensor.h"
#include "esp_log.h"
#include "esp_timer.h"
#include "sdkconfig.h"
#include "board.h"
#include "bl0942.h"
#include "energy.h"
#include "meter.h"
#include "relay.h"
#include "settings.h"

static const char *TAG = "meter";

#define MAX_SUBS 4
#define SAVE_WH_STEP 10.0
#define SAVE_INTERVAL_US (10LL * 60 * 1000000)
#define REINIT_AFTER_FAILS 10
#define CHECK_MODE_EVERY 75 // samples (~30 s)

static const bl0942_coef_t COEF = {PT_COEF_V, PT_COEF_I, PT_COEF_P, PT_J_PER_CF};

static SemaphoreHandle_t s_lock;
static pt_sample_t s_latest;
static bool s_have_latest;
static struct { meter_cb_t cb; void *ctx; } s_subs[MAX_SUBS];
static int s_nsubs;
static TaskHandle_t s_task;
static energy_acc_t s_energy;
static volatile bool s_reset_energy;
static volatile bool s_overcurrent;
static uint32_t s_good_reads;
static uint32_t s_expected_mode;
static temperature_sensor_handle_t s_tsens;

static void IRAM_ATTR __attribute__((unused)) cf1_isr(void *arg)
{
    BaseType_t woken = pdFALSE;
    vTaskNotifyGiveFromISR(s_task, &woken);
    portYIELD_FROM_ISR(woken);
}

static esp_err_t configure_chip(void)
{
    esp_err_t err = bl0942_write_reg(BL0942_REG_USR_WRPROT, 0x55);
    if (err != ESP_OK) return err;
    uint32_t freq = 0;
    bool hz60 = bl0942_read_reg(BL0942_REG_FREQ, &freq) == ESP_OK && freq > 0 && freq < 18182; // > 55 Hz
    s_expected_mode = BL0942_MODE_DEFAULT | BL0942_MODE_CF_EN | BL0942_MODE_CF_CNT_ABS;
    s_expected_mode &= ~(BL0942_MODE_RMS_800MS | BL0942_MODE_CF_CNT_CLR | BL0942_MODE_AC_60HZ);
    if (hz60) s_expected_mode |= BL0942_MODE_AC_60HZ;
    bl0942_write_reg(BL0942_REG_MODE, s_expected_mode);
    if (PT_PIN_CF1 >= 0) {
        float trip = PT_OVERCURRENT_DA / 10.0f * CONFIG_PT_CF1_TRIP_PERCENT / 100.0f;
        bl0942_write_reg(BL0942_REG_I_FAST_RMS_TH, bl0942_fast_rms_threshold(trip, &COEF));
        bl0942_write_reg(BL0942_REG_OT_FUNX, (0x24u & ~0x03u) | BL0942_OT_CF1_OC);
    }
    bl0942_write_reg(BL0942_REG_USR_WRPROT, 0x00);
    uint32_t mode = 0;
    err = bl0942_read_reg(BL0942_REG_MODE, &mode);
    if (err == ESP_OK && (mode & 0x3FF) != s_expected_mode) err = ESP_ERR_INVALID_RESPONSE;
    ESP_LOGI(TAG, "configured: mode 0x%03lx (%s), %s", (unsigned long)mode, hz60 ? "60 Hz" : "50 Hz", esp_err_to_name(err));
    return err;
}

static void trip(const char *why)
{
    if (!s_overcurrent && relay_get()) {
        ESP_LOGW(TAG, "over-current (%s): opening relay", why);
        s_overcurrent = true;
        relay_set(false, "overcurrent"); // relay task also persists OFF to NVS
    }
}

static void on_relay(bool on, void *ctx)
{
    if (on) s_overcurrent = false; // a manual close clears the latch
}

static void publish(const pt_sample_t *s)
{
    xSemaphoreTake(s_lock, portMAX_DELAY);
    s_latest = *s;
    s_have_latest = true;
    xSemaphoreGive(s_lock);
    for (int k = 0; k < s_nsubs; k++) s_subs[k].cb(s, s_subs[k].ctx);
}

static void meter_task(void *arg)
{
    oc_detector_t oc;
    oc_init(&oc, PT_OVERCURRENT_DA);
    double saved_wh = s_energy.wh;
    int64_t saved_at = esp_timer_get_time();
    uint32_t fails = 0, seq = 0, n = 0;
    bool configured = configure_chip() == ESP_OK;
    TickType_t last = xTaskGetTickCount();

    for (;;) {
        // Sleep until the next period, but wake early on a CF1 over-current edge.
        TickType_t elapsed = xTaskGetTickCount() - last;
        TickType_t period = pdMS_TO_TICKS(METER_PERIOD_MS);
        if (elapsed < period && ulTaskNotifyTake(pdTRUE, period - elapsed)) {
            int64_t since_close = esp_timer_get_time() - relay_last_close_us();
            if (since_close > (int64_t)CONFIG_PT_CF1_BLANK_MS * 1000 && gpio_get_level(PT_PIN_CF1)) trip("CF1");
            continue;
        }
        last = xTaskGetTickCount();

        if (s_reset_energy) {
            s_reset_energy = false;
            energy_set(&s_energy, 0.0);
            settings_save_energy_wh(0.0);
            saved_wh = 0.0;
        }

        pt_sample_t s = {0};
        bl0942_raw_t raw;
        esp_err_t err = configured ? bl0942_read_all(&raw) : ESP_ERR_INVALID_STATE;
        if (err == ESP_OK) {
            fails = 0;
            s_good_reads++;
            bl0942_values_t v;
            bl0942_convert(&raw, &COEF, &v);
            meter_derive(&v, &s);
            energy_feed(&s_energy, raw.cf_cnt, COEF.j_per_cf);
            if (oc_feed(&oc, s.i)) trip("RMS");
            s.valid = true;
        } else {
            fails++;
            if (fails == 3) ESP_LOGW(TAG, "BL0942 not responding (%s)", esp_err_to_name(err));
            if (fails % REINIT_AFTER_FAILS == 0) configured = configure_chip() == ESP_OK;
            s.valid = false;
        }

        // A brown-out of the BL0942 alone resets its registers: check MODE now and then.
        if (configured && ++n % CHECK_MODE_EVERY == 0) {
            uint32_t mode;
            if (bl0942_read_reg(BL0942_REG_MODE, &mode) == ESP_OK && (mode & 0x3FF) != s_expected_mode) {
                ESP_LOGW(TAG, "BL0942 lost its configuration, reconfiguring");
                configured = configure_chip() == ESP_OK;
            }
        }

        int64_t now = esp_timer_get_time();
        if (fabs(s_energy.wh - saved_wh) >= SAVE_WH_STEP ||
            (s_energy.wh != saved_wh && now - saved_at > SAVE_INTERVAL_US)) {
            settings_save_energy_wh(s_energy.wh);
            saved_wh = s_energy.wh;
            saved_at = now;
        }

        s.seq = ++seq;
        s.uptime_ms = (uint64_t)(now / 1000);
        s.wh = s_energy.wh;
        s.relay_on = relay_get();
        s.overcurrent = s_overcurrent;
        float t = 0;
        s.temp_c = (s_tsens && temperature_sensor_get_celsius(s_tsens, &t) == ESP_OK) ? t : NAN;
        publish(&s);
    }
}

esp_err_t meter_start(void)
{
    s_lock = xSemaphoreCreateMutex();
    energy_init(&s_energy, settings_energy_wh());
    relay_add_callback(on_relay, NULL);

    temperature_sensor_config_t tcfg = TEMPERATURE_SENSOR_CONFIG_DEFAULT(-10, 80);
    if (temperature_sensor_install(&tcfg, &s_tsens) == ESP_OK) temperature_sensor_enable(s_tsens);
    else s_tsens = NULL;

    esp_err_t err = bl0942_init();
    if (err != ESP_OK) ESP_LOGE(TAG, "BL0942 transport init failed: %s", esp_err_to_name(err));

    if (xTaskCreate(meter_task, "meter", 4096, NULL, 8, &s_task) != pdPASS) return ESP_ERR_NO_MEM;

#if CONFIG_PT_PIN_CF1 >= 0
    {
        gpio_config_t io = {
            .pin_bit_mask = 1ULL << PT_PIN_CF1,
            .mode = GPIO_MODE_INPUT,
            .pull_down_en = GPIO_PULLDOWN_ENABLE,
            .intr_type = GPIO_INTR_POSEDGE,
        };
        gpio_config(&io);
        gpio_install_isr_service(0);
        gpio_isr_handler_add(PT_PIN_CF1, cf1_isr, NULL);
    }
#endif
    return ESP_OK;
}

bool meter_latest(pt_sample_t *out)
{
    xSemaphoreTake(s_lock, portMAX_DELAY);
    bool ok = s_have_latest;
    if (ok) *out = s_latest;
    xSemaphoreGive(s_lock);
    return ok;
}

void meter_subscribe(meter_cb_t cb, void *ctx)
{
    if (s_nsubs < MAX_SUBS) {
        s_subs[s_nsubs].cb = cb;
        s_subs[s_nsubs].ctx = ctx;
        s_nsubs++;
    }
}

esp_err_t meter_reset_energy(void)
{
    s_reset_energy = true;
    return ESP_OK;
}

uint32_t meter_good_reads(void) { return s_good_reads; }
