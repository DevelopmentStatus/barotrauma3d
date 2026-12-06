"""Barotrauma 3D Tools: browse an installed Barotrauma, import sprites, stock models and creature rigs as
references, and export models and textures straight into a companion mod in LocalMods.

The game folder is only read. Exports write to LocalMods/<mod name>/ and keep its filelist.xml and
Barotrauma3D/Barotrauma3D.xml up to date. See https://developmentstatus.github.io/barotrauma3d-docs/files/#blender
"""

bl_info = {
    "name": "Barotrauma 3D Tools",
    "author": "Barotrauma 3D",
    "version": (1, 0, 0),
    "blender": (4, 2, 0),
    "location": "3D Viewport > Sidebar > Barotrauma",
    "description": "Import Barotrauma sprites, models and rigs; export Barotrauma 3D mods",
    "category": "Import-Export",
}

import os
import re
import xml.etree.ElementTree as ET
from pathlib import Path

import bpy
from bpy.props import BoolProperty, CollectionProperty, EnumProperty, FloatProperty, IntProperty, StringProperty
from bpy.types import AddonPreferences, Operator, Panel, PropertyGroup, UIList

from . import gamedata

ADDON = __package__
DEPENDENCY = '<Dependency identifier="barotrauma3d" names="Barotrauma 3D" ids="3847199015" isoptional="false" />'

# ---- State -----------------------------------------------------------------------------------------------------

_catalog = None
_catalog_key = None
_models = []


def prefs():
    return bpy.context.preferences.addons[ADDON].preferences


def game_dir() -> Path:
    path = bpy.path.abspath(prefs().game_dir).rstrip("\\/")
    if not path:
        raise RuntimeError("Set the Barotrauma folder first (Sidebar > Barotrauma > Setup).")
    return Path(path)


def catalog():
    global _catalog, _catalog_key
    key = (str(game_dir()), prefs().include_local_mods)
    if _catalog is None or _catalog_key != key:
        _catalog = gamedata.Catalog(key[0], key[1])
        _catalog_key = key
    return _catalog


def mod_dir(state) -> Path:
    name = re.sub(r'[<>:"/\\|?*\x00-\x1f]', "", state.mod_name).strip().rstrip(".")
    if not name:
        raise RuntimeError("Enter a mod name for the export.")
    return game_dir() / "LocalMods" / name


def refresh_results(state, _context=None):
    state.results.clear()
    if _catalog is None:
        return
    kinds = set(state.kinds)
    for entry in _catalog.search(state.search, kinds):
        row = state.results.add()
        row.kind, row.identifier, row.label = entry.kind, entry.identifier, entry.name
    state.results_index = 0 if len(state.results) else -1


def refresh_models(state, _context=None):
    state.models.clear()
    terms = state.model_search.lower().split()
    for key, source, path in _models:
        if all(term in key.lower() for term in terms):
            row = state.models.add()
            row.key, row.source, row.path = key, source, str(path)
            if len(state.models) >= 400:
                break
    state.models_index = 0 if len(state.models) else -1


def selected_result(state):
    if 0 <= state.results_index < len(state.results):
        row = state.results[state.results_index]
        return catalog().get(row.kind, row.identifier)
    return None


def on_result_selected(state, context):
    entry = selected_result(state) if _catalog else None
    if entry is not None:
        state.identifier = entry.identifier
        if entry.kind == "creature":
            state.species = entry.name
        if entry.kind == "item":
            state.texture_key = f"Items/{entry.identifier}"


class B3DResult(PropertyGroup):
    kind: StringProperty()
    identifier: StringProperty()
    label: StringProperty()


class B3DModel(PropertyGroup):
    key: StringProperty()
    source: StringProperty()
    path: StringProperty()


