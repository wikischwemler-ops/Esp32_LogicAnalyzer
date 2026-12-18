#pragma once
/** Startet die Antwort auf den UDP-Rundruf der PC-Software (Port 48890). Erst nach dem WLAN-Start aufrufen. */
void la_ext_start_discovery(void);
/** Messversuch PSRAM-Ring (la_membench.c): Antwort als JSON in reply. */
int la_membench(int burst, char *reply, int max);
