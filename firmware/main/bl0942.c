#include <string.h>
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "esp_check.h"
#include "esp_log.h"
#include "sdkconfig.h"
#include "bl0942.h"

static const char *TAG = "bl0942";
#define ADDR CONFIG_PT_BL0942_ADDR

#if CONFIG_PT_BL0942_UART
#include "driver/gpio.h"
#include "driver/uart.h"
#define PORT CONFIG_PT_BL0942_UART_NUM

esp_err_t bl0942_init(void)
{
    const uart_config_t cfg = {
        .baud_rate = CONFIG_PT_BL0942_BAUD,
        .data_bits = UART_DATA_8_BITS,
        .parity = UART_PARITY_DISABLE,
        .stop_bits = UART_STOP_BITS_1,
        .flow_ctrl = UART_HW_FLOWCTRL_DISABLE,
        .source_clk = UART_SCLK_XTAL, // fixed 40 MHz: unaffected by DFS
    };
    ESP_RETURN_ON_ERROR(uart_driver_install(PORT, 256, 0, 0, NULL, 0), TAG, "install");
    ESP_RETURN_ON_ERROR(uart_param_config(PORT, &cfg), TAG, "config");
    ESP_RETURN_ON_ERROR(uart_set_pin(PORT, CONFIG_PT_BL0942_UART_TX, CONFIG_PT_BL0942_UART_RX,
                                     UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE), TAG, "pins");
    // No external pull-up on BL0942 TX (peripherals.md §3.2): use the internal one.
    gpio_set_pull_mode(CONFIG_PT_BL0942_UART_RX, GPIO_PULLUP_ONLY);
    // UART interface reset: more than 32 consecutive zero bits (datasheet 3.2.7).
    const uint8_t zeros[6] = {0};
    uart_write_bytes(PORT, zeros, sizeof zeros);
    uart_wait_tx_done(PORT, pdMS_TO_TICKS(50));
    vTaskDelay(pdMS_TO_TICKS(25)); // > 20 ms frame gap
    uart_flush_input(PORT);
    return ESP_OK;
}

static esp_err_t xfer(const uint8_t *tx, size_t ntx, uint8_t *rx, size_t nrx, int timeout_ms)
{
    uart_flush_input(PORT);
    if (uart_write_bytes(PORT, tx, ntx) != (int)ntx) return ESP_FAIL;
    if (!nrx) return uart_wait_tx_done(PORT, pdMS_TO_TICKS(50));
    int got = uart_read_bytes(PORT, rx, nrx, pdMS_TO_TICKS(timeout_ms));
    return got == (int)nrx ? ESP_OK : ESP_ERR_TIMEOUT;
}

esp_err_t bl0942_read_reg(uint8_t reg, uint32_t *val)
{
    uint8_t tx[2], rx[4];
    bl0942_build_read(ADDR, reg, tx);
    ESP_RETURN_ON_ERROR(xfer(tx, 2, rx, 4, 60), TAG, "read 0x%02x", reg);
    return bl0942_parse_reg(ADDR, reg, rx, val) ? ESP_OK : ESP_ERR_INVALID_CRC;
}

esp_err_t bl0942_write_reg(uint8_t reg, uint32_t val)
{
    uint8_t tx[6];
    bl0942_build_write(ADDR, reg, val, tx);
    return xfer(tx, 6, NULL, 0, 0);
}

esp_err_t bl0942_read_all(bl0942_raw_t *raw)
{
    uint8_t tx[2], rx[BL0942_PACKET_LEN];
    bl0942_build_read(ADDR, BL0942_CMD_PACKET, tx);
    // 23 bytes at 4800 bps take ~48 ms.
    ESP_RETURN_ON_ERROR(xfer(tx, 2, rx, sizeof rx, 120), TAG, "packet");
    return bl0942_parse_packet(ADDR, rx, raw) ? ESP_OK : ESP_ERR_INVALID_CRC;
}

#else /* SPI */
#include "driver/spi_master.h"
static spi_device_handle_t s_dev;

