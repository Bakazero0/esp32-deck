#include "web.h"

#include <ArduinoJson.h>
#include <esp_heap_caps.h>
#include <esp_jpeg_dec.h>
#include <lvgl.h>

#include "display.h"
#include "gt911.h"
#include "pclink.h"
#include "protocol.h"
#include "ui.h"

namespace web {

static const int SIZE = 480;
static const size_t MAX_JPEG = 192 * 1024;

// Gestes
static const int DRAG_START_PX = 12;         // au-delà, c'est un glissé et plus un toucher
static const uint32_t SCROLL_EVERY_MS = 40;  // un message de défilement au plus toutes les 40 ms
static const uint32_t EXIT_HOLD_MS = 1000;   // appui long immobile : retour aux touches
static const uint32_t TOUCH_EVERY_MS = 12;

static bool isReady = false;   // le PC envoie la page : les images arrivent, affichées seulement après open()
static bool hasFrame = false;  // une image complète a été reçue depuis que la page est prête
static bool isActive = false;  // la page occupe l'écran
static bool waitRelease = false;  // sortie demandée : on rend la main à LVGL une fois le doigt levé

static uint8_t *jpeg = nullptr;    // image en cours de réception
static uint16_t *pixels = nullptr;  // image décodée (RGB565), alignée sur 16 octets pour le décodeur
static uint16_t frameId = 0;
static uint32_t frameTotal = 0, frameGot = 0, frameStartMs = 0;
static bool frameBroken = false;

static bool pressed = false, dragging = false;
static int16_t startX, startY, lastX, lastY, pendX, pendY;
static uint32_t pressMs = 0, lastScrollMs = 0, lastTouchMs = 0;

static bool allocate() {
  if (!jpeg) jpeg = (uint8_t *)heap_caps_malloc(MAX_JPEG, MALLOC_CAP_SPIRAM | MALLOC_CAP_8BIT);
  if (!pixels) pixels = (uint16_t *)heap_caps_aligned_alloc(16, SIZE * SIZE * 2, MALLOC_CAP_SPIRAM | MALLOC_CAP_8BIT);
  return jpeg && pixels;
}

static void emit(const char *ev, JsonDocument &doc) {
  doc["ev"] = ev;
  pclink::emitJson(proto::WEB_EVENT, doc);
}

// La page arrive en arrière-plan : l'écran d'attente reste affiché (compte à rebours, bouton)
static void prepare() {
  if (isReady) return;
  isReady = true;
  hasFrame = false;
  frameTotal = frameGot = 0;
}

void open() {
  if (!isReady || isActive) return;
  isActive = true;
  waitRelease = false;
  pressed = dragging = false;
  // Dernière image reçue, ou écran noir en attendant la première ; LVGL ne dessine plus tant que la page est affichée
  if (!hasFrame) memset(pixels, 0, SIZE * SIZE * 2);
  display::drawFrame(pixels, SIZE, SIZE);
}

void hide() {
  isReady = false;
  hasFrame = false;
  if (!isActive) return;
  isActive = false;
  waitRelease = false;
  lv_obj_invalidate(lv_scr_act());
  lv_obj_invalidate(lv_layer_top());
}

bool active() { return isActive; }
bool ready() { return isReady; }

// Décode un JPEG de 480 pixels de large dans l'image, à partir de la ligne y.
// Une ligne fait 960 octets : chaque début de ligne reste aligné sur 16 octets, comme le veut le décodeur.
static const char *decodeAt(const uint8_t *data, size_t len, int y, int expectHeight) {
  jpeg_dec_config_t config = DEFAULT_JPEG_DEC_CONFIG();
  config.output_type = JPEG_PIXEL_FORMAT_RGB565_LE;
  jpeg_dec_handle_t dec = nullptr;
  if (jpeg_dec_open(&config, &dec) != JPEG_ERR_OK) return "decoder";
  jpeg_dec_io_t io = {};
  jpeg_dec_header_info_t info = {};
  const char *err = nullptr;
  io.inbuf = (uint8_t *)data;
  io.inbuf_len = len;
  if (jpeg_dec_parse_header(dec, &io, &info) != JPEG_ERR_OK) err = "header";
  else if (info.width != SIZE || y < 0 || y + info.height > SIZE || (expectHeight > 0 && info.height != expectHeight)) err = "size";
  else {
    io.outbuf = (uint8_t *)(pixels + y * SIZE);
    if (jpeg_dec_process(dec, &io) != JPEG_ERR_OK) err = "decode";
  }
  jpeg_dec_close(dec);
  return err;
}

// Décale l'image affichée : shift > 0, le contenu monte (la page descend)
static void shiftPixels(int shift) {
  if (shift == 0 || shift <= -SIZE || shift >= SIZE) return;
  size_t row = SIZE * 2;
  if (shift > 0) memmove(pixels, pixels + shift * SIZE, (SIZE - shift) * row);
  else memmove(pixels - shift * SIZE, pixels, (SIZE + shift) * row);
}

static uint16_t u16(const uint8_t *p) { return p[0] | (p[1] << 8); }
static uint32_t u32(const uint8_t *p) { return p[0] | (p[1] << 8) | (p[2] << 16) | ((uint32_t)p[3] << 24); }

// Mise à jour partielle : "W2", i16 décalage, u8 nombre de bandes, puis pour chacune u16 y, u16 hauteur, u32 taille,
// et enfin les JPEG des bandes les uns après les autres
static const char *applyUpdate(int &bands) {
  if (frameTotal < 5) return "short";
  int shift = (int16_t)u16(jpeg + 2);
  int count = jpeg[4];
  size_t pos = 5 + count * 8;
  if (pos > frameTotal) return "short";
  shiftPixels(shift);
  for (int i = 0; i < count; i++) {
    const uint8_t *b = jpeg + 5 + i * 8;
    int y = u16(b), h = u16(b + 2);
    uint32_t len = u32(b + 4);
    if (pos + len > frameTotal) return "short";
    if (const char *err = decodeAt(jpeg + pos, len, y, h)) return err;
    pos += len;
  }
  bands = count;
  return nullptr;
}

// Décodage puis affichage : image complète (JPEG) ou mise à jour partielle (W2)
static void present() {
  uint32_t t0 = millis();
  const char *err = nullptr;
  int bands = -1;  // -1 : image complète
  if (frameTotal >= 2 && jpeg[0] == 0xFF && jpeg[1] == 0xD8) err = decodeAt(jpeg, frameTotal, 0, SIZE);
  else if (frameTotal >= 2 && jpeg[0] == 'W' && jpeg[1] == '2') err = applyUpdate(bands);
  else err = "format";
  uint32_t t1 = millis();
  if (!err) hasFrame = true;
  if (!err && isActive) display::drawFrame(pixels, SIZE, SIZE);
  uint32_t t2 = millis();

  JsonDocument doc;
  doc["id"] = frameId;
  doc["bytes"] = frameTotal;
  doc["rx"] = t0 - frameStartMs;  // de la première à la dernière partie reçue
  doc["dec"] = t1 - t0;
  doc["draw"] = t2 - t1;
  doc["bands"] = bands;
  if (err) doc["err"] = err;
  emit("shown", doc);  // le PC attend ce message pour envoyer l'image suivante
}

// WEB_FRAME : u16 id, u32 taille totale, u32 position, puis les données
static void receiveChunk(const uint8_t *p, size_t len) {
  if (len < 10 || !isReady) return;
  uint16_t id = p[0] | (p[1] << 8);
  uint32_t total = p[2] | (p[3] << 8) | (p[4] << 16) | ((uint32_t)p[5] << 24);
  uint32_t offset = p[6] | (p[7] << 8) | (p[8] << 16) | ((uint32_t)p[9] << 24);
  const uint8_t *data = p + 10;
  size_t n = len - 10;

  if (offset == 0) {
    frameId = id;
    frameTotal = total;
    frameGot = 0;
    frameStartMs = millis();
    frameBroken = total == 0 || total > MAX_JPEG;
  }
  if (frameBroken || id != frameId || offset != frameGot || offset + n > frameTotal) {
    // partie perdue : on abandonne cette image, le PC enverra la suivante
    if (!frameBroken && id == frameId) {
      frameBroken = true;
      JsonDocument doc;
      doc["id"] = id;
      doc["err"] = "lost";
      emit("shown", doc);
    }
    return;
  }
  memcpy(jpeg + offset, data, n);
  frameGot += n;
  if (frameGot == frameTotal) present();
}

void handle(uint8_t type, uint8_t seq, const uint8_t *payload, size_t len) {
  if (type == proto::WEB_FRAME) return receiveChunk(payload, len);  // sans réponse : les parties s'enchaînent

  JsonDocument doc;
  if (deserializeJson(doc, payload, len)) return pclink::ack(seq, "bad_json");
  if (doc["show"] | false) {
    if (!ui::currentIsWeb()) return pclink::ack(seq, "not_web");  // l'utilisateur a déjà changé de page
    if (!allocate()) return pclink::ack(seq, "no_space");
    prepare();
    pclink::ack(seq);
    ui::webReady();  // compte à rebours sur l'écran d'attente, ou ouverture tout de suite si on l'a demandée
    return;
  } else {
    bool wasReady = isReady;
    hide();
    pclink::ack(seq);
    if (wasReady) ui::webReady();  // l'écran d'attente perd son compte à rebours
    return;
  }
  pclink::ack(seq);
}

static void touchPoll() {
  uint32_t now = millis();
  if (now - lastTouchMs < TOUCH_EVERY_MS) return;
  lastTouchMs = now;
  int16_t x, y;
  bool down = gt911::read(x, y);

  if (waitRelease) {
    if (!down) {
      hide();  // LVGL reprend sans recevoir l'appui qui a servi à sortir
      ui::webExited();
    }
    return;
  }

  if (down && !pressed) {
    pressed = true;
    dragging = false;
    startX = lastX = pendX = x;
    startY = lastY = pendY = y;
    pressMs = now;
    return;
  }

  if (down && pressed) {
    if (!dragging && (abs(x - startX) > DRAG_START_PX || abs(y - startY) > DRAG_START_PX)) dragging = true;
    pendX = x;
    pendY = y;
    if (dragging && now - lastScrollMs >= SCROLL_EVERY_MS && (pendX != lastX || pendY != lastY)) {
      JsonDocument doc;
      doc["dx"] = lastX - pendX;  // le doigt monte : la page descend
      doc["dy"] = lastY - pendY;
      doc["x"] = pendX;
      doc["y"] = pendY;
      emit("scroll", doc);
      lastX = pendX;
      lastY = pendY;
      lastScrollMs = now;
    }
    if (!dragging && now - pressMs >= EXIT_HOLD_MS) {
      pressed = false;
      waitRelease = true;
      JsonDocument doc;
      emit("exit", doc);
    }
    return;
  }

  if (!down && pressed) {
    pressed = false;
    JsonDocument doc;
    if (dragging) {
      if (pendX != lastX || pendY != lastY) {
        doc["dx"] = lastX - pendX;
        doc["dy"] = lastY - pendY;
        doc["x"] = pendX;
        doc["y"] = pendY;
        emit("scroll", doc);
      }
    } else {
      doc["x"] = startX;
      doc["y"] = startY;
      emit("tap", doc);
    }
  }
}

void poll() {
  if (isActive) touchPoll();
}

}  // namespace web
