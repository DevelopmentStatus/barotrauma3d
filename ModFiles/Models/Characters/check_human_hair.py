"""Verify and preview the hair and beard sets built by build_human_hair.py.

Run inside Blender:
    ns = {"OUT_DIR": r"<folder for renders>"}
    exec(open(r"<this file>").read(), ns); ns["HAIR_CHECK"]

Checks each hair mesh (closed, outward, UVs inside its tile, +Y/-Y mirrored
UVs) and renders every style on its head with EEVEE (alpha clip and tint
visible), tiled into one contact sheet per set: <kind>_sheet_<sex>.png
(4x4 styles; hair cells are front 3/4 | back 3/4, beard cells front 3/4 | side).
Set KINDS = ("Beard",) in the namespace to render only some kinds.
"""
import os

import bmesh
import bpy
import mathutils
import numpy as np

OUT_DIR = globals().get("OUT_DIR") or bpy.app.tempdir
CELL = 260
KINDS = globals().get("KINDS", ("Hair", "Beard", "FaceAttachment"))
ALL_SETS = [(sex, kind) for kind in ("Hair", "Beard", "FaceAttachment") for sex in ("Male", "Female")
            if f"Human_{sex}_{kind}" in bpy.data.collections]
SETS = [sk for sk in ALL_SETS if sk[1] in KINDS]
# kind: (look-at height above the head origin, camera offsets for the two views)
VIEWS = {"Hair": (0.12, ((1.6, 1.2, 0.5), (-1.6, -1.2, 0.5))),
         "Beard": (0.06, ((1.6, 1.2, 0.25), (0.0, 2.0, 0.0))),
         "FaceAttachment": (0.08, ((1.6, -1.2, 0.3), (0.0, 2.0, 0.0)))}
CLOSED_STYLES = (None, "piercing")    # styles whose meshes must be closed solids


def check_hair():
    issues = []
    for sex, kind in SETS:
        for o in bpy.data.collections[f"Human_{sex}_{kind}"].objects:
            me = o.data
            if not me.polygons:
                issues.append((o.name, "empty mesh"))
                continue
            node = me.materials[0].node_tree.nodes.get("Image Texture")
            textured = node is not None and len(me.uv_layers) > 0
            vuv = {}
            if textured:
                iw, ih = node.image.size
                x, y, w, h = o["sprite_rect"]
                uv = me.uv_layers[0].data
                us = [d.uv.x * iw for d in uv]
                vs = [(1 - d.uv.y) * ih for d in uv]
                if min(us) < x - 0.01 or max(us) > x + w + 0.01 or min(vs) < y - 0.01 or max(vs) > y + h + 0.01:
                    issues.append((o.name, "uv outside tile"))
                vuv = {l.vertex_index: tuple(round(c, 5) for c in uv[l.index].uv) for l in me.loops}
            if o.get("mirrored", True):
                co = {v.index: tuple(round(c, 5) for c in v.co) for v in me.vertices}
                lookup = {c: i for i, c in co.items()}
                for i, c in co.items():
                    j = lookup.get((c[0], round(-c[1], 5), c[2]))
                    if j is None or vuv.get(i) != vuv.get(j):
                        issues.append((o.name, "mirror mismatch"))
                        break
            if o.get("build_style") in CLOSED_STYLES:
                bm = bmesh.new()
                bm.from_mesh(me)
                if not all(e.is_manifold and e.is_contiguous for e in bm.edges):
                    issues.append((o.name, "non-manifold or inconsistent winding"))
                if bm.calc_volume(signed=True) <= 0:
                    issues.append((o.name, "normals point inward"))
                bm.free()
    return issues


