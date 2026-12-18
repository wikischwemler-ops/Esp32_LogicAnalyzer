#pragma once
/** Startet die Antwort auf den UDP-Rundruf der PC-Software (Port 48890). Erst nach dem WLAN-Start aufrufen. */
void la_ext_start_discovery(void);
/** Messversuch PSRAM-Ring (la_membench.c): Antwort als JSON in reply. */
int la_membench(int burst, char *reply, int max);
/** Prüfbefehl Tief-Modus (la_deeptest.c): "?" oder "<rate> <samples> <pre> [ch] [sig] [trig]". */
/** Testsignale (la_testsig.c): starten bzw. PWM-Frequenz setzen (0 = 1 kHz), Rückgabe = wirkliche Frequenz. */
void la_testsig_start(void);
/** Entwicklermodus (Testsignale): gespeicherter Zustand bzw. speichern (wirkt nach dem Neustart). */
int la_dev_mode(void);
void la_testsig_status(int *v); // Stufe, Durchläufe, I2C-Fehler, SPI-Fehler
int la_dev_mode_set(int on);
int la_testsig_pwm(int hz);
/** PWM auf einem anderen freien Testpin (Prüfaufnahmen bei ausgeschaltetem Entwicklermodus) bzw. abschalten. */
int la_testsig_pwm_pin(int pin, int hz);
void la_testsig_pwm_off(int pin);
int la_deeptest(const char *args, char *reply, int max);
