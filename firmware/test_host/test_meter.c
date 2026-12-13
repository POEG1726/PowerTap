#include "unity.h"
#include "meter_logic.h"

static void test_derive_pf(void)
{
    bl0942_values_t in = {230.0f, 0.5f, 0.5f, 103.5f, 50.0f, 0};
    pt_sample_t s = {0};
    meter_derive(&in, &s);
    TEST_ASSERT_FLOAT_WITHIN(0.01f, 115.0f, s.s);
    TEST_ASSERT_FLOAT_WITHIN(0.001f, 0.9f, s.pf);
    TEST_ASSERT_FALSE(s.reverse);
    TEST_ASSERT_FALSE(s.creep);
}

static void test_derive_pf_zero_when_no_load(void)
{
    bl0942_values_t in = {230.0f, 0.001f, 0.001f, 0.0f, 50.0f, BL0942_STATUS_CREEP};
    pt_sample_t s = {0};
    meter_derive(&in, &s);
    TEST_ASSERT_EQUAL_FLOAT(0.0f, s.pf);
    TEST_ASSERT_TRUE(s.creep);
}

static void test_derive_reverse_flag(void)
{
    bl0942_values_t in = {230.0f, 0.5f, 0.5f, -103.5f, 50.0f, 0};
    pt_sample_t s = {0};
    meter_derive(&in, &s);
    TEST_ASSERT_TRUE(s.reverse);
    TEST_ASSERT_FLOAT_WITHIN(0.01f, 103.5f, s.p);
}

static void test_derive_pf_clamped(void)
{
    bl0942_values_t in = {230.0f, 0.5f, 0.5f, 116.0f, 50.0f, 0};
    pt_sample_t s = {0};
    meter_derive(&in, &s);
    TEST_ASSERT_EQUAL_FLOAT(1.0f, s.pf);
}

static void test_oc_requires_two_consecutive(void)
{
    oc_detector_t d;
    oc_init(&d, 160);
    TEST_ASSERT_FALSE(oc_feed(&d, 16.5f));
    TEST_ASSERT_FALSE(oc_feed(&d, 15.0f));
    TEST_ASSERT_FALSE(oc_feed(&d, 16.5f));
    TEST_ASSERT_TRUE(oc_feed(&d, 16.5f));
    TEST_ASSERT_TRUE(oc_feed(&d, -17.0f)); // magnitude counts
}

static void test_oc_at_limit_does_not_trip(void)
{
    oc_detector_t d;
    oc_init(&d, 160);
    TEST_ASSERT_FALSE(oc_feed(&d, 16.0f));
    TEST_ASSERT_FALSE(oc_feed(&d, 16.0f));
}

void run_meter_tests(void)
{
    RUN_TEST(test_derive_pf);
    RUN_TEST(test_derive_pf_zero_when_no_load);
    RUN_TEST(test_derive_reverse_flag);
    RUN_TEST(test_derive_pf_clamped);
    RUN_TEST(test_oc_requires_two_consecutive);
    RUN_TEST(test_oc_at_limit_does_not_trip);
}
