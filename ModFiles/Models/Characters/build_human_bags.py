"""Build the Bag-slot wearables (toolbelt, backpack, bandolier vest) as rigged
low-poly pieces worn on the human body.

Run headless on HumanBase.blend after build_bag_textures.py (system Python):
    blender -b HumanBase.blend --factory-startup --python build_human_bags.py -- [--save] [--export]
or inside Blender after build_human_rig.py:
    exec(open(r"<this file>").read(), {"__name__": "bags"})
Optional namespace keys: ONLY = {"toolbelt", ...}, SAVE = True, EXPORT = True.

build_human_outfits.py skips Bag-slot gear, because a strap, pouch or pack is
not a re-traced limb sprite. These pieces are modelled instead, fitted to the
body by ray casts against the rest-pose Torso and Waist meshes, and placed
where the game draws the sprite (Wearable on limb="Torso" with
inherittexturescale: one sprite px = one body-sheet px = px_to_m metres, the
sprite origin on the torso sprite centre). Each item is textured from its own
sprite crop, Textures/Bag_<id>.png, which has a strip of plain webbing below
the crop for belts and straps.

* toolbelt  - belt on the hips with a big pouch on each hip and a small pouch in
              front and behind each, from the three pouches in the sprite.
              Skinned to Waist so it follows the pelvis.
* backpack  - rounded pack on the back, conformed to the back, with a carry
              handle and two shoulder straps that come back under the arms.
              Skinned to Torso.
* bandolier - the security vest the sprite shows: a full wrap over the belly,
              front and back panels to the chest, shoulder straps, and three
              rows of pouches across the front. Skinned to Torso.

Objects: <Sex>_<id>_<Part> in Outfits_<Sex>/Outfit_<id>_<Sex>, parented to the
rig with the same Armature setup as every other worn piece, so
export_human_rigged.py writes Outfits/Outfit_<id>_<Sex>.glb and the game picks
it up when the item is equipped (CharacterModels.ItemModel).
"""
import math
import os
import sys

import bmesh
import bpy
from mathutils import Vector
from mathutils.bvhtree import BVHTree

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Characters"
SEXES = ("Male", "Female")
_argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
ONLY = globals().get("ONLY")
SAVE = globals().get("SAVE", "--save" in _argv)
EXPORT = globals().get("EXPORT", "--export" in _argv)

GAP = 0.006          # m between the clothed surface and the worn piece
UP = Vector((0.0, 0.0, 1.0))

# sprite data from the <Wearable><sprite> of each item: SourceRect size and origin
SPRITES = {
    "toolbelt": dict(size=(112, 54), origin=(0.5, -0.2), limb="Waist"),
    "backpack": dict(size=(68, 110), origin=(1.1, 0.5), limb="Torso"),
    "bandolier": dict(size=(75, 97), origin=(0.45, 0.6), limb="Torso"),
}
WEBBING_H = 16


# ------------------------------------------------------------------ helpers
def rig_ns():
    ns = {"RUN_BUILD": False, "__name__": "rig"}
    exec(open(os.path.join(HERE, "build_human_rig.py"), encoding="utf-8").read(), ns)
    return ns


def rest_pose():
    for sex in SEXES:
        rig = bpy.data.objects[f"{sex}_Rig"]
        for pb in rig.pose.bones:
            pb.rotation_euler = (0.0, 0.0, 0.0)
            pb.location = (0.0, 0.0, 0.0)
    bpy.context.view_layer.update()


def work_collection():
    col = bpy.data.collections.get("_BagWork")
    if col is None:
        col = bpy.data.collections.new("_BagWork")
        bpy.context.scene.collection.children.link(col)
    return col


def _bvh(objects):
    dg = bpy.context.evaluated_depsgraph_get()
    verts, polys = [], []
    for o in objects:
        e = o.evaluated_get(dg)
        me = e.to_mesh()
        off = len(verts)
        verts += [o.matrix_world @ v.co for v in me.vertices]
        polys += [[off + i for i in p.vertices] for p in me.polygons]
        e.to_mesh_clear()
    return BVHTree.FromPolygons(verts, polys) if polys else None


