"""Build the vanilla face accessories (FaceAttachment 1-15) for both heads.

Run inside Blender AFTER build_human_base.py (accessories are parented to the heads):
    exec(open(r"<this file>").read(), {"__name__": "acc"})

Like hair, FaceAttachment wearables inherit the head's 128x128 tile, origin and
scale, so each accessory tile in Human_head_accessories.png lines up pixel for
pixel with the head tile. The sprites are side views of quite different things,
so each gets a 3D treatment that suits it:

* decal   - scars, scrapes, dirt, scabs, tattoos, gauze, band-aids. A copy of the
            head mesh pushed out along its normals, keeping the head's own mirrored
            UVs shifted onto the accessory tile, with ink-free faces trimmed away.
            The marks land exactly where the 2D art puts them, on both sides
            (gauze and band-aids/bruise: left side only, see ONE_SIDED).
* piercing- real metal hoops (and a stud), placed where the sprite blobs are and
            ray-cast onto the head's side surface, mirrored to both ears/nostrils.
* glasses - sunglasses: curved lenses following the face, a top frame bar, a
            bridge and arms running back along the head to hook behind the ears.
* eyepatch- a domed leather patch over the right eye only (a mirrored eyepatch
            would be two) and a strap angled across the forehead and around the
            back of the head.

All placement uses rays against the actual low-poly head mesh, so nothing floats.
Objects: <Sex>_FaceAttachment_<NN> in collection Human_<Sex>_FaceAttachment,
parented to <Sex>_Head, origin on the neck joint. All are hidden by default.
"""
import math
import os

import bmesh
import bpy
import mathutils
import numpy as np

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Characters"
base = {"RUN_BUILD": False, "__name__": "human_base"}
exec(open(os.path.join(HERE, "build_human_base.py"), encoding="utf-8").read(), base)

TILE = 128
SHEET = "Human_head_accessories.png"
ALPHA_CUTOFF = 0.3
# Build style per FaceAttachment number (sheet order).
STYLE = {1: "decal", 2: "decal", 3: "decal", 4: "decal", 5: "decal", 6: "decal",
         7: "decal", 8: "decal", 9: "piercing", 10: "piercing", 11: "piercing",
         12: "glasses", 13: "decal", 14: "decal", 15: "eyepatch"}
DECAL_GAP = {13: 1.0, 14: 0.9}      # display px off the skin; default below
DECAL_GAP_DEFAULT = 0.5
# Injuries (gauze pad, band-aids + bruise) are one-sided: mirrored they sit
# around both eyes and read as goggles / sunglasses. Keep the left (+Y) side,
# the side the 2D sprite shows, like the eyepatch.
ONE_SIDED = {13: 0.3, 14: 0.3}      # minimum normal.y of kept faces
NAMES = {1: "claw scars", 2: "scrapes", 3: "dirt", 4: "scabs", 5: "lotus tattoo",
         6: "tribal tattoo", 7: "swirl tattoo", 8: "teardrop tattoo", 9: "earlobe hoops",
         10: "nostril rings", 11: "ear and nose piercings", 12: "sunglasses",
         13: "gauze pad", 14: "band-aids and bruise", 15: "eyepatch"}


# ------------------------------------------------------------------ materials
def solid_material(name, rgb, metallic=0.0, rough=0.5):
    mat = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    mat.use_nodes = True
    mat.use_backface_culling = False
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


def decal_material(image_path):
    name = "M_FaceAttachment_Decal"
    mat = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    mat.use_nodes = True
    mat.use_backface_culling = False
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = base["load_image"](image_path)
    tex.interpolation = "Closest"
    tex.extension = "CLIP"
    lt = nt.nodes.new("ShaderNodeMath")          # glTF MASK: 1 - (alpha < cutoff)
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
    tex.location, lt.location, inv.location = (-600, 100), (-300, -150), (-120, -150)
    out.location = (300, 0)
    return mat


