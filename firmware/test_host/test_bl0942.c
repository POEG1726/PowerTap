#include <string.h>
#include "unity.h"
#include "bl0942_proto.h"

// Little-endian 24-bit store.
static void put24(uint8_t *p, uint32_t v) { p[0] = v & 0xFF; p[1] = (v >> 8) & 0xFF; p[2] = (v >> 16) & 0xFF; }

// Build a full electrical-parameter packet (datasheet 3.2.6) for address 0.
static void make_packet(uint8_t pkt[BL0942_PACKET_LEN], uint32_t i_rms, uint32_t v_rms, uint32_t i_fast,
                        uint32_t watt24, uint32_t cf, uint16_t freq, uint16_t status)
{
    memset(pkt, 0, BL0942_PACKET_LEN);
    pkt[0] = 0x55;
    put24(&pkt[1], i_rms);
    put24(&pkt[4], v_rms);
    put24(&pkt[7], i_fast);
    put24(&pkt[10], watt24);
    put24(&pkt[13], cf);
    put24(&pkt[16], freq);
    put24(&pkt[19], status);
    uint32_t sum = 0x58; // read command byte {0,1,0,1,1,0,A2,A1} with address 0
    for (int k = 0; k < BL0942_PACKET_LEN - 1; k++) sum += pkt[k];
    pkt[BL0942_PACKET_LEN - 1] = (uint8_t)~(sum & 0xFF);
}

static void test_checksum_matches_datasheet(void)
{
    // Datasheet: checksum = ~((0x58 + addr + data...) & 0xff). Read frame of register 0x04 returning 0x123456.
    const uint8_t bytes[] = {0x58, 0x04, 0x56, 0x34, 0x12};
    uint8_t expected = (uint8_t)~((0x58 + 0x04 + 0x56 + 0x34 + 0x12) & 0xFF);
    TEST_ASSERT_EQUAL_HEX8(expected, bl0942_checksum(bytes, sizeof bytes));
}

static void test_build_frames(void)
{
    uint8_t rd[2];
    bl0942_build_read(2, 0xAA, rd);
    TEST_ASSERT_EQUAL_HEX8(0x5A, rd[0]); // datasheet: address 2 -> 0x5A
    TEST_ASSERT_EQUAL_HEX8(0xAA, rd[1]);

    uint8_t wr[6];
    bl0942_build_write(0, 0x1D, 0x55, wr);
    TEST_ASSERT_EQUAL_HEX8(0xA8, wr[0]);
    TEST_ASSERT_EQUAL_HEX8(0x1D, wr[1]);
    TEST_ASSERT_EQUAL_HEX8(0x55, wr[2]); // little-endian data, as the IC transmits
    TEST_ASSERT_EQUAL_HEX8(0x00, wr[3]);
    TEST_ASSERT_EQUAL_HEX8(0x00, wr[4]);
    TEST_ASSERT_EQUAL_HEX8((uint8_t)~((0xA8 + 0x1D + 0x55) & 0xFF), wr[5]);
}

static void test_packet_parses_fields(void)
{
    uint8_t pkt[BL0942_PACKET_LEN];
    make_packet(pkt, 0x01E240, 0x0D2B1C, 0x01E300, 0xFFFFFD /* -3 */, 0x00ABCD, 20000, 0x0302);
    bl0942_raw_t raw;
    TEST_ASSERT_TRUE(bl0942_parse_packet(0, pkt, &raw));
    TEST_ASSERT_EQUAL_HEX32(0x01E240, raw.i_rms);
    TEST_ASSERT_EQUAL_HEX32(0x0D2B1C, raw.v_rms);
    TEST_ASSERT_EQUAL_HEX32(0x01E300, raw.i_fast_rms);
    TEST_ASSERT_EQUAL_INT32(-3, raw.watt);
    TEST_ASSERT_EQUAL_HEX32(0x00ABCD, raw.cf_cnt);
    TEST_ASSERT_EQUAL_UINT16(20000, raw.freq);
    TEST_ASSERT_EQUAL_HEX16(0x0302, raw.status);
}

