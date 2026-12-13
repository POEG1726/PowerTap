// BL0942 transport (UART or SPI, chosen in Kconfig) on top of bl0942_proto.
#pragma once

#include <stdint.h>
#include "esp_err.h"
#include "bl0942_proto.h"

esp_err_t bl0942_init(void);
esp_err_t bl0942_read_reg(uint8_t reg, uint32_t *val);
esp_err_t bl0942_write_reg(uint8_t reg, uint32_t val);   // caller unlocks USR_WRPROT first
// Reads all measurement registers. UART uses the one-shot full packet (datasheet 3.2.6).
esp_err_t bl0942_read_all(bl0942_raw_t *raw);
