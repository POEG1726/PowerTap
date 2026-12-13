#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "driver/gpio.h"
#include "esp_log.h"
#include "board.h"
#include "button.h"
#include "netmgr.h"
#include "relay.h"

static const char *TAG = "button";

#define POLL_MS 20
#define DEBOUNCE_MS 40
#define SHORT_MAX_MS 2000
#define LONG_MS 10000

static void button_task(void *arg)
{
    bool stable = false;   // pressed?
    uint32_t change_ms = 0, held_ms = 0;
    bool long_fired = false;
    for (;;) {
        vTaskDelay(pdMS_TO_TICKS(POLL_MS));
        bool raw = gpio_get_level(PT_PIN_BUTTON) == 0;
        if (raw != stable) {
            change_ms += POLL_MS;
            if (change_ms < DEBOUNCE_MS) continue;
            stable = raw;
            change_ms = 0;
            if (stable) {
                held_ms = 0;
                long_fired = false;
            } else if (!long_fired && held_ms <= SHORT_MAX_MS) {
                relay_toggle("button");
            }
            continue;
        }
        change_ms = 0;
        if (stable) {
            held_ms += POLL_MS;
            if (!long_fired && held_ms >= LONG_MS) {
                long_fired = true;
                ESP_LOGW(TAG, "long press: entering provisioning mode");
                netmgr_enter_provisioning();
            }
        }
    }
}

esp_err_t button_start(void)
{
    if (PT_PIN_BUTTON < 0) return ESP_OK;
    gpio_config_t io = {
        .pin_bit_mask = 1ULL << PT_PIN_BUTTON,
        .mode = GPIO_MODE_INPUT,
        .pull_up_en = GPIO_PULLUP_ENABLE,
    };
    gpio_config(&io);
    return xTaskCreate(button_task, "button", 2560, NULL, 5, NULL) == pdPASS ? ESP_OK : ESP_ERR_NO_MEM;
}
