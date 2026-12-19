"""Prepare the Jezero horizon and regolith from NASA/JPL-Caltech/ASU/MSSS PIA26699.
Pass the downloaded JPEG as the only argument. Requires Pillow and numpy.
https://assets.science.nasa.gov/content/dam/science/psd/photojournal/pia/pia26/pia26699/PIA26699.jpg
"""
from pathlib import Path
import sys
import numpy as np
from PIL import Image, ImageFilter

out = Path(__file__).resolve().parents[1] / 'UnityProject/Assets/Textures/Environments'
im = Image.open(sys.argv[1]).convert('RGB')
if im.size != (10000, 2278):
    raise ValueError('Expected PIA26699 at 10000 x 2278')
# Preserve the complete ridge. Exclude the rover, invalid mosaic edges and wheel tracks.
strip = np.array(im.crop((0, 0, 10000, 1250)).resize((8192, 1024), Image.Resampling.LANCZOS), dtype=np.float32)
for x in range(8192):
    # At the panorama seam the rover intrudes into the rightmost 4% of the image.
    d = min(x, 8192-x)
    y0 = int(min(850, 391 + d * .37))
    w = np.clip((np.arange(1024)-y0)/80, 0., 1.)[:,None]
    strip[:, x] += (strip[:, 4700+x%1850]-strip[:, x]) * w
for x in range(32):
    a, b = strip[:,x].copy(), strip[:,-1-x].copy()
    strip[:,x] += (b-a)*(.5-x/64)
    strip[:,-1-x] += (a-b)*(.5-x/64)
Image.fromarray(strip.clip(0,255).astype('uint8')).save(out/'Mars_Jezero.jpg',quality=96,subsampling=0)
# High-pass a patch of real ground. Blend shifted edges, then tile it at two scales.
patch = im.crop((4930, 718, 5954, 1742))
tex = np.array(patch,dtype=np.float32) - np.array(patch.filter(ImageFilter.GaussianBlur(27)),dtype=np.float32)
for axis in (0,1):
    tex = np.roll(tex,512,axis=axis)
    w = np.clip(1 - abs(np.arange(1024)-512)/95,0,1).reshape((1024,1,1) if axis==0 else (1,1024,1))
    tex += w * (np.roll(tex,380,axis=axis)-tex)
Image.fromarray((tex*1.7+[164,104,69]).clip(0,255).astype('uint8')).save(out/'Mars_Dust.jpg',quality=96)
