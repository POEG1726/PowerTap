// PowerTap firmware entry. Order matters: the relay is driven to a defined state before
// anything else (AGENTS.md), measurement and the button work in every mode.
#include "freertos/FreeRTOS.h"
#include "esp_app_desc.h"
#include "esp_log.h"
#include "esp_pm.h"
#include "sdkconfig.h"
#include "api_http.h"
#include "ble_svc.h"
#include "button.h"
#include "meter.h"
#include "netmgr.h"
#include "ota_guard.h"
#include "prov.h"
#include "relay.h"
#include "settings.h"

static const char *TAG = "main";

static void power_management(void)
{
#if CONFIG_PM_ENABLE
    // Dynamic frequency scaling: 80 MHz while busy, 40 MHz (XTAL) when idle. No automatic
    // light sleep: it would stop the BL0942 UART and BLE would need a 32 kHz crystal.
    esp_pm_config_t pm = {.max_freq_mhz = 80, .min_freq_mhz = 40, .light_sleep_enable = false};
    esp_err_t err = esp_pm_configure(&pm);
    if (err != ESP_OK) ESP_LOGW(TAG, "esp_pm_configure: %s", esp_err_to_name(err));
#endif
}

void app_main(void)
{
    ESP_LOGI(TAG, "PowerTap %s", esp_app_get_description()->version);
    ESP_ERROR_CHECK(settings_init());
    ESP_ERROR_CHECK(relay_init(settings_power_on(), settings_relay()));
    power_management();
    ESP_ERROR_CHECK(button_start());
    ESP_ERROR_CHECK(meter_start());
    ESP_ERROR_CHECK(netmgr_wifi_init());

    if (netmgr_boot_mode() == PT_MODE_PROVISIONING) {
        ESP_LOGW(TAG, "provisioning mode");
        ESP_ERROR_CHECK(prov_run());
        return;
    }
    ESP_ERROR_CHECK(netmgr_start_sta());
    ESP_ERROR_CHECK(api_http_start());
    ESP_ERROR_CHECK(ble_svc_start());
    ota_guard_start();
}
