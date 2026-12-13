#include "energy.h"

// A real delta is a few pulses per sample (1440 W ~ 2 pulses/s). Anything above half the
// counter range means the counter went backwards, i.e. the BL0942 was reset.
#define RESET_THRESHOLD 0x800000u

void energy_init(energy_acc_t *e, double wh_start)
{
    e->have_last = false;
    e->last_cnt = 0;
    e->wh = wh_start;
}

void energy_feed(energy_acc_t *e, uint32_t cf_cnt, float j_per_cf)
{
    cf_cnt &= 0xFFFFFFu;
    if (e->have_last) {
        uint32_t delta = (cf_cnt - e->last_cnt) & 0xFFFFFFu;
        if (delta < RESET_THRESHOLD) e->wh += (double)delta * (double)j_per_cf / 3600.0;
    }
    e->last_cnt = cf_cnt;
    e->have_last = true;
}

void energy_set(energy_acc_t *e, double wh)
{
    e->wh = wh;
}