# ------------------------------------------------------------------ head frame
class HeadFrame:
    """Converts head-sprite display px (x fwd, z up, origin = head sprite
    centre) to head-object metres, and ray-casts onto the head mesh."""

    def __init__(self, sex):
        self.ob = bpy.data.objects[f"{sex}_Head"]
        self.s = self.ob["px_to_m"]
        self.cx, self.cz = self.ob["sprite_centre_px"]
        self.px, self.pz = self.ob["pivot_px"]
        heads = os.path.join(base["CONTENT"], f"Human_{sex.lower()}_heads.png")
        mask, _, _ = base["alpha_of"](heads)
        st, lo, hi, _, _ = base["trace_profile"](mask, (0, 0, TILE, TILE), (0.5, 0.5), 0.5, 40, "z")
        self.zs = np.array(st[::-1])
        self.cs = np.array([(a + b) * 0.5 for a, b in zip(lo, hi)][::-1])
        bpy.context.view_layer.update()

    def m(self, x, y, z):
        return mathutils.Vector(((self.cx + x - self.px) * self.s, y * self.s, (self.cz + z - self.pz) * self.s))

    def centre_x(self, z):
        return float(np.interp(z, self.zs, self.cs))

    def cast(self, origin_px, dir_xyz):
        """Ray from a display-px point along a direction; returns (hit_m, normal) or None."""
        o = self.m(*origin_px)
        d = mathutils.Vector(dir_xyz).normalized()
        ok, loc, nrm, _ = self.ob.ray_cast(o, d)
        return (loc, nrm) if ok else None

    def around(self, phi, z, gap_px):
        """Surface point at height z in direction phi (0 = forward, +pi/2 = left),
        pushed out gap_px along the ray. Returns metres."""
        c = self.centre_x(z)
        dx, dy = math.cos(phi), math.sin(phi)
        hit = self.cast((c + dx * 60, dy * 60, z), (-dx, -dy, 0))
        if hit is None:
            return None
        return hit[0] + mathutils.Vector((dx, dy, 0)) * gap_px * self.s

    def side(self, x, z, gap_px, min_y_px=0.0):
        """Surface point on the left side (+Y) at sprite position (x, z)."""
        hit = self.cast((x, 60, z), (0, -1, 0))
        y = hit[0].y if hit else 0.0
        y = max(y, min_y_px * self.s) + gap_px * self.s
        p = self.m(x, 0, z)
        p.y = y
        return p

    def front(self, y, z, gap_px):
        """Surface point facing forward (+X) at (y, z) display px."""
        hit = self.cast((60, y, z), (-1, 0, 0))
        if hit is None:
            return None
        return hit[0] + mathutils.Vector((gap_px * self.s, 0, 0))


# ------------------------------------------------------------------ mesh helpers
class Builder:
    def __init__(self):
        self.verts, self.faces, self.mats = [], [], []

    def add(self, vs, fs, mat_index):
        o = len(self.verts)
        self.verts.extend(vs)
        for f in fs:
            self.faces.append(tuple(i + o for i in f))
            self.mats.append(mat_index)

    def mirrored(self):
        """Add a copy mirrored across Y (winding flipped)."""
        n = len(self.verts)
        self.verts.extend([mathutils.Vector((v.x, -v.y, v.z)) for v in self.verts])
        nf = len(self.faces)
        for i in range(nf):
            self.faces.append(tuple(n + j for j in reversed(self.faces[i])))
            self.mats.append(self.mats[i])

    def strip(self, top, bottom, mat_index):
        """Quad strip between two equal-length point lists."""
        n = len(top)
        vs = list(top) + list(bottom)
        fs = [(i, i + 1, n + i + 1, n + i) for i in range(n - 1)]
        self.add(vs, fs, mat_index)

    def torus(self, centre, axis, R, r, mat_index, seg=10, side=4):
        axis = axis.normalized()
        u = axis.orthogonal().normalized()
        w = axis.cross(u)
        vs, fs = [], []
        for i in range(seg):
            a = 2 * math.pi * i / seg
            ring_c = centre + (u * math.cos(a) + w * math.sin(a)) * R
            out = (ring_c - centre).normalized()
            for j in range(side):
                b = 2 * math.pi * j / side
                vs.append(ring_c + (out * math.cos(b) + axis * math.sin(b)) * r)
        for i in range(seg):
            for j in range(side):
                a0 = i * side + j
                a1 = i * side + (j + 1) % side
                b0 = ((i + 1) % seg) * side + j
                b1 = ((i + 1) % seg) * side + (j + 1) % side
                fs.append((a0, b0, b1, a1))
        self.add(vs, fs, mat_index)

    def ball(self, centre, r, mat_index, seg=6, rings=4):
        vs = [centre + mathutils.Vector((0, 0, r))]
        for i in range(1, rings):
            t = math.pi * i / rings
            for j in range(seg):
                p = 2 * math.pi * j / seg
                vs.append(centre + mathutils.Vector((math.sin(t) * math.cos(p), math.sin(t) * math.sin(p),
                                                     math.cos(t))) * r)
        vs.append(centre + mathutils.Vector((0, 0, -r)))
        fs = []
        for j in range(seg):
            fs.append((0, 1 + j, 1 + (j + 1) % seg))
        for i in range(rings - 2):
            for j in range(seg):
                a0 = 1 + i * seg + j
                a1 = 1 + i * seg + (j + 1) % seg
                fs.append((a0, a0 + seg, a1 + seg, a1))
        last = len(vs) - 1
        for j in range(seg):
            a0 = 1 + (rings - 2) * seg + j
            a1 = 1 + (rings - 2) * seg + (j + 1) % seg
            fs.append((last, a1, a0))
        self.add(vs, fs, mat_index)

    def to_mesh(self, name, materials):
        me = bpy.data.meshes.get(name)
        if me is not None:
            bpy.data.meshes.remove(me)
        me = bpy.data.meshes.new(name)
        me.from_pydata([tuple(v) for v in self.verts], [], self.faces)
        for m in materials:
            me.materials.append(m)
        for p, mi in zip(me.polygons, self.mats):
            p.material_index = mi
            p.use_smooth = True
        me.validate()
        me.update()
        return me


