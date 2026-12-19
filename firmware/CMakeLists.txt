cmake_minimum_required(VERSION 3.16)

# Komponente ok-home/logic_analyzer (Ordner ../logic_analyzer, Git-Subtree)
set(EXTRA_COMPONENT_DIRS ${CMAKE_CURRENT_LIST_DIR}/../logic_analyzer)

# WLAN-Zugangsdaten stehen in sdkconfig.secrets (von Git ignoriert),
# Vorlage: sdkconfig.secrets.example
# Profil: Standard = ESP32-S3 N16R8; -DLA_PROFILE=esp32 = normaler ESP32 (4 MB), siehe platformio.ini
if(LA_PROFILE STREQUAL "esp32")
    set(LA_DEFAULTS "${CMAKE_CURRENT_LIST_DIR}/sdkconfig.defaults.esp32")
else()
    set(LA_DEFAULTS "${CMAKE_CURRENT_LIST_DIR}/sdkconfig.defaults")
endif()
if(EXISTS ${CMAKE_CURRENT_LIST_DIR}/sdkconfig.secrets)
    set(SDKCONFIG_DEFAULTS "${LA_DEFAULTS};${CMAKE_CURRENT_LIST_DIR}/sdkconfig.secrets")
else()
    message(WARNING "sdkconfig.secrets fehlt: WLAN-Name und Passwort sind Platzhalter")
    set(SDKCONFIG_DEFAULTS "${LA_DEFAULTS}")
endif()

# Version der Firmware, erscheint in der PC-Software
set(PROJECT_VER "0.5.0")
include($ENV{IDF_PATH}/tools/cmake/project.cmake)
project(esp32_logic_analyzer)