class B3DState(PropertyGroup):
    search: StringProperty(name="Search", description="Filter by display name or identifier", update=refresh_results,
                           options={"TEXTEDIT_UPDATE"})
    kinds: EnumProperty(name="Show", options={"ENUM_FLAG"}, default={"item"}, update=refresh_results, items=[
        ("item", "Items", "Items and fixtures"),
        ("structure", "Structures", "Walls, decorations and other structures"),
        ("creature", "Creatures", "Creature species"),
    ])
    results: CollectionProperty(type=B3DResult)
    results_index: IntProperty(default=-1, update=on_result_selected)
    model_search: StringProperty(name="Search", description="Filter by model key", update=refresh_models,
                                 options={"TEXTEDIT_UPDATE"})
    models: CollectionProperty(type=B3DModel)
    models_index: IntProperty(default=-1)

    mod_name: StringProperty(name="Mod name", default="My 3D Models",
                             description="Folder in LocalMods to export into; created with a filelist.xml if missing")
    identifier: StringProperty(name="Item", description="Item identifier the export replaces")
    mount: EnumProperty(name="Mount", default="auto", items=[
        ("auto", "Automatic", "Stock placement rules"),
        ("backwall", "Back wall", "On the visible wall"),
        ("frontwall", "Front wall", "On the invisible wall, facing into the room"),
        ("center", "Room center", "Centered in room depth"),
        ("ceiling", "Ceiling", "Hanging from the ceiling"),
    ])
    zoffset: FloatProperty(name="Z offset", unit="LENGTH", description="Metres; + moves a back-wall prop into the room")
    overlay: BoolProperty(name="Sprite behind décor", description="Keep the sprite where foreground décor covers it")
    texture_key: StringProperty(name="Model key", description="Model key for texture exports, such as Items/crowbar. "
                                "Imported stock models fill this in")
    species: StringProperty(name="Species", description="Creature species for creature exports, such as Crawler")


class B3DPreferences(AddonPreferences):
    bl_idname = ADDON
    game_dir: StringProperty(name="Barotrauma folder", subtype="DIR_PATH",
                             description="The folder with Barotrauma.exe and the Content folder")
    b3d_mod_dir: StringProperty(name="Barotrauma 3D mod (optional)", subtype="DIR_PATH",
                                description="Only when the mod is not in LocalMods/Barotrauma 3D or the Workshop folder")
    include_local_mods: BoolProperty(name="Include LocalMods content", default=True,
                                     description="List items and creatures from mods in LocalMods too")

    def draw(self, context):
        self.layout.prop(self, "game_dir")
        self.layout.prop(self, "b3d_mod_dir")
        self.layout.prop(self, "include_local_mods")


# ---- Helpers ---------------------------------------------------------------------------------------------------

def load_image(path: Path):
    image = bpy.data.images.load(str(path), check_existing=True)
    image.alpha_mode = "STRAIGHT"
    return image


def sprite_material(image, name):
    material = bpy.data.materials.get(name)
    if material is not None:
        return material
    material = bpy.data.materials.new(name)
    material.use_nodes = True
    nodes, links = material.node_tree.nodes, material.node_tree.links
    bsdf = nodes.get("Principled BSDF")
    tex = nodes.new("ShaderNodeTexImage")
    tex.image, tex.interpolation, tex.location = image, "Closest", (-400, 200)
    links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    links.new(tex.outputs["Alpha"], bsdf.inputs["Alpha"])
    if "Emission Color" in bsdf.inputs:  # readable without lights
        links.new(tex.outputs["Color"], bsdf.inputs["Emission Color"])
        bsdf.inputs["Emission Strength"].default_value = 0.6
    for attribute, value in (("surface_render_method", "DITHERED"), ("blend_method", "CLIP")):
        if hasattr(material, attribute):
            try:
                setattr(material, attribute, value)
            except TypeError:
                pass
    return material


def sprite_plane(name, sprite: gamedata.Sprite, metres_per_px, collection, location=(0.0, 0.0, 0.0)):
    """A plane in Blender XZ (front faces -Y) showing the sprite, with its origin at the sprite's pivot."""
    if sprite.texture is None or not sprite.texture.is_file():
        raise RuntimeError(f"The sprite texture {sprite.texture} was not found.")
    image = load_image(sprite.texture)
    width_px, height_px = image.size
    x, y, w, h = sprite.rect
    if w <= 0 or h <= 0:
        x, y, w, h = 0, 0, width_px, height_px
    ox, oy = sprite.origin
    left, right = -ox * w * metres_per_px, (1 - ox) * w * metres_per_px
    bottom, top = -(1 - oy) * h * metres_per_px, oy * h * metres_per_px
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata([(left, 0, bottom), (right, 0, bottom), (right, 0, top), (left, 0, top)], [], [(0, 1, 2, 3)])
    uv = mesh.uv_layers.new(name="UVMap")
    u0, u1 = x / width_px, (x + w) / width_px
    v0, v1 = 1 - (y + h) / height_px, 1 - y / height_px
    for loop, coords in zip(uv.data, ((u0, v0), (u1, v0), (u1, v1), (u0, v1))):
        loop.uv = coords
    mesh.materials.append(sprite_material(image, f"B3D sprite {image.name}"))
    ob = bpy.data.objects.new(name, mesh)
    ob.location = location
    collection.objects.link(ob)
    return ob


