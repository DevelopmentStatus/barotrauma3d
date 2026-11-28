"""Build the vanilla head attachments as low-poly shells:
hair (16 male + 16 female) and beards (16, male only; vanilla has no separate
moustache wearables - moustaches are tiles on the beard sheet, e.g. Beard 2/3/6).

Run inside Blender AFTER build_human_base.py (they are parented to the heads):
    exec(open(r"<this file>").read(), {"__name__": "hair"})
Set KINDS_TO_BUILD = ("Beard",) in the namespace to rebuild only one kind.

Hair and beard wearables in Human.xml only give a sheetindex; they inherit the head
sprite's SourceRect (128x128 tile), origin (0.5, 0.5) and limb scale (0.5).
So a hair tile is registered pixel-for-pixel with the head tile, and the hair
shell is built in exactly the head's frame:

* every sampled sprite row becomes a ring that wraps the head at that height
  (plus HAIR_GAP) and any hair sticking out past it;
* rows above/below the head (quiffs, ponytails, braids, long hair) get their
  own round section, tapering from the head's width with distance;
* UVs use the same mirrored side wrap as the body, with no inset, and the
  material clips on the sprite alpha (glTF MASK), so the sprite's own outline
  cuts the shell. The grey sprite is multiplied by a hair colour (glTF
  baseColorFactor) that the game can override with the character's HairColor.

Objects: <Sex>_<Kind>_<NN> in collection Human_<Sex>_<Kind>, parented to
<Sex>_Head, origin on the neck joint (same as the head). Only style 01 is shown.
Beards are tinted with a facial hair colour (game: FacialHairColor).
"""
import math
import os

import bpy
import numpy as np

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Characters"
base = {"RUN_BUILD": False, "__name__": "human_base"}
exec(open(os.path.join(HERE, "build_human_base.py"), encoding="utf-8").read(), base)

TILE = 128                 # head SourceRect size, inherited by hair wearables
STYLES = 16                # 4 x 4 tiles per sheet
HAIR_GAP = 1.2             # display px (~6 mm) between skull and hair shell
ROW_STEP = 5               # sprite rows between rings
UV_INSET = 2.0             # sprite px; keeps front/back/pole UVs off the faded edge
ALPHA_CUTOFF = 0.2         # low so semi-transparent stubble still reads
HEAD_TILE = (0, 0)         # head used to fit the shells (all heads share the frame)
# Default tint (vanilla haircolors / facialhaircolors entries); the game
# overrides per character with HairColor / FacialHairColor.
KINDS = {
    "Hair":  dict(sheet="Human_{sex}_hair.png", sexes=("Male", "Female"),
                  color={"Male": "#594349", "Female": "#6a3b37"}),
    "Beard": dict(sheet="Human_beards.png", sexes=("Male",),
                  color={"Male": "#594349"}),
}
KINDS_TO_BUILD = globals().get("KINDS_TO_BUILD", tuple(KINDS))


def srgb_hex_to_linear(h):
    c = [int(h[i:i + 2], 16) / 255.0 for i in (1, 3, 5)]
    return [x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4 for x in c] + [1.0]


def make_hair_material(sex, kind, image_path):
    name = f"M_{sex}_{kind}"
    mat = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    mat.use_nodes = True
    mat.use_backface_culling = False          # glTF doubleSided
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = base["load_image"](image_path)
    tex.interpolation = "Closest"
    tex.extension = "CLIP"
    mix = nt.nodes.new("ShaderNodeMix")
    mix.data_type = "RGBA"
    mix.blend_type = "MULTIPLY"
    mix.inputs["Factor"].default_value = 1.0
    mix.inputs["B"].default_value = srgb_hex_to_linear(KINDS[kind]["color"][sex])
    mix.label = "HairColor" if kind == "Hair" else "FacialHairColor"
    # glTF alphaMode MASK via the exporter's "1 - (alpha < cutoff)" pattern.
    lt = nt.nodes.new("ShaderNodeMath")
    lt.operation = "LESS_THAN"
    lt.inputs[1].default_value = ALPHA_CUTOFF
    inv = nt.nodes.new("ShaderNodeMath")
    inv.operation = "SUBTRACT"
    inv.inputs[0].default_value = 1.0
    bsdf.inputs["Roughness"].default_value = 0.7
    nt.links.new(tex.outputs["Color"], mix.inputs["A"])
    nt.links.new(mix.outputs["Result"], bsdf.inputs["Base Color"])
    nt.links.new(tex.outputs["Alpha"], lt.inputs[0])
    nt.links.new(lt.outputs["Value"], inv.inputs[1])
    nt.links.new(inv.outputs["Value"], bsdf.inputs["Alpha"])
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    tex.location, mix.location = (-600, 100), (-250, 150)
    lt.location, inv.location = (-300, -150), (-120, -150)
    bsdf.location, out.location = (50, 0), (350, 0)
    return mat


def row_extent(sub, s):
    band = sub[max(s - 1, 0):s + 2, :]
    cols = np.where(band.any(axis=0))[0]
    if cols.size == 0:
        return None
    return cols[0], cols[-1] + 1


