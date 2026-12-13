#include <stdio.h>
#include <string.h>
#include "sample_codec.h"

static const char *b(bool v) { return v ? "true" : "false"; }

int sample_to_json(const pt_sample_t *s, int rssi, char *buf, size_t n)
{
    int len = snprintf(buf, n,
        "{\"seq\":%lu,\"uptime_ms\":%llu,\"valid\":%s,\"v\":%.1f,\"i\":%.3f,\"i_fast\":%.3f,"
        "\"p\":%.1f,\"s\":%.1f,\"pf\":%.3f,\"hz\":%.2f,\"wh\":%.1f,\"temp\":%.1f,\"rssi\":%d,"
        "\"relay\":%s,\"oc\":%s,\"creep\":%s,\"rev\":%s,\"status\":%u}",
        (unsigned long)s->seq, (unsigned long long)s->uptime_ms, b(s->valid), s->v, s->i, s->i_fast,
        s->p, s->s, s->pf, s->hz, s->wh, s->temp_c, rssi,
        b(s->relay_on), b(s->overcurrent), b(s->creep), b(s->reverse), (unsigned)s->status);
    if (len < 0 || (size_t)len >= n) return -1;
    return len;
}

static void put_u32(uint8_t *p, uint32_t v) { p[0] = (uint8_t)v; p[1] = (uint8_t)(v >> 8); p[2] = (uint8_t)(v >> 16); p[3] = (uint8_t)(v >> 24); }
// ESP32-C3 and x86 are both little-endian with IEEE-754 floats, so memcpy gives the wire format.
static void put_f32(uint8_t *p, float v) { memcpy(p, &v, 4); }
static void put_f64(uint8_t *p, double v) { memcpy(p, &v, 8); }

void sample_to_ble(const pt_sample_t *s, int8_t rssi, uint8_t out[PT_BLE_SAMPLE_LEN])
{
    memset(out, 0, PT_BLE_SAMPLE_LEN);
    out[0] = PT_BLE_SAMPLE_VER;
    out[1] = (uint8_t)((s->valid ? PT_SF_VALID : 0) | (s->relay_on ? PT_SF_RELAY : 0) |
                       (s->overcurrent ? PT_SF_OVERCURRENT : 0) | (s->creep ? PT_SF_CREEP : 0) |
                       (s->reverse ? PT_SF_REVERSE : 0));
    put_u32(&out[4], s->seq);
    put_u32(&out[8], (uint32_t)(s->uptime_ms / 1000u));
    put_f32(&out[12], s->v);
    put_f32(&out[16], s->i);
    put_f32(&out[20], s->i_fast);
    put_f32(&out[24], s->p);
    put_f32(&out[28], s->s);
    put_f32(&out[32], s->pf);
    put_f32(&out[36], s->hz);
    put_f64(&out[40], s->wh);
    put_f32(&out[48], s->temp_c);
    out[52] = (uint8_t)rssi;
    out[53] = (uint8_t)(s->status & 0xFFu);
}
