"""Builds the 3D crate GLBs from the orthographic reference sheets in docs/crates.

Each sheet has four views in a row: FRONT, SIDE (short end), TOP, BOTTOM. The shape is lofted from the
front and side silhouettes row by row (lid lip, taper, feet), and each face takes the view it points at as a
planar projection. A U-shaped carry handle is added on both short ends, where the side view draws it.

Item space (as ItemMesh): +X along the sprite's right, +Y up, +Z out of the front face. Height is 1 unit;
the game refits X and Y to the sprite footprint (ItemModels.Fit), so only the proportions matter.

    python ModFiles/Models/Items/crates/build_crates.py
"""
from __future__ import annotations

import io
import json
import os
import struct
import sys

import numpy as np
from PIL import Image, ImageDraw

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", "..", ".."))
SHEETS = os.path.join(ROOT, "docs", "crates")
OUT = os.path.join(ROOT, "ModFiles", "Models", "Items")

# identifier -> (sheet file, identifier whose silhouette gives the shape)
CRATES = {
    "metalcrate": ("Metal Crate Orthographic Reference Sheet.png", None),
    "securemetalcrate": ("Secure Metal Crate Reference Sheet.png", "metalcrate"),
    "explosivecrate": ("Explosive Crate Orthographic Reference Sheet.png", None),
    "chemicalcrate": ("Chemical Crate Orthographic Reference Sheet.png", None),
    "mediccrate": ("Medical Crate Orthographic Asset Sheet.png", None),
    "sealedsupplycrate": ("Sealed Rusty Supply Crate Reference Sheet.png", "metalcrate"),
    "magneticsuspensioncrate": ("Magnetic Suspension Crate Reference Sheet.png", None),
    # Smoke wisps spill past the sides of the damaged sheet, so it takes the clean crate's shape.
    "chemicalcratedamaged": ("Damaged Chemical Crate Reference Sheet.png", "chemicalcrate"),
    "clowncrate": ("Clown Crate Technical Concept Sheet.png", None),
}

# Carry handle on each short end, in units of the crate height (from the top) and depth.
HANDLE_POST_TOP = 0.29      # where the posts leave the end face
HANDLE_BAR = 0.47           # centre of the grip bar
HANDLE_HALF = 0.19          # half the bar length, as a fraction of the crate depth
HANDLE_OUT = 0.055          # how far the bar stands off the end face
HANDLE_THICK = 0.026        # bar and post thickness
TEXTURE_SIZE = (2048, 512)


class View:
    """One orthographic view: its tight box in the sheet and a per-row silhouette."""

    def __init__(self, mask: np.ndarray, x0: int, y0: int, x1: int, y1: int):
        self.x0, self.y0, self.x1, self.y1 = x0, y0, x1, y1
        self.w, self.h = x1 - x0, y1 - y0
        self.cx = (x0 + x1) / 2
        sub = mask[y0:y1, x0:x1]
        self.left = np.full(self.h, np.nan)
        self.right = np.full(self.h, np.nan)
        for r in range(self.h):
            cols = np.flatnonzero(sub[r])
            if cols.size >= 3:
                self.left[r], self.right[r] = x0 + cols[0], x0 + cols[-1] + 1
        # Trim to the body: chains, locks and straps poke above or below it in a narrow strip.
        width = np.nan_to_num(self.right - self.left)
        body = np.flatnonzero(width >= 0.6 * width.max())
        a, b = body[0], body[-1] + 1
        self.left, self.right = self.left[a:b], self.right[a:b]
        self.y0, self.y1 = y0 + a, y0 + b
        self.h = self.y1 - self.y0


def background(rgb: np.ndarray) -> np.ndarray:
    """Near-white pixels connected to the sheet border (white inside a crate, like the medical cross, stays)."""
    white = (rgb.min(2) > 232) & ((rgb.max(2) - rgb.min(2)) < 14)
    img = Image.fromarray(np.where(white, 255, 0).astype(np.uint8)).copy()
    ImageDraw.floodfill(img, (0, 0), 128)
    return np.asarray(img) == 128


