"""Draws the app icon and the installer pictures. Only needed to change them: python assets/make_icon.py"""
import math
from pathlib import Path
from PIL import Image, ImageDraw

HERE = Path(__file__).parent
S = 1024


def lerp(a, b, t):
    return tuple(round(x + (y - x) * t) for x, y in zip(a, b))


def scene(simple):
    sky = Image.new("RGB", (S, S))
    pen = ImageDraw.Draw(sky)
    for y in range(S):
        t = y / S
        pen.line([(0, y), (S, y)], fill=lerp((23, 66, 84), (232, 140, 78), max(0, (t - .15) / .75) ** 1.5))
    r = 190 if simple else 165
    cx, cy = 512, 470
    pen.ellipse([cx - r, cy - r, cx + r, cy + r], fill=(255, 205, 104))

    def hill(base, height, period, phase, colour):
        points = [(x, base - height * math.sin((x / S) * math.pi * 2 / period + phase)) for x in range(0, S + 8, 8)]
        pen.polygon(points + [(S, S), (0, S)], fill=colour)

    if not simple:
        hill(610, 70, 1.15, .3, (150, 84, 77))
    hill(700, 95, 1.3, 2.4, (58, 66, 84))
    hill(850, 60, 1.6, .2, (17, 32, 43))

    return sky


def draw(simple):
    sky = scene(simple)
    mask = Image.new("L", (S, S), 0)
    inset = 20 if simple else 40
    ImageDraw.Draw(mask).rounded_rectangle([inset, inset, S - inset, S - inset], radius=215, fill=255)
    icon = Image.new("RGBA", (S, S))
    icon.paste(sky, (0, 0), mask)
    return icon


detailed, simple = draw(False), draw(True)
sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
frames = [(simple if s <= 32 else detailed).resize((s, s), Image.LANCZOS) for s in sizes]
frames[-1].save(HERE / "app.ico", format="ICO", sizes=[(s, s) for s in sizes], append_images=frames[:-1])
detailed.resize((256, 256), Image.LANCZOS).save(HERE / "app.png")

# setup wizard: tall picture on the first and last page, small one on the rest
wide = scene(False)
tall = wide.crop((270, 0, 270 + round(S * 164 / 314), S))
for scale in (100, 150, 200):
    tall.resize((164 * scale // 100, 314 * scale // 100), Image.LANCZOS).save(HERE / f"wizard-{scale}.png")
    detailed.resize((58 * scale // 100, 58 * scale // 100), Image.LANCZOS).save(HERE / f"wizard-small-{scale}.png")
