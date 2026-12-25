"""Builds the Fingered Human example bodies with the Blender add-on's Custom Rig tool, the way a modder would by
hand: import a stock body, add the Fingers preset, give each finger a mesh and cut the stock mitten back to a palm,
record the grip pose, check, export.

Run by Build-Example.ps1:
    blender --background --factory-startup --python build_fingered_human.py -- <add-on folder> <Barotrauma 3D folder>
        <staging game folder> <mod name>

The add-on exports into <staging game folder>/LocalMods/<mod name>/, which Build-Example.ps1 has filled from Source/.
"""
import math
import sys

import bmesh
import bpy
from mathutils import Matrix, Quaternion, Vector
from mathutils.kdtree import KDTree

addon_root, b3d_root, staging, mod_name = sys.argv[sys.argv.index("--") + 1:][:4]
sys.path.insert(0, addon_root)
import addon_utils  # noqa: E402

REST_CURL, GRIP_CURL = 12.0, 75.0  # degrees per finger joint: relaxed (the exported pose) and closed
SIDES = 8


def log(text):
    print(f"build_fingered_human: {text}")


def run(operator, **properties):
    result = operator(**properties)
    if result != {"FINISHED"}:
        raise SystemExit(f"{operator.idname_py()} failed: {result}")


def hand_mesh(hand_name):
    return next(ob for ob in bpy.context.scene.objects if ob.type == "MESH" and ob.get("rig_limb") == hand_name)


def trim_mitten(rig, hand_name, bones):
    """Cuts the stock mitten off at the knuckles, so the fingers make the lower hand, and closes the cut."""
    hand = hand_mesh(hand_name)
    knuckles = [rig.matrix_world @ rig.data.bones[n].head_local for n in bones if n.endswith("_0")]
    wrist = rig.matrix_world @ rig.data.bones[hand_name].head_local
    point = sum(knuckles, Vector()) / len(knuckles)
    down = (point - wrist).normalized()
    to_local = hand.matrix_world.inverted()
    bm = bmesh.new()
    bm.from_mesh(hand.data)
    before = len(bm.verts)
    cut = bmesh.ops.bisect_plane(bm, geom=bm.verts[:] + bm.edges[:] + bm.faces[:], dist=1e-5,
                                 plane_co=to_local @ point, plane_no=(to_local.to_3x3() @ down).normalized(),
                                 clear_outer=True)
    edges = [e for e in cut["geom_cut"] if isinstance(e, bmesh.types.BMEdge)]
    if edges:
        bmesh.ops.holes_fill(bm, edges=edges)
    bm.to_mesh(hand.data)
    bm.free()
    log(f"{hand_name}: mitten cut at the knuckles, {before} -> {len(hand.data.vertices)} vertices")