def reference_collection(context, name):
    collection = bpy.data.collections.get(name)
    if collection is None:
        collection = bpy.data.collections.new(name)
        context.scene.collection.children.link(collection)
    return collection


def texture_of(material):
    if material is None or not material.use_nodes:
        return None
    nodes = material.node_tree.nodes
    for node in nodes:
        if node.type == "BSDF_PRINCIPLED" and node.inputs["Base Color"].is_linked:
            source = node.inputs["Base Color"].links[0].from_node
            if source.type == "TEX_IMAGE" and source.image is not None:
                return source.image
    return next((node.image for node in nodes if node.type == "TEX_IMAGE" and node.image is not None), None)


def base_material_name(material) -> str:
    return material.get("b3d_material") or re.sub(r"\.\d{3}$", "", material.name)


def check_mesh(ob):
    if ob.type != "MESH":
        raise RuntimeError(f"{ob.name} is a {ob.type.lower()}, not a mesh.")
    materials = [slot.material for slot in ob.material_slots if slot.material is not None]
    if not materials:
        raise RuntimeError(f"{ob.name} has no material. Give it one with an Image Texture.")
    for material in materials:
        if texture_of(material) is None:
            raise RuntimeError(f"Material {material.name} on {ob.name} has no Image Texture; the renderer needs one.")
    return materials


def select_only(context, objects):
    context.view_layer.update()  # drops objects removed during this operator
    for ob in list(context.selected_objects):
        if ob is not None:
            ob.select_set(False)
    for ob in objects:
        ob.select_set(True)
    context.view_layer.objects.active = objects[0] if objects else None


def export_glb(path: Path, extras: bool, skins: bool = False):
    path.parent.mkdir(parents=True, exist_ok=True)
    bpy.ops.export_scene.gltf(filepath=str(path), export_format="GLB", use_selection=True, export_extras=extras,
                              export_apply=not skins, export_yup=True, export_image_format="AUTO",
                              export_animations=False, export_skins=skins)


def plain_name(text: str, what: str) -> str:
    value = text.strip()
    if not value or re.search(r'[\s<>&"\'\\/:*?|]', value):
        raise RuntimeError(f"Enter the {what} without spaces or path separators.")
    return value


# ---- Mod files -------------------------------------------------------------------------------------------------

def _write_xml(root, path: Path):
    ET.indent(root, space="  ")
    path.parent.mkdir(parents=True, exist_ok=True)
    text = ET.tostring(root, encoding="unicode")
    path.write_text('<?xml version="1.0" encoding="utf-8"?>\n' + text + "\n", encoding="utf-8")


def register_files(folder: Path, name: str, relative_paths):
    """Creates or updates filelist.xml: the Barotrauma 3D dependency and one Other entry per file."""
    filelist = folder / "filelist.xml"
    if filelist.is_file():
        root = ET.parse(filelist).getroot()
    else:
        game_version = catalog().game_version or "1.15.33.2"
        root = ET.fromstring(f'<contentpackage name="{name}" corepackage="false" gameversion="{game_version}" '
                             f'modversion="1.0.0">{DEPENDENCY}</contentpackage>')
        root.set("name", name)
    if not any(child.tag == "Dependency" and child.get("identifier", "").lower() == "barotrauma3d" for child in root):
        root.insert(0, ET.fromstring(DEPENDENCY))
    listed = {child.get("file", "").replace("\\", "/").lower() for child in root}
    for relative in relative_paths:
        value = "%ModDir%/" + relative
        if value.lower() not in listed:
            ET.SubElement(root, "Other", file=value)
            listed.add(value.lower())
    _write_xml(root, filelist)


