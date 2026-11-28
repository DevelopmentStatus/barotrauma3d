"""Measure the wall-item reference images -> Refs/wall_profiles.json.

python -I wall_profiles.py

For each Refs/generated/<item>.png (front view on the left, side view on the
right): the front-view and side-view bounding boxes, and the side view's
silhouette extent per image row, as depth in pixels from the wall edge.
WALL says which edge of the side view touches the wall (the flat back plate).
The Blender builder (build_prop_wallitems.py) turns those pixels into metres.
"""
import json
import os

import numpy as np
from PIL import Image
from scipy import ndimage

HERE = os.path.dirname(os.path.abspath(__file__))
ITEMS = {
    "04_door_button": "right", "10_ductblock": "right", "11_button": "right",
    "12_switch": "right", "13_lever": "right", "14_valve": "right", "15_lamp": "right",
    "16_emergencylight": "right", "17_alarmbuzzer": "left", "18_extinguisherbracket": "right",
    # docking tunnels (build_prop_docking.py only uses front/runs/cols)
    "08_dockingport": "left", "09_dockinghatch": "left",
}
STACKED = {"09_dockinghatch"}     # side view below the front view instead of beside it


def silhouette(path):
    a = np.asarray(Image.open(path).convert("RGB")).astype(int)
    bg = np.median(a[5:40, 5:40].reshape(-1, 3), axis=0)
    m = np.abs(a - bg).max(-1) > 14
    m[:, :12] = m[:, -12:] = m[:12] = m[-12:] = False
    return ndimage.binary_fill_holes(ndimage.binary_opening(m, iterations=2))


out = {}
for name, wall in ITEMS.items():
    m = silhouette(os.path.join(HERE, "generated", name + ".png"))
    lab, _ = ndimage.label(ndimage.binary_dilation(m, iterations=12))
    boxes = []
    for s in ndimage.find_objects(lab):
        ys, xs = np.nonzero(m[s])
        if len(xs) < 500:
            continue
        boxes.append([int(s[1].start + xs.min()), int(s[0].start + ys.min()),
                      int(s[1].start + xs.max() + 1), int(s[0].start + ys.max() + 1)])
    boxes.sort(key=(lambda b: (b[1], b[0])) if name in STACKED else None)
    side = boxes[-1]                                  # side view = right-most (or lowest) box
    front = [min(b[0] for b in boxes[:-1]), min(b[1] for b in boxes[:-1]),
             max(b[2] for b in boxes[:-1]), max(b[3] for b in boxes[:-1])]
    x0, y0, x1, y1 = side
    wall_x = x1 if wall == "right" else x0
    depth = {}
    for y in range(y0, y1):
        xs = np.nonzero(m[y, x0:x1])[0]
        if len(xs):
            depth[y] = int(wall_x - (x0 + xs.min())) if wall == "right" else int(x0 + xs.max() + 1 - wall_x)
    # Front silhouette: per-column vertical extent and per-row horizontal runs.
    fx0, fy0, fx1, fy1 = front
    cols, runs = {}, {}
    for x in range(fx0, fx1):
        ys = np.nonzero(m[fy0:fy1, x])[0]
        if len(ys):
            cols[x] = [int(fy0 + ys.min()), int(fy0 + ys.max() + 1)]
    for y in range(fy0, fy1):
        row = m[y, fx0:fx1].astype(np.int8)
        edges = np.flatnonzero(np.diff(np.concatenate([[0], row, [0]])))
        runs[y] = [[int(fx0 + a), int(fx0 + b)] for a, b in zip(edges[::2], edges[1::2])]
    out[name] = {"wall": wall, "front": front, "side": side, "parts": boxes[:-1],
                 "depth": depth, "cols": cols, "runs": runs}
    d = np.array(list(depth.values()))
    print(f"{name:24} front={front} side={side} depth min/med/max={d.min()}/{int(np.median(d))}/{d.max()}")

with open(os.path.join(HERE, "wall_profiles.json"), "w") as f:
    json.dump(out, f)
