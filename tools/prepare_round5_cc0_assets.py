#!/usr/bin/env python3
"""
Round 5 CC0 Poly Haven Environment Asset Fetcher & Offline HDR->LDR Filmic Tone-Mapper.
Downloads CC0 HDRIs & PBR textures from Poly Haven, decodes Radiance RGBE (.hdr),
rotates sun/horizon cleanly off-axis, applies cinema-calibrated ACES filmic grading
matching docs/quest3-glass-target.jpg & docs/quest3-glass-board.jpg, and writes
ready-to-import high-res textures into UnityProject/Assets/Textures/Environments/.

All sources are CC0 (Public Domain) from https://polyhaven.com/license:
  - Qwantani Sunset (Greg Zaal, Jarod Guest)
  - Bell Park Pier (Greg Zaal)
  - Lago d'Isola (Andreas Mischok)
  - Dark Wood 2K PBR (Dimitrios Savva, Rico Cilliers, Dario Barresi)
"""
import os
import struct
import urllib.request
import numpy as np
from PIL import Image

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CACHE_DIR = os.path.join(ROOT, "ArtSources", "PolyHaven_CC0")
UNITY_TEX_DIR = os.path.join(ROOT, "UnityProject", "Assets", "Textures", "Environments")
os.makedirs(CACHE_DIR, exist_ok=True)
os.makedirs(UNITY_TEX_DIR, exist_ok=True)


def pick_opener():
    proxy = urllib.request.ProxyHandler({
        "http": "http://127.0.0.1:1100",
        "https": "http://127.0.0.1:1100",
    })
    for name, op in [("proxy_1100", urllib.request.build_opener(proxy)), ("direct", urllib.request.build_opener())]:
        try:
            req = urllib.request.Request(
                "https://dl.polyhaven.org/file/ph-assets/Textures/jpg/2k/dark_wood/dark_wood_diff_2k.jpg",
                method="HEAD",
                headers={"User-Agent": "PhotonVR-AssetFetcher/1.0"},
            )
            with op.open(req, timeout=8) as r:
                print(f"[CC0] Connected via {name}: HTTP {r.status}")
                return op
        except Exception as e:
            print(f"[CC0] {name} failed: {e}")
    raise RuntimeError("Cannot reach dl.polyhaven.org via proxy 1100 or direct connection")


def download(opener, filename, url):
    dst = os.path.join(CACHE_DIR, filename)
    if os.path.exists(dst) and os.path.getsize(dst) > 50000:
        print(f"[CC0] Cached: {filename} ({os.path.getsize(dst):,} B)")
        return dst
    print(f"[CC0] Downloading {filename} ...")
    req = urllib.request.Request(url, headers={"User-Agent": "PhotonVR-AssetFetcher/1.0"})
    with opener.open(req, timeout=180) as r, open(dst, "wb") as f:
        while True:
            chunk = r.read(262144)
            if not chunk:
                break
            f.write(chunk)
    print(f"[CC0] Downloaded {filename} ({os.path.getsize(dst):,} B)")
    return dst


def read_radiance_hdr(path):
    """Fast pure-NumPy Radiance .hdr (RGBE + RLE) decoder returning float32 (H, W, 3) linear RGB."""
    with open(path, "rb") as f:
        data = f.read()

    # Parse header lines until empty line
    pos = 0
    while True:
        nl = data.find(b"\n", pos)
        if nl < 0:
            raise ValueError("Invalid HDR header")
        line = data[pos:nl].strip()
        pos = nl + 1
        if len(line) == 0:
            break

    # Resolution line: -Y height +X width
    nl = data.find(b"\n", pos)
    res_line = data[pos:nl].decode("ascii").strip().split()
    pos = nl + 1
    height = int(res_line[1])
    width = int(res_line[3])
    print(f"[HDR] Decoding {os.path.basename(path)}: {width}x{height} ...")

    raw = np.frombuffer(data, dtype=np.uint8, offset=pos)
    rgbe = np.empty((height, width, 4), dtype=np.uint8)
    idx = 0
    raw_len = len(raw)

    for y in range(height):
        if idx + 4 <= raw_len and raw[idx] == 2 and raw[idx + 1] == 2 and ((int(raw[idx + 2]) << 8) | int(raw[idx + 3])) == width:
            idx += 4
            for ch in range(4):
                x = 0
                while x < width:
                    code = int(raw[idx])
                    idx += 1
                    if code > 128:
                        run = code - 128
                        val = raw[idx]
                        idx += 1
                        rgbe[y, x:x + run, ch] = val
                        x += run
                    else:
                        rgbe[y, x:x + code, ch] = raw[idx:idx + code]
                        idx += code
                        x += code
        else:
            count = width * 4
            rgbe[y] = raw[idx:idx + count].reshape((width, 4))
            idx += count

    # Convert RGBE -> linear float32
    exp = rgbe[:, :, 3].astype(np.int32)
    mask = exp > 0
    rgb = np.zeros((height, width, 3), dtype=np.float32)
    scale = np.zeros((height, width), dtype=np.float32)
    scale[mask] = np.ldexp(1.0, exp[mask] - 136).astype(np.float32)
    rgb[:, :, 0] = (rgbe[:, :, 0].astype(np.float32) + 0.5) * scale
    rgb[:, :, 1] = (rgbe[:, :, 1].astype(np.float32) + 0.5) * scale
    rgb[:, :, 2] = (rgbe[:, :, 2].astype(np.float32) + 0.5) * scale
    return rgb


