#include <stdlib.h>
#include <string.h>
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "esp_app_desc.h"
#include "esp_http_server.h"
#include "esp_log.h"
#include "esp_ota_ops.h"
#include "esp_system.h"
#include "esp_timer.h"
#include "sdkconfig.h"
#include "api_http.h"
#include "meter.h"
#include "netmgr.h"
#include "ota_guard.h"
#include "relay.h"
#include "sample_codec.h"
#include "settings.h"

static const char *TAG = "http";
static httpd_handle_t s_server;

extern const char index_html_start[] asm("_binary_index_html_start");
extern const char index_html_end[] asm("_binary_index_html_end");

static const char *reset_reason(void)
{
    switch (esp_reset_reason()) {
    case ESP_RST_POWERON: return "poweron";
    case ESP_RST_SW: return "software";
    case ESP_RST_PANIC: return "panic";
    case ESP_RST_INT_WDT:
    case ESP_RST_TASK_WDT:
    case ESP_RST_WDT: return "watchdog";
    case ESP_RST_BROWNOUT: return "brownout";
    case ESP_RST_DEEPSLEEP: return "deepsleep";
    default: return "other";
    }
}

static const char *power_on_name(pt_power_on_t p)
{
    return p == PT_POWER_ON_ON ? "on" : p == PT_POWER_ON_OFF ? "off" : "last";
}

int api_info_json(char *buf, size_t n)
{
    char mac[18], ble[18], ip[16];
    netmgr_mac_str(mac);
    netmgr_ble_mac_str(ble);
    netmgr_ip_str(ip);
    const esp_partition_t *run = esp_ota_get_running_partition();
    int len = snprintf(buf, n,
        "{\"fw\":\"%s\",\"idf\":\"%s\",\"mac\":\"%s\",\"ble\":\"%s\",\"host\":\"%s\",\"ip\":\"%s\","
        "\"uptime_ms\":%llu,\"reset_reason\":\"%s\",\"ota_state\":\"%s\",\"partition\":\"%s\","
        "\"power_on\":\"%s\",\"rssi\":%d}",
        esp_app_get_description()->version, esp_app_get_description()->idf_ver, mac, ble,
        CONFIG_PT_HOSTNAME, ip, (unsigned long long)(esp_timer_get_time() / 1000), reset_reason(),
        ota_guard_state(), run ? run->label : "?", power_on_name(settings_power_on()), netmgr_rssi());
    return (len < 0 || (size_t)len >= n) ? -1 : len;
}

static esp_err_t send_json(httpd_req_t *req, const char *json)
{
    ota_guard_note_lan_request();
    httpd_resp_set_type(req, "application/json");
    httpd_resp_set_hdr(req, "Cache-Control", "no-store");
    return httpd_resp_sendstr(req, json);
}

static esp_err_t send_ok(httpd_req_t *req) { return send_json(req, "{\"ok\":true}"); }

// Reads a small request body (<= n-1 bytes) as a NUL-terminated string.
static esp_err_t read_body(httpd_req_t *req, char *buf, size_t n)
{
    if (req->content_len >= n) {
        httpd_resp_send_err(req, HTTPD_400_BAD_REQUEST, "body too large");
        return ESP_FAIL;
    }
    size_t got = 0;
    while (got < req->content_len) {
        int r = httpd_req_recv(req, buf + got, req->content_len - got);
        if (r <= 0) {
            if (r == HTTPD_SOCK_ERR_TIMEOUT) continue;
            return ESP_FAIL;
        }
        got += (size_t)r;
    }
    buf[got] = 0;
    return ESP_OK;
}

static esp_err_t h_index(httpd_req_t *req)
{
    ota_guard_note_lan_request();
    httpd_resp_set_type(req, "text/html; charset=utf-8");
    return httpd_resp_send(req, index_html_start, index_html_end - index_html_start);
}

static esp_err_t h_info(httpd_req_t *req)
{
    char buf[400];
    if (api_info_json(buf, sizeof buf) < 0) return httpd_resp_send_500(req);
    return send_json(req, buf);
}

