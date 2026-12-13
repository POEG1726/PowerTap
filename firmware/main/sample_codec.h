// Wire encodings of a measurement sample (pure C):
//  - JSON for /api/state and the /ws push (design doc §7.3)
//  - 56-byte little-endian struct for the BLE Sample characteristic (design doc §7.2)
#pragma once

#include <stddef.h>
#include <stdint.h>
#include "meter_logic.h"

#ifdef __cplusplus
extern "C" {
#endif

#define PT_BLE_SAMPLE_LEN 56
#define PT_BLE_SAMPLE_VER 1

// BLE flags byte (offset 1)
#define PT_SF_VALID       0x01
#define PT_SF_RELAY       0x02
#define PT_SF_OVERCURRENT 0x04
#define PT_SF_CREEP       0x08
#define PT_SF_REVERSE     0x10

// Returns the length written (without NUL), or -1 if the buffer is too small.
int sample_to_json(const pt_sample_t *s, int rssi, char *buf, size_t n);
// Offsets: ver 0, flags 1, rsv 2, seq 4, uptime_s 8, V 12, I 16, I_fast 20, P 24, S 28,
// PF 32, Hz 36, Wh 40 (f64), temp 48, rssi 52 (i8), status_lo 53, rsv 54..55.
void sample_to_ble(const pt_sample_t *s, int8_t rssi, uint8_t out[PT_BLE_SAMPLE_LEN]);

#ifdef __cplusplus
}
#endif
