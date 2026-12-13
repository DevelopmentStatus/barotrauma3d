"""Item-local motion for placed, loose and held visuals."""

import math
from pathlib import Path
import xml.etree.ElementTree as ET

import bpy
from bpy.app.handlers import persistent
from bpy.props import BoolProperty, EnumProperty, FloatProperty, FloatVectorProperty, PointerProperty, StringProperty
from bpy.types import Operator, PropertyGroup
from mathutils import Matrix, Vector

from . import game_dir, item_profiles, mod_dir, prefs, studio_item_preview
from .studio_package import export_package, xyz

VIEWS = (("placed", "Placed / Loose", ""), ("firstPerson", "Held · First Person", ""), ("fullBody", "Held · Full Body", ""))
CHANNELS = ("position", "rotation", "size")
preview = None


def change_view(state, context):
    session = studio_item_preview.session
    if session and session.scene == context.scene and state.view in {"firstPerson", "fullBody"}:
        context.scene.b3d_item.preview_mode = "FIRST" if state.view == "firstPerson" else "BODY"
    update_preview()


def change_transform(_placement, _context):
    update_preview()


class MotionPlacement(PropertyGroup):
    enabled: BoolProperty(name="Use Custom Motion", options=set(), update=change_transform)
    position: FloatVectorProperty(name="Position", unit="LENGTH", min=-4, max=4, update=change_transform)
    rotation: FloatVectorProperty(name="Rotation", subtype="EULER", min=-8 * math.pi, max=8 * math.pi,
                                  update=change_transform)
    size: FloatProperty(name="Size", default=1, min=.1, max=4, update=change_transform)


class ItemMotion(PropertyGroup):
    view: EnumProperty(name="Placement", items=VIEWS, options=set(), update=change_view)
    placed: PointerProperty(type=MotionPlacement)
    firstPerson: PointerProperty(type=MotionPlacement)
    fullBody: PointerProperty(type=MotionPlacement)
    source: StringProperty()
    notice: StringProperty()


def values(state, view):
    placement = getattr(state, view)
    if placement.enabled:
        return tuple(placement.position), tuple(placement.rotation), placement.size
    return None


def paths(view):
    return [f"b3d_item_motion.{view}.{channel}" for channel in CHANNELS]


def curves(scene):
    from .item_workspace import action_curves

    animation = scene.animation_data
    return action_curves(animation.action, getattr(animation, "action_slot", None)) if animation and animation.action else ()


def frames_for(scene, view):
    return {float(key.co.x) for curve in curves(scene) if curve.data_path in paths(view)
            for key in curve.keyframe_points}


def find_profile(folder, identifier):
    manifest = folder / item_profiles.MANIFEST
    if not manifest.is_file():
        return None
    root = item_profiles.safe_xml(manifest)
    candidates = [node for node in root.findall("VisualDefinition") if node.get("kind") == "itemMotion"
                  and node.get("key", "").casefold() == identifier.casefold()]
    if not candidates:
        return None
    if len(candidates) != 1:
        raise ValueError("The package has multiple motion profiles for this item.")
    document = item_profiles.safe_xml(item_profiles.package_file(folder, candidates[0].get("file", "")))
    validate(document)
    return document


def validate(document):
    if document.tag != "ItemMotion" or document.attrib != {"schemaVersion": "1"} or not 1 <= len(document) <= 3:
        raise ValueError("Expected a supported ItemMotion profile.")
    known = {name for name, _, _ in VIEWS}
    for node in document:
        view = node.get("view")
        if node.tag != "Placement" or view not in known or set(node.attrib) != {"view"} or not 1 <= len(node) <= 601:
            raise ValueError("Expected one motion track for each authored placement.")
        known.remove(view)
        previous = -1
        for index, key in enumerate(node):
            if key.tag != "Key" or len(key) or set(key.attrib) != {"time", "position", "rotation", "size"}:
                raise ValueError("Invalid motion key.")
            time = item_profiles.numbers(key.get("time"), 1)[0]
            position = item_profiles.numbers(key.get("position"), 3)
            rotation = item_profiles.numbers(key.get("rotation"), 3)
            size = item_profiles.numbers(key.get("size"), 1)[0]
            if (not previous < time <= 10 or index == 0 and time != 0 or not .1 <= size <= 4
                    or max(map(abs, position)) > 4 or max(map(abs, rotation)) > 8 * math.pi + 1e-6):
                raise ValueError("Motion keys must start at zero and use finite in-range transforms.")
            previous = time
        if len(node) > 1 and previous < .05:
            raise ValueError("The motion loop is too short.")