class _Layers:
    """Ray casts against the bare body and against every ordinary outfit; a hit is
    the CLOTHED_PERCENTILE outermost of them, so the piece sits over most clothes."""

    def __init__(self, body, clothes):
        self.body, self.clothes = body, clothes

    def ray_cast(self, origin, direction, distance):
        hit, nrm, _, _ = self.body.ray_cast(origin, direction, distance)
        if hit is None:
            return None, None, None, None
        base = (hit - origin).length                     # distance from the ray origin; smaller = further out
        dists = []
        for b in self.clothes:
            h = b.ray_cast(origin, direction, distance)[0]
            dists.append(min((h - origin).length, base) if h is not None else base)
        dists.sort(reverse=True)                         # from closest to the skin outwards
        k = min(int(len(dists) * CLOTHED_PERCENTILE), len(dists) - 1) if dists else 0
        d = dists[k] if dists else base
        return origin + direction * d, nrm, None, None


# Outfits that are armour shells, not clothes: a bag fitted over them would float on everyone else.
NOT_CLOTHES = {"exosuit", "clownexosuit", "mudraptorshell"}
CLOTHED_PERCENTILE = 0.8


class Body:
    """Ray casts against one sex's rest-pose Torso + Waist, worn over typical clothing."""

    def __init__(self, sex):
        torso_waist = ("Torso", "Waist")
        body = _bvh([o for o in bpy.data.collections[f"Human_{sex}"].objects
                     if o.type == "MESH" and o.get("limb_type") in torso_waist])
        clothes = []
        for col in bpy.data.collections[f"Outfits_{sex}"].children:
            obs = [o for o in col.objects if o.type == "MESH" and o.get("limb") in torso_waist
                   and o.get("item") not in NOT_CLOTHES and o.get("slots") != "Bag"]
            b = _bvh(obs)
            if b is not None:
                clothes.append(b)
        self.bvh = _Layers(body, clothes)
        torso = bpy.data.objects[f"{sex}_Torso"]
        self.T = torso.matrix_world.translation.copy()       # torso sprite centre
        self.s = torso["px_to_m"]
        left = bpy.data.objects[f"{sex}_LeftArm"].matrix_world.translation
        self.left = 1.0 if left.y > self.T.y else -1.0       # +Y side the left arm is on

    def radius(self, theta, z):
        """Distance from the torso axis to the skin at angle theta (0 = front, +90 = left)."""
        d = Vector((math.cos(theta), self.left * math.sin(theta), 0.0))
        for dz in (0.0, 0.01, -0.01, 0.02, -0.02, 0.04, -0.04):
            c = Vector((self.T.x, self.T.y, z + dz))
            hit = self.bvh.ray_cast(c + d * 0.6, -d, 0.6)[0]
            if hit is not None:
                return (hit - c).length
        return 0.08

    def dir(self, theta):
        return Vector((math.cos(theta), self.left * math.sin(theta), 0.0))

    def back_x(self, y, z, fallback):
        """X of the back surface at (y, z) seen from behind."""
        hit = self.bvh.ray_cast(Vector((self.T.x - 1.0, y, z)), Vector((1.0, 0.0, 0.0)), 1.0)[0]
        return hit.x if hit is not None else fallback

    def arc(self, y, centre_z, phi):
        """Skin point and outward normal in the X/Z plane at side offset y; phi 0 = front, 90 = up."""
        d = Vector((math.cos(phi), 0.0, math.sin(phi)))
        c = Vector((self.T.x, y, centre_z))
        hit, nrm, _, _ = self.bvh.ray_cast(c + d * 0.6, -d, 0.6)
        if hit is None:
            return c + d * 0.08, d
        return hit, d

    def px(self, item, u, v):
        """Sprite pixel (u right, v down) of an item -> world (x, z) where the game draws it."""
        w, h = SPRITES[item]["size"]
        ox, oy = SPRITES[item]["origin"]
        return self.T.x + (u - ox * w) * self.s, self.T.z - (v - oy * h) * self.s

    def to_px(self, item, x, z):
        w, h = SPRITES[item]["size"]
        ox, oy = SPRITES[item]["origin"]
        return ox * w + (x - self.T.x) / self.s, oy * h - (z - self.T.z) / self.s


