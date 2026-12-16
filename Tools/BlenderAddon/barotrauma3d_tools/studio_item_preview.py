"""Temporary stock character preview of any held item, in one or both hands, at the current Action frame."""

from array import array
import math
import xml.etree.ElementTree as ET

import bpy
from bpy.app.handlers import persistent
from mathutils import Euler, Matrix, Vector

from . import catalog, game_dir, gamedata, prefs
from .studio_package import glb_coordinates, preview_command
from .studio_host import PreviewHost

ARMS = tuple(tuple(side + part for part in ("Arm", "Forearm", "Hand")) for side in ("Left", "Right"))
ARM_NAMES = {name for arm in ARMS for name in arm}
BASIS = Matrix(((1, 0, 0, 0), (0, 0, -1, 0), (0, 1, 0, 0), (0, 0, 0, 1)))
INVERSE_BASIS = BASIS.transposed()
PREVIEW_COLLECTION_TAG = "b3d_guitar_preview"  # kept so undo cleanup still finds older previews
HOLD_CONSTRAINT = "Studio Preview Hold Placement"
# The item root's own transform before the preview made it the held motion. Undo can restore a
# root that still carries its motion, so the rest pose travels with the object.
MOTION_REST = "b3d_preview_motion_rest"
IDENTITY_MOTION = ((0.0, 0.0, 0.0), (0.0, 0.0, 0.0), 1.0)
MOTION_FIELDS = (("LOCATION", "position"), ("ROTATION", "rotation"), ("SCALE", "size"))
session = None
status = ""
resume_area = None


def point(values):
    return BASIS.to_3x3() @ Vector(values)


def placement(values):
    # The host's row-vector matrices arrive in the same order as glTF's column arrays.
    transform = Matrix(tuple(values[i:i + 4] for i in range(0, 16, 4))).transposed()
    return BASIS @ transform @ INVERSE_BASIS


def view_name(state):
    return "firstPerson" if state.preview_mode == "FIRST" else "fullBody"


def motion_matrix(motion):
    """The held item relative to its hold frame, as the host's ItemMotionPose applies it."""
    position, rotation, size = motion
    return Matrix.Translation(position) @ Euler(rotation, "XYZ").to_matrix().to_4x4() @ Matrix.Scale(size, 4)


def same_motion(a, b):
    if a is None or b is None:
        return False
    (pa, ra, sa), (pb, rb, sb) = a, b
    return all(abs(x - y) < 1e-6 for x, y in zip((*pa, *ra, sa), (*pb, *rb, sb)))


def track_motion(track):
    return (tuple(track.position), tuple(track.rotation), track.size) if track.enabled else IDENTITY_MOTION


def root_motion(root):
    return tuple(root.location), tuple(root.rotation_euler), sum(root.scale) / 3


def set_root_motion(root, motion):
    position, rotation, size = motion
    root.location, root.rotation_euler, root.scale = position, rotation, (size, size, size)


def save_rest(root):
    if MOTION_REST not in root:
        root[MOTION_REST] = {
            "mode": root.rotation_mode, "location": tuple(root.location), "euler": tuple(root.rotation_euler),
            "quaternion": tuple(root.rotation_quaternion), "axis_angle": tuple(root.rotation_axis_angle),
            "scale": tuple(root.scale),
        }
    root.rotation_mode = "XYZ"


def restore_rest(root):
    rest = root.get(MOTION_REST)
    if rest is None:
        return
    root.rotation_mode = rest["mode"]
    root.location = rest["location"]
    root.rotation_euler = rest["euler"]
    root.rotation_quaternion = rest["quaternion"]
    root.rotation_axis_angle = rest["axis_angle"]
    root.scale = rest["scale"]
    del root[MOTION_REST]


def motion_view(target):
    """The held placement the target's own transform authors, while it is the previewed item."""
    if session is None or not isinstance(target, bpy.types.Object):
        return None
    try:
        return view_name(session.state) if session.state.root == target else None
    except ReferenceError:
        return None


def key_motion(scene, view, channels, frame):
    motion = scene.b3d_item_motion
    if motion.view != view:
        motion.view = view
    getattr(motion, view).enabled = True
    if session is not None:
        session.sync_motion()
    for channel, field in MOTION_FIELDS:
        if channel in channels:
            scene.keyframe_insert(data_path=f"b3d_item_motion.{view}.{field}", frame=frame,
                                  group=f"Item Motion · {view}")


