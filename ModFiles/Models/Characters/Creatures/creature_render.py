"""Phase 6a of the creature pipeline, run in Blender after creature_build.py:

    blender --background --factory-startup --python-exit-code 1 --python creature_render.py -- Crawler

Renders into <Species>/validation/:
    side_silhouette.png      neutral pose, near side, orthographic, aligned pixel for pixel with references/assembled_side.png
    side_flat.png            same view, unlit texture (texture alignment)
    view_<name>.png          side, opposite, front, rear, top, bottom, three-quarter (studio lit)
    wireframe.png            three-quarter wireframe
    exploded.png             limbs pushed apart along their offset from the torso
    limits_lower.png / limits_upper.png   every joint at its XML lower / upper limit (skinned)
    rig.json                 bone heads (model metres) for the anchor check
"""
import json
import math
import os
import sys

import bpy
from mathutils import Matrix, Vector

HERE = os.path.dirname(os.path.abspath(__file__))
argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
SPECIES = argv[0] if argv else "Crawler"
FOLDER = os.path.join(HERE, SPECIES)
OUT = os.path.join(FOLDER, "validation")
os.makedirs(OUT, exist_ok=True)

with open(os.path.join(FOLDER, f"{SPECIES.lower()}_manifest.json")) as f:
    manifest = json.load(f)
with open(os.path.join(FOLDER, "anatomy_profile.json")) as f:
    profile = json.load(f)
PX = profile["px_to_m"]

bpy.ops.wm.open_mainfile(filepath=os.path.join(FOLDER, f"{SPECIES.lower()}.blend"))
scene = bpy.context.scene
rig = next(o for o in scene.objects if o.type == "ARMATURE")
meshes = [o for o in scene.objects if o.type == "MESH"]
limbs = {l["id"]: l for l in manifest["limbs"]}

scene.render.engine = "BLENDER_WORKBENCH"
scene.render.film_transparent = True
scene.render.image_settings.file_format = "PNG"
scene.render.image_settings.color_mode = "RGBA"
scene.display_settings.display_device = "sRGB"
scene.view_settings.view_transform = "Standard"
shading = scene.display.shading
scene.render.resolution_percentage = 100

cam_data = bpy.data.cameras.new("ValidationCam")
cam_data.type = "ORTHO"
cam = bpy.data.objects.new("ValidationCam", cam_data)
scene.collection.objects.link(cam)
scene.camera = cam


def B(x, y, z=0.0):
    return Vector((x, -z, y))


def look(direction_model, centre_model, distance=20.0, up_model=(0, 1, 0)):
    """Camera on the model-space direction from the centre, looking back at it."""
    d = B(*direction_model).normalized()
    c = B(*centre_model)
    cam.location = c + d * distance
    up = B(*up_model)
    if abs(d.dot(up.normalized())) > 0.99:
        up = B(1, 0, 0)
    forward = -d
    right = forward.cross(up).normalized()
    true_up = right.cross(forward)
    m = Matrix((right, true_up, -forward)).transposed()
    cam.matrix_world = Matrix.Translation(cam.location) @ m.to_4x4()


def bounds():
    bpy.context.view_layer.update()
    deps = bpy.context.evaluated_depsgraph_get()
    lo = Vector((1e9, 1e9, 1e9))
    hi = -lo
    for o in meshes:
        if o.hide_render:
            continue
        ev = o.evaluated_get(deps)
        me = ev.to_mesh()
        for v in me.vertices:
            p = ev.matrix_world @ v.co
            lo = Vector(map(min, lo, p))
            hi = Vector(map(max, hi, p))
        ev.to_mesh_clear()
    # Back to model space.
    return Vector((lo.x, lo.z, -hi.y)), Vector((hi.x, hi.z, -lo.y))


def render(path, res=(1100, 700), pad=1.12):
    scene.render.resolution_x, scene.render.resolution_y = res
    scene.render.filepath = os.path.join(OUT, path)
    bpy.ops.render.render(write_still=True)


def studio():
    shading.light = "STUDIO"
    shading.color_type = "TEXTURE"
    shading.show_object_outline = False
    shading.show_cavity = True
    shading.cavity_type = "WORLD"
    scene.display.render_aa = "8"


def framed(direction, up=(0, 1, 0), res=(1100, 700), name=None):
    lo, hi = bounds()
    centre = (lo + hi) / 2
    d = Vector(direction).normalized()
    up_v = Vector(up)
    right = d.cross(up_v)
    if right.length < 1e-3:
        up_v = Vector((1, 0, 0))
        right = d.cross(up_v)
    right.normalize()
    true_up = right.cross(d)
    corners = [Vector((x, y, z)) for x in (lo.x, hi.x) for y in (lo.y, hi.y) for z in (lo.z, hi.z)]
    w = max(abs((c - centre).dot(right)) for c in corners) * 2
    h = max(abs((c - centre).dot(true_up)) for c in corners) * 2
    aspect = res[0] / res[1]
    cam_data.ortho_scale = max(w, h * aspect) * 1.1
    look(tuple(d), tuple(centre), up_model=tuple(up_v))
    render(name, res)