def find_views(rgb: np.ndarray) -> tuple[list[View], int, int]:
    bg = background(rgb)
    fg = ~bg
    h = rgb.shape[0]
    rows = fg.sum(1)
    bands, start = [], None
    for y in range(h + 1):
        on = y < h and rows[y] > 3
        if on and start is None:
            start = y
        elif not on and start is not None:
            bands.append((start, y))
            start = None
    # The views are the tallest band (the title, rule and labels are thin).
    y0, y1 = max(bands, key=lambda b: b[1] - b[0])
    cols = fg[y0:y1].sum(0) > 0
    runs, start = [], None
    for x in range(len(cols) + 1):
        on = x < len(cols) and cols[x]
        if on and start is None:
            start = x
        elif not on and start is not None:
            runs.append([start, x])
            start = None
    merged = []
    for run in runs:
        if merged and run[0] - merged[-1][1] < 12:
            merged[-1][1] = run[1]
        else:
            merged.append(run)
    merged = [r for r in merged if r[1] - r[0] > 40]
    if len(merged) != 4:
        raise RuntimeError(f"expected 4 views, found {len(merged)}: {merged}")
    views = []
    for x0, x1 in merged:
        sub = fg[y0:y1, x0:x1]
        r = np.flatnonzero(sub.any(1))
        views.append(View(fg, x0, y0 + r[0], x1, y0 + r[-1] + 1))
    return views, y0, y1


