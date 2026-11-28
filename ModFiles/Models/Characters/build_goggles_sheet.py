"""Goggles modelled from AI orthographic sheets (planter and thermal goggles).

Run inside Blender AFTER build_human_headgear.py (it replaces those items'
<Sex>_<id>_Head pieces), then build_human_rig.py and export_human_rigged.py:
    exec(open(r"<this file>").read(), {"__name__": "goggles_sheet"})
Optional namespace key: ONLY = {"plantergoggles"}.

Sources:
* SIDE: the game sprite (it is what the game draws, so it wins over the sheet).
  Its columns are split into strap (thin, at the back) and housing (where the
  sprite is at least HOUSING_FRAC of its full height).
* FRONT: HeadgearRef/sheets/<id>.webp, the FRONT view (top-left on the sheet;
  FRONT_BOX bounds it). Strap stubs are dropped (columns shorter than
  HOUSING_FRAC of the view's height) and the outline is made symmetric.
  The sheets are AI-made: views disagree in details, so only FRONT is used.

Geometry (display px, x forward, y left, z up; see build_human_headgear.Head):
* Housing = SIDE outline extruded across  ∩  FRONT outline extruded lengthways
  ∩  a band wrapping the face (the head's horizontal outline at eye level plus
  GAP, out to the sprite's front edge), so it hugs the face like real goggles.
  FRONT is scaled to the housing's sprite height; its width follows the sheet.
  Faces pointing forward take the FRONT art, all others the sprite at (x, z).
* Strap = a thin band all the way round the head, following the sprite strap's
  height column by column (the sprite's strap colours).
* Depth/width floors: min_depth stretches the housing forward (from its back
  edge) when the sprite barely clears the face (thermal); MIN_WIDTH keeps it
  about as wide as the head (FRONT art stretched with it).
Texture: Textures/HeadgearSheet_<id>.png, an atlas of the sprite (upscaled,
background bled) and the FRONT crop. build_style "headgear_sheet".
"""
import math
import os

import bmesh
import bpy
import mathutils
import numpy as np
from mathutils.bvhtree import BVHTree

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Characters"
SHEETS = os.path.join(HERE, "HeadgearRef", "sheets")
hg = {"RUN_BUILD": False, "__name__": "human_headgear"}
exec(open(os.path.join(HERE, "build_human_headgear.py"), encoding="utf-8").read(), hg)
base = hg["base"]

SHEET_ITEMS = {
    # id: FRONT view box on the sheet (x0, y0, x1, y1), outward thickness of the
    # band's flat front (0 = follows the face curve, 1 = flat plane)
    "plantergoggles": dict(front_box=(80, 20, 735, 300), flat=0.15, min_depth=0.0),
    # the sprite's housing barely clears the face: stretched forward to min_depth
    "thermalgoggles": dict(front_box=(20, 110, 445, 400), flat=0.55, min_depth=6.0),
}
if globals().get("ONLY"):
    SHEET_ITEMS = {k: v for k, v in SHEET_ITEMS.items() if k in globals()["ONLY"]}
HOUSING_FRAC = 0.55        # sprite columns at least this share of the full height are housing
FRONT_STRAP_FRAC = 0.38    # FRONT columns lower than this share of its height are strap stubs
GAP = 1.6                  # display px between skull and housing
MIN_WIDTH = 0.92           # housing half-width >= this x the head's half-width
STRAP_GAP = 0.8            # ... and strap
STRAP_THICK = 0.9
SPRITE_UP = 6              # sprite upscale in the atlas
BG_TOL = 18
FRONT_FACING = 0.55        # normal.x above this -> FRONT art


# ------------------------------------------------------------------ images
def load_rgba(path):
    img = bpy.data.images.load(path, check_existing=False)
    w, h = img.size
    px = np.empty(w * h * img.channels, np.float32)
    img.pixels.foreach_get(px)
    a = px.reshape(h, w, img.channels)[::-1].copy()
    bpy.data.images.remove(img)
    if a.shape[2] == 3:
        a = np.concatenate([a, np.ones(a.shape[:2] + (1,), np.float32)], 2)
    return a