def blobs(mask):
    """Connected components (8-neighbour) of a boolean tile -> list of (rows, cols)."""
    seen = np.zeros_like(mask, bool)
    out = []
    for y, x in zip(*np.nonzero(mask)):
        if seen[y, x]:
            continue
        stack, pts = [(y, x)], []
        seen[y, x] = True
        while stack:
            cy, cx = stack.pop()
            pts.append((cy, cx))
            for dy in (-1, 0, 1):
                for dx in (-1, 0, 1):
                    ny, nx = cy + dy, cx + dx
                    if 0 <= ny < mask.shape[0] and 0 <= nx < mask.shape[1] and mask[ny, nx] and not seen[ny, nx]:
                        seen[ny, nx] = True
                        stack.append((ny, nx))
        if len(pts) >= 4:
            out.append(np.array(pts))
    return out


def px_to_disp(col, row):
    return (col + 0.5 - TILE / 2) * 0.5, -(row + 0.5 - TILE / 2) * 0.5


# ------------------------------------------------------------------ styles
def build_decal(hf, n, tile_mask, mat):
    tx, ty = (n - 1) % 4, (n - 1) // 4
    gap = DECAL_GAP.get(n, DECAL_GAP_DEFAULT) * hf.s
    bm = bmesh.new()
    bm.from_mesh(hf.ob.data)
    bm.normal_update()
    for v in bm.verts:
        v.co += v.normal * gap
    uvl = bm.loops.layers.uv.active
    du, dv = tx * TILE / 512.0, ty * TILE / 512.0
    for f in bm.faces:
        for l in f.loops:
            l[uvl].uv.x += du
            l[uvl].uv.y -= dv
    # Trim faces with no ink in their UV footprint.
    dead = []
    for f in bm.faces:
        us = [l[uvl].uv.x * 512 - tx * TILE for l in f.loops]
        vs = [(1 - l[uvl].uv.y) * 512 - ty * TILE for l in f.loops]
        c0, c1 = max(int(min(us)) - 1, 0), min(int(max(us)) + 2, TILE)
        r0, r1 = max(int(min(vs)) - 1, 0), min(int(max(vs)) + 2, TILE)
        if not tile_mask[r0:r1, c0:c1].any():
            dead.append(f)
        elif n in ONE_SIDED and f.normal.y < ONE_SIDED[n]:
            dead.append(f)
    bmesh.ops.delete(bm, geom=dead, context="FACES")
    for f in bm.faces:
        f.material_index = 0
        f.smooth = True
    me = bpy.data.meshes.new(f"_tmp_decal_{n}")
    bm.to_mesh(me)
    bm.free()
    me.materials.clear()
    me.materials.append(mat)
    return me


def build_piercing(hf, tile_mask, metal):
    b = Builder()
    for pts in blobs(tile_mask):
        r0, c0 = pts.min(0)
        r1, c1 = pts.max(0)
        w, h = (c1 - c0 + 1) * 0.5, (r1 - r0 + 1) * 0.5          # display px
        x, z = px_to_disp((c0 + c1) / 2, (r0 + r1) / 2)
        nose = x > 10.0
        size = max(w, h)
        if size < 3.2:                                            # stud
            p = hf.side(x, z, 0.4, min_y_px=2.6 if nose else 0.0)
            b.ball(p, 0.75 * hf.s, 0)
            continue
        # Hoops; a tall blob is two rings stacked along the ear.
        count = 2 if h > w * 1.25 else 1
        for k in range(count):
            zk = z + (h * 0.25 * (1 if k == 0 else -1) if count == 2 else 0.0)
            R = (min(w, h) if count == 2 else size) * 0.42
            p = hf.side(x, zk, R * 0.35 + 0.5, min_y_px=2.6 if nose else 0.0)
            b.torus(p, mathutils.Vector((0, 1, 0)), R * hf.s, 0.42 * hf.s, 0)
    b.mirrored()
    return b


