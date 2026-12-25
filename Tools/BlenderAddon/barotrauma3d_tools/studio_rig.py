"""Custom Rig workspace: extra bones on a human body or creature rig, their drivers, named poses and state clips,
checks, and export as a body GLB the game poses (docs/custom-rigs.md).

Everything is stored the way the game reads it: drivers and their settings as bone (not pose-bone) custom
properties, named poses and state clips as actions with a fake user. The armature's current pose is the pose the
extra bones are exported in. Editing a pose or clip stashes that pose on the armature and puts it back afterwards.
"""

import json
import re
import sys

import bpy
from bpy.props import BoolProperty, CollectionProperty, EnumProperty, FloatProperty, IntProperty, StringProperty
from bpy.types import Operator, PropertyGroup
from mathutils import Quaternion, Vector

addon = sys.modules[__package__]

# ---- What the game knows ----------------------------------------------------------------------------------------

HUMAN_BONES = ("Torso", "Head", "Waist", "LeftArm", "LeftForearm", "LeftHand", "RightArm", "RightForearm", "RightHand",
               "LeftThigh", "LeftLeg", "LeftFoot", "RightThigh", "RightLeg", "RightFoot")
CREATURE_BONE = re.compile(r"L\d+_")
PALETTE = 59  # bone slots one GPU palette holds; past it the game splits draws

# Driver -> its numeric settings: (key, default, min, max, label, description).
NUMBERS = {
    "spring": (("b3d_stiffness", 3.0, 0.2, 10.0, "Stiffness", "Swings per second (Hz): low is floppy, high is stiff"),
               ("b3d_damping", 0.4, 0.05, 2.0, "Damping", "How fast swinging dies down; 1 settles without overshoot"),
               ("b3d_gravity", 0.0, -2.0, 2.0, "Gravity", "Droop as a share of real gravity; negative floats up"),
               ("b3d_max_angle", 60.0, 1.0, 180.0, "Max Angle", "Furthest swing from the pose, in degrees")),
    "look": (("b3d_cone", 35.0, 1.0, 90.0, "Cone", "Largest turn toward the look target, in degrees"),),
    "blink": (("b3d_interval", 4.0, 0.5, 30.0, "Interval", "Mean seconds between blinks"),),
}
POSE_DRIVERS = ("grip", "blink", "talk")
DRIVERS = (
    ("static", "Static", "Holds its exported pose under its parent"),
    ("spring", "Spring", "Lags, swings and droops: tails, antennae, hair, cloth"),
    ("look", "Look", "Turns toward where the character looks: eyes, head lamps"),
    ("blink", "Blink", "Blends to the blink pose on a random timer: eyelids"),
    ("grip", "Grip", "Blends to the grip pose while its hand holds an item: fingers"),
    ("talk", "Talk", "Opens to the talk pose while the character talks: jaw, mouth"),
    ("clip", "Clip", "Moved only by state clips (any bone a clip keys plays it)"),
)
DRIVER_KEYS = {"b3d_driver", "b3d_pose", "b3d_hand", *(n[0] for group in NUMBERS.values() for n in group)}
STATES = ("idle", "walk", "run", "swim", "climb", "hold", "aim", "use", "ragdoll", "dead")
STATE_HELP = {
    "idle": "Always; the fallback when no other clip applies", "walk": "Moving; one loop per stride",
    "run": "Moving fast; one loop per stride (falls back to walk)", "swim": "In water; one loop per stride",
    "climb": "On a ladder", "hold": "Holding an item", "aim": "Aiming a held item (falls back to hold)",
    "use": "Using or firing a held item (falls back to hold)", "ragdoll": "Unconscious or ragdolled; plays once",
    "dead": "Dead; plays once and holds (falls back to ragdoll)",
}
STASH = "b3d_rig_stash"        # the exported pose while a pose or clip is edited
PREVIEW = "b3d_rig_preview"    # the exported pose while a named pose is previewed
EDITING = "b3d_rig_editing"    # the action being edited


# ---- Rig helpers ------------------------------------------------------------------------------------------------

def find_rig(context):
    """The armature being worked on: the active object, the active object's armature, or the only armature."""
    ob = context.object
    if ob is not None and ob.type == "ARMATURE":
        return ob
    if ob is not None and ob.type == "MESH":
        for mod in ob.modifiers:
            if mod.type == "ARMATURE" and mod.object is not None:
                return mod.object
        if ob.parent is not None and ob.parent.type == "ARMATURE":
            return ob.parent
    rigs = [o for o in context.scene.objects if o.type == "ARMATURE"]
    return rigs[0] if len(rigs) == 1 else None


def is_human(rig):
    names = set(rig.data.bones.keys())
    return all(name in names for name in HUMAN_BONES)


def driven(rig, name):
    """Whether the ragdoll moves this bone (a stock human limb, or a creature L<id>_ bone)."""
    return name in HUMAN_BONES if is_human(rig) else bool(CREATURE_BONE.match(name))


def driven_ancestor(rig, bone):
    parent = bone.parent
    while parent is not None and not driven(rig, parent.name):
        parent = parent.parent
    return parent


def extra_bones(rig):
    return [b for b in rig.data.bones if not driven(rig, b.name)]


def driver_of(bone):
    value = bone.get("b3d_driver")
    return str(value).lower() if isinstance(value, str) else "static"


def pose_name(bone):
    value = bone.get("b3d_pose")
    return value if isinstance(value, str) and value else f"b3d_{driver_of(bone)}"


def skinned_meshes(context, rig):
    result = []
    for ob in context.scene.objects:
        if ob.type != "MESH" or "b3d_limb" in ob or ob.get("b3d_facing_guide"):
            continue
        if any(m.type == "ARMATURE" and m.object == rig for m in ob.modifiers) or ob.parent == rig:
            result.append(ob)
    return result


