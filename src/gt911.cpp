#include "gt911.h"

#include <Wire.h>

namespace gt911 {

static uint8_t addr = 0;
static bool pressed = false;
static int16_t lastX = 0, lastY = 0;

static bool readReg(uint16_t reg, uint8_t *buf, uint8_t len) {
  Wire.beginTransmission(addr);
  Wire.write(reg >> 8);
  Wire.write(reg & 0xFF);
  if (Wire.endTransmission() != 0) return false;
  if (Wire.requestFrom(addr, len) != len) return false;
  for (uint8_t i = 0; i < len; i++) buf[i] = Wire.read();
  return true;
}

static void writeReg(uint16_t reg, uint8_t value) {
  Wire.beginTransmission(addr);
  Wire.write(reg >> 8);
  Wire.write(reg & 0xFF);
  Wire.write(value);
  Wire.endTransmission();
}

bool begin(int sda, int scl) {
  Wire.begin(sda, scl, 400000);
  // Sans broche INT cablee, l'adresse depend de l'etat au demarrage
  for (uint8_t a : {0x5D, 0x14}) {
    Wire.beginTransmission(a);
    if (Wire.endTransmission() == 0) {
      addr = a;
      return true;
    }
  }
  return false;
}

uint8_t address() { return addr; }

bool read(int16_t &x, int16_t &y) {
  uint8_t status;
  if (addr && readReg(0x814E, &status, 1) && (status & 0x80)) {
    pressed = false;
    if ((status & 0x0F) > 0) {
      uint8_t p[4];
      if (readReg(0x8150, p, 4)) {
        lastX = p[0] | (p[1] << 8);
        lastY = p[2] | (p[3] << 8);
        pressed = true;
      }
    }
    writeReg(0x814E, 0);  // acquitte la mesure
  }
  x = lastX;
  y = lastY;
  return pressed;
}

}  // namespace gt911
