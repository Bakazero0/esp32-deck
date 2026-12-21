#include "pclink.h"

#include "protocol.h"

namespace pclink {

static Handler handler = nullptr;

// Octets recus depuis le dernier 0x00 (encore encodes COBS)
static uint8_t rxBuf[proto::MAX_FRAME + proto::MAX_FRAME / 254 + 2];
static size_t rxLen = 0;
static bool rxOverflow = false;

static uint8_t frameBuf[proto::MAX_FRAME];
static uint8_t txBuf[proto::MAX_FRAME + proto::MAX_FRAME / 254 + 2];

// Derniere requete traitee et sa reponse, pour les repetitions
static uint8_t lastReqType = 0, lastReqSeq = 0;
static bool hasLastReq = false;
static uint8_t lastReply[512];
static size_t lastReplyLen = 0;

static uint8_t eventSeq = 0;

static uint16_t crc16(const uint8_t *data, size_t len) {
  uint16_t crc = 0xFFFF;  // CRC-16/CCITT-FALSE
  for (size_t i = 0; i < len; i++) {
    crc ^= (uint16_t)data[i] << 8;
    for (int b = 0; b < 8; b++) crc = (crc & 0x8000) ? (crc << 1) ^ 0x1021 : crc << 1;
  }
  return crc;
}

static size_t cobsDecode(const uint8_t *in, size_t len, uint8_t *out, size_t outMax) {
  size_t i = 0, o = 0;
  while (i < len) {
    uint8_t code = in[i++];
    if (code == 0) return 0;
    for (uint8_t k = 1; k < code; k++) {
      if (i >= len || o >= outMax) return 0;
      out[o++] = in[i++];
    }
    if (code != 0xFF && i < len) {
      if (o >= outMax) return 0;
      out[o++] = 0;
    }
  }
  return o;
}

static size_t cobsEncode(const uint8_t *in, size_t len, uint8_t *out) {
  size_t o = 1, codeIdx = 0;
  uint8_t code = 1;
  for (size_t i = 0; i < len; i++) {
    if (in[i] == 0) {
      out[codeIdx] = code;
      codeIdx = o++;
      code = 1;
    } else {
      out[o++] = in[i];
      if (++code == 0xFF) {
        out[codeIdx] = code;
        codeIdx = o++;
        code = 1;
      }
    }
  }
  out[codeIdx] = code;
  return o;
}

// Construit une trame encodee dans txBuf (terminee par 0x00), renvoie sa taille
static size_t buildFrame(uint8_t type, uint8_t seq, const uint8_t *payload, size_t len) {
  if (len > proto::MAX_CHUNK + 8) len = proto::MAX_CHUNK + 8;
  frameBuf[0] = type;
  frameBuf[1] = seq;
  memcpy(frameBuf + 2, payload, len);
  uint16_t crc = crc16(frameBuf, len + 2);
  frameBuf[len + 2] = crc & 0xFF;
  frameBuf[len + 3] = crc >> 8;
  size_t n = cobsEncode(frameBuf, len + 4, txBuf);
  txBuf[n++] = 0;
  return n;
}

static void processFrame() {
  size_t n = cobsDecode(rxBuf, rxLen, frameBuf, sizeof(frameBuf));
  if (n < 4) return;
  uint16_t crc = frameBuf[n - 2] | (frameBuf[n - 1] << 8);
  if (crc16(frameBuf, n - 2) != crc) return;

  uint8_t type = frameBuf[0], seq = frameBuf[1];
  if (hasLastReq && type == lastReqType && seq == lastReqSeq && lastReplyLen > 0) {
    Serial.write(lastReply, lastReplyLen);  // requete repetee : meme reponse
    return;
  }
  hasLastReq = true;
  lastReqType = type;
  lastReqSeq = seq;
  lastReplyLen = 0;

  // Le handler peut ecraser frameBuf en repondant : on copie le payload
  static uint8_t payload[proto::MAX_FRAME];
  size_t len = n - 4;
  memcpy(payload, frameBuf + 2, len);
  if (handler) handler(type, seq, payload, len);
}

void begin(Handler h) {
  handler = h;
  Serial.setRxBufferSize(16384);
  Serial.begin(proto::BAUD);
}

void poll() {
  while (Serial.available()) {
    uint8_t c = Serial.read();
    if (c == 0) {
      if (!rxOverflow && rxLen > 0) processFrame();
      rxLen = 0;
      rxOverflow = false;
    } else if (rxLen < sizeof(rxBuf)) {
      rxBuf[rxLen++] = c;
    } else {
      rxOverflow = true;  // trame trop longue : ignoree jusqu'au prochain 0x00
    }
  }
}

void reply(uint8_t type, uint8_t seq, const uint8_t *payload, size_t len) {
  size_t n = buildFrame(type, seq, payload, len);
  Serial.write(txBuf, n);
  if (n <= sizeof(lastReply)) {
    memcpy(lastReply, txBuf, n);
    lastReplyLen = n;
  }
}

void replyJson(uint8_t type, uint8_t seq, const JsonDocument &doc) {
  static char json[proto::MAX_CHUNK];
  size_t len = serializeJson(doc, json, sizeof(json));
  reply(type, seq, (const uint8_t *)json, len);
}

void ack(uint8_t seq, const char *err) {
  JsonDocument doc;
  doc["ok"] = err == nullptr;
  if (err) doc["err"] = err;
  replyJson(proto::ACK, seq, doc);
}

void emitJson(uint8_t type, const JsonDocument &doc) {
  static char json[512];
  size_t len = serializeJson(doc, json, sizeof(json));
  size_t n = buildFrame(type, eventSeq++, (const uint8_t *)json, len);
  Serial.write(txBuf, n);
}

static const int LOG_KEEP = 16;
static char logRing[LOG_KEEP][112];
static int logNext = 0, logCount = 0;

void recentLogs(JsonArray out) {
  for (int i = 0; i < logCount; i++) out.add(logRing[(logNext - logCount + i + LOG_KEEP) % LOG_KEEP]);
}

void log(const char *level, const char *fmt, ...) {
  char msg[200];
  va_list args;
  va_start(args, fmt);
  vsnprintf(msg, sizeof(msg), fmt, args);
  va_end(args);
  snprintf(logRing[logNext], sizeof(logRing[0]), "%lus %s %s", (unsigned long)(millis() / 1000), level, msg);
  logNext = (logNext + 1) % LOG_KEEP;
  if (logCount < LOG_KEEP) logCount++;
  JsonDocument doc;
  doc["lvl"] = level;
  doc["msg"] = msg;
  emitJson(proto::LOG, doc);
}

}  // namespace pclink