def action_fcurves(action):
    """F-curves of an action, for both layered (Blender 4.4+) and legacy actions."""
    layers = getattr(action, "layers", None)
    if layers is not None and len(layers):
        for layer in layers:
            for strip in layer.strips:
                for bag in getattr(strip, "channelbags", []):
                    yield from bag.fcurves
        return
    yield from getattr(action, "fcurves", [])


BONE_PATH = re.compile(r'pose\.bones\["(.+?)"\]\.(\w+)')


def keyed_bones(action):
    """Bone name -> {property: {index: first key value}} for an action's keyed pose bones."""
    result = {}
    for curve in action_fcurves(action):
        match = BONE_PATH.match(curve.data_path)
        if not match or not curve.keyframe_points:
            continue
        name, prop = match.group(1), match.group(2)
        result.setdefault(name, {}).setdefault(prop, {})[curve.array_index] = curve.keyframe_points[0].co[1]
    return result


def action_range(action):
    keys = [p.co[0] for c in action_fcurves(action) for p in c.keyframe_points]
    return (min(keys), max(keys)) if keys else (0.0, 0.0)


def rotation_of(pb):
    if pb.rotation_mode == "QUATERNION":
        return pb.rotation_quaternion.copy()
    if pb.rotation_mode == "AXIS_ANGLE":
        angle, *axis = pb.rotation_axis_angle
        return Quaternion(Vector(axis), angle)
    return pb.rotation_euler.to_quaternion()


def set_rotation(pb, q):
    if pb.rotation_mode == "QUATERNION":
        pb.rotation_quaternion = q
    elif pb.rotation_mode == "AXIS_ANGLE":
        axis, angle = q.to_axis_angle()
        pb.rotation_axis_angle = (angle, *axis)
    else:
        pb.rotation_euler = q.to_euler(pb.rotation_mode)


def rotation_path(pb):
    return {"QUATERNION": "rotation_quaternion", "AXIS_ANGLE": "rotation_axis_angle"}.get(pb.rotation_mode, "rotation_euler")


def select_bone(pb, value):
    """Pose-bone selection: on the pose bone from Blender 5, on its bone before."""
    if hasattr(pb, "select"):
        pb.select = value
    else:
        pb.bone.select = value


def stash_pose(rig, key):
    data = {}
    for pb in rig.pose.bones:
        data[pb.name] = {"l": list(pb.location), "q": list(rotation_of(pb)), "s": list(pb.scale)}
    rig[key] = json.dumps(data)


def restore_pose(rig, key):
    raw = rig.get(key)
    if not isinstance(raw, str):
        return False
    for name, values in json.loads(raw).items():
        pb = rig.pose.bones.get(name)
        if pb is None:
            continue
        pb.location = values["l"]
        set_rotation(pb, Quaternion(values["q"]))
        pb.scale = values["s"]
    del rig[key]
    return True


def apply_keys(rig, action, names=None):
    """Poses the bones an action keys at their first key (every bone it keys, or only <names>)."""
    for name, props in keyed_bones(action).items():
        pb = rig.pose.bones.get(name)
        if pb is None or names is not None and name not in names:
            continue
        for prop, values in props.items():
            if prop not in ("location", "rotation_quaternion", "rotation_euler", "rotation_axis_angle", "scale"):
                continue
            target = getattr(pb, prop)
            for index, value in values.items():
                if index < len(target):
                    target[index] = value


def target_rotation(pb, props, base):
    """The rotation an action's keys give a bone, starting from <base> for unkeyed parts."""
    if "rotation_quaternion" in props:
        q = Quaternion(base)
        for i, v in props["rotation_quaternion"].items():
            q[i] = v
        return q.normalized()
    if "rotation_euler" in props:
        e = base.to_euler(pb.rotation_mode if pb.rotation_mode not in ("QUATERNION", "AXIS_ANGLE") else "XYZ")
        for i, v in props["rotation_euler"].items():
            e[i] = v
        return e.to_quaternion()
    if "rotation_axis_angle" in props:
        angle, *axis = (props["rotation_axis_angle"].get(i, d) for i, d in enumerate((0.0, 0.0, 1.0, 0.0)))
        return Quaternion(Vector(axis), angle)
    return base


def busy(rig):
    """What is being edited on this rig, if anything."""
    if rig is None:
        return None
    if isinstance(rig.get(EDITING), str):
        return rig[EDITING]
    if isinstance(rig.get(PREVIEW), str):
        return "preview"
    return None


def end_preview(context, rig):
    if rig is not None and restore_pose(rig, PREVIEW):
        state = context.scene.b3d_rig
        state["preview_weight"] = 0.0


def object_mode(context, rig, mode):
    if context.object is not None and context.object.mode != "OBJECT" and context.object != rig:
        bpy.ops.object.mode_set(mode="OBJECT")
    for ob in context.selected_objects:
        ob.select_set(False)
    rig.hide_set(False)
    rig.select_set(True)
    context.view_layer.objects.active = rig
    if rig.mode != mode:
        bpy.ops.object.mode_set(mode=mode)


# ---- State ------------------------------------------------------------------------------------------------------

def update_preview(state, context):
    rig = find_rig(context)
    if rig is None or isinstance(rig.get(EDITING), str):
        return
    weight = state.preview_weight
    if weight <= 0.0:
        restore_pose(rig, PREVIEW)
        return
    action = bpy.data.actions.get(state.preview_pose)
    if action is None:
        return
    if not isinstance(rig.get(PREVIEW), str):
        stash_pose(rig, PREVIEW)
    base = json.loads(rig[PREVIEW])
    for name, props in keyed_bones(action).items():
        pb = rig.pose.bones.get(name)
        if pb is None or name not in base or driven(rig, name):
            continue
        b = base[name]
        bq = Quaternion(b["q"])
        loc = Vector(b["l"]).lerp(Vector([props.get("location", {}).get(i, b["l"][i]) for i in range(3)]), weight)
        scale = Vector(b["s"]).lerp(Vector([props.get("scale", {}).get(i, b["s"][i]) for i in range(3)]), weight)
        pb.location, pb.scale = loc, scale
        set_rotation(pb, bq.slerp(target_rotation(pb, props, bq), weight))