def update_manifest(folder: Path, tag: str, match: dict, values: dict, version: int):
    """Adds or replaces one element of Barotrauma3D/Barotrauma3D.xml and raises its version when needed."""
    path = folder / "Barotrauma3D" / "Barotrauma3D.xml"
    root = ET.parse(path).getroot() if path.is_file() else ET.Element("Barotrauma3D", version="1")
    for child in list(root):
        if child.tag.lower() == tag.lower() and all(child.get(k, "").lower() == v.lower() for k, v in match.items()):
            root.remove(child)
    ET.SubElement(root, tag, {k: str(v) for k, v in {**match, **values}.items() if v is not None})
    root.set("version", str(max(version, int(root.get("version", "1") or 1))))
    _write_xml(root, path)
    return "Barotrauma3D/Barotrauma3D.xml"


# ---- Operators: browsing and importing -------------------------------------------------------------------------

class B3D_OT_load(Operator):
    bl_idname = "b3d.load_catalog"
    bl_label = "Load game data"
    bl_description = "Read items, structures, creatures and Barotrauma 3D models from the Barotrauma folder"

    def execute(self, context):
        global _catalog, _models
        try:
            _catalog = None
            data = catalog()
            _models = gamedata.stock_models(game_dir(), bpy.path.abspath(prefs().b3d_mod_dir))
        except Exception as error:  # noqa: BLE001 - shown to the user
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        state = context.scene.b3d
        refresh_results(state)
        refresh_models(state)
        self.report({"INFO"}, f"Barotrauma {data.game_version}: {len(data.entries)} entries, {len(_models)} 3D models.")
        return {"FINISHED"}


class B3D_OT_import_sprite(Operator):
    bl_idname = "b3d.import_sprite"
    bl_label = "Sprite reference"
    bl_description = ("Add the selected entry's sprite as a plane at its in-game size (metres), origin at the "
                      "sprite pivot, front facing -Y. Model around it")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        try:
            entry = selected_result(context.scene.b3d)
            if entry is None or entry.sprite is None:
                raise RuntimeError("Pick an item or structure that has a sprite.")
            ob = sprite_plane(f"{entry.identifier}_sprite", entry.sprite, gamedata.METRES_PER_PIXEL * entry.scale,
                              reference_collection(context, "Barotrauma references"), context.scene.cursor.location.copy())
            ob["b3d_reference"] = entry.identifier
            ob["b3d_scale"] = entry.scale
            ob.hide_render = True
            select_only(context, [ob])
        except Exception as error:  # noqa: BLE001
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        w, h = entry.sprite.rect[2:]
        self.report({"INFO"}, f"{entry.name}: {w}x{h} px at scale {entry.scale:g} = "
                              f"{w * entry.scale * gamedata.METRES_PER_PIXEL:.3f} x {h * entry.scale * gamedata.METRES_PER_PIXEL:.3f} m.")
        return {"FINISHED"}


def import_glb(context, path: Path, key: str):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=str(path))
    added = [ob for ob in bpy.data.objects if ob not in before]
    for ob in added:
        ob["b3d_model_key"] = key
        for slot in getattr(ob, "material_slots", []):
            if slot.material is not None and "b3d_material" not in slot.material:
                slot.material["b3d_material"] = re.sub(r"\.\d{3}$", "", slot.material.name)
    context.scene.b3d.texture_key = key
    return added


class B3D_OT_import_item_model(Operator):
    bl_idname = "b3d.import_item_model"
    bl_label = "3D model"
    bl_description = "Import the selected item's current Barotrauma 3D model (Items/<identifier>/<identifier>.glb)"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        entry = selected_result(context.scene.b3d)
        if entry is None or entry.kind != "item":
            self.report({"ERROR"}, "Pick an item.")
            return {"CANCELLED"}
        path = gamedata.find_item_model(game_dir(), entry.identifier, bpy.path.abspath(prefs().b3d_mod_dir))
        if path is None:
            self.report({"WARNING"}, f"{entry.identifier} has no Items model; props are listed under 3D models by file. "
                                     "Search there, or start from the sprite reference.")
            context.scene.b3d.model_search = entry.identifier
            return {"CANCELLED"}
        added = import_glb(context, path, gamedata.model_key(f"Items/{entry.identifier}/{entry.identifier}.glb"))
        self.report({"INFO"}, f"Imported {len(added)} objects from {path.name}.")
        return {"FINISHED"}


