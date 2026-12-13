// The single board button: short press toggles the relay; holding it 10 s requests
// provisioning mode (old Wi-Fi credentials are kept until new ones succeed).
#pragma once
#include "esp_err.h"
esp_err_t button_start(void);
