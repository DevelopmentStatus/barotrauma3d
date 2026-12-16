"""Single-item Studio projects and editable companion poses."""

import hashlib
import math
from pathlib import Path
import xml.etree.ElementTree as ET

import bpy
from bpy.app.handlers import persistent
from bpy.props import BoolProperty, CollectionProperty, EnumProperty, FloatProperty, FloatVectorProperty, IntProperty
from bpy.props import PointerProperty, StringProperty
from bpy.types import Action, Collection, Object, Operator, PropertyGroup
from mathutils import Matrix, Quaternion

from . import add_facing_guide, catalog, game_dir, gamedata, import_glb, mod_dir, prefs, select_only, sprite_plane
from . import item_profiles, studio as hatch, studio_item_preview as preview
from .studio_package import PROFILE, export_package, glb_coordinates, xyz

ERRORS = (OSError, RuntimeError, ValueError, ET.ParseError)
SWITCH = [
    ("SAVE", "Save and Switch", "Save the current item project or Blender file"),
    ("DISCARD", "Discard and Switch", "Leave the current file and drop unsaved changes"),
    ("CANCEL", "Cancel", "Keep the current file open"),
]
PREVIEW_HANDLERS = ("load_pre",)
PREVIEW_PAUSE_HANDLERS = ("save_pre", "undo_pre", "redo_pre")
PREVIEW_RESUME_HANDLERS = ("save_post", "undo_post", "redo_post")
PREVIEW_CLEANUP_HANDLERS = ("load_post", "undo_post", "redo_post")
ATTACHMENT_NAMES = {name.casefold() for name in (
    "Attachment0", "Attachment1", "HoldOrigin", "LeftHandIK", "RightHandIK", "LeftElbowHint", "RightElbowHint",
    "AimOffset", "Muzzle", "EjectPoint", "LightOrigin", "EffectOrigin", "HolsterOrigin", "CameraOrigin",
    "InteractionPoint", "fret_grip", "strum_ik_end",
)}


class StudioClip(PropertyGroup):
    action: PointerProperty(type=Action)
    target: PointerProperty(type=Object)
    slot: StringProperty()
    source: StringProperty()
    companion: BoolProperty()


class StudioSource(PropertyGroup):
    folder: StringProperty()


class AlsoReplace(PropertyGroup):
    """The author's choice for one related item on the Export page (name = identifier)."""
    enabled: BoolProperty()


class ItemWorkspace(PropertyGroup):
    also_replace: CollectionProperty(type=AlsoReplace)
    also_written: StringProperty(description="Related items the last export mapped to this model, comma separated")
    identifier: StringProperty()
    package_id: StringProperty()
    model_key: StringProperty()
    source: StringProperty()
    source_folder: StringProperty()
    notice: StringProperty()
    pose_xml: StringProperty()
    root: PointerProperty(type=Object)
    sprite: PointerProperty(type=Object)
    collection: PointerProperty(type=Collection)
    clips: CollectionProperty(type=StudioClip)
    sources: CollectionProperty(type=StudioSource)
    first_offset: FloatVectorProperty(name="First Person", size=3, unit="LENGTH", min=-2, max=2, precision=3)
    third_offset: FloatVectorProperty(name="Full Body", size=3, unit="LENGTH", min=-2, max=2, precision=3)
    preview_mode: EnumProperty(name="View", items=[("FIRST", "First Person", ""), ("BODY", "Full Body", "")])
    body_model: EnumProperty(name="Character", items=[("Male", "Stock Male", ""), ("Female", "Stock Female", "")])
    preview_pitch: FloatProperty(name="Pitch", subtype="ANGLE", default=math.radians(-51),
                                 min=math.radians(-80), max=math.radians(10))
    preview_hands: EnumProperty(name="Hands", items=[
        ("AUTO", "As in Game", "One or both hands, from the item's Holdable slots; one-handed items in the right hand"),
        ("RIGHT", "Right Hand", "Held one-handed in the right hand"),
        ("LEFT", "Left Hand", "Held one-handed in the left hand"),
        ("BOTH", "Both Hands", "Held with both hands"),
    ])


def open_workspace(scene):
    state = scene.b3d_item
    return state if state.root is not None and state.collection is not None and state.root.name in scene.objects else None


def project_file(identifier, package_id, model_key):
    setting = prefs().studio_projects
    folder = Path(bpy.path.abspath(setting)).expanduser() if setting else Path.home() / "Documents" / "Barotrauma 3D Studio"
    identity = f"{identifier.casefold()}\n{package_id.casefold()}\n{model_key.casefold()}"
    digest = hashlib.sha256(identity.encode()).hexdigest()[:16]
    label = "".join(c for c in identifier if c.isascii() and (c.isalnum() or c in "_-"))[:48]
    return folder / f"{label or 'item'}-{digest}.blend"


