#include <string.h>
#include "esp_log.h"
#include "host/ble_hs.h"
#include "host/util/util.h"
#include "nimble/nimble_port.h"
#include "nimble/nimble_port_freertos.h"
#include "services/gap/ble_svc_gap.h"
#include "services/gatt/ble_svc_gatt.h"
#include "api_http.h"
#include "ble_svc.h"
#include "meter.h"
#include "netmgr.h"
#include "relay.h"
#include "sample_codec.h"
#include "settings.h"

static const char *TAG = "ble";

#define PT_UUID(n) BLE_UUID128_INIT(0x50, 0x41, 0x54, 0x4e, 0x57, 0x50, 0x1e, 0x9b, \
                                    0x2a, 0x4c, 0x5e, 0x5f, (n), 0x00, 0x1a, 0x8f)
static const ble_uuid128_t UUID_SVC = PT_UUID(0x01);
static const ble_uuid128_t UUID_SAMPLE = PT_UUID(0x02);
static const ble_uuid128_t UUID_RELAY = PT_UUID(0x03);
static const ble_uuid128_t UUID_CMD = PT_UUID(0x04);
static const ble_uuid128_t UUID_INFO = PT_UUID(0x05);

enum { CMD_PROVISION = 1, CMD_RESET_ENERGY = 2, CMD_SET_POWER_ON = 3 };

static uint16_t h_sample, h_relay;
static uint16_t s_conn = BLE_HS_CONN_HANDLE_NONE;
static volatile bool s_sub_sample, s_sub_relay;
static uint8_t s_addr_type;

static int access_cb(uint16_t conn, uint16_t attr, struct ble_gatt_access_ctxt *ctxt, void *arg)
{
    const ble_uuid_t *u = ctxt->chr->uuid;
    if (ble_uuid_cmp(u, &UUID_SAMPLE.u) == 0 && ctxt->op == BLE_GATT_ACCESS_OP_READ_CHR) {
        pt_sample_t s;
        if (!meter_latest(&s)) memset(&s, 0, sizeof s);
        uint8_t b[PT_BLE_SAMPLE_LEN];
        sample_to_ble(&s, (int8_t)netmgr_rssi(), b);
        return os_mbuf_append(ctxt->om, b, sizeof b) ? BLE_ATT_ERR_INSUFFICIENT_RES : 0;
    }
    if (ble_uuid_cmp(u, &UUID_RELAY.u) == 0) {
        if (ctxt->op == BLE_GATT_ACCESS_OP_READ_CHR) {
            uint8_t v = relay_get() ? 1 : 0;
            return os_mbuf_append(ctxt->om, &v, 1) ? BLE_ATT_ERR_INSUFFICIENT_RES : 0;
        }
        uint8_t v;
        if (OS_MBUF_PKTLEN(ctxt->om) != 1 || ble_hs_mbuf_to_flat(ctxt->om, &v, 1, NULL) || v > 1) {
            return BLE_ATT_ERR_INVALID_ATTR_VALUE_LEN;
        }
        relay_set(v == 1, "ble");
        return 0;
    }
    if (ble_uuid_cmp(u, &UUID_CMD.u) == 0) {
        uint8_t b[2] = {0};
        uint16_t len = 0;
        if (OS_MBUF_PKTLEN(ctxt->om) > 2 || ble_hs_mbuf_to_flat(ctxt->om, b, sizeof b, &len) || len == 0) {
            return BLE_ATT_ERR_INVALID_ATTR_VALUE_LEN;
        }
        switch (b[0]) {
        case CMD_PROVISION: netmgr_enter_provisioning(); return 0;
        case CMD_RESET_ENERGY: meter_reset_energy(); return 0;
        case CMD_SET_POWER_ON:
            if (len != 2 || b[1] > PT_POWER_ON_ON) return BLE_ATT_ERR_INVALID_ATTR_VALUE_LEN;
            settings_set_power_on((pt_power_on_t)b[1]);
            return 0;
        default: return BLE_ATT_ERR_REQ_NOT_SUPPORTED;
        }
    }
    if (ble_uuid_cmp(u, &UUID_INFO.u) == 0) {
        char buf[400];
        int n = api_info_json(buf, sizeof buf);
        if (n < 0) return BLE_ATT_ERR_UNLIKELY;
        return os_mbuf_append(ctxt->om, buf, (uint16_t)n) ? BLE_ATT_ERR_INSUFFICIENT_RES : 0;
    }
    return BLE_ATT_ERR_UNLIKELY;
}

static const struct ble_gatt_svc_def SVCS[] = {
    {
        .type = BLE_GATT_SVC_TYPE_PRIMARY,
        .uuid = &UUID_SVC.u,
        .characteristics = (struct ble_gatt_chr_def[]){
            {.uuid = &UUID_SAMPLE.u, .access_cb = access_cb, .val_handle = &h_sample,
             .flags = BLE_GATT_CHR_F_READ | BLE_GATT_CHR_F_NOTIFY},
            {.uuid = &UUID_RELAY.u, .access_cb = access_cb, .val_handle = &h_relay,
             .flags = BLE_GATT_CHR_F_READ | BLE_GATT_CHR_F_WRITE | BLE_GATT_CHR_F_NOTIFY},
            {.uuid = &UUID_CMD.u, .access_cb = access_cb, .flags = BLE_GATT_CHR_F_WRITE},
            {.uuid = &UUID_INFO.u, .access_cb = access_cb, .flags = BLE_GATT_CHR_F_READ},
            {0},
        },
    },
    {0},
};

