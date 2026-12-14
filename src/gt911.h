#pragma once
#include <Arduino.h>

// Tactile capacitif GT911 (I2C, INT/RST non cables)
namespace gt911 {

bool begin(int sda, int scl);
uint8_t address();

// Met a jour l'etat si le GT911 a une nouvelle mesure.
// Renvoie l'etat courant : doigt pose ou non, et derniere position connue.
bool read(int16_t &x, int16_t &y);

}  // namespace gt911
