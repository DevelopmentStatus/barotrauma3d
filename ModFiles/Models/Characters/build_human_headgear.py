"""Build every vanilla head-worn wearable sprite as a low-poly piece on the head.

Run inside Blender AFTER build_human_base.py and build_human_outfits.py:
    exec(open(r"<this file>").read(), {"__name__": "headgear"})
Optional namespace key: ONLY = {"ballistichelmet1", ...} to build a subset.

Source: every <Item> under Content/Items whose <Wearable> has a sprite on
limb="Head" (helmets, caps, hoods, masks, goggles, headsets, gene splicers).
The exosuits' head sprites are 1x1 placeholders (their helmet is drawn on the
torso sprite) and are skipped.

Placement follows the game (Limb.cs CalculateDrawParameters): the sprite's
origin sits on the head's origin, and with inheritscale its texels are drawn at
scale x head texels, or scale / 0.25 without it, times HEAD_FIT (2; checked by
overlaying every sprite on the head tile - at 1x every helmet sits inside the
skull). One head texel = 0.5 display px.

Pieces:
* Shell: like the hair shells - every sampled sprite row is a ring wrapping the
  head (plus a gap) and anything sticking out past it; rows off the head get a
  tapering round section. Helmets and hoods are round (12 sides, as wide as deep).
  UVs: the body's mirrored side wrap onto the item's sprite, alpha-clipped.
* Glass: on visor items the semi-transparent visor (plus the reflections painted
  on it) is cut out of the shell texture and replaced by a separate tinted glass
  shell (glTF BLEND, flat tint = the visor's average colour): <Sex>_<id>_HeadGlass.
* Details: caps get a flat brim instead of a bulging shell; clown masks a ball
  nose; goggles raised lenses with glass fronts; headsets ear cups; the diving
  mask a filter canister. Coloured from the sprite pixels under them.

Each item gets its own texture: the sprite's SourceRect cropped to
Textures/Headgear_<id>.png (visor cleared), so sprite_rect is the whole image.

Objects (parented to <Sex>_Head, origin on the neck joint, identity transform):
* items that are also outfits (diving suits, PUCS, slipsuit, cultist/zealot
  robes): in the outfit's collection Outfit_<id>_<Sex>;
* head-only items: in Headgear_<Sex>/Headgear_<id>_<Sex>.
Run AFTER build_human_outfits.py (rebuilding an outfit clears its collection).
All hidden. Custom props: item, limb, attach_limb, hide_limb, hide_other_wearables,
hide_wearable_types, slots, sprite_rect, source_texture, source_rect, build_style.
"""
import glob
import math
import os
import xml.etree.ElementTree as ET

import bmesh
import bpy
import numpy as np

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Characters"
TEX_DIR = os.path.join(HERE, "Textures")
outfits = {"RUN_BUILD": False, "__name__": "human_outfits"}
exec(open(os.path.join(HERE, "build_human_outfits.py"), encoding="utf-8").read(), outfits)
base = outfits["base"]
attr, as_bool = outfits["attr"], outfits["as_bool"]

TILE = 128                  # head SourceRect
HEAD_TEXEL = 0.5            # display px per head texel (head limb Scale)
HEAD_FIT = 2.0              # see docstring; only sprites with an explicit scale (the
                            # helmets/caps tuned with scale ~0.65) - hoods and the crawler
                            # mask (no scale) already fit 1:1 (checked against the
                            # in-game cultist robes picture on the official wiki)
ROW_STEP = 2.5              # display px between rings
ROUND_STEP = 1.8            # ... for round items
ROUND_SIDES = 12
UV_INSET = 1.5              # sprite texels
ROUND_K = 0.97              # round items: lateral >= ROUND_K x front/back half-depth
GAP = {"round": 2.6, "cap": 1.8, "fitted": 1.5}
ALPHA_CUTOFF = 0.5
GLASS_ALPHA = 0.42          # visor tint opacity
ROUND = {"divingsuit", "abyssdivingsuit", "combatdivingsuit", "respawndivingsuit", "brokendivingsuit",
         "pucs", "slipsuit", "ironhelmet", "ballistichelmet1", "ballistichelmet2", "ballistichelmet3",
         "chitinhelmet", "crawlermask", "cultistrobes", "zealotrobes"}
CAPS = {"captainscap1", "captainscap2", "captainscap3", "captainsseparatistcap1",
        "captainsseparatistcap2", "baseballcap", "devcap"}
VISOR = {"divingsuit", "abyssdivingsuit", "combatdivingsuit", "respawndivingsuit", "brokendivingsuit",
         "pucs", "slipsuit", "ballistichelmet1"}
GOGGLES = {"electriciansgoggles", "thermalgoggles", "plantergoggles"}
CLOWN = {"clownmask", "clownmaskunique"}
CROWNED = {"clownmaskunique"}
HOODS = {"cultistrobes", "zealotrobes"}
USHANKAS = {"captainscap1", "captainsseparatistcap1"}   # fur hats, flaps folded up
BRIMLESS = set(USHANKAS)                   # their front fur is a flap, not a peak
HEADSETS = {"headset", "autoinjectorheadset"}
FILTERS = {"divingmask"}
ONLY = globals().get("ONLY")


# ------------------------------------------------------------------ item data
def collect_headgear():
    items, seen = [], set()
    for xml_path in sorted(glob.glob(os.path.join(outfits["ITEMS"], "**", "*.xml"), recursive=True)):
        try:
            root = ET.parse(xml_path).getroot()
        except ET.ParseError:
            continue
        for item in root.iter():
            if item.tag.lower() != "item":
                continue
            ident = attr(item, "identifier")
            for w in item:
                if w.tag.lower() != "wearable":
                    continue
                for s in w:
                    if s.tag.lower() != "sprite" or attr(s, "limb") != "Head":
                        continue
                    rect = [float(v) for v in attr(s, "sourcerect", "0,0,1,1").split(",")]
                    if rect[2] < 4 or rect[3] < 4 or ident in seen or (ONLY and ident not in ONLY):
                        continue
                    seen.add(ident)
                    sc = float(attr(s, "scale", "1"))
                    inherit = as_bool(attr(s, "inheritscale", attr(s, "inherittexturescale")), True)
                    fit = HEAD_FIT if attr(s, "scale") is not None else 1.0
                    items.append(dict(
                        id=ident, texture=outfits["resolve_texture"](xml_path, attr(s, "texture")),
                        rect=rect, origin=[float(v) for v in attr(s, "origin", "0.5,0.5").split(",")],
                        k=(sc if inherit else sc / 0.25) * fit,
                        hide_limb=as_bool(attr(s, "hidelimb"), False),
                        hide_other=as_bool(attr(s, "hideotherwearables"), False),
                        hide_types=attr(s, "hidewearablesoftype", "") or "",
                        slots=attr(w, "slots", attr(item, "slots", "")) or "",
                        style="round" if ident in ROUND else "cap" if ident in CAPS else "fitted"))
    return items


# ------------------------------------------------------------------ image helpers
def rgba_of(path):
    img = base["load_image"](path)
    w, h = img.size
    px = np.empty(w * h * 4, np.float32)
    img.pixels.foreach_get(px)
    return px.reshape(h, w, 4)[::-1].copy()          # row 0 = top


