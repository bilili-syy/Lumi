"""R14 pixel-centered 1024x1024 icon atlas repacker for PhotonVR/PlayerChrome.

Rebuilds UnityProject/Assets/Textures/Player/Glyphs.png from the extracted Photon 3.1.20
sprites in artifacts/round9/work/photon/evidence/sprites/.

Fixes two R13 defects:
1. Five icons (ellipsis_bubble_fill, backward, house_fill, search_icon, person_fill) had
   asymmetric bottom-right dark drop shadows inside their source PNGs, causing naive bbox
   packing to shift their visible white glyph centers by -3 to -5 px (-2.7% to -4.5%).
2. Doubling atlas resolution from 512x512 (128px/cell) to 1024x1024 (256px/cell, 224px
   inner sampling box) with clean alpha-thresholded glyph centering and RGB edge dilation
   eliminates dark mipmap fringes and keeps every icon centered within < 0.5% per axis.
"""
from pathlib import Path
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
SRC = ROOT / "artifacts/round9/work/photon/evidence/sprites"
DST = ROOT / "UnityProject/Assets/Textures/Player/Glyphs.png"

CELL = 256
INNER = 224  # PlayerChrome.shader samples lerp(0.0625, 0.9375, uv) = [16..240] = 224px
TARGET_GLYPH = 200  # Leaves clean 12px margin inside 224px sampling box (28px inside 256px cell)

SLOTS = (
    "heart_white text_bubble ellipsis_bubble_fill - "
    "backward play_fill pause_fill - "
    "more house_fill search_icon person_fill "
    "immersive_mode_off sun_max heart_fill_red immersive_mode_on"
).split()

# Icons whose source sprites contain baked dark bottom-right drop shadows.
SHADOWED = {"ellipsis_bubble_fill", "backward", "house_fill", "search_icon", "person_fill"}
# Optical horizontal offset (fraction of INNER) for asymmetric right-pointing play triangle.
OPTICAL_SHIFT_X = {"play_fill": 0.03}


def clean_shadow(rgba: np.ndarray) -> np.ndarray:
    """Strip asymmetric dark drop-shadow pixels while preserving smooth white antialiased edges."""
    out = rgba.copy().astype(np.float32)
    r, g, b, a = out[:, :, 0], out[:, :, 1], out[:, :, 2], out[:, :, 3]
    lum = 0.299 * r + 0.587 * g + 0.114 * b
    # Dark shadow pixels have low luminance (< 170) and low/mid alpha.
    # Retain only bright white glyph foreground and smooth white AA edge!
    white_weight = np.clip((lum - 135.0) / 85.0, 0.0, 1.0)
    new_a = a * white_weight
    out[:, :, 0] = 255.0
    out[:, :, 1] = 255.0
    out[:, :, 2] = 255.0
    out[:, :, 3] = np.clip(new_a, 0.0, 255.0)
    return out.astype(np.uint8)


def dilate_rgb(cell: np.ndarray, iters: int = 8) -> np.ndarray:
    """Dilate visible RGB into transparent padding so mipmap/trilinear filtering has zero dark halo."""
    out = cell.copy()
    alpha = out[:, :, 3]
    valid = alpha > 16
    rgb = out[:, :, :3].astype(np.float32)
    for _ in range(iters):
        acc = np.zeros_like(rgb)
        cnt = np.zeros(alpha.shape, dtype=np.float32)
        for dy in (-1, 0, 1):
            for dx in (-1, 0, 1):
                if dx == 0 and dy == 0:
                    continue
                sv = np.roll(np.roll(valid, dy, axis=0), dx, axis=1)
                sr = np.roll(np.roll(rgb, dy, axis=0), dx, axis=1)
                if dy == -1:
                    sv[-1, :] = False
                elif dy == 1:
                    sv[0, :] = False
                if dx == -1:
                    sv[:, -1] = False
                elif dx == 1:
                    sv[:, 0] = False
                acc += sr * sv[:, :, None]
                cnt += sv.astype(np.float32)
        fill = (~valid) & (cnt > 0)
        if not np.any(fill):
            break
        rgb[fill] = acc[fill] / cnt[fill, None]
        valid[fill] = True
    out[:, :, :3] = np.clip(np.round(rgb), 0, 255).astype(np.uint8)
    return out