def bleed(rgba, known, iters=400):
    """Unknown pixels take the colour of the nearest known one (grow ring by ring)."""
    out = rgba.copy()
    k = known.copy()
    for _ in range(iters):
        if k.all():
            break
        p = np.pad(k, 1)
        q = np.pad(out, ((1, 1), (1, 1), (0, 0)))
        acc = np.zeros_like(out)
        n = np.zeros(k.shape, np.float32)
        for dy, dx in ((-1, 0), (1, 0), (0, -1), (0, 1)):
            m = p[1 + dy:1 + dy + k.shape[0], 1 + dx:1 + dx + k.shape[1]] & ~k
            acc[m] += q[1 + dy:1 + dy + k.shape[0], 1 + dx:1 + dx + k.shape[1]][m]
            n[m] += 1
        grow = n > 0
        out[grow] = acc[grow] / n[grow][:, None]
        k = k | grow
    out[..., 3] = 1.0
    return out


def runs_per_column(mask):
    """(col, top_row, bottom_row_exclusive) for every column with pixels."""
    out = []
    for c in range(mask.shape[1]):
        r = np.nonzero(mask[:, c])[0]
        if r.size:
            out.append((c, int(r[0]), int(r[-1]) + 1))
    return out


def smooth(vals, n=1):
    v = list(vals)
    for _ in range(n):
        v = [v[0]] + [(v[i - 1] + 2 * v[i] + v[i + 1]) / 4 for i in range(1, len(v) - 1)] + [v[-1]]
    return v


def front_view(ident, box):
    sheet = load_rgba(os.path.join(SHEETS, f"{ident}.webp"))
    bg = np.median(sheet[:20, :20, :3].reshape(-1, 3), 0)
    x0, y0, x1, y1 = box
    sub = sheet[y0:y1, x0:x1]
    fg = np.abs(sub[..., :3] - bg).max(2) > BG_TOL / 255.0
    fg = hg["erode"](hg["dilate"](fg, 2), 2)
    heights = fg.sum(0)
    keep = heights >= FRONT_STRAP_FRAC * heights.max()
    cols = np.nonzero(keep)[0]
    c0, c1 = int(cols[0]), int(cols[-1]) + 1
    fg[:, :c0] = False
    fg[:, c1:] = False
    rows = np.nonzero(fg.any(1))[0]
    r0, r1 = int(rows[0]), int(rows[-1]) + 1
    crop = sub[r0:r1, c0:c1].copy()
    m = fg[r0:r1, c0:c1]
    m = m | m[:, ::-1]                               # symmetric outline
    known = hg["erode"](m, 3) & (np.abs(crop[..., :3] - bg).max(2) > BG_TOL / 255.0)
    return bleed(crop, known), m


# ------------------------------------------------------------------ geometry helpers
def prism(name, loop, depth, mapper):
    """Filled 2D polygon (a, b) extruded c in [-depth, depth]; vertices mapped by
    mapper(a, b, c) -> (x, y, z)."""
    cu = bpy.data.curves.new(name, "CURVE")
    cu.dimensions = "2D"
    cu.fill_mode = "BOTH"
    cu.extrude = depth
    sp = cu.splines.new("POLY")
    sp.points.add(len(loop) - 1)
    for p, (a, b) in zip(sp.points, loop):
        p.co = (a, b, 0.0, 1.0)
    sp.use_cyclic_u = True
    ob = bpy.data.objects.new(name, cu)
    bpy.context.scene.collection.objects.link(ob)
    me = bpy.data.meshes.new_from_object(ob.evaluated_get(bpy.context.evaluated_depsgraph_get()))
    bpy.data.objects.remove(ob, do_unlink=True)
    bpy.data.curves.remove(cu)
    for v in me.vertices:
        v.co = mapper(*v.co)
    bm = bmesh.new()
    bm.from_mesh(me)
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-4)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(me)
    bm.free()
    ob = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(ob)
    return ob


