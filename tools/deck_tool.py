"""Outil de test du protocole ESP32 Deck (en attendant le logiciel PC).

    python tools/deck_tool.py --port COM5 info
    python tools/deck_tool.py --port COM5 ls [/icons]
    python tools/deck_tool.py --port COM5 demo      # envoie la config de demo puis ecoute
    python tools/deck_tool.py --port COM5 listen    # ecoute et simule les retours d'etat
    python tools/deck_tool.py --port COM5 update .pio/build/esp32-4848s040/firmware.bin
    python tools/deck_tool.py --port COM5 stats     # faux pseudos de plus en plus longs sur la page de statistiques

Icones de demo dessinees avec la police Windows "Segoe MDL2 Assets" (test local uniquement).
"""
import argparse
import hashlib
import io
import json
import struct
import sys
import time

import serial
from PIL import Image, ImageDraw, ImageFont

HELLO, PING = 0x01, 0x02
FILE_BEGIN, FILE_CHUNK, FILE_END, FILE_DELETE, FILE_LIST, RELOAD = 0x10, 0x11, 0x12, 0x13, 0x14, 0x15
SET_STATE, SET_BRIGHTNESS, SHOW_PAGE, SET_STATS = 0x20, 0x21, 0x22, 0x23
OTA_BEGIN, OTA_CHUNK, OTA_END, OTA_ABORT = 0x30, 0x31, 0x32, 0x33
INFO, PONG, ACK, FILES, BUTTON, PAGE, LOG = 0x81, 0x82, 0x83, 0x84, 0x90, 0x91, 0x9F

CHUNK = 4000


# --- Trames ---------------------------------------------------------------

def crc16(data):
    crc = 0xFFFF
    for b in data:
        crc ^= b << 8
        for _ in range(8):
            crc = ((crc << 1) ^ 0x1021) & 0xFFFF if crc & 0x8000 else (crc << 1) & 0xFFFF
    return crc


def cobs_encode(data):
    out, block = bytearray(), bytearray()
    for b in data:
        if b == 0:
            out += bytes([len(block) + 1]) + block
            block = bytearray()
        else:
            block.append(b)
            if len(block) == 254:
                out += b"\xff" + block
                block = bytearray()
    out += bytes([len(block) + 1]) + block
    return bytes(out)


def cobs_decode(data):
    out, i = bytearray(), 0
    while i < len(data):
        code = data[i]
        if code == 0 or i + code > len(data) + 1:
            return None
        out += data[i + 1:i + code]
        i += code
        if code != 0xFF and i < len(data):
            out.append(0)
    return bytes(out)


class DeckError(Exception):
    pass


