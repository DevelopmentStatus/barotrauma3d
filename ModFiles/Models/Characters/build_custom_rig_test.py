"""Custom-rig test body: the stock male body plus fingers, eyes and head antennae (63 bone slots).

blender -b --factory-startup --python build_custom_rig_test.py -- <Human_Male.glb> <out.glb>
Write <out.glb> into a test mod, e.g. build/rigtest-mod/Barotrauma3D/Models/Characters/Human_Male.glb, and
launch with BAROTRAUMA3D_EXTENSIONS set to that mod folder (docs/custom-rigs.md).
The extra bones are exported in a pose (export_rest_position_armature=False) so the renderer's static
offsets are exercised. Drivers: fingers grip (action b3d_grip), eyes look, lids blink (b3d_blink), the jaw talks
(b3d_talk), and the antennae are springs.
"""
import math
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector

src, out = sys.argv[sys.argv.index("--") + 1:][:2]
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=src)
arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
meshes = [o for o in bpy.data.objects if o.type == "MESH"]


def limb_of(obj):
    for key in ("rig_limb", "limb_type", "limb"):
        if key in obj.keys():
            return str(obj[key])
    return ""


def world_bbox(obj):
    pts = [obj.matrix_world @ Vector(c) for c in obj.bound_box]
    lo = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    hi = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return lo, hi


def mesh_for(limb):
    found = [o for o in meshes if limb_of(o) == limb]
    if not found:
        raise SystemExit(f"no mesh for {limb}")
    return max(found, key=lambda o: len(o.data.vertices))


inv = arm.matrix_world.inverted()
heads = {b.name: arm.matrix_world @ b.head_local for b in arm.data.bones}
print("bones:", sorted(heads))

# Model axes after import: +X forward, -Y the character's right, +Z up.
FORWARD, RIGHT, UP = Vector((1, 0, 0)), Vector((0, -1, 0)), Vector((0, 0, 1))
plan = []  # (name, parent, head, tail, kind)

for side, sign in (("Left", -1.0), ("Right", 1.0)):
    hand = mesh_for(f"{side}Hand")
    lo, hi = world_bbox(hand)
    centre = (lo + hi) / 2
    wrist = heads[f"{side}Hand"]
    down = (centre - wrist).normalized()
    width = max(hi.x - lo.x, 0.03)
    base = centre + down * ((hi - lo).length * 0.35)
    for f in range(5):
        offset = (f - 2) / 2.0 * width * 0.45
        start = base + FORWARD * offset
        length = 0.022 if f else 0.017
        parent = f"{side}Hand"
        for s in range(3):
            name = f"{side}Finger{f}_{s}"
            head = start + down * (length * s)
            tail = head + down * length
            plan.append((name, parent, head, tail, "finger"))
            parent = name

head_mesh = mesh_for("Head")
lo, hi = world_bbox(head_mesh)
hc = (lo + hi) / 2
for side, sign in (("L", -1.0), ("R", 1.0)):
    eye = Vector((hi.x - 0.012, hc.y + sign * -0.028, hc.z + 0.01))
    plan.append((f"Eye_{side}", "Head", eye, eye + FORWARD * 0.02, "eye"))
for side, sign in (("L", -1.0), ("R", 1.0)):
    eye = Vector((hi.x - 0.012, hc.y + sign * -0.028, hc.z + 0.01))
    plan.append((f"Lid_{side}", "Head", eye, eye + FORWARD * 0.02, "lid"))
jaw = Vector((hc.x, hc.y, lo.z + 0.035))
plan.append(("Jaw", "Head", jaw, jaw + FORWARD * 0.04, "jaw"))
# A short tail off the waist, for the state clips.
parent = "Waist"
start = heads["Waist"] - FORWARD * 0.09
segment = (-FORWARD * 0.6 - UP * 0.8).normalized() * 0.07
for t in range(3):
    name = f"Tail_{t}"
    head = start + segment * t
    plan.append((name, parent, head, head + segment, "tail"))
    parent = name
for a in range(4):
    parent = "Head"
    start = Vector((hc.x - 0.02 + 0.015 * (a % 2), hc.y + (a - 1.5) * 0.025, hi.z - 0.01))
    for s in range(4):
        name = f"Antenna{a}_{s}"
        head = start + UP * (0.03 * s)
        plan.append((name, parent, head, head + UP * 0.03, "antenna"))
        parent = name