static esp_err_t h_state(httpd_req_t *req)
{
    pt_sample_t s;
    if (!meter_latest(&s)) memset(&s, 0, sizeof s);
    s.relay_on = relay_get();
    char buf[400];
    if (sample_to_json(&s, netmgr_rssi(), buf, sizeof buf) < 0) return httpd_resp_send_500(req);
    return send_json(req, buf);
}

static esp_err_t h_relay(httpd_req_t *req)
{
    char body[64];
    if (read_body(req, body, sizeof body) != ESP_OK) return ESP_FAIL;
    bool on;
    if (strstr(body, "\"on\":true") || strstr(body, "\"on\": true")) on = true;
    else if (strstr(body, "\"on\":false") || strstr(body, "\"on\": false")) on = false;
    else return httpd_resp_send_err(req, HTTPD_400_BAD_REQUEST, "expected {\"on\":true|false}");
    if (relay_set(on, "http") != ESP_OK) return httpd_resp_send_500(req);
    return send_ok(req);
}

static esp_err_t h_config(httpd_req_t *req)
{
    char body[96];
    if (read_body(req, body, sizeof body) != ESP_OK) return ESP_FAIL;
    if (strstr(body, "\"last\"")) settings_set_power_on(PT_POWER_ON_LAST);
    else if (strstr(body, "\"off\"")) settings_set_power_on(PT_POWER_ON_OFF);
    else if (strstr(body, "\"on\"")) settings_set_power_on(PT_POWER_ON_ON);
    else return httpd_resp_send_err(req, HTTPD_400_BAD_REQUEST, "expected {\"power_on\":\"last|off|on\"}");
    return send_ok(req);
}

static esp_err_t h_energy_reset(httpd_req_t *req)
{
    meter_reset_energy();
    return send_ok(req);
}

static void restart_task(void *arg)
{
    vTaskDelay(pdMS_TO_TICKS(1000));
    esp_restart();
}

static esp_err_t h_provision(httpd_req_t *req)
{
    send_ok(req);
    netmgr_enter_provisioning(); // restarts
    return ESP_OK;
}

static esp_err_t h_ota(httpd_req_t *req)
{
    ota_guard_note_lan_request();
    const esp_partition_t *part = esp_ota_get_next_update_partition(NULL);
    if (!part) return httpd_resp_send_err(req, HTTPD_500_INTERNAL_SERVER_ERROR, "no OTA partition");
    if (req->content_len == 0 || req->content_len > part->size) {
        return httpd_resp_send_err(req, HTTPD_400_BAD_REQUEST, "bad image size");
    }
    esp_ota_handle_t ota;
    esp_err_t err = esp_ota_begin(part, req->content_len, &ota);
    if (err != ESP_OK) return httpd_resp_send_err(req, HTTPD_500_INTERNAL_SERVER_ERROR, esp_err_to_name(err));
    ESP_LOGI(TAG, "OTA: %d bytes to %s", req->content_len, part->label);

    char *buf = malloc(4096);
    if (!buf) {
        esp_ota_abort(ota);
        return httpd_resp_send_500(req);
    }
    size_t left = req->content_len;
    while (left > 0) {
        int r = httpd_req_recv(req, buf, left < 4096 ? left : 4096);
        if (r == HTTPD_SOCK_ERR_TIMEOUT) continue;
        if (r <= 0) { err = ESP_FAIL; break; }
        err = esp_ota_write(ota, buf, (size_t)r);
        if (err != ESP_OK) break;
        left -= (size_t)r;
    }
    free(buf);
    if (err != ESP_OK) {
        esp_ota_abort(ota);
        return httpd_resp_send_err(req, HTTPD_500_INTERNAL_SERVER_ERROR, esp_err_to_name(err));
    }
    err = esp_ota_end(ota); // validates the image header and checksum
    if (err == ESP_OK) err = esp_ota_set_boot_partition(part);
    if (err != ESP_OK) return httpd_resp_send_err(req, HTTPD_500_INTERNAL_SERVER_ERROR, esp_err_to_name(err));
    send_json(req, "{\"ok\":true,\"restarting\":true}");
    ESP_LOGI(TAG, "OTA written, restarting");
    xTaskCreate(restart_task, "restart", 2048, NULL, 5, NULL);
    return ESP_OK;
}