def preview_items(_state, _context):
    names = sorted(a.name for a in bpy.data.actions if a.name in ("b3d_grip", "b3d_blink", "b3d_talk")
                   or a.get("b3d_named_pose"))
    preview_items.cache = [(n, n, f"Preview {n}") for n in names] or [("", "No named poses yet", "")]
    return preview_items.cache


class B3DRigMessage(PropertyGroup):
    level: StringProperty()
    text: StringProperty()


class B3DRigState(PropertyGroup):
    body: EnumProperty(name="Body", items=[
        ("Male", "Human (male)", "Exports Barotrauma3D/Models/Characters/Human_Male.glb"),
        ("Female", "Human (female)", "Exports Barotrauma3D/Models/Characters/Human_Female.glb"),
    ])
    preset: EnumProperty(name="Add", items=[
        ("FINGERS", "Fingers", "Finger chains on a hand, set to grip"),
        ("EYES", "Eyes", "Two eye bones on the head, set to look"),
        ("LIDS", "Eyelids", "Two eyelid bones on the head, set to blink"),
        ("JAW", "Jaw", "A jaw bone on the head, set to talk"),
        ("CHAIN", "Chain", "A chain of bones from the 3D cursor: a tail, antenna, ear or hair strand"),
    ])
    parent: StringProperty(name="Parent", description="Bone the new bones hang from")
    hands: EnumProperty(name="Hands", items=[
        ("BOTH", "Both", "Left and right hand"), ("LEFT", "Left", "LeftHand"), ("RIGHT", "Right", "RightHand"),
        ("PARENT", "Parent Bone", "The bone chosen as parent"),
    ])
    fingers: IntProperty(name="Fingers", default=5, min=1, max=8)
    segments: IntProperty(name="Segments", default=3, min=1, max=32, description="Bones per finger or chain")
    length: FloatProperty(name="Segment Length", default=0.05, min=0.002, max=2.0, unit="LENGTH")
    direction: EnumProperty(name="Direction", items=[
        ("BACK", "Back", ""), ("UP", "Up", ""), ("DOWN", "Down", ""), ("FORWARD", "Forward", ""),
        ("LEFT", "Left", "The character's left"), ("RIGHT", "Right", "The character's right"),
    ])
    prefix: StringProperty(name="Name", default="Tail", description="Chain bones are named <Name>_0, <Name>_1, …")
    chain_driver: EnumProperty(name="Driver", default="spring", items=[d for d in DRIVERS if d[0] in ("static", "spring", "clip")])
    pose: EnumProperty(name="Pose", items=[
        ("b3d_grip", "Grip", "Fingers closed around a held item"),
        ("b3d_blink", "Blink", "Eyelids closed"),
        ("b3d_talk", "Talk", "Jaw or mouth open"),
    ])
    state: EnumProperty(name="State", items=[(s, s.title(), STATE_HELP[s]) for s in STATES])
    preview_pose: EnumProperty(name="Preview", items=preview_items)
    preview_weight: FloatProperty(name="Blend", min=0.0, max=1.0, subtype="FACTOR", update=update_preview,
                                  description="Blend the extra bones from their exported pose toward the named pose "
                                              "(preview only; set back to 0 to restore)")
    messages: CollectionProperty(type=B3DRigMessage)
    checked: BoolProperty()


# ---- Body -------------------------------------------------------------------------------------------------------

class B3D_OT_rig_import_body(Operator):
    bl_idname = "b3d.rig_import_body"
    bl_label = "Import Human Body"
    bl_description = "Import Barotrauma 3D's stock human body to add bones to"
    bl_options = {"REGISTER", "UNDO"}

    sex: EnumProperty(items=[("Male", "Male", ""), ("Female", "Female", "")])

    def execute(self, context):
        try:
            roots = addon.gamedata.model_roots(addon.game_dir(), bpy.path.abspath(addon.prefs().b3d_mod_dir))
        except Exception as error:  # noqa: BLE001
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        path = next((root / "Characters" / f"Human_{self.sex}.glb" for _, root in roots
                     if (root / "Characters" / f"Human_{self.sex}.glb").is_file()), None)
        if path is None:
            self.report({"ERROR"}, f"Human_{self.sex}.glb not found; set the Barotrauma 3D mod folder in Setup.")
            return {"CANCELLED"}
        if context.object is not None and context.object.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        added = addon.import_glb(context, path, f"Characters/Human_{self.sex}")
        rig = next((ob for ob in added if ob.type == "ARMATURE"), None)
        if rig is not None:
            context.view_layer.objects.active = rig
        context.scene.b3d_rig.body = self.sex
        self.report({"INFO"}, f"Imported {path.name} ({len(added)} objects).")
        return {"FINISHED"}


# ---- Adding bones -----------------------------------------------------------------------------------------------

AXES = {"BACK": Vector((-1, 0, 0)), "UP": Vector((0, 0, 1)), "DOWN": Vector((0, 0, -1)), "FORWARD": Vector((1, 0, 0)),
        "LEFT": Vector((0, 1, 0)), "RIGHT": Vector((0, -1, 0))}
FORWARD = Vector((1, 0, 0))


def weighted_points(context, rig, bone_name):
    """World positions of the vertices weighted to a bone, or the bone's head and tail."""
    points = []
    for ob in skinned_meshes(context, rig):
        group = ob.vertex_groups.get(bone_name)
        if group is None:
            continue
        for v in ob.data.vertices:
            if any(g.group == group.index and g.weight > 0.3 for g in v.groups):
                points.append(ob.matrix_world @ v.co)
    if not points:
        bone = rig.data.bones[bone_name]
        points = [rig.matrix_world @ bone.head_local, rig.matrix_world @ bone.tail_local]
    return points


