#include <math.h>
#include "nvs.h"
#include "nvs_flash.h"
#include "esp_log.h"
#include "settings.h"

static const char *TAG = "settings";
static const char *NS = "pt";

esp_err_t settings_init(void)
{
    esp_err_t err = nvs_flash_init();
    if (err == ESP_ERR_NVS_NO_FREE_PAGES || err == ESP_ERR_NVS_NEW_VERSION_FOUND) {
        ESP_LOGW(TAG, "NVS needs erase (%s)", esp_err_to_name(err));
        ESP_ERROR_CHECK(nvs_flash_erase());
        err = nvs_flash_init();
    }
    return err;
}

static uint8_t get_u8(const char *key, uint8_t def)
{
    nvs_handle_t h;
    uint8_t v = def;
    if (nvs_open(NS, NVS_READONLY, &h) == ESP_OK) {
        nvs_get_u8(h, key, &v);
        nvs_close(h);
    }
    return v;
}

static void set_u8(const char *key, uint8_t v)
{
    nvs_handle_t h;
    if (nvs_open(NS, NVS_READWRITE, &h) != ESP_OK) return;
    uint8_t old;
    if (nvs_get_u8(h, key, &old) != ESP_OK || old != v) { // skip redundant flash writes
        nvs_set_u8(h, key, v);
        nvs_commit(h);
    }
    nvs_close(h);
}

pt_power_on_t settings_power_on(void) { return (pt_power_on_t)get_u8("pwr_on", PT_POWER_ON_LAST); }
void settings_set_power_on(pt_power_on_t p) { set_u8("pwr_on", (uint8_t)p); }
bool settings_relay(void) { return get_u8("relay", 0) != 0; }
void settings_save_relay(bool on) { set_u8("relay", on ? 1 : 0); }
bool settings_prov_requested(void) { return get_u8("prov_req", 0) != 0; }
void settings_set_prov_requested(bool req) { set_u8("prov_req", req ? 1 : 0); }

// Stored in milliwatt-hours as int64 so the type is fixed and exact.
double settings_energy_wh(void)
{
    nvs_handle_t h;
    int64_t mwh = 0;
    if (nvs_open(NS, NVS_READONLY, &h) == ESP_OK) {
        nvs_get_i64(h, "e_mwh", &mwh);
        nvs_close(h);
    }
    return (double)mwh / 1000.0;
}

void settings_save_energy_wh(double wh)
{
    nvs_handle_t h;
    if (nvs_open(NS, NVS_READWRITE, &h) != ESP_OK) return;
    nvs_set_i64(h, "e_mwh", (int64_t)llround(wh * 1000.0));
    nvs_commit(h);
    nvs_close(h);
}