def bleed(rgb: np.ndarray, bg: np.ndarray, passes: int = 48) -> np.ndarray:
    """Spreads the nearest crate colour into the background so edge texels never sample white."""
    out = rgb.astype(np.float32).copy()
    known = ~bg
    for _ in range(passes):
        acc = np.zeros_like(out)
        cnt = np.zeros(known.shape, np.float32)
        for dy, dx in ((-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (1, 1), (-1, 1), (1, -1)):
            k = np.roll(known, (dy, dx), (0, 1))
            acc += np.roll(out, (dy, dx), (0, 1)) * k[..., None]
            cnt += k
        grow = ~known & (cnt > 0)
        if not grow.any():
            break
        out[grow] = acc[grow] / cnt[grow][:, None]
        known = known | grow
    return out.clip(0, 255).astype(np.uint8)


def simplify(points: np.ndarray, tol: float) -> list[int]:
    """Douglas-Peucker on rows of (y, values...), keeping steps sharp."""
    keep = {0, len(points) - 1}
    stack = [(0, len(points) - 1)]
    while stack:
        a, b = stack.pop()
        if b - a < 2:
            continue
        dy = points[b, 0] - points[a, 0]
        t = (points[a + 1:b, 0] - points[a, 0]) / (dy if abs(dy) > 1e-9 else 1e-9)
        line = points[a] + t[:, None] * (points[b] - points[a])
        err = np.abs(points[a + 1:b, 1:] - line[:, 1:]).max(1)
        i = int(np.argmax(err))
        if err[i] > tol:
            m = a + 1 + i
            keep.add(m)
            stack += [(a, m), (m, b)]
    return sorted(keep)


def profile(front: View, side: View, rows: int = 400) -> np.ndarray:
    """Rings from the top down: (y, xL, xR, zBack, zFront), height normalised to 1 (top at +0.5)."""
    s_f, s_s = 1.0 / front.h, 1.0 / side.h
    out = []
    for i in range(rows):
        t = i / (rows - 1)
        rf = min(int(t * (front.h - 1)), front.h - 1)
        rs = min(int(t * (side.h - 1)), side.h - 1)
        xl, xr = front.left[rf], front.right[rf]
        # Looking at the +X end, the view's right is -Z.
        zl, zr = side.left[rs], side.right[rs]
        if np.isnan(xl) or np.isnan(zl):
            continue
        out.append((0.5 - t, (xl - front.cx) * s_f, (xr - front.cx) * s_f,
                    -(zr - side.cx) * s_s, -(zl - side.cx) * s_s))
    p = np.array(out)
    # Median filter the extents so single stray pixels don't make ridges.
    for c in range(1, 5):
        col = p[:, c].copy()
        for i in range(len(col)):
            p[i, c] = np.median(col[max(0, i - 3):i + 4])
    # Centre the body on X and Z, and make it symmetric (handles on both ends match).
    hw = (p[:, 2] - p[:, 1]) / 2
    hd = (p[:, 4] - p[:, 3]) / 2
    p[:, 1], p[:, 2], p[:, 3], p[:, 4] = -hw, hw, -hd, hd
    return p[simplify(p, 0.004)]


class Mesh:
    def __init__(self):
        self.pos: list[tuple] = []
        self.nor: list[tuple] = []
        self.uv: list[tuple] = []
        self.idx: list[int] = []

    def quad(self, corners, project):
        a, b, c, d = (np.array(v, float) for v in corners)
        n = np.cross(b - a, d - a) + np.cross(d - c, b - c)
        length = np.linalg.norm(n)
        if length < 1e-10:
            return
        n /= length
        base = len(self.pos)
        for v in (a, b, c, d):
            self.pos.append(tuple(v))
            self.nor.append(tuple(n))
            self.uv.append(project(v, n))
        self.idx += [base, base + 1, base + 2, base, base + 2, base + 3]

    def box(self, lo, hi, project):
        (x0, y0, z0), (x1, y1, z1) = lo, hi
        q = self.quad
        q([(x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1)], project)  # +Z
        q([(x1, y0, z0), (x0, y0, z0), (x0, y1, z0), (x1, y1, z0)], project)  # -Z
        q([(x1, y0, z1), (x1, y0, z0), (x1, y1, z0), (x1, y1, z1)], project)  # +X
        q([(x0, y0, z0), (x0, y0, z1), (x0, y1, z1), (x0, y1, z0)], project)  # -X
        q([(x0, y1, z1), (x1, y1, z1), (x1, y1, z0), (x0, y1, z0)], project)  # +Y
        q([(x0, y0, z0), (x1, y0, z0), (x1, y0, z1), (x0, y0, z1)], project)  # -Y


def build(ident: str, sheet: str, shape_sheet: str | None) -> dict:
    rgb = np.asarray(Image.open(os.path.join(SHEETS, sheet)).convert("RGB"))
    views, band0, band1 = find_views(rgb)
    front, side, top, bottom = views
    if shape_sheet:
        shape_rgb = np.asarray(Image.open(os.path.join(SHEETS, shape_sheet)).convert("RGB"))
        sviews, _, _ = find_views(shape_rgb)
        rings = profile(sviews[0], sviews[1])
    else:
        rings = profile(front, side)

    # Texture: the views band, background bled out, stretched to the texture size.
    pad = 8
    ty0, ty1 = max(band0 - pad, 0), min(band1 + pad, rgb.shape[0])
    crop = rgb[ty0:ty1]
    tex = Image.fromarray(bleed(crop, background(rgb)[ty0:ty1])).resize(TEXTURE_SIZE, Image.LANCZOS)
    tw, th = rgb.shape[1], ty1 - ty0

    half_w = max(abs(rings[:, 1]).max(), abs(rings[:, 2]).max())
    half_d = max(abs(rings[:, 3]).max(), abs(rings[:, 4]).max())

    def uv(px, py):
        return (px / tw, (py - ty0) / th)

    def project(v, n):
        x, y, z = v
        ax = np.argmax(np.abs(n))
        t = 0.5 - y  # 0 at the top, 1 at the bottom
        if ax == 2:  # front and back: the FRONT view (the back is its mirror image)
            return uv(front.cx + x / half_w * front.w / 2, front.y0 + t * front.h)
        if ax == 0:  # short ends: the SIDE view, its right being -Z on the +X end
            zz = -z if n[0] >= 0 else z
            return uv(side.cx + zz / half_d * side.w / 2, side.y0 + t * side.h)
        view = top if n[1] > 0 else bottom  # TOP has the front edge at the bottom of the image
        return uv(view.cx + x / half_w * view.w / 2, (view.y0 + view.y1) / 2 + z / half_d * view.h / 2)

    mesh = Mesh()
    # Walls between consecutive rings.
    for (ya, xla, xra, zba, zfa), (yb, xlb, xrb, zbb, zfb) in zip(rings[:-1], rings[1:]):
        mesh.quad([(xlb, yb, zfb), (xrb, yb, zfb), (xra, ya, zfa), (xla, ya, zfa)], project)  # front
        mesh.quad([(xrb, yb, zbb), (xlb, yb, zbb), (xla, ya, zba), (xra, ya, zba)], project)  # back
        mesh.quad([(xrb, yb, zfb), (xrb, yb, zbb), (xra, ya, zba), (xra, ya, zfa)], project)  # +X end
        mesh.quad([(xlb, yb, zbb), (xlb, yb, zfb), (xla, ya, zfa), (xla, ya, zba)], project)  # -X end
    y, xl, xr, zb, zf = rings[0]
    mesh.quad([(xl, y, zf), (xr, y, zf), (xr, y, zb), (xl, y, zb)], project)  # lid top
    y, xl, xr, zb, zf = rings[-1]
    mesh.quad([(xl, y, zb), (xr, y, zb), (xr, y, zf), (xl, y, zf)], project)  # underside

    # Carry handles: two posts and a bar on each end, against the end face at that height.
    def end_x(height):
        return float(np.interp(-height, -rings[:, 0], rings[:, 2]))

    body_d = float(np.interp(-(0.5 - HANDLE_BAR), -rings[:, 0], rings[:, 4] - rings[:, 3]))
    hl, th_ = HANDLE_HALF * body_d, HANDLE_THICK
    y_post, y_bar = 0.5 - HANDLE_POST_TOP, 0.5 - HANDLE_BAR
    grip = None
    for sign in (1, -1):
        face = end_x(y_bar) - 0.004
        out = face + HANDLE_OUT
        def box(x0, x1, *rest):
            lo, hi = min(x0, x1), max(x0, x1)
            mesh.box((lo, rest[0], rest[1]), (hi, rest[2], rest[3]), project)
        for zc in (-hl, hl):
            # Mounting plate stub out of the wall, then the post down to the bar.
            box(sign * face, sign * (out + th_ / 2), y_post - th_ / 2, zc - th_ / 2, y_post + th_ / 2, zc + th_ / 2)
            box(sign * (out - th_ / 2), sign * (out + th_ / 2), y_bar - th_ / 2, zc - th_ / 2, y_post, zc + th_ / 2)
        box(sign * (out - th_ / 2), sign * (out + th_ / 2), y_bar - th_ / 2, -hl - th_ / 2, y_bar + th_ / 2, hl + th_ / 2)
        if sign > 0:
            grip = (out, y_bar)

    pos = np.array(mesh.pos, np.float32)
    lo, hi = pos.min(0), pos.max(0)
    span = hi - lo
    info = {
        "triangles": len(mesh.idx) // 3,
        "size_w_h_d": [round(float(v), 3) for v in span],
        # Where the right hand grips, as a fraction of the bounds (the game refits to the sprite).
        "grip_fraction_x": round(float((grip[0] - lo[0]) / span[0]), 4),
        "grip_fraction_y": round(float((grip[1] - lo[1]) / span[1]), 4),
    }
    os.makedirs(os.path.join(OUT, ident), exist_ok=True)
    write_glb(os.path.join(OUT, ident, ident + ".glb"), ident, mesh, tex)
    return info


def write_glb(path: str, name: str, mesh: Mesh, tex: Image.Image):
    pos = np.array(mesh.pos, np.float32)
    nor = np.array(mesh.nor, np.float32)
    uv = np.array(mesh.uv, np.float32)
    idx = np.array(mesh.idx, np.uint32)
    png = io.BytesIO()
    tex.save(png, "PNG", optimize=True)
    blobs = [pos.tobytes(), nor.tobytes(), uv.tobytes(), idx.tobytes(), png.getvalue()]
    views, offset, binary = [], 0, b""
    for i, blob in enumerate(blobs):
        view = {"buffer": 0, "byteOffset": offset, "byteLength": len(blob)}
        if i < 3:
            view["target"] = 34962
        elif i == 3:
            view["target"] = 34963
        views.append(view)
        blob += b"\0" * (-len(blob) % 4)
        binary += blob
        offset += len(blob)
    n = len(pos)
    gltf = {
        "asset": {"version": "2.0", "generator": "build_crates.py"},
        "scene": 0,
        "scenes": [{"nodes": [0]}],
        "nodes": [{"name": name, "mesh": 0}],
        "meshes": [{"name": name, "primitives": [{
            "attributes": {"POSITION": 0, "NORMAL": 1, "TEXCOORD_0": 2}, "indices": 3, "material": 0}]}],
        "materials": [{"name": name, "pbrMetallicRoughness": {
            "baseColorTexture": {"index": 0}, "metallicFactor": 0.0, "roughnessFactor": 0.8}}],
        "textures": [{"source": 0, "sampler": 0}],
        "samplers": [{"magFilter": 9729, "minFilter": 9987, "wrapS": 33071, "wrapT": 33071}],
        "images": [{"bufferView": 4, "mimeType": "image/png"}],
        "accessors": [
            {"bufferView": 0, "componentType": 5126, "count": n, "type": "VEC3",
             "min": pos.min(0).tolist(), "max": pos.max(0).tolist()},
            {"bufferView": 1, "componentType": 5126, "count": n, "type": "VEC3"},
            {"bufferView": 2, "componentType": 5126, "count": n, "type": "VEC2"},
            {"bufferView": 3, "componentType": 5125, "count": len(idx), "type": "SCALAR"},
        ],
        "bufferViews": views,
        "buffers": [{"byteLength": len(binary)}],
    }
    text = json.dumps(gltf, separators=(",", ":")).encode()
    text += b" " * (-len(text) % 4)
    with open(path, "wb") as f:
        f.write(struct.pack("<III", 0x46546C67, 2, 12 + 8 + len(text) + 8 + len(binary)))
        f.write(struct.pack("<II", len(text), 0x4E4F534A) + text)
        f.write(struct.pack("<II", len(binary), 0x004E4942) + binary)


def main():
    only = set(sys.argv[1:])
    report = {}
    for ident, (sheet, shape_from) in CRATES.items():
        if only and ident not in only:
            continue
        shape_sheet = CRATES[shape_from][0] if shape_from else None
        report[ident] = build(ident, sheet, shape_sheet)
        print(ident, report[ident])
    with open(os.path.join(os.path.dirname(__file__), "crates_report.json"), "w") as f:
        json.dump(report, f, indent=2)


if __name__ == "__main__":
    main()
