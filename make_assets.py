"""Builds the app icon (player/app.ico): a plain @ on black.

    python make_assets.py
"""
import os
from PIL import Image, ImageDraw, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))


def icon(path):
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    frames = []
    for n in sizes:
        im = Image.new("RGBA", (n, n), (0, 0, 0, 255))
        font = ImageFont.truetype("C:/Windows/Fonts/consola.ttf", int(n * 1.05))
        d = ImageDraw.Draw(im)
        l, t, r, b = d.textbbox((0, 0), "@", font=font)
        d.text(((n - (r - l)) / 2 - l, (n - (b - t)) / 2 - t), "@", font=font, fill=(235, 235, 235, 255))
        frames.append(im)
    frames[-1].save(path, sizes=[(n, n) for n in sizes], append_images=frames[:-1])
    frames[-1].save(os.path.splitext(path)[0] + ".png")
    print("icon", path)


if __name__ == "__main__":
    icon(os.path.join(HERE, "player", "app.ico"))
