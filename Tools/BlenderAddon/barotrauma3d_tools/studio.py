"""Stock hatch authoring in the Barotrauma sidebar."""

import math
from pathlib import Path
import time
import xml.etree.ElementTree as ET

import bmesh
import bpy
from bpy.app.handlers import persistent
from bpy.props import BoolProperty, EnumProperty, FloatProperty, FloatVectorProperty, PointerProperty
from bpy.types import Object, Operator, PropertyGroup
from mathutils import Matrix, Vector

from . import add_facing_guide, game_dir, gamedata, import_glb, mod_dir, prefs, select_only
from .studio_host import PreviewHost, revision
from .studio_package import PROFILE, export_package, glb_coordinates, preview_command, xyz

FRAME = "Hatch_Frame"
LEAF_A = "Hatch_Leaf_A"
LEAF_B = "Hatch_Leaf_B"
BUTTON = "DoorButton"
ROLES = (("frame", FRAME), ("leaf_a", LEAF_A), ("leaf_b", LEAF_B))
HATCH_PREFABS = {"hatch", "hatchwbuttons"}
session = None
status = ""

class B3DStudioState(PropertyGroup):
    prefab: EnumProperty(name="Stock item", items=[
        ("hatch", "Hatch", "Watertight hatch"),
        ("hatchwbuttons", "Hatch with buttons", "Watertight hatch with integrated controls"),
    ])
    frame: PointerProperty(name="Frame", type=Object)
    leaf_a: PointerProperty(name="Leaf A", type=Object)
    leaf_b: PointerProperty(name="Leaf B", type=Object)
    button: PointerProperty(name="Door button", type=Object)
    axis_a: FloatVectorProperty(name="Axis A", default=(0, 1, 0))
    axis_b: FloatVectorProperty(name="Axis B", default=(0, -1, 0))
    rest_a: FloatVectorProperty(name="Rest A (m)", default=(0, 0, 0))
    rest_b: FloatVectorProperty(name="Rest B (m)", default=(0, 0, 0))
    travel_a: FloatProperty(name="Travel A (m)", min=0, default=0.501, precision=3)
    travel_b: FloatProperty(name="Travel B (m)", min=0, default=0.501, precision=3)
    fraction: FloatProperty(name="Open fraction", min=0, max=1, default=0, subtype="FACTOR")
    cycle: BoolProperty(name="Cycle open and closed", default=False)
    follow: BoolProperty(name="Follow frame with door button", default=False)
    button_offset: FloatVectorProperty(name="Button offset (m)", default=(0.58, 0, 0.12))
    clip: BoolProperty(name="Clip moving leaves", default=False)
    clip_center: FloatVectorProperty(name="Box center (m)", default=(0, 0, 0))
    clip_half: FloatVectorProperty(name="Box half-extents (m)", default=(0.50, 0.49058, 0.15), min=0.0001)


def hatch_paths():
    roots = gamedata.model_roots(game_dir(), bpy.path.abspath(prefs().b3d_mod_dir))
    for _, root in reversed(roots):
        folder = root / "Props" / "Hatch_Watertight"
        paths = [folder / (name + ".glb") for _, name in ROLES]
        if all(path.is_file() for path in paths):
            return paths
    raise RuntimeError("Could not find the three stock hatch GLBs. Check the Barotrauma 3D mod folder in Preferences.")


def button_path():
    roots = gamedata.model_roots(game_dir(), bpy.path.abspath(prefs().b3d_mod_dir))
    for _, root in reversed(roots):
        path = root / "Props/WallItems/DoorButton.glb"
        if path.is_file():
            return path
    raise RuntimeError("Could not find the stock DoorButton.glb.")