def dilate(m, n=1):
    for _ in range(n):
        p = np.pad(m, 1)
        m = p[1:-1, 1:-1] | p[:-2, 1:-1] | p[2:, 1:-1] | p[1:-1, :-2] | p[1:-1, 2:] \
            | p[:-2, :-2] | p[:-2, 2:] | p[2:, :-2] | p[2:, 2:]
    return m


def erode(m, n=1):
    return ~dilate(~m, n)


def flood_from_border(free):
    """Cells of `free` connected to the image border."""
    h, w = free.shape
    out = np.zeros_like(free)
    stack = [(y, x) for y in range(h) for x in (0, w - 1) if free[y, x]] + \
            [(y, x) for x in range(w) for y in (0, h - 1) if free[y, x]]
    for y, x in stack:
        out[y, x] = True
    while stack:
        y, x = stack.pop()
        for ny, nx in ((y - 1, x), (y + 1, x), (y, x - 1), (y, x + 1)):
            if 0 <= ny < h and 0 <= nx < w and free[ny, nx] and not out[ny, nx]:
                out[ny, nx] = True
                stack.append((ny, nx))
    return out


def blobs(mask):
    seen = np.zeros_like(mask)
    out = []
    for y, x in zip(*np.nonzero(mask)):
        if seen[y, x]:
            continue
        stack, pts = [(y, x)], []
        seen[y, x] = True
        while stack:
            cy, cx = stack.pop()
            pts.append((cy, cx))
            for ny, nx in ((cy - 1, cx), (cy + 1, cx), (cy, cx - 1), (cy, cx + 1)):
                if 0 <= ny < mask.shape[0] and 0 <= nx < mask.shape[1] and mask[ny, nx] and not seen[ny, nx]:
                    seen[ny, nx] = True
                    stack.append((ny, nx))
        out.append(np.array(pts))
    return sorted(out, key=len, reverse=True)


def glass_region(rgba):
    """Visor: semi-transparent pixels away from the outline, closed, with the
    painted reflections inside it filled in."""
    a = rgba[:, :, 3]
    outside = flood_from_border(a < 0.05)
    partial = (a > 0.08) & (a < 0.88) & ~dilate(outside, 2)
    g = erode(dilate(partial, 2), 2)
    holes = ~g & ~flood_from_border(~g)
    g = g | holes
    keep = np.zeros_like(g)
    for b in blobs(g):
        if len(b) >= 40:
            keep[b[:, 0], b[:, 1]] = True
    return keep


# ------------------------------------------------------------------ materials
def crown_region(crop):
    """Yellow/gold crown points on top of a sprite."""
    r, g, b, a = (crop[..., i] for i in range(4))
    gold = (a > 0.5) & (r > 0.45) & (g > 0.3) & (b < 0.5 * g) & (g > 0.45 * r)
    rows = np.where(gold.any(axis=1))[0]
    if rows.size == 0:
        return np.zeros_like(gold)
    gold[int(crop.shape[0] * 0.3):, :] = False        # crown points only, not gold trim lower down
    keep = np.zeros_like(gold)
    for bl in blobs(gold):
        if len(bl) >= 20:
            keep[bl[:, 0], bl[:, 1]] = True
    return keep


def item_texture(it):
    """Crop the sprite into its own PNG (visor / modelled parts cleared);
    returns (image, rgba, glass, cut)."""
    full = rgba_of(it["texture"])
    rx, ry, rw, rh = (int(round(v)) for v in it["rect"])
    crop = full[ry:ry + rh, rx:rx + rw].copy()
    glass = glass_region(crop) if it["id"] in VISOR else np.zeros(crop.shape[:2], bool)
    cut = crown_region(crop) if it["id"] in CROWNED else np.zeros(crop.shape[:2], bool)
    out = crop.copy()
    out[glass | dilate(cut, 1), 3] = 0.0
    os.makedirs(TEX_DIR, exist_ok=True)
    path = os.path.join(TEX_DIR, f"Headgear_{it['id']}.png")
    name = f"Headgear_{it['id']}.png"
    img = bpy.data.images.get(name)
    if img is not None and tuple(img.size) != (rw, rh):
        bpy.data.images.remove(img)
        img = None
    if img is None:
        img = bpy.data.images.new(name, rw, rh, alpha=True)
    img.pixels.foreach_set(out[::-1].ravel())
    img.filepath_raw = path
    img.file_format = "PNG"
    img.save()
    img.filepath = path
    img.reload()
    return img, crop, glass, cut


def shell_material(it, img):
    name = f"M_Headgear_{it['id']}"
    mat = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = img
    tex.interpolation = "Closest"
    tex.extension = "EXTEND"
    lt = nt.nodes.new("ShaderNodeMath")
    lt.operation = "LESS_THAN"
    lt.inputs[1].default_value = ALPHA_CUTOFF
    inv = nt.nodes.new("ShaderNodeMath")
    inv.operation = "SUBTRACT"
    inv.inputs[0].default_value = 1.0
    bsdf.inputs["Roughness"].default_value = 0.6
    nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    nt.links.new(tex.outputs["Alpha"], lt.inputs[0])
    nt.links.new(lt.outputs["Value"], inv.inputs[1])
    nt.links.new(inv.outputs["Value"], bsdf.inputs["Alpha"])
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    tex.location, lt.location, inv.location, out.location = (-600, 100), (-300, -150), (-120, -150), (300, 0)
    return mat


def glass_material(it, rgb):
    name = f"M_Headgear_{it['id']}_Glass"
    mat = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    mat.use_nodes = True
    mat.use_backface_culling = False
    try:
        mat.surface_render_method = "BLENDED"
    except AttributeError:
        mat.blend_method = "BLEND"
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.inputs["Base Color"].default_value = (*rgb, 1.0)
    bsdf.inputs["Roughness"].default_value = 0.05
    bsdf.inputs["Metallic"].default_value = 0.0
    bsdf.inputs["Alpha"].default_value = GLASS_ALPHA
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    out.location = (300, 0)
    return mat


def srgb_to_linear(c):
    return [x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4 for x in c]


def tint_of(crop, region):
    """Average (straight) colour of a pixel region, darkened a little; linear RGB.
    Blender image pixels are already linear for 8-bit sRGB PNGs."""
    px = crop[region]
    w = np.clip(px[:, 3:4], 0.05, 1.0)
    rgb = (px[:, :3] * w).sum(0) / w.sum()
    return [float(v) * 0.7 for v in rgb]


# ------------------------------------------------------------------ head queries
class Head:
    """Display-px <-> head-object metres, ray casts onto the head mesh."""

    def __init__(self, sex):
        self.ob = bpy.data.objects[f"{sex}_Head"]
        self.s = self.ob["px_to_m"]
        self.cx, self.cz = self.ob["sprite_centre_px"]
        self.px, self.pz = self.ob["pivot_px"]

    def m(self, x, y, z):
        return ((self.cx + x - self.px) * self.s, y * self.s, (self.cz + z - self.pz) * self.s)

    def cast(self, o, d):
        import mathutils
        ok, loc, _, _ = self.ob.ray_cast(mathutils.Vector(self.m(*o)), mathutils.Vector(d))
        if not ok:
            return None
        return (loc.x / self.s - self.cx + self.px, loc.y / self.s, loc.z / self.s - self.cz + self.pz)

    def front_x(self, y, z):
        h = self.cast((90.0, y, z), (-1, 0, 0))
        return h[0] if h else None

    def side_y(self, x, z):
        h = self.cast((x, 90.0, z), (0, -1, 0))
        return h[1] if h else None