class B3D_OT_import_model(Operator):
    bl_idname = "b3d.import_model"
    bl_label = "Import model"
    bl_description = "Import the selected Barotrauma 3D model. Its objects remember their model key for texture exports"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        state = context.scene.b3d
        if not 0 <= state.models_index < len(state.models):
            self.report({"ERROR"}, "Pick a model.")
            return {"CANCELLED"}
        row = state.models[state.models_index]
        added = import_glb(context, Path(row.path), row.key)
        self.report({"INFO"}, f"Imported {len(added)} objects from {row.key} ({row.source}).")
        return {"FINISHED"}


class B3D_OT_creature_rig(Operator):
    bl_idname = "b3d.creature_rig"
    bl_label = "Creature rig"
    bl_description = ("Build an armature with the L<id>_<Name> bones Barotrauma 3D expects, from the creature's "
                      "default ragdoll, with each limb's sprite parented to its bone")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        try:
            entry = selected_result(context.scene.b3d)
            if entry is None or entry.kind != "creature" or entry.ragdoll is None:
                raise RuntimeError("Pick a creature that has a ragdoll file.")
            limbs, _, px = gamedata.ragdoll_limbs(game_dir(), entry.ragdoll)
            if not limbs:
                raise RuntimeError(f"No visible limbs with sprites in {entry.ragdoll.name}.")
            collection = reference_collection(context, f"{entry.name} rig")
            arm_data = bpy.data.armatures.new(f"{entry.name}_Armature")
            rig = bpy.data.objects.new(f"{entry.name}_Armature", arm_data)
            collection.objects.link(rig)
            select_only(context, [rig])
            bpy.ops.object.mode_set(mode="EDIT")
            for limb in limbs:
                bone = arm_data.edit_bones.new(limb.name)
                bone.head = (limb.head[0], 0, limb.head[1])
                tail = (limb.centre[0], 0, limb.centre[1])
                if (tail[0] - bone.head[0]) ** 2 + (tail[2] - bone.head[2]) ** 2 < 1e-6:
                    tail = (bone.head[0], 0, bone.head[2] + 0.1)
                bone.tail = tail
            for limb in limbs:
                if limb.parent:
                    arm_data.edit_bones[limb.name].parent = arm_data.edit_bones[limb.parent]
            bpy.ops.object.mode_set(mode="OBJECT")
            for limb in limbs:
                plane = sprite_plane(f"{limb.name}_sprite", limb.sprite, px, collection, (limb.centre[0], 0, limb.centre[1]))
                plane["b3d_limb"] = limb.name
                plane.parent = rig
                plane.parent_type = "BONE"
                plane.parent_bone = limb.name
                plane.matrix_world.translation = (limb.centre[0], 0, limb.centre[1])
                plane.hide_render = True
            context.scene.b3d.species = entry.name
            select_only(context, [rig])
        except Exception as error:  # noqa: BLE001
            if context.object is not None and context.object.mode != "OBJECT":
                bpy.ops.object.mode_set(mode="OBJECT")
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        self.report({"INFO"}, f"{entry.name}: {len(limbs)} limbs from {entry.ragdoll.name}.")
        return {"FINISHED"}


# ---- Operators: exporting --------------------------------------------------------------------------------------

class ExportBase:
    bl_options = {"REGISTER"}

    def run(self, context):
        raise NotImplementedError

    def execute(self, context):
        if context.object is not None and context.object.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        selected = [ob.name for ob in context.selected_objects]
        active = context.view_layer.objects.active.name if context.view_layer.objects.active else None
        try:
            message = self.run(context)
        except Exception as error:  # noqa: BLE001
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        finally:
            restore = [bpy.data.objects[name] for name in selected if name in bpy.data.objects]
            select_only(context, restore)
            if active in bpy.data.objects:
                context.view_layer.objects.active = bpy.data.objects[active]
        self.report({"INFO"}, message)
        return {"FINISHED"}


