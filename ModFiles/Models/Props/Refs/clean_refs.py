"""Make texture-ready copies of the ChatGPT reference images.

python -I clean_refs.py   (from anywhere)

Refs/generated/*.png -> Refs/clean/*.png: the flat light-grey background (sampled
in the top-left corner) is replaced by dark steel, so anti-aliased edges don't
show up as white on the model. Only background connected to the image border is
replaced, plus a thin blended fringe around it: light-grey glass or paint inside
a part (the lamp lens) has the same colour as the background and must stay.
Parts with real see-through holes (HOLES) also get their enclosed background
pockets darkened (hatch frame slots, door frame opening, vent cover).
"""
import glob
import os

import numpy as np
from PIL import Image
from scipy import ndimage

HERE = os.path.dirname(os.path.abspath(__file__))
SRC, DST = os.path.join(HERE, "generated"), os.path.join(HERE, "clean")
DARK = np.array([38, 38, 40])
HOLES = {"01_door_frame", "05_hatch_frame", "10_ductblock"}

os.makedirs(DST, exist_ok=True)
for path in sorted(glob.glob(os.path.join(SRC, "*.png"))):
    name = os.path.splitext(os.path.basename(path))[0]
    a = np.asarray(Image.open(path).convert("RGB")).astype(int)
    bg = np.median(a[5:40, 5:40].reshape(-1, 3), axis=0)
    diff = np.abs(a - bg)
    grey = (a.max(-1) - a.min(-1)) <= 8
    flat = (diff.max(-1) <= 9) & grey
    if name not in HOLES:
        lab, _ = ndimage.label(flat)
        border = np.unique(np.concatenate([lab[0], lab[-1], lab[:, 0], lab[:, -1]]))
        flat = np.isin(lab, border[border > 0])
    # fringe: near-background pixels right next to the replaced area
    near = (diff.max(-1) <= 22) & grey & ~flat & ndimage.binary_dilation(flat, iterations=3)
    out = a.copy()
    out[flat] = DARK
    out[near] = (out[near] + DARK) // 2
    Image.fromarray(out.astype(np.uint8)).save(os.path.join(DST, name + ".png"))
    print(name, int(flat.sum()), int(near.sum()))
