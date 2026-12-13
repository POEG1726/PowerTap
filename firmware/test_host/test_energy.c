#include "unity.h"
#include "energy.h"

#define J 729.3f
#define WH_PER_PULSE ((double)J / 3600.0)

static void test_energy_first_sample_sets_baseline(void)
{
    energy_acc_t e;
    energy_init(&e, 100.0);
    energy_feed(&e, 5000, J);
    TEST_ASSERT_EQUAL_DOUBLE(100.0, e.wh);
}

static void test_energy_accumulates(void)
{
    energy_acc_t e;
    energy_init(&e, 0.0);
    energy_feed(&e, 10, J);
    energy_feed(&e, 20, J);
    TEST_ASSERT_DOUBLE_WITHIN(1e-9, 10 * WH_PER_PULSE, e.wh);
}

static void test_energy_wraps_24bit(void)
{
    energy_acc_t e;
    energy_init(&e, 0.0);
    energy_feed(&e, 0xFFFFF0, J);
    energy_feed(&e, 0x000010, J);
    TEST_ASSERT_DOUBLE_WITHIN(1e-9, 32 * WH_PER_PULSE, e.wh);
}

static void test_energy_counter_reset_ignored(void)
{
    energy_acc_t e;
    energy_init(&e, 50.0);
    energy_feed(&e, 5000, J);
    energy_feed(&e, 3, J); // chip reset: a forward jump of ~16.7M pulses is impossible in 400 ms
    TEST_ASSERT_EQUAL_DOUBLE(50.0, e.wh);
    energy_feed(&e, 13, J); // new baseline is 3
    TEST_ASSERT_DOUBLE_WITHIN(1e-9, 50.0 + 10 * WH_PER_PULSE, e.wh);
}

static void test_energy_reset_to_zero(void)
{
    energy_acc_t e;
    energy_init(&e, 0.0);
    energy_feed(&e, 1, J);
    energy_feed(&e, 11, J);
    energy_set(&e, 0.0);
    TEST_ASSERT_EQUAL_DOUBLE(0.0, e.wh);
    energy_feed(&e, 12, J);
    TEST_ASSERT_DOUBLE_WITHIN(1e-9, WH_PER_PULSE, e.wh);
}

void run_energy_tests(void)
{
    RUN_TEST(test_energy_first_sample_sets_baseline);
    RUN_TEST(test_energy_accumulates);
    RUN_TEST(test_energy_wraps_24bit);
    RUN_TEST(test_energy_counter_reset_ignored);
    RUN_TEST(test_energy_reset_to_zero);
}
