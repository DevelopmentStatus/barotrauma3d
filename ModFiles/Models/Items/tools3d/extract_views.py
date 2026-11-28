"""Extracts the four views of an orthographic tool sheet (SIDE, TOP, BOTTOM, FRONT in one row) into
silhouette polygons in one shared item space, plus a bled texture atlas of the views.

Item space (as ItemMesh): +X toward the muzzle (sprite right), +Y up, +Z out of the SIDE view toward the
viewer. Units are SIDE-view pixels, origin at the centre of the SIDE view's box.

The sheets do not line the views up pixel for pixel, so TOP and BOTTOM are stretched along X to the SIDE
view's length, and across to the FRONT view's width. FRONT shares the SIDE view's rows.

    python ModFiles/Models/Items/weldingtool/extract_views.py "<sheet.png>" <out_dir>
"""
from __future__ import annotations

import json
import os
import sys

import cv2
import numpy as np

BG = 224          # sheet background grey
BG_TOL = 10
BAND = (150, 550)  # rows holding the views (title above, labels below)
TEX_SIZE = (2048, 512)


def views(img: np.ndarray):
    dev = np.abs(img.astype(np.int16) - BG).max(2)
    fg = (dev > BG_TOL).astype(np.uint8)
    fg[:BAND[0]] = 0
    fg[BAND[1]:] = 0
    fg = cv2.morphologyEx(fg, cv2.MORPH_CLOSE, np.ones((5, 5), np.uint8))
    n, lab, st, _ = cv2.connectedComponentsWithStats(fg)
    comps = sorted((i for i in range(1, n) if st[i, 4] > 2000), key=lambda i: st[i, 0])
    if len(comps) != 4:
        raise RuntimeError(f"expected 4 views, found {len(comps)}")
    out = []
    for i in comps:
        m = (lab == i).astype(np.uint8)
        # Fill pin holes inside the part but keep real through-holes (bigger than a few pixels).
        x, y, w, h = st[i, :4]
        out.append({"mask": m, "box": (int(x), int(y), int(w), int(h))})
    return fg, out


def contours(mask: np.ndarray, eps: float = 1.2, min_area: float = 400):
    cs, hier = cv2.findContours(mask, cv2.RETR_CCOMP, cv2.CHAIN_APPROX_NONE)
    shapes = []
    for i, c in enumerate(cs):
        if hier[0][i][3] != -1:
            continue
        if cv2.contourArea(c) < min_area:
            continue
        outer = cv2.approxPolyDP(c, eps, True)[:, 0, :].tolist()
        holes = []
        child = hier[0][i][2]
        while child != -1:
            if cv2.contourArea(cs[child]) > 60:
                holes.append(cv2.approxPolyDP(cs[child], eps, True)[:, 0, :].tolist())
            child = hier[0][child][0]
        shapes.append({"outer": outer, "holes": holes})
    return shapes


def bleed(img: np.ndarray, fg: np.ndarray, trim: int = 2) -> np.ndarray:
    """Every background pixel takes the colour of the nearest part pixel. The pale anti-aliased rim the sheet
    draws round each view is trimmed first, so edge faces never pick up a white outline."""
    from scipy.ndimage import distance_transform_edt
    known = cv2.erode(fg.astype(np.uint8), np.ones((2 * trim + 1, 2 * trim + 1), np.uint8)).astype(bool)
    _, (iy, ix) = distance_transform_edt(~known, return_indices=True)
    return img[iy, ix]


def fill(shapes, h, w, to_px):
    """Rasterises outlines given in item units; to_px maps an (a, b) item point to raster (col, row)."""
    r = np.zeros((h, w), np.uint8)
    for s in shapes:
        pts = [np.round(np.array([to_px(a, b) for a, b in p])).astype(np.int32) for p in [s["outer"]] + s["holes"]]
        cv2.fillPoly(r, [pts[0]], 1)
        for hole in pts[1:]:
            cv2.fillPoly(r, [hole], 0)
    return r


def outline(r, to_item):
    out = []
    for s in contours(r, eps=0.8, min_area=20):
        conv = lambda pts: [list(to_item(u, v)) for u, v in pts]
        out.append({"outer": conv(s["outer"]), "holes": [conv(hh) for hh in s["holes"]]})
    return out


def squeeze(r, centre, scale, full, keep_thin=True):
    """Narrows each column of r (depth along the rows, centred on row `centre`) toward the target depth
    scale * full. Wide parts are scaled down to it; parts already thinner than the target keep their own
    depth, so nozzles, pipes and grips aren't flattened. Returns the raster and each column's factor."""
    h, w = r.shape
    out = np.zeros_like(r)
    factors = []
    t = np.arange(h) - centre
    for c in range(w):
        idx = np.flatnonzero(r[:, c])
        if idx.size == 0:
            factors.append(scale)
            continue
        half = (idx.max() - idx.min() + 1) / 2
        f = max(scale, min(1.0, scale * full / 2 / half)) if keep_thin else scale
        src = np.round(t / f + centre).astype(int)
        ok = (src >= 0) & (src < h)
        out[ok, c] = r[src[ok], c]
        factors.append(round(float(f), 4))
    return out, factors