esp_err_t bl0942_init(void)
{
    const spi_bus_config_t bus = {
        .mosi_io_num = CONFIG_PT_BL0942_SPI_MOSI,
        .miso_io_num = CONFIG_PT_BL0942_SPI_MISO,
        .sclk_io_num = CONFIG_PT_BL0942_SPI_SCLK,
        .quadwp_io_num = -1,
        .quadhd_io_num = -1,
        .max_transfer_sz = 8,
    };
    ESP_RETURN_ON_ERROR(spi_bus_initialize(SPI2_HOST, &bus, SPI_DMA_DISABLED), TAG, "bus");
    const spi_device_interface_config_t dev = {
        .clock_speed_hz = 800 * 1000, // datasheet max 900 kHz
        .mode = 1,                    // CPOL=0, CPHA=1
        .spics_io_num = CONFIG_PT_BL0942_SPI_CS,
        .queue_size = 1,
    };
    ESP_RETURN_ON_ERROR(spi_bus_add_device(SPI2_HOST, &dev, &s_dev), TAG, "dev");
    // SPI interface reset: six 0xFF bytes (datasheet 3.1.3).
    uint8_t ff[6];
    memset(ff, 0xFF, sizeof ff);
    spi_transaction_t t = {.length = 48, .tx_buffer = ff};
    return spi_device_transmit(s_dev, &t);
}

esp_err_t bl0942_read_reg(uint8_t reg, uint32_t *val)
{
    uint8_t tx[6] = {(uint8_t)(0x58 | (ADDR & 3)), reg, 0, 0, 0, 0}, rx[6] = {0};
    spi_transaction_t t = {.length = 48, .tx_buffer = tx, .rx_buffer = rx};
    ESP_RETURN_ON_ERROR(spi_device_transmit(s_dev, &t), TAG, "xfer");
    uint8_t chk[5] = {tx[0], reg, rx[2], rx[3], rx[4]}; // SPI data is MSB first
    if (bl0942_checksum(chk, 5) != rx[5]) return ESP_ERR_INVALID_CRC;
    *val = ((uint32_t)rx[2] << 16) | ((uint32_t)rx[3] << 8) | rx[4];
    return ESP_OK;
}

esp_err_t bl0942_write_reg(uint8_t reg, uint32_t val)
{
    uint8_t tx[6] = {(uint8_t)(0xA8 | (ADDR & 3)), reg, (uint8_t)(val >> 16), (uint8_t)(val >> 8), (uint8_t)val, 0};
    tx[5] = bl0942_checksum(tx, 5);
    spi_transaction_t t = {.length = 48, .tx_buffer = tx};
    return spi_device_transmit(s_dev, &t);
}

esp_err_t bl0942_read_all(bl0942_raw_t *raw)
{
    uint32_t v;
    ESP_RETURN_ON_ERROR(bl0942_read_reg(BL0942_REG_I_RMS, &raw->i_rms), TAG, "I");
    ESP_RETURN_ON_ERROR(bl0942_read_reg(BL0942_REG_V_RMS, &raw->v_rms), TAG, "V");
    ESP_RETURN_ON_ERROR(bl0942_read_reg(BL0942_REG_I_FAST_RMS, &raw->i_fast_rms), TAG, "If");
    ESP_RETURN_ON_ERROR(bl0942_read_reg(BL0942_REG_WATT, &v), TAG, "P");
    raw->watt = bl0942_sign_extend24(v);
    ESP_RETURN_ON_ERROR(bl0942_read_reg(BL0942_REG_CF_CNT, &raw->cf_cnt), TAG, "CF");
    ESP_RETURN_ON_ERROR(bl0942_read_reg(BL0942_REG_FREQ, &v), TAG, "F");
    raw->freq = (uint16_t)v;
    ESP_RETURN_ON_ERROR(bl0942_read_reg(BL0942_REG_STATUS, &v), TAG, "S");
    raw->status = (uint16_t)(v & 0x3FF);
    return ESP_OK;
}
#endif
