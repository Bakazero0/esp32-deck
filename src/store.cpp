#include "store.h"

#include <ArduinoJson.h>
#include <LittleFS.h>
#include <mbedtls/sha256.h>

#include "pclink.h"
#include "protocol.h"

namespace store {

static const size_t FILES_PER_PAGE = 50;

// Transfert en cours : ecrit dans <path>.tmp, renomme a la fin si tout est bon
static File tmpFile;
static String targetPath;
static uint32_t expectedSize = 0;
static uint32_t received = 0;
static uint8_t expectedSha[32];
static mbedtls_sha256_context sha;
static bool transferActive = false;

static void toHex(const uint8_t *data, size_t len, char *out) {
  static const char digits[] = "0123456789abcdef";
  for (size_t i = 0; i < len; i++) {
    out[i * 2] = digits[data[i] >> 4];
    out[i * 2 + 1] = digits[data[i] & 0x0F];
  }
  out[len * 2] = 0;
}

static bool fromHex(const char *hex, uint8_t *out, size_t len) {
  if (!hex || strlen(hex) != len * 2) return false;
  for (size_t i = 0; i < len; i++) {
    char byte[3] = {hex[i * 2], hex[i * 2 + 1], 0};
    char *end;
    out[i] = strtol(byte, &end, 16);
    if (*end) return false;
  }
  return true;
}

// Chemin absolu, sans "..", de longueur raisonnable
static bool validPath(const char *path) {
  return path && path[0] == '/' && strlen(path) < 60 && !strstr(path, "..");
}

static void ensureParentDir(const String &path) {
  int slash = path.lastIndexOf('/');
  if (slash > 0) {
    String dir = path.substring(0, slash);
    if (!LittleFS.exists(dir)) LittleFS.mkdir(dir);
  }
}

static void abortTransfer() {
  if (tmpFile) tmpFile.close();
  if (transferActive) LittleFS.remove(targetPath + ".tmp");
  mbedtls_sha256_free(&sha);
  transferActive = false;
}

static void fileBegin(uint8_t seq, const uint8_t *payload, size_t len) {
  JsonDocument doc;
  if (deserializeJson(doc, payload, len)) return pclink::ack(seq, "bad_json");
  const char *path = doc["path"];
  uint32_t size = doc["size"] | 0;
  if (!validPath(path) || !fromHex(doc["sha256"], expectedSha, 32)) return pclink::ack(seq, "bad_json");

  abortTransfer();
  if (size > freeBytes()) return pclink::ack(seq, "no_space");

  targetPath = path;
  ensureParentDir(targetPath);
  tmpFile = LittleFS.open(targetPath + ".tmp", "w");
  if (!tmpFile) return pclink::ack(seq, "no_space");

  expectedSize = size;
  received = 0;
  mbedtls_sha256_init(&sha);
  mbedtls_sha256_starts(&sha, 0);
  transferActive = true;
  pclink::ack(seq);
}

static void fileChunk(uint8_t seq, const uint8_t *payload, size_t len) {
  if (!transferActive) return pclink::ack(seq, "not_found");
  if (len < 4) return pclink::ack(seq, "bad_offset");
  uint32_t offset = payload[0] | (payload[1] << 8) | (payload[2] << 16) | ((uint32_t)payload[3] << 24);
  const uint8_t *data = payload + 4;
  size_t n = len - 4;

  if (offset + n == received) return pclink::ack(seq);  // bloc deja recu (ACK perdu)
  if (offset != received || received + n > expectedSize) return pclink::ack(seq, "bad_offset");

  if (tmpFile.write(data, n) != n) {
    abortTransfer();
    return pclink::ack(seq, "no_space");
  }
  mbedtls_sha256_update(&sha, data, n);
  received += n;
  pclink::ack(seq);
}

static void fileEnd(uint8_t seq) {
  if (!transferActive) return pclink::ack(seq, "not_found");
  tmpFile.close();
  uint8_t digest[32];
  mbedtls_sha256_finish(&sha, digest);
  if (received != expectedSize || memcmp(digest, expectedSha, 32) != 0) {
    abortTransfer();
    return pclink::ack(seq, "sha_mismatch");
  }
  LittleFS.remove(targetPath);
  bool ok = LittleFS.rename(targetPath + ".tmp", targetPath);
  mbedtls_sha256_free(&sha);
  transferActive = false;
  pclink::ack(seq, ok ? nullptr : "no_space");
}

static void fileDelete(uint8_t seq, const uint8_t *payload, size_t len) {
  JsonDocument doc;
  if (deserializeJson(doc, payload, len)) return pclink::ack(seq, "bad_json");
  const char *path = doc["path"];
  if (!validPath(path)) return pclink::ack(seq, "bad_json");
  if (!LittleFS.exists(path)) return pclink::ack(seq, "not_found");
  pclink::ack(seq, LittleFS.remove(path) ? nullptr : "not_found");
}

static void fileList(uint8_t seq, const uint8_t *payload, size_t len) {
  JsonDocument req;
  if (deserializeJson(req, payload, len)) return pclink::ack(seq, "bad_json");
  const char *dirPath = req["dir"] | "/";
  size_t start = req["offset"] | 0;

  JsonDocument doc;
  JsonArray files = doc["files"].to<JsonArray>();
  File dir = LittleFS.open(dirPath);
  size_t index = 0;
  bool more = false;
  if (dir && dir.isDirectory()) {
    for (File f = dir.openNextFile(); f; f = dir.openNextFile()) {
      if (f.isDirectory()) continue;
      if (index >= start + FILES_PER_PAGE) {
        more = true;
        break;
      }
      if (index++ < start) continue;
      JsonObject entry = files.add<JsonObject>();
      entry["path"] = String(f.path());
      entry["size"] = f.size();
    }
  }
  if (more) doc["next"] = start + FILES_PER_PAGE;
  else doc["next"] = nullptr;
  pclink::replyJson(proto::FILES, seq, doc);
}

bool begin() {
  return LittleFS.begin(true /* formater si besoin */, "/littlefs", 10, "littlefs");
}

size_t freeBytes() { return LittleFS.totalBytes() - LittleFS.usedBytes(); }

void handle(uint8_t type, uint8_t seq, const uint8_t *payload, size_t len) {
  switch (type) {
    case proto::FILE_BEGIN: return fileBegin(seq, payload, len);
    case proto::FILE_CHUNK: return fileChunk(seq, payload, len);
    case proto::FILE_END: return fileEnd(seq);
    case proto::FILE_DELETE: return fileDelete(seq, payload, len);
    case proto::FILE_LIST: return fileList(seq, payload, len);
  }
}

String sha256File(const char *path) {
  File f = LittleFS.open(path, "r");
  if (!f) return "";
  mbedtls_sha256_context ctx;
  mbedtls_sha256_init(&ctx);
  mbedtls_sha256_starts(&ctx, 0);
  uint8_t buf[512];
  for (size_t n; (n = f.read(buf, sizeof(buf))) > 0;) mbedtls_sha256_update(&ctx, buf, n);
  uint8_t digest[32];
  mbedtls_sha256_finish(&ctx, digest);
  mbedtls_sha256_free(&ctx);
  char hex[65];
  toHex(digest, 32, hex);
  return hex;
}

}  // namespace store