def build_glasses(hf, tile_mask, frame_m, lens_m):
    b = Builder()
    cols = np.where(tile_mask.any(axis=0))[0]
    # Lens columns: tall vertical extent; frame bar: the thin strip above.
    lens_cols = [c for c in cols if np.ptp(np.where(tile_mask[:, c])[0]) >= 6]
    lens_back_x = px_to_disp(min(lens_cols), 0)[0]
    top_z = px_to_disp(0, np.where(tile_mask.any(axis=1))[0].min())[1]
    bar_z = top_z - 2.4
    bottoms = {px_to_disp(c, 0)[0]: px_to_disp(0, np.where(tile_mask[:, c])[0].max())[1] for c in lens_cols}
    bx = np.array(sorted(bottoms))
    bz = np.array([bottoms[k] for k in bx])
    zc = (top_z + bz.min()) * 0.5
    # Sweep from the bridge round to where the lens ends in the side view.
    phis = []
    for i in range(0, 80):
        phi = 0.09 + i * 0.02
        p = hf.around(phi, zc, 1.6)
        if p is None:
            break
        x_disp = p.x / hf.s - hf.cx + hf.px
        phis.append((phi, x_disp))
        if x_disp < lens_back_x:
            break
    keep = [ph for ph, _ in phis]
    keep = [keep[int(round(t))] for t in np.linspace(0, len(keep) - 1, 7)]
    tops, mids, lows = [], [], []
    for phi in keep:
        pt = hf.around(phi, top_z, 1.6)
        pm = hf.around(phi, bar_z, 1.6)
        xd = pm.x / hf.s - hf.cx + hf.px
        zb = float(np.interp(xd, bx, bz))
        pl = hf.around(phi, max(zb, bar_z - 9.0), 1.6)
        if pl is None:
            pl = pm
        tops.append(pt), mids.append(pm), lows.append(pl)
    b.strip(tops, mids, 0)            # frame bar
    b.strip(mids, lows, 1)            # lens
    # Arm: from the end of the lens back along the side, hooking behind the ear.
    end_x = px_to_disp(np.where(tile_mask.any(axis=0))[0].min(), 0)[0]
    arm_top, arm_bot = [], []
    xs = np.linspace(lens_back_x, end_x + 2.0, 6)
    for i, x in enumerate(xs):
        t = i / (len(xs) - 1)
        z = (top_z - 1.2) * (1 - t) + 1.2 * t
        arm_top.append(hf.side(x, z + 0.7, 1.2))
        arm_bot.append(hf.side(x, z - 0.7, 1.2))
    hook = [(end_x, -1.0), (end_x + 0.8, -3.0)]
    for x, z in hook:
        arm_top.append(hf.side(x, z + 0.7, 1.2))
        arm_bot.append(hf.side(x, z - 0.7, 1.2))
    b.strip(arm_top, arm_bot, 0)
    b.mirrored()
    # Bridge across the nose between the two inner lens edges.
    t0, m0 = tops[0], mids[0]
    bridge_top = [mathutils.Vector((t0.x, -t0.y, t0.z - 0.4 * hf.s)), t0 + mathutils.Vector((0, 0, -0.4 * hf.s))]
    bridge_bot = [mathutils.Vector((m0.x, -m0.y, m0.z)), m0]
    b.strip(bridge_top, bridge_bot, 0)
    return b