def finger_mesh(rig, hand_name, bones):
    """Tapered tubes along each finger bone, weighted to it, textured like the middle of the hand."""
    hand = hand_mesh(hand_name)
    uv = hand.data.uv_layers.active.data
    hand_points, hand_uv = KDTree(len(hand.data.vertices)), {}
    for loop in hand.data.loops:
        hand_uv.setdefault(loop.vertex_index, uv[loop.index].uv.copy())
    # The edge of a body-part sprite is its dark, partly transparent outline: pull UVs toward the hand's middle.
    uv_centre = sum(hand_uv.values(), Vector((0.0, 0.0))) / max(len(hand_uv), 1)
    for v in hand.data.vertices:
        hand_points.insert(hand.matrix_world @ v.co, v.index)
    hand_points.balance()
    lo = Vector(map(min, *(hand.matrix_world @ v.co for v in hand.data.vertices)))
    hi = Vector(map(max, *(hand.matrix_world @ v.co for v in hand.data.vertices)))
    radius = max((hi - lo).length * 0.045, 0.004)

    bm = bmesh.new()
    deform = bm.verts.layers.deform.verify()
    uv_layer = bm.loops.layers.uv.verify()
    for index, name in enumerate(bones):
        bone = rig.data.bones[name]
        head, tail = rig.matrix_world @ bone.head_local, rig.matrix_world @ bone.tail_local
        axis = (tail - head).normalized()
        side = axis.orthogonal().normalized()
        up = axis.cross(side)
        tip = not bone.children
        rings = []
        for t, scale in ((0.0, 1.0), (1.0, 0.8 if not tip else 0.6)):
            centre = head.lerp(tail, t)
            ring = []
            for k in range(SIDES):
                a = 2 * math.pi * k / SIDES
                v = bm.verts.new(centre + (side * math.cos(a) + up * math.sin(a)) * radius * scale)
                v[deform][index] = 1.0
                ring.append(v)
            rings.append(ring)
        for k in range(SIDES):
            n = (k + 1) % SIDES
            bm.faces.new((rings[0][k], rings[0][n], rings[1][n], rings[1][k]))
        bm.faces.new(list(reversed(rings[0])))
        bm.faces.new(rings[1])
    for face in bm.faces:
        for loop in face.loops:
            _co, nearest, _d = hand_points.find(loop.vert.co)
            loop[uv_layer].uv = hand_uv.get(nearest, uv_centre).lerp(uv_centre, 0.75)
    bm.normal_update()
    mesh = bpy.data.meshes.new(f"{hand_name}Fingers")
    bm.to_mesh(mesh)
    bm.free()
    for poly in mesh.polygons:
        poly.use_smooth = True
    mesh.materials.append(hand.active_material)
    ob = bpy.data.objects.new(f"{hand.name}Fingers", mesh)
    bpy.context.scene.collection.objects.link(ob)
    for name in bones:
        ob.vertex_groups.new(name=name)
    # Drawn, hidden and severed with the hand. Not rig_limb = the hand itself: the game takes a limb's palm
    # (where held items sit) from the centre of the mesh carrying that limb.
    ob["rig_limb"] = bones[0]
    ob.parent = rig
    ob.matrix_parent_inverse = rig.matrix_world.inverted()
    ob.modifiers.new("Armature", "ARMATURE").object = rig
    return ob


def curl(rig, names, degrees):
    for name in names:
        rig.pose.bones[name].rotation_quaternion = Quaternion((1, 0, 0), math.radians(degrees))


def build(sex):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    if not addon_utils.enable("barotrauma3d_tools", default_set=True):
        raise SystemExit("could not enable the Barotrauma 3D Tools add-on")
    prefs = bpy.context.preferences.addons["barotrauma3d_tools"].preferences
    prefs.game_dir, prefs.b3d_mod_dir = staging, b3d_root
    scene = bpy.context.scene
    scene.b3d.mod_name = mod_name
    from barotrauma3d_tools import studio_rig

    run(bpy.ops.b3d.rig_import_body, sex=sex)
    rig = studio_rig.find_rig(bpy.context)
    state = scene.b3d_rig
    state.preset, state.hands, state.fingers, state.segments = "FINGERS", "BOTH", 5, 3
    run(bpy.ops.b3d.rig_add_bones)
    fingers = {side: [b.name for b in rig.data.bones if b.name.startswith(f"{side}Finger")]
               for side in ("LeftHand", "RightHand")}
    for side, names in fingers.items():
        finger_mesh(rig, side, names)
        trim_mitten(rig, side, names)
    every = fingers["LeftHand"] + fingers["RightHand"]

    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode="POSE")
    curl(rig, every, REST_CURL)
    run(bpy.ops.b3d.rig_pose_edit, pose="b3d_grip")
    curl(rig, every, GRIP_CURL)
    run(bpy.ops.b3d.rig_pose_save)

    run(bpy.ops.b3d.rig_check)
    for message in state.messages:
        log(f"{sex} check {message.level.lower()}: {message.text}")
    run(bpy.ops.b3d.rig_export)
    log(f"exported Human_{sex}.glb: {len(rig.data.bones)} bones, {len(every)} fingers")


for body in ("Male", "Female"):
    build(body)