class B3D_OT_export_item(ExportBase, Operator):
    bl_idname = "b3d.export_item"
    bl_label = "Item model"
    bl_description = ("Join the selected meshes into one item model and save it as "
                      "Barotrauma3D/Models/Items/<item>/<item>.glb in the mod")

    def run(self, context):
        state = context.scene.b3d
        identifier = plain_name(state.identifier, "item identifier")
        selected = [ob for ob in context.selected_objects if ob.type == "MESH" and "b3d_reference" not in ob]
        if not selected:
            raise RuntimeError("Select the meshes to export (sprite references are skipped).")
        materials = set()
        for ob in selected:
            materials.update(check_mesh(ob))
        if len(materials) != 1:
            raise RuntimeError(f"An item model needs exactly one material; the selection uses {len(materials)}. "
                               "Bake them into one texture first.")
        folder = mod_dir(state)
        relative = f"Barotrauma3D/Models/Items/{identifier}/{identifier}.glb"
        copies = []
        for ob in selected:
            copy = ob.copy()
            copy.data = ob.data.copy()
            context.collection.objects.link(copy)
            copies.append(copy)
        select_only(context, copies)
        if len(copies) > 1:
            bpy.ops.object.join()
        joined = context.view_layer.objects.active
        try:
            select_only(context, [joined])
            bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
            export_glb(folder / relative, extras=False)
        finally:
            mesh = joined.data
            bpy.data.objects.remove(joined, do_unlink=True)
            if mesh.users == 0:
                bpy.data.meshes.remove(mesh)
        manifest = update_manifest(folder, "Item", {"identifier": identifier}, {"sprite": "false"}, 1)
        register_files(folder, state.mod_name, [manifest, relative])
        return f"Saved {relative} in {folder.name}."


class B3D_OT_export_props(ExportBase, Operator):
    bl_idname = "b3d.export_props"
    bl_label = "Prop model"
    bl_description = ("Save the selected meshes as Barotrauma3D/Models/Props/<item>.glb and map them in "
                      "Barotrauma3D.xml. Each object maps to the item in its b3d_item custom property; "
                      "with one object, to the Item field")

    def run(self, context):
        state = context.scene.b3d
        selected = [ob for ob in context.selected_objects if ob.type == "MESH" and "b3d_reference" not in ob]
        if not selected:
            raise RuntimeError("Select the prop meshes to export.")
        names = set()
        for ob in selected:
            check_mesh(ob)
            if ob.name in names:
                raise RuntimeError(f"Two pieces are named {ob.name}.")
            names.add(ob.name)
        mapping = {}
        for ob in selected:
            target = ob.get("b3d_item") or (state.identifier if len(selected) == 1 else "")
            if target:
                mapping[ob.name] = plain_name(str(target), f"item for {ob.name}")
        if not mapping:
            raise RuntimeError("Set the Item field, or give each object a b3d_item custom property.")
        first = state.identifier.strip() or next(iter(mapping.values()))
        folder = mod_dir(state)
        relative = f"Barotrauma3D/Models/Props/{plain_name(first, 'item identifier')}.glb"
        select_only(context, selected)
        export_glb(folder / relative, extras=True)
        advanced = state.mount != "auto" or abs(state.zoffset) > 1e-6 or state.overlay
        manifest = None
        for piece, item in mapping.items():
            placement = {"mount": state.mount, "zoffset": f"{state.zoffset:g}",
                         "spritebehindoverlay": "true" if state.overlay else "false"} if advanced else {}
            manifest = update_manifest(folder, "Prop", {"item": item}, {"piece": piece, **placement}, 2 if advanced else 1)
        register_files(folder, state.mod_name, [manifest, relative])
        return f"Saved {relative} with {len(selected)} pieces; mapped {len(mapping)} items."


