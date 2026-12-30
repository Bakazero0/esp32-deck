#include "ui.h"

#include <ArduinoJson.h>
#include <LittleFS.h>
#include <lvgl.h>

#include <map>
#include <vector>

#include "display.h"
#include "pclink.h"
#include "protocol.h"
#include "store.h"
#include "web.h"

namespace ui {

// --- Couleurs (reprises de la maquette) ---
static bool webOpenNow = false;  // écran d'attente d'une page web touché : l'afficher dès qu'elle arrive

static const uint32_t C_BG = 0x0b0d10;
static const uint32_t C_TILE = 0x1c2027;
static const uint32_t C_TILE_BORDER = 0x2a2f38;
static const uint32_t C_TILE_PRESSED = 0x2a303a;
static const uint32_t C_TEXT = 0xe6e8eb;
static const uint32_t C_LABEL = 0xc9cdd3;
static const uint32_t C_MUTED = 0x8a919c;
static const uint32_t C_ACCENT = 0x3b82f6;
static const uint32_t C_ACCENT_BG = 0x13243f;
static const uint32_t C_ALERT = 0xef4444;
static const uint32_t C_ALERT_BG = 0x3a1416;
static const uint32_t C_ALERT_TEXT = 0xfecaca;
static const uint32_t C_CONNECTED = 0x22c55e;
static const uint32_t C_DOT_OFF = 0x343a44;
static const uint32_t C_CREDIT = 0x4b5360;

static const char *CONFIG_PATH = "/config.json";
static const char *APP_URL = "https://github.com/Bakazero0/esp32-deck";
static const char *APP_ADDRESS = "github.com/Bakazero0/esp32-deck";

// --- Configuration ---
struct ButtonCfg {
  int pos;
  String id, label, icon, nav;
};

struct StatCfg {
  String id, name;
};

struct PageCfg {
  String id, name, parent;
  std::vector<ButtonCfg> buttons;
  std::vector<StatCfg> stats;  // page de statistiques si non vide
  bool web = false;            // page web : les images viennent du PC (voir web.cpp)
};

// Valeur d'une statistique envoyee par le PC (SET_STATS)
struct StatValue {
  String value, style;
};

// Surcharge d'apparence envoyee par le PC (SET_STATE)
struct ButtonState {
  String style, label, icon;
};

static int cols = 4, rows = 3;
static std::vector<PageCfg> pages;
static String startPage;
static String cfgSha;
static std::map<String, ButtonState> states;
static std::map<String, StatValue> statValues;
static std::map<String, lv_img_dsc_t *> icons;
static int current = -1;
static bool connected = false;
static int brightness = 70;
static bool lit = false;  // retroeclairage allume apres le premier rendu

// --- Objets LVGL ---
struct Tile {
  lv_obj_t *obj;
  lv_obj_t *img;
  lv_obj_t *label;
  const ButtonCfg *cfg;  // nullptr pour la touche retour
};

static lv_obj_t *statusDot, *titleLabel, *statusLabel;
static lv_obj_t *grid, *dots, *emptyMsg;
static std::vector<Tile> tiles;

struct StatCard {
  lv_obj_t *obj;
  lv_obj_t *value;
  const StatCfg *cfg;
};
static std::vector<StatCard> cards;
static lv_coord_t colDsc[5], rowDsc[4];

static void render();

// --- Icones : fichiers DKI1 (RGB565 + alpha), chargees en PSRAM ---
static lv_img_dsc_t *loadIcon(const String &path) {
  if (path.isEmpty()) return nullptr;
  auto it = icons.find(path);
  if (it != icons.end()) return it->second;

  File f = LittleFS.open(path, "r");
  if (!f) return nullptr;
  uint8_t h[12];
  if (f.read(h, sizeof(h)) != sizeof(h) || memcmp(h, "DKI1", 4) != 0 || h[8] != 1) return nullptr;
  uint16_t w = h[4] | (h[5] << 8);
  uint16_t ht = h[6] | (h[7] << 8);
  if (w == 0 || ht == 0 || w > 160 || ht > 160) return nullptr;

  size_t size = (size_t)w * ht * 3;
  auto *data = (uint8_t *)ps_malloc(size);
  if (!data) return nullptr;
  if (f.read(data, size) != size) {
    free(data);
    return nullptr;
  }
  auto *dsc = (lv_img_dsc_t *)calloc(1, sizeof(lv_img_dsc_t));
  dsc->header.cf = LV_IMG_CF_TRUE_COLOR_ALPHA;
  dsc->header.w = w;
  dsc->header.h = ht;
  dsc->data_size = size;
  dsc->data = data;
  icons[path] = dsc;
  return dsc;
}

static void freeIcons() {
  for (auto &kv : icons) {
    free((void *)kv.second->data);
    free(kv.second);
  }
  icons.clear();
  lv_img_cache_invalidate_src(nullptr);
}

// --- Configuration ---
static int findPage(const String &id) {
  for (size_t i = 0; i < pages.size(); i++)
    if (pages[i].id == id) return i;
  return -1;
}

static void loadConfig() {
  pages.clear();
  startPage = "";
  cfgSha = store::sha256File(CONFIG_PATH);

  File f = LittleFS.open(CONFIG_PATH, "r");
  if (!f) return;
  JsonDocument doc;
  DeserializationError err = deserializeJson(doc, f);
  if (err) {
    pclink::log("E", "config.json invalide : %s", err.c_str());
    return;
  }

  cols = strcmp(doc["grid"] | "4x3", "3x3") == 0 ? 3 : 4;
  rows = 3;
  brightness = doc["brightness"] | 70;

  for (JsonObject p : doc["pages"].as<JsonArray>()) {
    PageCfg page;
    page.id = p["id"] | "";
    page.name = p["name"] | "";
    page.parent = p["parent"] | "";
    page.web = p["web"] | false;
    if (page.id.isEmpty()) continue;
    for (JsonObject b : p["buttons"].as<JsonArray>()) {
      ButtonCfg btn;
      btn.pos = b["pos"] | -1;
      btn.id = b["id"] | "";
      btn.label = b["label"] | "";
      btn.icon = b["icon"] | "";
      btn.nav = b["nav"] | "";
      if (btn.pos >= 0 && btn.pos < cols * rows) page.buttons.push_back(btn);
    }
    for (JsonObject st : p["stats"].as<JsonArray>()) {
      StatCfg stat;
      stat.id = st["id"] | "";
      stat.name = st["name"] | "";
      if (!stat.id.isEmpty() && page.stats.size() < 6) page.stats.push_back(stat);
    }
    pages.push_back(page);
  }
  startPage = doc["startPage"] | (pages.empty() ? "" : pages[0].id.c_str());
}

// Page racine (sans parent) dont descend une page
static int rootOf(int index) {
  for (int guard = 0; index >= 0 && !pages[index].parent.isEmpty() && guard < 16; guard++) {
    int parent = findPage(pages[index].parent);
    if (parent < 0) break;
    index = parent;
  }
  return index;
}

// --- Navigation ---
static void goToPage(int index, bool notify) {
  if (index < 0 || index >= (int)pages.size()) return;
  web::hide();  // la page web suivante, s'il y en a une, sera renvoyée par le PC
  webOpenNow = false;
  current = index;
  render();
  if (notify) {
    JsonDocument doc;
    doc["page"] = pages[index].id;
    pclink::emitJson(proto::PAGE, doc);
  }
}

// Les changements de page sont differes : on ne detruit pas une touche
// pendant que LVGL traite son evenement.
static void asyncGoTo(void *index) { goToPage((int)(intptr_t)index, true); }

static void requestPage(int index) {
  if (index >= 0) lv_async_call(asyncGoTo, (void *)(intptr_t)index);
}

static void swipe(int direction) {
  if (current < 0 || !pages[current].parent.isEmpty()) return;
  std::vector<int> roots;
  for (size_t i = 0; i < pages.size(); i++)
    if (pages[i].parent.isEmpty()) roots.push_back(i);
  for (size_t i = 0; i < roots.size(); i++) {
    if (roots[i] != current) continue;
    int next = (int)i + direction;
    if (next >= 0 && next < (int)roots.size()) requestPage(roots[next]);
    return;
  }
}

// --- Apparence d'une touche ---
static void applyLook(Tile &t) {
  uint32_t bg = C_TILE, border = C_TILE_BORDER, text = C_LABEL;
  String label = t.cfg ? t.cfg->label : String(LV_SYMBOL_LEFT " Retour");
  String icon = t.cfg ? t.cfg->icon : String();

  if (t.cfg) {
    auto it = states.find(t.cfg->id);
    if (it != states.end()) {
      const ButtonState &s = it->second;
      if (s.style == "accent") {
        bg = C_ACCENT_BG, border = C_ACCENT, text = C_TEXT;
      } else if (s.style == "alert") {
        bg = C_ALERT_BG, border = C_ALERT, text = C_ALERT_TEXT;
      }
      if (!s.label.isEmpty()) label = s.label;
      if (!s.icon.isEmpty()) icon = s.icon;
    }
  }

  lv_obj_set_style_bg_color(t.obj, lv_color_hex(bg), 0);
  lv_obj_set_style_bg_color(t.obj, bg == C_TILE ? lv_color_hex(C_TILE_PRESSED) : lv_color_lighten(lv_color_hex(bg), LV_OPA_20),
                            LV_STATE_PRESSED);
  lv_obj_set_style_border_color(t.obj, lv_color_hex(border), 0);
  lv_obj_set_style_text_color(t.label, lv_color_hex(text), 0);
  lv_label_set_text(t.label, label.c_str());

  lv_img_dsc_t *dsc = loadIcon(icon);
  if (dsc) {
    lv_img_set_src(t.img, dsc);
    lv_obj_clear_flag(t.img, LV_OBJ_FLAG_HIDDEN);
  } else {
    lv_obj_add_flag(t.img, LV_OBJ_FLAG_HIDDEN);
  }
}

// --- Ecran d'aide : ou trouver l'application PC ---
static lv_obj_t *helpPanel = nullptr;

static void hideHelp() {
  if (helpPanel) lv_obj_del_async(helpPanel);  // parfois appele depuis son propre bouton
  helpPanel = nullptr;
}

static lv_obj_t *helpText(const char *text, uint32_t color, const lv_font_t *font) {
  lv_obj_t *label = lv_label_create(helpPanel);
  lv_obj_set_style_text_font(label, font, 0);
  lv_obj_set_style_text_color(label, lv_color_hex(color), 0);
  lv_obj_set_style_text_align(label, LV_TEXT_ALIGN_CENTER, 0);
  lv_label_set_text(label, text);
  return label;
}

static void showHelp() {
  if (helpPanel || connected) return;
  helpPanel = lv_obj_create(lv_layer_top());
  lv_obj_remove_style_all(helpPanel);
  lv_obj_set_size(helpPanel, 480, 480);
  lv_obj_set_style_bg_color(helpPanel, lv_color_hex(C_BG), 0);
  lv_obj_set_style_bg_opa(helpPanel, LV_OPA_COVER, 0);
  lv_obj_add_flag(helpPanel, LV_OBJ_FLAG_CLICKABLE);
  lv_obj_clear_flag(helpPanel, LV_OBJ_FLAG_SCROLLABLE);
  lv_obj_set_flex_flow(helpPanel, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_flex_align(helpPanel, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
  lv_obj_set_style_pad_row(helpPanel, 16, 0);

  helpText("Aucun PC connecté", C_TEXT, &deck_font_16);
  helpText("Lancez ESP32 Deck sur l'ordinateur,\nou installez-le depuis cette adresse :", C_MUTED, &deck_font_14);

  // Fond blanc avec marge : necessaire pour que les telephones reconnaissent le code
  lv_obj_t *frame = lv_obj_create(helpPanel);
  lv_obj_remove_style_all(frame);
  lv_obj_set_size(frame, 204, 204);
  lv_obj_set_style_radius(frame, 10, 0);
  lv_obj_set_style_bg_color(frame, lv_color_white(), 0);
  lv_obj_set_style_bg_opa(frame, LV_OPA_COVER, 0);
  lv_obj_t *qr = lv_qrcode_create(frame, 172, lv_color_black(), lv_color_white());
  lv_qrcode_update(qr, APP_URL, strlen(APP_URL));
  lv_obj_center(qr);

  helpText(APP_ADDRESS, C_TEXT, &deck_font_16);

  if (current < 0) return;  // sans configuration, il n'y a rien a montrer derriere
  lv_obj_t *back = lv_obj_create(helpPanel);
  lv_obj_remove_style_all(back);
  lv_obj_set_size(back, 140, 48);
  lv_obj_set_style_radius(back, 12, 0);
  lv_obj_set_style_bg_color(back, lv_color_hex(C_TILE), 0);
  lv_obj_set_style_bg_color(back, lv_color_hex(C_TILE_PRESSED), LV_STATE_PRESSED);
  lv_obj_set_style_bg_opa(back, LV_OPA_COVER, 0);
  lv_obj_add_flag(back, LV_OBJ_FLAG_CLICKABLE);
  lv_obj_add_event_cb(back, [](lv_event_t *) { hideHelp(); }, LV_EVENT_CLICKED, nullptr);
  lv_obj_t *label = lv_label_create(back);
  lv_obj_set_style_text_color(label, lv_color_hex(C_LABEL), 0);
  lv_label_set_text(label, LV_SYMBOL_LEFT " Retour");
  lv_obj_center(label);
}

static void sendButton(const ButtonCfg &cfg, const char *ev) {
  JsonDocument doc;
  doc["page"] = pages[current].id;
  doc["btn"] = cfg.id;
  doc["ev"] = ev;
  pclink::emitJson(proto::BUTTON, doc);
}

static void tileEvent(lv_event_t *e) {
  lv_event_code_t code = lv_event_get_code(e);
  Tile &t = tiles[(int)(intptr_t)lv_event_get_user_data(e)];

  if (!t.cfg) {  // touche retour
    if (code == LV_EVENT_CLICKED) requestPage(findPage(pages[current].parent));
    return;
  }
  if (!t.cfg->nav.isEmpty()) {  // dossier : navigation locale
    if (code == LV_EVENT_CLICKED) requestPage(findPage(t.cfg->nav));
    return;
  }
  if (!connected) {  // l'action ne peut pas s'executer : on explique pourquoi
    if (code == LV_EVENT_SHORT_CLICKED) showHelp();
    return;
  }
  switch (code) {
    case LV_EVENT_PRESSED: sendButton(*t.cfg, "down"); break;
    case LV_EVENT_RELEASED: sendButton(*t.cfg, "up"); break;
    case LV_EVENT_SHORT_CLICKED: sendButton(*t.cfg, "click"); break;
    case LV_EVENT_LONG_PRESSED: sendButton(*t.cfg, "long"); break;
    default: break;
  }
}

static void gestureEvent(lv_event_t *e) {
  lv_dir_t dir = lv_indev_get_gesture_dir(lv_indev_get_act());
  if (dir == LV_DIR_LEFT) swipe(1);
  else if (dir == LV_DIR_RIGHT) swipe(-1);
}

static void addTile(int pos, const ButtonCfg *cfg) {
  lv_obj_t *obj = lv_obj_create(grid);
  lv_obj_set_grid_cell(obj, LV_GRID_ALIGN_STRETCH, pos % cols, 1, LV_GRID_ALIGN_STRETCH, pos / cols, 1);
  lv_obj_clear_flag(obj, LV_OBJ_FLAG_SCROLLABLE);
  lv_obj_set_style_radius(obj, 14, 0);
  lv_obj_set_style_border_width(obj, 2, 0);
  lv_obj_set_style_pad_all(obj, 6, 0);
  lv_obj_set_style_pad_row(obj, 8, 0);
  lv_obj_set_flex_flow(obj, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_flex_align(obj, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);

  lv_obj_t *img = lv_img_create(obj);
  lv_obj_t *label = lv_label_create(obj);
  lv_obj_set_width(label, LV_PCT(100));
  lv_label_set_long_mode(label, LV_LABEL_LONG_DOT);
  lv_obj_set_style_text_align(label, LV_TEXT_ALIGN_CENTER, 0);
  lv_obj_set_style_text_font(label, cols == 3 ? &deck_font_16 : &deck_font_14, 0);

  tiles.push_back({obj, img, label, cfg});
  int index = tiles.size() - 1;
  lv_obj_add_event_cb(obj, tileEvent, LV_EVENT_ALL, (void *)(intptr_t)index);
  applyLook(tiles[index]);
}

// --- Page de statistiques : 2 colonnes x 3 rangees ---
static void applyStat(StatCard &c) {
  uint32_t bg = C_TILE, border = C_TILE_BORDER, text = C_TEXT;
  const char *value = "—";
  auto it = statValues.find(c.cfg->id);
  if (it != statValues.end()) {
    const StatValue &v = it->second;
    if (v.style == "accent") bg = C_ACCENT_BG, border = C_ACCENT;
    else if (v.style == "alert") bg = C_ALERT_BG, border = C_ALERT, text = C_ALERT_TEXT;
    else if (v.style == "muted") text = C_MUTED;
    if (!v.value.isEmpty()) value = v.value.c_str();
  }
  lv_obj_set_style_bg_color(c.obj, lv_color_hex(bg), 0);
  lv_obj_set_style_border_color(c.obj, lv_color_hex(border), 0);
  lv_obj_set_style_text_color(c.value, lv_color_hex(text), 0);
  if (strcmp(lv_label_get_text(c.value), value) == 0) return;

  // Pseudo long : plus petit, sur deux lignes au plus, puis coupe avec des points
  lv_coord_t width = lv_obj_get_content_width(c.obj);
  lv_point_t size;
  lv_txt_get_size(&size, value, &deck_font_30, 0, 0, LV_COORD_MAX, LV_TEXT_FLAG_NONE);
  // Hauteur toujours explicite : en taille automatique, LVGL garde parfois celle du texte precedent
  const lv_font_t *font = &deck_font_30;
  lv_coord_t height = lv_font_get_line_height(font);
  if (size.x > width) {
    // 22 px sur 2 lignes, sinon 16 px sur 3 lignes : un pseudo Twitch (25 caracteres) tient toujours en entier
    font = &deck_font_22;
    int lines = 2;
    lv_txt_get_size(&size, value, font, 0, 0, width, LV_TEXT_FLAG_NONE);
    if (size.y > lines * lv_font_get_line_height(font)) {
      font = &deck_font_16;
      lines = 3;
      lv_txt_get_size(&size, value, font, 0, 0, width, LV_TEXT_FLAG_NONE);
    }
    height = LV_MIN(size.y, lines * lv_font_get_line_height(font));
  }
  lv_obj_set_style_text_font(c.value, font, 0);
  lv_obj_set_height(c.value, height);
  lv_label_set_text(c.value, value);
}

static void addCard(int index, const StatCfg *cfg) {
  lv_obj_t *obj = lv_obj_create(grid);
  lv_obj_set_grid_cell(obj, LV_GRID_ALIGN_STRETCH, index % 2, 1, LV_GRID_ALIGN_STRETCH, index / 2, 1);
  lv_obj_clear_flag(obj, LV_OBJ_FLAG_SCROLLABLE);
  lv_obj_clear_flag(obj, LV_OBJ_FLAG_CLICKABLE);
  lv_obj_set_style_radius(obj, 14, 0);
  lv_obj_set_style_border_width(obj, 2, 0);
  lv_obj_set_style_pad_hor(obj, 14, 0);
  lv_obj_set_style_pad_ver(obj, 12, 0);

  lv_obj_t *name = lv_label_create(obj);
  lv_obj_set_width(name, LV_PCT(100));
  lv_label_set_long_mode(name, LV_LABEL_LONG_DOT);
  lv_obj_set_style_text_font(name, &deck_font_14, 0);
  lv_obj_set_style_text_color(name, lv_color_hex(C_MUTED), 0);
  lv_label_set_text(name, cfg->name.c_str());
  lv_obj_align(name, LV_ALIGN_TOP_LEFT, 0, 0);

  lv_obj_t *value = lv_label_create(obj);
  lv_obj_set_width(value, LV_PCT(100));
  lv_label_set_long_mode(value, LV_LABEL_LONG_DOT);
  lv_obj_set_style_text_font(value, &deck_font_30, 0);
  lv_label_set_text(value, "");
  lv_obj_align(value, LV_ALIGN_BOTTOM_LEFT, 0, 0);

  cards.push_back({obj, value, cfg});
  lv_obj_update_layout(obj);  // largeur connue pour choisir la taille du texte
  applyStat(cards.back());
}

static void renderStats(const PageCfg &page) {
  static lv_coord_t statCols[] = {LV_GRID_FR(1), LV_GRID_FR(1), LV_GRID_TEMPLATE_LAST};
  static lv_coord_t statRows[] = {LV_GRID_FR(1), LV_GRID_FR(1), LV_GRID_FR(1), LV_GRID_TEMPLATE_LAST};
  lv_obj_set_grid_dsc_array(grid, statCols, statRows);
  lv_obj_set_style_pad_column(grid, 12, 0);
  lv_obj_set_style_pad_row(grid, 12, 0);
  for (size_t i = 0; i < page.stats.size(); i++) addCard(i, &page.stats[i]);
}

// --- Page web : en attendant les images du PC ---
// Page web : quelques secondes sur l'écran d'attente avant de l'afficher, pour pouvoir passer à la page suivante
static const int WEB_DELAY_S = 3;
static lv_timer_t *webTimer = nullptr;
static lv_obj_t *webText = nullptr;
static int webLeft = 0;

static void cancelWebTimer() {
  if (webTimer) lv_timer_del(webTimer);
  webTimer = nullptr;
}

static void setWebCountdown() {
  lv_label_set_text_fmt(webText, "Affichage dans %d s\n\nGlissez pour changer de page.\nSur la page, un appui long\nramène aux touches.", webLeft);
}

static void openWeb() {
  cancelWebTimer();
  web::open();
}

static void webTick(lv_timer_t *) {
  if (!web::ready() || current < 0 || !pages[current].web) return cancelWebTimer();
  if (--webLeft <= 0) return openWeb();
  setWebCountdown();
}

static void webPlaceholderTouched(lv_event_t *) {
  if (current < 0 || !pages[current].web) return;
  if (web::ready()) return openWeb();
  // Pas encore envoyée (ou quittée par un appui long) : on la redemande, elle s'affichera dès son arrivée
  if (!connected) return;
  webOpenNow = true;
  JsonDocument doc;
  doc["page"] = pages[current].id;
  pclink::emitJson(proto::PAGE, doc);
}

static void renderWeb() {
  cancelWebTimer();
  static lv_coord_t one[] = {LV_GRID_FR(1), LV_GRID_TEMPLATE_LAST};
  lv_obj_set_grid_dsc_array(grid, one, one);
  lv_obj_t *panel = lv_obj_create(grid);
  lv_obj_remove_style_all(panel);
  lv_obj_set_grid_cell(panel, LV_GRID_ALIGN_STRETCH, 0, 1, LV_GRID_ALIGN_STRETCH, 0, 1);
  lv_obj_set_style_radius(panel, 14, 0);
  lv_obj_set_style_bg_color(panel, lv_color_hex(C_TILE), 0);
  lv_obj_set_style_bg_color(panel, lv_color_hex(C_TILE_PRESSED), LV_STATE_PRESSED);
  lv_obj_set_style_bg_opa(panel, LV_OPA_COVER, 0);
  lv_obj_set_style_border_color(panel, lv_color_hex(C_TILE_BORDER), 0);
  lv_obj_set_style_border_width(panel, 2, 0);
  lv_obj_add_flag(panel, LV_OBJ_FLAG_CLICKABLE);
  lv_obj_clear_flag(panel, LV_OBJ_FLAG_SCROLLABLE);
  lv_obj_add_flag(panel, LV_OBJ_FLAG_GESTURE_BUBBLE);  // glisser change toujours de page
  lv_obj_add_event_cb(panel, webPlaceholderTouched, LV_EVENT_SHORT_CLICKED, nullptr);
  lv_obj_set_flex_flow(panel, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_flex_align(panel, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
  lv_obj_set_style_pad_row(panel, 14, 0);

  lv_obj_t *title = lv_label_create(panel);
  lv_obj_set_style_text_font(title, &deck_font_22, 0);
  lv_obj_set_style_text_color(title, lv_color_hex(C_TEXT), 0);
  lv_label_set_text(title, "Page web");

  lv_obj_t *text = lv_label_create(panel);
  lv_obj_set_style_text_font(text, &deck_font_16, 0);
  lv_obj_set_style_text_color(text, lv_color_hex(C_MUTED), 0);
  lv_obj_set_style_text_align(text, LV_TEXT_ALIGN_CENTER, 0);
  lv_obj_set_width(text, 380);
  lv_label_set_long_mode(text, LV_LABEL_LONG_WRAP);
  webText = text;
  if (web::ready()) {
    webLeft = WEB_DELAY_S;
    setWebCountdown();
    webTimer = lv_timer_create(webTick, 1000, nullptr);

    // Bouton seulement dessiné : c'est tout le panneau qui réagit au toucher
    lv_obj_t *button = lv_obj_create(panel);
    lv_obj_remove_style_all(button);
    lv_obj_clear_flag(button, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_set_size(button, LV_SIZE_CONTENT, LV_SIZE_CONTENT);
    lv_obj_set_style_radius(button, 12, 0);
    lv_obj_set_style_bg_color(button, lv_color_hex(C_ACCENT_BG), 0);
    lv_obj_set_style_bg_opa(button, LV_OPA_COVER, 0);
    lv_obj_set_style_border_color(button, lv_color_hex(C_ACCENT), 0);
    lv_obj_set_style_border_width(button, 2, 0);
    lv_obj_set_style_pad_hor(button, 22, 0);
    lv_obj_set_style_pad_ver(button, 12, 0);
    lv_obj_t *label = lv_label_create(button);
    lv_obj_set_style_text_font(label, &deck_font_16, 0);
    lv_obj_set_style_text_color(label, lv_color_hex(C_TEXT), 0);
    lv_label_set_text(label, "Afficher maintenant");
  } else {
    lv_label_set_text(text, connected ? "Ouverture de la page…\n\nTouchez pour l'afficher.\nSur la page, un appui long\nramène aux touches."
                                      : "Lancez ESP32 Deck sur le PC\npour afficher cette page.");
  }
}

static void renderHeader() {
  lv_obj_set_style_bg_color(statusDot, lv_color_hex(connected ? C_CONNECTED : C_DOT_OFF), 0);
  lv_label_set_text(statusLabel, connected ? "PC connecté" : "PC déconnecté");
  if (current < 0) {
    lv_label_set_text(titleLabel, "ESP32 Deck");
  } else if ((!pages[current].stats.empty() || pages[current].web) && !pages[current].parent.isEmpty()) {
    // Page de statistiques ou page web ouverte depuis un dossier : pas de touche retour, le titre en sert
    lv_label_set_text_fmt(titleLabel, LV_SYMBOL_LEFT " %s", pages[current].name.c_str());
  } else {
    lv_label_set_text(titleLabel, pages[current].name.c_str());
  }
}

static void renderDots() {
  lv_obj_clean(dots);
  if (current < 0) return;
  int root = rootOf(current);
  for (size_t i = 0; i < pages.size(); i++) {
    if (!pages[i].parent.isEmpty()) continue;
    lv_obj_t *dot = lv_obj_create(dots);
    bool active = (int)i == root;
    lv_obj_set_size(dot, active ? 18 : 6, 6);
    lv_obj_set_style_radius(dot, 3, 0);
    lv_obj_set_style_border_width(dot, 0, 0);
    lv_obj_set_style_bg_color(dot, lv_color_hex(active ? C_ACCENT : C_DOT_OFF), 0);
  }
}

static void render() {
  lv_obj_clean(grid);
  tiles.clear();
  tiles.reserve(cols * rows);  // les index des evenements restent valides
  cards.clear();
  cards.reserve(6);

  for (int i = 0; i < cols; i++) colDsc[i] = LV_GRID_FR(1);
  colDsc[cols] = LV_GRID_TEMPLATE_LAST;
  for (int i = 0; i < rows; i++) rowDsc[i] = LV_GRID_FR(1);
  rowDsc[rows] = LV_GRID_TEMPLATE_LAST;
  lv_obj_set_grid_dsc_array(grid, colDsc, rowDsc);
  lv_obj_set_style_pad_column(grid, cols == 3 ? 14 : 10, 0);
  lv_obj_set_style_pad_row(grid, cols == 3 ? 14 : 10, 0);

  if (current < 0) {
    lv_obj_clear_flag(emptyMsg, LV_OBJ_FLAG_HIDDEN);
  } else {
    lv_obj_add_flag(emptyMsg, LV_OBJ_FLAG_HIDDEN);
    const PageCfg &page = pages[current];
    if (page.web) {
      renderWeb();
      renderHeader();
      renderDots();
      return;
    }
    if (!page.stats.empty()) {
      renderStats(page);
      renderHeader();
      renderDots();
      return;
    }
    bool hasBack = !page.parent.isEmpty();
    if (hasBack) addTile(0, nullptr);
    for (const ButtonCfg &b : page.buttons) {
      if (hasBack && b.pos == 0) continue;
      addTile(b.pos, &b);
    }
  }
  renderHeader();
  renderDots();
}

// --- API ---
void begin() {
  lv_obj_t *scr = lv_scr_act();
  lv_obj_set_style_bg_color(scr, lv_color_hex(C_BG), 0);
  lv_obj_clear_flag(scr, LV_OBJ_FLAG_SCROLLABLE);
  lv_obj_add_event_cb(scr, gestureEvent, LV_EVENT_GESTURE, nullptr);

  lv_obj_t *header = lv_obj_create(scr);
  lv_obj_remove_style_all(header);
  lv_obj_set_size(header, 448, 28);
  lv_obj_set_pos(header, 16, 16);

  statusDot = lv_obj_create(header);
  lv_obj_remove_style_all(statusDot);
  lv_obj_set_size(statusDot, 8, 8);
  lv_obj_set_style_radius(statusDot, LV_RADIUS_CIRCLE, 0);
  lv_obj_set_style_bg_opa(statusDot, LV_OPA_COVER, 0);
  lv_obj_align(statusDot, LV_ALIGN_LEFT_MID, 0, 0);

  titleLabel = lv_label_create(header);
  lv_obj_set_style_text_font(titleLabel, &deck_font_16, 0);
  lv_obj_set_style_text_color(titleLabel, lv_color_hex(C_TEXT), 0);
  lv_obj_align(titleLabel, LV_ALIGN_LEFT_MID, 16, 0);
  lv_obj_add_flag(titleLabel, LV_OBJ_FLAG_CLICKABLE);
  lv_obj_set_ext_click_area(titleLabel, 12);
  lv_obj_add_event_cb(
      titleLabel,
      [](lv_event_t *) {
        if (current >= 0 && (!pages[current].stats.empty() || pages[current].web)) requestPage(findPage(pages[current].parent));
      },
      LV_EVENT_CLICKED, nullptr);

  statusLabel = lv_label_create(header);
  lv_obj_set_style_text_font(statusLabel, &deck_font_14, 0);
  lv_obj_set_style_text_color(statusLabel, lv_color_hex(C_MUTED), 0);
  lv_obj_align(statusLabel, LV_ALIGN_RIGHT_MID, 0, 0);
  lv_obj_add_flag(statusLabel, LV_OBJ_FLAG_CLICKABLE);
  lv_obj_set_ext_click_area(statusLabel, 12);
  lv_obj_add_event_cb(statusLabel, [](lv_event_t *) { showHelp(); }, LV_EVENT_CLICKED, nullptr);

  grid = lv_obj_create(scr);
  lv_obj_remove_style_all(grid);
  lv_obj_set_size(grid, 448, 388);
  lv_obj_set_pos(grid, 16, 56);
  lv_obj_clear_flag(grid, LV_OBJ_FLAG_SCROLLABLE);
  lv_obj_set_layout(grid, LV_LAYOUT_GRID);

  dots = lv_obj_create(scr);
  lv_obj_remove_style_all(dots);
  lv_obj_set_size(dots, 448, 8);
  lv_obj_align(dots, LV_ALIGN_BOTTOM_MID, 0, -16);
  lv_obj_set_flex_flow(dots, LV_FLEX_FLOW_ROW);
  lv_obj_set_flex_align(dots, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
  lv_obj_set_style_pad_column(dots, 6, 0);

  lv_obj_t *credit = lv_label_create(scr);
  lv_obj_set_style_text_font(credit, &deck_font_14, 0);
  lv_obj_set_style_text_color(credit, lv_color_hex(C_CREDIT), 0);
  lv_label_set_text(credit, "fait par SOSMika");
  lv_obj_align(credit, LV_ALIGN_BOTTOM_RIGHT, -16, -11);

  emptyMsg = lv_label_create(scr);
  lv_obj_set_style_text_color(emptyMsg, lv_color_hex(C_MUTED), 0);
  lv_obj_set_style_text_align(emptyMsg, LV_TEXT_ALIGN_CENTER, 0);
  lv_label_set_text(emptyMsg, "En attente de la configuration\nenvoyée par le PC");
  lv_obj_center(emptyMsg);

  reload();
}

void reload() {
  lv_obj_clean(grid);
  tiles.clear();
  cards.clear();
  freeIcons();
  states.clear();
  statValues.clear();
  loadConfig();
  int start = findPage(startPage);
  current = start >= 0 ? start : (pages.empty() ? -1 : 0);
  render();
  if (current < 0) showHelp();
  if (lit) display::setBrightness(brightness);
}

void lightUp() {
  lit = true;
  display::setBrightness(brightness);
}

void showUpdate(int percent) {
  static lv_obj_t *panel = nullptr, *bar = nullptr, *value = nullptr;
  if (percent < 0) {
    if (panel) lv_obj_del(panel);
    panel = nullptr;
    return;
  }
  if (!panel) {
    panel = lv_obj_create(lv_layer_top());
    lv_obj_remove_style_all(panel);
    lv_obj_set_size(panel, 480, 480);
    lv_obj_set_style_bg_color(panel, lv_color_hex(C_BG), 0);
    lv_obj_set_style_bg_opa(panel, LV_OPA_COVER, 0);
    lv_obj_add_flag(panel, LV_OBJ_FLAG_CLICKABLE);  // bloque les touches pendant la mise a jour

    lv_obj_t *title = lv_label_create(panel);
    lv_obj_set_style_text_color(title, lv_color_hex(C_TEXT), 0);
    lv_label_set_text(title, "Mise à jour du firmware");
    lv_obj_align(title, LV_ALIGN_CENTER, 0, -36);

    bar = lv_bar_create(panel);
    lv_obj_set_size(bar, 320, 10);
    lv_obj_set_style_bg_color(bar, lv_color_hex(C_TILE), 0);
    lv_obj_set_style_bg_color(bar, lv_color_hex(C_ACCENT), LV_PART_INDICATOR);
    lv_obj_align(bar, LV_ALIGN_CENTER, 0, 0);

    value = lv_label_create(panel);
    lv_obj_set_style_text_font(value, &deck_font_14, 0);
    lv_obj_set_style_text_color(value, lv_color_hex(C_MUTED), 0);
    lv_obj_align(value, LV_ALIGN_CENTER, 0, 30);
  }
  lv_bar_set_value(bar, percent, LV_ANIM_OFF);
  lv_label_set_text_fmt(value, percent < 100 ? "%d %% — ne pas débrancher" : "Redémarrage…", percent);
}

bool setState(const uint8_t *json, size_t len) {
  JsonDocument doc;
  if (deserializeJson(doc, json, len)) return false;
  String id = doc["btn"] | "";
  if (id.isEmpty()) return false;

  if (doc["clear"] | false) {
    states.erase(id);
  } else {
    ButtonState &s = states[id];
    if (doc["style"].is<const char *>()) s.style = doc["style"].as<const char *>();
    if (doc["label"].is<const char *>()) s.label = doc["label"].as<const char *>();
    if (doc["icon"].is<const char *>()) s.icon = doc["icon"].as<const char *>();
  }
  for (Tile &t : tiles)
    if (t.cfg && t.cfg->id == id) applyLook(t);
  return true;
}

bool setStats(const uint8_t *json, size_t len) {
  JsonDocument doc;
  if (deserializeJson(doc, json, len)) return false;
  for (JsonObject item : doc["items"].as<JsonArray>()) {
    String id = item["id"] | "";
    if (id.isEmpty()) continue;
    StatValue &v = statValues[id];
    v.value = item["value"] | "";
    v.style = item["style"] | "";
  }
  for (StatCard &c : cards) applyStat(c);
  return true;
}

bool showPage(const char *id) {
  int index = findPage(id);
  if (index < 0) return false;
  goToPage(index, false);
  return true;
}

// --- Mire de diagnostic ---
// Bandes rouge, verte, bleue (de haut en bas) pour vérifier les couleurs, et quatre cibles
// numérotées dans les coins : le PC compare les positions touchées à celles des cibles.
static lv_obj_t *diagPanel = nullptr, *diagDot = nullptr;

static void diagTouched(lv_event_t *) {
  lv_point_t p;
  lv_indev_get_point(lv_indev_get_act(), &p);
  if (diagDot) {
    lv_obj_set_pos(diagDot, p.x - 8, p.y - 8);
    lv_obj_clear_flag(diagDot, LV_OBJ_FLAG_HIDDEN);
  }
  JsonDocument doc;
  doc["page"] = "";
  doc["btn"] = "diag";
  doc["ev"] = "diag";
  doc["x"] = p.x;
  doc["y"] = p.y;
  pclink::emitJson(proto::BUTTON, doc);
}

static lv_obj_t *diagBox(lv_obj_t *parent, int x, int y, int w, int h, uint32_t color) {
  lv_obj_t *box = lv_obj_create(parent);
  lv_obj_remove_style_all(box);
  lv_obj_set_pos(box, x, y);
  lv_obj_set_size(box, w, h);
  lv_obj_set_style_bg_color(box, lv_color_hex(color), 0);
  lv_obj_set_style_bg_opa(box, LV_OPA_COVER, 0);
  lv_obj_clear_flag(box, LV_OBJ_FLAG_CLICKABLE);
  return box;
}

void showDiagScreen(bool on) {
  if (!on) {
    if (diagPanel) lv_obj_del(diagPanel);
    diagPanel = diagDot = nullptr;
    return;
  }
  if (diagPanel) return;
  diagPanel = diagBox(lv_layer_top(), 0, 0, 480, 480, 0x000000);
  lv_obj_add_flag(diagPanel, LV_OBJ_FLAG_CLICKABLE);
  lv_obj_clear_flag(diagPanel, LV_OBJ_FLAG_SCROLLABLE);
  lv_obj_add_event_cb(diagPanel, diagTouched, LV_EVENT_PRESSED, nullptr);

  diagBox(diagPanel, 90, 120, 300, 70, 0xff0000);
  diagBox(diagPanel, 90, 205, 300, 70, 0x00ff00);
  diagBox(diagPanel, 90, 290, 300, 70, 0x0000ff);

  // Cibles : centres à 40 px des bords, dans l'ordre des aiguilles d'une montre
  static const int16_t cx[4] = {40, 440, 440, 40}, cy[4] = {40, 40, 440, 440};
  for (int i = 0; i < 4; i++) {
    lv_obj_t *target = diagBox(diagPanel, cx[i] - 26, cy[i] - 26, 52, 52, 0xffffff);
    lv_obj_t *n = lv_label_create(target);
    lv_obj_set_style_text_font(n, &deck_font_22, 0);
    lv_obj_set_style_text_color(n, lv_color_hex(0x000000), 0);
    lv_label_set_text_fmt(n, "%d", i + 1);
    lv_obj_center(n);
  }

  lv_obj_t *title = lv_label_create(diagPanel);
  lv_obj_set_style_text_font(title, &deck_font_16, 0);
  lv_obj_set_style_text_color(title, lv_color_hex(C_TEXT), 0);
  lv_label_set_text(title, "Diagnostic");
  lv_obj_align(title, LV_ALIGN_TOP_MID, 0, 70);

  diagDot = diagBox(diagPanel, 0, 0, 16, 16, 0xffd400);
  lv_obj_set_style_radius(diagDot, 8, 0);
  lv_obj_add_flag(diagDot, LV_OBJ_FLAG_HIDDEN);
}

// --- Horloge de veille ---
// Heure et date viennent du PC, qui les renvoie à chaque minute. Toucher l'écran prévient le PC,
// qui rallume l'écran et retire l'horloge.
static lv_obj_t *clockPanel = nullptr, *clockTime = nullptr, *clockDate = nullptr;

static void hideClock() {
  if (clockPanel) lv_obj_del(clockPanel);
  clockPanel = clockTime = clockDate = nullptr;
}

static void clockTouched(lv_event_t *) {
  JsonDocument doc;
  doc["page"] = current >= 0 ? pages[current].id.c_str() : "";
  doc["btn"] = "";
  doc["ev"] = "wake";
  pclink::emitJson(proto::BUTTON, doc);
}

bool setClock(const uint8_t *json, size_t len) {
  JsonDocument doc;
  if (deserializeJson(doc, json, len)) return false;
  if (!(doc["show"] | false)) {
    hideClock();
    return true;
  }
  web::hide();  // l'horloge est dessinée par LVGL : la page web ne doit plus la recouvrir
  if (!clockPanel) {
    clockPanel = lv_obj_create(lv_layer_top());
    lv_obj_remove_style_all(clockPanel);
    lv_obj_set_size(clockPanel, 480, 480);
    lv_obj_set_style_bg_color(clockPanel, lv_color_hex(0x000000), 0);
    lv_obj_set_style_bg_opa(clockPanel, LV_OPA_COVER, 0);
    lv_obj_add_flag(clockPanel, LV_OBJ_FLAG_CLICKABLE);  // les touches dessous ne reçoivent rien
    lv_obj_clear_flag(clockPanel, LV_OBJ_FLAG_SCROLLABLE);
    lv_obj_add_event_cb(clockPanel, clockTouched, LV_EVENT_PRESSED, nullptr);

    clockTime = lv_label_create(clockPanel);
    lv_obj_set_style_text_font(clockTime, &deck_clock_150, 0);
    lv_obj_set_style_text_color(clockTime, lv_color_hex(C_TEXT), 0);
    lv_obj_align(clockTime, LV_ALIGN_CENTER, 0, -24);

    clockDate = lv_label_create(clockPanel);
    lv_obj_set_style_text_font(clockDate, &deck_font_22, 0);
    lv_obj_set_style_text_color(clockDate, lv_color_hex(C_MUTED), 0);
    lv_obj_align(clockDate, LV_ALIGN_CENTER, 0, 80);
  }
  lv_label_set_text(clockTime, doc["time"] | "");
  lv_label_set_text(clockDate, doc["date"] | "");
  return true;
}

void setConnected(bool value) {
  connected = value;
  if (connected) {
    hideHelp();
  } else {
    hideClock();  // l'heure n'avancerait plus
    showDiagScreen(false);
    if (current < 0) showHelp();
    states.clear();  // les retours d'etat n'ont plus de sens sans le PC
    statValues.clear();
    for (Tile &t : tiles) applyLook(t);
    for (StatCard &c : cards) applyStat(c);
  }
  if (current >= 0 && pages[current].web) render();  // texte de l'écran d'attente
  else renderHeader();
}

bool currentIsWeb() { return current >= 0 && pages[current].web; }

void webReady() {
  if (current < 0 || !pages[current].web || web::active()) return;
  if (webOpenNow) {
    webOpenNow = false;
    return openWeb();
  }
  render();  // compte à rebours et bouton
}

void webExited() {
  // Appui long sur une page web : retour au dossier qui l'a ouverte ; une page principale reste sur son écran d'attente
  if (current < 0 || !pages[current].web) return;
  int parent = findPage(pages[current].parent);
  if (parent >= 0) requestPage(parent);
  else render();
}

String configSha() { return cfgSha; }

}  // namespace ui