def bag_material(item):
    name = f"M_Bag_{item}"
    mat = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    tex = nt.nodes.new("ShaderNodeTexImage")
    path = os.path.join(HERE, "Textures", f"Bag_{item}.png")
    img = bpy.data.images.load(path, check_existing=True)
    img.reload()
    tex.image = img
    tex.interpolation = "Closest"
    tex.extension = "EXTEND"
    bsdf.inputs["Roughness"].default_value = 0.85
    nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    out.location, bsdf.location, tex.location = (300, 0), (0, 0), (-350, 0)
    return mat, img.size[0], img.size[1]


class Builder:
    """Collects the parts of one item for one sex."""

    def __init__(self, sex, item, body):
        self.sex, self.item, self.body = sex, item, body
        self.mat, self.W, self.H = bag_material(item)
        self.webbing_y = SPRITES[item]["size"][1]
        self.objects = []

    def uv(self, u, v):
        return (u / self.W, 1.0 - v / self.H)

    def web_uv(self, along, across):
        """along 0..1 down the strap, across 0..1 over its width -> webbing strip."""
        return self.uv(1.0 + along * (self.W - 2.0), self.webbing_y + 1.0 + across * (WEBBING_H - 2.0))

    def emit(self, part, bm, solidify=0.0, subsurf=0, uv_fn=None):
        name = f"{self.sex}_{self.item}_{part}"
        old = bpy.data.objects.get(name)
        if old is not None:
            bpy.data.objects.remove(old, do_unlink=True)
        me = bpy.data.meshes.new(name)
        bm.to_mesh(me)
        bm.free()
        ob = bpy.data.objects.new(name, me)
        work_collection().objects.link(ob)
        if solidify or subsurf:
            if subsurf:
                m = ob.modifiers.new("Sub", "SUBSURF")
                m.levels = m.render_levels = subsurf
            if solidify:
                m = ob.modifiers.new("Solid", "SOLIDIFY")
                m.thickness, m.offset, m.use_even_offset, m.use_rim = solidify, 1.0, True, True
            bpy.context.view_layer.update()
            dg = bpy.context.evaluated_depsgraph_get()
            baked = bpy.data.meshes.new_from_object(ob.evaluated_get(dg))
            ob.modifiers.clear()
            ob.data = baked
            bpy.data.meshes.remove(me)
            baked.name = name
            me = baked
        if uv_fn is not None:
            uvl = me.uv_layers.active or me.uv_layers.new(name="UVMap")
            for p in me.polygons:
                for li in p.loop_indices:
                    co = me.vertices[me.loops[li].vertex_index].co
                    uvl.data[li].uv = self.uv(*uv_fn(co, p.normal))
        me.materials.clear()
        me.materials.append(self.mat)
        for p in me.polygons:
            p.use_smooth = False
        me.validate()
        me.update()
        ob["item"] = self.item
        ob["limb"] = SPRITES[self.item]["limb"]
        ob["attach_limb"] = SPRITES[self.item]["limb"]
        ob["hide_limb"] = False
        ob["hide_other_wearables"] = False
        ob["hides_head"] = False
        ob["slots"] = "Bag"
        ob["source_texture"] = f"Textures/Bag_{self.item}.png"
        ob["build_style"] = "bag_" + part.lower()
        self.objects.append(ob)
        return ob

    # -------------------------------------------------------------- primitives
    def ring(self, part, zs, thetas, radius_add, closed, uv_fn, keep=None, solidify=0.0, smooth=True):
        """Surface around the torso: rows zs, columns thetas, at skin radius + radius_add."""
        body = self.body
        bm = bmesh.new()
        uvl = bm.loops.layers.uv.new("UVMap")
        grid = []
        for z in zs:
            rs = [body.radius(t, z) for t in thetas]
            if smooth:
                n = len(rs)
                rs = [(rs[(i - 1) % n if closed else max(i - 1, 0)] + 2 * rs[i] +
                       rs[(i + 1) % n if closed else min(i + 1, n - 1)]) / 4 for i in range(n)]
            row = []
            for t, r in zip(thetas, rs):
                d = body.dir(t)
                row.append(bm.verts.new(Vector((body.T.x, body.T.y, z)) + d * (r + radius_add)))
            grid.append(row)
        ncol = len(thetas) if closed else len(thetas) - 1
        for j in range(len(zs) - 1):
            for i in range(ncol):
                i2 = (i + 1) % len(thetas)
                tm, zm = (thetas[i] + (thetas[i2] if i2 else thetas[i] + (thetas[1] - thetas[0]))) / 2, (zs[j] + zs[j + 1]) / 2
                if keep is not None and not keep(tm, zm):
                    continue
                vs = [grid[j][i], grid[j][i2], grid[j + 1][i2], grid[j + 1][i]]
                if body.left < 0:
                    vs.reverse()
                f = bm.faces.new(vs)
                f.normal_update()
                for loop in f.loops:
                    loop[uvl].uv = self.uv(*uv_fn(loop.vert.co, f))
        bm.normal_update()
        loose = [v for v in bm.verts if not v.link_faces]
        bmesh.ops.delete(bm, geom=loose, context="VERTS")
        return self.emit(part, bm, solidify=solidify)

    def ribbon(self, part, points, normals, width, thickness):
        """Strap along points (already offset off the skin), lying flat on normals."""
        bm = bmesh.new()
        uvl = bm.loops.layers.uv.new("UVMap")
        n = len(points)
        lengths = [0.0]
        for a, b in zip(points, points[1:]):
            lengths.append(lengths[-1] + (b - a).length)
        total = lengths[-1] or 1.0
        rows = []
        for i, (p, nrm) in enumerate(zip(points, normals)):
            t = (points[min(i + 1, n - 1)] - points[max(i - 1, 0)]).normalized()
            b = t.cross(nrm).normalized()
            rows.append((bm.verts.new(p - b * width / 2), bm.verts.new(p + b * width / 2)))
        for i in range(n - 1):
            f = bm.faces.new([rows[i][0], rows[i][1], rows[i + 1][1], rows[i + 1][0]])
            for loop, (al, ac) in zip(f.loops, ((i, 0), (i, 1), (i + 1, 1), (i + 1, 0))):
                loop[uvl].uv = self.web_uv(lengths[al] / total, ac)
        bm.normal_update()
        return self.emit(part, bm, solidify=thickness)

    def box(self, part, centre, n, w, h, d, rect, flap=True):
        """Pouch: inner face centred on `centre` facing n, w along the belt, h up, d out.
        rect = (u0, v0, u1, v1) sprite px of the pouch's front."""
        t = UP.cross(n).normalized()
        bm = bmesh.new()
        uvl = bm.loops.layers.uv.new("UVMap")
        u0, v0, u1, v1 = rect
        e = 2.5                                                   # px edge strip for sides

        def quad(corners, uvs):
            vs = [bm.verts.new(c) for c in corners]
            f = bm.faces.new(vs)
            for loop, uv in zip(f.loops, uvs):
                loop[uvl].uv = self.uv(*uv)

        def add_box(c, ww, hh, dd, r):
            a0, b0, a1, b1 = r

            def P(it, iu, io):
                return c + t * (it * ww / 2) + UP * (iu * hh / 2) + n * (io * dd)
            quad([P(-1, -1, 1), P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1)],            # outer
                 [(a0, b1), (a1, b1), (a1, b0), (a0, b0)])
            quad([P(-1, 1, 0), P(1, 1, 0), P(1, -1, 0), P(-1, -1, 0)],            # inner
                 [(a0, b0), (a1, b0), (a1, b1), (a0, b1)])
            quad([P(1, -1, 1), P(1, -1, 0), P(1, 1, 0), P(1, 1, 1)],              # +t side
                 [(a1 - e, b1), (a1, b1), (a1, b0), (a1 - e, b0)])
            quad([P(-1, -1, 0), P(-1, -1, 1), P(-1, 1, 1), P(-1, 1, 0)],          # -t side
                 [(a0, b1), (a0 + e, b1), (a0 + e, b0), (a0, b0)])
            quad([P(-1, 1, 1), P(1, 1, 1), P(1, 1, 0), P(-1, 1, 0)],              # top
                 [(a0, b0 + e), (a1, b0 + e), (a1, b0), (a0, b0)])
            quad([P(-1, -1, 0), P(1, -1, 0), P(1, -1, 1), P(-1, -1, 1)],          # bottom
                 [(a0, b1), (a1, b1), (a1, b1 - e), (a0, b1 - e)])

        add_box(centre, w, h, d, rect)
        if flap:                                                  # lid over the top 35 %
            fh = h * 0.35
            add_box(centre + UP * (h / 2 - fh / 2 + 0.004) + n * (d - 0.002), w + 0.008, fh + 0.008, 0.008,
                    (u0, v0, u1, v0 + (v1 - v0) * 0.35))
        bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-6)
        bm.normal_update()
        return self.emit(part, bm)


