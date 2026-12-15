// ESP32 Deck : firmware de l'appareil (Guition ESP32-4848S040).
// L'appareil affiche les touches et signale les appuis ; le logiciel PC execute les actions.
#include <Arduino.h>
#include <ArduinoJson.h>
#include <lvgl.h>

#include "display.h"
#include "ota.h"
#include "pclink.h"
#include "protocol.h"
#include "store.h"
#include "ui.h"

// Variantes de test de la mise a jour (voir platformio.ini) :
// 1 = plante au demarrage, 2 = ne repond jamais au PC
#ifndef DECK_TEST_FAIL
#define DECK_TEST_FAIL 0
#endif

#if DECK_TEST_FAIL == 1
static const char *FW_VERSION = "0.5.1-test-crash";
#elif DECK_TEST_FAIL == 2
static const char *FW_VERSION = "0.5.1-test-silent";
#else
static const char *FW_VERSION = "0.5.0";
#endif
static const uint32_t PC_TIMEOUT_MS = 6000;

static uint32_t lastFrameMs = 0;
static bool pcConnected = false;

static void sendInfo(uint8_t seq) {
  JsonDocument doc;
  doc["proto"] = proto::VERSION;
  doc["fw"] = FW_VERSION;
  doc["features"].add("stats");  // page de statistiques (SET_STATS)
  doc["board"] = "4848S040";
  JsonArray screen = doc["screen"].to<JsonArray>();
  screen.add(480);
  screen.add(480);
  doc["partition"] = ota::partition();
  doc["fsFree"] = store::freeBytes();
  String sha = ui::configSha();
  if (sha.isEmpty()) doc["configSha256"] = nullptr;
  else doc["configSha256"] = sha;
  pclink::replyJson(proto::INFO, seq, doc);
}

static void onFrame(uint8_t type, uint8_t seq, const uint8_t *payload, size_t len) {
  if (DECK_TEST_FAIL == 2) return;

  lastFrameMs = millis();
  if (!pcConnected) {
    pcConnected = true;
    ui::setConnected(true);
  }

  switch (type) {
    case proto::HELLO:
      ota::confirm();  // l'interface tourne et le PC se reconnecte : version validee
      sendInfo(seq);
      break;

    case proto::PING:
      pclink::reply(proto::PONG, seq, nullptr, 0);
      break;

    case proto::FILE_BEGIN:
    case proto::FILE_CHUNK:
    case proto::FILE_END:
    case proto::FILE_DELETE:
    case proto::FILE_LIST:
      store::handle(type, seq, payload, len);
      break;

    case proto::RELOAD:
      ui::reload();
      pclink::ack(seq);
      break;

    case proto::SET_STATE:
      pclink::ack(seq, ui::setState(payload, len) ? nullptr : "bad_json");
      break;

    case proto::SET_STATS:
      pclink::ack(seq, ui::setStats(payload, len) ? nullptr : "bad_json");
      break;

    case proto::SET_BRIGHTNESS: {
      JsonDocument doc;
      if (deserializeJson(doc, payload, len)) return pclink::ack(seq, "bad_json");
      display::setBrightness(doc["value"] | 70);
      pclink::ack(seq);
      break;
    }

    case proto::SHOW_PAGE: {
      JsonDocument doc;
      if (deserializeJson(doc, payload, len)) return pclink::ack(seq, "bad_json");
      pclink::ack(seq, ui::showPage(doc["page"] | "") ? nullptr : "not_found");
      break;
    }

    case proto::OTA_BEGIN:
    case proto::OTA_CHUNK:
    case proto::OTA_END:
    case proto::OTA_ABORT:
      ota::handle(type, seq, payload, len);
      break;

    default:
      pclink::ack(seq, "proto");
      break;
  }
}

void setup() {
  pclink::begin(onFrame);

  if (!display::begin()) {
    pclink::log("E", "initialisation de l'ecran impossible");
  }
  if (!store::begin()) {
    pclink::log("E", "montage LittleFS impossible");
  }

  if (DECK_TEST_FAIL == 1) abort();

  ui::begin();
  lv_timer_handler();  // premier rendu avant d'allumer : pas d'image parasite
  ui::lightUp();
  ota::begin();
}

void loop() {
  pclink::poll();

  if (pcConnected && millis() - lastFrameMs > PC_TIMEOUT_MS) {
    pcConnected = false;
    ota::cancel();
    ui::setConnected(false);
  }

  ota::poll();
  lv_timer_handler();
  delay(2);
}
