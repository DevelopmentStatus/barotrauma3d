"""Verify and preview the headgear built by build_human_headgear.py.

Run inside Blender:
    ns = {"OUT_DIR": r"<folder>", "SEXES": ("Male",)}
    exec(open(r"<this file>").read(), ns); ns["HEADGEAR_CHECK"]

Checks every <Sex>_<id>_Head piece (closed, outward, +Y/-Y mirrored UVs, UVs
inside its SourceRect) and renders each one worn on its body with EEVEE: the
head hidden when the item hides it, hair style 01 shown unless the item hides
hair. Cells are front 3/4 | side, 6 items per row: headgear_<sex>.png.
"""
import os

import bmesh
import bpy
import mathutils
import numpy as np

OUT_DIR = globals().get("OUT_DIR") or bpy.app.tempdir
SEXES = globals().get("SEXES", ("Male", "Female"))
RENDER = globals().get("RENDER", True)
CELL = 220
PER_ROW = 6
LIFT = 0.08
VIEWS = ((1.6, 1.2, 0.35), (0.0, 2.0, 0.0))


def pieces(sex):
    return sorted((o for o in bpy.data.objects if o.name.startswith(f"{sex}_") and o.name.endswith("_Head")
                   and o.get("build_style", "").startswith("headgear")), key=lambda o: o.name)


def check():
    issues = []
    for sex in SEXES:
        for o in pieces(sex):
            me = o.data
            node = me.materials[0].node_tree.nodes["Image Texture"]
            iw, ih = node.image.size
            x, y, w, h = o["sprite_rect"]
            uv = me.uv_layers[0].data
            us = [d.uv.x * iw for d in uv]
            vs = [(1 - d.uv.y) * ih for d in uv]
            if min(us) < x - 0.01 or max(us) > x + w + 0.01 or min(vs) < y - 0.01 or max(vs) > y + h + 0.01:
                issues.append((o.name, "uv outside sprite rect"))
            vuv = {l.vertex_index: tuple(round(c, 5) for c in uv[l.index].uv) for l in me.loops}
            co = {v.index: tuple(round(c, 5) for c in v.co) for v in me.vertices}
            lookup = {c: i for i, c in co.items()}
            for i, c in co.items():
                j = lookup.get((c[0], round(-c[1], 5), c[2]))
                if j is None or vuv[i] != vuv[j]:
                    issues.append((o.name, "mirror mismatch"))
                    break
            if o.get("build_style") == "headgear_ref":
                continue                     # Hunyuan-based hats: open underneath by design
            bm = bmesh.new()
            bm.from_mesh(me)
            if not all(e.is_manifold and e.is_contiguous for e in bm.edges):
                issues.append((o.name, "non-manifold or inconsistent winding"))
            if bm.calc_volume(signed=True) <= 0:
                issues.append((o.name, "normals point inward"))
            bm.free()
    return issues


def render():
    sc = bpy.context.scene
    keep = dict(engine=sc.render.engine, camera=sc.camera, rx=sc.render.resolution_x,
                ry=sc.render.resolution_y, path=sc.render.filepath)
    every = [o for o in bpy.data.objects if o.type == "MESH"]
    vis = {o.name: o.hide_render for o in every}
    sc.render.engine = "BLENDER_EEVEE"
    sc.render.resolution_x = sc.render.resolution_y = CELL
    cd = bpy.data.cameras.new("_HgCam")
    cd.type, cd.ortho_scale = "ORTHO", 0.55
    cam = bpy.data.objects.new("_HgCam", cd)
    sc.collection.objects.link(cam)
    sc.camera = cam
    lights = []
    for nm, en, rot in (("_HgKey", 3.0, (0.9, 0.0, 2.4)), ("_HgFill", 1.5, (1.1, 0.0, -0.8))):
        ld = bpy.data.lights.new(nm, "SUN")
        ld.energy = en
        lo = bpy.data.objects.new(nm, ld)
        lo.rotation_euler = rot
        sc.collection.objects.link(lo)
        lights.append((lo, ld))
    sheets = []
    try:
        for sex in SEXES:
            head = bpy.data.objects[f"{sex}_Head"]
            bpy.context.view_layer.update()
            target = head.matrix_world.translation + mathutils.Vector((0.0, 0.0, LIFT))
            body = list(bpy.data.collections[f"Human_{sex}"].objects)
            hair = bpy.data.objects.get(f"{sex}_Hair_01")
            items = pieces(sex)
            rows = (len(items) + PER_ROW - 1) // PER_ROW
            sheet = np.zeros((rows * CELL, PER_ROW * 2 * CELL, 4), np.float32)
            for n, p in enumerate(items):
                for o in every:
                    o.hide_render = True
                for o in body:
                    o.hide_render = o is head and p["hide_limb"]
                if hair is not None and "hair" not in p["hide_wearable_types"].lower() and not p["hide_limb"]:
                    hair.hide_render = False
                p.hide_render = False
                glass = bpy.data.objects.get(p.name + "Glass")
                if glass is not None:
                    glass.hide_render = False
                cx, cy = n % PER_ROW, n // PER_ROW
                for v, off in enumerate(VIEWS):
                    cam.location = target + mathutils.Vector(off)
                    cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
                    fp = os.path.join(OUT_DIR, "_hg_cell.png")
                    sc.render.filepath = fp
                    bpy.ops.render.render(write_still=True)
                    im = bpy.data.images.load(fp)
                    px = np.empty(CELL * CELL * 4, np.float32)
                    im.pixels.foreach_get(px)
                    bpy.data.images.remove(im)
                    r0 = (rows - 1 - cy) * CELL
                    c0 = (cx * 2 + v) * CELL
                    sheet[r0:r0 + CELL, c0:c0 + CELL] = px.reshape(CELL, CELL, 4)
            fp = os.path.join(OUT_DIR, f"headgear_{sex.lower()}.png")
            out = bpy.data.images.new("_hg_sheet", PER_ROW * 2 * CELL, rows * CELL, alpha=True)
            out.pixels.foreach_set(sheet.ravel())
            out.filepath_raw = fp
            out.file_format = "PNG"
            out.save()
            bpy.data.images.remove(out)
            sheets.append((fp, [p["item"] for p in items]))
    finally:
        for o in every:
            o.hide_render = vis[o.name]
        bpy.data.objects.remove(cam)
        bpy.data.cameras.remove(cd)
        for lo, ld in lights:
            bpy.data.objects.remove(lo)
            bpy.data.lights.remove(ld)
        sc.render.engine, sc.camera = keep["engine"], keep["camera"]
        sc.render.resolution_x, sc.render.resolution_y = keep["rx"], keep["ry"]
        sc.render.filepath = keep["path"]
    return sheets


HEADGEAR_CHECK = {"issues": check(), "sheets": render() if RENDER else []}
