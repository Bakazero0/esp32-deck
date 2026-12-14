"""Genere les icones du logiciel PC (Windows .ico) : python tools/gen_app_icon.py [apercu.png]

icon.ico      carre bleu avec une grille de touches (application, appareil connecte)
icon-off.ico  la meme en gris (zone de notification, appareil non connecte)
"""
import sys
from pathlib import Path

from PIL import Image, ImageDraw

ASSETS = Path(__file__).resolve().parent.parent / "pc/src/EspDeck.App/Assets"
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]
BLUE = ((96, 165, 250), (29, 78, 216))
GREY = ((138, 145, 156), (75, 83, 97))


def draw(size, colors):
    """Dessin en 8x puis reduction ; bords des touches cales sur les pixels finaux."""
    s = 8
    big = size * s
    gradient = Image.new("RGB", (1, big))
    top, bottom = colors
    for y in range(big):
        t = y / (big - 1)
        gradient.putpixel((0, y), tuple(round(a + (b - a) * t) for a, b in zip(top, bottom)))
    mask = Image.new("L", (big, big), 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, big - 1, big - 1), radius=round(big * 0.22), fill=255)
    img = gradient.resize((big, big)).convert("RGBA")

    # 3x3 touches, une seule allumee ; 2x2 aux petites tailles pour rester lisible
    n = 2 if size < 32 else 3
    margin = max(3, round(size * (0.22 if n == 2 else 0.19)))
    gap = max(1 if n == 3 else 2, round(size * 0.06))
    key = (size - 2 * margin - (n - 1) * gap) // n
    start = (size - n * key - (n - 1) * gap) // 2
    keys = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    pen = ImageDraw.Draw(keys)
    for row in range(n):
        for col in range(n):
            x = (start + col * (key + gap)) * s
            y = (start + row * (key + gap)) * s
            lit = (row + col) % 2 == 0 if n == 2 else (row, col) == (1, 1)
            pen.rounded_rectangle((x, y, x + key * s - 1, y + key * s - 1), radius=round(key * s * 0.24),
                                  fill=(255, 255, 255, 255 if lit else 130))
    img = Image.alpha_composite(img, keys)
    img.putalpha(mask)
    return img.resize((size, size), Image.LANCZOS)


def main():
    ASSETS.mkdir(parents=True, exist_ok=True)
    sheet = Image.new("RGB", (sum(SIZES) + 10 * len(SIZES), 2 * 266), "#2b2f38")
    for row, (name, colors) in enumerate((("icon.ico", BLUE), ("icon-off.ico", GREY))):
        images = [draw(size, colors) for size in SIZES]
        images[-1].save(ASSETS / name, sizes=[(i, i) for i in SIZES], append_images=images[:-1])
        x = 0
        for img in images:
            sheet.paste(img, (x, row * 266), img)
            x += img.width + 10
        print(ASSETS / name)
    if len(sys.argv) > 1:
        sheet.save(sys.argv[1])


if __name__ == "__main__":
    main()