def weighted_box(context, rig, bone_name):
    """World bounding box of the vertices weighted to a bone, or of the bone itself."""
    points = weighted_points(context, rig, bone_name)
    lo = Vector((min(p.x for p in points), min(p.y for p in points), min(p.z for p in points)))
    hi = Vector((max(p.x for p in points), max(p.y for p in points), max(p.z for p in points)))
    return lo, hi


def unique(rig, name, taken):
    if name not in rig.data.bones and name not in taken:
        return name
    i = 1
    while f"{name}.{i:03d}" in rig.data.bones or f"{name}.{i:03d}" in taken:
        i += 1
    return f"{name}.{i:03d}"


def plan_bones(context, rig, state):
    """[(name, parent, head, tail, driver, settings)] in world space for the chosen preset."""
    plan, taken = [], set()

    def add(name, parent, head, tail, driver, **settings):
        name = unique(rig, name, taken)
        taken.add(name)
        plan.append((name, parent, head, tail, driver, settings))
        return name

    def need(name):
        if name not in rig.data.bones:
            raise RuntimeError(f"Choose a parent bone: {name} is not in {rig.name}.")
        return name

    if state.preset == "FINGERS":
        if state.hands == "PARENT" or not is_human(rig):
            hands = [(need(state.parent), None)]
        else:
            hands = [(f"{s}Hand", s.lower()) for s in ("Left", "Right") if state.hands in ("BOTH", s.upper())]
        for hand, side in hands:
            points = weighted_points(context, rig, hand)
            centre = sum(points, Vector()) / len(points)
            wrist = rig.matrix_world @ rig.data.bones[hand].head_local
            down = (centre - wrist).normalized() if (centre - wrist).length > 1e-4 else Vector((0, 0, -1))
            across = (FORWARD - down * FORWARD.dot(down))
            across = across.normalized() if across.length > 1e-4 else Vector((0, 1, 0))
            # The hand's length from the wrist and width across the palm, from the mesh weighted to it.
            reach = max(max((p - wrist).dot(down) for p in points), 0.04)
            spread = [(p - wrist).dot(across) for p in points]
            width = max(max(spread) - min(spread), 0.03)
            middle = (max(spread) + min(spread)) / 2
            # Knuckles a little past the middle of the hand; the fingers fill the rest, ending where the hand ends.
            base = wrist + down * (reach * 0.55) + across * middle
            segment = reach * 0.45 / state.segments
            for f in range(state.fingers):
                offset = 0.0 if state.fingers == 1 else (f / (state.fingers - 1) - 0.5) * width * 0.7
                parent = hand
                for s in range(state.segments):
                    head = base + across * offset + down * (segment * s)
                    settings = {"b3d_hand": side} if side else {}
                    parent = add(f"{hand}Finger{f}_{s}", parent, head, head + down * segment, "grip", **settings)
    elif state.preset in ("EYES", "LIDS", "JAW"):
        head_bone = "Head" if "Head" in rig.data.bones and is_human(rig) else need(state.parent)
        lo, hi = weighted_box(context, rig, head_bone)
        c, size = (lo + hi) / 2, hi - lo
        length = max(size.x * 0.1, 0.01)
        if state.preset == "JAW":
            head = Vector((c.x, c.y, lo.z + size.z * 0.14))
            add("Jaw", head_bone, head, head + FORWARD * max(size.x * 0.25, 0.02), "talk")
        else:
            kind, name = ("look", "Eye") if state.preset == "EYES" else ("blink", "Lid")
            for side, sign in (("L", 1.0), ("R", -1.0)):
                head = Vector((hi.x - size.x * 0.05, c.y + sign * size.y * 0.2, c.z + size.z * 0.04))
                add(f"{name}_{side}", head_bone, head, head + FORWARD * length, kind)
    else:
        parent = need(state.parent)
        start = context.scene.cursor.location.copy()
        axis = AXES[state.direction]
        for s in range(state.segments):
            head = start + axis * (state.length * s)
            parent = add(f"{state.prefix}_{s}", parent, head, head + axis * state.length, state.chain_driver)
    return plan


def set_driver(bone, driver, settings=None):
    """Writes b3d_driver and its settings with defaults and slider ranges; removes other drivers' settings."""
    for key in list(bone.keys()):
        if key in DRIVER_KEYS:
            del bone[key]
    if driver != "static":
        bone["b3d_driver"] = driver
    for key, default, low, high, _label, description in NUMBERS.get(driver, ()):
        bone[key] = float(default)
        bone.id_properties_ui(key).update(min=low, max=high, soft_min=low, soft_max=high, default=default,
                                          description=description)
    if driver in POSE_DRIVERS:
        bone["b3d_pose"] = f"b3d_{driver}"
    if driver == "grip":
        hand = (settings or {}).get("b3d_hand")
        if not hand:
            node = bone
            while node is not None and not node.name.startswith(("Left", "Right")):
                node = node.parent
            hand = "right" if node is not None and node.name.startswith("Right") else "left"
        bone["b3d_hand"] = hand


