#include "bl0942_proto.h"

#define CMD_READ  0x58u
#define CMD_WRITE 0xA8u

static uint32_t le24(const uint8_t *p) { return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16); }

uint8_t bl0942_checksum(const uint8_t *bytes, size_t n)
{
    uint32_t sum = 0;
    for (size_t k = 0; k < n; k++) sum += bytes[k];
    return (uint8_t)~(sum & 0xFFu);
}

int32_t bl0942_sign_extend24(uint32_t v)
{
    v &= 0xFFFFFFu;
    return (v & 0x800000u) ? (int32_t)(v | 0xFF000000u) : (int32_t)v;
}

void bl0942_build_read(uint8_t addr, uint8_t reg, uint8_t out[2])
{
    out[0] = (uint8_t)(CMD_READ | (addr & 0x03u));
    out[1] = reg;
}

void bl0942_build_write(uint8_t addr, uint8_t reg, uint32_t val, uint8_t out[6])
{
    out[0] = (uint8_t)(CMD_WRITE | (addr & 0x03u));
    out[1] = reg;
    out[2] = (uint8_t)(val & 0xFFu);
    out[3] = (uint8_t)((val >> 8) & 0xFFu);
    out[4] = (uint8_t)((val >> 16) & 0xFFu);
    out[5] = bl0942_checksum(out, 5);
}

bool bl0942_parse_reg(uint8_t addr, uint8_t reg, const uint8_t resp[4], uint32_t *val)
{
    uint8_t buf[5] = {(uint8_t)(CMD_READ | (addr & 0x03u)), reg, resp[0], resp[1], resp[2]};
    if (bl0942_checksum(buf, sizeof buf) != resp[3]) return false;
    *val = le24(resp);
    return true;
}

bool bl0942_parse_packet(uint8_t addr, const uint8_t pkt[BL0942_PACKET_LEN], bl0942_raw_t *out)
{
    if (pkt[0] != 0x55u) return false;
    uint32_t sum = CMD_READ | (addr & 0x03u);
    for (int k = 0; k < BL0942_PACKET_LEN - 1; k++) sum += pkt[k];
    if ((uint8_t)~(sum & 0xFFu) != pkt[BL0942_PACKET_LEN - 1]) return false;

    out->i_rms = le24(&pkt[1]);
    out->v_rms = le24(&pkt[4]);
    out->i_fast_rms = le24(&pkt[7]);
    out->watt = bl0942_sign_extend24(le24(&pkt[10]));
    out->cf_cnt = le24(&pkt[13]);
    out->freq = (uint16_t)(le24(&pkt[16]) & 0xFFFFu);
    out->status = (uint16_t)(le24(&pkt[19]) & 0x3FFu);
    return true;
}

void bl0942_convert(const bl0942_raw_t *raw, const bl0942_coef_t *c, bl0942_values_t *out)
{
    out->v = (float)raw->v_rms / c->v_lsb_per_unit;
    out->i = (float)raw->i_rms / c->i_lsb_per_unit;
    out->i_fast = (float)raw->i_fast_rms / c->i_lsb_per_unit;
    out->p = (float)raw->watt / c->p_lsb_per_unit;
    // Datasheet 2.8: f = 2 * fs / FREQ with fs = 500 kHz (FREQ default 0x4E20 = 50 Hz).
    out->hz = raw->freq ? 1000000.0f / (float)raw->freq : 0.0f;
    out->status = raw->status;
}

uint16_t bl0942_fast_rms_threshold(float amps, const bl0942_coef_t *c)
{
    float reg = amps * c->i_lsb_per_unit / 256.0f;
    if (reg >= 65535.0f) return 0xFFFFu;
    if (reg <= 0.0f) return 0;
    return (uint16_t)reg;
}
