#pragma once
#include <Arduino.h>

// Tactile capacitif GT911 (I2C, INT/RST non cables)
namespace gt911 {

bool begin(int sda, int scl);
uint8_t address();

// Diagnostic : appuis comptés depuis le démarrage, lectures I2C ratées,
// identifiant ("911") et résolution réglée dans la puce
uint32_t touchCount();
uint32_t errorCount();
bool info(char id[5], uint16_t &xMax, uint16_t &yMax);

// Met a jour l'etat si le GT911 a une nouvelle mesure.
// Renvoie l'etat courant : doigt pose ou non, et derniere position connue.
bool read(int16_t &x, int16_t &y);

}  // namespace gt911
