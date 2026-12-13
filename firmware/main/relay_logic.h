// Latching relay drive sequence (pure C). HF163F-L16 single-coil latching: current
// direction selects set/reset. AGENTS.md: 100 ms pulse, H-bridge inputs never both high.
#pragma once

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef enum { PT_POWER_ON_LAST = 0, PT_POWER_ON_OFF = 1, PT_POWER_ON_ON = 2 } pt_power_on_t;

#define RELAY_PULSE_MS 100
#define RELAY_GAP_MS   100
#define RELAY_PLAN_MAX 3

typedef struct {
    bool in1, in2;
    uint32_t hold_ms;
} relay_step_t;

// Steps to drive the relay to `on`: idle -> pulse (100 ms) -> idle (100 ms gap so the next
// command cannot pulse sooner). Returns the number of steps.
int relay_plan(bool on, bool swap_polarity, relay_step_t out[RELAY_PLAN_MAX]);
// Relay state to drive at power-up. Unknown policy values fall back to off.
bool relay_boot_target(pt_power_on_t policy, bool saved_state);

#ifdef __cplusplus
}
#endif