def workspace_path(state):
    return project_file(state.identifier, state.package_id, state.model_key)


def activate_collection(context, state):
    layer = context.view_layer.layer_collection.children.get(state.collection.name)
    if layer is not None:
        context.view_layer.active_layer_collection = layer


def save_current(context):
    state = open_workspace(context.scene)
    path = workspace_path(state) if state else bpy.data.filepath
    if not path:
        raise ValueError("Save this Blender file with File → Save As before switching items.")
    path = Path(path)
    if state and path.exists() and Path(bpy.data.filepath).resolve() != path.resolve():
        raise ValueError("A saved Studio project already exists for this item. Open it before replacing it.")
    path.parent.mkdir(parents=True, exist_ok=True)
    if bpy.ops.wm.save_as_mainfile(filepath=str(path), check_existing=False) != {"FINISHED"}:
        raise RuntimeError("Blender could not save the current project.")


def select_visual(path, model_key):
    if path is not None and path.is_file():
        return path
    item_id = model_key.split("/", 1)[-1].casefold()
    model = gamedata.find_item_model(game_dir(), item_id, bpy.path.abspath(prefs().b3d_mod_dir))
    if model is not None:
        return model
    from . import _models

    props = [file for key, _, file in _models if key.casefold().startswith("props/") and file.stem.casefold() == item_id]
    return props[0] if len(props) == 1 else None


def companion_model(folder, model_key):
    prefix = f"Barotrauma3D/Models/{model_key}"
    name = model_key.split("/")[-1]
    return next((path for value in (f"{prefix}/{name}.glb", f"{prefix}.glb")
                 if (path := item_profiles.package_file(folder, value)).is_file()), None)


def new_attachment(state, key, position, source, quaternion=None):
    obj = bpy.data.objects.new(key, None)
    state.collection.objects.link(obj)
    obj.parent = state.root
    obj.location = preview.point(position)
    if quaternion is not None:
        x, y, z, w = quaternion
        obj.rotation_mode = "QUATERNION"
        obj.rotation_quaternion = (preview.BASIS.to_3x3() @ Quaternion((w, x, y, z)).to_matrix()
                                   @ preview.INVERSE_BASIS.to_3x3()).to_quaternion()
        obj["b3d_author_rotation"] = True
    obj.empty_display_type = "ARROWS"
    obj.empty_display_size = 0.08
    obj.show_name = obj.show_in_front = True
    obj["b3d_attachment_id"] = key
    obj["b3d_attachment_source"] = source
    return obj


def attachments(state):
    return (obj for obj in state.collection.objects if obj.get("b3d_attachment_id"))


def action_curves(action, slot):
    if not hasattr(action, "slots") or not action.slots:
        return action.fcurves if hasattr(action, "fcurves") else ()
    if slot is None:
        return ()
    return [curve for layer in action.layers for strip in layer.strips
            if (bag := strip.channelbag(slot)) is not None for curve in bag.fcurves]


def set_action(target, action, slot):
    animation = target.animation_data_create()
    animation.action = action
    if slot and hasattr(animation, "action_slot"):
        animation.action_slot = slot


def remember_clip(state, action, target, source, *, slot=None, companion=False, label=None):
    identifier = slot.identifier if slot else ""
    if any(row.action == action and row.target == target and row.slot == identifier for row in state.clips):
        return
    row = state.clips.add()
    row.name, row.target, row.action, row.slot, row.source, row.companion = (
        label or action.name, target, action, identifier, source, companion)


def track_native_action(state, target):
    animation = target.animation_data
    if animation and animation.action:
        remember_clip(state, animation.action, target, "Blender", slot=getattr(animation, "action_slot", None))


def companion_strum(state, target):
    """True for the grip driven by the item's looping clip, which keys only local Z."""
    return state is not None and any(clip.companion and clip.target == target for clip in state.clips)


def fill_sources(state, matches, problems):
    state.sources.clear()
    for item in matches:
        row = state.sources.add()
        row.name, row.folder = item.label, str(item.folder)
    state.notice = "\n".join(problems[:3])


def import_clip(scene, state, target, clip, label):
    fps = scene.render.fps / scene.render.fps_base
    start = scene.frame_start
    base = target.location.z
    action = bpy.data.actions.new(f"{state.identifier} · Grip Clip")
    target.animation_data_create().action = action
    for key in clip:
        frame = start + float(key.get("time")) * fps
        target.location.z = base + float(key.get("offset"))
        target.keyframe_insert(data_path="location", index=2, frame=frame, group="Grip Clip")
    animation = target.animation_data
    slot = getattr(animation, "action_slot", None)
    for curve in action_curves(action, slot):
        for key in curve.keyframe_points:
            key.interpolation = "LINEAR"
        curve.modifiers.new("CYCLES")
    remember_clip(state, action, target, label, slot=slot, companion=True)
    scene.frame_end = max(start + 1, math.ceil(start + float(clip[-1].get("time")) * fps))
    scene.frame_set(start)


