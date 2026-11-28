"""Verify and preview the per-limb human bodies built by build_human_base.py.

Run inside Blender after the build:
    ns = {"OUT_DIR": r"<folder for renders>"}
    exec(open(r"<this file>").read(), ns); ns["CHECK_RESULT"]

Checks: UVs inside each limb's sprite rect, +Y/-Y mirrored UVs, outward
normals. Renders front, back, left, right and both 3/4 views (Workbench,
texture colour) with a temporary orthographic camera that is removed after.
"""
import math
import os

import bmesh
import bpy
import mathutils

OUT_DIR = globals().get("OUT_DIR") or bpy.app.tempdir
SEXES = ("Male", "Female")


def check_meshes():
    issues = []
    for sex in SEXES:
        col = bpy.data.collections[f"Human_{sex}"]
        for o in (o for o in col.objects if o.type == "MESH"):
            me = o.data
            img = me.materials[0].node_tree.nodes["Image Texture"].image
            iw, ih = img.size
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
            # Closed, consistently wound and positive volume => normals outward.
            bm = bmesh.new()
            bm.from_mesh(me)
            if not all(e.is_manifold and e.is_contiguous for e in bm.edges):
                issues.append((o.name, "non-manifold or inconsistent winding"))
            if bm.calc_volume(signed=True) <= 0:
                issues.append((o.name, "normals point inward"))
            bm.free()
    return issues


def render_views():
    sc = bpy.context.scene
    prev = (sc.render.engine, sc.camera, sc.render.resolution_x, sc.render.resolution_y,
            sc.display.shading.light, sc.display.shading.color_type)
    sc.render.engine = "BLENDER_WORKBENCH"
    sc.display.shading.light = "STUDIO"
    sc.display.shading.color_type = "TEXTURE"
    sc.render.resolution_x, sc.render.resolution_y = 1100, 900
    cd = bpy.data.cameras.new("_PreviewCam")
    cd.type, cd.ortho_scale = "ORTHO", 2.4
    cam = bpy.data.objects.new("_PreviewCam", cd)
    sc.collection.objects.link(cam)
    sc.camera = cam
    # name: (camera location, look-at target, ortho scale)
    full = (0, -0.5, 0.95)
    views = {"front": ((6, -0.5, 0.95), full, 2.4), "back": ((-6, -0.5, 0.95), full, 2.4),
             "left": ((0, 6, 0.95), full, 2.4), "right": ((0, -7, 0.95), full, 2.4),
             "front34": ((4.5, 3.5, 2.0), full, 2.4), "back34": ((-4.5, -4.5, 2.0), full, 2.4),
             }
    # Close-ups framed on each body (male at y=0, female at y=-1).
    for sex, y in (("male", 0.0), ("female", -1.0)):
        views[f"back_upper_{sex}"] = ((-6, y, 1.45), (0, y, 1.45), 0.75)
        views[f"back_waist_{sex}"] = ((-6, y, 1.0), (0, y, 1.0), 0.75)
        views[f"back34_upper_{sex}"] = ((-4, y - 3, 2.0), (0, y, 1.3), 0.9)
        views[f"feet_front34_{sex}"] = ((2.5, y - 2.5, 1.2), (0.03, y, 0.08), 0.6)
        views[f"feet_back34_{sex}"] = ((-2.5, y + 2.5, 1.2), (0.03, y, 0.08), 0.6)
        views[f"feet_side_{sex}"] = ((0.03, y + 6, 0.1), (0.03, y, 0.1), 0.5)
    files = []
    try:
        for name, (loc, target, ortho) in views.items():
            cam.location = loc
            cd.ortho_scale = ortho
            cam.rotation_euler = (mathutils.Vector(target) - cam.location).to_track_quat("-Z", "Y").to_euler()
            sc.render.filepath = os.path.join(OUT_DIR, f"check_{name}.png")
            bpy.ops.render.render(write_still=True)
            files.append(sc.render.filepath)
    finally:
        bpy.data.objects.remove(cam)
        bpy.data.cameras.remove(cd)
        (sc.render.engine, sc.camera, sc.render.resolution_x, sc.render.resolution_y,
         sc.display.shading.light, sc.display.shading.color_type) = prev
    return files


CHECK_RESULT = {"issues": check_meshes(), "renders": render_views()}
