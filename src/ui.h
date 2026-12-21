#pragma once
#include <Arduino.h>

// Interface : pages de touches lues depuis /config.json (voir docs/protocole.md)
namespace ui {

void begin();
void reload();   // relit la config et redessine
void lightUp();  // allume le retroeclairage (luminosite de la config)
void showUpdate(int percent);  // ecran de mise a jour ; -1 pour le masquer

bool setState(const uint8_t *json, size_t len);  // SET_STATE, false si JSON invalide
bool setStats(const uint8_t *json, size_t len);  // SET_STATS, false si JSON invalide
bool showPage(const char *id);
void showDiagScreen(bool on);  // mire de diagnostic : bandes de couleur et cibles à toucher
bool setClock(const uint8_t *json, size_t len);  // SET_CLOCK : horloge plein écran, false si JSON invalide
void setConnected(bool connected);

String configSha();  // SHA-256 de /config.json, vide si absente

}  // namespace ui
