#include "unity.h"
#include "relay_logic.h"

static void check_never_both_high(const relay_step_t *s, int n)
{
    for (int k = 0; k < n; k++) TEST_ASSERT_FALSE(s[k].in1 && s[k].in2);
}

static void test_plan_never_both_high(void)
{
    relay_step_t s[RELAY_PLAN_MAX];
    int n = relay_plan(true, false, s);
    check_never_both_high(s, n);
    n = relay_plan(false, false, s);
    check_never_both_high(s, n);
    n = relay_plan(true, true, s);
    check_never_both_high(s, n);
}

static void test_plan_set_and_reset_directions(void)
{
    relay_step_t s[RELAY_PLAN_MAX];
    int n = relay_plan(true, false, s);
    TEST_ASSERT_EQUAL_INT(3, n);
    TEST_ASSERT_TRUE(s[1].in1);
    TEST_ASSERT_FALSE(s[1].in2);
    n = relay_plan(false, false, s);
    TEST_ASSERT_FALSE(s[1].in1);
    TEST_ASSERT_TRUE(s[1].in2);
    // Swapped polarity (coil wired the other way round) flips the pins, not the logic.
    n = relay_plan(true, true, s);
    TEST_ASSERT_FALSE(s[1].in1);
    TEST_ASSERT_TRUE(s[1].in2);
}

static void test_plan_pulse_100ms(void)
{
    relay_step_t s[RELAY_PLAN_MAX];
    relay_plan(true, false, s);
    TEST_ASSERT_EQUAL_UINT32(100, s[1].hold_ms);
}

static void test_plan_starts_and_ends_idle(void)
{
    relay_step_t s[RELAY_PLAN_MAX];
    int n = relay_plan(false, false, s);
    TEST_ASSERT_FALSE(s[0].in1 || s[0].in2);
    TEST_ASSERT_FALSE(s[n - 1].in1 || s[n - 1].in2);
    TEST_ASSERT_TRUE(s[n - 1].hold_ms >= 100);
}

static void test_back_to_back_commands_serialized(void)
{
    // Concatenate two plans as the relay task would execute them; between the two coil
    // pulses there must be at least 100 ms with both inputs low.
    relay_step_t a[RELAY_PLAN_MAX], b[RELAY_PLAN_MAX], all[2 * RELAY_PLAN_MAX];
    int na = relay_plan(true, false, a), nb = relay_plan(false, false, b), n = 0;
    for (int k = 0; k < na; k++) all[n++] = a[k];
    for (int k = 0; k < nb; k++) all[n++] = b[k];
    check_never_both_high(all, n);
    uint32_t idle = 0;
    int pulses = 0;
    for (int k = 0; k < n; k++) {
        bool active = all[k].in1 || all[k].in2;
        if (active) {
            if (pulses > 0) TEST_ASSERT_TRUE(idle >= 100);
            pulses++;
            idle = 0;
        } else {
            idle += all[k].hold_ms;
        }
    }
    TEST_ASSERT_EQUAL_INT(2, pulses);
}

static void test_boot_target_policies(void)
{
    TEST_ASSERT_TRUE(relay_boot_target(PT_POWER_ON_LAST, true));
    TEST_ASSERT_FALSE(relay_boot_target(PT_POWER_ON_LAST, false));
    TEST_ASSERT_FALSE(relay_boot_target(PT_POWER_ON_OFF, true));
    TEST_ASSERT_TRUE(relay_boot_target(PT_POWER_ON_ON, false));
    TEST_ASSERT_FALSE(relay_boot_target((pt_power_on_t)7, true)); // unknown value -> safe (off)
}

void run_relay_tests(void)
{
    RUN_TEST(test_plan_never_both_high);
    RUN_TEST(test_plan_set_and_reset_directions);
    RUN_TEST(test_plan_pulse_100ms);
    RUN_TEST(test_plan_starts_and_ends_idle);
    RUN_TEST(test_back_to_back_commands_serialized);
    RUN_TEST(test_boot_target_policies);
}
