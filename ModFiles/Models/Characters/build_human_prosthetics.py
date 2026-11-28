"""Build the Barotrauma 1.15 prosthetics as rigged 3D pieces worn on the human body.

Run headless on HumanBase.blend (Blender 4.5):
    blender -b HumanBase.blend --factory-startup --python build_human_prosthetics.py -- [--save] [--export] [<Barotrauma dir>]

A prosthetic replaces a lost forearm and hand (prostheticbasicarm, prostheticbikehornarm, hook) or a lower leg and
foot (prostheticbasicleg, woodenleg). The game draws it as wearable sprites on those limbs (Items/Jobgear/prosthetics.xml).
Each sprite is rebuilt where the game draws it: its origin on the limb's sprite centre, one sprite px = px_to_m x the
wearable's scale for inheritscale sprites, and the sprite's x along the model's +X, its y down the model's -Z.

* Lathe: every sprite row's opaque run becomes a ring round the limb (across = X, depth = Y), so the
  forearm sleeves, the horn, the hook's cuff and the peg leg are round. The sprite is projected onto the front and back.
* Slab: the hand, the hook's hook and the foot are their sprite's silhouette, extruded to the limb's thickness.
  Sprites drawn without inheritscale (the hand and foot) are sized to the limb's body mesh instead.

Both sides are built, Left and Right, in one Outfit_<id>_<Sex>.glb. Every piece carries the extra prosthetic=1: the
renderer draws a prosthetic piece only on limbs a prosthetic replaces (CharacterRequest.ReplacedLimbs), so only the
side that is actually fitted shows. The texture is Textures/Prosthetic_<id>.png, the item's sprites cut from tools.png.
"""
import math
import os
import sys
import xml.etree.ElementTree as ET

import bmesh
import bpy
import numpy as np
from mathutils import Vector

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Characters"
SEXES = ("Male", "Female")
_argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
SAVE = "--save" in _argv
EXPORT = "--export" in _argv
_dirs = [a for a in _argv if not a.startswith("--")]
GAME = _dirs[0] if _dirs else r"A:\gameassets\barotrauma3d\build\test-game"
XML = os.path.join(GAME, "Content", "Items", "Jobgear", "prosthetics.xml")
SEGMENTS = 14
ALPHA = 0.5
ROW_STEP = 2

# id -> how each sprite is built: "lathe", "slab", or ("lathe", fraction): rows above the fraction are lathed,
# the rest (the hook) extruded.
ITEMS = {
    "prostheticbasicarm": {"Forearm": "lathe", "Hand": "slab"},
    "prostheticbikehornarm": {"Forearm": "lathe"},
    "hook": {"Forearm": ("lathe", 0.62)},
    "prostheticbasicleg": {"Leg": "lathe", "Foot": "slab"},
    "woodenleg": {"Leg": "lathe"},
}


# ------------------------------------------------------------------ sprites
def read_sprites():
    """id -> {limb kind: dict(rect, origin, scale, inherit)} for the right-side wearable."""
    root = ET.parse(XML).getroot()
    out = {}
    for item in root.iter("Item"):
        ident = item.get("identifier")
        if ident not in ITEMS:
            continue
        for wearable in item.iter("Wearable"):
            if not (wearable.get("limbtype") or "").startswith("Right"):
                continue
            for sprite in wearable:
                if sprite.tag.lower() != "sprite":
                    continue
                rect = tuple(int(v) for v in sprite.get("sourcerect").split(","))
                if rect[2] <= 2 or rect[3] <= 2:
                    continue                                   # 1x1 placeholders: nothing drawn on that limb
                kind = sprite.get("limb").replace("Right", "")
                origin = tuple(float(v) for v in (sprite.get("origin") or "0.5,0.5").replace(" ", "").split(","))
                out.setdefault(ident, {})[kind] = dict(
                    rect=rect, origin=origin, scale=float(sprite.get("scale") or 1.0),
                    inherit=(sprite.get("inheritscale") or "").lower() == "true")
    return out