# 1. Neutral side view aligned with assembled_side.png: 1 render pixel = 1 atlas pixel.
frame = manifest["assembled_frame"]
W, H = frame["width"], frame["height"]
cx = (frame["min_x_px"] + W / 2) * PX
cy = (frame["max_y_px"] - H / 2) * PX
cam_data.ortho_scale = max(W, H) * PX
look((0, 0, 1), (cx, cy, 0))
shading.light = "FLAT"
shading.color_type = "SINGLE"
shading.single_color = (1, 1, 1)
shading.show_cavity = False
scene.display.render_aa = "OFF"
render("side_silhouette.png", (W, H))
shading.color_type = "TEXTURE"
scene.display.render_aa = "8"
render("side_flat.png", (W, H))

# 2. Studio-lit views.
studio()
views = {
    "side": (0, 0, 1), "opposite": (0, 0, -1), "front": (1, 0, 0), "rear": (-1, 0, 0),
    "top": (0, 1, 0), "bottom": (0, -1, 0), "three_quarter": (0.75, 0.45, 0.85), "three_quarter_rear": (-0.8, 0.35, -0.7),
}
for name, d in views.items():
    up = (0, 0, -1) if name == "top" else (0, 0, 1) if name == "bottom" else (0, 1, 0)
    res = (900, 700) if name in ("front", "rear") else (1100, 700)
    framed(d, up=up, res=res, name=f"view_{name}.png")

# 3. Wireframe.
shading.light = "FLAT"
shading.color_type = "SINGLE"
shading.single_color = (0.12, 0.14, 0.16)
for o in meshes:
    o.show_wire = True
scene.display.shading.show_object_outline = False
bpy.context.scene.render.use_freestyle = False
overlay_ok = True
# Workbench does not render wire overlays; use a wireframe modifier copy instead.
for o in meshes:
    o.show_wire = False
wires = []
for o in meshes:
    w = o.copy()
    w.data = o.data
    scene.collection.objects.link(w)
    mod = w.modifiers.new("Wire", "WIREFRAME")
    mod.thickness = 0.0025
    mod.use_replace = True
    wires.append(w)
shading.single_color = (0.62, 0.86, 0.8)
for o in meshes:
    o.hide_render = True
framed((0.75, 0.45, 0.85), name="wireframe.png")
for w in wires:
    bpy.data.objects.remove(w)
for o in meshes:
    o.hide_render = False

# 4. Exploded: each limb object moved away from the torso centre (render only, not saved).
studio()
saved = {o: o.matrix_world.copy() for o in meshes}
rig_saved = rig.matrix_world.copy()
for o in meshes:
    lid = o["limb_id"]
    c = Vector(limbs[lid]["rest_centre_px"]) * PX
    z = profile["limbs"].get(str(lid), {}).get("z_px", 0) * PX
    offset = Vector((c.x, c.y, z * 3.0)) * 0.55
    o.modifiers["Armature"].show_render = False
    o.matrix_world = Matrix.Translation(B(*offset)) @ saved[o]
framed((0.6, 0.35, 0.9), name="exploded.png")
for o in meshes:
    o.matrix_world = saved[o]
    o.modifiers["Armature"].show_render = True

# 5. Joint limits: pose every joint at its lower / upper limit, skinned.
rigged = [l for l in manifest["limbs"] if l["in_rig"]]
order = []
pending = [l for l in rigged if l["parent"] is None]
while pending:
    l = pending.pop(0)
    order.append(l)
    pending += [c for c in rigged if c["parent"] == l["id"]]
joints = {j["name"]: j for j in manifest["joints"]}
bpy.context.view_layer.objects.active = rig
bpy.ops.object.mode_set(mode="POSE")
axis = B(0, 0, 1)  # rotation in the 2D plane: about model +Z (towards the viewer)


def pose(which):
    delta = {}
    for l in order:
        pb = rig.pose.bones[l["bone"]]
        rest = pb.bone.matrix_local
        d = delta.get(l["parent"], Matrix.Identity(4))
        if l["parent"] is not None:
            j = joints[l["parent_joint"]]
            angle = j[f"{which}_limit_deg"] if j["limit_enabled"] else 0.0
            # The XML limit is the angle of limb2 relative to limb1.
            if j["limb1"] == l["id"]:
                angle = -angle
            h = rest.to_translation()
            d = d @ Matrix.Translation(h) @ Matrix.Rotation(math.radians(angle), 4, axis) @ Matrix.Translation(-h)
        delta[l["id"]] = d
        pb.matrix = d @ rest
        bpy.context.view_layer.update()


for which in ("lower", "upper"):
    pose(which)
    shading.light = "STUDIO"
    framed((0, 0, 1), name=f"limits_{which}.png")
    framed((0.75, 0.45, 0.85), name=f"limits_{which}_3q.png")
for pb in rig.pose.bones:
    pb.matrix_basis = Matrix.Identity(4)
bpy.ops.object.mode_set(mode="OBJECT")

with open(os.path.join(OUT, "rig.json"), "w") as f:
    json.dump({b.name: {"head_blender": list(b.head_local)} for b in rig.data.bones}, f, indent=1)
print("RENDERED", OUT)