# ------------------------------------------------------------------ geometry parts
class Part:
    """Closed mesh piece in display px with per-vertex texel coords (crop space)."""

    def __init__(self):
        self.v, self.f, self.t, self.mat = [], [], [], []

    def add(self, verts, faces, texels, mat=0):
        o = len(self.v)
        self.v += [tuple(map(float, p)) for p in verts]
        self.t += [tuple(map(float, q)) for q in texels]
        self.f += [tuple(i + o for i in f) for f in faces]
        self.mat += [mat] * len(faces)

    def volume(self, faces=None):
        vol = 0.0
        for f in (faces if faces is not None else self.f):
            a = np.array(self.v[f[0]])
            for i in range(1, len(f) - 1):
                b, c = np.array(self.v[f[i]]), np.array(self.v[f[i + 1]])
                vol += np.dot(a, np.cross(b, c)) / 6.0
        return vol

    def merge(self, other, flip_outward=True):
        """Append a closed piece, flipped if it faces inward."""
        if flip_outward and other.volume() < 0:
            other.f = [tuple(reversed(f)) for f in other.f]
        o = len(self.v)
        self.v += other.v
        self.t += other.t
        self.f += [tuple(i + o for i in f) for f in other.f]
        self.mat += other.mat

    def mirrored(self):
        p = Part()
        p.v = [(x, -y, z) for x, y, z in self.v]
        p.t = list(self.t)
        p.f = [tuple(reversed(f)) for f in self.f]
        p.mat = list(self.mat)
        return p


def circle(n, phase=0.0):
    return [2 * math.pi * (k + phase) / n for k in range(n)]


def cylinder(axis, centre, r, a0, a1, tex_side, tex_cap_out, tex_cap_in=None, seg=10, mat_out=0):
    """Closed cylinder along 'x' or 'y' from a0 to a1 (axis coords) at centre (the
    other two coords). The a1 cap is the outer face (mat_out, tex_cap_out)."""
    p = Part()
    ts = circle(seg)
    ring = [(r * math.sin(t), r * math.cos(t)) for t in ts]       # (lateral, up)

    def pt(a, q):
        if axis == "x":
            return (a, centre[0] + q[0], centre[1] + q[1])
        return (centre[0] + q[0], a, centre[1] + q[1])
    verts = [pt(a0, q) for q in ring] + [pt(a1, q) for q in ring] + [pt(a0, (0, 0)), pt(a1, (0, 0))]
    tex = [tex_side] * (2 * seg) + [tex_cap_in or tex_side, tex_cap_out]
    side = [(i, (i + 1) % seg, seg + (i + 1) % seg, seg + i) for i in range(seg)]
    c0, c1 = 2 * seg, 2 * seg + 1
    cap0 = [(c0, (i + 1) % seg, i) for i in range(seg)]
    cap1 = [(c1, seg + i, seg + (i + 1) % seg) for i in range(seg)]
    p.add(verts, side + cap0, tex, 0)
    p.f += cap1
    p.mat += [mat_out] * len(cap1)
    # cap1 vertices share the rim texels; the centre carries the cap texel.
    if p.volume() < 0:
        p.f = [tuple(reversed(f)) for f in p.f]
    return p


def ball(centre, r, tex, seg=10, rings=6, squash=(1.0, 1.0, 1.0)):
    p = Part()
    vs = [(centre[0], centre[1], centre[2] + r * squash[2])]
    for i in range(1, rings):
        t = math.pi * i / rings
        for ph in circle(seg):
            vs.append((centre[0] + r * squash[0] * math.sin(t) * math.cos(ph),
                       centre[1] + r * squash[1] * math.sin(t) * math.sin(ph),
                       centre[2] + r * squash[2] * math.cos(t)))
    vs.append((centre[0], centre[1], centre[2] - r * squash[2]))
    fs = [(0, 1 + j, 1 + (j + 1) % seg) for j in range(seg)]
    for i in range(rings - 2):
        for j in range(seg):
            a0, a1 = 1 + i * seg + j, 1 + i * seg + (j + 1) % seg
            fs.append((a0, a0 + seg, a1 + seg, a1))
    last = len(vs) - 1
    for j in range(seg):
        a0, a1 = 1 + (rings - 2) * seg + j, 1 + (rings - 2) * seg + (j + 1) % seg
        fs.append((last, a1, a0))
    p.add(vs, fs, [tex] * len(vs))
    if p.volume() < 0:
        p.f = [tuple(reversed(f)) for f in p.f]
    return p


# ------------------------------------------------------------------ shell
def row_extent(sub, r):
    r = int(math.floor(r))
    if r < -1 or r > sub.shape[0]:
        return None
    band = sub[max(r - 1, 0):max(r + 2, 0), :]
    cols = np.where(band.any(axis=0))[0]
    if cols.size == 0:
        return None
    return float(cols[0]), float(cols[-1] + 1)


def headgear_profile(spr, org, sk, head_sub, head_ratio, gap, style, brim_min=4.0, peaked=True):
    """Rings in head-local display px (x fwd, z up). Returns profile, lateral and
    the brim rows (z, head front + gap, sprite front) a cap's shell was cut back at."""
    rows = np.where(spr.any(axis=1))[0]
    first, last = int(rows[0]), int(rows[-1])
    z_top, z_bot = (org[1] - first) * sk, (org[1] - last - 1) * sk
    step = ROUND_STEP if style == "round" else ROW_STEP
    n = max(3, int(math.ceil((z_top - z_bot) / step)))
    margin = min(1.0, (z_top - z_bot) * 0.1)
    o = TILE * 0.5
    stations, lo, hi, lateral, on_head, brim = [], [], [], [], [], []
    for z in np.linspace(z_top - margin, z_bot + margin, n):
        h = row_extent(spr, org[1] - z / sk)
        if h is None:
            continue
        h0, h1 = (h[0] - org[0]) * sk, (h[1] - org[0]) * sk
        d = row_extent(head_sub, o - z / HEAD_TEXEL)
        if d is not None:
            d0, d1 = (d[0] - o) * HEAD_TEXEL, (d[1] - o) * HEAD_TEXEL
            if style == "cap" and peaked and h1 > d1 + gap + brim_min:
                brim.append((float(z), d1 + gap, h1))
                h1 = d1 + gap                       # the brim is modelled flat instead
            dc, dr = (d0 + d1) * 0.5, (d1 - d0) * 0.5
            a, b = min(h0, d0 - gap), max(h1, d1 + gap)
            c, r = (a + b) * 0.5, (b - a) * 0.5
            k = min(abs(dc - c) / r, 0.8)
            lat = (dr * head_ratio + gap) / math.sqrt(1 - k * k)
            if style in ("round", "cap"):
                lat = max(lat, r * ROUND_K)
        else:
            a, b, lat = h0, h1, None
        stations.append(float(z))
        lo.append(a)
        hi.append(b)
        lateral.append(lat)
        on_head.append(d is not None)
    head_idx = [i for i, f in enumerate(on_head) if f]
    for i, lat in enumerate(lateral):
        if lat is not None:
            continue
        r = (hi[i] - lo[i]) * 0.5
        if head_idx:
            j = min(head_idx, key=lambda q: abs(q - i))
            dist = abs(stations[i] - stations[j])
            if style == "cap":                      # cap crowns are round, not tapering
                lateral[i] = max(r * ROUND_K, lateral[j] * max(0.7, 1.0 - dist / 30.0))
                continue
            lateral[i] = max(r * (ROUND_K if style == "round" else 0.85),
                             lateral[j] * max(0.45, 1.0 - dist / 45.0))
        else:
            lateral[i] = r * 0.85
    return (stations, lo, hi, z_top, z_bot), lateral, brim


