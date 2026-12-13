// OTA self-test and rollback guard. A freshly flashed image stays "pending verify" until it
// proves it can measure, join Wi-Fi and serve a LAN request (i.e. could accept the next OTA).
// Otherwise it restarts after CONFIG_PT_OTA_CONFIRM_TIMEOUT_S and the bootloader rolls back.
#pragma once
#include <stdbool.h>
void ota_guard_start(void);
void ota_guard_note_lan_request(void);
const char *ota_guard_state(void); // "valid", "pending", "unknown"