def build_eyepatch(hf, tile_mask, leather):
    b = Builder()
    rows = np.where(tile_mask.any(axis=1))[0]
    # The patch is the dense block at the front of the sprite.
    dense = [c for c in np.where(tile_mask.any(axis=0))[0] if tile_mask[:, c].sum() >= 18]
    pc0, pc1 = min(dense), max(dense)
    prow = np.where(tile_mask[:, pc0:pc1 + 1].any(axis=1))[0]
    _, z_top = px_to_disp(0, prow.min())
    _, z_bot = px_to_disp(0, prow.max())
    pz = (z_top + z_bot) * 0.5
    ry_, rz_ = 5.2, (z_top - z_bot) * 0.5 * 0.85
    py = -6.0                                                     # right eye
    # Dome: rings of points projected onto the face, centre lifted.
    ring_n, seg = 3, 10
    vs = [hf.front(py, pz, 2.2)]
    for i in range(1, ring_n + 1):
        t = i / ring_n
        lift = 0.5 + 1.5 * (1 - t * t)
        for j in range(seg):
            a = 2 * math.pi * j / seg
            vs.append(hf.front(py + ry_ * t * math.cos(a), pz + rz_ * t * math.sin(a), lift))
    fs = [(0, 1 + j, 1 + (j + 1) % seg) for j in range(seg)]
    for i in range(ring_n - 1):
        for j in range(seg):
            a0 = 1 + i * seg + j
            a1 = 1 + i * seg + (j + 1) % seg
            fs.append((a0, a0 + seg, a1 + seg, a1))
    if any(v is None for v in vs):
        raise RuntimeError("eyepatch projection missed the head")
    b.add(vs, fs, 0)                      # winding faces +X (out of the face)
    # Strap: a tilted loop through the patch, around the back at the sprite's
    # strap height, and high over the left temple so it crosses the forehead.
    # Horizontal strap: the thin columns behind the patch (the diagonal strap's
    # columns are taller, so they are left out).
    thin = [c for c in range(pc0) if 0 < tile_mask[:, c].sum() <= 6]
    strap_rows = np.concatenate([np.where(tile_mask[:, c])[0] for c in thin])
    strap_z = px_to_disp(0, float(np.median(strap_rows)))[1]
    P = np.array([[1, 16.0, py, pz], [1, -22.0, 0.0, strap_z], [1, -2.0, 15.0, strap_z + 6.0]])
    a, bx_, by_ = np.linalg.solve(P[:, :3], P[:, 3])
    top, bot = [], []
    for k in range(25):
        phi = -math.pi + 2 * math.pi * k / 24
        z = strap_z
        p = None
        for _ in range(3):
            p = hf.around(phi, z, 0.45)
            if p is None:
                break
            xd = p.x / hf.s - hf.cx + hf.px
            z = a + bx_ * xd + by_ * (p.y / hf.s)
        if p is None:
            continue
        top.append(hf.around(phi, z + 0.8, 0.45))
        bot.append(hf.around(phi, z - 0.8, 0.45))
    b.strip(top, bot, 0)
    return b


# ------------------------------------------------------------------ main
def build_accessories(sex):
    sheet = os.path.join(base["CONTENT"], SHEET)
    mask, iw, ih = base["alpha_of"](sheet)
    hf = HeadFrame(sex)
    decal = decal_material(sheet)
    metal = solid_material("M_FaceAttachment_Metal", (0.78, 0.78, 0.8), metallic=1.0, rough=0.3)
    frame = solid_material("M_FaceAttachment_Frame", (0.015, 0.015, 0.017), rough=0.35)
    lens = solid_material("M_FaceAttachment_Lens", (0.006, 0.007, 0.01), rough=0.06)
    leather = solid_material("M_FaceAttachment_Leather", (0.02, 0.018, 0.016), rough=0.55)

    col = base["get_collection"](f"Human_{sex}_FaceAttachment")
    for ob in list(col.objects):
        bpy.data.objects.remove(ob, do_unlink=True)

    made = []
    for n in range(1, 16):
        tx, ty = (n - 1) % 4, (n - 1) // 4
        tile = mask[ty * TILE:(ty + 1) * TILE, tx * TILE:(tx + 1) * TILE]
        style = STYLE[n]
        name = f"{sex}_FaceAttachment_{n:02d}"
        old = bpy.data.meshes.get(name)
        if old is not None:
            bpy.data.meshes.remove(old)
        if style == "decal":
            me = build_decal(hf, n, tile, decal)
            me.name = name
        elif style == "piercing":
            me = build_piercing(hf, tile, metal).to_mesh(name, [metal])
        elif style == "glasses":
            me = build_glasses(hf, tile, frame, lens).to_mesh(name, [frame, lens])
        else:
            me = build_eyepatch(hf, tile, leather).to_mesh(name, [leather])
        ob = bpy.data.objects.new(name, me)
        col.objects.link(ob)
        ob.parent = hf.ob
        ob.matrix_parent_inverse.identity()
        ob.location = (0.0, 0.0, 0.0)
        ob["wearable_type"] = "FaceAttachment"
        ob["wearable_name"] = f"FaceAttachment {n}"
        ob["description"] = NAMES[n]
        ob["build_style"] = style
        ob["sheet_index"] = [tx, ty]
        ob["sprite_rect"] = [float(tx * TILE), float(ty * TILE), float(TILE), float(TILE)]
        ob["attach_limb"] = "Head"
        ob["mirrored"] = style != "eyepatch" and n not in ONE_SIDED
        ob.hide_set(True)
        ob.hide_render = True
        made.append((name, style, len(me.polygons)))
    return made


if globals().get("RUN_BUILD", True):
    ACC_RESULT = {sex: build_accessories(sex) for sex in ("Male", "Female")}
