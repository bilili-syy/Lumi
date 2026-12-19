"""Generate the player icon atlas and UI plates.

Icons: Material Symbols Rounded (Apache-2.0). Download the variable font from
https://github.com/google/material-design-icons/tree/master/variablefont then run:
    python tools/make_player_art.py MaterialSymbolsRounded.ttf UnityProject/Assets/Textures/Player
"""
import sys
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFont, ImageFilter

FONT = sys.argv[1]; OUT = Path(sys.argv[2]); OUT.mkdir(parents=True, exist_ok=True)
CELL, TARGET = 256, 200
# slot -> (codepoint, fill, color, weight)
W = (255, 255, 255); RED = (254, 67, 67)
SLOTS = {0: (0xe87e, 0, W, 500), 1: (0xe0c9, 0, W, 500), 2: (0xe625, 1, W, 500),
         4: (0xe2ea, 0, W, 400), 5: (0xe037, 1, W, 500), 6: (0xe034, 1, W, 500),
         8: (0xe5d3, 1, W, 600), 9: (0xe9b2, 1, W, 500), 10: (0xef7a, 0, W, 500), 11: (0xf0d3, 1, W, 500),
         12: (0xf4c5, 0, W, 500), 13: (0xe518, 1, W, 500), 14: (0xe87e, 1, RED, 500), 15: (0xf4c5, 1, W, 500)}
OPT_X = {5: 0.03}

def glyph(cp, fill, wght):
    f = ImageFont.truetype(FONT, 400)
    f.set_variation_by_axes([fill, 0, 48, wght])  # FILL, GRAD, opsz, wght
    im = Image.new("L", (520, 520), 0)
    ImageDraw.Draw(im).text((260, 260), chr(cp), font=f, fill=255, anchor="mm")
    return im.crop(im.getbbox())

def dilate(rgba, iters=8):
    a = rgba[..., 3]; valid = a > 16; rgb = rgba[..., :3].astype(np.float32)
    for _ in range(iters):
        acc = np.zeros_like(rgb); cnt = np.zeros(a.shape, np.float32)
        for dy in (-1, 0, 1):
            for dx in (-1, 0, 1):
                if dx or dy:
                    sv = np.roll(np.roll(valid, dy, 0), dx, 1); sr = np.roll(np.roll(rgb, dy, 0), dx, 1)
                    acc += sr * sv[..., None]; cnt += sv
        fill = (~valid) & (cnt > 0)
        rgb[fill] = acc[fill] / cnt[fill][:, None]; valid = valid | fill
    rgba[..., :3] = rgb.astype(np.uint8); return rgba

atlas = Image.new("RGBA", (1024, 1024), (255, 255, 255, 0))
for slot, (cp, fill, col, wght) in SLOTS.items():
    g = glyph(cp, fill, wght); s = TARGET / max(g.size)
    g = g.resize((max(1, round(g.width * s)), max(1, round(g.height * s))), Image.LANCZOS)
    cell = Image.new("RGBA", (CELL, CELL), col + (0,))
    tint = Image.new("RGBA", g.size, col + (255,)); tint.putalpha(g)
    x = (CELL - g.width) // 2 + round(OPT_X.get(slot, 0) * 224); y = (CELL - g.height) // 2
    cell.alpha_composite(tint, (x, y))
    cell = Image.fromarray(dilate(np.array(cell)))
    row, colx = slot // 4, slot % 4
    atlas.paste(cell, (colx * CELL, (3 - row) * CELL))
atlas.save(OUT / "Glyphs.png")

def pill(w, h, r, rgb, ss=4):
    im = Image.new("RGBA", (w * ss, h * ss), rgb + (0,))
    ImageDraw.Draw(im).rounded_rectangle((0, 0, w * ss - 1, h * ss - 1), r * ss, fill=rgb + (255,))
    return im.resize((w, h), Image.LANCZOS)
pill(1120, 68, 34, (54, 53, 53)).save(OUT / "Top.png")
pill(68, 240, 34, (84, 84, 84)).save(OUT / "Rail.png")
pill(251, 60, 30, (127, 126, 126)).save(OUT / "Creator.png")
pill(272, 20, 10, (255, 255, 255)).save(OUT / "Grab.png")
# Corner: quarter arc (centre top-left) from bottom-left to top-right, round caps
ss = 4; im = Image.new("RGBA", (124 * ss, 125 * ss), (255, 255, 255, 0)); d = ImageDraw.Draw(im)
R = 104 * ss; cx, cy = 6 * ss, 6 * ss; rr = 9 * ss
for t in np.linspace(0.10, np.pi / 2 - 0.10, 600):
    x, y = cx + R * np.sin(t), cy + R * np.cos(t)
    d.ellipse((x - rr, y - rr, x + rr, y + rr), fill=(255, 255, 255, 255))
im.resize((124, 125), Image.LANCZOS).save(OUT / "Corner.png")
print("ok")