class B3D_OT_export_texture(ExportBase, Operator):
    bl_idname = "b3d.export_texture"
    bl_label = "Texture"
    bl_description = ("Save the active object's active material image as Barotrauma3D/Textures/<model key>/<material>.png. "
                      "Needs Barotrauma 3D 0.1.5 or later")

    def run(self, context):
        state = context.scene.b3d
        ob = context.object
        if ob is None or ob.active_material is None:
            raise RuntimeError("Select an object of an imported model and pick the material to export.")
        image = texture_of(ob.active_material)
        if image is None:
            raise RuntimeError(f"Material {ob.active_material.name} has no image texture.")
        key = gamedata.model_key(state.texture_key or ob.get("b3d_model_key", ""))
        if not key:
            raise RuntimeError("Enter the model key (import the stock model to fill it in, or run b3d textures in game).")
        material = gamedata.material_file_name(base_material_name(ob.active_material))
        folder = mod_dir(state)
        relative = f"Barotrauma3D/Textures/{key}/{material}.png"
        target = folder / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        copy = image.copy()
        try:
            copy.filepath_raw = str(target)
            copy.file_format = "PNG"
            copy.save()
        finally:
            bpy.data.images.remove(copy)
        register_files(folder, state.mod_name, [relative])
        return f"Saved {relative} ({image.size[0]}x{image.size[1]})."


class B3D_OT_export_creature(ExportBase, Operator):
    bl_idname = "b3d.export_creature"
    bl_label = "Creature model"
    bl_description = ("Save the selected armature and its skinned meshes as "
                      "Barotrauma3D/Models/Characters/Creatures/<Species>/<Species>.glb")

    def run(self, context):
        state = context.scene.b3d
        species = plain_name(state.species, "species name")
        rig = next((ob for ob in context.selected_objects if ob.type == "ARMATURE"), None)
        if rig is None:
            raise RuntimeError("Select the armature and its meshes.")
        bad = [bone.name for bone in rig.data.bones if not re.match(r"L\d+_", bone.name)]
        if len(bad) == len(rig.data.bones):
            raise RuntimeError("No bone is named L<id>_<Name>; build the rig with Creature rig or rename the bones.")
        meshes = [ob for ob in context.selected_objects if ob.type == "MESH" and "b3d_limb" not in ob]
        if not meshes:
            raise RuntimeError("Select the creature's meshes with the armature (limb sprite planes are skipped).")
        for ob in meshes:
            check_mesh(ob)
        folder = mod_dir(state)
        relative = f"Barotrauma3D/Models/Characters/Creatures/{species}/{species}.glb"
        select_only(context, [rig, *meshes])
        export_glb(folder / relative, extras=True, skins=True)
        register_files(folder, state.mod_name, [relative])
        return f"Saved {relative}."


class B3D_OT_open_mod(Operator):
    bl_idname = "b3d.open_mod"
    bl_label = "Open mod folder"
    bl_description = "Open the export mod folder in the file browser"

    def execute(self, context):
        try:
            folder = mod_dir(context.scene.b3d)
        except Exception as error:  # noqa: BLE001
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        if not folder.is_dir():
            self.report({"WARNING"}, f"{folder} does not exist yet; export something first.")
            return {"CANCELLED"}
        bpy.ops.wm.path_open(filepath=str(folder))
        return {"FINISHED"}


# ---- UI --------------------------------------------------------------------------------------------------------

KIND_ICON = {"item": "OBJECT_DATA", "structure": "MOD_BUILD", "creature": "ARMATURE_DATA"}


class B3D_UL_results(UIList):
    def draw_item(self, context, layout, data, item, icon, active_data, active_property, index):
        row = layout.row(align=True)
        row.label(text=item.label, icon=KIND_ICON.get(item.kind, "DOT"))
        row.label(text=item.identifier)


class B3D_UL_models(UIList):
    def draw_item(self, context, layout, data, item, icon, active_data, active_property, index):
        layout.label(text=item.key, icon="MESH_DATA")


class B3DPanel:
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Barotrauma"


class B3D_PT_setup(B3DPanel, Panel):
    bl_label = "Barotrauma 3D"

    def draw(self, context):
        layout = self.layout
        p = prefs()
        layout.prop(p, "game_dir", text="Game")
        layout.prop(p, "include_local_mods")
        row = layout.row()
        row.scale_y = 1.3
        row.operator(B3D_OT_load.bl_idname, icon="FILE_REFRESH")
        if _catalog is not None:
            layout.label(text=f"Barotrauma {_catalog.game_version} · {len(_catalog.entries)} entries · {len(_models)} models")