static void test_packet_bad_checksum_rejected(void)
{
    uint8_t pkt[BL0942_PACKET_LEN];
    make_packet(pkt, 1, 2, 3, 4, 5, 20000, 0);
    pkt[BL0942_PACKET_LEN - 1] ^= 0x01;
    bl0942_raw_t raw;
    TEST_ASSERT_FALSE(bl0942_parse_packet(0, pkt, &raw));
}

static void test_packet_wrong_head_rejected(void)
{
    uint8_t pkt[BL0942_PACKET_LEN];
    make_packet(pkt, 1, 2, 3, 4, 5, 20000, 0);
    pkt[0] = 0x54;
    bl0942_raw_t raw;
    TEST_ASSERT_FALSE(bl0942_parse_packet(0, pkt, &raw));
}

static void test_packet_wrong_address_rejected(void)
{
    uint8_t pkt[BL0942_PACKET_LEN];
    make_packet(pkt, 1, 2, 3, 4, 5, 20000, 0); // checksum computed for address 0
    bl0942_raw_t raw;
    TEST_ASSERT_FALSE(bl0942_parse_packet(1, pkt, &raw));
}

static const bl0942_coef_t COEF = {14652.9f, 251213.0f, 575.1f, 729.3f};

static void test_convert_230v(void)
{
    bl0942_raw_t raw = {0};
    raw.v_rms = (uint32_t)(230.0f * 14652.9f);
    raw.i_rms = (uint32_t)(0.5f * 251213.0f);
    raw.i_fast_rms = raw.i_rms;
    raw.watt = 575;
    raw.freq = 20000;
    bl0942_values_t v;
    bl0942_convert(&raw, &COEF, &v);
    TEST_ASSERT_FLOAT_WITHIN(0.05f, 230.0f, v.v);
    TEST_ASSERT_FLOAT_WITHIN(0.001f, 0.5f, v.i);
    TEST_ASSERT_FLOAT_WITHIN(0.001f, 0.5f, v.i_fast);
    TEST_ASSERT_FLOAT_WITHIN(0.01f, 1.0f, v.p);
    TEST_ASSERT_FLOAT_WITHIN(0.01f, 50.0f, v.hz);
}

static void test_convert_negative_power_and_zero_freq(void)
{
    bl0942_raw_t raw = {0};
    raw.watt = -5751;
    raw.freq = 0;
    bl0942_values_t v;
    bl0942_convert(&raw, &COEF, &v);
    TEST_ASSERT_FLOAT_WITHIN(0.01f, -10.0f, v.p);
    TEST_ASSERT_EQUAL_FLOAT(0.0f, v.hz);
}

static void test_fast_rms_threshold(void)
{
    // OC triggers when I_FAST_RMS[23:8] >= I_FAST_RMS_TH. 20 A -> 20*251213 = 5024260 -> >>8 = 19626.
    TEST_ASSERT_EQUAL_UINT16(19626, bl0942_fast_rms_threshold(20.0f, &COEF));
    TEST_ASSERT_EQUAL_UINT16(0xFFFF, bl0942_fast_rms_threshold(1000.0f, &COEF));
}

void run_bl0942_tests(void)
{
    RUN_TEST(test_checksum_matches_datasheet);
    RUN_TEST(test_build_frames);
    RUN_TEST(test_packet_parses_fields);
    RUN_TEST(test_packet_bad_checksum_rejected);
    RUN_TEST(test_packet_wrong_head_rejected);
    RUN_TEST(test_packet_wrong_address_rejected);
    RUN_TEST(test_convert_230v);
    RUN_TEST(test_convert_negative_power_and_zero_freq);
    RUN_TEST(test_fast_rms_threshold);
}