class B3D_OT_rig_add_bones(Operator):
    bl_idname = "b3d.rig_add_bones"
    bl_label = "Add Bones"
    bl_description = "Add the chosen preset's bones to the rig, with their drivers set. Weight your meshes to them afterwards"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        rig = find_rig(context)
        state = context.scene.b3d_rig
        if rig is None:
            self.report({"ERROR"}, "Select the armature (import a human body or build a creature rig first).")
            return {"CANCELLED"}
        if busy(rig):
            self.report({"ERROR"}, "Finish editing the pose or clip first.")
            return {"CANCELLED"}
        if not state.parent and context.active_bone is not None and state.preset in ("CHAIN",):
            state.parent = context.active_bone.name
        try:
            plan = plan_bones(context, rig, state)
        except RuntimeError as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        mode = rig.mode if context.object == rig else "POSE"
        object_mode(context, rig, "EDIT")
        inv = rig.matrix_world.inverted()
        for name, parent, head, tail, _driver, _settings in plan:
            bone = rig.data.edit_bones.new(name)
            bone.head, bone.tail = inv @ head, inv @ tail
            bone.parent = rig.data.edit_bones[parent]
        bpy.ops.object.mode_set(mode="OBJECT")
        for name, _parent, _head, _tail, driver, settings in plan:
            set_driver(rig.data.bones[name], driver, settings)
            pb = rig.pose.bones[name]
            pb.rotation_mode = "QUATERNION"
        bpy.ops.object.mode_set(mode=mode if mode in ("POSE", "OBJECT") else "POSE")
        state.checked = False
        self.report({"INFO"}, f"Added {len(plan)} bones. Weight your meshes to them (Weight Paint) so they move geometry.")
        return {"FINISHED"}


class B3D_OT_rig_set_driver(Operator):
    bl_idname = "b3d.rig_set_driver"
    bl_label = "Set Driver"
    bl_description = "Set what moves the selected extra bones in game"
    bl_options = {"REGISTER", "UNDO"}

    driver: EnumProperty(items=DRIVERS)

    def execute(self, context):
        rig = find_rig(context)
        if rig is None:
            return {"CANCELLED"}
        if rig.mode == "EDIT":
            bpy.ops.object.mode_set(mode="POSE")
        names = {pb.name for pb in (context.selected_pose_bones or [])}
        if context.active_bone is not None:
            names.add(context.active_bone.name)
        bones = [rig.data.bones[n] for n in names if n in rig.data.bones and not driven(rig, n)]
        if not bones:
            self.report({"ERROR"}, "Select extra bones (not the body's limb bones) in Pose Mode.")
            return {"CANCELLED"}
        for bone in bones:
            set_driver(bone, self.driver)
        context.scene.b3d_rig.checked = False
        self.report({"INFO"}, f"{len(bones)} bones set to {self.driver}.")
        return {"FINISHED"}


# ---- Named poses and state clips --------------------------------------------------------------------------------

def pose_bones_for(rig, action_name):
    return [b.name for b in extra_bones(rig) if driver_of(b) in POSE_DRIVERS and pose_name(b) == action_name]


def start_editing(context, rig, action_name):
    end_preview(context, rig)
    object_mode(context, rig, "POSE")
    stash_pose(rig, STASH)
    rig[EDITING] = action_name


def finish_editing(context, rig):
    if rig.animation_data is not None:
        rig.animation_data.action = None
    restore_pose(rig, STASH)
    if EDITING in rig:
        del rig[EDITING]
    context.scene.b3d_rig.checked = False


class B3D_OT_rig_pose_edit(Operator):
    bl_idname = "b3d.rig_pose_edit"
    bl_label = "Edit Pose"
    bl_description = ("Pose the bones that use this named pose. The exported pose is set aside and comes back when "
                      "you save or cancel")
    bl_options = {"REGISTER", "UNDO"}

    pose: StringProperty()

    def execute(self, context):
        rig = find_rig(context)
        if rig is None or busy(rig) not in (None, "preview"):
            self.report({"ERROR"}, "Select the armature, and finish any other edit first.")
            return {"CANCELLED"}
        names = pose_bones_for(rig, self.pose)
        if not names:
            self.report({"ERROR"}, f"No bone uses {self.pose}: set bones to {self.pose[4:]} first.")
            return {"CANCELLED"}
        start_editing(context, rig, self.pose)
        action = bpy.data.actions.get(self.pose)
        if action is not None:
            apply_keys(rig, action, set(names))
        for pb in rig.pose.bones:
            select_bone(pb, pb.name in names)
        self.report({"INFO"}, f"Pose the {len(names)} highlighted bones, then Save Pose.")
        return {"FINISHED"}


class B3D_OT_rig_pose_save(Operator):
    bl_idname = "b3d.rig_pose_save"
    bl_label = "Save Pose"
    bl_description = "Key the bones that use this pose into its action, and bring back the exported pose"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        rig = find_rig(context)
        name = busy(rig)
        if rig is None or not name or name == "preview" or not name.startswith("b3d_") or name[4:] in STATES:
            return {"CANCELLED"}
        names = pose_bones_for(rig, name)
        old = bpy.data.actions.get(name)
        if old is not None:
            bpy.data.actions.remove(old)
        action = bpy.data.actions.new(name)
        action.use_fake_user = True
        action["b3d_named_pose"] = True
        rig.animation_data_create()
        rig.animation_data.action = action
        frame = context.scene.frame_current
        for n in names:
            pb = rig.pose.bones[n]
            for path in ("location", rotation_path(pb), "scale"):
                pb.keyframe_insert(path, frame=frame, group=n)
        finish_editing(context, rig)
        self.report({"INFO"}, f"Saved {name} on {len(names)} bones.")
        return {"FINISHED"}


class B3D_OT_rig_edit_cancel(Operator):
    bl_idname = "b3d.rig_edit_cancel"
    bl_label = "Done"
    bl_description = "Stop editing and bring back the exported pose (clip keys are kept; unsaved pose changes are dropped)"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        rig = find_rig(context)
        if rig is None or not busy(rig) or busy(rig) == "preview":
            return {"CANCELLED"}
        finish_editing(context, rig)
        return {"FINISHED"}