def has_own_transform_keys(obj):
    from .item_workspace import action_curves

    animation = obj.animation_data
    if not animation or not animation.action:
        return False
    fields = {"location", "rotation_euler", "rotation_quaternion", "rotation_axis_angle", "scale"}
    return any(curve.data_path in fields
               for curve in action_curves(animation.action, getattr(animation, "action_slot", None)))


def stock_body_path(body):
    for _, root in reversed(gamedata.model_roots(game_dir(), bpy.path.abspath(prefs().b3d_mod_dir))):
        path = root / "Characters" / f"Human_{body}.glb"
        if path.is_file():
            return path
    raise RuntimeError(f"Could not find the installed Human_{body}.glb.")


def model_scale(model_px):
    entry = catalog().get("creature", "human")
    if entry is None or entry.ragdoll is None:
        raise RuntimeError("The stock human ragdoll is missing from the game catalog.")
    attrs = {name.lower(): value for name, value in ET.parse(entry.ragdoll).getroot().attrib.items()}
    return (float(attrs.get("limbscale", 1)) * float(attrs.get("texturescale", 1))
            * gamedata.METRES_PER_PIXEL / model_px)


def sprite_centre(root, identifier):
    entry = catalog().get("item", identifier)
    if entry is None or entry.sprite is None:
        raise RuntimeError(f"The {identifier} sprite is missing from the game catalog.")
    sprite = entry.sprite
    x, y, w, h = sprite.rect
    image = next((node.image for node in root.data.materials[0].node_tree.nodes
                  if node.type == "TEX_IMAGE" and node.image is not None), None)
    if image is None or w <= 0 or h <= 0 or x < 0 or y < 0 or x + w > image.size[0] or y + h > image.size[1]:
        raise RuntimeError("The item reference needs its original sprite material and bounds.")
    width, height = image.size
    pixels = array("f", [0]) * (width * height * 4)
    image.pixels.foreach_get(pixels)
    visible = [(i, j) for j in range(h) for i in range(w)
               if pixels[((height - 1 - y - j) * width + x + i) * 4 + 3] > 96 / 255]
    if not visible:
        raise RuntimeError("The item reference sprite contains no visible pixels.")
    columns, rows = zip(*visible)
    ox, oy = sprite.origin
    scale = root["b3d_scale"] * gamedata.METRES_PER_PIXEL
    return (((min(columns) + max(columns) + 1) * 0.5 - ox * w) * scale,
            (oy * h - (min(rows) + max(rows) + 1) * 0.5) * scale, 0)


