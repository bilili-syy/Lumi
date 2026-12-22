"""Grade Mars textures from NASA/JPL-Caltech/ASU/MSSS PIA26699 or the original repository JPEGs.

Run with PIA26699.jpg or --regrade-existing. Requires Pillow and NumPy.
https://assets.science.nasa.gov/content/dam/science/psd/photojournal/pia/pia26/pia26699/PIA26699.jpg
"""
import argparse
import hashlib
from io import BytesIO
from pathlib import Path
import subprocess

import numpy as np
from PIL import Image, ImageFilter

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / 'UnityProject/Assets/Textures/Environments'
BASE = '3f293cf7738a1fe3c60f671d66438f15d146436c'
DUST_BASE = np.array([128, 84, 58], dtype=np.float32)


def grade_ridge(strip):
    # Work in strips to limit peak memory for the 8K panorama.
    # The repository crop still averages 0.150 after the shoulder. Reserve a small
    # JPEG margin below 0.14 without shifting hue or changing the shoulder knee.
    result = np.empty(strip.shape, dtype=np.uint8)
    for start in range(0, len(strip), 128):
        rgb = strip[start:start + 128].astype(np.float32) / 255
        rgb = .60 * np.where(rgb <= .04045, rgb / 12.92, ((rgb + .055) / 1.055) ** 2.4)
        y = rgb @ np.array([.2126, .7152, .0722], dtype=np.float32)
        target = np.minimum(y, .30) + .35 * np.maximum(0, y - .30)
        rgb *= (target / np.maximum(y, 1e-8))[:, :, None]
        rgb = .85 * rgb + .15 * target[:, :, None]
        rgb *= .925
        srgb = np.where(rgb <= .0031308, 12.92 * rgb, 1.055 * rgb ** (1 / 2.4) - .055)
        result[start:start + 128] = np.rint(srgb.clip(0, 1) * 255)
    return result


def from_nasa(source):
    with Image.open(source) as image:
        if image.size != (10000, 2278):
            raise ValueError('Expected PIA26699 at 10000 x 2278')
        im = image.convert('RGB')
    # Preserve the complete ridge. Exclude the rover, invalid mosaic edges and wheel tracks.
    strip = np.array(im.crop((0, 0, 10000, 1250)).resize((8192, 1024), Image.Resampling.LANCZOS), dtype=np.float32)
    for x in range(8192):
        d = min(x, 8192 - x)
        y0 = int(min(850, 391 + d * .37))
        w = np.clip((np.arange(1024) - y0) / 80, 0., 1.)[:, None]
        strip[:, x] += (strip[:, 4700 + x % 1850] - strip[:, x]) * w
    for x in range(32):
        a, b = strip[:, x].copy(), strip[:, -1-x].copy()
        strip[:, x] += (b-a) * (.5 - x/64)
        strip[:, -1-x] += (a-b) * (.5 - x/64)
    # High-pass a patch of real ground. Blend shifted edges, then tile it at two scales.
    patch = im.crop((4930, 718, 5954, 1742))
    tex = np.array(patch, dtype=np.float32) - np.array(patch.filter(ImageFilter.GaussianBlur(27)), dtype=np.float32)
    for axis in (0, 1):
        tex = np.roll(tex, 512, axis=axis)
        w = np.clip(1 - abs(np.arange(1024)-512)/95, 0, 1).reshape((1024, 1, 1) if axis == 0 else (1, 1024, 1))
        tex += w * (np.roll(tex, 380, axis=axis) - tex)
    return strip, tex * .9 + DUST_BASE


def original(name, digest, size):
    path = OUT / name
    data = path.read_bytes()
    # A second run must never apply another 0.60 gain to the already graded image.
    if hashlib.sha256(data).hexdigest() != digest:
        data = subprocess.check_output(['git', 'show', BASE + ':' + path.relative_to(ROOT).as_posix()], cwd=ROOT)
    if hashlib.sha256(data).hexdigest() != digest:
        raise ValueError('Expected original ungraded ' + name)
    with Image.open(BytesIO(data)) as image:
        if image.size != size:
            raise ValueError('Unexpected size for ' + name)
        return np.asarray(image.convert('RGB'))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument('source', type=Path, nargs='?')
    source.add_argument('--regrade-existing', action='store_true')
    args = parser.parse_args()
    if args.regrade_existing:
        strip = original('Mars_Jezero.jpg', '520c0e553cd50fd68e7fcbb22269a94e3a5891c162426fc0928798db305cc1cc', (8192, 1024))
        dust = original('Mars_Dust.jpg', 'c64f19701da8b86810dad98ea3a430d6e156184b4c93d2aa75fc704009195aae', (1024, 1024))
        dust = (dust.astype(np.float32) - dust.mean(axis=(0, 1)).astype(np.float32)) * (.9 / 1.7) + DUST_BASE
    else:
        strip, dust = from_nasa(args.source)
    Image.fromarray(grade_ridge(strip)).save(OUT / 'Mars_Jezero.jpg', quality=96, subsampling=0)
    Image.fromarray(np.rint(dust.clip(0, 255)).astype('uint8')).save(OUT / 'Mars_Dust.jpg', quality=96)


if __name__ == '__main__':
    main()