def depth_outline(top, bottom, x_split, sw, fw, scale, keep_thin):
    """One outline for the depth seen from above and below: where TOP and BOTTOM both have the part. Intersecting
    them here gives Blender one boolean instead of two with coincident faces, which the exact solver tears.
    The depth is then squeezed toward scale * fw (squeeze). In front of x_split (None: nowhere) the outline is
    empty, so the hull stops there and lathe_parts builds the rest.

    Returns the outline and each item-x column's depth factor (for the texture mapping)."""
    pad = 4
    w, h = int(sw) + 2 * pad, int(fw) + 2 * pad
    ox, oz = sw / 2 + pad, fw / 2 + pad  # item (x, z) -> raster (x + ox, z + oz)
    px = lambda x, z: (x + ox, z + oz)
    r = fill(top, h, w, px) & fill(bottom, h, w, px)
    if x_split is not None:
        r[:, int(round(x_split + ox)):] = 0  # the lathe parts (lathe_parts) take over from here
    r, factors = squeeze(r, oz, scale, fw, keep_thin)
    return outline(r, lambda u, v: (u - ox, v - oz)), {"x0": -ox, "f": factors}


def front_outline(front, sh, fw, scale, keep_thin):
    """The FRONT outline squeezed like the depth outline, row by row, to a 4% wider target so its side walls never
    coincide with the depth outline's (coplanar faces tear the exact boolean). Returns it and each item-y row's
    factor."""
    pad = 12
    w, h = int(fw) + 2 * pad, int(sh) + 2 * pad
    oz, oy = fw / 2 + pad, sh / 2 + pad  # item (z, y) -> raster (z + oz, oy - y)
    r = fill(front, h, w, lambda z, y: (z + oz, oy - y))
    rt, factors = squeeze(np.ascontiguousarray(r.T), oz, min(1.0, scale * 1.04) if keep_thin else scale, fw,
                          keep_thin)
    return outline(rt.T.copy(), lambda u, v: (u - oz, oy - v)), {"y0": oy, "f": factors}


SPLIT_MIN_COLS = 20  # a chain this long is a barrel of its own, not a prong


def lathe_parts(side_mask, scx, scy, x_split, step=2):
    """Each separate SIDE part in front of x_split (nozzle, spike, barrel), as rings round its own axis:
    [[x, y_centre, radius], ...] in item units. The sheets are AI-generated, and TOP sometimes disagrees with
    SIDE near the muzzle (two spikes stacked in SIDE and FRONT but side by side in TOP). SIDE is the reference,
    so the muzzle parts are turned from the SIDE profile alone."""
    u0 = int(round(x_split + scx))
    sub = side_mask[:, u0:] > 0
    # Follow each vertical run of the silhouette column by column, from the tip back toward the body: stacked
    # barrels are clearly apart near their tips and often touch near the body. Where one run covers two or more
    # long chains (the barrels have merged in the silhouette), it is split between them at the midpoints of the
    # gaps they had, so each barrel keeps its own height and stays round. Short chains (prongs, claws) just end.
    chains, open_ = [], []
    for c in range(sub.shape[1] - 1, -1, -1):
        rows = np.flatnonzero(sub[:, c])
        runs = np.split(rows, np.flatnonzero(np.diff(rows) > 1) + 1) if rows.size else []
        runs = [(r[0], r[-1] + 1) for r in runs if len(r) >= 2]
        nxt = []
        for y0, y1 in runs:
            hits = [ch for ch in open_ if ch not in nxt and min(y1, ch["last"][1]) - max(y0, ch["last"][0]) > 0]
            long_ = sorted((ch for ch in hits if len(ch["cols"]) >= SPLIT_MIN_COLS), key=lambda ch: ch["last"][0])
            if len(long_) >= 2:
                cuts = [y0] + [int(round((p["last"][1] + q["last"][0]) / 2)) for p, q in zip(long_, long_[1:])] + [y1]
                for ch, a0, a1 in zip(long_, cuts, cuts[1:]):
                    if a1 - a0 >= 2:
                        ch["cols"].append((c, a0, a1))
                        ch["last"] = (a0, a1)
                        nxt.append(ch)
                continue
            if hits:
                best = max(hits, key=lambda ch: (len(ch["cols"]) >= SPLIT_MIN_COLS,
                                                 min(y1, ch["last"][1]) - max(y0, ch["last"][0])))
            else:
                best = {"cols": []}
                chains.append(best)
            best["cols"].append((c, y0, y1))
            best["last"] = (y0, y1)
            nxt.append(best)
        open_ = nxt
    for ch in chains:
        ch["cols"].reverse()  # rear to tip
    parts = []
    for ch in chains:
        cols = ch["cols"]
        if len(cols) < 3:
            continue
        pick = cols[::step] + ([cols[-1]] if (len(cols) - 1) % step else [])
        rings = [[float(u0 + c - scx), float(scy - (y0 + y1) / 2), float((y1 - y0) / 2)] for c, y0, y1 in pick]
        rings[-1][0] += 1.0  # to the far edge of the last column
        parts.append(rings)
    return parts