def render_sheets():
    sc = bpy.context.scene
    keep = dict(engine=sc.render.engine, camera=sc.camera, rx=sc.render.resolution_x,
                ry=sc.render.resolution_y, path=sc.render.filepath)
    sc.render.engine = "BLENDER_EEVEE"
    sc.render.resolution_x = sc.render.resolution_y = CELL
    cd = bpy.data.cameras.new("_HairCam")
    cd.type, cd.ortho_scale = "ORTHO", 0.42
    cam = bpy.data.objects.new("_HairCam", cd)
    sc.collection.objects.link(cam)
    sc.camera = cam
    ld = bpy.data.lights.new("_HairKey", "SUN")
    ld.energy = 3.0
    key = bpy.data.objects.new("_HairKey", ld)
    key.rotation_euler = (0.9, 0.0, 2.4)
    sc.collection.objects.link(key)
    ld2 = bpy.data.lights.new("_HairFill", "SUN")
    ld2.energy = 1.5
    fill = bpy.data.objects.new("_HairFill", ld2)
    fill.rotation_euler = (1.1, 0.0, -0.8)
    sc.collection.objects.link(fill)
    every = [o for sk in ALL_SETS for o in bpy.data.collections[f"Human_{sk[0]}_{sk[1]}"].objects]
    bodies = {sx: list(bpy.data.collections[f"Human_{sx}"].objects) for sx in ("Male", "Female")}
    hair_vis = {o.name: (o.hide_get(), o.hide_render) for o in every + bodies["Male"] + bodies["Female"]}
    sheets = []
    try:
        for sex, kind in SETS:
            # Hide the other body so it can't block side views.
            for sx, obs in bodies.items():
                for o in obs:
                    o.hide_render = sx != sex
            head = bpy.data.objects[f"{sex}_Head"]
            bpy.context.view_layer.update()
            lift, offsets = VIEWS[kind]
            hc = head.matrix_world.translation + mathutils.Vector((0.0, 0.0, lift))
            hairs = sorted(bpy.data.collections[f"Human_{sex}_{kind}"].objects, key=lambda o: o.name)
            sheet = np.zeros((4 * CELL, 8 * CELL, 4), np.float32)
            for o in hairs:
                for h in every:
                    h.hide_render = h is not o
                n = int(o.name.split("_")[-1]) - 1
                cx, cy = n % 4, n // 4
                for v, off in enumerate(offsets):
                    cam.location = hc + mathutils.Vector(off)
                    cam.rotation_euler = (hc - cam.location).to_track_quat("-Z", "Y").to_euler()
                    fp = os.path.join(OUT_DIR, "_hair_cell.png")
                    sc.render.filepath = fp
                    bpy.ops.render.render(write_still=True)
                    im = bpy.data.images.load(fp)
                    px = np.empty(CELL * CELL * 4, np.float32)
                    im.pixels.foreach_get(px)
                    bpy.data.images.remove(im)
                    tile = px.reshape(CELL, CELL, 4)
                    r0 = (3 - cy) * CELL                 # image rows are bottom-up
                    c0 = (cx * 2 + v) * CELL
                    sheet[r0:r0 + CELL, c0:c0 + CELL] = tile
            fp_sheet = os.path.join(OUT_DIR, f"{kind.lower()}_sheet_{sex.lower()}.png")
            out = bpy.data.images.new(f"_{kind}_sheet_{sex}", 8 * CELL, 4 * CELL, alpha=True)
            out.pixels.foreach_set(sheet.ravel())
            out.filepath_raw = fp_sheet
            out.file_format = "PNG"
            out.save()
            bpy.data.images.remove(out)
            sheets.append(fp_sheet)
    finally:
        for name, (hid, hr) in hair_vis.items():
            o = bpy.data.objects[name]
            o.hide_render = hr
            o.hide_set(hid)
        for ob, data, kind in ((cam, cd, "cameras"), (key, ld, "lights"), (fill, ld2, "lights")):
            bpy.data.objects.remove(ob)
            getattr(bpy.data, kind).remove(data)
        sc.render.engine, sc.camera = keep["engine"], keep["camera"]
        sc.render.resolution_x, sc.render.resolution_y = keep["rx"], keep["ry"]
        sc.render.filepath = keep["path"]
    return sheets


HAIR_CHECK = {"issues": check_hair(), "sheets": render_sheets()}
