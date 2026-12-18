idf_component_register(
    SRCS "main.c" "status_led.c" "la_ext.c" "la_membench.c" "la_deeptest.c" "la_testsig.c"
    REQUIRES logic_analyzer driver esp_driver_rmt esp_wifi esp_timer esp_netif esp_app_format nvs_flash json lwip
)