def shell_part(it, ctx):
    spr, org, sk = ctx["mask"], ctx["org"], ctx["sk"]
    sides = ROUND_SIDES if it["style"] == "round" else base["SIDES"]
    old_sides = base["SIDES"]
    base["SIDES"] = sides
    try:
        prof, lateral, brim = headgear_profile(spr, org, sk, ctx["head_sub"], ctx["head_ratio"],
                                               GAP[it["style"]], it["style"],
                                               peaked=it["id"] not in BRIMLESS)
        if it["style"] == "cap":
            # Flat cap top: drop the thin rows rising off the crown (an officer
            # cap's raised front) so the crown closes flat at full width.
            st, lo, hi, ta, tb = prof
            wmax = max(b - a for a, b in zip(lo, hi))
            k0 = next(i for i, (a, b) in enumerate(zip(lo, hi)) if b - a >= 0.6 * wmax)
            if k0 > 0:
                st, lo, hi, lateral = st[k0:], lo[k0:], hi[k0:], lateral[k0:]
                prof = (st, lo, hi, st[0] + 0.8, tb)
        if it["id"] in HOODS:                      # cloth: smooth out the painted folds
            st, lo, hi, ta, tb = prof
            sm = lambda a: [a[0]] + [(a[i - 1] + 2 * a[i] + a[i + 1]) / 4 for i in range(1, len(a) - 1)] + [a[-1]]
            for _ in range(3):
                lo, hi, lateral = sm(lo), sm(hi), sm(lateral)
            # Dome the crown: narrow the top third elliptically toward the tip.
            z_d = ta - (ta - tb) * 0.38
            lateral = [lat * math.sqrt(max(0.12, 1 - ((z - z_d) / (ta - z_d)) ** 2)) if z > z_d else lat
                       for z, lat in zip(st, lateral)]
            prof = (st, lo, hi, ta, tb)
        if it["style"] == "cap":                    # smooth the cap crown
            st, lo, hi, ta, tb = prof
            sm = lambda a: [a[0]] + [(a[i - 1] + 2 * a[i] + a[i + 1]) / 4 for i in range(1, len(a) - 1)] + [a[-1]]
            for _ in range(2):
                lo, hi, lateral = sm(lo), sm(hi), sm(lateral)
            prof = (st, lo, hi, ta, tb)
        if it["id"] in HOODS:
            prof, lateral = mantle_profile(prof, lateral, ctx)
        if it["id"] in CLOWN:
            prof, lateral = face_mask_profile(prof, lateral, ctx)
        verts, faces, uvpts = base["build_limb_geometry"](prof, "z", lateral, sk, uv_inset=UV_INSET,
                                                          pole_uv_inset=UV_INSET * 1.5)
    finally:
        base["SIDES"] = old_sides
    p = Part()
    p.add(verts, faces, [ctx["texel"](x, z) for x, _, z in uvpts])
    ctx["profile"], ctx["lateral"] = prof, lateral
    if it["id"] in HOODS:
        hood_opening(p, depth=24.0)
        # The mantle runs past the sprite's bottom edge: one solid cloth texel
        # (the median hood colour) below it, nearest cloth texel elsewhere.
        crop = ctx["rgba"]
        op = crop[..., 3] > 0.6
        ys, xs = np.nonzero(crop[..., 3] > 0.95)
        cols = crop[ys, xs, :3]
        k = int(np.argmin(((cols - np.median(cols, axis=0)) ** 2).sum(1)))
        cloth = (xs[k] + 0.5, ys[k] + 0.5)
        rows = np.where(op.any(axis=1))[0]
        z_spr_bottom = ctx["disp"](0, rows[-1])[1]
        for i, (tx, ty) in enumerate(p.t):
            x, _, z = p.v[i]
            if z < z_spr_bottom + 3.0:
                p.t[i] = cloth
            elif not op[min(int(ty), op.shape[0] - 1), min(int(tx), op.shape[1] - 1)]:
                p.t[i] = ctx["opaque_texel"](x, z)
    return p, brim


MASK_TOP = 13.0             # display px: clown masks stop at the hairline


def mantle_profile(prof, lateral, ctx, rings=5):
    """Hoods: carry the cowl on down past the chin and flare it over the
    shoulders (to the shoulder joints, around the chest), like a draped mantle."""
    st, lo, hi, ta, tb = prof
    head = ctx["head"]
    sex = head.ob.name.split("_")[0]
    hw = head.ob.matrix_world.translation
    arm = bpy.data.objects[f"{sex}_LeftArm"].matrix_world.translation
    to_disp = lambda w: ((w.x - hw.x) / head.s - head.cx + head.px, (w.y - hw.y) / head.s,
                         (w.z - hw.z) / head.s - head.cz + head.pz)
    _, sh_y, sh_z = to_disp(arm)
    tx = []
    for limb in ("Torso", "LeftArm", "RightArm"):
        ob = bpy.data.objects[f"{sex}_{limb}"]
        tx += [to_disp(ob.matrix_world @ v.co) for v in ob.data.vertices]
    z_end = sh_z - 10.0                              # over the shoulder caps
    near = [p[0] for p in tx if abs(p[2] - z_end) < 6.0] or [p[0] for p in tx]
    t_lo, t_hi = min(near) - 2.0, max(near) + 2.0
    if z_end >= st[-1] - 2.0:
        return prof, lateral
    st, lo, hi, lateral = list(st), list(lo), list(hi), list(lateral)
    z0, lo0, hi0, lat0 = st[-1], lo[-1], hi[-1], lateral[-1]
    for i in range(1, rings + 1):
        t = i / rings
        e = 1 - (1 - t) ** 2                         # ease out: flares near the shoulders
        z = z0 + (z_end - z0) * t
        a = lo0 + (t_lo - lo0) * e
        b = hi0 + (t_hi - hi0) * e
        lt = lat0 + (abs(sh_y) * 1.15 - lat0) * e
        band = [p for p in tx if abs(p[2] - z) < 4.0]        # drape over the torso, not into it
        if band:
            a = min(a, min(p[0] for p in band) - 2.0)
            b = max(b, max(p[0] for p in band) + 2.0)
            lt = max(lt, max(abs(p[1]) for p in band) + 2.0)
        st.append(z)
        lo.append(a)
        hi.append(b)
        lateral.append(lt)
    return (st, lo, hi, ta, z_end - 1.0), lateral