def hair_profile(hair_sub, head_sub, head_ratio, scale=0.5):
    """Rings for one hair tile, in head-local display px (x fwd, z up)."""
    o = TILE * 0.5
    rows = np.where(hair_sub.any(axis=1))[0]
    first, last = int(rows[0]), int(rows[-1])
    samples = list(range(first + 2, last - 1, ROW_STEP))
    if not samples or samples[-1] < last - 3:
        samples.append(max(first + 2, last - 2))
    stations, lo, hi, lateral, on_head = [], [], [], [], []
    for s in samples:
        h = row_extent(hair_sub, s)
        if h is None:
            continue
        h0, h1 = (h[0] - o) * scale, (h[1] - o) * scale
        d = row_extent(head_sub, s)
        if d is not None:
            d0, d1 = (d[0] - o) * scale, (d[1] - o) * scale
            dc, dr = (d0 + d1) * 0.5, (d1 - d0) * 0.5
            dl = dr * head_ratio
            a, b = min(h0, d0 - HAIR_GAP), max(h1, d1 + HAIR_GAP)
            c, r = (a + b) * 0.5, (b - a) * 0.5
            # Lateral so this ellipse still contains the head's widest point.
            k = min(abs(dc - c) / r, 0.8)
            lat = (dl + HAIR_GAP) / math.sqrt(1 - k * k)
        else:
            a, b = h0, h1
            lat = None
        stations.append(-(s + 0.5 - o) * scale)
        lo.append(a)
        hi.append(b)
        lateral.append(lat)
        on_head.append(d is not None)
    # Rows off the head: round section, tapering from the nearest head ring.
    head_idx = [i for i, f in enumerate(on_head) if f]
    for i, lat in enumerate(lateral):
        if lat is not None:
            continue
        r = (hi[i] - lo[i]) * 0.5
        if head_idx:
            j = min(head_idx, key=lambda q: abs(q - i))
            dist = abs(stations[i] - stations[j])
            lateral[i] = max(r * 0.85, lateral[j] * max(0.45, 1.0 - dist / 45.0))
        else:
            lateral[i] = r * 0.85
    tip_top = -(first - o) * scale
    tip_bot = -(last + 1 - o) * scale
    return (stations, lo, hi, tip_top, tip_bot), lateral


def build_hair(sex, kind="Hair"):
    content = base["CONTENT"]
    hair_png = os.path.join(content, KINDS[kind]["sheet"].format(sex=sex.lower()))
    head_png = os.path.join(content, f"Human_{sex.lower()}_heads.png")
    hmask, iw, ih = base["alpha_of"](hair_png)
    dmask, _, _ = base["alpha_of"](head_png)
    head_ob = bpy.data.objects[f"{sex}_Head"]
    s_m = head_ob["px_to_m"]
    centre, pivot = head_ob["sprite_centre_px"], head_ob["pivot_px"]
    head_ratio = base["LIMB_SHAPE"]["Head"]["ratio"][sex]
    hx, hy = HEAD_TILE[0] * TILE, HEAD_TILE[1] * TILE
    head_sub = dmask[hy:hy + TILE, hx:hx + TILE]
    mat = make_hair_material(sex, kind, hair_png)

    col = base["get_collection"](f"Human_{sex}_{kind}")
    for ob in list(col.objects):
        bpy.data.objects.remove(ob, do_unlink=True)

    made = []
    for n in range(STYLES):
        tx, ty = n % 4, n // 4                      # sheetindex x, y
        rx, ry = tx * TILE, ty * TILE
        sub = hmask[ry:ry + TILE, rx:rx + TILE]
        if not sub.any():
            continue
        prof, lateral = hair_profile(sub, head_sub, head_ratio)
        verts_px, faces, uv_px = base["build_limb_geometry"](prof, "z", lateral, 0.5, uv_inset=UV_INSET,
                                                                pole_uv_inset=UV_INSET * 1.5)
        name = f"{sex}_{kind}_{n + 1:02d}"
        me = bpy.data.meshes.get(name)
        if me is not None:
            bpy.data.meshes.remove(me)
        me = bpy.data.meshes.new(name)
        me.from_pydata([((centre[0] + x - pivot[0]) * s_m, y * s_m, (centre[1] + z - pivot[1]) * s_m)
                        for x, y, z in verts_px], [], faces)
        uv = me.uv_layers.new(name="UVMap")
        ox, oy = rx + TILE * 0.5, ry + TILE * 0.5
        for loop in me.loops:
            x, _, z = uv_px[loop.vertex_index]
            uv.data[loop.index].uv = ((ox + x / 0.5) / iw, 1.0 - (oy - z / 0.5) / ih)
        me.materials.append(mat)
        for poly in me.polygons:
            poly.use_smooth = True
        me.validate()
        me.update()
        ob = bpy.data.objects.new(name, me)
        col.objects.link(ob)
        ob.parent = head_ob
        ob.matrix_parent_inverse.identity()
        ob.location = (0.0, 0.0, 0.0)               # head origin = neck joint
        ob["wearable_type"] = kind
        ob["wearable_name"] = f"{kind} {n + 1}"
        ob["sheet_index"] = [tx, ty]
        ob["sprite_rect"] = [float(rx), float(ry), float(TILE), float(TILE)]
        ob["attach_limb"] = "Head"
        ob.hide_set(n != 0)
        ob.hide_render = n != 0
        made.append((name, len(me.polygons)))
    return made


HAIR_RESULT = {f"{sex}_{kind}": build_hair(sex, kind)
               for kind in KINDS_TO_BUILD for sex in KINDS[kind]["sexes"]}
