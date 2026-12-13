idf_component_register(
    SRCS
        "app_main.c"
        "bl0942_proto.c" "energy.c" "relay_logic.c" "meter_logic.c" "sample_codec.c"
        "settings.c" "relay.c" "bl0942.c" "meter.c" "button.c"
        "netmgr.c" "prov.c" "api_http.c" "ble_svc.c" "ota_guard.c"
    INCLUDE_DIRS "."
    REQUIRES
        nvs_flash esp_driver_gpio esp_driver_uart esp_driver_spi esp_driver_tsens
        esp_wifi esp_netif esp_event esp_timer esp_http_server app_update esp_pm
        wifi_provisioning protocomm bt
    EMBED_TXTFILES "web/index.html"
)