bpy.context.view_layer.objects.active = arm
bpy.ops.object.mode_set(mode="EDIT")
for name, parent, head, tail, _ in plan:
    bone = arm.data.edit_bones.new(name)
    bone.head, bone.tail = inv @ head, inv @ tail
    bone.parent = arm.data.edit_bones[parent]
bpy.ops.object.mode_set(mode="OBJECT")

# One mesh for every extra piece, so a single primitive spans all 63 slots and must be split.
bm = bmesh.new()
layer = bm.verts.layers.int.new("g")
groups = []
for name, _, head, tail, kind in plan:
    axis = tail - head
    if kind == "eye":
        geom = bmesh.ops.create_uvsphere(bm, u_segments=8, v_segments=6, radius=0.011)
        verts = geom["verts"]
        bmesh.ops.translate(bm, verts=verts, vec=head)
        pupil = bmesh.ops.create_cone(bm, segments=6, radius1=0.005, radius2=0.0, depth=0.014)["verts"]
        bmesh.ops.rotate(bm, verts=pupil, cent=Vector(), matrix=Matrix.Rotation(math.radians(90), 3, "Y"))
        bmesh.ops.translate(bm, verts=pupil, vec=head + FORWARD * 0.014)
        verts = verts + pupil
    elif kind == "lid":
        # A cap over the top front of the eye; blinking swings it down over the eye.
        verts = bmesh.ops.create_cube(bm, size=1.0)["verts"]
        bmesh.ops.transform(bm, verts=verts, matrix=Matrix.Translation(head + UP * 0.011 + FORWARD * 0.006)
                            @ Matrix.Diagonal((0.016, 0.028, 0.007, 1.0)))
    elif kind == "jaw":
        verts = bmesh.ops.create_cube(bm, size=1.0)["verts"]
        bmesh.ops.transform(bm, verts=verts, matrix=Matrix.Translation(Vector((hi.x - 0.012, hc.y, lo.z + 0.012)))
                            @ Matrix.Diagonal((0.03, 0.045, 0.012, 1.0)))
    else:
        size = {"finger": 0.009, "tail": 0.02}.get(kind, 0.006)
        verts = bmesh.ops.create_cube(bm, size=1.0)["verts"]
        rot = axis.to_track_quat("Z", "Y").to_matrix().to_4x4()
        scale = Matrix.Diagonal((size, size, axis.length * 0.95, 1.0))
        bmesh.ops.transform(bm, verts=verts, matrix=Matrix.Translation((head + tail) / 2) @ rot @ scale)
    groups.append((name, [v for v in verts]))
# A marker on every limb joint too: with them the one primitive uses all 63 slots, more than one palette holds.
for name, head in heads.items():
    verts = bmesh.ops.create_cube(bm, size=0.02)["verts"]
    bmesh.ops.translate(bm, verts=verts, vec=head)
    groups.append((name, list(verts)))
data = bpy.data.meshes.new("RigTest")
for i, (name, verts) in enumerate(groups):
    for v in verts:
        v[layer] = i
bm.to_mesh(data)
bm.free()
obj = bpy.data.objects.new("RigTest", data)
bpy.context.scene.collection.objects.link(obj)
obj["rig_limb"] = "Torso"
vg = [obj.vertex_groups.new(name=name) for name, _ in groups]
gattr = data.attributes["g"].data
for v in data.vertices:
    vg[gattr[v.index].value].add([v.index], 1.0, "REPLACE")
data.attributes.remove(data.attributes["g"])
mat = bpy.data.materials.new("RigTestMat")
mat.diffuse_color = (0.95, 0.2, 0.6, 1.0)
mat.use_nodes = True
mat.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = (0.95, 0.2, 0.6, 1.0)
data.materials.append(mat)
obj.parent = arm
obj.matrix_parent_inverse = arm.matrix_world.inverted()
obj.modifiers.new("Armature", "ARMATURE").object = arm

# The exported pose: fingers slightly curled, eyes ahead, lids open, jaw shut, antennae bent back.
bpy.context.view_layer.objects.active = arm
bpy.ops.object.mode_set(mode="POSE")
SIDE = Vector((0, 1, 0))  # model +Y is the character's left; a turn about it tips forward points down


def set_rest_pose():
    for name, _, _, _, kind in plan:
        pb = arm.pose.bones[name]
        pb.rotation_mode = "QUATERNION"
        pb.location = (0, 0, 0)
        if kind == "finger":
            pb.rotation_quaternion = Matrix.Rotation(math.radians(15), 3, "X").to_quaternion()
        elif kind == "antenna":
            pb.rotation_quaternion = Matrix.Rotation(math.radians(-25), 3, "X").to_quaternion()
        else:
            pb.rotation_quaternion = (1, 0, 0, 0)
    bpy.context.view_layer.update()