def load_atlas():
    img = bpy.data.images.load(os.path.join(GAME, "Content", "Items", "Tools", "tools.png"), check_existing=True)
    w, h = img.size
    px = np.empty(w * h * 4, dtype=np.float32)
    img.pixels.foreach_get(px)
    return px.reshape(h, w, 4)[::-1]                          # row 0 = image top


def item_texture(ident, sprites, atlas):
    """Pack the item's sprites side by side into Textures/Prosthetic_<id>.png; returns per-kind (x offset), size."""
    kinds = list(sprites)
    width = sum(sprites[k]["rect"][2] for k in kinds) + 2 * len(kinds)
    height = max(sprites[k]["rect"][3] for k in kinds)
    sheet = np.zeros((height, width, 4), dtype=np.float32)
    offsets, x = {}, 0
    for k in kinds:
        sx, sy, sw, sh = sprites[k]["rect"]
        crop = atlas[sy:sy + sh, sx:sx + sw]
        sheet[:sh, x:x + sw] = crop
        offsets[k] = x
        sprites[k]["crop"] = crop
        x += sw + 2
    name = f"Prosthetic_{ident}.png"
    path = os.path.join(HERE, "Textures", name)
    img = bpy.data.images.get(name) or bpy.data.images.new(name, width, height, alpha=True)
    if tuple(img.size) != (width, height):
        img.scale(width, height)
    img.pixels.foreach_set(sheet[::-1].ravel())
    img.filepath_raw = path
    img.file_format = "PNG"
    img.save()
    return offsets, (width, height)


def material(ident):
    name = f"M_Prosthetic_{ident}"
    mat = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    tex = nt.nodes.new("ShaderNodeTexImage")
    img = bpy.data.images.load(os.path.join(HERE, "Textures", f"Prosthetic_{ident}.png"), check_existing=True)
    img.reload()
    tex.image = img
    tex.interpolation = "Closest"
    tex.extension = "EXTEND"
    bsdf.inputs["Roughness"].default_value = 0.55
    bsdf.inputs["Metallic"].default_value = 0.3
    nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    return mat


# ------------------------------------------------------------------ geometry
def runs(row):
    """Opaque runs [start, end) of one sprite row."""
    on = row[:, 3] > ALPHA
    edges = np.flatnonzero(np.diff(np.concatenate(([0], on.astype(np.int8), [0]))))
    return list(zip(edges[::2], edges[1::2]))


class Piece:
    """One sprite rebuilt on one limb: sprite px (u right, v down) -> world."""

    def __init__(self, limb_ob, spec, offset_u, tex_size):
        self.spec = spec
        sw, sh = spec["rect"][2], spec["rect"][3]
        self.sw, self.sh = sw, sh
        px_to_m = limb_ob["px_to_m"]
        pivot = limb_ob.matrix_world.translation
        centre_px = Vector(limb_ob["sprite_centre_px"])
        pivot_px = Vector(limb_ob["pivot_px"])
        self.centre = Vector((pivot.x + (centre_px.x - pivot_px.x) * px_to_m, 0.0,
                              pivot.z + (centre_px.y - pivot_px.y) * px_to_m))
        pts = [limb_ob.matrix_world @ Vector(c) for c in limb_ob.bound_box]
        self.ymid = sum(p.y for p in pts) / 8.0
        self.depth = max(p.y for p in pts) - min(p.y for p in pts)
        if spec["inherit"]:
            self.s = px_to_m * spec["scale"]
        else:
            # Hands and feet: fit the sprite's larger side to the body mesh's.
            limb_h = max(p.z for p in pts) - min(p.z for p in pts)
            limb_w = max(p.x for p in pts) - min(p.x for p in pts)
            self.s = max(limb_h / sh, limb_w / sw) if sw > sh else limb_h / sh
        self.ou, self.ov = spec["origin"][0] * sw, spec["origin"][1] * sh
        self.offset_u = offset_u
        self.tw, self.th = tex_size

    def at(self, u, v, y):
        return Vector((self.centre.x + (u - self.ou) * self.s, self.ymid + y, self.centre.z - (v - self.ov) * self.s))

    def uv(self, u, v):
        return ((self.offset_u + min(max(u, 0.0), self.sw)) / self.tw, 1.0 - min(max(v, 0.0), self.sh) / self.th)


