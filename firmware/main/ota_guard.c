#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "esp_log.h"
#include "esp_ota_ops.h"
#include "esp_system.h"
#include "esp_timer.h"
#include "sdkconfig.h"
#include "meter.h"
#include "netmgr.h"
#include "ota_guard.h"

static const char *TAG = "ota_guard";
static volatile bool s_lan_request;
static volatile int s_state; // 0 unknown, 1 pending, 2 valid

void ota_guard_note_lan_request(void) { s_lan_request = true; }

const char *ota_guard_state(void)
{
    return s_state == 2 ? "valid" : s_state == 1 ? "pending" : "unknown";
}

static void guard_task(void *arg)
{
    int64_t deadline = esp_timer_get_time() + (int64_t)CONFIG_PT_OTA_CONFIRM_TIMEOUT_S * 1000000;
    for (;;) {
        vTaskDelay(pdMS_TO_TICKS(1000));
        if (meter_good_reads() >= 3 && netmgr_has_ip() && s_lan_request) {
            esp_err_t err = esp_ota_mark_app_valid_cancel_rollback();
            ESP_LOGI(TAG, "self-test passed, image confirmed (%s)", esp_err_to_name(err));
            s_state = 2;
            vTaskDelete(NULL);
        }
        if (esp_timer_get_time() > deadline) {
            ESP_LOGE(TAG, "self-test not passed in time (bl0942 %lu, ip %d, lan %d): rolling back",
                     (unsigned long)meter_good_reads(), netmgr_has_ip(), s_lan_request);
            esp_ota_mark_app_invalid_rollback_and_reboot();
            esp_restart(); // only reached if there is nothing to roll back to
        }
    }
}

void ota_guard_start(void)
{
    esp_ota_img_states_t st;
    const esp_partition_t *running = esp_ota_get_running_partition();
    if (esp_ota_get_state_partition(running, &st) == ESP_OK && st == ESP_OTA_IMG_PENDING_VERIFY) {
        ESP_LOGW(TAG, "new image pending verification (timeout %d s)", CONFIG_PT_OTA_CONFIRM_TIMEOUT_S);
        s_state = 1;
        xTaskCreate(guard_task, "ota_guard", 3072, NULL, 4, NULL);
    } else {
        s_state = 2;
    }
}