class ItemCharacterPreview:
    def __init__(self, context, state, command):
        self.scene = context.scene
        self.state = state
        self.targets = (state.root, *state.hand_targets)
        self.body = state.body_model
        self.host = None
        self.hold_constraint = None
        self.sprite = None
        self.sprite_hide_render = False
        self.objects = []
        self.import_collections = []
        self.types = ("meshes", "armatures", "cameras", "materials", "images")
        before_objects = set(bpy.data.objects)
        before_collections = set(bpy.data.collections)
        before_data = {kind: set(getattr(bpy.data, kind)) for kind in self.types}
        selected, active = tuple(context.selected_objects), context.view_layer.objects.active
        self.data = {}
        self.collection = bpy.data.collections.new("Studio Character Preview")
        self.collection[PREVIEW_COLLECTION_TAG] = True
        self.scene.collection.children.link(self.collection)
        self.area = context.area if context.area is not None and context.area.type == "VIEW_3D" else None
        self.view = context.space_data if self.area else None
        self.old_view = None
        self.pending = None
        self.last = None
        self.last_view = None
        self.ready = False
        self.supports_offset = False
        self.supports_grip_rotation = False
        self.supports_elbow_poles = False
        self.supports_item_motion = False
        self.reach_errors = None
        self.placement_distance = None
        self.synced = None
        self.synced_view = None
        try:
            path = stock_body_path(self.body)
            sprite = getattr(state, "source_sprite", None) or state.root
            # Only the instrument hold places the item by its visible centre.
            self.centre = (sprite_centre(sprite, state.identifier) if state.hold[0] == "Instrument" and sprite.type == "MESH"
                           else (0, 0, 0))
            bpy.ops.import_scene.gltf(filepath=str(path))
            imported = set(bpy.data.objects) - before_objects
            self.rig, = (obj for obj in imported if obj.type == "ARMATURE")
            meshes = {obj["limb_type"]: obj for obj in imported if obj.type == "MESH" and "limb_type" in obj}
            if not (ARM_NAMES | {"Torso", "Head"}) <= meshes.keys():
                raise RuntimeError("The installed human model needs the stock limb labels.")
            self.meshes = meshes
            rig_rest = self.rig.matrix_world.copy()
            head_mesh = meshes["Head"]
            px = head_mesh["px_to_m"]
            self.scale = model_scale(px)
            heads = {bone.name: rig_rest @ bone.head_local for bone in self.rig.data.bones}
            offset = Vector(tuple((p - q) * px for p, q in zip(head_mesh["sprite_centre_px"], head_mesh["pivot_px"])) + (0,))
            self.head = glb_coordinates(heads["Head"] + point(offset))
            self.arms = []
            for upper, forearm, hand in ARMS:
                mesh = meshes[hand]
                palm = sum((mesh.matrix_world @ vertex.co for vertex in mesh.data.vertices), Vector()) / len(mesh.data.vertices)
                self.arms.append(tuple(glb_coordinates(v) for v in (heads[upper], heads[forearm], heads[hand], palm)))
            self.rig_rest = rig_rest
            self.rig_space = (Matrix.Scale(self.scale, 4) @ rig_rest).inverted()
            self.base = Matrix.Translation(state.root.matrix_world.translation)
            for obj in imported:
                if obj.parent not in imported:
                    obj.matrix_world = self.base @ Matrix.Scale(self.scale, 4) @ obj.matrix_world
                self.collection.objects.link(obj)
                for collection in list(obj.users_collection):
                    if collection != self.collection:
                        collection.objects.unlink(obj)
                obj["b3d_reference"] = "Studio character preview"
                obj.hide_select = True
                obj.select_set(False)
                if obj.type == "MESH" and obj not in meshes.values():
                    obj.hide_set(True)
                    obj.hide_render = True
            self.rig.hide_set(True)
            self.mount = bpy.data.objects.new("Preview Hold Frame", None)
            self.mount.hide_select = self.mount.hide_render = True
            self.collection.objects.link(self.mount)
            self.mount.hide_set(True)
            if sprite != state.root and not sprite.hide_get():
                self.sprite, self.sprite_hide_render = sprite, sprite.hide_render
                self.mount["b3d_preview_sprite"] = sprite
                self.mount["b3d_preview_sprite_hide_render"] = sprite.hide_render
                sprite.hide_render = False
            # The authored hierarchy rides the preview frame. The item root's own transform becomes
            # the held motion on top of that frame, so it can be moved, rotated and keyed in place.
            save_rest(state.root)
            set_root_motion(state.root, IDENTITY_MOTION)
            self.hold_constraint = state.root.constraints.new("CHILD_OF")
            self.hold_constraint.name = HOLD_CONSTRAINT
            self.hold_constraint.target = self.mount
            self.hold_constraint.inverse_matrix = Matrix.Identity(4)
            self.hold_constraint.set_inverse_pending = False
            self.hold_constraint.mute = True
            guide_mesh = bpy.data.meshes.new("Hold Placement")
            guide_mesh.from_pydata([(0, 0, 0), (0, 0, 0)], [(0, 1)], [])
            self.guide = bpy.data.objects.new("Character Reference to Item Origin", guide_mesh)
            self.guide.show_in_front = self.guide.hide_select = self.guide.hide_render = True
            self.collection.objects.link(self.guide)
            camera_data = bpy.data.cameras.new("Studio Character Preview")
            camera_data.clip_start = 0.015
            camera_data.sensor_fit = "VERTICAL"
            camera_data.angle_y = math.radians(65)
            self.camera = bpy.data.objects.new("Studio Character Preview", camera_data)
            self.camera.hide_select = True
            self.collection.objects.link(self.camera)
            self.host = PreviewHost(command)
            self.host.send("hello", protocol=1)
        except Exception:
            self.collect(before_objects, before_collections, before_data)
            self.close()
            raise
        finally:
            for obj in selected:
                obj.select_set(True)
            context.view_layer.objects.active = active
        self.collect(before_objects, before_collections, before_data)

    def collect(self, before_objects, before_collections, before_data):
        self.objects = list(set(bpy.data.objects) - before_objects)
        self.import_collections = set(bpy.data.collections) - before_collections - {self.collection}
        self.data = {kind: set(getattr(bpy.data, kind)) - before for kind, before in before_data.items()}

    def sync_motion(self):
        """Keep the item root's transform and the active Item Motion track in step.

        Moving the item with Blender's tools writes the track. Keys, the sidebar fields and
        Use Custom Motion write the item. Whichever side changed since the last sync wins."""
        root = self.state.root
        view = view_name(self.state)
        track = getattr(self.scene.b3d_item_motion, view)
        if root.rotation_mode != "XYZ":
            root.rotation_mode = "XYZ"
        authored, placed = track_motion(track), root_motion(root)
        if self.synced_view == view and not same_motion(placed, self.synced):
            if not same_motion(placed, track_motion(track)):
                track.enabled = True
                track.position, track.rotation, track.size = placed
                authored = track_motion(track)  # the track clamps to the game's motion limits
        if not same_motion(root_motion(root), authored):
            set_root_motion(root, authored)
        self.synced = root_motion(root)
        self.synced_view = view

    def snapshot(self):
        state = self.state
        current = (state.root, *state.hand_targets)
        if bpy.context.scene != self.scene or self.targets[0] != current[0] or self.body != state.body_model or any(
                obj is not None and obj.name not in self.scene.objects for obj in current) or current[0] is None:
            raise RuntimeError("The authoring targets changed. Reopen the character preview.")
        self.targets = current
        if any(obj is not None and obj.parent != state.root for obj in current[1:]):
            raise RuntimeError("Hand grips need to remain parented to the item root.")
        targets, rotations, poles = [], [], []
        depsgraph = None
        def item_local(obj):
            nonlocal depsgraph, root_inverse
            if any(constraint.enabled and not constraint.mute and constraint.influence > 0 for constraint in obj.constraints):
                if depsgraph is None:
                    depsgraph = bpy.context.evaluated_depsgraph_get()
                    root_inverse = state.root.evaluated_get(depsgraph).matrix_world.inverted_safe()
                return root_inverse @ obj.evaluated_get(depsgraph).matrix_world
            return obj.matrix_parent_inverse @ obj.matrix_basis

        root_inverse = None
        for obj in self.targets[1:]:
            if obj is None:
                targets.append(None)
                rotations.append(None)
                continue
            local = item_local(obj)
            # Cancel sub-micrometre round-off when the preview frame moves.
            targets.append(tuple(round(value, 6) for value in glb_coordinates(local.translation)))
            q = local.to_quaternion()
            if obj.get("b3d_author_rotation") or max(abs(q.x), abs(q.y), abs(q.z)) > 1e-6:
                gltf = (INVERSE_BASIS.to_3x3() @ q.to_matrix() @ BASIS.to_3x3()).to_quaternion()
                rotations.append(tuple(round(value, 6) for value in (gltf.x, gltf.y, gltf.z, gltf.w)))
            else:
                rotations.append(None)
        for pole in getattr(state, "poles", (None, None)):
            if pole is not None and pole.parent != state.root:
                raise RuntimeError("Elbow poles need to remain parented to the item root.")
            poles.append(tuple(round(value, 6) for value in glb_coordinates(item_local(pole).translation)) if pole else None)
        offset = state.first_offset if state.preview_mode == "FIRST" else state.third_offset
        return (state.preview_mode, state.preview_pitch, tuple(targets), tuple(offset), tuple(rotations), tuple(poles),
                getattr(state, "item_motion", None), state.hold)

    def poll(self):
        global status
        self.sync_motion()
        current = self.snapshot()
        reply = self.host.poll()
        if reply:
            if reply.get("type") == "error":
                raise RuntimeError(reply.get("message", "Studio preview rejected the item pose."))
            if not self.ready:
                if reply.get("type") != "capabilities" or reply.get("protocol") != 1 or not reply.get("item"):
                    raise RuntimeError("Install a Studio preview host that supports item character preview.")
                self.supports_offset = reply.get("holdOffset", False)
                self.supports_grip_rotation = reply.get("gripRotation", False)
                self.supports_elbow_poles = reply.get("elbowPoles", False)
                self.supports_item_motion = reply.get("itemMotion", False)
                self.ready = True
            elif self.pending is not None:
                if reply.get("type") != "item":
                    raise RuntimeError("The Studio preview host returned an unexpected item pose.")
                self.apply(self.pending, reply)
                self.last = self.pending
                self.pending = None
        if self.ready and self.host.pending is None and self.last != current:
            mode, pitch, targets, offset, rotations, poles, motion, (kind, hands, anchors) = current
            if any(offset) and not self.supports_offset:
                raise RuntimeError("Update the Studio preview host to preview hold offsets.")
            if any(rotations) and not self.supports_grip_rotation:
                raise RuntimeError("Update the Studio preview host to preview grip rotations.")
            if any(poles) and not self.supports_elbow_poles:
                raise RuntimeError("Update the Studio preview host to preview elbow poles.")
            if motion and not self.supports_item_motion:
                raise RuntimeError("Update the Studio preview host to preview item motion.")
            placement = dict(zip(("position", "rotation", "size"), motion)) if motion else None
            self.host.send("item", firstPerson=mode == "FIRST", pitch=pitch, targets=targets, holdOffset=offset,
                           targetRotations=rotations, elbowPoles=poles, itemMotion=placement, scale=self.scale, head=self.head,
                           centre=self.centre, arms=self.arms, holdKind=kind, hands=hands,
                           anchors=[list(anchor) for anchor in anchors])
            self.pending = current

    def apply(self, request, reply):
        global status
        mode, motion = request[0], request[6]
        first = mode == "FIRST"
        transform = self.base @ placement(reply["item"])
        # The host returns the item with its motion applied. The item root adds that motion itself
        # through its own transform, so the frame it rides is the hold without it.
        self.mount.matrix_world = transform @ motion_matrix(motion).inverted() if motion else transform
        if self.hold_constraint.mute:
            self.hold_constraint.mute = False
        reference = self.base @ point(reply["eye"])
        origin = transform.translation
        self.guide.data.vertices[0].co = reference
        self.guide.data.vertices[1].co = origin
        self.guide.data.update()
        self.placement_distance = (origin - reference).length
        desired = {
            name: self.rig_space @ placement(matrix) @ self.rig_rest @ self.rig.data.bones[name].matrix_local
            for arm, response in zip(ARMS, reply["arms"]) if response is not None
            for name, matrix in zip(arm, response["bones"])
        }
        # The free arm of a one-handed hold rests as in the stock model.
        for arm, response in zip(ARMS, reply["arms"]):
            if response is None:
                for name in arm:
                    self.rig.pose.bones[name].matrix_basis = Matrix.Identity(4)
        for name, matrix in desired.items():
            bone = self.rig.pose.bones[name]
            parent = bone.parent
            bone.matrix_basis = bone.bone.convert_local_to_pose(
                matrix, bone.bone.matrix_local,
                parent_matrix=desired.get(parent.name, parent.bone.matrix_local) if parent else Matrix.Identity(4),
                parent_matrix_local=parent.bone.matrix_local if parent else Matrix.Identity(4), invert=True)
        if first:
            eye, look = point(reply["eye"]), point(reply["look"])
        else:
            eye, look = Vector((2.8, -1.65, 1.32)), Vector((-2.8, 1.65, -0.40))
        self.camera.data.angle_y = math.radians(65 if first else 42)
        self.camera.location = self.base @ eye
        self.camera.rotation_euler = look.to_track_quat("-Z", "Y").to_euler()
        if mode != self.last_view:
            for limb, mesh in self.meshes.items():
                mesh.hide_set(first and limb not in ARM_NAMES)
                mesh.hide_render = first and limb not in ARM_NAMES
            self.focus()
            self.last_view = mode
        self.reach_errors = tuple(None if response is None else response["reachError"] * 1000 for response in reply["arms"])
        status = "Palm distance from grip"
        if self.area is not None:
            try:
                self.area.tag_redraw()
            except ReferenceError:
                self.area = None

    def focus(self):
        if self.view is None:
            return
        try:
            region = self.view.region_3d
            if self.old_view is None:
                self.old_view = (self.view.use_local_camera, self.view.camera, region.view_perspective,
                                 self.view.shading.type, region.view_location.copy(), region.view_rotation.copy(),
                                 region.view_distance, tuple(region.view_camera_offset), region.view_camera_zoom)
                if self.view.shading.type in {"SOLID", "WIREFRAME"}:
                    self.view.shading.type = "MATERIAL"
            self.view.use_local_camera = True
            self.view.camera = self.camera
            region.view_location = self.base @ Vector((0, 0, 0.9))
            region.view_distance = 3.3
            region.view_rotation = self.camera.rotation_euler.to_quaternion()
            region.view_camera_offset = (0, 0)
            region.view_camera_zoom = 0
            region.view_perspective = "CAMERA"
        except ReferenceError:
            self.view = None

    def close(self):
        if self.host:
            self.host.close()
        if self.sprite is not None:
            try:
                self.sprite.hide_render = self.sprite_hide_render
            except ReferenceError:
                pass
        if self.hold_constraint is not None:
            try:
                self.targets[0].constraints.remove(self.hold_constraint)
            except (ReferenceError, RuntimeError):
                pass
        try:
            restore_rest(self.targets[0])
        except ReferenceError:
            pass
        if self.view and self.old_view:
            try:
                region = self.view.region_3d
                (self.view.use_local_camera, self.view.camera, region.view_perspective,
                 self.view.shading.type, region.view_location, region.view_rotation,
                 region.view_distance, region.view_camera_offset, region.view_camera_zoom) = self.old_view
            except ReferenceError:
                pass
        for obj in self.objects:
            bpy.data.objects.remove(obj, do_unlink=True)
        bpy.data.collections.remove(self.collection)
        for collection in self.import_collections:
            if not collection.objects and not collection.children:
                bpy.data.collections.remove(collection)
        for kind, blocks in self.data.items():
            for block in blocks:
                if not block.users:
                    getattr(bpy.data, kind).remove(block)