def apply_profile(scene, state, profile):
    preview.stop()
    for index in reversed(range(len(state.clips))):
        if state.clips[index].companion:
            state.clips.remove(index)
    for obj in list(attachments(state)):
        if obj.get("b3d_attachment_source") in {"Companion", "Vanilla"}:
            bpy.data.objects.remove(obj, do_unlink=True)
    targets = {}
    for node in profile.pose.findall("VirtualAttachment"):
        key, position = node.get("id"), item_profiles.numbers(node.get("position"), 3)
        rotation = item_profiles.numbers(node.get("rotation"), 4) if "rotation" in node.attrib else None
        targets[key] = new_attachment(state, key, position, "Companion", rotation)
    for node in profile.pose.findall("TwoBoneIKConstraint"):
        side = "Left" if node.get("chain") == "character:arm_l" else "Right"
        for field, label in (("goal", f"{side} Hand Grip"), ("pole", f"{side} Elbow Pole")):
            obj = targets.get(node.get(field, "")[5:])
            if obj is not None and obj.name == obj["b3d_attachment_id"]:
                obj.name = label
    for obj in attachments(state):
        if obj.get("b3d_attachment_source") == "GLB":
            obj.hide_set(obj["b3d_attachment_id"] in targets)
    if profile.clip is not None:
        import_clip(scene, state, targets[profile.clip.get("target")], profile.clip, profile.label)
    state.pose_xml = ET.tostring(profile.pose, encoding="unicode")
    state.first_offset = item_profiles.numbers(profile.pose.get("holdFirstOffset", "0,0,0"), 3)
    state.third_offset = item_profiles.numbers(profile.pose.get("holdThirdOffset", "0,0,0"), 3)
    state.source = profile.label
    state.source_folder = str(profile.folder or "")


def link_visual(context, state, path):
    imported = import_glb(context, path, state.model_key)
    imported_set = set(imported)
    prop = any(p.lower() == "props" for p in Path(path).parts)
    for obj in imported:
        if prop and obj.type == "MESH":
            obj["b3d_behavior_part"] = obj.name
        if obj.parent not in imported_set:
            transform = obj.matrix_world.copy()
            obj.parent = state.root
            obj.matrix_world = transform
        if obj.name not in state.collection.objects:
            state.collection.objects.link(obj)
        for collection in tuple(obj.users_collection):
            if collection != state.collection:
                collection.objects.unlink(obj)
        key = obj.get("b3d_attachment_id") or obj.get("attachmentId")
        if obj.type == "EMPTY" and (isinstance(key, str) or obj.name.casefold() in ATTACHMENT_NAMES):
            obj["b3d_attachment_id"] = key or obj.name
            obj["b3d_attachment_source"] = "GLB"
            obj.empty_display_type = "ARROWS"
            obj.empty_display_size = 0.08
            obj.show_name = obj.show_in_front = True
        animation = obj.animation_data
        if animation:
            if animation.action:
                remember_clip(state, animation.action, obj, "GLB", slot=getattr(animation, "action_slot", None))
            for track in animation.nla_tracks:
                for strip in track.strips:
                    if strip.action:
                        remember_clip(state, strip.action, obj, "GLB", slot=getattr(strip, "action_slot", None), label=strip.name)
    return imported


def make_project(context, identifier, model_key, package_id, entry, path, matches, problems, hatch_parts=None):
    from . import studio_motion

    state = context.scene.b3d_item
    state.identifier, state.model_key, state.package_id = identifier, model_key, package_id
    state.collection = bpy.data.collections.new(f"Item · {identifier}")
    context.scene.collection.children.link(state.collection)
    activate_collection(context, state)
    state.root = bpy.data.objects.new(identifier, None)
    state.collection.objects.link(state.root)
    state.root.empty_display_size = 0.05
    state.source = entry.package if entry else str(path)
    if entry and entry.sprite and entry.sprite.texture and entry.sprite.rect[2] > 0 and entry.sprite.texture.is_file():
        sprite = sprite_plane(f"{identifier} reference", entry.sprite, entry.scale * gamedata.METRES_PER_PIXEL, state.collection)
        sprite["b3d_reference"], sprite["b3d_scale"] = identifier, entry.scale
        sprite.hide_render = True
        sprite.parent = state.root
        state.sprite = sprite
        sprite.hide_set(path is not None or hatch_parts is not None)
    if hatch_parts is not None:
        imported = hatch.load_hatch(context, hatch_parts, state.root)
        context.scene.b3d_studio.prefab = identifier
    else:
        imported = link_visual(context, state, path) if path else []
    add_facing_guide([state.root], (1, 0, 0) if path else (0, -1, 0))
    if len(matches) == 1:
        apply_profile(context.scene, state, matches[0])
    elif entry and entry.hold_handles and hatch_parts is None:
        # Every held item starts from the game's own handles as editable hand grips.
        vanilla = item_profiles.grips_from_handles(entry)
        if identifier in item_profiles.CRATES:
            vanilla.pose.attrib.pop("referenceScale", None)
        apply_profile(context.scene, state, vanilla)
        state.source = entry.package
    studio_motion.discover(context.scene, identifier)
    fill_sources(state, matches, problems)
    context.scene.b3d.identifier = identifier
    context.scene.b3d.texture_key = model_key
    select_only(context, [obj for obj in imported if obj.type == "MESH"] or [state.root])
    context.scene.b3d_navigation.workspace = "CONSTRAINTS" if hatch_parts else "PROPERTIES"
    return state