def targets(state, scene):
    roles = (*ROLES, ("button", BUTTON)) if state.follow else ROLES
    objects = tuple(getattr(state, role) for role, _ in roles)
    for ob, (_, name) in zip(objects, roles):
        if ob is None or ob.name not in scene.objects or ob.type != "MESH" or ob.get("b3d_studio_id") != name:
            raise RuntimeError(f"Assign the stock {name} mesh in this scene.")
    if any(ob.parent != objects[0] for ob in objects[1:]):
        raise RuntimeError("The leaves and optional button must belong to the selected hatch frame.")
    return objects


def blender_coordinates(value):
    return Vector((value[0], -value[2], value[1]))


def profile(state):
    model = ET.Element("Model", schemaVersion="1", anchor=FRAME)
    sliders = ET.Element("Constraints")
    for label, name in (("a", LEAF_A), ("b", LEAF_B)):
        rest = getattr(state, f"rest_{label}")
        axis = getattr(state, f"axis_{label}")
        travel = getattr(state, f"travel_{label}")
        length = Vector(axis).length
        if not all(math.isfinite(v) for v in (*rest, *axis, travel, length)) or length < 1e-5 or travel < 0:
            raise RuntimeError(f"Leaf {label.upper()} needs a finite rest, a nonzero axis, and nonnegative travel.")
        rest_id = f"leaf_{label}_rest"
        ET.SubElement(model, "VirtualAttachment", id=rest_id, parent=FRAME, position=xyz(glb_coordinates(rest)))
        slider = ET.SubElement(sliders, "SliderConstraint", target=name, rest=rest_id,
                               axis=xyz(glb_coordinates(axis)), min="0", max=f"{travel:.8g}")
        ET.SubElement(slider, "Binding", property="Fraction", source="Door.OpenFraction")
    if state.follow:
        if not all(math.isfinite(value) for value in state.button_offset):
            raise RuntimeError("Door Button Follow needs a finite offset.")
        ET.SubElement(sliders, "FollowConstraint", target=BUTTON, source=FRAME,
                      offset=xyz(glb_coordinates(state.button_offset)))
    model.append(sliders)
    if state.clip:
        if not all(math.isfinite(v) for v in (*state.clip_center, *state.clip_half)) or min(state.clip_half) <= 0:
            raise RuntimeError("Clip Box needs a finite center and positive half-extents.")
        group = ET.SubElement(model, "RenderModifiers")
        ET.SubElement(group, "ClipBox", name="HatchOpening", anchor=FRAME, targets=f"{LEAF_A} {LEAF_B}",
                      center=xyz(glb_coordinates(state.clip_center)),
                      halfExtents=xyz(abs(v) for v in glb_coordinates(state.clip_half)))
    return model


def import_piece(context, path, key, role, parent):
    imported = import_glb(context, path, key)
    meshes = [obj for obj in imported if obj.type == "MESH"]
    if len(meshes) != 1:
        for obj in imported:
            bpy.data.objects.remove(obj, do_unlink=True)
        raise RuntimeError(f"{path.name} should contain one mesh.")
    obj = meshes[0]
    world = obj.matrix_world.copy()
    obj.parent = parent
    obj.matrix_parent_inverse = Matrix.Identity(4)
    obj.matrix_world = world
    for other in imported:
        if other != obj:
            bpy.data.objects.remove(other, do_unlink=True)
    obj["b3d_studio_id"] = role
    obj["b3d_reference"] = "Studio stock hatch"
    return obj


class B3D_OT_studio_hatch(Operator):
    bl_idname = "b3d.studio_hatch"
    bl_label = "Import Stock Hatch"
    bl_description = "Load the existing frame and both hatch leaves as a Studio authoring reference"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        stop()
        from .item_workspace import open_workspace

        if open_workspace(context.scene):
            self.report({"ERROR"}, "Open the hatch through Assets to edit it in its own item project.")
            return {"CANCELLED"}
        prior = set(bpy.data.objects)
        try:
            pieces = load_hatch(context, hatch_paths())
            pieces[0].location += context.scene.cursor.location
            add_facing_guide([pieces[0]], (0, -1, 0))
            select_only(context, pieces)
            context.view_layer.objects.active = pieces[0]
        except Exception as error:
            for obj in list(bpy.data.objects):
                if obj not in prior:
                    bpy.data.objects.remove(obj, do_unlink=True)
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


