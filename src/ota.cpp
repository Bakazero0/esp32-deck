#include "ota.h"

#include <ArduinoJson.h>
#include <esp_ota_ops.h>
#include <mbedtls/sha256.h>

#include "pclink.h"
#include "protocol.h"
#include "ui.h"

// Le core Arduino valide sinon la nouvelle version des le demarrage
extern "C" bool verifyRollbackLater() { return true; }

namespace ota {

static const uint32_t VERIFY_TIMEOUT_MS = 60000;

static bool pending = false;
static uint32_t bootMs = 0;

static const esp_partition_t *target = nullptr;
static esp_ota_handle_t handle_ = 0;
static uint32_t expectedSize = 0;
static uint32_t received = 0;
static uint8_t expectedSha[32];
static mbedtls_sha256_context sha;
static bool active = false;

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

static void abortUpdate() {
  if (active) {
    esp_ota_abort(handle_);
    mbedtls_sha256_free(&sha);
    ui::showUpdate(-1);
  }
  active = false;
}

static void otaBegin(uint8_t seq, const uint8_t *payload, size_t len) {
  JsonDocument doc;
  if (deserializeJson(doc, payload, len)) return pclink::ack(seq, "bad_json");
  uint32_t size = doc["size"] | 0;
  if (size == 0 || !fromHex(doc["sha256"], expectedSha, 32)) return pclink::ack(seq, "bad_json");

  abortUpdate();
  target = esp_ota_get_next_update_partition(nullptr);
  if (!target || size > target->size) return pclink::ack(seq, "no_space");
  // Effacement au fil de l'eau : pas de longue pause avant le premier ACK
  if (esp_ota_begin(target, OTA_WITH_SEQUENTIAL_WRITES, &handle_) != ESP_OK) return pclink::ack(seq, "ota_failed");

  expectedSize = size;
  received = 0;
  mbedtls_sha256_init(&sha);
  mbedtls_sha256_starts(&sha, 0);
  active = true;
  pclink::log("I", "mise a jour vers %s (%u octets) dans %s", doc["version"] | "?", size, target->label);
  ui::showUpdate(0);
  pclink::ack(seq);
}

static void otaChunk(uint8_t seq, const uint8_t *payload, size_t len) {
  if (!active) return pclink::ack(seq, "not_found");
  if (len < 4) return pclink::ack(seq, "bad_offset");
  uint32_t offset = payload[0] | (payload[1] << 8) | (payload[2] << 16) | ((uint32_t)payload[3] << 24);
  const uint8_t *data = payload + 4;
  size_t n = len - 4;

  if (offset + n == received) return pclink::ack(seq);  // bloc deja recu (ACK perdu)
  if (offset != received || received + n > expectedSize) return pclink::ack(seq, "bad_offset");

  if (esp_ota_write(handle_, data, n) != ESP_OK) {
    abortUpdate();
    return pclink::ack(seq, "ota_failed");
  }
  mbedtls_sha256_update(&sha, data, n);
  received += n;
  ui::showUpdate(received * 100 / expectedSize);
  pclink::ack(seq);
}

static void otaEnd(uint8_t seq) {
  if (!active) return pclink::ack(seq, "not_found");
  uint8_t digest[32];
  mbedtls_sha256_finish(&sha, digest);
  mbedtls_sha256_free(&sha);
  active = false;

  if (received != expectedSize || memcmp(digest, expectedSha, 32) != 0) {
    esp_ota_abort(handle_);
    ui::showUpdate(-1);
    return pclink::ack(seq, "sha_mismatch");
  }
  // esp_ota_end verifie aussi l'image (en-tete, somme de controle)
  if (esp_ota_end(handle_) != ESP_OK || esp_ota_set_boot_partition(target) != ESP_OK) {
    ui::showUpdate(-1);
    return pclink::ack(seq, "ota_failed");
  }

  pclink::ack(seq);
  Serial.flush();
  delay(200);
  esp_restart();
}

void begin() {
  bootMs = millis();
  esp_ota_img_states_t state;
  const esp_partition_t *running = esp_ota_get_running_partition();
  pending = esp_ota_get_state_partition(running, &state) == ESP_OK && state == ESP_OTA_IMG_PENDING_VERIFY;
}

void poll() {
  if (pending && millis() - bootMs > VERIFY_TIMEOUT_MS) {
    pclink::log("E", "nouvelle version non validee : retour a la precedente");
    Serial.flush();
    esp_ota_mark_app_invalid_rollback_and_reboot();
  }
}

void handle(uint8_t type, uint8_t seq, const uint8_t *payload, size_t len) {
  switch (type) {
    case proto::OTA_BEGIN: return otaBegin(seq, payload, len);
    case proto::OTA_CHUNK: return otaChunk(seq, payload, len);
    case proto::OTA_END: return otaEnd(seq);
    case proto::OTA_ABORT:
      abortUpdate();
      return pclink::ack(seq);
  }
}

void confirm() {
  if (!pending) return;
  esp_ota_mark_app_valid_cancel_rollback();
  pending = false;
  pclink::log("I", "nouvelle version validee");
}

void cancel() { abortUpdate(); }

bool pendingVerify() { return pending; }

const char *partition() { return esp_ota_get_running_partition()->label; }

}  // namespace ota