class B3D_OT_open_item(Operator):
    bl_idname = "b3d.open_item"
    bl_label = "Open Item"
    bl_description = "Open this item as a Studio project with its model, references and saved work"
    identifier: StringProperty()
    model_key: StringProperty()
    model_path: StringProperty(subtype="FILE_PATH")
    switch: EnumProperty(name="Unsaved changes", items=SWITCH, default="DISCARD", options={"SKIP_SAVE"})

    def invoke(self, context, _event):
        current = open_workspace(context.scene)
        if current and current.identifier == self.identifier.casefold() and current.model_key.casefold() == (
                self.model_key or f"Items/{self.identifier}").casefold():
            context.scene.b3d_navigation.workspace = "PROPERTIES"
            return {"FINISHED"}
        if bpy.data.is_dirty:
            self.switch = "DISCARD"
            return context.window_manager.invoke_props_dialog(self)
        return self.execute(context)

    def execute(self, context):
        try:
            identifier = self.identifier.casefold()
            key = self.model_key or f"Items/{identifier}"
            if not identifier or not key.casefold().startswith("items/"):
                raise ValueError("Choose an item from the catalog or 3D Models.")
            entry = catalog().get("item", identifier)
            package_id = entry.package_id if entry else "model:" + key
            saved = project_file(identifier, package_id, key)
            if bpy.data.filepath and Path(bpy.data.filepath).resolve() == saved.resolve():
                return {"FINISHED"}
            path = select_visual(Path(self.model_path) if self.model_path else None, key)
            hatch_parts = hatch.hatch_paths() if not saved.is_file() and identifier in hatch.HATCH_PREFABS else None
            if not saved.is_file() and path is None and hatch_parts is None and (entry is None or entry.sprite is None
                                                        or not entry.sprite.texture or not entry.sprite.texture.is_file()):
                raise ValueError("This item has no model or usable sprite reference.")
            matches, problems = ([], []) if saved.is_file() else item_profiles.installed_profiles(
                game_dir(), identifier, key, prefs().include_local_mods)
            if len(matches) == 1 and not self.model_path:
                path = companion_model(matches[0].folder, key) or path
            if bpy.data.is_dirty:
                if not self.properties.is_property_set("switch") or self.switch == "CANCEL":
                    return {"CANCELLED"}
                if self.switch == "SAVE":
                    save_current(context)
            preview.stop()
            if saved.is_file():
                return bpy.ops.wm.open_mainfile(filepath=str(saved), load_ui=False, use_scripts=False)
            if bpy.ops.wm.read_homefile(use_factory_startup=True, use_empty=True, load_ui=False, use_splash=False) != {"FINISHED"}:
                raise RuntimeError("Blender could not start a clean item project.")
            state = make_project(bpy.context, identifier, key, package_id, entry, path, matches, problems, hatch_parts)
            # Refill the new scene's asset lists from the already-loaded catalog.
            from . import refresh_models, refresh_results
            refresh_results(bpy.context.scene.b3d)
            refresh_models(bpy.context.scene.b3d)
            self.report({"INFO"}, f"Opened {state.identifier}.")
            return {"FINISHED"}
        except ERRORS as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}


class B3D_OT_save_item(Operator):
    bl_idname = "b3d.save_item"
    bl_label = "Save Item Project"
    bl_description = "Save this item's Studio project so you can reopen it later"

    def execute(self, context):
        try:
            if open_workspace(context.scene) is None:
                raise ValueError("Open an item project first.")
            save_current(context)
        except ERRORS as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


class B3D_OT_import_item_companion(Operator):
    bl_idname = "b3d.import_item_companion"
    bl_label = "Import from Mod Folder"
    bl_description = "Load this item's pose and attachments from a companion mod folder"
    bl_options = {"UNDO", "REGISTER"}
    directory: StringProperty(subtype="DIR_PATH")
    filter_folder: BoolProperty(default=True, options={"HIDDEN"})

    def invoke(self, context, _event):
        if self.directory:
            return context.window_manager.invoke_confirm(self, _event)
        context.window_manager.fileselect_add(self)
        return {"RUNNING_MODAL"}

    def execute(self, context):
        try:
            state = open_workspace(context.scene)
            if state is None:
                raise ValueError("Open the item you want to edit first.")
            profile = item_profiles.find_profile(Path(bpy.path.abspath(self.directory)), state.identifier, state.model_key)
            if profile is None:
                raise ValueError(f"This mod has no matching companion profile for {state.identifier}.")
            apply_profile(context.scene, state, profile)
        except ERRORS as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


