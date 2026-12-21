#pragma once
#include <Arduino.h>
#include <ArduinoJson.h>

// Trames COBS + CRC-16 sur le port serie (voir docs/protocole.md)
namespace pclink {

using Handler = void (*)(uint8_t type, uint8_t seq, const uint8_t *payload, size_t len);

void begin(Handler handler);
void poll();  // lit le port serie et appelle le handler pour chaque trame valide

// Reponse a une requete : memorisee pour etre renvoyee telle quelle si le PC
// repete la requete (meme type et meme seq) parce qu'il n'a pas recu la reponse.
void reply(uint8_t type, uint8_t seq, const uint8_t *payload, size_t len);
void replyJson(uint8_t type, uint8_t seq, const JsonDocument &doc);
void ack(uint8_t seq, const char *err = nullptr);

// Message spontane de l'appareil (BUTTON, PAGE, LOG)
void emitJson(uint8_t type, const JsonDocument &doc);
void log(const char *level, const char *fmt, ...);

// Derniers messages de log, même ceux émis avant que le PC soit là (diagnostic)
void recentLogs(JsonArray out);

}  // namespace pclink