class Deck:
    def __init__(self, port):
        self.ser = serial.Serial()
        self.ser.port = port
        self.ser.baudrate = 921600
        self.ser.timeout = 0.02
        self.ser.dtr = False  # ne pas redemarrer la carte a l'ouverture
        self.ser.rts = False
        self.ser.open()
        self.rx = bytearray()
        self.seq = 0
        self.events = []

    def send(self, ftype, payload=b""):
        self.seq = (self.seq + 1) & 0xFF
        self._write(ftype, self.seq, payload)
        return self.seq

    def _write(self, ftype, seq, payload):
        body = bytes([ftype, seq]) + payload
        body += struct.pack("<H", crc16(body))
        self.ser.write(cobs_encode(body) + b"\x00")

    def read_frame(self, timeout):
        deadline = time.time() + timeout
        while True:
            end = self.rx.find(b"\x00")
            if end >= 0:
                raw, self.rx = bytes(self.rx[:end]), self.rx[end + 1:]
                frame = cobs_decode(raw) if raw else None
                if frame and len(frame) >= 4 and crc16(frame[:-2]) == struct.unpack("<H", frame[-2:])[0]:
                    return frame[0], frame[1], frame[2:-2]
                continue
            if time.time() > deadline:
                return None
            self.rx += self.ser.read(self.ser.in_waiting or 1)

    def request(self, ftype, payload=b"", retries=3, timeout=1.0):
        if isinstance(payload, (dict, list)):
            payload = json.dumps(payload, ensure_ascii=False).encode()
        self.seq = (self.seq + 1) & 0xFF
        seq = self.seq
        for _ in range(retries):
            self._write(ftype, seq, payload)
            deadline = time.time() + timeout
            while time.time() < deadline:
                frame = self.read_frame(deadline - time.time())
                if not frame:
                    break
                rtype, rseq, rpayload = frame
                if rtype >= BUTTON:
                    self.events.append(frame)
                elif rseq == seq:
                    return rtype, rpayload
        raise DeckError(f"pas de reponse au message 0x{ftype:02x}")

    def request_ok(self, ftype, payload=b""):
        rtype, rpayload = self.request(ftype, payload)
        reply = json.loads(rpayload) if rpayload else {}
        if rtype == ACK and not reply.get("ok"):
            raise DeckError(f"refus de l'appareil : {reply.get('err')}")
        return reply

    def hello(self, retries=3):
        rtype, payload = self.request(HELLO, {"proto": 1}, retries=retries)
        return json.loads(payload)

    def wait_hello(self, timeout):
        """Attend que l'appareil reponde apres un redemarrage."""
        deadline = time.time() + timeout
        while time.time() < deadline:
            try:
                return self.hello(retries=1)
            except DeckError:
                pass
        raise DeckError("l'appareil ne repond plus")

    def update_firmware(self, data, version="?"):
        self.request_ok(OTA_BEGIN, {"size": len(data), "sha256": hashlib.sha256(data).hexdigest(), "version": version})
        step = len(data) // 10
        for offset in range(0, len(data), CHUNK):
            self.request_ok(OTA_CHUNK, struct.pack("<I", offset) + data[offset:offset + CHUNK])
            if step and offset // step != (offset + CHUNK) // step:
                print(f"  {min(100, (offset + CHUNK) * 100 // len(data))} %")
        self.request_ok(OTA_END)

    def list_files(self, directory):
        files, offset = [], 0
        while offset is not None:
            reply = self.request_ok(FILE_LIST, {"dir": directory, "offset": offset})
            files += reply["files"]
            offset = reply.get("next")
        return files

    def upload(self, path, data):
        self.request_ok(FILE_BEGIN, {"path": path, "size": len(data), "sha256": hashlib.sha256(data).hexdigest()})
        for offset in range(0, len(data), CHUNK):
            self.request_ok(FILE_CHUNK, struct.pack("<I", offset) + data[offset:offset + CHUNK])
        self.request_ok(FILE_END)


# --- Icones ---------------------------------------------------------------

