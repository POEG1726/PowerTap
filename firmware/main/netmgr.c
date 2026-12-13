#include <string.h>
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "esp_app_desc.h"
#include "esp_event.h"
#include "esp_log.h"
#include "esp_mac.h"
#include "esp_netif.h"
#include "esp_system.h"
#include "esp_timer.h"
#include "esp_wifi.h"
#include "mdns.h"
#include "sdkconfig.h"
#include "netmgr.h"
#include "settings.h"

static const char *TAG = "net";

static esp_netif_t *s_sta;
static volatile bool s_has_ip;
static esp_timer_handle_t s_retry;
static uint32_t s_backoff_ms = 1000;
static bool s_normal;

esp_err_t netmgr_wifi_init(void)
{
    ESP_ERROR_CHECK(esp_netif_init());
    ESP_ERROR_CHECK(esp_event_loop_create_default());
    s_sta = esp_netif_create_default_wifi_sta();
    wifi_init_config_t cfg = WIFI_INIT_CONFIG_DEFAULT();
    return esp_wifi_init(&cfg);
}

bool netmgr_has_credentials(void)
{
    wifi_config_t c = {0};
    return esp_wifi_get_config(WIFI_IF_STA, &c) == ESP_OK && c.sta.ssid[0] != 0;
}

pt_mode_t netmgr_boot_mode(void)
{
    if (!netmgr_has_credentials()) return PT_MODE_PROVISIONING;
    return settings_prov_requested() ? PT_MODE_PROVISIONING : PT_MODE_NORMAL;
}

static void restart_task(void *arg)
{
    vTaskDelay(pdMS_TO_TICKS(500)); // let the HTTP/BLE reply go out first
    esp_restart();
}

void netmgr_enter_provisioning(void)
{
    settings_set_prov_requested(true);
    ESP_LOGW(TAG, "restarting into provisioning mode");
    // Restart from a separate task: callers include the BLE host task, which must not block.
    if (xTaskCreate(restart_task, "prov_restart", 2048, NULL, 5, NULL) != pdPASS) esp_restart();
}

static void retry_cb(void *arg) { esp_wifi_connect(); }

static void on_event(void *arg, esp_event_base_t base, int32_t id, void *data)
{
    if (base == WIFI_EVENT && id == WIFI_EVENT_STA_START) {
        esp_wifi_connect();
    } else if (base == WIFI_EVENT && id == WIFI_EVENT_STA_DISCONNECTED) {
        s_has_ip = false;
        wifi_event_sta_disconnected_t *d = data;
        ESP_LOGW(TAG, "disconnected (reason %d), retry in %lu ms", d->reason, (unsigned long)s_backoff_ms);
        esp_timer_start_once(s_retry, (uint64_t)s_backoff_ms * 1000);
        s_backoff_ms = s_backoff_ms * 2 > 30000 ? 30000 : s_backoff_ms * 2;
    } else if (base == IP_EVENT && id == IP_EVENT_STA_GOT_IP) {
        ip_event_got_ip_t *e = data;
        ESP_LOGI(TAG, "got IP " IPSTR, IP2STR(&e->ip_info.ip));
        s_has_ip = true;
        s_backoff_ms = 1000;
    }
}

static void start_mdns(void)
{
    if (mdns_init() != ESP_OK) return;
    mdns_hostname_set(CONFIG_PT_HOSTNAME);
    mdns_instance_name_set("PowerTap");
    char mac[18], ble[18];
    netmgr_mac_str(mac);
    netmgr_ble_mac_str(ble);
    mdns_txt_item_t txt[] = {
        {"mac", mac},
        {"ble", ble},
        {"fw", esp_app_get_description()->version},
    };
    mdns_service_add(NULL, "_powertap", "_tcp", 80, txt, sizeof txt / sizeof txt[0]);
    mdns_service_add(NULL, "_http", "_tcp", 80, NULL, 0);
}

esp_err_t netmgr_start_sta(void)
{
    s_normal = true;
    const esp_timer_create_args_t t = {.callback = retry_cb, .name = "wifi_retry"};
    ESP_ERROR_CHECK(esp_timer_create(&t, &s_retry));
    ESP_ERROR_CHECK(esp_event_handler_register(WIFI_EVENT, ESP_EVENT_ANY_ID, on_event, NULL));
    ESP_ERROR_CHECK(esp_event_handler_register(IP_EVENT, IP_EVENT_STA_GOT_IP, on_event, NULL));
    esp_netif_set_hostname(s_sta, CONFIG_PT_HOSTNAME);
    ESP_ERROR_CHECK(esp_wifi_set_mode(WIFI_MODE_STA));
    ESP_ERROR_CHECK(esp_wifi_start());
    // Modem sleep between DTIM beacons: the main Wi-Fi power saving that keeps BLE coexistence.
    esp_wifi_set_ps(WIFI_PS_MIN_MODEM);
    start_mdns();
    return ESP_OK;
}

bool netmgr_has_ip(void) { return s_has_ip; }

void netmgr_ip_str(char out[16])
{
    esp_netif_ip_info_t ip = {0};
    if (s_sta && s_has_ip && esp_netif_get_ip_info(s_sta, &ip) == ESP_OK) {
        snprintf(out, 16, IPSTR, IP2STR(&ip.ip));
    } else {
        out[0] = 0;
    }
}

int netmgr_rssi(void)
{
    wifi_ap_record_t ap;
    if (!s_normal || !s_has_ip || esp_wifi_sta_get_ap_info(&ap) != ESP_OK) return 0;
    return ap.rssi;
}

static void mac_str(esp_mac_type_t type, char out[18])
{
    uint8_t m[6] = {0};
    esp_read_mac(m, type);
    snprintf(out, 18, "%02X:%02X:%02X:%02X:%02X:%02X", m[0], m[1], m[2], m[3], m[4], m[5]);
}

void netmgr_mac_str(char out[18]) { mac_str(ESP_MAC_WIFI_STA, out); }
void netmgr_ble_mac_str(char out[18]) { mac_str(ESP_MAC_BT, out); }
