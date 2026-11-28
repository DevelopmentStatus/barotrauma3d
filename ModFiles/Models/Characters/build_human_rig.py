"""Armature + skinning for the per-limb humans, so the game can drive them from
the Barotrauma ragdoll.

Run inside Blender after build_human_base / hair / accessories / outfits /
headgear (it re-runs safely):
    ns = {}; exec(open(r"<this file>").read(), ns); ns["RIG_RESULT"]

Barotrauma has no keyframed animation: every limb is a physics body moved
procedurally. The game copies each limb body's position/rotation onto the bone
of the same name; this rig only exists so that elbows, knees, hips and
shoulders bend smoothly instead of opening gaps between rigid pieces.

- <Sex>_Rig: one deform bone per ragdoll limb, named after the limb type
  (Torso, Head, LeftForearm, ...), hierarchy = HumanDefaultRagdoll.xml joints.
  Bone heads sit on the limb pivots (the limb objects' origins).
- Bone roll puts every bone's local Z on world -Y, so a positive local-Z
  rotation equals a positive (counter-clockwise) Barotrauma joint angle.
  Limit Rotation constraints mirror the XML joint limits (posing aid only;
  glTF does not export constraints and the game's physics enforces them).
- Every mesh worn on a limb (body, hair, beard, face accessories, outfits,
  headgear, glass) is parented to the rig with an Armature modifier: weight 1
  on its limb's bone, blended linearly with the neighbouring bone near the
  joints listed in BLEND.
"""
import math
import os
import xml.etree.ElementTree as ET

import bpy
import mathutils

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Characters"
RAGDOLL = (r"A:\gameassets\barotrauma3d\build\test-game\Content\Characters\Human"
           r"\Ragdolls\HumanDefaultRagdoll.xml")
SEXES = globals().get("SEXES", ("Male", "Female"))
PIECE_COLLECTIONS = ("Human_{s}", "Human_{s}_Hair", "Human_{s}_Beard", "Human_{s}_FaceAttachment",
                     "Outfits_{s}", "Headgear_{s}")

# Joint blending, keyed by the child limb kind: (band on the child side,
# band on the parent side) in metres, measured in the side (X/Z) plane from
# the joint. At the joint itself a vertex is 50/50.
BLEND = {
    "Forearm": (0.045, 0.045),    # elbow
    "Leg":     (0.05, 0.05),      # knee
    "Thigh":   (0.04, 0.0),       # hip: waist stays rigid
    "Arm":     (0.03, 0.0),       # shoulder (free joint): torso stays rigid
}


def limb_kind(t):
    for k in ("Forearm", "Arm", "Hand", "Thigh", "Leg", "Foot"):
        if t.endswith(k):
            return k
    return t


def parse_joints():
    root = ET.parse(RAGDOLL).getroot()
    types = {int(el.get("ID")): el.get("Type") for el in root.iter() if el.tag.lower() == "limb"}
    joints = {}
    for el in root.iter():
        if el.tag.lower() != "joint":
            continue
        child = types[int(el.get("Limb2"))]
        joints[child] = dict(
            parent=types[int(el.get("Limb1"))],
            limit=el.get("LimitEnabled", "True") == "True",
            lower=float(el.get("LowerLimit", "0")), upper=float(el.get("UpperLimit", "0")),
            weld=el.get("WeldJoint", "False") == "True")
    return joints


def limb_objects(sex):
    return {o["limb_type"]: o for o in bpy.data.collections[f"Human_{sex}"].objects
            if o.type == "MESH" and "limb_type" in o}


def bbox_centre(o):
    pts = [o.matrix_world @ mathutils.Vector(c) for c in o.bound_box]
    return sum(pts, mathutils.Vector()) / 8.0


