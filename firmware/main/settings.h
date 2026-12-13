// Persistent settings in NVS namespace "pt". Keys are only ever added, never renamed or
// re-typed, so a rolled-back older firmware can still read what a newer one wrote.
#pragma once

#include <stdbool.h>
#include "esp_err.h"
#include "relay_logic.h"

esp_err_t settings_init(void);  // nvs_flash_init (erases on version mismatch)
pt_power_on_t settings_power_on(void);
void settings_set_power_on(pt_power_on_t p);
bool settings_relay(void);
void settings_save_relay(bool on);
double settings_energy_wh(void);
void settings_save_energy_wh(double wh);
bool settings_prov_requested(void);
void settings_set_prov_requested(bool req);
