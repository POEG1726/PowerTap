// Board configuration: every pin and coefficient comes from Kconfig (menuconfig),
// because the IO assignment is not final yet. Defaults follow docs/peripherals.md §6.
#pragma once

#include "sdkconfig.h"

#define PT_PIN_RELAY_IN1 CONFIG_PT_PIN_RELAY_IN1
#define PT_PIN_RELAY_IN2 CONFIG_PT_PIN_RELAY_IN2
#define PT_PIN_BUTTON    CONFIG_PT_PIN_BUTTON
#define PT_PIN_CF1       CONFIG_PT_PIN_CF1

#define PT_COEF_V        (CONFIG_PT_COEF_V_X10 / 10.0f)        // LSB per V
#define PT_COEF_I        ((float)CONFIG_PT_COEF_I)             // LSB per A
#define PT_COEF_P        (CONFIG_PT_COEF_P_X10 / 10.0f)        // LSB per W
#define PT_J_PER_CF      (CONFIG_PT_COEF_J_PER_CF_X10 / 10.0f) // J per CF pulse

#define PT_OVERCURRENT_DA CONFIG_PT_OVERCURRENT_DA

#define PT_FW_NAME "PowerTap"
