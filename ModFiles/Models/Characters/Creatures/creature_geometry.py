"""Phase 2/3a of the creature pipeline: silhouettes and depth fields for every rigged limb.

    python creature_geometry.py Crawler

Reads <species>_manifest.json and anatomy_profile.json, writes work/geometry.json and
references/depth_maps.png. creature_build.py (Blender) triangulates and lifts these into closed meshes.

Per limb:
  1. Alpha mask of the sprite (threshold, small islands removed, holes filled).
  2. Outer contours (OpenCV border following, the marching-squares equivalent), simplified with
     Ramer-Douglas-Peucker and resampled so no edge is longer than the grid spacing.
  3. Depth field = max(lofted ellipse, rounded thin feature):
       - the "core" is the mask opened by open_px, which strips spines and teeth;
       - along the core's principal (longitudinal) axis, every cross-section run [t0, t1] becomes an ellipse with
         vertical semi-axis (t1 - t0) / 2 and lateral semi-axis width_ratio(s) times that;
       - spines, teeth and fins outside the core get thin_k * distance-to-silhouette, so they stay as thin as
         they look from the side.
  4. Sample points: the silhouette (depth 0), two inner rings that hold the rounded rim, and a staggered grid.
"""
import json
import math
import os
import sys

import cv2
import numpy as np
from PIL import Image
from scipy import ndimage

HERE = os.path.dirname(os.path.abspath(__file__))


def load(species):
    folder = os.path.join(HERE, species)
    with open(os.path.join(folder, f"{species.lower()}_manifest.json")) as f:
        manifest = json.load(f)
    with open(os.path.join(folder, "anatomy_profile.json")) as f:
        profile = json.load(f)
    return folder, manifest, profile


def limb_settings(profile, lid):
    s = dict(profile["defaults"])
    s.update(profile["limbs"].get(str(lid), {}))
    return s


def width_at(spec, s):
    if isinstance(spec, (int, float)):
        return float(spec)
    xs = [p[0] for p in spec]
    ys = [p[1] for p in spec]
    return float(np.interp(s, xs, ys))


def clean_mask(alpha, threshold, min_island):
    mask = alpha >= threshold
    labels, n = ndimage.label(mask)
    if n:
        sizes = ndimage.sum(mask, labels, range(1, n + 1))
        keep = np.zeros(n + 1, bool)
        keep[1:] = sizes >= min_island
        mask = keep[labels]
    mask = ndimage.binary_fill_holes(mask)
    # Remove one-pixel whiskers that would make degenerate contours.
    mask = ndimage.binary_opening(mask, structure=np.ones((2, 2)))
    return mask


def disk(r):
    r = max(1, int(round(r)))
    y, x = np.ogrid[-r:r + 1, -r:r + 1]
    return x * x + y * y <= r * r


def principal_axis(mask, override=None):
    ys, xs = np.nonzero(mask)
    c = np.array([xs.mean(), ys.mean()])
    if override is not None:
        a = math.radians(override)
        return c, np.array([math.cos(a), -math.sin(a)])
    cov = np.cov(np.stack([xs - c[0], ys - c[1]]))
    w, v = np.linalg.eigh(cov)
    axis = v[:, np.argmax(w)]
    if axis[0] < -1e-6 or (abs(axis[0]) < 0.2 and axis[1] < 0):
        axis = -axis
    return c, axis


