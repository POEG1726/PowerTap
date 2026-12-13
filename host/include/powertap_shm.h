/*
 * PowerTap shared memory layout, version 1.
 *
 * The PowerTap Windows service creates the file mapping "Global\PowerTap" (4096 bytes). Everyone may open it
 * read-only, low-integrity processes included. When the service runs in a console for development it uses
 * "Local\PowerTap" instead. There is no event object: poll update_count at your own pace (data changes every 400 ms).
 *
 * Reading (sequence lock):
 *   1. s1 = header->seq; if s1 is odd the writer is busy: try again.
 *   2. copy the PowerTapShmData block that starts at offset header->header_size;
 *   3. s2 = header->seq; the copy is valid only when s1 == s2.
 * Use a compiler/CPU barrier between the steps (see read_shm example in host/examples and docs/shared-memory.md).
 *
 * All fields are little-endian and naturally aligned. Field documentation: docs/shared-memory.md.
 */
#ifndef POWERTAP_SHM_H
#define POWERTAP_SHM_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define POWERTAP_SHM_NAME        "Global\\PowerTap"
#define POWERTAP_SHM_LOCAL_NAME  "Local\\PowerTap"
#define POWERTAP_SHM_SIZE        4096u
#define POWERTAP_SHM_MAGIC       0x50415450u /* 'PTAP' */
#define POWERTAP_SHM_VERSION     1u

/* flags */
#define POWERTAP_FLAG_ONLINE       (1u << 0) /* a sample arrived in the last 3 s */
#define POWERTAP_FLAG_LINK_LAN     (1u << 1) /* the last sample came over the LAN (WebSocket) */
#define POWERTAP_FLAG_LINK_BLE     (1u << 2) /* the last sample came over BLE */
#define POWERTAP_FLAG_RELAY_ON     (1u << 3) /* relay closed */
#define POWERTAP_FLAG_OVERCURRENT  (1u << 4) /* tripped by overcurrent, until the relay is closed by hand */
#define POWERTAP_FLAG_NO_LOAD      (1u << 5) /* BL0942 creep (no load) */
#define POWERTAP_FLAG_REVERSE      (1u << 6) /* power direction reversed */
#define POWERTAP_FLAG_STALE        (1u << 7) /* no new sample for more than 3 s; values are the last ones */

#pragma pack(push, 8)
typedef struct {
    uint32_t magic;          /* POWERTAP_SHM_MAGIC */
    uint16_t version;        /* POWERTAP_SHM_VERSION */
    uint16_t header_size;    /* sizeof(PowerTapShmHeader); the data block starts here */
    uint32_t total_size;     /* POWERTAP_SHM_SIZE */
    volatile uint32_t seq;   /* sequence lock, odd while the writer is updating */
    uint64_t update_count;   /* number of writes; 0 means no sample yet */
} PowerTapShmHeader;          /* 24 bytes */

typedef struct {
    int64_t  pc_time_unix_ms;     /* when the PC received this sample (Unix ms, UTC) */
    uint64_t device_uptime_ms;
    uint32_t device_seq;          /* sample number on the device */
    uint32_t flags;               /* POWERTAP_FLAG_* */
    double   voltage_v;
    double   current_a;
    double   current_fast_a;
    double   power_w;             /* active power */
    double   apparent_va;
    double   power_factor;
    double   frequency_hz;
    double   energy_wh;           /* energy accumulated on the device */
    double   chip_temp_c;
    int32_t  rssi_dbm;            /* the device's Wi-Fi STA RSSI, 0 when it has no Wi-Fi connection */
    uint32_t status_raw;          /* BL0942 STATUS register */
    char     fw_version[32];      /* NUL-terminated UTF-8 */
    char     ip[16];              /* NUL-terminated, dotted IPv4 */
    uint8_t  mac[6];
    uint8_t  ble_addr[6];
} PowerTapShmData;                /* 168 bytes */
#pragma pack(pop)

#if defined(__cplusplus)
#define POWERTAP_STATIC_ASSERT(c, m) static_assert(c, m)
#else
#define POWERTAP_STATIC_ASSERT(c, m) _Static_assert(c, m)
#endif

POWERTAP_STATIC_ASSERT(sizeof(PowerTapShmHeader) == 24, "PowerTapShmHeader must be 24 bytes");
POWERTAP_STATIC_ASSERT(sizeof(PowerTapShmData) == 168, "PowerTapShmData must be 168 bytes");
POWERTAP_STATIC_ASSERT(offsetof(PowerTapShmData, voltage_v) == 24, "voltage_v offset");
POWERTAP_STATIC_ASSERT(offsetof(PowerTapShmData, rssi_dbm) == 96, "rssi_dbm offset");
POWERTAP_STATIC_ASSERT(offsetof(PowerTapShmData, fw_version) == 104, "fw_version offset");
POWERTAP_STATIC_ASSERT(offsetof(PowerTapShmData, ble_addr) == 158, "ble_addr offset");
POWERTAP_STATIC_ASSERT(sizeof(PowerTapShmHeader) + sizeof(PowerTapShmData) <= POWERTAP_SHM_SIZE, "fits the mapping");

#ifdef __cplusplus
}
#endif

#endif /* POWERTAP_SHM_H */