def intersect(target, cutter):
    mod = target.modifiers.new("hull", "BOOLEAN")
    mod.operation = "INTERSECT"
    mod.solver = "EXACT"
    mod.object = cutter
    dg = bpy.context.evaluated_depsgraph_get()
    me = bpy.data.meshes.new_from_object(target.evaluated_get(dg))
    target.modifiers.remove(mod)
    old = target.data
    target.data = me
    bpy.data.meshes.remove(old)
    me_c = cutter.data
    bpy.data.objects.remove(cutter, do_unlink=True)
    bpy.data.meshes.remove(me_c)


def head_radius(head, xc, ang, zs):
    """Largest distance from (xc, 0) to the skull along angle ang over heights zs."""
    best = None
    dx, dy = math.cos(ang), math.sin(ang)
    for z in zs:
        h = head.cast((xc + 90 * dx, 90 * dy, z), (-dx, -dy, 0))
        if h is not None:
            r = math.hypot(h[0] - xc, h[1])
            best = r if best is None else max(best, r)
    return best


def head_centre_x(head, z):
    f = head.cast((90.0, 0.0, z), (-1, 0, 0))
    b = head.cast((-90.0, 0.0, z), (1, 0, 0))
    return (f[0] + b[0]) * 0.5


# ------------------------------------------------------------------ build
def build_item(sex, it, cfg, head_sub):
    head = hg["Head"](sex)
    crop = hg["rgba_of"](it["texture"])
    rx, ry, rw, rh = (int(round(v)) for v in it["rect"])
    crop = crop[ry:ry + rh, rx:rx + rw].copy()
    org = (it["origin"][0] * rw, it["origin"][1] * rh)
    sk = it["k"] * hg["HEAD_TEXEL"]
    disp = lambda col, row: ((col - org[0]) * sk, (org[1] - row) * sk)
    texel = lambda x, z: (min(max(org[0] + x / sk, 0.5), rw - 0.5), min(max(org[1] - z / sk, 0.5), rh - 0.5))
    opaque = crop[..., 3] > 0.5

    # ---- SIDE: strap / housing split
    runs = runs_per_column(opaque)
    hmax = max(b - a for _, a, b in runs)
    hcols = [r for r in runs if r[2] - r[1] >= HOUSING_FRAC * hmax]
    c0 = hcols[0][0]
    housing = [r for r in runs if r[0] >= c0]
    strap = [r for r in runs if r[0] < c0] or [runs[0]]
    tops = smooth([disp(0, a)[1] for _, a, _ in housing])
    bots = smooth([disp(0, b)[1] for _, _, b in housing])
    xs = [disp(c + 0.5, 0)[0] for c, _, _ in housing]
    xs[0], xs[-1] = disp(housing[0][0], 0)[0], disp(housing[-1][0] + 1, 0)[0]
    z_hi, z_lo = max(tops), min(bots)
    zc = (z_lo + z_hi) * 0.5
    xc = head_centre_x(head, zc)
    zs = [z_lo + (z_hi - z_lo) * t for t in (0.15, 0.4, 0.65, 0.9)]
    r0 = head_radius(head, xc, 0.0, zs)
    # Stretch the housing forward (from its back edge) if it would not clear the face.
    x_back, x_spr_front = xs[0], xs[-1]
    need = xc + r0 + GAP + cfg["min_depth"]
    stretch = max(1.0, (need - x_back) / (x_spr_front - x_back))
    unstretch = lambda x: x_back + (x - x_back) / stretch
    xs = [x_back + (x - x_back) * stretch for x in xs]
    side_loop = list(zip(xs, tops)) + list(zip(xs[::-1], bots[::-1]))
    x_front = xs[-1]

    # ---- FRONT: scaled to the housing height
    front, fmask = front_view(it["id"], cfg["front_box"])
    fh, fw = fmask.shape
    fs = (z_hi - z_lo) / fh                          # display px per sheet px
    # At least about as wide as the face (the sheet asked for face width; the
    # FRONT art is stretched with it).
    r_side = head_radius(head, xc, math.pi / 2, zs) or 0.0
    fsy = max(fs, (r_side * MIN_WIDTH) * 2 / fw)
    half_w = fw * fsy * 0.5
    fruns = runs_per_column(fmask)
    step = max(1, len(fruns) // 48)
    fr = fruns[::step] + ([fruns[-1]] if fruns[-1] is not fruns[::step][-1] else [])
    fys = [(c + 0.5) * fsy - half_w for c, _, _ in fr]
    fys[0], fys[-1] = -half_w, half_w
    ftop = smooth([z_hi - a * fs for _, a, _ in fr])
    fbot = smooth([z_hi - b * fs for _, _, b in fr])
    front_loop = list(zip(fys, ftop)) + list(zip(fys[::-1], fbot[::-1]))

    # ---- band wrapping the face at housing height
    depth = max(x_front - (xc + r0 + GAP), 2.0)
    inner, outer = [], []
    for k in range(-40, 41):
        ang = math.radians(100.0 * k / 40)
        r = head_radius(head, xc, ang, zs)
        if r is None:
            continue
        ri = r + GAP
        p_in = (xc + ri * math.cos(ang), ri * math.sin(ang))
        ro = ri + depth
        p_out = (xc + ro * math.cos(ang), ro * math.sin(ang))
        flat_x = x_front                              # flat front plane
        if p_out[0] > xc and cfg["flat"] > 0:
            p_out = (p_out[0] + (max(flat_x, p_out[0]) - p_out[0]) * cfg["flat"]
                     if abs(p_out[1]) < half_w else p_out[0], p_out[1])
        inner.append(p_in)
        outer.append(p_out)
    band_loop = outer + inner[::-1]

    big = 200.0
    hull = prism("GG_side", side_loop, big, lambda a, b, c: (a, c, b))
    intersect(hull, prism("GG_front", front_loop, big, lambda a, b, c: (c, a, b)))
    intersect(hull, prism("GG_band", band_loop, big, lambda a, b, c: (a, b, c)))

    # ---- atlas: sprite (upscaled, bled) | FRONT crop
    S = SPRITE_UP
    spr = bleed(crop, opaque)
    spr = np.repeat(np.repeat(spr, S, 0), S, 1)
    ah, aw = max(spr.shape[0], front.shape[0]), spr.shape[1] + front.shape[1]
    atlas = np.zeros((ah, aw, 4), np.float32)
    atlas[..., 3] = 1.0
    atlas[:spr.shape[0], :spr.shape[1]] = spr
    atlas[:front.shape[0], spr.shape[1]:] = front
    ox = spr.shape[1]

    def side_tx(x, z):
        tx, ty = texel(unstretch(x), z)
        return tx * S, ty * S

    def front_tx(y, z):
        u = (y + half_w) / fsy
        v = (z_hi - z) / fs
        return ox + min(max(u, 0.5), fw - 0.5), min(max(v, 0.5), fh - 0.5)

    part = hg["Part"]()
    me = hull.data
    for poly in me.polygons:
        vs = [tuple(me.vertices[i].co) for i in poly.vertices]
        n = poly.normal
        if n.x > FRONT_FACING:
            tx = [front_tx(v[1], v[2]) for v in vs]
        else:
            tx = [side_tx(v[0], v[2]) for v in vs]
        part.add(vs, [tuple(range(len(vs)))], tx)
    faces_housing = len(me.polygons)
    bpy.data.objects.remove(hull, do_unlink=True)
    bpy.data.meshes.remove(me)

    # ---- strap: band round the head following the sprite strap
    # The strap widens into the housing in some sprites (a wedge): cap its
    # height at the far end's, centred on each column's run.
    h_ref = float(np.median([b - a for _, a, b in strap[:max(1, len(strap) // 2)]])) * 1.3
    s_cols = {}
    for c, a, b in strap:
        if b - a > h_ref:
            m = (a + b) * 0.5
            a, b = int(round(m - h_ref / 2)), int(round(m + h_ref / 2))
        s_cols[c] = (a, b)
    s_min, s_max = min(s_cols), max(s_cols)

    def strap_rows(x):
        c = int(math.floor(org[0] + x / sk))
        c = min(max(c, s_min), s_max)
        while c not in s_cols:
            c -= 1
        return s_cols[c], c

    N = 48
    ring_in, ring_out, tex = [], [], []
    for k in range(N):
        ang = 2 * math.pi * k / N
        # strap height where this point is (iterate once: rows depend on x)
        x_guess = xc + 0.5 * math.cos(ang) * r0 * 2
        (a, b), c = strap_rows(x_guess)
        zt, zb = disp(0, a)[1], disp(0, b)[1]
        r = head_radius(head, xc, ang, [zb + (zt - zb) * t for t in (0.2, 0.5, 0.8)]) or r0
        x = xc + (r + STRAP_GAP) * math.cos(ang)
        (a, b), c = strap_rows(x)
        zt, zb = disp(0, a)[1], disp(0, b)[1]
        for rr, ring in ((r + STRAP_GAP, ring_in), (r + STRAP_GAP + STRAP_THICK, ring_out)):
            px, py = xc + rr * math.cos(ang), rr * math.sin(ang)
            ring.append(((px, py, zt), (px, py, zb)))
        tx_top = ((c + 0.5) * S, (a + 0.5) * S)
        tx_bot = ((c + 0.5) * S, (b - 0.5) * S)
        tex.append((tx_top, tx_bot))
    sp = hg["Part"]()
    verts, texels = [], []
    for k in range(N):
        for ring in (ring_out, ring_in):
            verts += [ring[k][0], ring[k][1]]
            texels += [tex[k][0], tex[k][1]]
    faces = []
    for k in range(N):
        a, b = 4 * k, 4 * ((k + 1) % N)
        # vertex order per k: out_top, out_bot, in_top, in_bot
        faces += [(a, a + 1, b + 1, b),            # outside
                  (a + 2, b + 2, b + 3, a + 3),    # inside
                  (a, b, b + 2, a + 2),            # top
                  (a + 1, a + 3, b + 3, b + 1)]    # bottom
    sp.add(verts, faces, texels)
    part.merge(sp)

    # ---- object
    name = f"HeadgearSheet_{it['id']}.png"
    img = bpy.data.images.get(name)
    if img is not None:
        bpy.data.images.remove(img)
    img = bpy.data.images.new(name, aw, ah, alpha=True)
    img.pixels.foreach_set(atlas[::-1].ravel())
    path = os.path.join(hg["TEX_DIR"], name)
    img.filepath_raw = path
    img.file_format = "PNG"
    img.save()
    img.filepath = path
    img.reload()
    mat = hg["shell_material"](it, img)
    col, kind = hg["target_collection"](sex, it["id"])
    for o in list(col.objects):                      # drop the parametric piece(s)
        if o.get("item") == it["id"]:
            bpy.data.objects.remove(o, do_unlink=True)
    ob = hg["to_object"](f"{sex}_{it['id']}_Head", part, head, [mat], col, aw, ah)
    hg["tag"](ob, it, "headgear_sheet")
    ob["sprite_rect"] = [0.0, 0.0, float(aw), float(ah)]
    ob["details"] = "housing,strap"
    return dict(name=ob.name, faces=len(ob.data.polygons), housing_faces=faces_housing,
                size_px=[round(x_front - xs[0], 1), round(2 * half_w, 1), round(z_hi - z_lo, 1)],
                depth=round(depth, 1), stretch=round(stretch, 2))


def build_all():
    items = {it["id"]: it for it in hg["collect_headgear"]() if it["id"] in SHEET_ITEMS}
    out = {}
    for sex in ("Male", "Female"):
        for ident, cfg in SHEET_ITEMS.items():
            out.setdefault(ident, {})[sex] = build_item(sex, items[ident], cfg, None)
    return out


if globals().get("RUN_BUILD", True):
    GOGGLES_SHEET_RESULT = build_all()
