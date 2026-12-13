// Normal-mode BLE GATT service: measurement notifications, relay control, commands, info.
// UUIDs: service 8f1a0001-5f5e-4c2a-9b1e-50574e544150; characteristics differ only in the
// 16 bits after "8f1a": Sample 0002, Relay 0003, Command 0004, Info 0005. No pairing.
#pragma once
#include "esp_err.h"
esp_err_t ble_svc_start(void);