class B3D_OT_refresh_item_sources(Operator):
    bl_idname = "b3d.refresh_item_sources"
    bl_label = "Refresh Animation Sources"
    bl_description = "Rescan installed mods for this item's poses and animations"

    def execute(self, context):
        state = open_workspace(context.scene)
        if state is None:
            return {"CANCELLED"}
        try:
            matches, problems = item_profiles.installed_profiles(game_dir(), state.identifier, state.model_key,
                                                                 prefs().include_local_mods)
            fill_sources(state, matches, problems)
            for obj in state.collection.all_objects:
                track_native_action(state, obj)
        except ERRORS as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


def legacy_root(obj):
    while obj:
        if obj.get("b3d_reference") == "Studio stock guitar":
            return obj
        obj = obj.parent
    return None


class B3D_OT_adopt_item(Operator):
    bl_idname = "b3d.adopt_item"
    bl_label = "Adopt Existing Guitar Project"
    bl_description = "Turn the guitar objects in this file into a Studio item project"
    bl_options = {"UNDO"}

    def execute(self, context):
        scene = context.scene
        root = legacy_root(context.object)
        if root is None or open_workspace(scene):
            return {"CANCELLED"}
        if any(legacy_root(obj) == obj and obj != root or obj.get("b3d_crate_prefab") for obj in scene.objects):
            self.report({"ERROR"}, "Open a copy containing one legacy item before adopting it.")
            return {"CANCELLED"}
        legacy = scene.get("b3d_guitar")
        fret = legacy.get("fret") if legacy else None
        strum = legacy.get("strum") if legacy else None
        fret = fret or next((obj for obj in root.children if obj.name.startswith("Fretboard Grip")), None)
        strum = strum or next((obj for obj in root.children if obj.name.startswith("Hand IK End")), None)
        if not fret or not strum or fret.parent != root or strum.parent != root:
            self.report({"ERROR"}, "The legacy item needs both hand targets under its guitar reference.")
            return {"CANCELLED"}
        state = scene.b3d_item
        state.identifier, state.model_key, state.package_id = "guitar", "Items/guitar", "."
        state.root = state.sprite = root
        state.source = "Existing Blender project"
        state.pose_xml = ET.tostring(item_profiles.guitar_starter(root.get("b3d_scale", 0.5)).pose, encoding="unicode")
        state.collection = bpy.data.collections.new("Item · guitar")
        scene.collection.children.link(state.collection)
        activate_collection(context, state)
        state.first_offset = legacy.get("first_offset", (0, 0, 0)) if legacy else (0, 0, 0)
        state.third_offset = legacy.get("third_offset", (0, 0, 0)) if legacy else (0, 0, 0)
        for obj in [root, *root.children_recursive]:
            state.collection.objects.link(obj)
            for collection in tuple(obj.users_collection):
                if collection != state.collection:
                    collection.objects.unlink(obj)
        for obj, key in ((fret, "fret_grip"), (strum, "strum_ik_end")):
            obj["b3d_attachment_id"], obj["b3d_attachment_source"] = key, "Companion"
        animation = strum.animation_data
        if animation and animation.action:
            remember_clip(state, animation.action, strum, state.source,
                          slot=getattr(animation, "action_slot", None), companion=True)
        scene.b3d_navigation.workspace = "PROPERTIES"
        return {"FINISHED"}


class B3D_OT_select_item_clip(Operator):
    bl_idname = "b3d.select_item_clip"
    bl_label = "Edit Clip"
    bl_description = "Make this clip active so you can edit its keys"
    bl_options = {"UNDO"}
    index: IntProperty()

    def execute(self, context):
        state = open_workspace(context.scene)
        if state is None or not 0 <= self.index < len(state.clips):
            return {"CANCELLED"}
        row = state.clips[self.index]
        if row.target is None or row.action is None:
            return {"CANCELLED"}
        group = [row]
        if not row.companion:
            group = [clip for clip in state.clips if clip.source == row.source and clip.name == row.name and clip.action and clip.target]
            for clip in state.clips:
                if not clip.companion and clip.target and clip.target.animation_data:
                    clip.target.animation_data.use_nla = False
                    clip.target.animation_data.action = None
        for clip in group:
            slots = getattr(clip.action, "slots", None)
            slot = next((value for value in slots if value.identifier == clip.slot), None) if slots else None
            set_action(clip.target, clip.action, slot)
            clip.target.animation_data.use_nla = False
        select_only(context, [row.target])
        ranges = [tuple(clip.action.frame_range) for clip in group]
        start, end = min(bounds[0] for bounds in ranges), max(bounds[1] for bounds in ranges)
        context.scene.frame_start, context.scene.frame_end = math.floor(start), max(math.floor(start) + 1, math.ceil(end))
        context.scene.frame_set(context.scene.frame_start)
        return {"FINISHED"}


