#include "display.h"

#include <Arduino_GFX_Library.h>
#include <lvgl.h>

#include "gt911.h"

namespace display {

static const int WIDTH = 480;
static const int HEIGHT = 480;
static const int BUF_LINES = 48;

static const int PIN_BL = 38;

// Tampons relais en RAM interne : l'ecran continue d'etre alimente pendant les
// ecritures en flash (sinon l'image saute)
static const size_t BOUNCE_BUFFER_PX = WIDTH * 10;
static const int PIN_TOUCH_SDA = 19;
static const int PIN_TOUCH_SCL = 45;

// ST7701S : initialisation par SPI logiciel, puis image en RGB 16 bits
static Arduino_DataBus *bus = new Arduino_SWSPI(
    GFX_NOT_DEFINED /* DC */, 39 /* CS */, 48 /* SCK */, 47 /* MOSI */, GFX_NOT_DEFINED /* MISO */);

static Arduino_ESP32RGBPanel *rgbpanel = new Arduino_ESP32RGBPanel(
    18 /* DE */, 17 /* VSYNC */, 16 /* HSYNC */, 21 /* PCLK */,
    11 /* R0 */, 12 /* R1 */, 13 /* R2 */, 14 /* R3 */, 0 /* R4 */,
    8 /* G0 */, 20 /* G1 */, 3 /* G2 */, 46 /* G3 */, 9 /* G4 */, 10 /* G5 */,
    4 /* B0 */, 5 /* B1 */, 6 /* B2 */, 7 /* B3 */, 15 /* B4 */,
    1 /* hsync_polarity */, 10 /* hsync_front_porch */, 8 /* hsync_pulse_width */, 50 /* hsync_back_porch */,
    1 /* vsync_polarity */, 10 /* vsync_front_porch */, 8 /* vsync_pulse_width */, 20 /* vsync_back_porch */,
    0 /* pclk_active_neg */, GFX_NOT_DEFINED /* prefer_speed */, false /* useBigEndian */,
    0 /* de_idle_high */, 0 /* pclk_idle_high */, BOUNCE_BUFFER_PX);

static Arduino_RGB_Display *gfx = new Arduino_RGB_Display(
    WIDTH, HEIGHT, rgbpanel, 0 /* rotation */, true /* auto_flush */,
    bus, GFX_NOT_DEFINED /* RST */, st7701_type9_init_operations, sizeof(st7701_type9_init_operations));

static lv_disp_draw_buf_t drawBuf;
static lv_disp_drv_t dispDrv;
static lv_indev_drv_t indevDrv;

static void flushCb(lv_disp_drv_t *drv, const lv_area_t *area, lv_color_t *pixels) {
  gfx->draw16bitRGBBitmap(area->x1, area->y1, (uint16_t *)pixels,
                          area->x2 - area->x1 + 1, area->y2 - area->y1 + 1);
  lv_disp_flush_ready(drv);
}

static void touchCb(lv_indev_drv_t *drv, lv_indev_data_t *data) {
  int16_t x, y;
  data->state = gt911::read(x, y) ? LV_INDEV_STATE_PR : LV_INDEV_STATE_REL;
  data->point.x = x;
  data->point.y = y;
}

bool begin() {
  ledcAttach(PIN_BL, 5000, 8);
  setBrightness(0);  // pas d'image parasite pendant l'initialisation

  if (!gfx->begin()) return false;
  gfx->fillScreen(RGB565_BLACK);

  gt911::begin(PIN_TOUCH_SDA, PIN_TOUCH_SCL);

  lv_init();

  size_t bufSize = WIDTH * BUF_LINES;
  auto *buf1 = (lv_color_t *)heap_caps_malloc(bufSize * sizeof(lv_color_t), MALLOC_CAP_INTERNAL | MALLOC_CAP_8BIT);
  auto *buf2 = (lv_color_t *)heap_caps_malloc(bufSize * sizeof(lv_color_t), MALLOC_CAP_INTERNAL | MALLOC_CAP_8BIT);
  if (!buf1 || !buf2) return false;
  lv_disp_draw_buf_init(&drawBuf, buf1, buf2, bufSize);

  lv_disp_drv_init(&dispDrv);
  dispDrv.hor_res = WIDTH;
  dispDrv.ver_res = HEIGHT;
  dispDrv.flush_cb = flushCb;
  dispDrv.draw_buf = &drawBuf;
  lv_disp_drv_register(&dispDrv);

  lv_indev_drv_init(&indevDrv);
  indevDrv.type = LV_INDEV_TYPE_POINTER;
  indevDrv.read_cb = touchCb;
  lv_indev_drv_register(&indevDrv);

  return true;
}

void setBrightness(uint8_t percent) {
  if (percent > 100) percent = 100;
  ledcWrite(PIN_BL, percent * 255 / 100);
}

uint8_t touchAddress() { return gt911::address(); }

void drawFrame(const uint16_t *pixels, int w, int h) { gfx->draw16bitRGBBitmap(0, 0, (uint16_t *)pixels, w, h); }

}  // namespace display
