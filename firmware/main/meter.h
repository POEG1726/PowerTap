// Measurement task: reads the BL0942 every 400 ms, derives sample values, accumulates
// energy (persisted to NVS) and trips the relay on over-current.
#pragma once

#include <stdbool.h>
#include <stdint.h>
#include "esp_err.h"
#include "meter_logic.h"

typedef void (*meter_cb_t)(const pt_sample_t *s, void *ctx);

#define METER_PERIOD_MS 400

esp_err_t meter_start(void);
bool meter_latest(pt_sample_t *out);           // false until the first good read
void meter_subscribe(meter_cb_t cb, void *ctx); // up to 4; called from the meter task
esp_err_t meter_reset_energy(void);
uint32_t meter_good_reads(void);
