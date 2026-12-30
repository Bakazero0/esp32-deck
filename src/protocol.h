#pragma once
#include <stdint.h>

// Protocole serie v1 : voir docs/protocole.md
namespace proto {

static const int VERSION = 1;
static const uint32_t BAUD = 921600;
static const size_t MAX_CHUNK = 4096;
static const size_t MAX_FRAME = MAX_CHUNK + 16;  // trame decodee (type + seq + payload + crc)

enum Type : uint8_t {
  // PC -> appareil
  HELLO = 0x01,
  PING = 0x02,
  DIAG = 0x03,
  FILE_BEGIN = 0x10,
  FILE_CHUNK = 0x11,
  FILE_END = 0x12,
  FILE_DELETE = 0x13,
  FILE_LIST = 0x14,
  RELOAD = 0x15,
  SET_STATE = 0x20,
  SET_BRIGHTNESS = 0x21,
  SHOW_PAGE = 0x22,
  SET_STATS = 0x23,
  SET_CLOCK = 0x24,
  OTA_BEGIN = 0x30,
  OTA_CHUNK = 0x31,
  OTA_END = 0x32,
  OTA_ABORT = 0x33,
  WEB_SHOW = 0x40,   // {"show":true|false}
  WEB_FRAME = 0x41,  // binaire, sans reponse : u16 id, u32 taille, u32 position, donnees JPEG

  // appareil -> PC
  INFO = 0x81,
  PONG = 0x82,
  ACK = 0x83,
  FILES = 0x84,
  DIAG_INFO = 0x85,
  BUTTON = 0x90,
  PAGE = 0x91,
  WEB_EVENT = 0x92,  // {"ev":"shown"|"tap"|"scroll"|"exit",...}
  LOG = 0x9F,
};

}  // namespace proto
