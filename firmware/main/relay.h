// H-bridge driver for the single-coil latching relay. All commands go through one queue
// and one task, so pulses never overlap and IN1/IN2 are never high together.
#pragma once

#include <stdbool.h>
#include <stdint.h>
#include "esp_err.h"
#include "relay_logic.h"

typedef void (*relay_cb_t)(bool on, void *ctx);

// Drives both inputs low immediately, then queues the power-up target (always pulsed,
// because the relay's physical state is unknown after power-up).
esp_err_t relay_init(pt_power_on_t policy, bool saved_state);
esp_err_t relay_set(bool on, const char *source);
esp_err_t relay_toggle(const char *source);
bool relay_get(void);            // last commanded state
bool relay_busy(void);           // true while a command is executing (coil may be energised)
int64_t relay_last_close_us(void);
void relay_add_callback(relay_cb_t cb, void *ctx);  // up to 4; called from the relay task