def aces_filmic(x):
    a, b, c, d, e = 2.51, 0.03, 2.43, 0.59, 0.14
    return np.clip((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0)


def linear_to_srgb_u8(lin):
    lin = np.clip(lin.astype(np.float32, copy=False), np.float32(0.0), np.float32(1.0))
    inv_g = np.float32(1.0 / 2.4)
    srgb = np.where(lin <= np.float32(0.0031308), lin * np.float32(12.92), np.float32(1.055) * np.power(lin, inv_g) - np.float32(0.055))
    return np.clip(np.round(srgb * np.float32(255.0)), 0, 255).astype(np.uint8)


def save_sky_png(rgb_lin, out_name, yaw_shift_deg=0.0):
    if abs(yaw_shift_deg) > 0.01:
        shift_px = int(round((yaw_shift_deg / 360.0) * rgb_lin.shape[1]))
        rgb_lin = np.roll(rgb_lin, shift_px, axis=1)
    u8 = linear_to_srgb_u8(rgb_lin)
    out_path = os.path.join(UNITY_TEX_DIR, out_name)
    Image.fromarray(u8, mode="RGB").save(out_path, optimize=False)
    print(f"[Sky] Saved {out_name}: {u8.shape[1]}x{u8.shape[0]} ({os.path.getsize(out_path):,} B)")
    return out_path


def grade_twilight_cabin(hdr):
    """Qwantani Sunset -> deep moody blue-hour twilight mountain valley matching quest3-glass-target.jpg (sun strictly off-window)."""
    h, w, _ = hdr.shape
    # Rotate sun safely off the panoramic window (+112 deg) so warm rose-peach afterglow graces the right bay
    # while deep twilight blue-indigo fills center & left valley!
    col = hdr * np.float32(0.16)
    col[:, :, 0] *= np.float32(1.02)
    col[:, :, 1] *= np.float32(0.88)
    col[:, :, 2] *= np.float32(1.32)
    toned = aces_filmic(col)
    # Deepen upper zenith and lower ground slightly for moody cinema balance
    y = np.linspace(0.0, 1.0, h, dtype=np.float32)[:, None, None]
    zenith_dim = np.clip(0.55 + 0.45 * (y / 0.45), 0.55, 1.0)
    lower_atten = np.where(y > 0.53, np.clip(1.0 - (y - 0.53) * 1.45, 0.28, 1.0), 1.0)
    toned = toned * zenith_dim * lower_atten
    toned = np.clip(toned + np.array([0.003, 0.005, 0.012], dtype=np.float32), 0.0, 1.0)
    return save_sky_png(toned, "Sky_TwilightCabin_4K.png", yaw_shift_deg=118.0)


def grade_lakeside_pier(hdr):
    """Bell Park Pier -> deep blue-hour lakeside dusk with warm right-horizon afterglow & zero original pier artifact."""
    h, w, _ = hdr.shape
    col = hdr * np.float32(0.19)
    col[:, :, 0] *= np.float32(1.10)
    col[:, :, 1] *= np.float32(0.90)
    col[:, :, 2] *= np.float32(1.34)
    toned = aces_filmic(col)

    # Smoothly replace original lower hemisphere below horizon (y > 0.505) with clean soft sky reflection
    # so zero original wooden pier or camera tripod ever appears anywhere in 360 deg!
    y = np.linspace(0.0, 1.0, h, dtype=np.float32)[:, None, None]
    water_blend = np.clip((y - 0.502) / 0.032, 0.0, 1.0)
    mirrored = toned[::-1, :, :] * np.float32(0.36)
    mirrored[:, :, 2] *= np.float32(1.16)
    toned = toned * (np.float32(1.0) - water_blend) + mirrored * water_blend
    # Subtle warm dusk rose tint near horizon on right-side clouds
    horizon_glow = np.exp(-((y - 0.47) * 9.5) ** 2) * np.float32(0.035)
    toned[:, :, 0] = np.clip(toned[:, :, 0] + horizon_glow[:, :, 0], 0.0, 1.0)
    toned[:, :, 1] = np.clip(toned[:, :, 1] + horizon_glow[:, :, 0] * np.float32(0.45), 0.0, 1.0)
    toned = np.clip(toned + np.array([0.0025, 0.0055, 0.014], dtype=np.float32), 0.0, 1.0)
    return save_sky_png(toned, "Sky_LakesidePier_4K.png", yaw_shift_deg=-38.0)


def grade_moonlit_ridge(hdr):
    """Lago d'Isola -> deep nocturnal moonlit alpine ridge matching quest3-glass-board.jpg (single natural moon!)."""
    h, w, _ = hdr.shape
    # Clamp extreme HDR sun spikes first so the original sun naturally becomes a serene lunar disc + soft halo (NO double moon!)
    clamped = np.minimum(hdr, np.float32(18.0))
    lum = np.float32(0.2126) * clamped[:, :, 0] + np.float32(0.7152) * clamped[:, :, 1] + np.float32(0.0722) * clamped[:, :, 2]
    night = np.empty_like(clamped)
    night[:, :, 0] = (clamped[:, :, 0] * np.float32(0.30) + lum * np.float32(0.70)) * np.float32(0.048)
    night[:, :, 1] = (clamped[:, :, 1] * np.float32(0.40) + lum * np.float32(0.60)) * np.float32(0.088)
    night[:, :, 2] = (clamped[:, :, 2] * np.float32(0.50) + lum * np.float32(0.50)) * np.float32(0.195)
    toned = aces_filmic(night)

    # Keep snow ridges and pine silhouettes crisply separated while keeping cinema night luminance calm
    y = np.linspace(0.0, 1.0, h, dtype=np.float32)[:, None, None]
    zenith_dark = np.clip(0.38 + 0.62 * np.sin(y * np.float32(np.pi)), 0.30, 1.0)
    toned = toned * zenith_dark
    toned = np.clip(toned + np.array([0.0020, 0.0040, 0.0100], dtype=np.float32), 0.0, 1.0)
    return save_sky_png(toned, "Sky_MoonlitRidge_4K.png", yaw_shift_deg=6.0)


def copy_wood_pbr(diff_src, nor_src, rough_src):
    for src, dst_name in [
        (diff_src, "DarkWood_BaseColor_2K.jpg"),
        (nor_src, "DarkWood_Normal_2K.jpg"),
        (rough_src, "DarkWood_Roughness_2K.jpg"),
    ]:
        dst = os.path.join(UNITY_TEX_DIR, dst_name)
        with open(src, "rb") as f_in, open(dst, "wb") as f_out:
            f_out.write(f_in.read())
        print(f"[PBR] Copied {dst_name} ({os.path.getsize(dst):,} B)")


def main():
    op = pick_opener()
    diff = download(op, "dark_wood_diff_2k.jpg", "https://dl.polyhaven.org/file/ph-assets/Textures/jpg/2k/dark_wood/dark_wood_diff_2k.jpg")
    nor = download(op, "dark_wood_nor_gl_2k.jpg", "https://dl.polyhaven.org/file/ph-assets/Textures/jpg/2k/dark_wood/dark_wood_nor_gl_2k.jpg")
    rough = download(op, "dark_wood_rough_2k.jpg", "https://dl.polyhaven.org/file/ph-assets/Textures/jpg/2k/dark_wood/dark_wood_rough_2k.jpg")
    copy_wood_pbr(diff, nor, rough)

    # Download real 4K HDRIs (4096x2048 HDR -> crisp ASTC 6x6 mobile VR skybox, fast download & zero memory bloat!)
    q_hdr = download(op, "qwantani_sunset_4k.hdr", "https://dl.polyhaven.org/file/ph-assets/HDRIs/hdr/4k/qwantani_sunset_4k.hdr")
    b_hdr = download(op, "bell_park_pier_4k.hdr", "https://dl.polyhaven.org/file/ph-assets/HDRIs/hdr/4k/bell_park_pier_4k.hdr")
    l_hdr = download(op, "lago_disola_4k.hdr", "https://dl.polyhaven.org/file/ph-assets/HDRIs/hdr/4k/lago_disola_4k.hdr")

    grade_twilight_cabin(read_radiance_hdr(q_hdr))
    grade_lakeside_pier(read_radiance_hdr(b_hdr))
    grade_moonlit_ridge(read_radiance_hdr(l_hdr))

    # Write CC0 Attribution record
    attr_path = os.path.join(UNITY_TEX_DIR, "POLYHAVEN_CC0_ATTRIBUTION.md")
    with open(attr_path, "w", encoding="utf-8") as f:
        f.write(
            "# Poly Haven CC0 Source Attribution (Round 5 Environments)\n\n"
            "All environment source HDRIs and PBR textures are licensed under CC0 1.0 Public Domain (https://polyhaven.com/license):\n"
            "- `Sky_TwilightCabin_4K.png`: Derived from *Qwantani Sunset* (4K HDR) by Greg Zaal & Jarod Guest — ACES filmic twilight grade, sun rotated off-axis.\n"
            "- `Sky_LakesidePier_4K.png`: Derived from *Bell Park Pier* (4K HDR) by Greg Zaal — blue-hour lakeside grade, clean lower water reflection.\n"
            "- `Sky_MoonlitRidge_4K.png`: Derived from *Lago d'Isola* (4K HDR) by Andreas Mischok — nocturnal moonlit alpine re-grade with off-axis silver moon.\n"
            "- `DarkWood_*_2K.jpg`: *Dark Wood* 2K PBR (BaseColor, OpenGL Normal, Roughness) by Dimitrios Savva, Rico Cilliers & Dario Barresi.\n"
        )
    print("[CC0] All Round 5 environment assets prepared successfully!")


if __name__ == "__main__":
    main()