def stop():
    global session, status
    active, session = session, None
    if active:
        active.close()
    status = ""
    if bpy.app.timers.is_registered(poll):
        bpy.app.timers.unregister(poll)


def start(context, state):
    global session, status
    if session is not None:
        stop()
    session = ItemCharacterPreview(context, state, preview_command())
    status = "Loading stock character preview"
    bpy.app.timers.register(poll)


def poll():
    global session, status
    if session is None:
        return None
    try:
        session.poll()
    except (AttributeError, IndexError, KeyError, OSError, ReferenceError, RuntimeError, TypeError, ValueError) as error:
        active, session = session, None
        active.close()
        status = str(error)
        return None
    return 1 / 60


@persistent
def before_scene_change(*_):
    global resume_area
    resume_area = None
    stop()


@persistent
def pause_preview(*_):
    """Undo, redo and save need the scene without the temporary character. Reopen it afterwards."""
    global resume_area
    if session is not None:
        resume_area = session.area or True
    stop()


@persistent
def resume_after_change(*_):
    if resume_area is not None and not bpy.app.timers.is_registered(resume_preview):
        # After every post handler, so the restored-preview cleanup has run.
        bpy.app.timers.register(resume_preview, first_interval=0)


def view_override(preferred):
    for window in bpy.context.window_manager.windows:
        for area in window.screen.areas:
            if area.type == "VIEW_3D" and (preferred is True or area == preferred):
                region = next((region for region in area.regions if region.type == "WINDOW"), None)
                if region is not None:
                    return {"window": window, "area": area, "region": region}
    return None