def build_armature(sex, limbs, joints):
    root = bpy.data.objects[f"{sex}_Root"]
    name = f"{sex}_Rig"
    old = bpy.data.objects.get(name)
    if old is not None:
        for o in list(old.children):                  # keep world transforms of the skinned pieces
            mw = o.matrix_world.copy()
            o.parent = None
            o.matrix_world = mw
        data = old.data
        bpy.data.objects.remove(old, do_unlink=True)
        bpy.data.armatures.remove(data)
    arm = bpy.data.armatures.new(name)
    arm.display_type = "STICK"
    rig = bpy.data.objects.new(name, arm)
    bpy.data.collections[f"Human_{sex}"].objects.link(rig)
    rig.parent = root
    rig.matrix_world = root.matrix_world.copy()
    rig.show_in_front = True

    vl = bpy.context.view_layer
    for o in vl.objects:
        o.select_set(False)
    rig.hide_set(False)
    vl.objects.active = rig
    rig.select_set(True)
    bpy.ops.object.mode_set(mode="EDIT")
    inv = rig.matrix_world.inverted()
    children = {}
    for t, j in joints.items():
        children.setdefault(j["parent"], []).append(t)
    head_of = {t: inv @ o.matrix_world.translation for t, o in limbs.items()}
    eb = {}
    for t, o in limbs.items():
        b = arm.edit_bones.new(t)
        h = head_of[t]
        kids = children.get(t, [])
        if t == "Torso":
            tail = head_of["Head"]
        elif kids:
            tail = sum((head_of[k] for k in kids), mathutils.Vector()) / len(kids)
            tail.y = h.y
        else:                                          # end limb: through the mesh centre
            tail = h + (inv @ bbox_centre(o) - h) * 2.0
            tail.y = h.y
        if (tail - h).length < 0.02:
            tail = h + mathutils.Vector((0.0, 0.0, 0.05))
        b.head, b.tail = h, tail
        b.align_roll(mathutils.Vector((0.0, -1.0, 0.0)))
        b.use_deform = True
        eb[t] = b
    for t, j in joints.items():
        eb[t].parent = eb[j["parent"]]
        eb[t].use_connect = False
    bpy.ops.object.mode_set(mode="OBJECT")

    # Posing aid: planar rotation within the XML joint limits.
    for pb in rig.pose.bones:
        pb.rotation_mode = "XYZ"
        j = joints.get(pb.name)
        if j is None:                                  # Torso = root, moves freely
            continue
        c = pb.constraints.new("LIMIT_ROTATION")
        c.owner_space = "LOCAL"
        c.use_limit_x = c.use_limit_y = True
        c.min_x = c.max_x = c.min_y = c.max_y = 0.0
        if j["weld"]:
            c.use_limit_z, c.min_z, c.max_z = True, 0.0, 0.0
        elif j["limit"]:
            c.use_limit_z = True
            c.min_z, c.max_z = math.radians(j["lower"]), math.radians(j["upper"])
    return rig


def piece_limb(o, limbs):
    """Limb type a mesh is worn on: its own tag, else up the parent chain."""
    p = o
    while p is not None:
        for key in ("limb_type", "limb", "attach_limb"):
            if key in p and p[key] in limbs:
                return p[key]
        p = p.parent
    return None


def skin(o, limb, rig, limbs, joints, children):
    mw = o.matrix_world.copy()
    o.parent = rig
    o.parent_type = "OBJECT"
    o.matrix_world = mw
    for vg in list(o.vertex_groups):
        if vg.name in limbs or vg.name == "Torso":
            o.vertex_groups.remove(vg)
    for m in [m for m in o.modifiers if m.type == "ARMATURE"]:
        o.modifiers.remove(m)
    mod = o.modifiers.new("Rig", "ARMATURE")
    mod.object = rig
    mod.use_vertex_groups = True
    mod.use_bone_envelopes = False

    me = o.data
    world = [mw @ v.co for v in me.vertices]
    weights = [{limb: 1.0} for _ in world]

    def blend(other, joint_pt, band):
        if band <= 0.0:
            return
        for i, p in enumerate(world):
            d = math.hypot(p.x - joint_pt.x, p.z - joint_pt.z)
            if d < band:
                w = 0.5 * (1.0 - d / band)
                weights[i] = {limb: 1.0 - w, other: w}

    j = joints.get(limb)
    if j is not None and limb_kind(limb) in BLEND:            # joint to the parent
        blend(j["parent"], limbs[limb].matrix_world.translation, BLEND[limb_kind(limb)][0])
    for kid in children.get(limb, []):                          # joints to the children
        if limb_kind(kid) in BLEND:
            blend(kid, limbs[kid].matrix_world.translation, BLEND[limb_kind(kid)][1])

    groups = {}
    for i, ws in enumerate(weights):
        for b, w in ws.items():
            g = groups.get(b) or o.vertex_groups.new(name=b)
            groups[b] = g
            g.add([i], w, "REPLACE")
    o["rig_limb"] = limb


def build_all():
    joints = parse_joints()
    children = {}
    for t, j in joints.items():
        children.setdefault(j["parent"], []).append(t)
    out = {}
    for sex in SEXES:
        limbs = limb_objects(sex)
        rig = build_armature(sex, limbs, joints)
        n, missing = 0, []
        seen = set()
        for pat in PIECE_COLLECTIONS:
            col = bpy.data.collections.get(pat.format(s=sex))
            if col is None:
                continue
            for c in [col] + list(col.children_recursive):
                for o in c.objects:
                    if o.type != "MESH" or o.name in seen:
                        continue
                    seen.add(o.name)
                    limb = piece_limb(o, limbs)
                    if limb is None:
                        missing.append(o.name)
                        continue
                    skin(o, limb, rig, limbs, joints, children)
                    n += 1
        out[sex] = dict(bones=len(rig.data.bones), skinned=n, missing=missing[:10])
    return out


if globals().get("RUN_BUILD", True):
    RIG_RESULT = build_all()