# ------------------------------------------------------------------ items
def build_toolbelt(b):
    body = b.body
    item = "toolbelt"
    _, z_sprite_top = body.px(item, 0, 9)                    # top of the pouches in the sprite
    band_top = z_sprite_top - 0.035
    band_h = 0.05
    zs = [band_top - band_h, band_top - band_h / 2, band_top]
    thetas = [2 * math.pi * i / 40 for i in range(40)]
    wy = b.webbing_y
    W = b.W

    def band_uv(co, f):
        a = (math.atan2((co.y - body.T.y) * body.left, co.x - body.T.x) / (2 * math.pi)) % 1.0
        return 1.0 + a * (W - 2.0), wy + 1.0 + (band_top - co.z) / band_h * (WEBBING_H - 2.0)
    b.ring("Belt", zs, thetas, GAP, True, band_uv, solidify=0.008)

    # buckle in front
    zc = band_top - band_h / 2
    r0 = body.radius(0.0, zc) + GAP + 0.008
    b.box("Buckle", Vector((body.T.x, body.T.y, zc)) + body.dir(0.0) * r0, body.dir(0.0),
          0.06, 0.042, 0.012, (40, 9, 74, 14), flap=False)

    # pouches hang from the belt; sprite rects: back small, big, front small
    pouches = [("Big", 90, 0.15, 0.16, 0.06, (36, 9, 78, 48)),
               ("Front", 38, 0.07, 0.12, 0.045, (80, 9, 98, 48)),
               ("Back", 142, 0.07, 0.12, 0.045, (16, 9, 34, 48))]
    for side, sgn in (("R", -1), ("L", 1)):
        for name, deg, w, h, d, rect in pouches:
            th = math.radians(sgn * deg)
            ztop = band_top + 0.005
            zc = ztop - h / 2
            r = max(body.radius(th + k * w / 0.25 * 0.5, z) for k in (-1, 0, 1)
                    for z in (ztop, zc, ztop - h)) + GAP + 0.01
            n = body.dir(th)
            b.box(f"Pouch{name}{side}", Vector((body.T.x, body.T.y, zc)) + n * r, n, w, h, d, rect)


