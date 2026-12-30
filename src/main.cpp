// ESP32 Deck : firmware de l'appareil (Guition ESP32-4848S040).
// L'appareil affiche les touches et signale les appuis ; le logiciel PC execute les actions.
#include <Arduino.h>
#include <ArduinoJson.h>
#include <lvgl.h>

#include <esp_system.h>

#include "display.h"
#include "gt911.h"
#include "ota.h"
#include "pclink.h"
#include "protocol.h"
#include "store.h"
#include "ui.h"
#include "web.h"

// Variantes de test de la mise a jour (voir platformio.ini) :
// 1 = plante au demarrage, 2 = ne repond jamais au PC
#ifndef DECK_TEST_FAIL
#define DECK_TEST_FAIL 0
#endif

#if DECK_TEST_FAIL == 1
static const char *FW_VERSION = "0.6.1-test-crash";
#elif DECK_TEST_FAIL == 2
static const char *FW_VERSION = "0.6.1-test-silent";
#else
static const char *FW_VERSION = "0.7.0";
#endif
static const uint32_t PC_TIMEOUT_MS = 6000;

static uint32_t lastFrameMs = 0;
static bool displayOk = false, storeOk = false;
static bool pcConnected = false;

static void sendInfo(uint8_t seq) {
  JsonDocument doc;
  doc["proto"] = proto::VERSION;
  doc["fw"] = FW_VERSION;
  doc["features"].add("stats");  // page de statistiques (SET_STATS)
  doc["features"].add("clock");  // horloge de veille (SET_CLOCK)
  doc["features"].add("diag");   // diagnostic (DIAG)
  doc["features"].add("web");    // page web recopiee (WEB_SHOW, WEB_FRAME)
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

static const char *resetReason() {
  switch (esp_reset_reason()) {
    case ESP_RST_POWERON: return "poweron";
    case ESP_RST_EXT: return "external";
    case ESP_RST_SW: return "software";
    case ESP_RST_PANIC: return "panic";
    case ESP_RST_INT_WDT: return "int_watchdog";
    case ESP_RST_TASK_WDT: return "task_watchdog";
    case ESP_RST_WDT: return "watchdog";
    case ESP_RST_DEEPSLEEP: return "deepsleep";
    case ESP_RST_BROWNOUT: return "brownout";
    case ESP_RST_SDIO: return "sdio";
    case ESP_RST_USB: return "usb";
    default: return "unknown";
  }
}

// Ce que le firmware sait de la carte, pour l'outil de diagnostic du PC
static void sendDiag(uint8_t seq, const uint8_t *payload, size_t len) {
  JsonDocument req;
  if (len && !deserializeJson(req, payload, len) && req["screen"].is<bool>()) ui::showDiagScreen(req["screen"]);

  JsonDocument doc;
  doc["fw"] = FW_VERSION;
  JsonObject chip = doc["chip"].to<JsonObject>();
  chip["model"] = ESP.getChipModel();
  chip["rev"] = ESP.getChipRevision();
  chip["cores"] = ESP.getChipCores();
  chip["mhz"] = ESP.getCpuFreqMHz();
  chip["sdk"] = ESP.getSdkVersion();
  JsonObject mem = doc["mem"].to<JsonObject>();
  mem["flash"] = ESP.getFlashChipSize();
  mem["psram"] = ESP.getPsramSize();
  mem["psramFree"] = ESP.getFreePsram();
  mem["heapFree"] = ESP.getFreeHeap();
  mem["heapMin"] = ESP.getMinFreeHeap();
  mem["heapMaxBlock"] = ESP.getMaxAllocHeap();
  doc["reset"] = resetReason();
  doc["uptime"] = millis() / 1000;
  doc["display"] = displayOk;
  doc["panel"] = "st7701_type9";
  JsonObject touch = doc["touch"].to<JsonObject>();
  touch["addr"] = gt911::address();
  char id[5];
  uint16_t xMax, yMax;
  if (gt911::info(id, xMax, yMax)) {
    touch["id"] = id;
    touch["xMax"] = xMax;
    touch["yMax"] = yMax;
  }
  touch["touches"] = gt911::touchCount();
  touch["errors"] = gt911::errorCount();
  JsonObject fs = doc["fs"].to<JsonObject>();
  fs["ok"] = storeOk;
  fs["free"] = store::freeBytes();
  JsonObject otaInfo = doc["ota"].to<JsonObject>();
  otaInfo["partition"] = ota::partition();
  otaInfo["pending"] = ota::pendingVerify();
  pclink::recentLogs(doc["logs"].to<JsonArray>());
  pclink::replyJson(proto::DIAG_INFO, seq, doc);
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

    case proto::DIAG:
      sendDiag(seq, payload, len);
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

    case proto::SET_CLOCK:
      pclink::ack(seq, ui::setClock(payload, len) ? nullptr : "bad_json");
      break;

    case proto::SHOW_PAGE: {
      JsonDocument doc;
      if (deserializeJson(doc, payload, len)) return pclink::ack(seq, "bad_json");
      pclink::ack(seq, ui::showPage(doc["page"] | "") ? nullptr : "not_found");
      break;
    }

    case proto::WEB_SHOW:
    case proto::WEB_FRAME:
      web::handle(type, seq, payload, len);
      break;

    case proto::OTA_BEGIN:
      web::hide();  // l'ecran de mise a jour doit rester visible
      ota::handle(type, seq, payload, len);
      break;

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

  displayOk = display::begin();
  if (!displayOk) {
    pclink::log("E", "initialisation de l'ecran impossible");
  }
  if (!gt911::address()) pclink::log("E", "tactile GT911 introuvable (ni 0x5D ni 0x14)");
  storeOk = store::begin();
  if (!storeOk) {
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
    web::hide();
    ui::setConnected(false);
  }

  ota::poll();
  // Page web affichee : l'image vient du PC, LVGL ne dessine plus par-dessus
  if (web::active()) web::poll();
  else lv_timer_handler();
  delay(2);
}