def face_mask_profile(prof, lateral, ctx):
    """Clown masks cover the face only: rings from the chin to the hairline, from
    the middle of the head forward (the sprite's hair behind is modelled as
    wings instead)."""
    st, lo, hi, ta, tb = prof
    o = TILE * 0.5
    keep = []
    for z, a, b, lat in zip(st, lo, hi, lateral):
        if z > MASK_TOP:
            continue
        d = row_extent(ctx["head_sub"], o - z / HEAD_TEXEL)
        if d is None:
            continue
        dc = ((d[0] + d[1]) * 0.5 - o) * HEAD_TEXEL
        dr = (d[1] - d[0]) * 0.5 * HEAD_TEXEL
        a2 = max(a, dc - 2.0)
        b2 = max(b, (d[1] - o) * HEAD_TEXEL + GAP["fitted"])
        lat2 = dr * ctx["head_ratio"] + GAP["fitted"] + 0.6
        keep.append((z, a2, b2, lat2))
    st2, lo2, hi2, lat2 = (list(v) for v in zip(*keep))
    return (st2, lo2, hi2, st2[0] + 1.0, st2[-1] - 1.0), lat2


def hair_region(ctx):
    crop = ctx["rgba"]
    a = crop[..., 3] > 0.5
    r, g, b = crop[..., 0], crop[..., 1], crop[..., 2]
    face_red = (r > 0.35) & (g < r * 0.45) & (b < r * 0.45)
    hair = a & ~dilate(ctx["cut"], 2) & ~face_red
    hair[:, int(crop.shape[1] * 0.5):] = False
    return hair


def wing_parts(ctx, head):
    """Clown hair: a fluffy wing over each ear, sweeping up and out, bald on top."""
    hair = hair_region(ctx)
    if hair.sum() < 30:
        return None
    pts = np.argwhere(hair)
    hx, hz = ctx["disp"](pts[:, 1].mean(), pts[:, 0].mean())
    tex = ctx["nearest_texel"](hair, hx, hz)
    o = TILE * 0.5
    z0 = 2.0
    d = row_extent(ctx["head_sub"], o - z0 / HEAD_TEXEL)
    dc = ((d[0] + d[1]) * 0.5 - o) * HEAD_TEXEL
    y_side = head.side_y(dc, z0) or 18.0
    S = y_side / 20.0 * 1.3
    # (dx, dy, dz, r) in head-relative display px, temple outward and upward;
    # big overlapping clumps so the wing reads as one fluffy mass.
    puffs = ((0, 1, -5, 7.5), (-6, 4, 2, 10), (4, 6, 4, 9), (-1, 9, 10, 11), (-8, 7, 13, 9.5),
             (3, 13, 16, 10.5), (-4, 16, 20, 10), (0, 19, 11, 9.5), (-9, 13, 21, 8.5),
             (5, 10, 22, 8), (-3, 22, 18, 8.5), (2, 4, 14, 8))
    out = Part()
    for dx, dy, dz, r in puffs:
        p = ball((dc + dx * S - 3.0, y_side + dy * S * 0.8, z0 + dz * S * 0.85), r * S * 0.85, tex,
                 seg=10, rings=6, squash=(0.85, 0.9, 0.85))
        out.merge(p)
        out.merge(p.mirrored(), flip_outward=False)
    return out


def hood_opening(p, z_lo=-21.0, z_hi=10.0, depth=7.0):
    """Cowl: the forward-facing faces at face height become a recessed opening in
    shadow (material 3, near black); vertices only used by those faces sink back."""
    V = np.array(p.v)
    opening = set()
    for fi, f in enumerate(p.f):
        pts = V[list(f)]
        n = np.cross(pts[1] - pts[0], pts[2] - pts[0])
        if len(f) == 4:
            n = n + np.cross(pts[2] - pts[0], pts[3] - pts[0])
        n = n / (np.linalg.norm(n) + 1e-9)
        c = pts.mean(0)
        if n[0] > 0.5 and z_lo < c[2] < z_hi:
            opening.add(fi)
    if not opening:
        return
    users = {}
    for fi, f in enumerate(p.f):
        for vi in f:
            users.setdefault(vi, set()).add(fi)
    inner = [vi for vi, fs in users.items() if fs <= opening]
    for vi in inner:                                 # sink behind the face so it shows
        x, y, z = p.v[vi]
        p.v[vi] = (x - depth, y * 0.75, z)
    for fi in opening:
        p.mat[fi] = 3


# ------------------------------------------------------------------ details
def brim_part(ctx, brim):
    """Flat peak: a half-disc slab from the forehead to the sprite's brim tip,
    drooping toward the front, coloured by the sprite column above each point."""
    if not brim:
        return None
    zs = [b[0] for b in brim]
    z_top, z_low = max(zs) + 0.8, min(zs)
    st, lo, hi = ctx["profile"][0], ctx["profile"][1], ctx["profile"][2]
    lat = ctx["lateral"]
    x_back = float(np.interp(z_top, st[::-1], hi[::-1])) - 2.5     # from the cap's front
    x_tip = max(b[2] for b in brim) - 0.6
    W = float(np.interp(z_top, st[::-1], lat[::-1])) * 0.92
    th = 1.8
    # One colour for the whole peak: the brim pixel closest to the brim's median
    # colour (so a highlight or a dark outline pixel is never picked).
    crop, org, sk = ctx["rgba"], ctx["org"], ctx["sk"]
    region = np.zeros(crop.shape[:2], bool)
    for z, front, tip in brim:
        r = int(org[1] - z / sk)
        c0 = int(org[0] + (front + 1.0) / sk)
        c1 = int(org[0] + tip / sk)
        region[max(r - 1, 0):r + 2, max(c0, 0):max(c1, 0)] = True
    region &= crop[..., 3] > 0.8
    if region.any():
        ys, xs = np.nonzero(region)
        cols = crop[ys, xs, :3]
        med = np.median(cols, axis=0)
        i = int(np.argmin(((cols - med) ** 2).sum(1)))
        tex1 = (xs[i] + 0.5, ys[i] + 0.5)
    else:
        tex1 = ctx["opaque_texel"]((x_back + x_tip) * 0.5 + 2.0, (z_top + z_low) * 0.5)
    angs = [math.radians(a) for a in range(-90, 91, 15)]
    top, bot, tex = [], [], []
    for a in angs:
        c = math.cos(a)
        x = x_back + (x_tip - x_back) * c
        y = W * math.sin(a)
        zt = z_top + (z_low + th - z_top) * c ** 1.5
        top.append((x, y, zt))
        bot.append((x, y, zt - th))
        tex.append(tex1)
    n = len(angs)
    p = Part()
    faces = [tuple(range(n))[::-1], tuple(range(n, 2 * n))]
    for i in range(n):
        j = (i + 1) % n
        faces.append((i, j, n + j, n + i))
    p.add(top + bot, faces, tex + tex)
    if p.volume() < 0:
        p.f = [tuple(reversed(f)) for f in p.f]
    return p


