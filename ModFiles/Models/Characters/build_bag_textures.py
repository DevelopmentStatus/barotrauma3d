"""Textures for the Bag-slot wearables (toolbelt, backpack, bandolier).

Run with the system Python (needs Pillow, NumPy, SciPy), before build_human_bags.py:
    python build_bag_textures.py

For each item, crops the worn sprite's SourceRect from the game sheet, bleeds the
nearest opaque colour into the transparent pixels (so stretched faces and edges
never sample the background), and adds a strip of plain webbing below it for
belts and straps. Writes Textures/Bag_<id>.png. The crop keeps its pixel
coordinates (top-left at 0,0), so build_human_bags.py can map sprite rects
directly; the webbing strip lives at WEBBING_Y.
"""
import json
import os

import numpy as np
from PIL import Image
from scipy import ndimage

HERE = os.path.dirname(os.path.abspath(__file__))
ITEMS = r"A:\gameassets\barotrauma3d\build\test-game\Content\Items"
WEBBING_H = 16

# identifier: (sheet, SourceRect of the <Wearable> sprite)
BAGS = {
    "toolbelt": (r"Tools\tools.png", (256, 102, 112, 54)),
    "backpack": (r"Tools\tools.png", (3, 259, 68, 110)),
    "bandolier": (r"JobGear\TalentGear.png", (217, 209, 75, 97)),
}


def bleed(rgba):
    opaque = rgba[..., 3] > 128
    _, (iy, ix) = ndimage.distance_transform_edt(~opaque, return_indices=True)
    out = rgba[iy, ix].copy()
    out[..., 3] = 255
    return out, opaque


def webbing(colour, w, h):
    """Plain strap: the item's dark colour, slightly lighter stitched edges."""
    strip = np.tile(np.array([*colour, 255], np.float32), (h, w, 1))
    edge = np.clip(np.array(colour, np.float32) * 1.45 + 8, 0, 255)
    for y in (2, h - 3):
        strip[y, ::3, :3] = edge
    strip[h // 2, :, :3] *= 0.85                                  # centre weave line
    rng = np.random.default_rng(7)
    strip[..., :3] *= rng.uniform(0.92, 1.06, (h, w, 1))          # weave noise
    return np.clip(strip, 0, 255).astype(np.uint8)


def build(ident, sheet, rect):
    x, y, w, h = rect
    src = np.array(Image.open(os.path.join(ITEMS, sheet)).convert("RGBA"))[y:y + h, x:x + w]
    filled, opaque = bleed(src)
    rgb = src[..., :3][opaque].astype(np.float32)
    lum = rgb @ np.array([0.299, 0.587, 0.114], np.float32)
    band = (lum >= np.percentile(lum, 20)) & (lum <= np.percentile(lum, 50))   # skip the outlines
    colour = np.median(rgb[band], axis=0)
    canvas = np.zeros((h + WEBBING_H, w, 4), np.uint8)
    canvas[:h] = filled
    canvas[h:] = webbing(colour, w, WEBBING_H)
    path = os.path.join(HERE, "Textures", f"Bag_{ident}.png")
    Image.fromarray(canvas).save(path)
    return dict(path=path, size=[w, h + WEBBING_H], webbing_y=h, webbing_rgb=[round(float(c)) for c in colour])


if __name__ == "__main__":
    print(json.dumps({k: build(k, *v) for k, v in BAGS.items()}, indent=1))