class B3D_OT_rig_clip_edit(Operator):
    bl_idname = "b3d.rig_clip_edit"
    bl_label = "Edit Clip"
    bl_description = ("Open the state clip as the armature's action so you can key extra bones on the timeline. "
                      "The exported pose comes back when you press Done")
    bl_options = {"REGISTER", "UNDO"}

    state: StringProperty()

    def execute(self, context):
        rig = find_rig(context)
        if rig is None or busy(rig) not in (None, "preview"):
            self.report({"ERROR"}, "Select the armature, and finish any other edit first.")
            return {"CANCELLED"}
        name = f"b3d_{self.state}"
        start_editing(context, rig, name)
        action = bpy.data.actions.get(name)
        if action is None:
            action = bpy.data.actions.new(name)
            action.use_fake_user = True
        rig.animation_data_create()
        rig.animation_data.action = action
        if hasattr(rig.animation_data, "action_slot") and rig.animation_data.action_slot is None:
            slots = getattr(action, "slots", [])
            if len(slots):
                rig.animation_data.action_slot = slots[0]
        for pb in rig.pose.bones:
            select_bone(pb, False)
        start, end = action_range(action)
        if end > start:
            context.scene.frame_start, context.scene.frame_end = int(start), int(end)
        self.report({"INFO"}, f"Key extra bones only; the ragdoll moves the {'limb' if is_human(rig) else 'L<id>_'} bones.")
        return {"FINISHED"}


class B3D_OT_rig_clip_delete(Operator):
    bl_idname = "b3d.rig_clip_delete"
    bl_label = "Delete"
    bl_description = "Delete this action"
    bl_options = {"REGISTER", "UNDO"}

    name: StringProperty()

    def invoke(self, context, event):
        return context.window_manager.invoke_confirm(self, event)

    def execute(self, context):
        action = bpy.data.actions.get(self.name)
        rig = find_rig(context)
        if action is None or busy(rig) == self.name:
            return {"CANCELLED"}
        bpy.data.actions.remove(action)
        context.scene.b3d_rig.checked = False
        return {"FINISHED"}


# ---- Checks and export ------------------------------------------------------------------------------------------

def check(context, rig):
    """[(level, text)] with level ERROR, WARNING or INFO."""
    out = []
    if rig is None:
        return [("ERROR", "No armature: select the body's armature.")]
    human = is_human(rig)
    if not human and not any(CREATURE_BONE.match(b.name) for b in rig.data.bones):
        out.append(("ERROR", "No driven bones: a human body needs the 15 stock bones (Torso, Head, …); "
                             "a creature needs L<id>_ bones."))
    if busy(rig):
        out.append(("ERROR", f"Still editing {busy(rig)}: press Done or set the preview back to 0."))
    extras = extra_bones(rig)
    known = {d[0] for d in DRIVERS}
    unposed = {}
    for bone in extras:
        if driven_ancestor(rig, bone) is None:
            out.append(("ERROR", f"{bone.name} has no driven ancestor; parent it under a limb bone."))
        value = bone.get("b3d_driver")
        if value is not None and (not isinstance(value, str) or value.lower() not in known):
            out.append(("ERROR", f"{bone.name}: unknown driver {value!r}."))
        driver = driver_of(bone)
        for key, _d, low, high, label, _desc in NUMBERS.get(driver, ()):
            v = bone.get(key)
            if v is not None and (not isinstance(v, (int, float)) or not low <= v <= high):
                out.append(("WARNING", f"{bone.name}: {label} {v} is outside {low:g}–{high:g}; the game clamps it."))
        if driver in POSE_DRIVERS:
            action = bpy.data.actions.get(pose_name(bone))
            if action is None or bone.name not in keyed_bones(action):
                unposed.setdefault(pose_name(bone), []).append(bone.name)
        if driver == "grip" and str(bone.get("b3d_hand", "")).lower() not in ("left", "right"):
            out.append(("WARNING", f"{bone.name} (grip): set b3d_hand to left or right."))
    for name, bones in unposed.items():
        out.append(("ERROR", f"{len(bones)} bones have no key in {name} ({', '.join(bones[:3])}{'…' if len(bones) > 3 else ''}): "
                             "Edit and Save that pose."))
    for name in [b.name for b in rig.data.bones]:
        if CREATURE_BONE.match(name) and human:
            out.append(("WARNING", f"{name} looks like a creature bone on a human body."))
    extra_names = {b.name for b in extras}
    for action in bpy.data.actions:
        if not action.name.startswith("b3d_"):
            continue
        keys = keyed_bones(action)
        if not keys:
            continue
        if action.get("b3d_named_pose") or action.name in ("b3d_grip", "b3d_blink", "b3d_talk"):
            continue
        if action.name[4:] not in STATES:
            if not any(pose_name(b) == action.name for b in extras):
                out.append(("WARNING", f"{action.name} is neither a state clip nor a named pose any bone uses; the game ignores it."))
            continue
        limbs = [n for n in keys if n not in extra_names and n in rig.data.bones]
        if limbs:
            out.append(("WARNING", f"{action.name} keys {len(limbs)} limb bones ({', '.join(limbs[:3])}…); the game ignores those keys."))
        if not any(n in extra_names for n in keys):
            out.append(("WARNING", f"{action.name} keys no extra bones; the game ignores it."))
    meshes = skinned_meshes(context, rig)
    if not meshes:
        out.append(("ERROR", "No meshes use this armature."))
    loose = [ob.name for ob in meshes if ob.parent != rig]
    if loose:
        out.append(("WARNING", f"{', '.join(loose[:3])} {'is' if len(loose) == 1 else 'are'} not parented to {rig.name}; "
                               "the glTF exporter expects skinned meshes under their armature (Ctrl+P > Object)."))
    weighted = set()
    for ob in meshes:
        groups = {g.index: g.name for g in ob.vertex_groups}
        used = {groups[g.group] for v in ob.data.vertices for g in v.groups if g.weight > 0 and g.group in groups}
        weighted |= used
        missing = sorted(n for n in used if n not in rig.data.bones)
        if missing:
            out.append(("WARNING", f"{ob.name} is weighted to {len(missing)} groups the rig lacks ({', '.join(missing[:3])}); "
                                   "those weights follow the mesh's limb."))
    unweighted = [b.name for b in extras if b.name not in weighted]
    if unweighted:
        out.append(("INFO", f"{len(unweighted)} extra bones move no geometry yet ({', '.join(unweighted[:4])}"
                            f"{'…' if len(unweighted) > 4 else ''}); child bones may still need them."))
    # Humans use the 15 limb slots plus one per extra bone; creatures one slot per joint.
    slots = len(HUMAN_BONES) + len(extras) if human else len(rig.data.bones)
    if slots > PALETTE:
        out.append(("INFO", f"{slots} bone slots: past {PALETTE} the game splits draws (a little slower, fine)."))
    drivers = {}
    for bone in extras:
        drivers[driver_of(bone)] = drivers.get(driver_of(bone), 0) + 1
    clips = [a.name for a in bpy.data.actions if a.name[4:] in STATES and a.name.startswith("b3d_") and keyed_bones(a)]
    summary = ", ".join(f"{n} {d}" for d, n in sorted(drivers.items())) or "none"
    out.append(("INFO", f"{len(extras)} extra bones ({summary}); clips: {', '.join(clips) or 'none'}."))
    return out