class B3D_PT_browse(B3DPanel, Panel):
    bl_label = "Game content"
    bl_parent_id = "B3D_PT_setup"

    def draw(self, context):
        layout = self.layout
        state = context.scene.b3d
        if _catalog is None:
            layout.label(text="Load the game data first.", icon="INFO")
            return
        layout.row().prop(state, "kinds", expand=True)
        layout.prop(state, "search", text="", icon="VIEWZOOM")
        layout.template_list("B3D_UL_results", "", state, "results", state, "results_index", rows=8)
        entry = selected_result(state)
        if entry is None:
            return
        box = layout.box()
        box.label(text=f"{entry.name} ({entry.identifier})")
        if entry.sprite is not None and entry.sprite.rect[2]:
            w, h = entry.sprite.rect[2:]
            box.label(text=f"Sprite {w}x{h} px · scale {entry.scale:g} · "
                           f"{w * entry.scale * gamedata.METRES_PER_PIXEL:.3f} x {h * entry.scale * gamedata.METRES_PER_PIXEL:.3f} m")
        box.label(text=f"From {entry.package}")
        row = box.row(align=True)
        if entry.kind in {"item", "structure"}:
            row.operator(B3D_OT_import_sprite.bl_idname, icon="IMAGE_PLANE")
        if entry.kind == "item":
            row.operator(B3D_OT_import_item_model.bl_idname, icon="IMPORT")
        if entry.kind == "creature":
            row.operator(B3D_OT_creature_rig.bl_idname, icon="ARMATURE_DATA")


class B3D_PT_models(B3DPanel, Panel):
    bl_label = "Barotrauma 3D models"
    bl_parent_id = "B3D_PT_setup"
    bl_options = {"DEFAULT_CLOSED"}

    def draw(self, context):
        layout = self.layout
        state = context.scene.b3d
        if not _models:
            layout.label(text="No models found. Load the game data, or set the mod folder in Preferences.", icon="INFO")
            return
        layout.prop(state, "model_search", text="", icon="VIEWZOOM")
        layout.template_list("B3D_UL_models", "", state, "models", state, "models_index", rows=6)
        if 0 <= state.models_index < len(state.models):
            layout.label(text=f"From {state.models[state.models_index].source}")
        layout.operator(B3D_OT_import_model.bl_idname, icon="IMPORT")


class B3D_PT_export(B3DPanel, Panel):
    bl_label = "Export to mod"
    bl_parent_id = "B3D_PT_setup"

    def draw(self, context):
        layout = self.layout
        state = context.scene.b3d
        layout.prop(state, "mod_name")
        try:
            layout.label(text=f"LocalMods/{mod_dir(state).name}", icon="FILE_FOLDER")
        except Exception:  # noqa: BLE001
            pass
        col = layout.column(heading="Item or prop")
        col.prop(state, "identifier")
        row = col.row(align=True)
        row.operator(B3D_OT_export_item.bl_idname, icon="EXPORT")
        row.operator(B3D_OT_export_props.bl_idname, icon="EXPORT")
        sub = layout.box().column()
        sub.label(text="Prop placement")
        sub.prop(state, "mount")
        sub.prop(state, "zoffset")
        sub.prop(state, "overlay")
        col = layout.column(heading="Texture")
        col.prop(state, "texture_key")
        if context.object is not None and context.object.active_material is not None:
            col.label(text=f"Material: {base_material_name(context.object.active_material)}")
        col.operator(B3D_OT_export_texture.bl_idname, icon="TEXTURE")
        col = layout.column(heading="Creature")
        col.prop(state, "species")
        col.operator(B3D_OT_export_creature.bl_idname, icon="ARMATURE_DATA")
        layout.operator(B3D_OT_open_mod.bl_idname, icon="FILEBROWSER")


CLASSES = (
    B3DResult, B3DModel, B3DState, B3DPreferences,
    B3D_OT_load, B3D_OT_import_sprite, B3D_OT_import_item_model, B3D_OT_import_model, B3D_OT_creature_rig,
    B3D_OT_export_item, B3D_OT_export_props, B3D_OT_export_texture, B3D_OT_export_creature, B3D_OT_open_mod,
    B3D_UL_results, B3D_UL_models,
    B3D_PT_setup, B3D_PT_browse, B3D_PT_models, B3D_PT_export,
)


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Scene.b3d = bpy.props.PointerProperty(type=B3DState)


def unregister():
    del bpy.types.Scene.b3d
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
