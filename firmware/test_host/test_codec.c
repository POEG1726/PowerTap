#include <string.h>
#include "unity.h"
#include "sample_codec.h"

static pt_sample_t sample(void)
{
    pt_sample_t s = {0};
    s.seq = 0x01020304;
    s.uptime_ms = 456789;
    s.v = 230.1f; s.i = 0.52f; s.i_fast = 0.53f; s.p = 110.2f; s.s = 119.6f; s.pf = 0.92f;
    s.hz = 50.0f; s.wh = 1234.5; s.temp_c = 41.2f;
    s.relay_on = true; s.overcurrent = false; s.creep = false; s.reverse = true;
    s.status = 0x0201;
    s.valid = true;
    return s;
}

static void test_json_fields(void)
{
    pt_sample_t s = sample();
    char buf[400];
    int n = sample_to_json(&s, -55, buf, sizeof buf);
    TEST_ASSERT_TRUE(n > 0);
    TEST_ASSERT_EQUAL_INT((int)strlen(buf), n);
    TEST_ASSERT_NOT_NULL(strstr(buf, "\"v\":230.1"));
    TEST_ASSERT_NOT_NULL(strstr(buf, "\"pf\":0.920"));
    TEST_ASSERT_NOT_NULL(strstr(buf, "\"relay\":true"));
    TEST_ASSERT_NOT_NULL(strstr(buf, "\"rev\":true"));
    TEST_ASSERT_NOT_NULL(strstr(buf, "\"rssi\":-55"));
    TEST_ASSERT_NOT_NULL(strstr(buf, "\"seq\":16909060"));
    TEST_ASSERT_NOT_NULL(strstr(buf, "\"wh\":1234.5"));
    TEST_ASSERT_EQUAL_CHAR('{', buf[0]);
    TEST_ASSERT_EQUAL_CHAR('}', buf[n - 1]);
}

static void test_json_small_buffer(void)
{
    pt_sample_t s = sample();
    char buf[20];
    TEST_ASSERT_EQUAL_INT(-1, sample_to_json(&s, 0, buf, sizeof buf));
}

static float rdf(const uint8_t *p) { float f; memcpy(&f, p, 4); return f; }
static double rdd(const uint8_t *p) { double d; memcpy(&d, p, 8); return d; }
static uint32_t rd32(const uint8_t *p) { return p[0] | (p[1] << 8) | (p[2] << 16) | ((uint32_t)p[3] << 24); }

static void test_ble_layout(void)
{
    pt_sample_t s = sample();
    uint8_t b[PT_BLE_SAMPLE_LEN];
    memset(b, 0xEE, sizeof b);
    sample_to_ble(&s, -55, b);
    TEST_ASSERT_EQUAL_INT(56, PT_BLE_SAMPLE_LEN);
    TEST_ASSERT_EQUAL_UINT8(1, b[0]);
    TEST_ASSERT_EQUAL_HEX8(PT_SF_VALID | PT_SF_RELAY | PT_SF_REVERSE, b[1]);
    TEST_ASSERT_EQUAL_HEX32(0x01020304, rd32(&b[4]));
    TEST_ASSERT_EQUAL_UINT32(456, rd32(&b[8]));
    TEST_ASSERT_EQUAL_FLOAT(230.1f, rdf(&b[12]));
    TEST_ASSERT_EQUAL_FLOAT(0.52f, rdf(&b[16]));
    TEST_ASSERT_EQUAL_FLOAT(0.53f, rdf(&b[20]));
    TEST_ASSERT_EQUAL_FLOAT(110.2f, rdf(&b[24]));
    TEST_ASSERT_EQUAL_FLOAT(119.6f, rdf(&b[28]));
    TEST_ASSERT_EQUAL_FLOAT(0.92f, rdf(&b[32]));
    TEST_ASSERT_EQUAL_FLOAT(50.0f, rdf(&b[36]));
    TEST_ASSERT_EQUAL_DOUBLE(1234.5, rdd(&b[40]));
    TEST_ASSERT_EQUAL_FLOAT(41.2f, rdf(&b[48]));
    TEST_ASSERT_EQUAL_INT8(-55, (int8_t)b[52]);
    TEST_ASSERT_EQUAL_HEX8(0x01, b[53]);
    TEST_ASSERT_EQUAL_HEX8(0, b[2]);
    TEST_ASSERT_EQUAL_HEX8(0, b[54]);
    TEST_ASSERT_EQUAL_HEX8(0, b[55]);
}

void run_codec_tests(void)
{
    RUN_TEST(test_json_fields);
    RUN_TEST(test_json_small_buffer);
    RUN_TEST(test_ble_layout);
}