def load_profile(scene, document, source):
    state = scene.b3d_item_motion
    fps = scene.render.fps / scene.render.fps_base
    start = scene.frame_start
    for name, _, _ in VIEWS:
        track = getattr(state, name)
        for curve in curves(scene):
            if curve.data_path in paths(name):
                curve.keyframe_points.clear()
        track.enabled = False
        track.position, track.rotation, track.size = (0, 0, 0), (0, 0, 0), 1
    for placement in document:
        name = placement.get("view")
        track = getattr(state, name)
        track.enabled = True
        for key in placement:
            track.position = item_profiles.numbers(key.get("position"), 3)
            track.rotation = item_profiles.numbers(key.get("rotation"), 3)
            track.size = item_profiles.numbers(key.get("size"), 1)[0]
            if len(placement) > 1:
                frame = start + float(key.get("time")) * fps
                for path in paths(name):
                    scene.keyframe_insert(data_path=path, frame=frame, group=f"Item Motion · {name}")
                scene.frame_end = max(scene.frame_end, math.ceil(frame))
        for curve in curves(scene):
            if curve.data_path in paths(name):
                for key in curve.keyframe_points:
                    key.interpolation = "LINEAR"
    state.source, state.notice = source, ""
    scene.frame_set(start)


def discover(scene, identifier):
    game = game_dir()
    matches = []
    for directory in (game / "LocalMods", game.parent.parent / "workshop/content/602960"):
        if not directory.is_dir() or directory.name == "LocalMods" and not prefs().include_local_mods:
            continue
        for folder in sorted(path for path in directory.iterdir() if path.is_dir()):
            try:
                document = find_profile(folder, identifier)
                if document is not None:
                    matches.append((folder, document))
            except (ValueError, OSError, ET.ParseError) as error:
                scene.b3d_item_motion.notice = f"{folder.name}: {error}"
    if len(matches) == 1:
        folder, document = matches[0]
        load_profile(scene, document, folder.name)
    elif matches:
        scene.b3d_item_motion.notice = "Several mods define item motion. Choose a source with Import Item Motion."


def has_motion(scene):
    state = getattr(scene, "b3d_item_motion", None)
    return state is not None and any(getattr(state, name).enabled for name, _, _ in VIEWS)


def export_motion(scene, item):
    """Write the item motion document and return its path inside the mod."""
    package = scene.b3d
    return export_package(mod_dir(package), package.mod_name, item.identifier, document_for(scene), kind="itemMotion")


def document_for(scene):
    state = scene.b3d_item_motion
    doc = ET.Element("ItemMotion", schemaVersion="1")
    fps = scene.render.fps / scene.render.fps_base
    current, subframe = scene.frame_current, scene.frame_subframe
    try:
        for name, _, _ in VIEWS:
            if not getattr(state, name).enabled:
                continue
            frame_keys = frames_for(scene, name)
            start = min(frame_keys, default=current + subframe)
            end = max(frame_keys, default=start)
            if (end - start) / fps > 10:
                raise ValueError("Item motion can loop for up to ten seconds.")
            steps = min(600, max(1, math.ceil((end - start) / fps * 60)))
            samples = frame_keys | {start + (end - start) * i / steps for i in range(steps + 1)}
            if len(samples) > 601:
                samples = {start + (end - start) * i / steps for i in range(steps + 1)}
            track = ET.SubElement(doc, "Placement", view=name)
            for frame in sorted(samples):
                whole = math.floor(frame)
                scene.frame_set(whole, subframe=frame - whole)
                position, rotation, size = values(state, name)
                ET.SubElement(track, "Key", time=xyz(((frame - start) / fps,)), position=xyz(position),
                              rotation=xyz(rotation), size=xyz((size,)))
    finally:
        scene.frame_set(current, subframe=subframe)
    validate(doc)
    return doc


