// LAN interface (normal mode): REST, WebSocket push, embedded web page, OTA upload.
// No authentication and no TLS, by user decision (design doc §5.6).
#pragma once
#include "esp_err.h"
esp_err_t api_http_start(void);
// Fills the /api/info JSON (also used by the BLE Info characteristic). Returns length or -1.
int api_info_json(char *buf, size_t n);