def lofted_depth(core, settings):
    """Ellipse depth over the core, cross-sections perpendicular to the principal axis."""
    h, w = core.shape
    c, axis = principal_axis(core, settings.get("axis_deg"))
    angle = math.degrees(math.atan2(axis[1], axis[0]))     # image space, +y down
    diag = int(math.ceil(math.hypot(w, h))) + 4
    # Rotate so the axis runs along +x of a square canvas centred on the core centroid.
    M = cv2.getRotationMatrix2D((float(c[0]), float(c[1])), angle, 1.0)
    M[0, 2] += diag / 2 - c[0]
    M[1, 2] += diag / 2 - c[1]
    rot = cv2.warpAffine(core.astype(np.uint8), M, (diag, diag), flags=cv2.INTER_NEAREST) > 0
    cols = np.nonzero(rot.any(axis=0))[0]
    depth_rot = np.zeros(rot.shape, np.float32)
    if cols.size == 0:
        return np.zeros(core.shape, np.float32), axis
    s0, s1 = cols.min(), cols.max()
    # Main cross-section run per column (the longest), then smooth its centre and half-height along the axis so
    # jagged spine bases and texture noise in the alpha do not show up as ridges.
    centre = np.full(diag, np.nan)
    half = np.full(diag, np.nan)
    for x in cols:
        ys = np.nonzero(rot[:, x])[0]
        breaks = np.nonzero(np.diff(ys) > 1)[0]
        starts = np.r_[ys[0], ys[breaks + 1]]
        ends = np.r_[ys[breaks], ys[-1]]
        k = np.argmax(ends - starts)
        centre[x] = (starts[k] + ends[k]) / 2.0
        half[x] = (ends[k] - starts[k] + 1) / 2.0
    sigma = float(settings.get("smooth_px", 4.0))
    valid = ~np.isnan(centre)
    weight = ndimage.gaussian_filter1d(valid.astype(float), sigma)
    centre_s = ndimage.gaussian_filter1d(np.where(valid, centre, 0.0), sigma) / np.maximum(weight, 1e-6)
    half_s = ndimage.gaussian_filter1d(np.where(valid, half, 0.0), sigma) / np.maximum(weight, 1e-6)
    yy = np.arange(diag)[:, None]
    for x in cols:
        s = (x - s0) / max(1, s1 - s0)
        ratio = width_at(settings["width_ratio"], s)
        t = (yy[:, 0] - centre_s[x]) / max(half_s[x], 0.5)
        depth_rot[:, x] = ratio * half_s[x] * np.sqrt(np.clip(1 - t * t, 0, 1))
    depth_rot *= rot
    Minv = cv2.invertAffineTransform(M)
    depth = cv2.warpAffine(depth_rot, Minv, (w, h), flags=cv2.INTER_LINEAR)
    return depth, axis


