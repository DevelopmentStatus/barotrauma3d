"""Verify the rig built by build_human_rig.py and render joint test poses.

Run inside Blender:
    ns = {"OUT_DIR": r"<folder>", "SEXES": ("Male",)}
    exec(open(r"<this file>").read(), ns); ns["RIG_CHECK"]

Checks: 15 bones named after the ragdoll limbs, bone hierarchy = XML joints,
every skinned piece has an Armature modifier to its sex's rig and weights that
sum to 1 on bones of that rig, and +Y/-Y mirrored vertices weigh the same.

Renders POSES (angles in Barotrauma degrees, counter-clockwise positive with
the character facing +X) bare and in OUTFITS: rig_<sex>.png, one row per
outfit, one column per pose, side view + front 3/4 per cell.
"""
import math
import os

import bpy
import mathutils
import numpy as np

OUT_DIR = globals().get("OUT_DIR") or bpy.app.tempdir
SEXES = globals().get("SEXES", ("Male", "Female"))
RENDER = globals().get("RENDER", True)
OUTFITS = globals().get("OUTFITS", (None, "divingsuit", "captainsuniform1"))
CELL = 240
VIEWS = ((0.0, -4.0, 0.0), (3.0, -2.6, 0.9))      # character's right side, front 3/4
HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Characters"
ns_rig = {"RUN_BUILD": False}
exec(open(os.path.join(HERE, "build_human_rig.py")).read(), ns_rig)

POSES = {
    "rest": {},
    "bent": {"LeftForearm": 90, "RightForearm": 60, "LeftLeg": -90, "RightLeg": -45,
             "LeftThigh": 45, "RightThigh": 20, "LeftArm": 60, "RightArm": -30},
    "limits_hi": {"LeftForearm": 170, "RightForearm": 170, "LeftLeg": -145, "RightLeg": -145,
                  "LeftThigh": 45, "RightThigh": 45, "LeftArm": 150, "RightArm": 100,
                  "Head": 45, "LeftHand": 10, "RightHand": 10, "LeftFoot": 30, "RightFoot": 30},
    "limits_lo": {"LeftForearm": 5, "RightForearm": 5, "LeftLeg": -5, "RightLeg": -5,
                  "LeftThigh": -12, "RightThigh": -12, "LeftArm": -70, "RightArm": -100,
                  "Head": -20, "LeftHand": -30, "RightHand": -30, "LeftFoot": -70, "RightFoot": -70},
    "swim": {"LeftArm": 160, "RightArm": 160, "LeftForearm": 20, "RightForearm": 20,
             "LeftThigh": -12, "RightThigh": 30, "LeftLeg": -60, "RightLeg": -20, "Torso": -70},
}


def skinned(sex):
    rig = bpy.data.objects[f"{sex}_Rig"]
    return rig, [o for o in rig.children if o.type == "MESH"]


def check():
    joints = ns_rig["parse_joints"]()
    issues = []
    for sex in SEXES:
        rig, pieces = skinned(sex)
        bones = rig.data.bones
        if len(bones) != 15:
            issues.append((rig.name, f"{len(bones)} bones"))
        for t, j in joints.items():
            b = bones.get(t)
            if b is None or b.parent is None or b.parent.name != j["parent"]:
                issues.append((rig.name, f"bone {t} parent"))
        for o in pieces:
            mods = [m for m in o.modifiers if m.type == "ARMATURE"]
            if len(mods) != 1 or mods[0].object is not rig:
                issues.append((o.name, "armature modifier"))
                continue
            names = {g.index: g.name for g in o.vertex_groups}
            if any(n not in bones for n in names.values()):
                issues.append((o.name, "group not a bone"))
            co = {}
            for v in o.data.vertices:
                ws = {names[g.group]: round(g.weight, 4) for g in v.groups if g.weight > 0}
                if abs(sum(ws.values()) - 1.0) > 1e-3:
                    issues.append((o.name, "weights do not sum to 1"))
                    break
                co[tuple(round(c, 5) for c in v.co)] = ws
            for (x, y, z), ws in co.items():
                m = co.get((x, round(-y, 5), z))
                if m is not None and m != ws:
                    issues.append((o.name, "mirror weights differ"))
                    break
    return issues


