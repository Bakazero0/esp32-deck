#pragma once
#include <Arduino.h>

// Ecran RGB + tactile + retroeclairage, branches sur LVGL
namespace display {

bool begin();
void setBrightness(uint8_t percent);  // 0-100
uint8_t touchAddress();

// Image plein écran dessinée directement, sans LVGL (page web recopiée)
void drawFrame(const uint16_t *pixels, int w, int h);

}  // namespace display