def build_backpack(b):
    body = b.body
    item = "backpack"
    T, s = body.T, body.s
    _, z_top = body.px(item, 0, 10)
    _, z_bot = body.px(item, 0, 108)
    x_out_sprite, _ = body.px(item, 4, 0)
    zc, hh = (z_top + z_bot) / 2, (z_top - z_bot) / 2
    back_ref = T.x - body.radius(math.pi, zc)
    inner_fallback = back_ref - GAP

    def width(z):
        k = (z - z_bot) / (z_top - z_bot)
        return 0.30 - 0.04 * max(0.0, k - 0.5) * 2

    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=2.0)
    bmesh.ops.subdivide_edges(bm, edges=bm.edges[:], cuts=3, use_grid_fill=True)
    inner_min = min(body.back_x(T.y + a * 0.13, zc + c * hh * 0.9, inner_fallback) for a in (-1, 0, 1) for c in (-1, 0, 1))
    x_flat = max(x_out_sprite + 0.03, inner_min - 0.20)
    for v in bm.verts:
        a, c, depth = v.co.y, v.co.z, v.co.x                  # cube: y across, z up, x depth (+1 = against back)
        z = zc + c * hh
        y = T.y + a * width(z) / 2
        inner = min(body.back_x(y, z, inner_fallback) - GAP, T.x - 0.06)   # follow the back
        bulge = 0.03 * max(0.0, 1 - abs(a) ** 4) * max(0.0, 1 - abs(c) ** 4)
        outer = x_flat - bulge
        k = (1.0 - depth) / 2.0                              # 0 inner .. 1 outer
        v.co = Vector((inner + (outer - inner) * k, y, z))
    bm.normal_update()

    W = b.W

    def pack_uv(co, nrm):
        u_side, v_side = body.to_px(item, co.x, co.z)
        v_side = min(max(v_side, 10.0), 107.0)
        across = 0.5 + (co.y - T.y) / 0.30 * body.left
        if abs(nrm.x) >= max(abs(nrm.y), abs(nrm.z)):      # outer / inner face: the sprite's camo front
            return 4.0 + across * 40.0, v_side
        if abs(nrm.y) >= abs(nrm.z):                       # sides: the sprite as drawn
            return min(max(u_side, 1.0), 63.0), v_side
        return min(max(u_side, 1.0), 63.0), (11.0 + across * 3) if nrm.z > 0 else (104.0 + across * 3)
    b.emit("Pack", bm, subsurf=1, uv_fn=pack_uv)

    # carry handle on top, toward the outer side like the sprite's loop
    hx, _ = body.px(item, 23, 0)
    hx = max(hx, x_flat + 0.05)
    pts, nrms = [], []
    for i in range(9):
        a = math.pi * i / 8
        d = Vector((math.cos(a), 0.0, math.sin(a)))
        pts.append(Vector((hx, T.y, z_top - 0.01)) + d * 0.035)
        nrms.append(d)
    b.ribbon("Handle", pts, nrms, 0.022, 0.006)

    # shoulder straps: from the pack top over the shoulder, down the chest,
    # then back round under the arm to the bottom of the pack
    for side, sgn in (("R", -1), ("L", 1)):
        y = T.y + body.left * sgn * 0.075
        pts, nrms = [], []
        centre_z = 1.33 + (T.z - 1.2557)
        for i in range(17):
            phi = math.radians(165 - i * (165 + 55) / 16)
            p, d = body.arc(y, centre_z, phi)
            pts.append(p + d * (GAP + 0.004))
            nrms.append(d)
        b.ribbon(f"Strap{side}", pts, nrms, 0.045, 0.007)
        front_end = pts[-1]
        th0 = math.atan2((front_end.y - T.y) * body.left, front_end.x - T.x)
        pts, nrms = [], []
        for i in range(11):
            k = i / 10
            th = th0 + (sgn * math.radians(150) - th0) * k
            z = front_end.z + (z_bot + 0.08 - front_end.z) * k
            d = body.dir(th)
            r = body.radius(th, z) + GAP + 0.004
            pts.append(Vector((T.x, T.y, z)) + d * r)
            nrms.append(d)
        b.ribbon(f"StrapLow{side}", pts, nrms, 0.035, 0.006)