def export_target(context, rig):
    if rig is not None and is_human(rig):
        return f"Barotrauma3D/Models/Characters/Human_{context.scene.b3d_rig.body}.glb"
    species = context.scene.b3d.species.strip()
    return f"Barotrauma3D/Models/Characters/Creatures/{species}/{species}.glb" if species else None


class B3D_OT_rig_check(Operator):
    bl_idname = "b3d.rig_check"
    bl_label = "Check Rig"
    bl_description = "Check bone parents, drivers, poses, clips and weights the way the game reads them"
    bl_options = {"REGISTER"}

    def execute(self, context):
        state = context.scene.b3d_rig
        state.messages.clear()
        for level, text in check(context, find_rig(context)):
            row = state.messages.add()
            row.level, row.text = level, text
        state.checked = True
        errors = sum(m.level == "ERROR" for m in state.messages)
        self.report({"WARNING" if errors else "INFO"}, f"{errors} problems." if errors else "Rig ready to export.")
        return {"FINISHED"}


class B3D_OT_rig_export(Operator):
    bl_idname = "b3d.rig_export"
    bl_label = "Export Custom Body"
    bl_description = "Save the armature, its meshes, named poses and state clips as the body the game loads"
    bl_options = {"REGISTER"}

    @classmethod
    def description(cls, context, _properties):
        try:
            relative = export_target(context, find_rig(context))
            return f"{cls.bl_description}\n→ {addon.mod_dir(context.scene.b3d) / relative}" if relative else cls.bl_description
        except Exception:  # noqa: BLE001
            return cls.bl_description

    def execute(self, context):
        rig = find_rig(context)
        state = context.scene.b3d_rig
        bpy.ops.b3d.rig_check()
        errors = [m.text for m in state.messages if m.level == "ERROR"]
        if errors:
            self.report({"ERROR"}, errors[0] + (f" (+{len(errors) - 1} more; see Check)" if len(errors) > 1 else ""))
            return {"CANCELLED"}
        relative = export_target(context, rig)
        if relative is None:
            self.report({"ERROR"}, "Enter the creature's species (Export > Creature Model > Species).")
            return {"CANCELLED"}
        try:
            folder = addon.mod_dir(context.scene.b3d)
        except Exception as error:  # noqa: BLE001
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        meshes = skinned_meshes(context, rig)
        object_mode(context, rig, "OBJECT")
        for ob in meshes:
            ob.select_set(True)
        path = folder / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        # Poses and clips are actions; only keyed bones go out (sampling would key every bone at its unposed rest).
        # The current pose is the extra bones' exported pose.
        bpy.ops.export_scene.gltf(
            filepath=str(path), export_format="GLB", use_selection=True, export_extras=True, export_yup=True,
            export_apply=False, export_skins=True, export_animations=True, export_animation_mode="ACTIONS",
            export_force_sampling=False, export_rest_position_armature=False, export_image_format="AUTO")
        addon.register_files(folder, context.scene.b3d.mod_name, [relative])
        self.report({"INFO"}, f"Saved {relative}.")
        return {"FINISHED"}


# ---- UI ---------------------------------------------------------------------------------------------------------

