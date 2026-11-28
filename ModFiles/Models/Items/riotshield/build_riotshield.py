"""Riot shield (riotshield): curved panel, rear frame with a hooked top, D-ring grip.

Run headless:
    blender -b --factory-startup --python-exit-code 1 --python build_riotshield.py
Writes riotshield.glb (one mesh, one embedded texture) and riotshield.blend next to this file.

The stock sprite (riotgear.png 31,54,27,147) is a side view: the panel's front edge
on the right, the black handle frame behind it, the grip loop sticking out at the
back. The model keeps those proportions in sprite pixels (1 px = 1 cm), so the
game's fit to the sprite footprint (Rendering/ItemModels.cs) scales it evenly:
item +X = the sprite's right (the shield's front), +Y up, +Z the panel's width.
The front artwork is drawn here (the sprite only shows the edge), in the
sprite's panel grey, frame black and lamp yellow. The panel texels are
semi-transparent (PANEL_ALPHA); the game draws those triangles with the glass
(ItemMesh.GlassFrom) and the frame and grip solid.
"""
import math
import os

import bmesh
import bpy
import numpy as np
from mathutils import Vector

HERE = os.path.dirname(os.path.abspath(__file__))
PX = 0.01                      # metres per sprite pixel
H_PX = 147
WIDTH = 0.56                   # panel width (Z)
SAG = 0.12                     # curvature depth from centre to the side edges (sprite: 12 px)
THICK = 0.012
PANEL = (186, 186, 186)
DARK = (21, 21, 20)
LAMP = (190, 176, 90)
TEX_W, TEX_H = 128, 256
PANEL_ALPHA = 0.45             # the panel is see-through; the frame and grip are solid
RIM_ALPHA = 0.75
U_FRONT, U_BACK, U_RIM, U_DARK = (0.0, 0.75), (0.75, 0.84), (0.84, 0.92), (0.92, 1.0)

# front edge of the panel per sprite row (from the sprite's rightmost opaque pixel)
FRONT = [(4, 15.5), (8, 18.5), (12, 20.5), (16, 22.5), (20, 24.5), (24, 25.5), (140, 25.5), (146, 25.0)]


def front_px(row):
    rows, xs = zip(*FRONT)
    return float(np.interp(row, rows, xs))


def to_world(x_px, row, z):
    """Item space (x forward, y up, z width) in Blender axes (glTF Y-up export: Blender Z up, -Y = +Z)."""
    return Vector((x_px * PX, -z, (H_PX - row) * PX))


