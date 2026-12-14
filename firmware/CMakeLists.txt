cmake_minimum_required(VERSION 3.16)

# Komponente ok-home/logic_analyzer (Ordner ../logic_analyzer, Git-Subtree)
set(EXTRA_COMPONENT_DIRS ${CMAKE_CURRENT_LIST_DIR}/../logic_analyzer)

# WLAN-Zugangsdaten stehen in sdkconfig.secrets (von Git ignoriert),
# Vorlage: sdkconfig.secrets.example
if(EXISTS ${CMAKE_CURRENT_LIST_DIR}/sdkconfig.secrets)
    set(SDKCONFIG_DEFAULTS "${CMAKE_CURRENT_LIST_DIR}/sdkconfig.defaults;${CMAKE_CURRENT_LIST_DIR}/sdkconfig.secrets")
else()
    message(WARNING "sdkconfig.secrets fehlt: WLAN-Name und Passwort sind Platzhalter")
    set(SDKCONFIG_DEFAULTS "${CMAKE_CURRENT_LIST_DIR}/sdkconfig.defaults")
endif()

include($ENV{IDF_PATH}/tools/cmake/project.cmake)
project(esp32_logic_analyzer)