def arm_attachment(state, chain, field):
    pose = ET.fromstring(state.pose_xml) if state.pose_xml else None
    if pose is None:
        return None
    key = next((node.get(field, "")[5:] for node in pose.findall("TwoBoneIKConstraint")
                if node.get("chain") == f"character:arm_{chain}"), "")
    return next((obj for obj in attachments(state) if obj.get("b3d_attachment_source") == "Companion"
                 and obj.get("b3d_attachment_id") == key), None)


def palm(state, chain):
    return arm_attachment(state, chain, "goal")


class CharacterState:
    def __init__(self, state):
        self.state = state
        self.pose = None

    def refresh(self):
        if self.pose != self.state.pose_xml:
            self.pose = self.state.pose_xml
            self.grips = tuple(palm(self.state, side) for side in ("l", "r"))
            self.poles = tuple(arm_attachment(self.state, side, "pole") for side in ("l", "r"))

    @property
    def hand_targets(self):
        self.refresh()
        return self.grips

    @property
    def hold(self):
        """Hold kind, hands ("both", "left" or "right") and the vanilla handle anchors (left, right) in item space."""
        entry = catalog().get("item", self.state.identifier)
        kind = entry.hold_kind if entry and entry.hold_kind else "Generic"
        mode = self.state.preview_hands
        if mode == "AUTO":
            hands = "both" if entry and entry.two_handed else "right"
        else:
            hands = mode.lower()
        scale = (entry.scale if entry else 1.0) * gamedata.METRES_PER_PIXEL
        handles = {name: (x * scale, y * scale, 0.0) for name, x, y in entry.hold_handles} if entry else {}
        right = handles.get("handle1", (0.0, 0.0, 0.0))
        return kind, hands, (handles.get("handle2", right), right)

    @property
    def root(self):
        return self.state.root

    @property
    def source_sprite(self):
        return self.state.sprite

    @property
    def preview_pitch(self):
        return math.degrees(self.state.preview_pitch)

    @property
    def item_motion(self):
        from . import studio_motion

        return studio_motion.values(self.state.id_data.b3d_item_motion,
                                    "firstPerson" if self.state.preview_mode == "FIRST" else "fullBody")

    def __getattr__(self, name):
        return getattr(self.state, name)


class B3D_OT_item_preview(Operator):
    bl_idname = "b3d.item_preview"
    bl_label = "Preview Character"
    bl_description = "Show a stock character holding the item as it does in game, or hide it"
    action: EnumProperty(items=[("START", "Preview", ""), ("STOP", "Stop", ""), ("FOCUS", "Camera", "")])

    def execute(self, context):
        try:
            if self.action == "STOP":
                preview.stop()
            elif self.action == "FOCUS":
                if preview.session:
                    preview.session.focus()
            else:
                from . import studio_motion

                state = open_workspace(context.scene)
                if state is None or state.identifier in hatch.HATCH_PREFABS:
                    raise ValueError("Open a held item to preview it on a character.")
                character = CharacterState(state)
                studio_motion.stop_preview()
                preview.start(context, character)
                grips = [grip for grip in character.hand_targets if grip is not None]
                if grips and context.object not in grips:
                    select_only(context, grips[-1:])
        except ERRORS as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