def lathe(bm, uvl, piece, crop, v0, v1):
    """Rings from sprite rows v0..v1 round the piece's axis."""
    rows = []
    for v in list(range(v0, v1, ROW_STEP)) + [v1 - 1]:
        r = runs(crop[v])
        if not r:
            continue
        a, b = r[0][0], r[-1][1]                               # the whole row, holes filled
        rows.append((v + 0.5, (a + b) / 2.0, (b - a) / 2.0))
    if len(rows) < 2:
        return
    # Close the ends at the top and bottom row edges.
    rows.insert(0, (rows[0][0] - 0.5, rows[0][1], rows[0][2]))
    rows.append((rows[-1][0] + 0.5, rows[-1][1], rows[-1][2]))
    depth_scale = min(1.0, piece.depth / max(2.0 * max(r[2] for r in rows) * piece.s, 1e-6))
    rings = []
    for v, cu, hw in rows:
        ring = []
        for i in range(SEGMENTS):
            ang = 2.0 * math.pi * i / SEGMENTS
            u = cu + hw * math.cos(ang)
            y = hw * math.sin(ang) * piece.s * max(depth_scale, 0.75)
            ring.append((bm.verts.new(piece.at(u, v, y)), u, v))
        rings.append(ring)
    for ra, rb in zip(rings, rings[1:]):
        for i in range(SEGMENTS):
            j = (i + 1) % SEGMENTS
            quad = [ra[i], ra[j], rb[j], rb[i]]
            try:
                f = bm.faces.new([q[0] for q in quad])
            except ValueError:
                continue
            for loop, q in zip(f.loops, quad):
                loop[uvl].uv = piece.uv(q[1], q[2])
    for ring, flip in ((rings[0], True), (rings[-1], False)):
        verts = [q[0] for q in ring]
        try:
            f = bm.faces.new(verts[::-1] if flip else verts)
        except ValueError:
            continue
        for loop, q in zip(f.loops, ring[::-1] if flip else ring):
            loop[uvl].uv = piece.uv(q[1], q[2])


def slab(bm, uvl, piece, crop, v0, v1, thickness):
    """The silhouette of rows v0..v1, one quad strip per opaque run, extruded to +-thickness/2."""
    half = thickness / 2.0
    prev = []
    for v in range(v0, v1):
        cur = runs(crop[v])
        for a, b in cur:
            corners = [(a, v), (b, v), (b, v + 1), (a, v + 1)]
            for y, order in ((half, (0, 3, 2, 1)), (-half, (0, 1, 2, 3))):
                vs = [bm.verts.new(piece.at(corners[k][0], corners[k][1], y)) for k in order]
                f = bm.faces.new(vs)
                for loop, k in zip(f.loops, order):
                    loop[uvl].uv = piece.uv(corners[k][0] + (0.5 if k in (0, 3) else -0.5), corners[k][1] + 0.5)
            # Run ends, and the top/bottom edges not covered by the neighbouring rows.
            walls = [((a, v), (a, v + 1)), ((b, v + 1), (b, v))]
            nxt = runs(crop[v + 1]) if v + 1 < v1 else []
            for edge_v, neighbours, sign in ((v, prev, 1), (v + 1, nxt, -1)):
                x = a
                for na, nb in sorted(neighbours) + [(b, b)]:
                    lo, hi = max(x, a), min(na, b)
                    if hi > lo:
                        walls.append(((lo, edge_v), (hi, edge_v)) if sign > 0 else ((hi, edge_v), (lo, edge_v)))
                    x = max(x, nb)
            for (ua, va), (ub, vb) in walls:
                quad = [(ua, va, half), (ub, vb, half), (ub, vb, -half), (ua, va, -half)]
                vs = [bm.verts.new(piece.at(q[0], q[1], q[2])) for q in quad]
                try:
                    f = bm.faces.new(vs)
                except ValueError:
                    continue
                for loop, q in zip(f.loops, quad):
                    loop[uvl].uv = piece.uv(min(max(q[0], a + 0.5), b - 0.5), q[1] + (0.5 if q[1] == v else -0.5))
        prev = cur