def update_preview():
    if preview is None:
        return
    scene, root, mount, base, constraint = preview
    motion = values(scene.b3d_item_motion, scene.b3d_item_motion.view)
    if motion is None:
        mount.matrix_world = base
        return
    position, (x, y, z), size = motion
    result = base @ Matrix.Rotation(z, 4, "Z") @ Matrix.Rotation(y, 4, "Y") @ Matrix.Rotation(x, 4, "X") @ Matrix.Scale(size, 4)
    result.translation = base.translation + base.to_quaternion() @ Vector(position)
    mount.matrix_world = result


@persistent
def stop_preview(*_):
    global preview
    if preview is not None:
        _, root, mount, _, constraint = preview
        preview = None
        try:
            root.constraints.remove(constraint)
        except (RuntimeError, ReferenceError):
            pass
        try:
            bpy.data.objects.remove(mount, do_unlink=True)
        except ReferenceError:
            pass


@persistent
def on_frame(scene, *_):
    if preview is not None and scene == preview[0]:
        update_preview()


@persistent
def clean_restored_preview(*_):
    mounts = {obj for obj in bpy.data.objects if obj.get("b3d_item_motion_preview")}
    if mounts:
        for obj in bpy.data.objects:
            for constraint in list(obj.constraints):
                if constraint.type == "COPY_TRANSFORMS" and constraint.target in mounts:
                    obj.constraints.remove(constraint)
        for mount in mounts:
            bpy.data.objects.remove(mount, do_unlink=True)


class B3D_OT_preview_item_motion(Operator):
    bl_idname = "b3d.preview_item_motion"
    bl_label = "Preview Item Motion"
    bl_description = "Play the custom item motion on the item in the viewport, or stop it"

    def execute(self, context):
        global preview
        from . import studio
        from .item_workspace import open_workspace
        if preview is not None:
            stop_preview()
            return {"FINISHED"}
        item = open_workspace(context.scene)
        if item is None:
            return {"CANCELLED"}
        studio_item_preview.stop()
        studio.stop()
        context.view_layer.update()
        base = item.root.matrix_world.copy()
        mount = bpy.data.objects.new("Item Motion Preview", None)
        mount["b3d_item_motion_preview"] = True
        context.scene.collection.objects.link(mount)
        mount.hide_set(True)
        mount.hide_select = mount.hide_render = True
        constraint = item.root.constraints.new("COPY_TRANSFORMS")
        constraint.name = "Item Motion Preview"
        constraint.target = mount
        preview = (context.scene, item.root, mount, base, constraint)
        update_preview()
        return {"FINISHED"}


class B3D_OT_key_item_motion(Operator):
    bl_idname = "b3d.key_item_motion"
    bl_label = "Key Position, Rotation and Size"
    bl_description = "Key this placement's position, rotation and size at the current frame"
    bl_options = {"UNDO"}

    def execute(self, context):
        scene = context.scene
        state = scene.b3d_item_motion
        getattr(state, state.view).enabled = True
        for path in paths(state.view):
            scene.keyframe_insert(data_path=path, frame=scene.frame_current_final, group=f"Item Motion · {state.view}")
        return {"FINISHED"}