def tip_down(name, degrees):
    """Pose a bone turned about the model's side axis through its head (independent of bone roll)."""
    pb = arm.pose.bones[name]
    head = pb.bone.head_local
    pb.matrix = Matrix.Translation(head) @ Matrix.Rotation(math.radians(degrees), 4, SIDE) @ Matrix.Translation(-head) @ pb.bone.matrix_local
    bpy.context.view_layer.update()


def make_action(action_name, pose):
    """A one-key action, the way a modder makes a pose: pose the bones, key them, keep the action."""
    set_rest_pose()
    arm.animation_data_create()
    action = bpy.data.actions.new(action_name)
    action.use_fake_user = True
    arm.animation_data.action = action
    keyed = pose()
    for name in keyed:
        arm.pose.bones[name].keyframe_insert("rotation_quaternion", frame=1)
        arm.pose.bones[name].keyframe_insert("location", frame=1)
    arm.animation_data.action = None


def grip():
    names = [n for n, _, _, _, k in plan if k == "finger"]
    for n in names:
        arm.pose.bones[n].rotation_quaternion = Matrix.Rotation(math.radians(70), 3, "X").to_quaternion()
    return names


def blink():
    names = [n for n, _, _, _, k in plan if k == "lid"]
    for n in names:
        tip_down(n, 80)
    return names


def talk():
    tip_down("Jaw", 25)
    return ["Jaw"]


def make_clip(action_name, keys):
    """A state clip: keys is a list of (frame, {bone: (axis, degrees)}), each a turn in the bone's own space."""
    set_rest_pose()
    arm.animation_data_create()
    action = bpy.data.actions.new(action_name)
    action.use_fake_user = True
    arm.animation_data.action = action
    for frame, turns in keys:
        for name, (axis, degrees) in turns.items():
            pb = arm.pose.bones[name]
            pb.rotation_quaternion = Matrix.Rotation(math.radians(degrees), 3, axis).to_quaternion()
            pb.keyframe_insert("rotation_quaternion", frame=frame)
    arm.animation_data.action = None


tail = [n for n, _, _, _, k in plan if k == "tail"]
# Idle: a slow up-and-down wave, 2 s a loop. Walk: a side-to-side swing, one per stride. Dead: droops and stays.
make_clip("b3d_idle", [(f, {n: ("X", d * (1 + i * 0.5)) for i, n in enumerate(tail)})
                        for f, d in ((1, 0), (13, 15), (25, 0), (37, -15), (49, 0))])
make_clip("b3d_walk", [(f, {n: ("Z", d) for n in tail}) for f, d in ((1, 0), (7, 30), (13, 0), (19, -30), (25, 0))])
make_clip("b3d_dead", [(1, {n: ("X", 40) for n in tail})])
make_action("b3d_grip", grip)
make_action("b3d_blink", blink)
make_action("b3d_talk", talk)
set_rest_pose()
bpy.ops.object.mode_set(mode="OBJECT")

# Spring bones (docs/custom-rigs.md): the antennae lag, swing and droop a little. The glTF exporter writes the
# custom properties of the bone (Bone tab), not of the pose bone.
for name, _, _, _, kind in plan:
    if kind != "antenna":
        continue
    bone = arm.data.bones[name]
    bone["b3d_driver"] = "spring"
    bone["b3d_stiffness"] = 2.5
    bone["b3d_damping"] = 0.3
    bone["b3d_gravity"] = 0.3
    bone["b3d_max_angle"] = 70.0
for name, _, _, _, kind in plan:
    bone = arm.data.bones[name]
    if kind == "finger":
        bone["b3d_driver"] = "grip"
    elif kind == "eye":
        bone["b3d_driver"] = "look"
        bone["b3d_cone"] = 35.0
    elif kind == "lid":
        bone["b3d_driver"] = "blink"
        bone["b3d_interval"] = 2.5
    elif kind == "jaw":
        bone["b3d_driver"] = "talk"
    elif kind == "tail":
        bone["b3d_driver"] = "clip"

bpy.ops.export_scene.gltf(
    filepath=out, export_format="GLB", export_extras=True, export_animations=True, export_animation_mode="ACTIONS", export_force_sampling=False,
    export_rest_position_armature=False, export_skins=True, export_yup=True)
print(f"wrote {out}: {len(arm.data.bones)} bones, {len(plan)} extra")