def write_profile(scene, state):
    if not state.pose_xml:
        raise ValueError("Open an item with a supported companion profile before exporting it.")
    pose = ET.fromstring(state.pose_xml)
    authored = {obj["b3d_attachment_id"]: obj for obj in attachments(state)
                if obj.get("b3d_attachment_source") == "Companion"}
    clip, extra_documents = None, ()
    layer = pose.find("AnimationClipConstraint")
    poles = {node.get("pole")[5:] for node in pose.findall("TwoBoneIKConstraint") if node.get("pole")}
    for node in pose.findall("VirtualAttachment"):
        key = node.get("id")
        obj = authored.get(key)
        if obj is None or obj.parent != state.root:
            raise ValueError(f"Restore the {key} attachment under the item root.")
        local = obj.matrix_parent_inverse @ obj.matrix_basis
        position, rotation, _ = local.decompose()
        if layer is not None and key == layer.get("target"):
            row = next((row for row in state.clips if row.companion and row.target == obj and row.action), None)
            curves = action_curves(row.action, getattr(obj.animation_data, "action_slot", None)) if row else ()
            if len(curves) != 1 or curves[0].data_path != "location" or curves[0].array_index != 2:
                raise ValueError(f"Animate only the {obj.name} attachment’s local Z position for its looping clip.")
            curve = curves[0]
            keys = curve.keyframe_points
            if not keys:
                raise ValueError("Insert looping clip keys before exporting.")
            x0, z0 = keys[0].co
            position.z = z0
            fps = scene.render.fps / scene.render.fps_base
            path = f"{PROFILE}/{state.identifier}_clip.xml"
            layer.set("file", path)
            clip = ET.Element("AnimationClip", schemaVersion="1", target=node.get("id"), channel="Translation.Y", loop="true")
            samples = [tuple(keyframe.co) for keyframe in keys]
            if any(keyframe.interpolation != "LINEAR" for keyframe in keys[:-1]):
                end = samples[-1][0]
                intervals = min(300, max(1, math.ceil(end - x0)))
                frames = sorted({frame for frame, _ in samples} | {x0 + (end - x0) * i / intervals for i in range(intervals)})
                if len(frames) > 301:
                    frames = [x0 + (end - x0) * i / intervals for i in range(intervals)] + [end]
                samples = [(frame, curve.evaluate(frame)) for frame in frames]
            for frame, value in samples:
                ET.SubElement(clip, "Key", time=xyz(((frame - x0) / fps,)), offset=xyz((value - z0,)))
            extra_documents = ((path, clip),)
        node.set("position", xyz(glb_coordinates(position)))
        if key not in poles and ("rotation" in node.attrib or max(abs(rotation.x), abs(rotation.y), abs(rotation.z)) > 1e-6):
            basis = preview.BASIS.to_3x3()
            q = (basis.transposed() @ rotation.to_matrix() @ basis).to_quaternion().normalized()
            node.set("rotation", xyz((q.x, q.y, q.z, q.w)))
    if state.identifier not in item_profiles.CRATES:
        for field, value in (("holdFirstOffset", state.first_offset), ("holdThirdOffset", state.third_offset)):
            if any(value):
                pose.set(field, xyz(value))
            else:
                pose.attrib.pop(field, None)
    item_profiles.validate(state.identifier, pose, clip)
    package = scene.b3d
    return export_package(mod_dir(package), package.mod_name, state.identifier, pose,
                          kind="itemPose", extra_documents=extra_documents)


class B3D_OT_export_item_pose(Operator):
    bl_idname = "b3d.export_item_pose"
    bl_label = "Export Item Pose"
    bl_description = "Write the item's hold pose and attachments to the output mod"

    def execute(self, context):
        try:
            state = open_workspace(context.scene)
            if state is None:
                raise ValueError("Open an item project first.")
            self.report({"INFO"}, f"Exported {write_profile(context.scene, state)}.")
        except ERRORS as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


class B3D_OT_select_item_attachment(Operator):
    bl_idname = "b3d.select_item_attachment"
    bl_label = "Select Attachment"
    bl_description = "Select this object in the viewport"
    object_name: StringProperty()

    def execute(self, context):
        state = open_workspace(context.scene)
        obj = state.collection.objects.get(self.object_name) if state else None
        if obj is None:
            return {"CANCELLED"}
        if context.object and context.object.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        select_only(context, [obj])
        return {"FINISHED"}


def draw_header(layout, state):
    row = layout.row(align=True)
    row.label(text=state.identifier, icon="OBJECT_DATA")
    row.operator("b3d.save_item", text="", icon="FILE_TICK")
    if state.source:
        layout.label(text=state.source)


def draw_attachments(layout, state):
    header, body = layout.panel("item_attachments", default_closed=False)
    header.label(text="Attachments")
    if body is None:
        return
    for obj in attachments(state):
        if obj.hide_get() and obj.get("b3d_attachment_source") == "GLB":
            continue
        source = obj.get("b3d_attachment_source", "")
        label = obj["b3d_attachment_id"]
        if source == "Companion":
            label = obj.name
        text = f"{label} · {source}" if source else label
        body.operator("b3d.select_item_attachment", text=text, icon="EMPTY_ARROWS").object_name = obj.name
    body.operator("b3d.select_item_attachment", text="Select Item Root").object_name = state.root.name


def draw_hold(layout, state):
    header, body = layout.panel("item_hold", default_closed=True)
    header.label(text="Hold Placement")
    if body is None:
        return
    body.prop(state, "preview_mode")
    field = "first_offset" if state.preview_mode == "FIRST" else "third_offset"
    for i, label in enumerate(("Right", "Up", "Forward")):
        body.prop(state, field, index=i, text=label)
    draw_preview(body, state, constraints_link=True)