class B3D_OT_export_item_motion(Operator):
    bl_idname = "b3d.export_item_motion"
    bl_label = "Export Item Motion"
    bl_description = "Write the item motion XML to the output mod"

    def execute(self, context):
        from .item_workspace import open_workspace

        item = open_workspace(context.scene)
        if item is None:
            return {"CANCELLED"}
        try:
            self.report({"INFO"}, f"Saved {export_motion(context.scene, item)}")
        except (OSError, RuntimeError, ValueError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


class B3D_OT_item_motion_range(Operator):
    bl_idname = "b3d.item_motion_range"
    bl_label = "Set Motion Preview Range"
    bl_description = "Fit the timeline's preview range to this placement's keys"
    bl_options = {"UNDO"}

    def execute(self, context):
        scene = context.scene
        frames = frames_for(scene, scene.b3d_item_motion.view)
        if len(frames) < 2:
            self.report({"INFO"}, "Key at least two frames for this placement.")
            return {"CANCELLED"}
        scene.use_preview_range = True
        scene.frame_preview_start, scene.frame_preview_end = math.floor(min(frames)), math.ceil(max(frames))
        scene.frame_set(scene.frame_preview_start)
        return {"FINISHED"}


class B3D_OT_import_item_motion(Operator):
    bl_idname = "b3d.import_item_motion"
    bl_label = "Import Item Motion"
    bl_description = "Load item motion from a mod folder"
    bl_options = {"UNDO"}
    directory: StringProperty(subtype="DIR_PATH")
    filter_folder: BoolProperty(default=True, options={"HIDDEN"})

    def invoke(self, context, _event):
        context.window_manager.fileselect_add(self)
        return {"RUNNING_MODAL"}

    def execute(self, context):
        from .item_workspace import open_workspace

        item = open_workspace(context.scene)
        if item is None:
            return {"CANCELLED"}
        try:
            folder = Path(bpy.path.abspath(self.directory))
            document = find_profile(folder, item.identifier)
            if document is None:
                raise ValueError("The selected package has no motion profile for this item.")
            load_profile(context.scene, document, folder.name)
        except (OSError, RuntimeError, ValueError, ET.ParseError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


def draw(layout, scene):
    header, panel = layout.panel("item_motion", default_closed=False)
    header.label(text="Item Motion")
    if panel is None:
        return
    state = scene.b3d_item_motion
    panel.prop(state, "view")
    track = getattr(state, state.view)
    panel.prop(track, "enabled")
    if track.enabled:
        panel.prop(track, "position")
        panel.prop(track, "rotation")
        panel.prop(track, "size")
    row = panel.row(align=True)
    row.operator("b3d.preview_item_motion", text="Stop Preview" if preview else "Object Preview")
    panel.operator("b3d.key_item_motion", icon="KEY_HLT")
    panel.operator("b3d.item_motion_range", icon="PREVIEW_RANGE")
    panel.operator("b3d.import_item_motion", icon="IMPORT")
    if state.source:
        panel.label(text=state.source)
    if state.notice:
        panel.label(text=state.notice, icon="INFO")


CLASSES = (MotionPlacement, ItemMotion, B3D_OT_preview_item_motion, B3D_OT_key_item_motion,
           B3D_OT_export_item_motion, B3D_OT_item_motion_range, B3D_OT_import_item_motion)
HANDLERS = (("frame_change_post", on_frame), ("load_pre", stop_preview), ("save_pre", stop_preview),
            ("undo_pre", stop_preview), ("redo_pre", stop_preview), ("load_post", clean_restored_preview),
            ("undo_post", clean_restored_preview), ("redo_post", clean_restored_preview))


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Scene.b3d_item_motion = PointerProperty(type=ItemMotion)
    for event, callback in HANDLERS:
        getattr(bpy.app.handlers, event).append(callback)


def unregister():
    stop_preview()
    for event, callback in HANDLERS:
        getattr(bpy.app.handlers, event).remove(callback)
    del bpy.types.Scene.b3d_item_motion
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
