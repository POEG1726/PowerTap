#include "unity.h"

void setUp(void) {}
void tearDown(void) {}

void run_bl0942_tests(void);
void run_energy_tests(void);
void run_relay_tests(void);
void run_meter_tests(void);
void run_codec_tests(void);

int main(void)
{
    UNITY_BEGIN();
    run_bl0942_tests();
    run_energy_tests();
    run_relay_tests();
    run_meter_tests();
    run_codec_tests();
    return UNITY_END();
}
