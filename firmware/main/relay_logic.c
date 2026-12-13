#include "relay_logic.h"

int relay_plan(bool on, bool swap_polarity, relay_step_t out[RELAY_PLAN_MAX])
{
    bool set_dir = on != swap_polarity; // IN1 high = set (coil "+" positive), see peripherals.md §4.1
    out[0] = (relay_step_t){false, false, 0};
    out[1] = (relay_step_t){set_dir, !set_dir, RELAY_PULSE_MS};
    out[2] = (relay_step_t){false, false, RELAY_GAP_MS};
    return 3;
}

bool relay_boot_target(pt_power_on_t policy, bool saved_state)
{
    switch (policy) {
    case PT_POWER_ON_LAST: return saved_state;
    case PT_POWER_ON_ON: return true;
    case PT_POWER_ON_OFF:
    default: return false;
    }
}