def draw_preview(layout, state, constraints_link=False):
    """Character preview controls, shared by the Constraints and Animation workspaces."""
    if state.identifier in hatch.HATCH_PREFABS:
        return
    box = layout.box()
    box.label(text="Character Preview", icon="ARMATURE_DATA")
    box.prop(state, "preview_hands")
    if not preview.session:
        row = box.row(align=True)
        row.prop(state, "body_model", text="")
        row.prop(state, "preview_mode", text="")
        box.operator("b3d.item_preview", text="Preview Character", icon="CAMERA_DATA").action = "START"
    else:
        draw_preview_targets(box, state)
        if constraints_link:
            box.operator("b3d.studio_navigate", text="Edit Game Constraints", icon="CONSTRAINT").destination = "CONSTRAINTS"
        if state.preview_mode == "FIRST":
            box.prop(state, "preview_pitch")
        row = box.row(align=True)
        row.operator("b3d.item_preview", text="Camera", icon="CAMERA_DATA").action = "FOCUS"
        row.operator("b3d.item_preview", text="Stop", icon="CANCEL").action = "STOP"
        if preview.session.placement_distance is not None:
            box.label(text=f"Item origin distance · {preview.session.placement_distance:.3f} m")
        if preview.session.reach_errors:
            text = " · ".join(f"{side} {'free' if error is None else f'{error:.0f} mm'}"
                              for side, error in zip(("L", "R"), preview.session.reach_errors))
            box.label(text=f"Palm to grip · {text}")
    if preview.status and not preview.session:
        box.label(text=preview.status, icon="INFO")


def draw_preview_targets(layout, state):
    row = layout.row(align=True)
    for chain, label in (("l", "Left Grip"), ("r", "Right Grip")):
        target = palm(state, chain)
        button = row.row()
        button.enabled = target is not None
        button.operator("b3d.select_item_attachment", text=label, icon="EMPTY_ARROWS").object_name = (
            target.name if target else "")


def draw_animations(layout, state):
    header, body = layout.panel("item_animations", default_closed=False)
    header.label(text="Animations")
    if body is None:
        return
    shown = set()
    for index, row in enumerate(state.clips):
        if row.action and row.target and (row.name, row.source) not in shown:
            shown.add((row.name, row.source))
            body.operator("b3d.select_item_clip", text=f"{row.name} · {row.source}", icon="ACTION").index = index
    for row in state.sources:
        if row.folder != state.source_folder:
            body.operator("b3d.import_item_companion", text=row.name, icon="FILE_FOLDER").directory = row.folder
    body.operator("b3d.import_item_companion", icon="IMPORT")
    body.operator("b3d.refresh_item_sources", icon="FILE_REFRESH")
    for notice in state.notice.splitlines():
        body.label(text=notice, icon="ERROR")


@persistent
def refresh_open_catalog(*_):
    from . import refresh_models, refresh_results

    state = open_workspace(bpy.context.scene) if bpy.context.scene else None
    if state:
        activate_collection(bpy.context, state)
        refresh_results(bpy.context.scene.b3d)
        refresh_models(bpy.context.scene.b3d)


CLASSES = (StudioClip, StudioSource, AlsoReplace, ItemWorkspace,B3D_OT_open_item, B3D_OT_save_item, B3D_OT_import_item_companion,
           B3D_OT_refresh_item_sources, B3D_OT_adopt_item,
           B3D_OT_select_item_clip, B3D_OT_item_preview, B3D_OT_export_item_pose, B3D_OT_select_item_attachment)


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Scene.b3d_item = PointerProperty(type=ItemWorkspace)
    bpy.app.handlers.load_post.append(refresh_open_catalog)
    for name in PREVIEW_HANDLERS:
        handler = getattr(bpy.app.handlers, name)
        if preview.before_scene_change not in handler:
            handler.append(preview.before_scene_change)
    for name in PREVIEW_CLEANUP_HANDLERS:
        getattr(bpy.app.handlers, name).append(preview.cleanup_restored_preview)
    for name in PREVIEW_PAUSE_HANDLERS:
        getattr(bpy.app.handlers, name).append(preview.pause_preview)
    for name in PREVIEW_RESUME_HANDLERS:
        getattr(bpy.app.handlers, name).append(preview.resume_after_change)


def unregister():
    bpy.app.handlers.load_post.remove(refresh_open_catalog)
    for name in PREVIEW_HANDLERS:
        handler = getattr(bpy.app.handlers, name)
        if preview.before_scene_change in handler:
            handler.remove(preview.before_scene_change)
    for name in PREVIEW_CLEANUP_HANDLERS:
        getattr(bpy.app.handlers, name).remove(preview.cleanup_restored_preview)
    for name in PREVIEW_PAUSE_HANDLERS:
        getattr(bpy.app.handlers, name).remove(preview.pause_preview)
    for name in PREVIEW_RESUME_HANDLERS:
        getattr(bpy.app.handlers, name).remove(preview.resume_after_change)
    if bpy.app.timers.is_registered(preview.resume_preview):
        bpy.app.timers.unregister(preview.resume_preview)
    preview.stop()
    del bpy.types.Scene.b3d_item
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
