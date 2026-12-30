#pragma once
#include <Arduino.h>

// Page web recopiée : le PC rend la page et envoie des images JPEG plein écran ; l'appareil les affiche
// et renvoie les gestes (toucher, glisser, appui long pour revenir aux touches). Voir docs/protocole.md.
namespace web {

void handle(uint8_t type, uint8_t seq, const uint8_t *payload, size_t len);  // WEB_SHOW, WEB_FRAME
bool active();
bool ready();  // la page est envoyée par le PC (affichée ou pas encore)
void open();   // affiche la page prête (fin du compte à rebours, ou toucher)
void poll();  // à appeler à chaque tour de boucle quand active() : tactile, et remplace le rendu LVGL
void hide();  // retour aux touches (PC déconnecté, mise à jour…)

}  // namespace web
