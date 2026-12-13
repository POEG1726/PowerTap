// BL0942 wire protocol and unit conversion (pure C, no ESP-IDF dependency).
// Source: BL0942 datasheet V1.04, docs/datasheets/BL0942_V1.04_EN.pdf.
#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

// Register addresses (datasheet 1.5)
#define BL0942_REG_I_WAVE        0x01
#define BL0942_REG_V_WAVE        0x02
#define BL0942_REG_I_RMS         0x03
#define BL0942_REG_V_RMS         0x04
#define BL0942_REG_I_FAST_RMS    0x05
#define BL0942_REG_WATT          0x06
#define BL0942_REG_CF_CNT        0x07
#define BL0942_REG_FREQ          0x08
#define BL0942_REG_STATUS        0x09
#define BL0942_REG_I_RMSOS       0x12
#define BL0942_REG_WA_CREEP      0x14
#define BL0942_REG_I_FAST_RMS_TH 0x15
#define BL0942_REG_I_FAST_RMS_CYC 0x16
#define BL0942_REG_FREQ_CYC      0x17
#define BL0942_REG_OT_FUNX       0x18
#define BL0942_REG_MODE          0x19
#define BL0942_REG_GAIN_CR       0x1A
#define BL0942_REG_SOFT_RESET    0x1C
#define BL0942_REG_USR_WRPROT    0x1D

#define BL0942_CMD_PACKET        0xAA  // "read full electrical parameter packet"
#define BL0942_PACKET_LEN        23    // 0x55 head + 7 x 24-bit + checksum

// MODE bits
#define BL0942_MODE_CF_EN          (1u << 2)
#define BL0942_MODE_RMS_800MS      (1u << 3)
#define BL0942_MODE_AC_60HZ        (1u << 5)
#define BL0942_MODE_CF_CNT_CLR     (1u << 6)
#define BL0942_MODE_CF_CNT_ABS     (1u << 7)
#define BL0942_MODE_DEFAULT        0x87u

// OT_FUNX: CF1 output selection, bits [1:0]
#define BL0942_OT_CF1_OC           0x01u

// STATUS bits
#define BL0942_STATUS_CF_REVP      (1u << 0)
#define BL0942_STATUS_CREEP        (1u << 1)

typedef struct {
    float v_lsb_per_unit;   // LSB per volt
    float i_lsb_per_unit;   // LSB per ampere
    float p_lsb_per_unit;   // LSB per watt
    float j_per_cf;         // joule per CF pulse
} bl0942_coef_t;

typedef struct {
    uint32_t i_rms, v_rms, i_fast_rms;
    int32_t watt;           // sign-extended from 24 bits
    uint32_t cf_cnt;        // 24 bits
    uint16_t freq;
    uint16_t status;
} bl0942_raw_t;

typedef struct {
    float v, i, i_fast, p, hz;
    uint16_t status;
} bl0942_values_t;

// ~(sum of bytes & 0xFF)
uint8_t bl0942_checksum(const uint8_t *bytes, size_t n);
// Read request: {0x58 | addr, reg}
void bl0942_build_read(uint8_t addr, uint8_t reg, uint8_t out[2]);
// Write frame: {0xA8 | addr, reg, d[7:0], d[15:8], d[23:16], checksum}
void bl0942_build_write(uint8_t addr, uint8_t reg, uint32_t val, uint8_t out[6]);
// Response to a single-register read: {d[7:0], d[15:8], d[23:16], checksum}
bool bl0942_parse_reg(uint8_t addr, uint8_t reg, const uint8_t resp[4], uint32_t *val);
// Full packet (response to {0x58|addr, 0xAA}).
bool bl0942_parse_packet(uint8_t addr, const uint8_t pkt[BL0942_PACKET_LEN], bl0942_raw_t *out);
void bl0942_convert(const bl0942_raw_t *raw, const bl0942_coef_t *c, bl0942_values_t *out);
// I_FAST_RMS_TH value for a trip current: compared with I_FAST_RMS[23:8].
uint16_t bl0942_fast_rms_threshold(float amps, const bl0942_coef_t *c);
int32_t bl0942_sign_extend24(uint32_t v);

#ifdef __cplusplus
}
#endif