def main():
    sheet, out_dir = sys.argv[1], sys.argv[2]
    opts = dict(zip(sys.argv[3::2], sys.argv[4::2]))
    round_from = float(opts["--round-from"]) if "--round-from" in opts else None  # fraction of the length, from the rear
    depth_scale = float(opts.get("--depth-scale", 1.0))  # body depth relative to the sheet's FRONT width
    keep_thin = opts.get("--keep-thin", "1") == "1"  # 0: scale every part's depth evenly
    os.makedirs(out_dir, exist_ok=True)
    img = cv2.imread(sheet)
    fg, (side, top, bottom, front) = views(img)

    sx, sy, sw, sh = side["box"]
    scx, scy = sx + sw / 2, sy + sh / 2
    fx, fy, fw, fh = front["box"]
    fcx = fx + fw / 2
    tx, ty, tw, th = top["box"]
    bx, by, bw, bh = bottom["box"]

    # Affine maps from sheet pixels (u, v) to item space, per view: a = (scale_u, offset_u, scale_v, offset_v).
    kz_t = fw / th
    kz_b = fw / bh
    maps = {
        # SIDE: X = u - scx, Y = scy - v
        "side": {"x": [1.0, -scx], "y": [-1.0, scy]},
        # TOP: X stretched to the side length; image down is +Z
        "top": {"x": [sw / tw, sx - tx * sw / tw - scx], "z": [kz_t, -(ty + th / 2) * kz_t]},
        # BOTTOM: image down is -Z
        "bottom": {"x": [sw / bw, sx - bx * sw / bw - scx], "z": [-kz_b, (by + bh / 2) * kz_b]},
        # FRONT: looking down the muzzle, image right is -Z; rows shared with SIDE
        "front": {"z": [-1.0, fcx], "y": [-1.0, scy]},
    }

    def poly_to_item(view: str, shapes):
        m = maps[view]
        axes = [k for k in m]  # first axis from u, second from v
        res = []
        for s in shapes:
            def conv(pts):
                return [[m[axes[0]][0] * u + m[axes[0]][1], m[axes[1]][0] * v + m[axes[1]][1]] for u, v in pts]
            res.append({"outer": conv(s["outer"]), "holes": [conv(h) for h in s["holes"]]})
        return res

    polys = {
        name: poly_to_item(name, contours(v["mask"]))
        for name, v in (("side", side), ("top", top), ("bottom", bottom), ("front", front))
    }
    x_split = None if round_from is None else -sw / 2 + round_from * sw
    # The AI sheets draw items too deep; depth_scale narrows the wide parts (see squeeze). The factors let the
    # texture mapping undo it, so TOP, BOTTOM and FRONT art is squeezed with the shape instead of cropped.
    polys["depth"], depth_f = depth_outline(polys["top"], polys["bottom"], x_split, sw, fw, depth_scale, keep_thin)
    polys["front"], front_f = front_outline(polys["front"], sh, fw, depth_scale, keep_thin)
    lathe = [] if x_split is None else lathe_parts(side["mask"], scx, scy, x_split)

    # Texture atlas: the views band of the sheet, colours bled into the background.
    y0, y1 = BAND
    tex = bleed(img[y0:y1], fg[y0:y1])
    tex = cv2.resize(tex, TEX_SIZE, interpolation=cv2.INTER_AREA)
    cv2.imwrite(os.path.join(out_dir, "atlas.png"), tex)

    data = {
        "sheet_size": [img.shape[1], img.shape[0]],
        "band": [y0, y1],
        "maps": maps,
        "polys": polys,
        "lathe": lathe,
        "squeeze": {"x": depth_f, "y": front_f},
        "boxes": {"side": side["box"], "top": top["box"], "bottom": bottom["box"], "front": front["box"]},
        "extent": {"x": [-sw / 2, sw / 2], "y": [-sh / 2, sh / 2], "z": [-fw / 2, fw / 2]},
    }
    with open(os.path.join(out_dir, "views.json"), "w") as f:
        json.dump(data, f, indent=1)
    print({k: [len(s["outer"]) for s in v] for k, v in polys.items()}, data["extent"])


if __name__ == "__main__":
    main()
