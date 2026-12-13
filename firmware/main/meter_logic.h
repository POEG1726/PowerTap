// Derived quantities and over-current detection (pure C).
#pragma once

#include <stdbool.h>
#include <stdint.h>
#include "bl0942_proto.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef struct {
    uint32_t seq;
    uint64_t uptime_ms;
    float v, i, i_fast, p, s, pf, hz, temp_c;
    double wh;
    bool relay_on, overcurrent, creep, reverse;
    uint16_t status;
    bool valid;
} pt_sample_t;

// Fills v, i, i_fast, p (absolute value), s = v*i, pf = p/s (0 when s < 0.5 VA),
// hz, status, creep (STATUS.CREEP_F) and reverse (WATT < 0). Other fields are untouched.
void meter_derive(const bl0942_values_t *in, pt_sample_t *out);

typedef struct {
    uint8_t over_count;
    uint16_t limit_da; // 0.1 A
} oc_detector_t;

void oc_init(oc_detector_t *d, uint16_t limit_da);
// Returns true when |amps| exceeded the limit on two consecutive samples.
bool oc_feed(oc_detector_t *d, float amps);

#ifdef __cplusplus
}
#endif
