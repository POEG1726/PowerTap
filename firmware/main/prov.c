#include <stdio.h>
#include <string.h>
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "esp_app_desc.h"
#include "esp_event.h"
#include "esp_log.h"
#include "esp_mac.h"
#include "esp_system.h"
#include "esp_timer.h"
#include "esp_wifi.h"
#include "wifi_provisioning/manager.h"
#include "wifi_provisioning/scheme_ble.h"
#include "sdkconfig.h"
#include "netmgr.h"
#include "prov.h"
#include "settings.h"

static const char *TAG = "prov";
#define RESTART_AFTER_SUCCESS_US (5 * 1000 * 1000) // let the client read "connected"

static esp_timer_handle_t s_timer;

static void restart_cb(void *arg)
{
    ESP_LOGI(TAG, "%s", (const char *)arg);
    esp_restart();
}

static void on_event(void *arg, esp_event_base_t base, int32_t id, void *data)
{
    if (base == WIFI_PROV_EVENT) {
        switch (id) {
        case WIFI_PROV_CRED_RECV:
            ESP_LOGI(TAG, "credentials received for \"%s\"", (const char *)((wifi_sta_config_t *)data)->ssid);
            break;
        case WIFI_PROV_CRED_FAIL: {
            wifi_prov_sta_fail_reason_t *r = data;
            ESP_LOGW(TAG, "connection failed: %s", *r == WIFI_PROV_STA_AUTH_ERROR ? "auth error" : "AP not found");
            wifi_prov_mgr_reset_sm_state_on_failure(); // allow another attempt in the same session
            break;
        }
        case WIFI_PROV_CRED_SUCCESS:
            ESP_LOGI(TAG, "provisioned");
            settings_set_prov_requested(false);
            if (s_timer) {
                esp_timer_stop(s_timer);
                esp_timer_delete(s_timer);
                s_timer = NULL;
            }
            {
                const esp_timer_create_args_t t = {.callback = restart_cb, .arg = "restarting into normal mode", .name = "prov_done"};
                esp_timer_create(&t, &s_timer);
                esp_timer_start_once(s_timer, RESTART_AFTER_SUCCESS_US);
            }
            break;
        default:
            break;
        }
    }
}

// Custom endpoint "powertap-info": lets the PC learn the device identity before it leaves
// provisioning mode. Request payload is ignored.
static esp_err_t info_handler(uint32_t session_id, const uint8_t *inbuf, ssize_t inlen,
                              uint8_t **outbuf, ssize_t *outlen, void *priv)
{
    char mac[18], ble[18], buf[160];
    netmgr_mac_str(mac);
    netmgr_ble_mac_str(ble);
    int n = snprintf(buf, sizeof buf, "{\"mac\":\"%s\",\"ble\":\"%s\",\"host\":\"%s\",\"fw\":\"%s\"}",
                     mac, ble, CONFIG_PT_HOSTNAME, esp_app_get_description()->version);
    *outbuf = (uint8_t *)strndup(buf, (size_t)n); // freed by protocomm
    if (!*outbuf) return ESP_ERR_NO_MEM;
    *outlen = n;
    return ESP_OK;
}

esp_err_t prov_run(void)
{
    bool had_credentials = netmgr_has_credentials();
    ESP_ERROR_CHECK(esp_event_handler_register(WIFI_PROV_EVENT, ESP_EVENT_ANY_ID, on_event, NULL));

    wifi_prov_mgr_config_t cfg = {
        .scheme = wifi_prov_scheme_ble,
        .scheme_event_handler = WIFI_PROV_SCHEME_BLE_EVENT_HANDLER_FREE_BTDM,
        .wifi_prov_conn_cfg = {.wifi_conn_attempts = 3}, // the manager retries by itself
    };
    ESP_ERROR_CHECK(wifi_prov_mgr_init(cfg));
    ESP_ERROR_CHECK(wifi_prov_mgr_disable_auto_stop(1000)); // we restart ourselves after success

    uint8_t mac[6];
    esp_read_mac(mac, ESP_MAC_WIFI_STA);
    char name[16];
    snprintf(name, sizeof name, "PowerTap-%02X%02X", mac[4], mac[5]);

    wifi_prov_mgr_endpoint_create("powertap-info");
    ESP_ERROR_CHECK(wifi_prov_mgr_start_provisioning(WIFI_PROV_SECURITY_0, NULL, name, NULL));
    wifi_prov_mgr_endpoint_register("powertap-info", info_handler, NULL);
    ESP_LOGI(TAG, "provisioning as \"%s\" (security 0)%s", name, had_credentials ? ", old credentials kept" : "");

    if (had_credentials) {
        // Don't strand the device if the long press / request was a mistake.
        const esp_timer_create_args_t t = {.callback = restart_cb, .arg = "provisioning timed out, back to normal mode", .name = "prov_to"};
        ESP_ERROR_CHECK(esp_timer_create(&t, &s_timer));
        settings_set_prov_requested(false); // a restart for any reason returns to normal mode
        ESP_ERROR_CHECK(esp_timer_start_once(s_timer, (uint64_t)CONFIG_PT_PROV_TIMEOUT_S * 1000000));
    }
    return ESP_OK;
}
