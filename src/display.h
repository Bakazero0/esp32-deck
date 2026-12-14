#pragma once
#include <Arduino.h>

// Ecran RGB + tactile + retroeclairage, branches sur LVGL
namespace display {

bool begin();
void setBrightness(uint8_t percent);  // 0-100
uint8_t touchAddress();

}  // namespace display
