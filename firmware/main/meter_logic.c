#include <math.h>
#include "meter_logic.h"

#define PF_MIN_VA 0.5f

void meter_derive(const bl0942_values_t *in, pt_sample_t *out)
{
    out->v = in->v;
    out->i = in->i;
    out->i_fast = in->i_fast;
    out->reverse = in->p < 0.0f;
    out->p = fabsf(in->p);
    out->s = in->v * in->i;
    if (out->s < PF_MIN_VA) {
        out->pf = 0.0f;
    } else {
        float pf = out->p / out->s;
        out->pf = pf > 1.0f ? 1.0f : pf; // P and S come from different filters; clamp rounding
    }
    out->hz = in->hz;
    out->status = in->status;
    out->creep = (in->status & BL0942_STATUS_CREEP) != 0;
}

void oc_init(oc_detector_t *d, uint16_t limit_da)
{
    d->over_count = 0;
    d->limit_da = limit_da;
}

bool oc_feed(oc_detector_t *d, float amps)
{
    if (fabsf(amps) * 10.0f > (float)d->limit_da) {
        if (d->over_count < 255) d->over_count++;
    } else {
        d->over_count = 0;
    }
    return d->over_count >= 2;
}
