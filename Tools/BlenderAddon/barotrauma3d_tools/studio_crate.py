"""Stock crate grip authoring in the Barotrauma sidebar."""

import math
import xml.etree.ElementTree as ET

import bpy
from bpy.props import BoolProperty, EnumProperty, PointerProperty
from bpy.types import Object, Operator, PropertyGroup
from mathutils import Matrix, Vector

from . import add_facing_guide, game_dir, gamedata, import_glb, mod_dir, prefs, select_only
from .studio import export_package, glb_coordinates, xyz

HANDS = (("left", "LeftHandIK", -1), ("right", "RightHandIK", 1))
GLTF_TO_BLENDER = Matrix(((1, 0, 0), (0, 0, -1), (0, 1, 0)))


class CrateGripState(PropertyGroup):
    prefab: EnumProperty(name="Stock crate", items=[
        ("metalcrate", "Metal Crate", "Use the installed Metal Crate visual"),
        ("securemetalcrate", "Secure Metal Crate", "Use the installed Secure Metal Crate visual"),
    ])
    root: PointerProperty(type=Object)
    left: PointerProperty(type=Object)
    right: PointerProperty(type=Object)
    use_left: BoolProperty(name="Left", default=True)
    use_right: BoolProperty(name="Right", default=True)
    rotation: BoolProperty(name="Use Empty rotations",
                           description="Use each Empty's +X for fingers and −Y for palm side. The elbow pole stays Classic")


def crate_model(prefab):
    path = gamedata.find_item_model(game_dir(), prefab, bpy.path.abspath(prefs().b3d_mod_dir))
    if path is None:
        raise RuntimeError(f"Could not find the installed {prefab}.glb. Check the Barotrauma 3D folder in Preferences.")
    return path


def profile(state, scene):
    root = state.root
    if root is None or root.name not in scene.objects or root.get("b3d_crate_prefab") != state.prefab:
        raise RuntimeError("Import the selected crate to edit its grips.")
    model = ET.Element("ItemPose", schemaVersion="1")
    bindings = []
    for side, name, _ in HANDS:
        if not getattr(state, f"use_{side}"):
            continue
        grip = getattr(state, side)
        if grip is None or grip.name not in scene.objects or grip.type != "EMPTY" or grip.parent != root:
            raise RuntimeError(f"{name} needs an Empty parented directly to the crate.")
        if grip == getattr(state, "right" if side == "left" else "left") and state.use_left and state.use_right:
            raise RuntimeError("Use a different Empty for each palm.")
        local = grip.matrix_parent_inverse @ grip.matrix_basis
        position = glb_coordinates(local.translation)
        if not all(math.isfinite(value) for value in position):
            raise RuntimeError(f"{name} needs a finite position.")
        node = ET.SubElement(model, "VirtualAttachment", id=name, parent="ItemRoot", position=xyz(position))
        if state.rotation:
            _, rotation, scale = local.decompose()
            if min(scale) <= 0 or not all(math.isfinite(value) for value in rotation):
                raise RuntimeError(f"{name} needs a valid rotation and positive scale.")
            gltf = GLTF_TO_BLENDER.transposed() @ rotation.to_matrix() @ GLTF_TO_BLENDER
            quat = gltf.to_quaternion().normalized()
            node.set("rotation", xyz((quat.x, quat.y, quat.z, quat.w)))
        bindings.append({"chain": f"character:arm_{side[0]}", "goal": f"item:{name}"})
    if not bindings:
        raise RuntimeError("Enable at least one authored palm.")
    for binding in bindings:
        ET.SubElement(model, "TwoBoneIKConstraint", binding)
    return model