# ------------------------------------------------------------------ texture
def make_texture():
    rng = np.random.default_rng(3)
    img = np.zeros((TEX_H, TEX_W, 3), np.float32)
    fw = int(TEX_W * U_FRONT[1])
    yy = np.linspace(0, 1, TEX_H)[:, None]
    shade = (1.02 - 0.10 * yy)[:, :, None]                            # slightly darker at the bottom
    front = np.broadcast_to(np.array(PANEL, np.float32), (TEX_H, fw, 3)) * shade
    front = front * rng.uniform(0.97, 1.03, (TEX_H, fw, 1))
    b = 5                                                              # darker rim band
    front[:b] *= 0.62
    front[-b:] *= 0.62
    front[:, :b] *= 0.62
    front[:, -b:] *= 0.62
    vt = int(TEX_H * 0.17)                                             # view slot near the top
    front[vt:vt + 12, 14:fw - 14] = np.array(DARK, np.float32) * 2.2
    front[vt + 1:vt + 3, 16:fw - 16] = 120                             # glint
    st = int(TEX_H * 0.58)                                             # hazard band
    for x in range(8, fw - 8):
        for y in range(st, st + 10):
            front[y, x] = LAMP if ((x + y) // 6) % 2 == 0 else np.array(DARK, np.float32) * 1.5
    for lx in (fw // 2 - 14, fw // 2 + 8):                             # two small lamps (the sprite's yellow dots)
        front[int(TEX_H * 0.44):int(TEX_H * 0.44) + 5, lx:lx + 6] = LAMP
    for k in range(4):                                                 # stencil tick marks down the middle
        y = int(TEX_H * (0.66 + 0.07 * k))
        front[y:y + 2, fw // 2 - 3:fw // 2 + 3] *= 0.55
    img[:, :fw] = front
    u0, u1 = (int(TEX_W * a) for a in U_BACK)
    img[:, u0:u1] = np.array(PANEL, np.float32) * 0.72
    u0, u1 = (int(TEX_W * a) for a in U_RIM)
    img[:, u0:u1] = np.array(PANEL, np.float32) * 0.55
    u0, u1 = (int(TEX_W * a) for a in U_DARK)
    img[:, u0:u1] = np.array(DARK, np.float32) * rng.uniform(1.0, 1.6, (TEX_H, u1 - u0, 1))
    img = np.clip(img, 0, 255) / 255.0
    alpha = np.ones((TEX_H, TEX_W, 1), np.float32)                     # see-through polycarbonate panel
    alpha[:, :fw] = PANEL_ALPHA
    alpha[:b, :fw] = alpha[-b:, :fw] = RIM_ALPHA                      # the darker rim band reads as an edge
    alpha[:, :b] = alpha[:, fw - b:fw] = RIM_ALPHA
    alpha[st:st + 10, 8:fw - 8] = 0.92                                 # painted hazard band and lamps stay solid
    for lx in (fw // 2 - 14, fw // 2 + 8):
        alpha[int(TEX_H * 0.44):int(TEX_H * 0.44) + 5, lx:lx + 6] = 0.95
    for band, a in ((U_BACK, PANEL_ALPHA), (U_RIM, RIM_ALPHA)):
        u0, u1 = (int(TEX_W * x) for x in band)
        alpha[:, u0:u1] = a
    rgba = np.concatenate([img, alpha], axis=2)[::-1]                  # Blender rows bottom-up
    image = bpy.data.images.get("riotshield_albedo") or bpy.data.images.new("riotshield_albedo", TEX_W, TEX_H, alpha=True)
    image.pixels.foreach_set(rgba.ravel())
    image.pack()
    return image


def band_uv(band, a, v):
    return (band[0] + (band[1] - band[0]) * a, v)


# ------------------------------------------------------------------ geometry
def panel(bm, uvl):
    rows = [4 + i * (146 - 4) / 28 for i in range(29)]
    cols = 16
    zs = [-WIDTH / 2 + WIDTH * j / cols for j in range(cols + 1)]

    def x_at(row, z):
        return front_px(row) - SAG / PX * (2 * z / WIDTH) ** 2

    outer = [[bm.verts.new(to_world(x_at(r, z), r, z)) for z in zs] for r in rows]
    inner = [[bm.verts.new(to_world(x_at(r, z) - THICK / PX, r, z)) for z in zs] for r in rows]
    nr = len(rows)

    def face(vs, uvs):
        f = bm.faces.new(vs)
        for loop, uv in zip(f.loops, uvs):
            loop[uvl].uv = uv

    for i in range(nr - 1):
        for j in range(cols):
            v0, v1 = 1 - i / (nr - 1), 1 - (i + 1) / (nr - 1)
            a0, a1 = j / cols, (j + 1) / cols
            face([outer[i][j], outer[i + 1][j], outer[i + 1][j + 1], outer[i][j + 1]],
                 [band_uv(U_FRONT, a0, v0), band_uv(U_FRONT, a0, v1), band_uv(U_FRONT, a1, v1), band_uv(U_FRONT, a1, v0)])
            face([inner[i][j], inner[i][j + 1], inner[i + 1][j + 1], inner[i + 1][j]],
                 [band_uv(U_BACK, a0, v0), band_uv(U_BACK, a1, v0), band_uv(U_BACK, a1, v1), band_uv(U_BACK, a0, v1)])
    for i in range(nr - 1):                                            # side rims
        v0, v1 = 1 - i / (nr - 1), 1 - (i + 1) / (nr - 1)
        for j, flip in ((0, False), (cols, True)):
            vs = [outer[i][j], inner[i][j], inner[i + 1][j], outer[i + 1][j]]
            uvs = [band_uv(U_RIM, 0, v0), band_uv(U_RIM, 1, v0), band_uv(U_RIM, 1, v1), band_uv(U_RIM, 0, v1)]
            if flip:
                vs.reverse()
                uvs.reverse()
            face(vs, uvs)
    for j in range(cols):                                              # top and bottom rims
        for i, flip in ((0, True), (nr - 1, False)):
            vs = [outer[i][j], outer[i][j + 1], inner[i][j + 1], inner[i][j]]
            uvs = [band_uv(U_RIM, 0, 0.5), band_uv(U_RIM, 1, 0.5), band_uv(U_RIM, 1, 0.52), band_uv(U_RIM, 0, 0.52)]
            if flip:
                vs.reverse()
                uvs.reverse()
            face(vs, uvs)
    return x_at


def tube(bm, uvl, pts, w, d):
    """Square bar along item-space points (x_px, row, z); w across (z), d in the x/y plane."""
    rings = []
    for i, (x, r, z) in enumerate(pts):
        p = to_world(x, r, z)
        a = to_world(*pts[max(i - 1, 0)])
        b = to_world(*pts[min(i + 1, len(pts) - 1)])
        t = (b - a).normalized()
        side = Vector((0.0, 1.0, 0.0))                                 # item -Z in Blender
        n = side.cross(t).normalized()
        rings.append([bm.verts.new(p + side * sw * w / 2 + n * sn * d / 2)
                      for sw, sn in ((-1, -1), (1, -1), (1, 1), (-1, 1))])
    for i in range(len(rings) - 1):
        for k in range(4):
            f = bm.faces.new([rings[i][k], rings[i][(k + 1) % 4], rings[i + 1][(k + 1) % 4], rings[i + 1][k]])
            for loop, (a, v) in zip(f.loops, ((0, i), (1, i), (1, i + 1), (0, i + 1))):
                loop[uvl].uv = band_uv(U_DARK, a, 0.1 + 0.8 * v / (len(rings) - 1))
    for ring, rev in ((rings[0], True), (rings[-1], False)):
        f = bm.faces.new(list(reversed(ring)) if rev else ring)
        for loop in f.loops:
            loop[uvl].uv = band_uv(U_DARK, 0.5, 0.5)


def build():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bm = bmesh.new()
    uvl = bm.loops.layers.uv.new("UVMap")
    x_at = panel(bm, uvl)
    back = lambda row: x_at(row, 0.0) - THICK / PX              # back of the panel at its centre line
    # mounting rail behind the panel (the sprite's dark frame, x 11..20)
    rail = [(back(r) - 6.5, r, 0.0) for r in (100, 80, 60, 40, 28)]
    tube(bm, uvl, rail, 0.05, 0.09)
    # hooked top of the frame, curling back like the sprite's top
    tube(bm, uvl, [(back(28) - 6.5, 28, 0.0), (13, 16, 0.0), (8, 9, 0.0), (3, 11, 0.0), (1.5, 17, 0.0)], 0.04, 0.03)
    # D-ring grip sticking out at the back (rows 64..80, x 1..11)
    grip = [(back(64) - 11, 64, 0.0), (6, 64, 0.0), (2, 67, 0.0), (1.5, 72, 0.0), (2, 77, 0.0), (6, 80, 0.0), (back(80) - 11, 80, 0.0)]
    tube(bm, uvl, grip, 0.03, 0.025)
    # forearm strap bracket lower down (rows 88..100, x 9..10)
    tube(bm, uvl, [(back(90) - 11, 90, 0.0), (9.5, 90, 0.0), (9.5, 100, 0.0), (back(100) - 11, 100, 0.0)], 0.06, 0.015)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    me = bpy.data.meshes.new("riotshield")
    bm.to_mesh(me)
    bm.free()
    ob = bpy.data.objects.new("riotshield", me)
    bpy.context.scene.collection.objects.link(ob)
    for p in me.polygons:
        p.use_smooth = False
    mat = bpy.data.materials.new("M_riotshield")
    mat.use_nodes = True
    nt = mat.node_tree
    bsdf = nt.nodes["Principled BSDF"]
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = make_texture()
    tex.interpolation = "Closest"
    bsdf.inputs["Roughness"].default_value = 0.55
    bsdf.inputs["Metallic"].default_value = 0.2
    nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    nt.links.new(tex.outputs["Alpha"], bsdf.inputs["Alpha"])          # exported as BLEND with an RGBA image
    mat.surface_render_method = "BLENDED"
    me.materials.append(mat)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, "riotshield.blend"))
    for o in bpy.context.view_layer.objects:
        o.select_set(o is ob)
    bpy.context.view_layer.objects.active = ob
    bpy.ops.export_scene.gltf(filepath=os.path.join(HERE, "riotshield.glb"), export_format="GLB",
                              use_selection=True, export_yup=True, export_texcoords=True, export_normals=True,
                              export_materials="EXPORT", export_animations=False, export_skins=False)
    dims = [round(v, 3) for v in ob.dimensions]
    print("RIOTSHIELD", dict(tris=sum(len(p.vertices) - 2 for p in me.polygons), dims=dims))


build()