def nose_part(ctx):
    crop = ctx["rgba"]
    r, g, b, a = crop[..., 0], crop[..., 1], crop[..., 2], crop[..., 3]
    red = (a > 0.5) & (r > 0.35) & (g < r * 0.45) & (b < r * 0.45)
    w = crop.shape[1]
    red[:, :int(w * 0.55)] = False                     # the nose is at the front
    bl = blobs(red)
    if bl and 12 <= len(bl[0]) <= 400:
        pts = bl[0]
        row, col = pts[:, 0].mean(), pts[:, 1].mean()
        rad = max(np.ptp(pts[:, 0]), np.ptp(pts[:, 1])) * 0.5 * ctx["sk"] * 1.05
    else:
        # Whole face painted red: the nose is the sprite's front-most point mid-face.
        op = a > 0.5
        best = None
        for rr in range(int(crop.shape[0] * 0.3), int(crop.shape[0] * 0.75)):
            cs = np.where(op[rr])[0]
            if cs.size and (best is None or cs[-1] > best[1]):
                best = (rr, cs[-1])
        if best is None:
            return None
        row, col = best[0], best[1] - 2.5
        rad = 4.5
        x, z = ctx["disp"](col, row)
        return ball((x + rad * 0.9, 0.0, z), rad, (col + 0.5, row + 0.5), seg=12, rings=8)
    x, z = ctx["disp"](col, row)
    tex = (col + 0.5, row + 0.5)
    return ball((x, 0.0, z), rad, tex, seg=12, rings=8)


def tuft_parts(ctx):
    """Clown hair puffing out over both ears: the sprite's hair (the opaque part
    behind the face, minus the crown), split front-to-back into puffs."""
    crop, sk = ctx["rgba"], ctx["sk"]
    a = crop[..., 3] > 0.5
    w = crop.shape[1]
    r, g, b = crop[..., 0], crop[..., 1], crop[..., 2]
    face_red = (r > 0.35) & (g < r * 0.45) & (b < r * 0.45)
    hair = a & ~dilate(ctx["cut"], 2) & ~face_red
    hair[:, int(w * 0.55):] = False
    pts = np.argwhere(hair)
    if len(pts) < 40:
        return None
    st, lat = ctx["profile"][0], ctx["lateral"]
    # Puffs over the ears: the lower part of the hair, three clumps back to front,
    # pushed out sideways so they stick out past the head.
    r_mid = np.median(pts[:, 0])
    low = pts[pts[:, 0] >= r_mid - 2]
    order = low[np.argsort(low[:, 1])]
    out = Part()
    for i, chunk in enumerate(np.array_split(order, 3)):
        if len(chunk) < 8:
            continue
        row, col = chunk[:, 0].mean(), chunk[:, 1].mean()
        x, z = ctx["disp"](col, row)
        rad = min(max(math.sqrt(len(chunk) / math.pi) * sk * 1.3, 8.0), 15.0) * (1.0 - 0.1 * i)
        half = float(np.interp(z, st[::-1], lat[::-1]))
        tex = ctx["nearest_texel"](hair, x, z)
        p = ball((x, half + rad * 0.55, z - rad * 0.3), rad, tex, seg=10, rings=6, squash=(0.8, 0.9, 0.85))
        out.merge(p)
        out.merge(p.mirrored(), flip_outward=False)
    return out


def crown_part(ctx):
    """A spiked crown band where the sprite has gold points on top."""
    cut, sk = ctx["cut"], ctx["sk"]
    pts = np.argwhere(cut)
    r0, r1 = pts[:, 0].min(), pts[:, 0].max() + 1
    c0, c1 = pts[:, 1].min(), pts[:, 1].max() + 1
    x0, zt = ctx["disp"](c0, r0)
    x1, zb = ctx["disp"](c1, r1)
    # Sit the band on the outside of the mask shell at the crown's base height.
    st, lo, hi, _, _ = ctx["profile"]
    lat = ctx["lateral"]
    zr = min(zb - 1.5, st[0])
    s_lo = float(np.interp(zr, st[::-1], lo[::-1]))
    s_hi = float(np.interp(zr, st[::-1], hi[::-1]))
    s_lat = float(np.interp(zr, st[::-1], lat[::-1]))
    xc = (s_lo + s_hi) * 0.5
    Rx = Ry = min(max((s_hi - s_lo) * 0.5, (x1 - x0) * 0.5) + 0.6, s_lat + 0.6, 12.0)
    zb, zt = zr, max(zt, zr + 6.0)
    band = max((zt - zb) * 0.4, 2.5)
    th = 0.9
    n = 16                                          # 8 points
    out_b, out_t, in_b, in_t, tex_b, tex_t = [], [], [], [], [], []
    for k in range(n):
        t = 2 * math.pi * k / n
        top = zt if k % 2 == 0 else zb + band
        for d, lb, lt in ((0.0, out_b, out_t), (th, in_b, in_t)):
            px, py = xc + (Rx - d) * math.cos(t), (Ry - d) * math.sin(t)
            lb.append((px, py, zb))
            lt.append((px, py, top))
        xs = xc + Rx * math.cos(t)
        tex_b.append(ctx["nearest_texel"](cut, xs, zb + 0.5))
        tex_t.append(ctx["nearest_texel"](cut, xs, top - 0.5))
    verts = out_b + out_t + in_b + in_t
    tex = tex_b + tex_t + tex_b + tex_t
    OB, OT, IB, IT = 0, n, 2 * n, 3 * n
    faces = []
    for k in range(n):
        j = (k + 1) % n
        faces.append((OB + k, OB + j, OT + j, OT + k))      # outside
        faces.append((IB + j, IB + k, IT + k, IT + j))      # inside
        faces.append((OT + k, OT + j, IT + j, IT + k))      # top rim
        faces.append((IB + k, IB + j, OB + j, OB + k))      # bottom rim
    p = Part()
    p.add(verts, faces, tex, mat=2)                   # solid gold (texture is cut there)
    if p.volume() < 0:
        p.f = [tuple(reversed(f)) for f in p.f]
    return p


def slab(corners, th, tex):
    """Closed slab from 4 front corners (quad, CCW seen from outside) pushed th
    along their normal inward."""
    c = [np.array(p, float) for p in corners]
    n = np.cross(c[1] - c[0], c[3] - c[0])
    n = n / (np.linalg.norm(n) + 1e-9)
    back = [p - n * th for p in c]
    verts = [tuple(p) for p in c + back]
    faces = [(0, 1, 2, 3), (7, 6, 5, 4)]
    for i in range(4):
        j = (i + 1) % 4
        faces.append((i, 4 + i, 4 + j, j))
    p = Part()
    p.add(verts, faces, [tex] * 8)
    if p.volume() < 0:
        p.f = [tuple(reversed(f)) for f in p.f]
    return p