# ------------------------------------------------------------------ build
def rig_ns():
    ns = {"RUN_BUILD": False, "__name__": "rig"}
    exec(open(os.path.join(HERE, "build_human_rig.py"), encoding="utf-8").read(), ns)
    return ns


def rest_pose():
    for sex in SEXES:
        for pb in bpy.data.objects[f"{sex}_Rig"].pose.bones:
            pb.rotation_euler = (0.0, 0.0, 0.0)
            pb.location = (0.0, 0.0, 0.0)
    bpy.context.view_layer.update()


def build_all():
    rest_pose()
    rig = rig_ns()
    joints = rig["parse_joints"]()
    children = {}
    for t, j in joints.items():
        children.setdefault(j["parent"], []).append(t)
    sprites = read_sprites()
    atlas = load_atlas()
    result = {}
    for ident, plan in ITEMS.items():
        spec = sprites[ident]
        offsets, tex_size = item_texture(ident, spec, atlas)
        mat = material(ident)
        for sex in SEXES:
            limbs = rig["limb_objects"](sex)
            armature = bpy.data.objects[f"{sex}_Rig"]
            parent = bpy.data.collections[f"Outfits_{sex}"]
            cname = f"Outfit_{ident}_{sex}"
            col = bpy.data.collections.get(cname)
            if col is None:
                col = bpy.data.collections.new(cname)
                parent.children.link(col)
            for ob in list(col.objects):
                bpy.data.objects.remove(ob, do_unlink=True)
            tris = 0
            for kind, how in plan.items():
                if kind not in spec:
                    continue
                for side in ("Right", "Left"):
                    limb = side + kind
                    piece = Piece(limbs[limb], spec[kind], offsets[kind], tex_size)
                    bm = bmesh.new()
                    uvl = bm.loops.layers.uv.new("UVMap")
                    crop = spec[kind]["crop"]
                    if how == "lathe":
                        lathe(bm, uvl, piece, crop, 0, piece.sh)
                    elif how == "slab":
                        slab(bm, uvl, piece, crop, 0, piece.sh, piece.depth * 0.8)
                    else:
                        split = int(piece.sh * how[1])
                        lathe(bm, uvl, piece, crop, 0, split)
                        slab(bm, uvl, piece, crop, split, piece.sh, 0.014)
                    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-5)
                    name = f"{sex}_{ident}_{limb}"
                    me = bpy.data.meshes.new(name)
                    bm.to_mesh(me)
                    bm.free()
                    me.materials.append(mat)
                    for p in me.polygons:
                        p.use_smooth = True
                    me.validate()
                    me.update()
                    ob = bpy.data.objects.new(name, me)
                    col.objects.link(ob)
                    ob["item"] = ident
                    ob["limb"] = limb
                    ob["prosthetic"] = 1
                    rig["skin"](ob, limb, armature, limbs, joints, children)
                    ob.hide_set(True)
                    ob.hide_render = True
                    tris += sum(len(p.vertices) - 2 for p in me.polygons)
            result.setdefault(ident, {})[sex] = tris
    return result


RESULT = build_all()
print("PROSTHETICS_RESULT", RESULT)
if EXPORT:
    ns = {"ONLY": {f"Outfit_{i}_{s}" for i in ITEMS for s in SEXES}}
    exec(open(os.path.join(HERE, "export_human_rigged.py"), encoding="utf-8").read(), ns)
    print("PROSTHETICS_EXPORT", ns["EXPORT_RESULT"])
if SAVE:
    bpy.ops.wm.save_mainfile()
    print("PROSTHETICS_SAVED", bpy.data.filepath)
