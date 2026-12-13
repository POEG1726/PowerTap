// Accumulates energy from the BL0942 24-bit CF pulse counter (pure C).
#pragma once

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct {
    bool have_last;
    uint32_t last_cnt;
    double wh;
} energy_acc_t;

void energy_init(energy_acc_t *e, double wh_start);
// Feed the latest CF_CNT. Handles 24-bit wrap; a backwards jump (chip reset) only re-bases.
void energy_feed(energy_acc_t *e, uint32_t cf_cnt, float j_per_cf);
// Set the total (e.g. user reset) without losing the counter baseline.
void energy_set(energy_acc_t *e, double wh);

#ifdef __cplusplus
}
#endif
