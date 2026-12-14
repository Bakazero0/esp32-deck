#pragma once
#include <Arduino.h>

// Mise a jour du firmware par le port serie, dans la partition OTA inactive.
// La nouvelle version reste "a verifier" tant que le PC ne s'est pas reconnecte :
// sans HELLO dans le delai imparti, l'appareil revient a l'ancienne version.
namespace ota {

void begin();  // a appeler une fois l'interface affichee
void poll();   // surveille le delai de validation

// Messages OTA_* : repond lui-meme au PC
void handle(uint8_t type, uint8_t seq, const uint8_t *payload, size_t len);

void confirm();          // le PC s'est reconnecte : la version est validee
void cancel();           // le PC a disparu : abandonne l'envoi en cours
bool pendingVerify();    // version pas encore validee
const char *partition(); // partition en cours d'execution

}  // namespace ota