def resume_preview():
    global resume_area, status
    preferred, resume_area = resume_area, None
    if preferred is None or session is not None:
        return None
    from .item_workspace import CharacterState, open_workspace

    try:
        override = view_override(preferred)
    except ReferenceError:
        override = None
    override = override or view_override(True)
    state = open_workspace(bpy.context.scene)
    if override is None or state is None:
        return None
    try:
        with bpy.context.temp_override(**override):
            start(bpy.context, CharacterState(state))
    except Exception as error:  # a failed reopen leaves the scene as undo restored it
        stop()
        status = str(error)
    return None


@persistent
def cleanup_restored_preview(*_):
    # Undo can restore the temporary objects and constraint from a transform step made during preview.
    for collection in list(bpy.data.collections):
        if not collection.get(PREVIEW_COLLECTION_TAG):
            continue
        objects = set(collection.objects)
        for owner in bpy.data.objects:
            if owner not in objects:
                for constraint in list(owner.constraints):
                    if constraint.type in {"COPY_TRANSFORMS", "CHILD_OF"} and constraint.target in objects:
                        owner.constraints.remove(constraint)
                restore_rest(owner)
        for obj in objects:
            sprite = obj.get("b3d_preview_sprite")
            if isinstance(sprite, bpy.types.Object):
                sprite.hide_render = obj["b3d_preview_sprite_hide_render"]
            bpy.data.objects.remove(obj, do_unlink=True)
        bpy.data.collections.remove(collection)
