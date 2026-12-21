// Configuration LVGL 8.3 : seules les valeurs qui different des defauts sont ici.
#if 1
#ifndef LV_CONF_H
#define LV_CONF_H

#include <stdint.h>

#define LV_COLOR_DEPTH 16
#define LV_COLOR_16_SWAP 0

// Allocation via malloc : les gros blocs partent en PSRAM
#define LV_MEM_CUSTOM 1
#define LV_MEM_CUSTOM_INCLUDE <stdlib.h>
#define LV_MEM_CUSTOM_ALLOC malloc
#define LV_MEM_CUSTOM_FREE free
#define LV_MEM_CUSTOM_REALLOC realloc

#define LV_TICK_CUSTOM 1
#define LV_TICK_CUSTOM_INCLUDE <Arduino.h>
#define LV_TICK_CUSTOM_SYS_TIME_EXPR (millis())

#define LV_DISP_DEF_REFR_PERIOD 16
#define LV_INDEV_DEF_READ_PERIOD 16

#define LV_USE_QRCODE 1  // ecran d'aide : adresse de telechargement de l'application

#define LV_USE_LOG 0
#define LV_USE_PERF_MONITOR 0

// Polices integrees : utilisees comme repli pour les symboles (LV_SYMBOL_*)
#define LV_FONT_MONTSERRAT_14 1
#define LV_FONT_MONTSERRAT_16 1

// Polices du projet (accents francais), generees par tools/gen_font.py
#define LV_FONT_CUSTOM_DECLARE LV_FONT_DECLARE(deck_font_14) LV_FONT_DECLARE(deck_font_16) LV_FONT_DECLARE(deck_font_22) LV_FONT_DECLARE(deck_font_30) LV_FONT_DECLARE(deck_clock_150)
#define LV_FONT_DEFAULT &deck_font_16

#define LV_USE_THEME_DEFAULT 1
#define LV_THEME_DEFAULT_DARK 1

#endif // LV_CONF_H
#endif