def build_bandolier(b):
    body = b.body
    item = "bandolier"
    T = body.T
    _, z_bot = body.px(item, 0, 92)
    _, z_mid = body.px(item, 0, 57)                   # top of the full wrap in the sprite
    z_top = z_mid + 0.15
    rows = 9
    zs = [z_bot + (z_top - z_bot) * i / rows for i in range(rows + 1)]
    zs = sorted(set(zs + [z_mid]))
    thetas = [2 * math.pi * i / 40 - math.pi for i in range(40)]

    def keep(th, z):
        if z <= z_mid + 1e-4:
            return True
        a = abs(math.degrees(th))
        narrow = 50 - 15 * (z - z_mid) / (z_top - z_mid)  # panels narrow towards the shoulders
        return a <= narrow or a >= 180 - narrow

    def vest_uv(co, f):
        u_side, v_raw = body.to_px(item, co.x, co.z)
        v = v_raw if v_raw >= 60 else 60 + (60 - v_raw) * 0.4
        n = f.normal
        if abs(n.y) > abs(n.x):
            return min(max(u_side, 3.0), 72.0), v
        return min(max(37.0 + (co.y - T.y) / body.s * 0.8 * body.left, 3.0), 72.0), v
    b.ring("Vest", zs, thetas, GAP, True, vest_uv, keep=keep, solidify=0.012)

    # shoulder straps joining the front and back panels
    for side, sgn in (("R", -1), ("L", 1)):
        y = T.y + body.left * sgn * 0.085
        pts, nrms = [], []
        centre_z = z_top - 0.06
        for i in range(13):
            phi = math.radians(30 + i * 120 / 12)
            p, d = body.arc(y, centre_z, phi)
            pts.append(p + d * (GAP + 0.003))
            nrms.append(d)
        b.ribbon(f"Shoulder{side}", pts, nrms, 0.06, 0.012)

    # three rows of pouches across the front (the sprite's pouch stack)
    off = GAP + 0.012 + 0.002
    lo, hi = z_bot + 0.02, z_mid - 0.025
    rh = (hi - lo) / 3
    th_front = [math.radians(-45 + 90 * i / 12) for i in range(13)]
    for k in range(3):
        z0, z1 = lo + k * rh + 0.004, lo + (k + 1) * rh - 0.004
        vb = 90 - k * 9

        def pouch_uv(co, f, z0=z0, z1=z1, vb=vb):
            th = math.atan2((co.y - T.y) * body.left, co.x - T.x)
            return 8.0 + (math.degrees(th) + 45) / 90 * 58, vb - (co.z - z0) / (z1 - z0) * 8
        b.ring(f"Pouches{k}", [z0, (z0 + z1) / 2, z1], th_front, off, False, pouch_uv, solidify=0.028)