def ushanka_parts(ctx):
    """Ushanka: ear flaps and the front flap folded up against the crown, in the
    fur colour from the lower part of the sprite."""
    st, lo, hi, _, _ = ctx["profile"]
    lat = ctx["lateral"]
    crop = ctx["rgba"]
    rows = np.where((crop[..., 3] > 0.5).any(axis=1))[0]
    low = np.zeros(crop.shape[:2], bool)
    low[int(rows[0] + (rows[-1] - rows[0]) * 0.55):, :] = True
    low &= crop[..., 3] > 0.8
    ys, xs = np.nonzero(low)
    cols = crop[ys, xs, :3]
    i = int(np.argmin(((cols - np.median(cols, axis=0)) ** 2).sum(1)))
    tex = (xs[i] + 0.5, ys[i] + 0.5)
    z_b = st[-1] + 2.0                               # band bottom, just above the brow
    z_t = st[0]
    H = (z_t - z_b) * 0.5
    # Folded-up flaps = a thick fur roll hugging the lower crown all the way round
    # (front flap, both ear flaps, back), a little proud of the crown.
    n = 16
    rings = []
    for z, grow in ((z_b, 2.2), (z_b + H * 0.5, 3.4), (z_b + H, 2.6)):
        a = float(np.interp(z, st[::-1], lo[::-1]))
        b = float(np.interp(z, st[::-1], hi[::-1]))
        L = float(np.interp(z, st[::-1], lat[::-1]))
        xc, half = (a + b) * 0.5, (b - a) * 0.5
        for r_add in (0.2, grow):
            rings.append([(xc + (half + r_add) * math.cos(t), (L + r_add) * math.sin(t), z)
                          for t in circle(n)])
    # rings: [bot_in, bot_out, mid_in, mid_out, top_in, top_out] -> closed tube
    order = [1, 3, 5, 4, 2, 0]                        # outer bottom->top, inner top->bottom
    verts = [p for k in order for p in rings[k]]
    faces = []
    m = len(order)
    for j in range(m):
        j2 = (j + 1) % m
        for i in range(n):
            i2 = (i + 1) % n
            faces.append((j * n + i, j * n + i2, j2 * n + i2, j2 * n + i))
    p = Part()
    p.add(verts, faces, [tex] * len(verts))
    if p.volume() < 0:
        p.f = [tuple(reversed(f)) for f in p.f]
    return p


def solid_material(name, rgb, metallic=0.0, rough=0.5):
    mat = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.inputs["Base Color"].default_value = (*rgb, 1.0)
    bsdf.inputs["Metallic"].default_value = metallic
    bsdf.inputs["Roughness"].default_value = rough
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    out.location = (300, 0)
    return mat


def lens_parts(ctx, head):
    """Two raised lenses: frontmost lens of the sprite, mirrored to both eyes."""
    crop, sk = ctx["rgba"], ctx["sk"]
    a = crop[..., 3]
    opaque = a > 0.5
    cols = np.where(opaque.any(axis=0))[0]
    c_front = cols[-1]
    span = max(int((cols[-1] - cols[0]) * 0.22), 6)
    region = opaque.copy()
    region[:, :c_front - span] = False
    rows = np.where(region.any(axis=1))[0]
    row = (rows[0] + rows[-1]) * 0.5
    rad = (rows[-1] - rows[0] + 1) * 0.5 * sk * 0.85
    col_c = c_front - span * 0.5
    x_sprite_front, z = ctx["disp"](c_front + 1, row)
    st, lat = ctx["profile"][0], ctx["lateral"]
    half = float(np.interp(z, st[::-1], lat[::-1]))
    y = max(half * 0.42, rad * 1.15)
    xf = head.front_x(y, z)
    if xf is None:
        xf = x_sprite_front - 3
    depth = max(x_sprite_front - xf, 2.5)
    rim_tex = ctx["opaque_texel"](ctx["disp"](col_c, rows[0])[0], ctx["disp"](col_c, rows[0] + 1)[1])
    lens_tex = (col_c + 0.5, row + 0.5)
    p = cylinder("x", (y, z), rad, xf - 1.0, xf + depth, rim_tex, lens_tex, seg=10, mat_out=1)
    out = Part()
    out.merge(p)
    out.merge(p.mirrored(), flip_outward=False)
    return out


def earcup_parts(ctx, head):
    """Ear cups: the sprite's chunkiest blob (thin booms/bands eroded away)."""
    crop, sk = ctx["rgba"], ctx["sk"]
    m = crop[..., 3] > 0.5
    core = erode(m, 3)
    bl = blobs(core)
    if not bl:
        return None
    pts = bl[0]
    row, col = pts[:, 0].mean(), pts[:, 1].mean()
    rad = (math.sqrt(len(pts) / math.pi) + 3.0) * sk
    x, z = ctx["disp"](col, row)
    ys = head.side_y(x, z)
    if ys is None:
        st, lat = ctx["profile"][0], ctx["lateral"]
        ys = float(np.interp(z, st[::-1], lat[::-1]))
    tex = (col + 0.5, row + 0.5)
    p = cylinder("y", (x, z), rad, ys - 1.0, ys + 3.2, tex, tex, seg=12)
    out = Part()
    out.merge(p)
    out.merge(p.mirrored(), flip_outward=False)
    return out


def filter_part(ctx, head):
    """Breathing filter: a canister on the mouth, from the sprite's front block."""
    crop, sk = ctx["rgba"], ctx["sk"]
    m = crop[..., 3] > 0.5
    cols = np.where(m.any(axis=0))[0]
    c_front = cols[-1]
    span = max(int((cols[-1] - cols[0]) * 0.3), 6)
    region = m.copy()
    region[:, :c_front - span] = False
    rows = np.where(region.any(axis=1))[0]
    row = (rows[0] + rows[-1]) * 0.5
    rad = (rows[-1] - rows[0] + 1) * 0.5 * sk * 0.55
    xs, z = ctx["disp"](c_front + 1, row)
    xf = head.front_x(0.0, z) or (xs - 4)
    tex = ctx["opaque_texel"](*ctx["disp"](c_front - span * 0.5, row))
    return cylinder("x", (0.0, z), rad, xf - 2.0, max(xs, xf + 3.0) + 1.5, tex, tex, seg=12)


# ------------------------------------------------------------------ build
def target_collection(sex, ident):
    oc = bpy.data.collections.get(f"Outfit_{ident}_{sex}")
    if oc is not None:
        return oc, "outfit"
    parent = base["get_collection"](f"Headgear_{sex}")
    name = f"Headgear_{ident}_{sex}"
    col = bpy.data.collections.get(name)
    if col is None:
        col = bpy.data.collections.new(name)
        parent.children.link(col)
    return col, "headgear"


def to_object(name, part, head, mats, col, rw, rh):
    old = bpy.data.objects.get(name)
    if old is not None:
        bpy.data.objects.remove(old, do_unlink=True)
    me = bpy.data.meshes.get(name)
    if me is not None:
        bpy.data.meshes.remove(me)
    me = bpy.data.meshes.new(name)
    me.from_pydata([head.m(*v) for v in part.v], [], part.f)
    uv = me.uv_layers.new(name="UVMap")
    for loop in me.loops:
        tx, ty = part.t[loop.vertex_index]
        uv.data[loop.index].uv = (tx / rw, 1.0 - ty / rh)
    for m in mats:
        me.materials.append(m)
    for poly, mi in zip(me.polygons, part.mat):
        poly.material_index = mi
        poly.use_smooth = True
    me.validate()
    me.update()
    ob = bpy.data.objects.new(name, me)
    col.objects.link(ob)
    ob.parent = head.ob
    ob.matrix_parent_inverse.identity()
    ob.location = (0.0, 0.0, 0.0)
    ob.hide_set(True)
    ob.hide_render = True
    return ob


