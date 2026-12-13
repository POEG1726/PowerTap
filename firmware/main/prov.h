// Provisioning mode: ESP-IDF wifi_provisioning over BLE, protocomm security 0.
// Compatible with tools/esp_prov and Espressif's "ESP BLE Provisioning" apps.
#pragma once
#include "esp_err.h"
esp_err_t prov_run(void);  // never returns on success (restarts into normal mode)