def resample(loop, spacing):
    out = []
    n = len(loop)
    for i in range(n):
        p, q = loop[i], loop[(i + 1) % n]
        out.append(p)
        d = math.dist(p, q)
        k = int(d // spacing)
        for j in range(1, k + 1):
            t = j / (k + 1)
            out.append((p[0] + (q[0] - p[0]) * t, p[1] + (q[1] - p[1]) * t))
    return out


def contours(mask, epsilon, spacing, min_points=4):
    found, _ = cv2.findContours(mask.astype(np.uint8), cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_NONE)
    loops = []
    for c in found:
        if cv2.contourArea(c) < 6:
            continue
        simple = cv2.approxPolyDP(c, epsilon, True)[:, 0, :].astype(float)
        if len(simple) < min_points:
            continue
        loops.append(resample([tuple(p) for p in simple], spacing))
    return loops


def sample(field, x, y):
    return float(ndimage.map_coordinates(field, [[y], [x]], order=1, mode="nearest")[0])


def neighbour_mask(folder, limb, other, settings):
    """The other limb's sprite mask in this limb's segment pixels (rest pose: a pure translation)."""
    img = np.array(Image.open(os.path.join(folder, other["segment_png"])).convert("RGBA"))
    m = clean_mask(img[..., 3], settings["alpha_threshold"], settings["min_island_px"])
    (cl, rl), (cn, rn) = limb["rest_centre_px"], other["rest_centre_px"]
    dx = cl - limb["origin_px"][0] - cn + other["origin_px"][0]
    dy = other["origin_px"][1] - limb["origin_px"][1] - rl + rn
    h, w = limb["rect"][3], limb["rect"][2]
    ys, xs = np.mgrid[0:h, 0:w]
    sx, sy = np.round(xs + dx).astype(int), np.round(ys + dy).astype(int)
    inside = (sx >= 0) & (sy >= 0) & (sx < m.shape[1]) & (sy < m.shape[0])
    out = np.zeros((h, w), bool)
    out[inside] = m[sy[inside], sx[inside]]
    return out


def segment_offset(limb, frame):
    """Top-left of the limb's segment in the assembled image (creature_extract.py, to_img)."""
    cx, cy = limb["rest_centre_px"]
    ox, oy = limb["origin_px"]
    return cx - ox - frame["min_x_px"], frame["max_y_px"] - (cy + oy)


def revolve_profile(folder, members, frame, profile):
    """One solid of revolution about a vertical axis for a group of limbs (a radial shell or bell).

    The members' masks are merged in the assembled rest pose. Each row of the merged silhouette gives a centre and a
    radius, smoothed down the height; every member then takes its depth from that shared solid, so the pieces tile one
    dome instead of each lofting into its own blob."""
    H, W = int(frame["height"]), int(frame["width"])
    union = np.zeros((H, W), bool)
    for limb in members:
        s = limb_settings(profile, limb["id"])
        img = np.array(Image.open(os.path.join(folder, limb["segment_png"])).convert("RGBA"))
        m = clean_mask(img[..., 3], s["alpha_threshold"], s["min_island_px"])
        m = ndimage.binary_opening(m, structure=disk(s["open_px"])) | (m if m.sum() < 400 else False)
        ox, oy = segment_offset(limb, frame)
        x0, y0 = int(round(ox)), int(round(oy))
        h, w = m.shape
        sx0, sy0 = max(0, -x0), max(0, -y0)
        sx1, sy1 = min(w, W - x0), min(h, H - y0)
        union[y0 + sy0:y0 + sy1, x0 + sx0:x0 + sx1] |= m[sy0:sy1, sx0:sx1]
    centre = np.full(H, np.nan)
    radius = np.full(H, np.nan)
    for y in np.nonzero(union.any(axis=1))[0]:
        xs = np.nonzero(union[y])[0]
        centre[y] = (xs.min() + xs.max()) / 2.0
        radius[y] = (xs.max() - xs.min() + 1) / 2.0
    sigma = 6.0
    valid = ~np.isnan(centre)
    weight = ndimage.gaussian_filter1d(valid.astype(float), sigma)
    centre_s = ndimage.gaussian_filter1d(np.where(valid, centre, 0.0), sigma) / np.maximum(weight, 1e-6)
    radius_s = ndimage.gaussian_filter1d(np.where(valid, radius, 0.0), sigma) / np.maximum(weight, 1e-6)
    return {"centre": centre_s, "radius": np.where(valid, radius_s, 0.0)}


def revolved_depth(limb, mask, frame, rev, ratio):
    h, w = mask.shape
    ox, oy = segment_offset(limb, frame)
    ys, xs = np.mgrid[0:h, 0:w]
    iy = np.clip(np.round(ys + oy).astype(int), 0, len(rev["centre"]) - 1)
    dx = xs + ox - rev["centre"][iy]
    r = rev["radius"][iy]
    return (ratio * np.sqrt(np.clip(r * r - dx * dx, 0, None))).astype(np.float32)


def build_limb(folder, limb, settings, front_neighbours=(), revolve=None):
    img = np.array(Image.open(os.path.join(folder, limb["segment_png"])).convert("RGBA"))
    mask = clean_mask(img[..., 3], settings["alpha_threshold"], settings["min_island_px"])
    if mask.sum() < 20:
        return None
    dt = ndimage.distance_transform_edt(mask).astype(np.float32)
    core = ndimage.binary_opening(mask, structure=disk(settings["open_px"]))
    if core.sum() < 0.25 * mask.sum():
        core = mask
    if revolve is not None:
        frame, rev = revolve
        _, axis = principal_axis(core, settings.get("axis_deg"))
        ratio = width_at(settings["width_ratio"], 0.5) if not isinstance(settings["width_ratio"], (int, float)) else float(settings["width_ratio"])
        loft = revolved_depth(limb, core, frame, rev, ratio) * core
    else:
        loft, axis = lofted_depth(core, settings)
    depth = np.maximum(loft, settings["thin_k"] * dt)
    depth = ndimage.gaussian_filter(depth, 1.2) * mask
    # Keep the sprite layering: where a neighbour is drawn in front in 2D, tuck this limb's volume under it.
    tuck = float(settings.get("tuck", 0.14))
    for other in front_neighbours:
        overlap = (neighbour_mask(folder, limb, other, settings) & mask).astype(np.float32)
        if overlap.any():
            depth *= 1.0 - tuck * np.clip(ndimage.gaussian_filter(overlap, 6.0) * 1.6, 0, 1)
    g = float(settings["grid_px"])

    outer = contours(mask, 0.75, g * 0.8)
    rings = []
    for r in (1.6, 4.0):
        rings += contours(dt > r, 0.9, g * 0.9)
    pts, loops = [], []
    for loop in outer:
        start = len(pts)
        pts += [(x, y, 0.0) for x, y in loop]
        loops.append(list(range(start, len(pts))))
    for loop in rings:
        pts += [(x, y, sample(depth, x, y)) for x, y in loop]
    h, w = mask.shape
    row = 0
    for y in np.arange(g / 2, h, g * 0.866):
        off = (g / 2) if row % 2 else 0.0
        row += 1
        for x in np.arange(g / 2 + off, w, g):
            xi, yi = int(x), int(y)
            if dt[yi, xi] > 4.0 + 0.55 * g:
                pts.append((float(x), float(y), sample(depth, x, y)))

    ox, oy = limb["origin_px"]
    rx, ry = limb["rect"][:2]
    return {
        "id": limb["id"],
        "bone": limb["bone"],
        # Limb-local atlas pixels, +Y up, origin at the sprite origin (body centre); then depth (half thickness).
        "points": [[round(x - ox, 3), round(oy - y, 3), round(d, 3)] for x, y, d in pts],
        # Atlas pixel of each point (for UVs), +Y down.
        # Mirrored limbs (stored flipped as drawn) read the atlas mirrored back.
        "atlas": [[round(rx + (w - x if limb.get("mirror_h") else x), 3),
                   round(ry + (h - y if limb.get("mirror_v") else y), 3)] for x, y, _ in pts],
        "loops": loops,
        "axis": [float(axis[0]), float(-axis[1])],
        "max_depth_px": float(depth.max()),
        "silhouette_px": int(mask.sum()),
        "depth_map": depth,
        "mask": mask,
    }


def main(species):
    folder, manifest, profile = load(species)
    os.makedirs(os.path.join(folder, "work"), exist_ok=True)
    out = {"species": species, "px_to_m": profile["px_to_m"], "texture_size": manifest["texture_size"], "limbs": []}
    previews = []
    # Revolve groups: limbs sharing a "revolve" name form one solid of revolution (see revolve_profile).
    groups = {}
    for limb in manifest["limbs"]:
        name = limb_settings(profile, limb["id"]).get("revolve") if limb["in_rig"] else None
        if name:
            groups.setdefault(name, []).append(limb)
    frame = manifest["assembled_frame"]
    revs = {name: revolve_profile(folder, members, frame, profile) for name, members in groups.items()}
    for limb in manifest["limbs"]:
        if not limb["in_rig"]:
            continue
        settings = limb_settings(profile, limb["id"])
        by_id = {l["id"]: l for l in manifest["limbs"]}
        neighbours = [by_id[limb["parent"]]] if limb["parent"] is not None else []
        neighbours += [l for l in manifest["limbs"] if l.get("parent") == limb["id"] and l["in_rig"]]
        if settings.get("revolve"):
            # Every member of a revolve group touches the others; tuck the ones drawn behind.
            neighbours += [l for l in groups[settings["revolve"]] if l["id"] != limb["id"]]
        front = [n for n in neighbours if n["sprite_depth"] < limb["sprite_depth"]]
        rev = (frame, revs[settings["revolve"]]) if settings.get("revolve") else None
        geo = build_limb(folder, limb, settings, front, rev)
        if geo is None:
            continue
        depth = geo.pop("depth_map")
        mask = geo.pop("mask")
        geo["z_px"] = float(settings["z_px"])
        geo["rigid"] = bool(settings["rigid"])
        geo["role"] = settings.get("role", "")
        out["limbs"].append(geo)
        vis = np.zeros(depth.shape + (3,), np.uint8)
        vis[..., 0] = np.clip(depth / max(1.0, depth.max()) * 255, 0, 255)
        vis[..., 1] = vis[..., 0]
        vis[..., 2] = np.where(mask, 90, 0)
        previews.append((limb["bone"], vis))
        print(f"{limb['bone']:>16}: {len(geo['points'])} points, {len(geo['loops'])} loops, max half-depth {geo['max_depth_px']:.1f}px")
    with open(os.path.join(folder, "work", "geometry.json"), "w") as f:
        json.dump(out, f)

    # Depth map contact sheet.
    cell = 240
    cols = 5
    rows = math.ceil(len(previews) / cols)
    sheet = Image.new("RGB", (cell * cols, cell * rows), (20, 20, 24))
    for i, (_, vis) in enumerate(previews):
        im = Image.fromarray(vis)
        im.thumbnail((cell - 8, cell - 8))
        sheet.paste(im, ((i % cols) * cell + 4, (i // cols) * cell + 4))
    sheet.save(os.path.join(folder, "references", "depth_maps.png"))


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "Crawler")