BUILDERS = {"toolbelt": build_toolbelt, "backpack": build_backpack, "bandolier": build_bandolier}


# ------------------------------------------------------------------ main
def build_all():
    rest_pose()
    rig = rig_ns()
    joints = rig["parse_joints"]()
    children = {}
    for t, j in joints.items():
        children.setdefault(j["parent"], []).append(t)
    result = {}
    for sex in SEXES:
        body = Body(sex)
        limbs = rig["limb_objects"](sex)
        parent = bpy.data.collections[f"Outfits_{sex}"]
        armature = bpy.data.objects[f"{sex}_Rig"]
        for item, fn in BUILDERS.items():
            if ONLY and item not in ONLY:
                continue
            cname = f"Outfit_{item}_{sex}"
            col = bpy.data.collections.get(cname)
            if col is None:
                col = bpy.data.collections.new(cname)
                parent.children.link(col)
            for ob in list(col.objects):
                bpy.data.objects.remove(ob, do_unlink=True)
            b = Builder(sex, item, body)
            fn(b)
            tris = 0
            for ob in b.objects:
                work_collection().objects.unlink(ob)
                col.objects.link(ob)
                rig["skin"](ob, ob["limb"], armature, limbs, joints, children)
                ob.hide_set(True)
                ob.hide_render = True
                tris += sum(len(p.vertices) - 2 for p in ob.data.polygons)
            result.setdefault(item, {})[sex] = dict(parts=len(b.objects), tris=tris)
    wc = bpy.data.collections.get("_BagWork")
    if wc is not None:
        bpy.data.collections.remove(wc)
    return result


if globals().get("RUN_BUILD", True):
    BAGS_RESULT = build_all()
    print("BAGS_RESULT", BAGS_RESULT)
    if EXPORT:
        ns = {"ONLY": {f"Outfit_{i}_{s}" for i in BUILDERS if not ONLY or i in ONLY for s in SEXES}}
        exec(open(os.path.join(HERE, "export_human_rigged.py"), encoding="utf-8").read(), ns)
        print("BAGS_EXPORT", ns["EXPORT_RESULT"])
    if SAVE:
        bpy.ops.wm.save_mainfile()
        print("BAGS_SAVED", bpy.data.filepath)
