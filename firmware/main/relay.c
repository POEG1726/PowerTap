#include "freertos/FreeRTOS.h"
#include "freertos/queue.h"
#include "freertos/task.h"
#include "driver/gpio.h"
#include "esp_log.h"
#include "esp_timer.h"
#include "sdkconfig.h"
#include "board.h"
#include "relay.h"
#include "settings.h"

static const char *TAG = "relay";

#ifdef CONFIG_PT_RELAY_SWAP_POLARITY
#define SWAP true
#else
#define SWAP false
#endif

#define MAX_CB 4

static QueueHandle_t s_queue;
static volatile bool s_state;
static volatile bool s_busy;
static volatile int64_t s_last_close_us;
static struct { relay_cb_t cb; void *ctx; } s_cbs[MAX_CB];
static int s_ncb;

static void apply(const relay_step_t *st)
{
    // Lower first, raise second: even between the two calls both inputs are never high.
    if (!st->in1) gpio_set_level(PT_PIN_RELAY_IN1, 0);
    if (!st->in2) gpio_set_level(PT_PIN_RELAY_IN2, 0);
    if (st->in1) gpio_set_level(PT_PIN_RELAY_IN1, 1);
    if (st->in2) gpio_set_level(PT_PIN_RELAY_IN2, 1);
}

static void relay_task(void *arg)
{
    bool target;
    for (;;) {
        xQueueReceive(s_queue, &target, portMAX_DELAY);
        relay_step_t steps[RELAY_PLAN_MAX];
        int n = relay_plan(target, SWAP, steps);
        s_busy = true;
        for (int k = 0; k < n; k++) {
            apply(&steps[k]);
            if (steps[k].hold_ms) vTaskDelay(pdMS_TO_TICKS(steps[k].hold_ms));
        }
        s_busy = false;
        bool changed = s_state != target;
        s_state = target;
        if (target) s_last_close_us = esp_timer_get_time();
        settings_save_relay(target);
        ESP_LOGI(TAG, "relay %s", target ? "ON" : "OFF");
        if (changed) {
            for (int k = 0; k < s_ncb; k++) s_cbs[k].cb(target, s_cbs[k].ctx);
        }
    }
}

esp_err_t relay_init(pt_power_on_t policy, bool saved_state)
{
    // Output latch low before enabling the driver: no glitch high on either input.
    gpio_set_level(PT_PIN_RELAY_IN1, 0);
    gpio_set_level(PT_PIN_RELAY_IN2, 0);
    gpio_config_t io = {
        .pin_bit_mask = (1ULL << PT_PIN_RELAY_IN1) | (1ULL << PT_PIN_RELAY_IN2),
        .mode = GPIO_MODE_OUTPUT,
        .pull_down_en = GPIO_PULLDOWN_ENABLE,
    };
    ESP_ERROR_CHECK(gpio_config(&io));
    gpio_set_level(PT_PIN_RELAY_IN1, 0);
    gpio_set_level(PT_PIN_RELAY_IN2, 0);

    s_queue = xQueueCreate(4, sizeof(bool));
    if (!s_queue) return ESP_ERR_NO_MEM;
    if (xTaskCreate(relay_task, "relay", 3072, NULL, 10, NULL) != pdPASS) return ESP_ERR_NO_MEM;

    bool target = relay_boot_target(policy, saved_state);
    s_state = !target; // force callbacks to report the boot state
    ESP_LOGI(TAG, "power-up policy %d, saved %d -> %s", policy, saved_state, target ? "ON" : "OFF");
    return relay_set(target, "boot");
}

esp_err_t relay_set(bool on, const char *source)
{
    ESP_LOGI(TAG, "request %s from %s", on ? "ON" : "OFF", source);
    return xQueueSend(s_queue, &on, pdMS_TO_TICKS(500)) == pdTRUE ? ESP_OK : ESP_ERR_TIMEOUT;
}

esp_err_t relay_toggle(const char *source) { return relay_set(!s_state, source); }
bool relay_get(void) { return s_state; }
bool relay_busy(void) { return s_busy; }
int64_t relay_last_close_us(void) { return s_last_close_us; }

void relay_add_callback(relay_cb_t cb, void *ctx)
{
    if (s_ncb < MAX_CB) {
        s_cbs[s_ncb].cb = cb;
        s_cbs[s_ncb].ctx = ctx;
        s_ncb++;
    }
}
