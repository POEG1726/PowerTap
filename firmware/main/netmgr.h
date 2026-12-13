// Wi-Fi station, mDNS and the provisioning/normal mode switch.
#pragma once

#include <stdbool.h>
#include "esp_err.h"

typedef enum { PT_MODE_NORMAL, PT_MODE_PROVISIONING } pt_mode_t;

esp_err_t netmgr_wifi_init(void);   // netif, event loop, Wi-Fi driver (both modes)
bool netmgr_has_credentials(void);
pt_mode_t netmgr_boot_mode(void);   // provisioning if no credentials or a request is pending
esp_err_t netmgr_start_sta(void);   // normal mode: connect, reconnect with back-off, mDNS
void netmgr_enter_provisioning(void); // sets the NVS request flag and restarts
bool netmgr_has_ip(void);
void netmgr_ip_str(char out[16]);
int netmgr_rssi(void);              // 0 when not connected
void netmgr_mac_str(char out[18]);
void netmgr_ble_mac_str(char out[18]);