static void advertise(void);

static int gap_event(struct ble_gap_event *e, void *arg)
{
    switch (e->type) {
    case BLE_GAP_EVENT_CONNECT:
        if (e->connect.status == 0) {
            s_conn = e->connect.conn_handle;
            ESP_LOGI(TAG, "connected");
        } else {
            advertise();
        }
        break;
    case BLE_GAP_EVENT_DISCONNECT:
        ESP_LOGI(TAG, "disconnected (0x%x)", e->disconnect.reason);
        s_conn = BLE_HS_CONN_HANDLE_NONE;
        s_sub_sample = s_sub_relay = false;
        advertise();
        break;
    case BLE_GAP_EVENT_ADV_COMPLETE:
        advertise();
        break;
    case BLE_GAP_EVENT_SUBSCRIBE:
        if (e->subscribe.attr_handle == h_sample) s_sub_sample = e->subscribe.cur_notify;
        if (e->subscribe.attr_handle == h_relay) s_sub_relay = e->subscribe.cur_notify;
        break;
    case BLE_GAP_EVENT_MTU:
        ESP_LOGI(TAG, "MTU %d", e->mtu.value);
        break;
    default:
        break;
    }
    return 0;
}

static void advertise(void)
{
    struct ble_hs_adv_fields adv = {0};
    adv.flags = BLE_HS_ADV_F_DISC_GEN | BLE_HS_ADV_F_BREDR_UNSUP;
    adv.uuids128 = &UUID_SVC;
    adv.num_uuids128 = 1;
    adv.uuids128_is_complete = 1;
    if (ble_gap_adv_set_fields(&adv) != 0) return;

    struct ble_hs_adv_fields rsp = {0};
    const char *name = ble_svc_gap_device_name();
    rsp.name = (const uint8_t *)name;
    rsp.name_len = (uint8_t)strlen(name);
    rsp.name_is_complete = 1;
    ble_gap_adv_rsp_set_fields(&rsp);

    // ~1 s advertising interval: discoverable within a scan, low duty cycle.
    struct ble_gap_adv_params p = {
        .conn_mode = BLE_GAP_CONN_MODE_UND,
        .disc_mode = BLE_GAP_DISC_MODE_GEN,
        .itvl_min = BLE_GAP_ADV_ITVL_MS(800),
        .itvl_max = BLE_GAP_ADV_ITVL_MS(1000),
    };
    int rc = ble_gap_adv_start(s_addr_type, NULL, BLE_HS_FOREVER, &p, gap_event, NULL);
    if (rc != 0 && rc != BLE_HS_EALREADY) ESP_LOGW(TAG, "adv start failed: %d", rc);
}

static void on_sync(void)
{
    ble_hs_util_ensure_addr(0);
    ble_hs_id_infer_auto(0, &s_addr_type);
    advertise();
}

static void on_reset(int reason) { ESP_LOGW(TAG, "host reset: %d", reason); }

static void host_task(void *arg)
{
    nimble_port_run();
    nimble_port_freertos_deinit();
}

static void notify(uint16_t handle, const void *data, uint16_t len)
{
    if (s_conn == BLE_HS_CONN_HANDLE_NONE) return;
    struct os_mbuf *om = ble_hs_mbuf_from_flat(data, len);
    if (om) ble_gatts_notify_custom(s_conn, handle, om);
}

static void on_sample(const pt_sample_t *s, void *ctx)
{
    if (!s_sub_sample || relay_busy()) return; // no app-level TX while the coil is energised
    uint8_t b[PT_BLE_SAMPLE_LEN];
    sample_to_ble(s, (int8_t)netmgr_rssi(), b);
    notify(h_sample, b, sizeof b);
}

static void on_relay(bool on, void *ctx)
{
    if (!s_sub_relay) return;
    uint8_t v = on ? 1 : 0;
    notify(h_relay, &v, 1);
}

esp_err_t ble_svc_start(void)
{
    esp_err_t err = nimble_port_init();
    if (err != ESP_OK) return err;
    ble_hs_cfg.reset_cb = on_reset;
    ble_hs_cfg.sync_cb = on_sync;
    ble_hs_cfg.sm_io_cap = BLE_SM_IO_CAP_NO_IO;
    ble_hs_cfg.sm_bonding = 0;

    ble_svc_gap_init();
    ble_svc_gatt_init();
    int rc = ble_gatts_count_cfg(SVCS);
    if (rc == 0) rc = ble_gatts_add_svcs(SVCS);
    if (rc != 0) return ESP_FAIL;
    ble_svc_gap_device_name_set("PowerTap");

    meter_subscribe(on_sample, NULL);
    relay_add_callback(on_relay, NULL);
    nimble_port_freertos_init(host_task);
    return ESP_OK;
}