def draw(layout, context, section, package):
    state = context.scene.b3d_rig
    rig = find_rig(context)
    editing = busy(rig)

    body = section(layout, "studio_rig_body", "Body", closed=False)
    if body is not None:
        if rig is None:
            body.label(text="Select an armature, or start from a body:", icon="INFO")
        else:
            body.label(text=f"{rig.name} · {'human' if is_human(rig) else 'creature'} · "
                            f"{len(extra_bones(rig))} extra bones", icon="ARMATURE_DATA")
        row = body.row(align=True)
        row.operator(B3D_OT_rig_import_body.bl_idname, text="Male Body", icon="IMPORT").sex = "Male"
        row.operator(B3D_OT_rig_import_body.bl_idname, text="Female Body", icon="IMPORT").sex = "Female"
        body.label(text="Creatures: Build Creature Rig in the Creature Rig tool.", icon="BLANK1")
    if rig is None:
        return

    if editing and editing != "preview":
        box = layout.box()
        box.alert = True
        is_clip = editing[4:] in STATES
        box.label(text=f"Editing {editing}", icon="ACTION" if is_clip else "POSE_HLT")
        box.label(text="Key extra bones on the timeline." if is_clip else "Pose the highlighted bones.")
        row = box.row(align=True)
        if not is_clip:
            row.operator(B3D_OT_rig_pose_save.bl_idname, icon="CHECKMARK")
            row.operator(B3D_OT_rig_edit_cancel.bl_idname, text="Cancel", icon="X")
        else:
            row.operator(B3D_OT_rig_edit_cancel.bl_idname, text="Done", icon="CHECKMARK")

    add = section(layout, "studio_rig_add", "Add Bones", closed=False)
    if add is not None:
        add.enabled = not editing
        add.prop(state, "preset")
        if state.preset == "FINGERS":
            if is_human(rig):
                add.prop(state, "hands")
            if state.hands == "PARENT" or not is_human(rig):
                add.prop_search(state, "parent", rig.data, "bones")
            row = add.row(align=True)
            row.prop(state, "fingers")
            row.prop(state, "segments")
        elif state.preset == "CHAIN":
            add.prop_search(state, "parent", rig.data, "bones")
            add.prop(state, "prefix")
            row = add.row(align=True)
            row.prop(state, "segments")
            row.prop(state, "length")
            add.prop(state, "direction")
            add.prop(state, "chain_driver")
            add.label(text="Starts at the 3D cursor.", icon="PIVOT_CURSOR")
        elif not is_human(rig):
            add.prop_search(state, "parent", rig.data, "bones", text="Head")
        add.operator(B3D_OT_rig_add_bones.bl_idname, icon="BONE_DATA")

    drive = section(layout, "studio_rig_driver", "Bone Driver", closed=False)
    if drive is not None:
        bone = rig.data.bones.get(context.active_bone.name) if context.active_bone is not None else None
        if bone is None:
            drive.label(text="Select a bone in Pose Mode.", icon="INFO")
        elif driven(rig, bone.name):
            drive.label(text=f"{bone.name}: moved by the ragdoll", icon="CON_ARMATURE")
        else:
            drive.label(text=f"{bone.name}: {driver_of(bone)}", icon="BONE_DATA")
            grid = drive.grid_flow(columns=4, align=True, even_columns=True)
            for key, label, _desc in DRIVERS:
                grid.operator(B3D_OT_rig_set_driver.bl_idname, text=label, depress=driver_of(bone) == key).driver = key
            for key, _d, _lo, _hi, label, _desc in NUMBERS.get(driver_of(bone), ()):
                if key in bone:
                    drive.prop(bone, f'["{key}"]', text=label)
            for key, label in (("b3d_pose", "Pose Action"), ("b3d_hand", "Hand")):
                if key in bone:
                    drive.prop(bone, f'["{key}"]', text=label)
            drive.label(text="Applies to all selected extra bones.", icon="BLANK1")

    poses = section(layout, "studio_rig_poses", "Named Poses")
    if poses is not None:
        names = sorted({pose_name(b) for b in extra_bones(rig) if driver_of(b) in POSE_DRIVERS})
        if not names:
            poses.label(text="Set bones to grip, blink or talk first.", icon="INFO")
        for name in names:
            action = bpy.data.actions.get(name)
            users = pose_bones_for(rig, name)
            keyed = len(set(users) & set(keyed_bones(action))) if action else 0
            row = poses.row(align=True)
            row.enabled = not editing or editing == "preview"
            row.label(text=f"{name}: {keyed}/{len(users)} bones",
                      icon="CHECKMARK" if keyed == len(users) else "ERROR")
            row.operator(B3D_OT_rig_pose_edit.bl_idname, text="Edit", icon="POSE_HLT").pose = name
        if names:
            preview = poses.column(align=True)
            preview.enabled = not editing or editing == "preview"
            preview.prop(state, "preview_pose")
            preview.prop(state, "preview_weight", slider=True)

    clips = section(layout, "studio_rig_clips", "State Clips")
    if clips is not None:
        row = clips.row(align=True)
        row.enabled = not editing
        row.prop(state, "state", text="")
        exists = bpy.data.actions.get(f"b3d_{state.state}") is not None
        row.operator(B3D_OT_rig_clip_edit.bl_idname, text="Edit" if exists else "New", icon="ACTION").state = state.state
        clips.label(text=STATE_HELP[state.state], icon="INFO")
        for s in STATES:
            action = bpy.data.actions.get(f"b3d_{s}")
            if action is None:
                continue
            start, end = action_range(action)
            fps = context.scene.render.fps / context.scene.render.fps_base
            line = clips.row(align=True)
            line.label(text=f"b3d_{s}: {len(keyed_bones(action))} bones, {(end - start) / fps:.2f} s", icon="ACTION")
            op = line.operator(B3D_OT_rig_clip_delete.bl_idname, text="", icon="TRASH")
            op.name = action.name

    out = section(layout, "studio_rig_export", "Check and Export", closed=False)
    if out is not None:
        out.operator(B3D_OT_rig_check.bl_idname, icon="CHECKBOX_HLT")
        if state.checked:
            box = out.box().column(align=True)
            for m in state.messages:
                box.label(text=m.text, icon={"ERROR": "ERROR", "WARNING": "INFO"}.get(m.level, "DOT"))
        if is_human(rig):
            out.prop(state, "body")
        else:
            out.prop(context.scene.b3d, "species")
        target = export_target(context, rig)
        if target:
            out.label(text=target, icon="FILE")
        package(out, context.scene.b3d, B3D_OT_rig_export.bl_idname, ready=not editing, label="Export Custom Body")


CLASSES = (B3DRigMessage, B3DRigState, B3D_OT_rig_import_body, B3D_OT_rig_add_bones, B3D_OT_rig_set_driver,
           B3D_OT_rig_pose_edit, B3D_OT_rig_pose_save, B3D_OT_rig_edit_cancel, B3D_OT_rig_clip_edit,
           B3D_OT_rig_clip_delete, B3D_OT_rig_check, B3D_OT_rig_export)


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Scene.b3d_rig = bpy.props.PointerProperty(type=B3DRigState)


def unregister():
    del bpy.types.Scene.b3d_rig
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
