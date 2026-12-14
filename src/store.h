#pragma once
#include <Arduino.h>

// Fichiers sur la flash (LittleFS) et transferts depuis le PC
namespace store {

bool begin();
size_t freeBytes();

// Gestion des messages FILE_* : repond lui-meme au PC
void handle(uint8_t type, uint8_t seq, const uint8_t *payload, size_t len);

// SHA-256 (hex) d'un fichier, chaine vide s'il n'existe pas
String sha256File(const char *path);

}  // namespace store