def pose(rig, angles):
    for pb in rig.pose.bones:
        pb.rotation_euler = (0.0, 0.0, math.radians(angles.get(pb.name, 0.0)))
        pb.location = (0.0, 0.0, 0.0)


def render():
    sc = bpy.context.scene
    keep = dict(engine=sc.render.engine, camera=sc.camera, rx=sc.render.resolution_x,
                ry=sc.render.resolution_y, path=sc.render.filepath)
    every = [o for o in bpy.data.objects if o.type in ("MESH", "ARMATURE")]
    vis = {o.name: o.hide_render for o in every}
    sc.render.engine = "BLENDER_EEVEE"
    sc.render.resolution_x = sc.render.resolution_y = CELL
    cd = bpy.data.cameras.new("_RigCam")
    cd.type, cd.ortho_scale = "ORTHO", 2.4
    cam = bpy.data.objects.new("_RigCam", cd)
    sc.collection.objects.link(cam)
    sc.camera = cam
    lights = []
    for nm, en, rot in (("_RKey", 3.0, (0.9, 0.0, 2.4)), ("_RFill", 1.5, (1.1, 0.0, -0.8))):
        ld = bpy.data.lights.new(nm, "SUN")
        ld.energy = en
        lo = bpy.data.objects.new(nm, ld)
        lo.rotation_euler = rot
        sc.collection.objects.link(lo)
        lights.append((lo, ld))
    sheets = []
    try:
        for sex in SEXES:
            rig, pieces = skinned(sex)
            body = [o for o in pieces if o.users_collection[0].name == f"Human_{sex}"]
            target = rig.matrix_world.translation + mathutils.Vector((0.0, 0.0, 1.0))
            sheet = np.zeros((len(OUTFITS) * CELL, len(POSES) * len(VIEWS) * CELL, 4), np.float32)
            for r, outfit in enumerate(OUTFITS):
                for o in every:
                    o.hide_render = True
                worn = list(bpy.data.collections[f"Outfit_{outfit}_{sex}"].objects) if outfit else []
                hidden = {p["limb"] for p in worn if p.get("hide_limb")}
                if any(p.get("hides_head") for p in worn):
                    hidden.add("Head")
                for o in body:
                    o.hide_render = o["limb_type"] in hidden
                for o in worn:
                    o.hide_render = False
                for c, (pname, angles) in enumerate(POSES.items()):
                    pose(rig, angles)
                    bpy.context.view_layer.update()
                    for v, off in enumerate(VIEWS):
                        cam.location = target + mathutils.Vector(off)
                        cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
                        fp = os.path.join(OUT_DIR, "_rig_cell.png")
                        sc.render.filepath = fp
                        bpy.ops.render.render(write_still=True)
                        im = bpy.data.images.load(fp)
                        px = np.empty(CELL * CELL * 4, np.float32)
                        im.pixels.foreach_get(px)
                        bpy.data.images.remove(im)
                        r0 = (len(OUTFITS) - 1 - r) * CELL
                        c0 = (c * len(VIEWS) + v) * CELL
                        sheet[r0:r0 + CELL, c0:c0 + CELL] = px.reshape(CELL, CELL, 4)
            pose(rig, {})
            fp = os.path.join(OUT_DIR, f"rig_{sex.lower()}.png")
            out = bpy.data.images.new("_rig_sheet", sheet.shape[1], sheet.shape[0], alpha=True)
            out.pixels.foreach_set(sheet.ravel())
            out.filepath_raw = fp
            out.file_format = "PNG"
            out.save()
            bpy.data.images.remove(out)
            sheets.append(fp)
    finally:
        for sex in SEXES:
            pose(bpy.data.objects[f"{sex}_Rig"], {})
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


RIG_CHECK = {"issues": check(), "sheets": render() if RENDER else []}