def pack_icon(name: str) -> Image.Image:
    im = Image.open(SRC / f"{name}.png").convert("RGBA")
    arr = np.array(im)
    if name in SHADOWED:
        arr = clean_shadow(arr)

    ys, xs = np.where(arr[:, :, 3] > 127)
    if len(xs) == 0:
        raise ValueError(f"Empty visible glyph for {name}")
    # Crop with 2px AA padding around the visible alpha>50% glyph bbox so edges never clip.
    x0, x1 = int(xs.min()), int(xs.max())
    y0, y1 = int(ys.min()), int(ys.max())
    gw, gh = x1 - x0 + 1, y1 - y0 + 1
    pad = 2
    cx0, cy0 = max(0, x0 - pad), max(0, y0 - pad)
    cx1, cy1 = min(arr.shape[1] - 1, x1 + pad), min(arr.shape[0] - 1, y1 + pad)
    cropped = Image.fromarray(arr[cy0 : cy1 + 1, cx0 : cx1 + 1], "RGBA")

    # Scale cleanly based on the visible alpha>50% glyph size so optical weight matches Photon 3.1.20.
    scale = TARGET_GLYPH / max(gw, gh)
    rw = max(1, int(round(cropped.width * scale)))
    rh = max(1, int(round(cropped.height * scale)))
    resized = cropped.resize((rw, rh), Image.Resampling.LANCZOS)

    # Measure exact alpha>127 visible center after resize and place at cell center (127.5, 127.5).
    rarr = np.array(resized)
    rys, rxs = np.where(rarr[:, :, 3] > 127)
    rcx = (rxs.min() + rxs.max()) / 2.0
    rcy = (rys.min() + rys.max()) / 2.0

    opt_dx = OPTICAL_SHIFT_X.get(name, 0.0) * INNER
    target_cx = (CELL - 1) / 2.0 + opt_dx
    target_cy = (CELL - 1) / 2.0
    px = int(round(target_cx - rcx))
    py = int(round(target_cy - rcy))

    cell = Image.new("RGBA", (CELL, CELL), (0, 0, 0, 0))
    cell.paste(resized, (px, py))
    carr = dilate_rgb(np.array(cell), iters=10)
    return Image.fromarray(carr, "RGBA")


def main() -> None:
    atlas = Image.new("RGBA", (CELL * 4, CELL * 4), (0, 0, 0, 0))
    print(f"=== Repacking {DST.relative_to(ROOT)} ({CELL*4}x{CELL*4}, {CELL}px/cell, {INNER}px inner) ===")
    for i, name in enumerate(SLOTS):
        if name == "-":
            continue
        cell_im = pack_icon(name)
        col = i % 4
        row = 3 - (i // 4)
        atlas.paste(cell_im, (col * CELL, row * CELL))

        carr = np.array(cell_im)
        ys, xs = np.where(carr[:, :, 3] > 127)
        cx = (xs.min() + xs.max()) / 2.0
        cy = (ys.min() + ys.max()) / 2.0
        dx = cx - (CELL - 1) / 2.0
        dy = cy - (CELL - 1) / 2.0
        pct_x = 100.0 * dx / INNER
        pct_y = 100.0 * dy / INNER
        note = " [optical +3% X]" if name in OPTICAL_SHIFT_X else ""
        print(f"id={i:2d} {name:22s} w={xs.max()-xs.min()+1:3d} h={ys.max()-ys.min()+1:3d} dx={dx:+5.1f}px ({pct_x:+5.2f}%) dy={dy:+5.1f}px ({pct_y:+5.2f}%){note}")
        if name not in OPTICAL_SHIFT_X:
            assert abs(pct_x) < 1.0 and abs(pct_y) < 1.0, f"{name} off-center!"

    DST.parent.mkdir(parents=True, exist_ok=True)
    atlas.save(DST)
    print("Saved", DST)


if __name__ == "__main__":
    main()