static esp_err_t h_ws(httpd_req_t *req)
{
    ota_guard_note_lan_request();
    if (req->method == HTTP_GET) return ESP_OK; // handshake
    // Drain any client frame (we only push); closes are handled by the server.
    httpd_ws_frame_t f = {0};
    esp_err_t err = httpd_ws_recv_frame(req, &f, 0);
    if (err != ESP_OK || f.len == 0) return err;
    if (f.len > 256) return ESP_FAIL;
    uint8_t buf[257];
    f.payload = buf;
    return httpd_ws_recv_frame(req, &f, f.len);
}

typedef struct {
    int len;
    char json[];
} ws_msg_t;

static void ws_broadcast(void *arg)
{
    ws_msg_t *m = arg;
    int fds[CONFIG_LWIP_MAX_SOCKETS];
    size_t n = sizeof fds / sizeof fds[0];
    if (httpd_get_client_list(s_server, &n, fds) == ESP_OK) {
        httpd_ws_frame_t f = {.type = HTTPD_WS_TYPE_TEXT, .payload = (uint8_t *)m->json, .len = (size_t)m->len, .final = true};
        for (size_t k = 0; k < n; k++) {
            if (httpd_ws_get_fd_info(s_server, fds[k]) == HTTPD_WS_CLIENT_WEBSOCKET) {
                if (httpd_ws_send_frame_async(s_server, fds[k], &f) != ESP_OK) httpd_sess_trigger_close(s_server, fds[k]);
            }
        }
    }
    free(m);
}

static void on_sample(const pt_sample_t *s, void *ctx)
{
    if (!s_server || relay_busy()) return; // no app-level TX while the coil is energised
    ws_msg_t *m = malloc(sizeof(ws_msg_t) + 400);
    if (!m) return;
    m->len = sample_to_json(s, netmgr_rssi(), m->json, 400);
    if (m->len < 0 || httpd_queue_work(s_server, ws_broadcast, m) != ESP_OK) free(m);
}

esp_err_t api_http_start(void)
{
    httpd_config_t cfg = HTTPD_DEFAULT_CONFIG();
    cfg.max_uri_handlers = 12;
    cfg.max_open_sockets = 5;
    cfg.lru_purge_enable = true;
    cfg.stack_size = 6144;
    cfg.recv_wait_timeout = 10;
    esp_err_t err = httpd_start(&s_server, &cfg);
    if (err != ESP_OK) return err;

    const httpd_uri_t uris[] = {
        {.uri = "/", .method = HTTP_GET, .handler = h_index},
        {.uri = "/api/info", .method = HTTP_GET, .handler = h_info},
        {.uri = "/api/state", .method = HTTP_GET, .handler = h_state},
        {.uri = "/api/relay", .method = HTTP_POST, .handler = h_relay},
        {.uri = "/api/config", .method = HTTP_POST, .handler = h_config},
        {.uri = "/api/energy/reset", .method = HTTP_POST, .handler = h_energy_reset},
        {.uri = "/api/provision", .method = HTTP_POST, .handler = h_provision},
        {.uri = "/api/ota", .method = HTTP_POST, .handler = h_ota},
        {.uri = "/ws", .method = HTTP_GET, .handler = h_ws, .is_websocket = true},
    };
    for (size_t k = 0; k < sizeof uris / sizeof uris[0]; k++) httpd_register_uri_handler(s_server, &uris[k]);
    meter_subscribe(on_sample, NULL);
    ESP_LOGI(TAG, "HTTP server on port %d", cfg.server_port);
    return ESP_OK;
}