def load_hatch(context, paths, root=None):
    pieces = []
    for (_, role), path in zip(ROLES, paths):
        pieces.append(import_piece(context, path, f"Props/Hatch_Watertight/{role}", role,
                                   pieces[0] if pieces else root))
    state = context.scene.b3d_studio
    state.frame, state.leaf_a, state.leaf_b = pieces
    state.follow = False
    state.button = None
    state.travel_a = float(pieces[1].get("open_travel_m", 0.501))
    state.travel_b = float(pieces[2].get("open_travel_m", 0.501))
    return pieces


class B3D_OT_studio_button(Operator):
    bl_idname = "b3d.studio_button"
    bl_label = "Add Stock Door Button"
    bl_description = "Use a stock DoorButton visual and attach it to the hatch frame with a Follow offset"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        stop()
        state = context.scene.b3d_studio
        try:
            frame = state.frame
            if frame is None or frame.name not in context.scene.objects or frame.get("b3d_studio_id") != FRAME:
                raise RuntimeError("Import or choose a stock hatch frame first.")
            if state.button is None or state.button.parent != frame or state.button.name not in context.scene.objects:
                state.button = import_piece(context, button_path(), "Props/WallItems/DoorButton", BUTTON, frame)
                state.button.matrix_basis = Matrix.Identity(4)
            state.follow = True
            select_only(context, [state.button])
        except (OSError, RuntimeError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


def clip_mesh(source, mesh, local, center, half):
    """Clip proxy geometry against the six stationary frame planes."""
    inverse = local.inverted_safe()
    normal_transform = local.to_3x3().transposed()
    bm = bmesh.new()
    try:
        bm.from_mesh(source)
        for index in range(3):
            for sign in (-1, 1):
                normal = Vector((0, 0, 0))
                normal[index] = sign
                point = inverse @ (center + normal * half[index])
                bmesh.ops.bisect_plane(bm, geom=[*bm.verts, *bm.edges, *bm.faces], dist=1e-6,
                                       plane_co=point, plane_no=(normal_transform @ normal).normalized(),
                                       clear_outer=True)
        bm.to_mesh(mesh)
    finally:
        bm.free()
    mesh.update()


class HatchPreview:
    def __init__(self, context, command):
        self.scene = context.scene
        self.view_layer = context.view_layer
        self.state = self.scene.b3d_studio
        self.sources = targets(self.state, self.scene)
        self.visibility = [(ob, ob.hide_get(view_layer=self.view_layer), ob.select_get(view_layer=self.view_layer))
                           for ob in (*self.sources, *(child for source in self.sources for child in source.children
                                                       if child.get("b3d_facing_guide") and child.name in self.view_layer.objects))]
        self.stock_depth = tuple(max(abs(corner[1]) for corner in leaf.bound_box) for leaf in self.sources[1:3])
        self.active = self.view_layer.objects.active
        self.host = PreviewHost(command)
        self.loaded = None
        self.sent_revision = None
        self.sent_rails = ()
        self.accepted_rails = ()
        self.failed_revision = None
        self.last_sample = None
        self.tick = 0
        self.playing = True
        self.steps = 0
        self.last_time = time.monotonic()
        self.ready = False
        self.collection = None
        self.clipped_meshes = {}
        self.clip_keys = {}
        try:
            self.host.send("hello", protocol=1)
            self.collection = bpy.data.collections.new("Barotrauma Studio Preview")
            self.scene.collection.children.link(self.collection)
            self.copies = []
            for source in self.sources:
                copy = source.copy()
                copy.name = source.name + " (Studio preview)"
                copy.hide_select = True
                self.collection.objects.link(copy)
                self.copies.append(copy)
            self.copies[0].parent = None
            for copy in self.copies[1:]:
                copy.parent = self.copies[0]
            self.rails = []
            for label in ("A", "B"):
                arrow = bpy.data.objects.new("Studio rail " + label, None)
                arrow.parent = self.copies[0]
                arrow.empty_display_type = "SINGLE_ARROW"
                arrow.show_in_front = True
                arrow.hide_select = True
                self.collection.objects.link(arrow)
                self.rails.append(arrow)
            self.box = bpy.data.objects.new("Studio Clip Box", None)
            self.box.parent = self.copies[0]
            self.box.empty_display_type = "CUBE"
            self.box.empty_display_size = 1
            self.box.show_in_front = True
            self.box.hide_select = True
            self.box.hide_viewport = True
            self.collection.objects.link(self.box)
            for source, _, _ in self.visibility:
                source.hide_set(True, view_layer=self.view_layer)
        except Exception:
            self.close()
            raise

    def poll(self):
        global status
        response = self.host.poll()
        if response:
            kind = response.get("type")
            if kind == "capabilities":
                if (response.get("protocol"), response.get("schema"), response.get("tickRate")) != (1, 1, 60):
                    raise RuntimeError("Incompatible Studio preview host.")
                self.ready = True
            elif kind == "loaded":
                if response["revision"] != self.sent_revision:
                    raise RuntimeError("Preview acknowledged the wrong graph revision.")
                self.loaded = self.sent_revision
                self.accepted_rails = self.sent_rails
                self.failed_revision = None
                self.tick = response["tick"]
                self.last_sample = None
                self.last_time = time.monotonic()
            elif kind == "pose":
                if response["revision"] != self.loaded:
                    raise RuntimeError("Preview returned a pose for a stale graph revision.")
                self.tick = response["tick"]
                self.apply(response)
                status = f"{'Playing' if self.playing else 'Paused'} · Tick {self.tick} · {self.last_sample:.0%} open"
            elif kind == "error":
                if self.sent_revision == self.loaded:
                    raise RuntimeError(response["message"])
                self.failed_revision = self.sent_revision
                status = f"Last valid preview · {response['message']}"
            else:
                raise RuntimeError("Unexpected Studio preview message.")
        if self.host.pending is not None or not self.ready:
            return

        try:
            if targets(self.state, self.scene) != self.sources:
                raise RuntimeError("Stop preview before changing the hatch targets.")
            xml = ET.tostring(profile(self.state), encoding="unicode")
        except RuntimeError as error:
            status = f"Last valid preview · {error}"
            return
        desired = revision(xml)
        if desired != self.loaded:
            if desired != self.failed_revision:
                self.sent_revision = desired
                self.sent_rails = tuple(
                    (Vector(getattr(self.state, f"rest_{label}")), Vector(getattr(self.state, f"axis_{label}")),
                     getattr(self.state, f"travel_{label}"))
                    for label in ("a", "b"))
                self.host.send("load", revision=desired, xml=xml)
            return

        now = time.monotonic()
        if self.playing:
            ticks = min(6, int((now - self.last_time) * 60))
        else:
            ticks = min(6, self.steps)
        if self.state.cycle:
            phase = (self.tick + ticks) % 120 / 60
            fraction = 1 - abs(phase - 1)
        else:
            fraction = self.state.fraction
        if not ticks and fraction == self.last_sample:
            return
        self.steps = max(0, self.steps - ticks)
        self.last_time = now
        self.last_sample = fraction
        self.host.send("sample", revision=self.loaded, ticks=ticks, fraction=fraction)

    def apply(self, response):
        self.copies[0].matrix_world = self.sources[0].matrix_world
        box = response.get("clip")
        if box is not None:
            center = blender_coordinates(box["center"])
            half = Vector(tuple(abs(value) for value in blender_coordinates(box["half"])))
            self.box.location = center
            self.box.scale = half
        self.box.hide_viewport = box is None
        for label, source, copy, stock_depth in zip(("a", "b"), self.sources[1:3], self.copies[1:3], self.stock_depth):
            local_offset = blender_coordinates(response[label])
            copy.matrix_basis = source.matrix_basis.copy()
            copy.location += local_offset
            copy.hide_viewport = box is None and self.last_sample >= 0.995
            if copy.hide_viewport:
                continue
            if box is None:
                center, half = Vector((0, 0, 0)), Vector((1000, stock_depth, 1000))
            local = copy.matrix_parent_inverse @ copy.matrix_basis
            key = tuple(center) + tuple(half) + tuple(value for row in local for value in row)
            if self.clip_keys.get(label) != key:
                if label not in self.clipped_meshes:
                    self.clipped_meshes[label] = source.data.copy()
                clip_mesh(source.data, self.clipped_meshes[label], local, center, half)
                self.clip_keys[label] = key
            copy.data = self.clipped_meshes[label]
        if response.get("button") is not None and len(self.copies) == 4:
            self.copies[3].location = blender_coordinates(response["button"])
        for arrow, (rest, axis, travel) in zip(self.rails, self.accepted_rails):
            arrow.location = rest
            arrow.rotation_mode = "QUATERNION"
            arrow.rotation_quaternion = axis.to_track_quat("Z", "Y")
            arrow.empty_display_size = max(0.05, travel)

    def close(self):
        try:
            self.host.close()
        finally:
            for source, hidden, selected in self.visibility:
                try:
                    source.hide_set(hidden, view_layer=self.view_layer)
                    source.select_set(selected, view_layer=self.view_layer)
                except (ReferenceError, RuntimeError):
                    pass
            try:
                if self.active in self.sources:
                    self.view_layer.objects.active = self.active
            except (ReferenceError, RuntimeError):
                pass
            if self.collection is not None:
                for obj in list(self.collection.objects):
                    bpy.data.objects.remove(obj, do_unlink=True)
                bpy.data.collections.remove(self.collection)
            for mesh in self.clipped_meshes.values():
                bpy.data.meshes.remove(mesh)


def stop():
    global session
    previous, session = session, None
    if bpy.app.timers.is_registered(poll):
        bpy.app.timers.unregister(poll)
    if previous:
        previous.close()


def poll():
    global status, session
    try:
        if bpy.context.scene != session.scene:
            raise RuntimeError("Preview stopped because the scene changed.")
        session.poll()
    except (RuntimeError, OSError, ValueError, KeyError, ReferenceError) as error:
        previous, session = session, None
        status = str(error)
        previous.close()
        interval = None
    else:
        interval = 1 / 60
    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type == "VIEW_3D":
                area.tag_redraw()
    return interval


@persistent
def stop_before_change(*_):
    stop()


class B3D_OT_studio_play(Operator):
    bl_idname = "b3d.studio_play"
    bl_label = "Play or Pause Studio"
    bl_description = "Play or pause the hatch simulation"

    def execute(self, context):
        global session, status
        try:
            if session:
                session.playing = not session.playing
                session.last_time = time.monotonic()
                status = "Playing" if session.playing else f"Paused · Tick {session.tick}"
            else:
                from . import studio_motion

                studio_motion.stop_preview()
                session = HatchPreview(context, preview_command())
                status = "Waiting for Studio preview host"
                bpy.app.timers.register(poll)
        except (OSError, RuntimeError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


class B3D_OT_studio_step(Operator):
    bl_idname = "b3d.studio_step"
    bl_label = "Step Studio"
    bl_description = "Advance the paused hatch simulation by one tick"

    @classmethod
    def poll(cls, context):
        return session is not None

    def execute(self, context):
        session.playing = False
        session.steps += 1
        return {"FINISHED"}


class B3D_OT_studio_stop(Operator):
    bl_idname = "b3d.studio_stop"
    bl_label = "Stop Studio"
    bl_description = "Stop the hatch simulation and return the parts to rest"

    def execute(self, context):
        global status
        stop()
        status = ""
        return {"FINISHED"}


class B3D_OT_studio_export(Operator):
    bl_idname = "b3d.studio_export"
    bl_label = "Export Hatch Profile"
    bl_description = "Write the Slider profile and package metadata while using the installed GLBs"

    def execute(self, context):
        state = context.scene.b3d_studio
        package = context.scene.b3d
        try:
            targets(state, context.scene)
            hatch_paths()
            if state.follow:
                button_path()
            path = export_package(mod_dir(package), package.mod_name, state.prefab, profile(state))
        except (OSError, RuntimeError, ValueError, ET.ParseError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        self.report({"INFO"}, f"Saved {path}")
        return {"FINISHED"}


def draw_workflow(layout, context, nav, section, package, *, managed=False):
    state = context.scene.b3d_studio
    layout.prop(nav, "constraint")
    source = None if managed else section(layout, "studio_constraint_example", "Example & Targets", closed=state.frame is not None)
    if source is not None:
        selection = source.column()
        selection.enabled = session is None
        selection.prop(state, "prefab", text="Example")
        selection.operator("b3d.studio_hatch", text="Load Hatch Example", icon="IMPORT")
        if state.frame is not None:
            for role, _ in ROLES:
                selection.prop(state, role)
    if state.frame is None:
        return
    if nav.constraint == "SLIDER":
        layout.prop(nav, "leaf")
        label = nav.leaf
        layout.prop(state, f"travel_{label}", text="Travel")
        advanced = section(layout, "studio_slider_advanced", "Axis & Rest Position")
        if advanced is not None:
            advanced.prop(state, f"axis_{label}", text="Axis")
            advanced.prop(state, f"rest_{label}", text="Rest (m)")
            advanced.label(text="Source: Door.OpenFraction")
    elif nav.constraint == "FOLLOW":
        structure = layout.column()
        structure.enabled = session is None
        if state.button is None:
            structure.operator("b3d.studio_button", text="Add Button Target", icon="ADD")
        else:
            structure.prop(state, "follow", text="Enable Follow")
            if state.follow:
                structure.prop(state, "button", text="Target")
                layout.prop(state, "button_offset", text="Offset (m)")
    else:
        layout.prop(state, "clip")
        if state.clip:
            layout.prop(state, "clip_center", text="Center (m)")
            layout.prop(state, "clip_half", text="Half Extents")
    preview = section(layout, "studio_constraint_preview", "Preview", closed=False)
    if preview is not None:
        preview.prop(state, "fraction", text="Open", slider=True)
        if not managed:
            preview.prop(state, "cycle", text="Cycle")
        row = preview.row(align=True)
        row.operator("b3d.studio_play", text="Pause" if session and session.playing else "Preview",
                     icon="PAUSE" if session and session.playing else "PLAY")
        if not managed:
            row.operator("b3d.studio_step", text="Step", icon="FRAME_NEXT")
        row.operator("b3d.studio_stop", text="Stop", icon="CANCEL")
        if status:
            preview.label(text=status)
    ready = True
    try:
        targets(state, context.scene)
        profile(state)
    except RuntimeError as error:
        layout.label(text=str(error), icon="INFO")
        ready = False
    package(layout, context.scene.b3d, "b3d.studio_export", ready=ready)


CLASSES = (B3DStudioState, B3D_OT_studio_hatch, B3D_OT_studio_button, B3D_OT_studio_play, B3D_OT_studio_step,
           B3D_OT_studio_stop, B3D_OT_studio_export)


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Scene.b3d_studio = PointerProperty(type=B3DStudioState)
    for name in ("load_pre", "save_pre", "undo_pre", "redo_pre"):
        getattr(bpy.app.handlers, name).append(stop_before_change)


def unregister():
    stop()
    for name in ("load_pre", "save_pre", "undo_pre", "redo_pre"):
        getattr(bpy.app.handlers, name).remove(stop_before_change)
    del bpy.types.Scene.b3d_studio
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
