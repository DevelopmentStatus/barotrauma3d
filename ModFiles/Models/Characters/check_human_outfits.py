"""Verify and preview the outfits built by build_human_outfits.py.

Run inside Blender:
    ns = {"OUT_DIR": r"<folder>", "ONLY": {...optional ids...}, "SEXES": ("Male",)}
    exec(open(r"<this file>").read(), ns); ns["OUTFIT_CHECK"]

Checks each piece (closed, outward, +Y/-Y mirrored UVs, UVs inside its sprite
rect) and renders every outfit worn on its body with EEVEE: the outfit's
pieces shown, the bare limbs it hides hidden, everything else hidden. Each
outfit gets a front 3/4 | back 3/4 | side cell; 16 outfits per page:
outfits_<sex>_<page>.png.
"""
import os

import bmesh
import bpy
import mathutils
import numpy as np

OUT_DIR = globals().get("OUT_DIR") or bpy.app.tempdir
ONLY = globals().get("ONLY")
SEXES = globals().get("SEXES", ("Male", "Female"))
RENDER = globals().get("RENDER", True)
CELL = 240
PER_ROW, ROWS = 4, 4
VIEWS = ((3.2, 2.4, 1.0), (-3.2, -2.4, 1.0), (0.0, 4.0, 0.0))


def outfit_collections(sex):
    parent = bpy.data.collections.get(f"Outfits_{sex}")
    if parent is None:
        return []
    cols = sorted(parent.children, key=lambda c: c.name)
    if ONLY:
        cols = [c for c in cols if c.name[len("Outfit_"):-len(sex) - 1] in ONLY]
    return cols


def check_pieces():
    issues = []
    for sex in SEXES:
        for col in outfit_collections(sex):
            for o in col.objects:
                if o.get("build_style", "").startswith("headgear"):
                    continue                 # helmets/hoods: check_human_headgear.py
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
                bm = bmesh.new()
                bm.from_mesh(me)
                if not all(e.is_manifold and e.is_contiguous for e in bm.edges):
                    issues.append((o.name, "non-manifold or inconsistent winding"))
                if bm.calc_volume(signed=True) <= 0:
                    issues.append((o.name, "normals point inward"))
                bm.free()
    return issues


def render_pages():
    sc = bpy.context.scene
    keep = dict(engine=sc.render.engine, camera=sc.camera, rx=sc.render.resolution_x,
                ry=sc.render.resolution_y, path=sc.render.filepath)
    every = [o for o in bpy.data.objects if o.type == "MESH"]
    vis = {o.name: o.hide_render for o in every}
    sc.render.engine = "BLENDER_EEVEE"
    sc.render.resolution_x = sc.render.resolution_y = CELL
    cd = bpy.data.cameras.new("_OutfitCam")
    cd.type, cd.ortho_scale = "ORTHO", 2.05
    cam = bpy.data.objects.new("_OutfitCam", cd)
    sc.collection.objects.link(cam)
    sc.camera = cam
    lights = []
    for nm, en, rot in (("_OKey", 3.0, (0.9, 0.0, 2.4)), ("_OFill", 1.5, (1.1, 0.0, -0.8))):
        ld = bpy.data.lights.new(nm, "SUN")
        ld.energy = en
        lo = bpy.data.objects.new(nm, ld)
        lo.rotation_euler = rot
        sc.collection.objects.link(lo)
        lights.append((lo, ld))
    pages = []
    try:
        for sex in SEXES:
            root = bpy.data.objects[f"{sex}_Root"].matrix_world.translation
            target = root + mathutils.Vector((0.0, 0.0, 0.92))
            body = list(bpy.data.collections[f"Human_{sex}"].objects)
            cols = outfit_collections(sex)
            per_page = PER_ROW * ROWS
            for page in range(0, len(cols), per_page):
                sheet = np.zeros((ROWS * CELL, PER_ROW * 3 * CELL, 4), np.float32)
                for k, col in enumerate(cols[page:page + per_page]):
                    pieces = list(col.objects)
                    hidden_limbs = {p["limb"] for p in pieces if p["hide_limb"]}
                    if any(p.get("hides_head") for p in pieces):
                        hidden_limbs.add("Head")
                    for o in every:
                        o.hide_render = True
                    for o in body:
                        o.hide_render = o.name[len(sex) + 1:] in hidden_limbs
                    for p in pieces:
                        p.hide_render = False
                    cx, cy = k % PER_ROW, k // PER_ROW
                    for v, off in enumerate(VIEWS):
                        cam.location = target + mathutils.Vector(off)
                        cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
                        fp = os.path.join(OUT_DIR, "_outfit_cell.png")
                        sc.render.filepath = fp
                        bpy.ops.render.render(write_still=True)
                        im = bpy.data.images.load(fp)
                        px = np.empty(CELL * CELL * 4, np.float32)
                        im.pixels.foreach_get(px)
                        bpy.data.images.remove(im)
                        r0 = (ROWS - 1 - cy) * CELL
                        c0 = (cx * 3 + v) * CELL
                        sheet[r0:r0 + CELL, c0:c0 + CELL] = px.reshape(CELL, CELL, 4)
                fp_page = os.path.join(OUT_DIR, f"outfits_{sex.lower()}_{page // per_page + 1}.png")
                out = bpy.data.images.new("_outfit_page", PER_ROW * 3 * CELL, ROWS * CELL, alpha=True)
                out.pixels.foreach_set(sheet.ravel())
                out.filepath_raw = fp_page
                out.file_format = "PNG"
                out.save()
                bpy.data.images.remove(out)
                pages.append((fp_page, [c.name for c in cols[page:page + per_page]]))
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
    return pages


OUTFIT_CHECK = {"issues": check_pieces(), "pages": render_pages() if RENDER else []}