class B3D_OT_crate_import(Operator):
    bl_idname = "b3d.crate_import"
    bl_label = "Import Crate and Grips"
    bl_description = "Import the installed crate and place both palm targets using Classic's handle offsets"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        state = context.scene.b3d_crate
        prior = set(bpy.data.objects)
        try:
            path = crate_model(state.prefab)
            imported = import_glb(context, path, f"Items/{state.prefab}")
            meshes = [obj for obj in imported if obj.type == "MESH"]
            if len(meshes) != 1:
                raise RuntimeError(f"{path.name} needs one rigid mesh.")
            mesh = meshes[0]
            mesh.parent = None
            mesh.matrix_world = Matrix.Translation(context.scene.cursor.location)
            for obj in imported:
                if obj != mesh:
                    bpy.data.objects.remove(obj, do_unlink=True)
            mesh["b3d_crate_prefab"] = state.prefab
            mesh["b3d_reference"] = "Studio stock crate"
            lows, highs = zip(*[(min(v[axis] for v in mesh.bound_box), max(v[axis] for v in mesh.bound_box))
                                for axis in range(3)])
            grips = []
            for _, name, sign in HANDS:
                grip = bpy.data.objects.new(name, None)
                context.collection.objects.link(grip)
                grip.parent = mesh
                grip.location = (lows[0] + (highs[0] - lows[0]) * (0.975 if sign > 0 else 0.025),
                                 (lows[1] + highs[1]) * 0.5, lows[2] + (highs[2] - lows[2]) * 0.53)
                fingers = Vector((-0.55 * sign, -0.8, 0)).normalized()
                side = fingers.cross(Vector((0, 0, 1))) * sign
                axes = Matrix((fingers, side.cross(fingers), side)).transposed()
                grip.rotation_mode = "QUATERNION"
                grip.rotation_quaternion = (GLTF_TO_BLENDER @ axes @ GLTF_TO_BLENDER.transposed()).to_quaternion()
                grip.empty_display_type = "ARROWS"
                grip.empty_display_size = (highs[0] - lows[0]) * 0.1
                grip.show_in_front = True
                grip.show_name = True
                grips.append(grip)
            state.root, state.left, state.right = mesh, *grips
            add_facing_guide([mesh], (1, 0, 0))
            state.use_left = state.use_right = True
            state.rotation = False
            select_only(context, grips)
            context.view_layer.objects.active = grips[-1]
        except (OSError, RuntimeError, ValueError) as error:
            for obj in list(bpy.data.objects):
                if obj not in prior:
                    bpy.data.objects.remove(obj, do_unlink=True)
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


class B3D_OT_crate_export(Operator):
    bl_idname = "b3d.crate_export"
    bl_label = "Export Crate Grips"
    bl_description = "Write both palm targets as an XML-only companion using the installed crate visual"

    def execute(self, context):
        state, package = context.scene.b3d_crate, context.scene.b3d
        try:
            crate_model(state.prefab)
            path = export_package(mod_dir(package), package.mod_name, state.prefab,
                                  profile(state, context.scene), kind="itemPose")
        except (OSError, RuntimeError, ValueError, ET.ParseError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        self.report({"INFO"}, f"Saved {path}")
        return {"FINISHED"}


def draw_workflow(layout, context, section, package):
    state = context.scene.b3d_crate
    layout.prop(state, "prefab", text="Example")
    if state.root is None or state.root.get("b3d_crate_prefab") != state.prefab:
        layout.operator("b3d.crate_import", text="Load Grip Example", icon="IMPORT")
        return
    reference = section(layout, "studio_grip_reference", "Reference")
    if reference is not None:
        reference.operator("b3d.crate_import", text="Load Another Grip Example", icon="IMPORT")
    for side, name, _ in HANDS:
        body = section(layout, f"studio_grip_{side}", f"{side.title()} Hand", closed=False)
        if body is None:
            continue
        body.prop(state, f"use_{side}", text="Author Palm")
        if getattr(state, f"use_{side}"):
            body.prop(state, side, text="Target")
            grip = getattr(state, side)
            if grip is not None:
                body.prop(grip, "location", text="Position")
    advanced = section(layout, "studio_grip_advanced", "Orientation")
    if advanced is not None:
        advanced.prop(state, "rotation")
        if state.rotation:
            advanced.label(text="Local +X fingers · −Y palm side")
    ready = True
    try:
        profile(state, context.scene)
    except RuntimeError as error:
        layout.label(text=str(error), icon="INFO")
        ready = False
    package(layout, context.scene.b3d, "b3d.crate_export", ready=ready)


CLASSES = (CrateGripState, B3D_OT_crate_import, B3D_OT_crate_export)


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Scene.b3d_crate = PointerProperty(type=CrateGripState)


def unregister():
    del bpy.types.Scene.b3d_crate
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