def to_dki(img):
    """Image RGBA -> fichier DKI1 (RGB565 petit-boutiste + alpha)."""
    img = img.convert("RGBA")
    out = bytearray(b"DKI1" + struct.pack("<HHB3x", img.width, img.height, 1))
    px = img.tobytes()
    for i in range(0, len(px), 4):
        r, g, b, a = px[i:i + 4]
        out += struct.pack("<HB", ((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3), a)
    return bytes(out)


def glyph_icon(codepoint, size, color="#e6e8eb"):
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    font = ImageFont.truetype("segmdl2.ttf", int(size * 0.62))
    ImageDraw.Draw(img).text((size / 2, size / 2), chr(codepoint), font=font, fill=color, anchor="mm")
    return img


# --- Config de demo -------------------------------------------------------

DEMO_PAGES = [
    ("stream", "Stream", None, [
        ("jeu", "Jeu", 0xE7FC), ("cam", "Caméra", 0xE714), ("pause", "Pause", 0xE769), ("mic", "Micro", 0xE720),
        ("rec", "Rec", 0xE7C8), ("live", "Live", 0xE93E), ("discord", "Discord", 0xE8BD), ("music", "Musique", 0xE8D6),
        ("voldown", "Vol −", 0xE993), ("volup", "Vol +", 0xE995), ("score", "Score +1", 0xE734), ("apps", "Apps", 0xE71D),
    ]),
    ("apps", "Apps", "stream", [
        (None, None, None), ("browser", "Navigateur", 0xE774), ("explorer", "Explorateur", 0xEC50),
        ("calc", "Calculatrice", 0xE8EF), ("settings", "Paramètres", 0xE713),
    ]),
    ("bureau", "Bureau", None, [
        ("lock", "Verrouiller", 0xE72E), ("capture", "Capture", 0xE722), ("desktop", "Bureau", 0xE80F),
        ("mute_all", "Muet", 0xE74F),
    ]),
]
STATE_ICONS = {"mic_off": 0xEC54}


def build_demo(grid="4x3"):
    size = 64 if grid == "4x3" else 80
    files = {}

    def icon_path(codepoint, color="#e6e8eb"):
        data = to_dki(glyph_icon(codepoint, size, color))
        path = f"/icons/{hashlib.sha256(data).hexdigest()[:16]}.bin"
        files[path] = data
        return path

    pages = []
    for page_id, name, parent, buttons in DEMO_PAGES:
        page = {"id": page_id, "name": name, "buttons": []}
        if parent:
            page["parent"] = parent
        for pos, (bid, label, codepoint) in enumerate(buttons):
            if bid is None:
                continue
            button = {"pos": pos, "id": bid, "label": label, "icon": icon_path(codepoint)}
            if bid == "apps":
                button["nav"] = "apps"
            page["buttons"].append(button)
        pages.append(page)

    state_icons = {key: icon_path(cp, "#f87171") for key, cp in STATE_ICONS.items()}
    config = {"version": 1, "grid": grid, "brightness": 70, "startPage": "stream", "pages": pages}
    files["/config.json"] = json.dumps(config, ensure_ascii=False, indent=1).encode()
    return files, state_icons


def push_demo(deck, grid):
    files, state_icons = build_demo(grid)
    existing = {f["path"] for f in deck.list_files("/icons")}
    for path, data in files.items():
        if path in existing:
            continue
        t0 = time.time()
        deck.upload(path, data)
        print(f"  envoye {path} ({len(data)} o, {time.time() - t0:.2f} s)")
    deck.request_ok(RELOAD)
    print("Config rechargee.")
    return state_icons


# --- Simulation des retours d'etat ----------------------------------------

def listen(deck, state_icons):
    scene, mic_muted, rec_start, live = "jeu", False, None, False

    def state(btn, **fields):
        deck.request_ok(SET_STATE, {"btn": btn, **fields})

    def show_scene():
        for s in ("jeu", "cam", "pause"):
            state(s, **({"style": "accent"} if s == scene else {"clear": True}))

    show_scene()
    print("Ecoute (Ctrl+C pour quitter)...")
    last_ping = last_tick = 0
    while True:
        now = time.time()
        if now - last_ping > 2:
            deck.request(PING)
            last_ping = now
        if rec_start and now - last_tick >= 1:
            elapsed = int(now - rec_start)
            state("rec", style="alert", label=f"Rec {elapsed // 60:02d}:{elapsed % 60:02d}")
            last_tick = now

        frame = deck.events.pop(0) if deck.events else deck.read_frame(0.1)
        if not frame:
            continue
        ftype, _, payload = frame
        msg = json.loads(payload)
        if ftype == LOG:
            print(f"[log {msg['lvl']}] {msg['msg']}")
            continue
        if ftype == PAGE:
            print(f"page -> {msg['page']}")
            if msg["page"] == "stream":
                show_scene()
            continue
        if ftype != BUTTON:
            continue
        print(f"touche {msg['btn']:<10} {msg['ev']}")
        if msg["ev"] != "click":
            continue

        btn = msg["btn"]
        if btn in ("jeu", "cam", "pause"):
            scene = btn
            show_scene()
        elif btn == "mic":
            mic_muted = not mic_muted
            if mic_muted:
                state("mic", style="alert", label="Micro coupé", icon=state_icons["mic_off"])
            else:
                state("mic", clear=True)
        elif btn == "rec":
            rec_start = None if rec_start else time.time()
            if not rec_start:
                state("rec", clear=True)
        elif btn == "live":
            live = not live
            state("live", **({"style": "alert", "label": "En direct"} if live else {"clear": True}))


# --- Ligne de commande ----------------------------------------------------

# Pseudos Twitch : 25 caracteres au plus
STATS_DEMO = [
    ("courts", "Lucas", "Zoé"),
    ("moyens", "xX_DarkSasuke_Xx", "MademoiselleCookie"),
    ("25 caracteres", "TheLongestTwitchNameEver1", "Mmmmmmmmmmmmmmmmmmmmmmmmm"),
    ("25 caracteres larges", "WWWWWWWWWWWWWWWWWWWWWWWWW", "le_plus_long_pseudo_2026x"),
]


def stats_demo(deck):
    """Fait defiler des pseudos de plus en plus longs, 8 s chacun, en gardant la liaison."""
    i = 0
    while True:
        label, follower, sub = STATS_DEMO[i % len(STATS_DEMO)]
        deck.request_ok(SET_STATS, {"items": [
            {"id": "time", "value": "1:23:05", "style": "alert"},
            {"id": "bitrate", "value": "6\u00a0012\u00a0kb/s", "style": "normal"},
            {"id": "cpu", "value": "12,3\u00a0%", "style": "normal"},
            {"id": "viewers", "value": "1\u00a0234", "style": "normal"},
            {"id": "follower", "value": follower, "style": "normal"},
            {"id": "sub", "value": sub, "style": "normal"},
        ]})
        print(f"Pseudos {label} : {follower} / {sub}")
        for _ in range(4):
            time.sleep(2)
            deck.request(PING)
        i += 1


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--port", required=True)
    parser.add_argument("--grid", default="4x3", choices=["4x3", "3x3"])
    parser.add_argument("command", choices=["info", "ls", "demo", "listen", "icons", "update", "stats"])
    parser.add_argument("arg", nargs="?")
    args = parser.parse_args()

    if args.command == "icons":  # planche des icones de demo, pour verification
        files, _ = build_demo(args.grid)
        icons = [p for p in files if p.startswith("/icons/")]
        sheet = Image.new("RGB", (len(icons) * 72, 72), "#1c2027")
        for i, path in enumerate(icons):
            data = files[path]
            w, h = struct.unpack("<HH", data[4:8])
            img = Image.new("RGBA", (w, h))
            px = []
            for j in range(12, len(data), 3):
                v, a = struct.unpack("<HB", data[j:j + 3])
                px.append((((v >> 11) & 0x1F) << 3, ((v >> 5) & 0x3F) << 2, (v & 0x1F) << 3, a))
            img.putdata(px)
            sheet.paste(img, (i * 72 + 4, 4), img)
        sheet.save(args.arg or "icons.png")
        print(f"{len(icons)} icones -> {args.arg or 'icons.png'}")
        return

    deck = Deck(args.port)
    info = deck.hello()
    print("Appareil :", json.dumps(info, ensure_ascii=False))

    if args.command == "ls":
        for f in deck.list_files(args.arg or "/"):
            print(f"  {f['path']:<40} {f['size']:>8} o")
    elif args.command == "demo":
        listen(deck, push_demo(deck, args.grid))
    elif args.command == "stats":
        stats_demo(deck)
    elif args.command == "listen":
        _, state_icons = build_demo(args.grid)
        listen(deck, state_icons)
    elif args.command == "update":
        data = open(args.arg, "rb").read()
        print(f"Envoi du firmware ({len(data)} octets)...")
        t0 = time.time()
        deck.update_firmware(data)
        print(f"Envoye en {time.time() - t0:.1f} s, redemarrage de l'appareil...")
        time.sleep(2)
        deck.ser.reset_input_buffer()
        deck.rx.clear()
        t0 = time.time()
        info = deck.wait_hello(120)
        print(f"Apres {time.time() - t0:.0f} s :", json.dumps(info, ensure_ascii=False))
        for ftype, _, payload in deck.events:
            if ftype == LOG:
                print("  [log]", json.loads(payload)["msg"])


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        pass
    except DeckError as e:
        sys.exit(f"Erreur : {e}")