def glass_object(name, shell_ob, glass_mask, mat, col, rw, rh, inset_m):
    """Copy of the shell faces lying on the visor, pushed in slightly."""
    bm = bmesh.new()
    bm.from_mesh(shell_ob.data)
    bm.normal_update()
    uvl = bm.loops.layers.uv.active
    g = dilate(glass_mask, 1)
    dead = []
    for f in bm.faces:
        u = sum(l[uvl].uv.x for l in f.loops) / len(f.loops) * rw
        v = (1 - sum(l[uvl].uv.y for l in f.loops) / len(f.loops)) * rh
        c, r = min(max(int(u), 0), rw - 1), min(max(int(v), 0), rh - 1)
        if not g[r, c]:
            dead.append(f)
    bmesh.ops.delete(bm, geom=dead, context="FACES")
    if not bm.faces:
        bm.free()
        return None
    for v in bm.verts:
        v.co -= v.normal * inset_m
    old = bpy.data.objects.get(name)
    if old is not None:
        bpy.data.objects.remove(old, do_unlink=True)
    me = bpy.data.meshes.get(name)
    if me is not None:
        bpy.data.meshes.remove(me)
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    me.materials.clear()
    me.materials.append(mat)
    for p in me.polygons:
        p.material_index = 0
        p.use_smooth = True
    ob = bpy.data.objects.new(name, me)
    col.objects.link(ob)
    ob.parent = shell_ob.parent
    ob.matrix_parent_inverse.identity()
    ob.location = (0.0, 0.0, 0.0)
    ob.hide_set(True)
    ob.hide_render = True
    return ob


def tag(ob, it, style):
    ob["item"] = it["id"]
    ob["limb"] = "Head"
    ob["attach_limb"] = "Head"
    ob["hide_limb"] = it["hide_limb"]
    ob["hide_other_wearables"] = it["hide_other"]
    ob["hide_wearable_types"] = it["hide_types"]
    ob["hides_head"] = it["hide_limb"]
    ob["slots"] = it["slots"]
    ob["source_texture"] = os.path.relpath(it["texture"], outfits["GAME"])
    ob["source_rect"] = [float(v) for v in it["rect"]]
    ob["build_style"] = style


def build_item(sex, it, head_sub, tex_cache):
    if it["id"] not in tex_cache:
        tex_cache[it["id"]] = item_texture(it)
    img, crop, glass, cut = tex_cache[it["id"]]
    rh, rw = crop.shape[:2]
    mask = ((crop[..., 3] > ALPHA_CUTOFF) | glass) & ~dilate(cut, 1)
    if not mask.any():
        return None
    head = Head(sex)
    org = (it["origin"][0] * rw, it["origin"][1] * rh)
    sk = it["k"] * HEAD_TEXEL
    opaque = crop[..., 3] > ALPHA_CUTOFF

    def texel(x, z):                               # display px -> crop texel (clamped)
        return (min(max(org[0] + x / sk, 0.5), rw - 0.5), min(max(org[1] - z / sk, 0.5), rh - 0.5))

    def disp(col, row):                            # crop texel -> display px
        return (col - org[0]) * sk, (org[1] - row) * sk

    def opaque_texel(x, z):                        # nearest opaque texel to a point
        tx, ty = texel(x, z)
        ys, xs = np.nonzero(opaque)
        i = int(np.argmin((xs + 0.5 - tx) ** 2 + (ys + 0.5 - ty) ** 2))
        return (xs[i] + 0.5, ys[i] + 0.5)

    def nearest_texel(region, x, z):               # nearest texel of a region to a point
        tx, ty = texel(x, z)
        ys, xs = np.nonzero(region)
        i = int(np.argmin((xs + 0.5 - tx) ** 2 + (ys + 0.5 - ty) ** 2))
        return (xs[i] + 0.5, ys[i] + 0.5)

    ctx = dict(mask=mask, org=org, sk=sk, head_sub=head_sub, rgba=crop, texel=texel, disp=disp, head=head,
               opaque_texel=opaque_texel, nearest_texel=nearest_texel, cut=cut,
               head_ratio=base["LIMB_SHAPE"]["Head"]["ratio"][sex])
    part, brim = shell_part(it, ctx)
    details = []
    if it["style"] == "cap":
        details.append(("brim", brim_part(ctx, brim)))
    if it["id"] in USHANKAS:
        details.append(("folded flaps", ushanka_parts(ctx)))
    if it["id"] in CLOWN:
        details.append(("nose", nose_part(ctx)))
        details.append(("hair wings", wing_parts(ctx, head)))
        if cut.any():
            details.append(("crown", crown_part(ctx)))
    if it["id"] in GOGGLES:
        details.append(("lenses", lens_parts(ctx, head)))
    if it["id"] in HEADSETS:
        details.append(("earcups", earcup_parts(ctx, head)))
    if it["id"] in FILTERS:
        details.append(("filter", filter_part(ctx, head)))
    made = []
    for nm, d in details:
        if d is not None:
            part.merge(d, flip_outward=False)
            made.append(nm)
    shell_mat = shell_material(it, img)
    mats = [shell_mat]
    if it["id"] in GOGGLES:
        lens_region = (crop[..., 3] > 0.3) & (crop[..., 2] > crop[..., 0])
        rgb = tint_of(crop, lens_region) if lens_region.any() else [0.1, 0.3, 0.35]
        mats.append(glass_material(it, rgb))
    if it["id"] in HOODS:                            # face opening: index 3, shadow
        while len(mats) < 3:
            mats.append(shell_mat)
        mats.append(solid_material("M_Headgear_HoodShadow", [0.004, 0.004, 0.006], rough=0.9))
    if cut.any():                                    # crown: index 2, gold from the sprite
        while len(mats) < 2:
            mats.append(shell_mat)
        mats.append(solid_material(f"M_Headgear_{it['id']}_Gold",
                                   [c / 0.7 for c in tint_of(crop, cut)], metallic=0.8, rough=0.35))
    col, kind = target_collection(sex, it["id"])
    if it["id"] in HOODS:
        # The 3D hood is an open cowl: keep the face (head limb) visible, and
        # tell the outfit's body pieces the head is no longer hidden.
        it = dict(it, hide_limb=False)
        for o in col.objects:
            if "hides_head" in o.keys():
                o["hides_head"] = False
    ob = to_object(f"{sex}_{it['id']}_Head", part, head, mats, col, rw, rh)
    tag(ob, it, f"headgear_{it['style']}")
    ob["sprite_rect"] = [0.0, 0.0, float(rw), float(rh)]
    ob["details"] = ",".join(made)
    if glass.any():
        gob = glass_object(f"{sex}_{it['id']}_HeadGlass", ob, glass,
                           glass_material(it, tint_of(crop, glass)), col, rw, rh, 0.4 * head.s)
        if gob is not None:
            tag(gob, it, "headgear_glass")
            made.append("glass")
    return dict(name=ob.name, faces=len(ob.data.polygons), collection=col.name, kind=kind, details=made)


def build_all_headgear():
    items = collect_headgear()
    out = {"count": len(items), "items": {}}
    tex_cache = {}
    for sex in ("Male", "Female"):
        dmask, _, _ = base["alpha_of"](os.path.join(base["CONTENT"], f"Human_{sex.lower()}_heads.png"))
        head_sub = dmask[0:TILE, 0:TILE]
        for it in items:
            out["items"].setdefault(it["id"], {})[sex] = build_item(sex, it, head_sub, tex_cache)
    return out


if globals().get("RUN_BUILD", True):
    HEADGEAR_RESULT = build_all_headgear()
