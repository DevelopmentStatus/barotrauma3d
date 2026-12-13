"""Barotrauma 3D Tools: browse an installed Barotrauma, import sprites, stock models and creature rigs as
references, and export models and textures straight into a companion mod in LocalMods.

The game folder is only read. Exports write to LocalMods/<mod name>/ and keep its filelist.xml and
Barotrauma3D/Barotrauma3D.xml up to date. See https://developmentstatus.github.io/barotrauma3d-docs/files/#blender
"""

bl_info = {
    "name": "Barotrauma 3D Tools",
    "author": "Barotrauma 3D",
    "version": (1, 5, 0),
    "blender": (4, 2, 0),
    "location": "3D Viewport > Sidebar > Barotrauma",
    "description": "Import Barotrauma assets and build 3D companion mods in Blender",
    "category": "Import-Export",
}

import json
import os
import re
import xml.etree.ElementTree as ET
from pathlib import Path

import bpy
from bpy.props import BoolProperty, CollectionProperty, EnumProperty, FloatProperty, IntProperty, StringProperty
from bpy.types import AddonPreferences, Operator, Panel, PropertyGroup, UIList

from mathutils import Vector

from . import gamedata

ADDON = __package__
DEVELOPMENT_BUILD = Path(__file__).with_name("_development.py").is_file()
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
    asset_kind: EnumProperty(name="Type", items=[
        ("item", "Items", "Items and fixtures"),
        ("structure", "Structures", "Walls and decorations"),
        ("creature", "Creatures", "Creature species"),
    ], update=lambda self, context: setattr(self, "kinds", {self.asset_kind}))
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
    studio_projects: StringProperty(name="Studio Projects", subtype="DIR_PATH",
                                     description="Saved item projects. Defaults to Barotrauma 3D Studio in Documents")
    if DEVELOPMENT_BUILD:
        studio_host: StringProperty(name="Preview host", subtype="FILE_PATH",
                                    description="Override the development preview host executable or DLL")
    include_local_mods: BoolProperty(name="Include LocalMods content", default=True,
                                     description="List items and creatures from mods in LocalMods too")
    facing_guides: BoolProperty(name="Show Facing Guides", default=True,
                                description="Show viewport-only arrows on imported sprite and model references",
                                update=lambda self, context: update_facing_guides(self.facing_guides))

    def draw(self, context):
        self.layout.prop(self, "game_dir")
        self.layout.prop(self, "b3d_mod_dir")
        self.layout.prop(self, "studio_projects")
        if DEVELOPMENT_BUILD:
            self.layout.prop(self, "studio_host")
        self.layout.prop(self, "include_local_mods")
        self.layout.prop(self, "facing_guides")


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
    layer = context.view_layer
    layer.update()  # drops objects removed during this operator
    # An Open Item dialog can outlive the area that supplied selected_objects.
    for ob in layer.objects:
        if ob.select_get(view_layer=layer):
            ob.select_set(False, view_layer=layer)
    for ob in objects:
        ob.select_set(True, view_layer=layer)
    layer.objects.active = objects[0] if objects else None


def update_facing_guides(visible):
    for obj in bpy.data.objects:
        if obj.get("b3d_facing_guide"):
            obj.hide_viewport = not visible


def add_facing_guide(objects, axis):
    """Place one non-exported arrow at the asset's imported pivot."""
    objects = [obj for obj in objects if obj.type in {"MESH", "ARMATURE", "EMPTY"} and obj.users_collection]
    if not objects:
        return
    roots = [obj for obj in objects if obj.parent not in objects]
    root = min(roots, key=lambda obj: (obj.type != "ARMATURE", obj.type != "EMPTY", obj.name))
    arrow = next((child for child in root.children if child.get("b3d_facing_guide")), None)
    if arrow is None:
        arrow = bpy.data.objects.new("Facing Guide", None)
        root.users_collection[0].objects.link(arrow)
        arrow.parent = root
    arrow.empty_display_type = "SINGLE_ARROW"
    arrow.empty_display_size = max(0.25, min(2.0, max(root.dimensions) * 0.6))
    arrow.rotation_mode = "QUATERNION"
    arrow.rotation_quaternion = Vector((0, 0, 1)).rotation_difference(Vector(axis))
    arrow.show_in_front = True
    arrow.hide_select = True
    arrow.hide_render = True
    arrow.hide_viewport = not prefs().facing_guides
    arrow["b3d_facing_guide"] = True


class B3D_OT_facing_guide(Operator):
    bl_idname = "b3d.facing_guide"
    bl_label = "Set Facing Guide"
    bl_description = "Add or redirect the viewport arrow on the active asset"
    bl_options = {"REGISTER", "UNDO"}

    axis: EnumProperty(name="Guide Direction", items=[
        ("AUTO", "Asset Default", "Use the Barotrauma model or sprite convention"),
        *((name, name, f"Point along local {name}") for name in ("+X", "-X", "+Y", "-Y", "+Z", "-Z")),
    ])

    @classmethod
    def poll(cls, context):
        return context.object is not None and context.object.type in {"MESH", "ARMATURE", "EMPTY"} and context.object.mode == "OBJECT"

    def invoke(self, context, event):
        return context.window_manager.invoke_props_dialog(self)

    def execute(self, context):
        obj = context.object
        if self.axis == "AUTO":
            key = obj.get("b3d_model_key", "").lower()
            direction = (1, 0, 0) if key.startswith(("items/", "characters/")) else (0, -1, 0)
        else:
            direction = tuple((1 if self.axis[0] == "+" else -1) if axis == self.axis[1] else 0 for axis in "XYZ")
        add_facing_guide([obj], direction)
        return {"FINISHED"}


ALPHA_LABELS = {"OPAQUE": "Opaque", "MASK": "Cut-out", "BLEND": "Blend"}
_alpha_cache = {}


def _principled(material):
    if material is None or not material.use_nodes:
        return None
    return next((node for node in material.node_tree.nodes if node.type == "BSDF_PRINCIPLED"), None)


def _used_texels(objects, material, width, height):
    """A width x height mask of the texels the objects' UVs map with this material (polygon UV bounding boxes)."""
    import numpy as np

    used = np.zeros((height, width), dtype=bool)
    for ob in objects:
        mesh = ob.data
        if ob.type != "MESH" or mesh.uv_layers.active is None:
            continue
        slots = {i for i, slot in enumerate(ob.material_slots) if slot.material == material}
        if not slots:
            continue
        uvs = mesh.uv_layers.active.data
        for polygon in mesh.polygons:
            if polygon.material_index not in slots:
                continue
            us = [uvs[i].uv[0] for i in polygon.loop_indices]
            vs = [uvs[i].uv[1] for i in polygon.loop_indices]
            # Wrapped UVs repeat the texture; clamp to the image rather than tiling for this estimate.
            x0 = int(max(0, min(width - 1, np.floor(min(us) * width))))
            x1 = int(max(0, min(width - 1, np.ceil(max(us) * width) - 1)))
            y0 = int(max(0, min(height - 1, np.floor(min(vs) * height))))
            y1 = int(max(0, min(height - 1, np.ceil(max(vs) * height) - 1)))
            used[y0:y1 + 1, x0:x1 + 1] = True
    return used


def material_alpha(material, objects, cached=True):
    """OPAQUE, MASK or BLEND for a prop material, from the alpha its texture holds where the meshes use it.

    Blender's glTF exporter writes BLEND whenever image alpha is wired up, which the renderer draws as unsorted
    glass. Solid textures become OPAQUE, on/off alpha (grates, fan blades) becomes MASK, and only real
    translucency stays BLEND.
    """
    node = _principled(material)
    if node is not None and not node.inputs["Alpha"].is_linked:
        return "BLEND" if node.inputs["Alpha"].default_value < 0.999 else "OPAQUE"
    image = texture_of(material)
    if image is None or image.channels < 4 or image.alpha_mode == "NONE":
        return "OPAQUE"
    width, height = image.size
    if not width or not height:
        return "OPAQUE"
    key = (material.name, image.name, width, height, image.is_dirty,
           tuple((ob.name, len(ob.data.polygons)) for ob in objects if ob.type == "MESH"))
    if cached and key in _alpha_cache:
        return _alpha_cache[key]
    import numpy as np

    pixels = np.empty(width * height * 4, dtype=np.float32)
    image.pixels.foreach_get(pixels)
    alpha = pixels[3::4].reshape(height, width)
    used = _used_texels(objects, material, width, height)
    sample = alpha[used] if used.any() else alpha.ravel()
    clear, solid = sample < 0.05, sample > 0.95
    partial = int((~clear & ~solid).sum())
    visible = max(int((~clear).sum()), 1)
    if not clear.any() and partial <= 0.01 * sample.size:
        mode = "OPAQUE"
    elif partial <= 0.15 * visible:  # soft, antialiased edges around a cut-out are fine
        mode = "MASK"
    else:
        mode = "BLEND"
    _alpha_cache[key] = mode
    return mode


def settle_alpha_modes(path: Path, objects):
    """Rewrite the alphaMode of BLEND materials in an exported GLB from material_alpha. Returns {name: mode}."""
    import struct

    materials = {}
    for ob in objects:
        for slot in getattr(ob, "material_slots", ()):
            if slot.material is not None:
                materials.setdefault(slot.material.name, slot.material)
    data = path.read_bytes()
    length = struct.unpack_from("<I", data, 12)[0]
    gltf = json.loads(data[20:20 + length])
    rest = data[20 + length:]
    changed = {}
    for entry in gltf.get("materials", []):
        material = materials.get(entry.get("name"))
        if material is None or entry.get("alphaMode") != "BLEND":
            continue
        mode = material_alpha(material, objects, cached=False)
        if mode == "OPAQUE":
            entry.pop("alphaMode", None)
            entry.pop("alphaCutoff", None)
        elif mode == "MASK":
            entry["alphaMode"], entry["alphaCutoff"] = "MASK", 0.5
        changed[entry["name"]] = mode
    if any(mode != "BLEND" for mode in changed.values()):
        chunk = json.dumps(gltf, separators=(",", ":")).encode("utf-8")
        chunk += b" " * (-len(chunk) % 4)
        body = struct.pack("<I4s", len(chunk), b"JSON") + chunk + rest
        path.write_bytes(data[:8] + struct.pack("<I", 12 + len(body)) + body)
    return changed


def export_glb(path: Path, extras: bool, skins: bool = False, webp_fallback: bool = False, settle_alpha=False):
    path.parent.mkdir(parents=True, exist_ok=True)
    objects = list(bpy.context.selected_objects)
    bpy.ops.export_scene.gltf(filepath=str(path), export_format="GLB", use_selection=True, export_extras=extras,
                              export_apply=not skins, export_yup=True, export_image_format="AUTO",
                              export_animations=False, export_skins=skins, export_image_webp_fallback=webp_fallback)
    return settle_alpha_modes(path, objects) if settle_alpha else {}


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


def register_files(folder: Path, name: str, relative_paths, content_type="Other"):
    """Creates or updates filelist.xml: the Barotrauma 3D dependency and one Other entry per file."""
    filelist = folder / "filelist.xml"
    if filelist.is_file():
        root = ET.parse(filelist, parser=ET.XMLParser(target=ET.TreeBuilder(insert_comments=True))).getroot()
    else:
        game_version = catalog().game_version or "1.15.33.2"
        root = ET.Element("contentpackage", name=name, corepackage="false", gameversion=game_version, modversion="1.0.0")
    if not any(child.tag == "Dependency" and child.get("identifier", "").lower() == "barotrauma3d" for child in root):
        root.insert(0, ET.fromstring(DEPENDENCY))
    listed = {child.get("file", "").replace("\\", "/").lower() for child in root}
    for relative in relative_paths:
        value = "%ModDir%/" + relative
        if value.lower() not in listed:
            ET.SubElement(root, content_type, file=value)
            listed.add(value.lower())
    _write_xml(root, filelist)


def remove_manifest(folder: Path, tag: str, match: dict):
    """Removes matching elements from Barotrauma3D/Barotrauma3D.xml. Returns how many it removed."""
    path = folder / "Barotrauma3D" / "Barotrauma3D.xml"
    if not path.is_file():
        return 0
    root = ET.parse(path, parser=ET.XMLParser(target=ET.TreeBuilder(insert_comments=True))).getroot()
    doomed = [child for child in root if isinstance(child.tag, str) and child.tag.lower() == tag.lower()
              and all(child.get(k, "").lower() == v.lower() for k, v in match.items())]
    for child in doomed:
        root.remove(child)
    if doomed:
        _write_xml(root, path)
    return len(doomed)


def update_manifest(folder: Path, tag: str, match: dict, values: dict, version: int):
    """Adds or replaces one element of Barotrauma3D/Barotrauma3D.xml and raises its version when needed."""
    path = folder / "Barotrauma3D" / "Barotrauma3D.xml"
    root = ET.parse(path, parser=ET.XMLParser(target=ET.TreeBuilder(insert_comments=True))).getroot() if path.is_file() else ET.Element("Barotrauma3D", version="1")
    for child in list(root):
        if isinstance(child.tag,str) and child.tag.lower() == tag.lower() and all(child.get(k, "").lower() == v.lower() for k, v in match.items()):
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
        navigation = getattr(context.scene, "b3d_navigation", None)
        if navigation is not None and navigation.workspace == "SETUP":
            navigation.workspace = "ASSETS"
        self.report({"INFO"}, f"Barotrauma {data.game_version}: {len(data.entries)} entries, {len(_models)} 3D models.")
        return {"FINISHED"}


class StandaloneAssetImport:
    @classmethod
    def poll(cls, context):
        from .item_workspace import open_workspace

        if context.scene and open_workspace(context.scene):
            cls.poll_message_set("Use Open Item to switch the active item project.")
            return False
        return True


class B3D_OT_import_sprite(StandaloneAssetImport, Operator):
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
            add_facing_guide([ob], (0, -1, 0))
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


class B3D_OT_import_item_model(StandaloneAssetImport, Operator):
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
        add_facing_guide(added, (1, 0, 0))
        self.report({"INFO"}, f"Imported {len(added)} objects from {path.name}.")
        return {"FINISHED"}


class B3D_OT_import_model(StandaloneAssetImport, Operator):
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
        forward = (1, 0, 0) if row.key.lower().startswith(("items/", "characters/")) else (0, -1, 0)
        add_facing_guide(added, forward)
        self.report({"INFO"}, f"Imported {len(added)} objects from {row.key} ({row.source}).")
        return {"FINISHED"}


class B3D_OT_creature_rig(StandaloneAssetImport, Operator):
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

def export_identifier(context):
    from .item_workspace import open_workspace

    item = open_workspace(context.scene)
    return item.identifier if item else context.scene.b3d.identifier.strip()


class ExportBase:
    bl_options = {"REGISTER"}

    @staticmethod
    def target(context):
        """The file this export writes, relative to the mod folder, or None when it can't be known yet."""
        return None

    @classmethod
    def description(cls, context, _properties):
        try:
            relative = cls.target(context)
            folder = mod_dir(context.scene.b3d)
        except Exception:  # noqa: BLE001 - a tooltip must never fail
            return cls.bl_description
        return f"{cls.bl_description}\n→ {folder / relative if relative else folder}"

    def run(self, context):
        raise NotImplementedError

    def execute(self, context):
        from .item_workspace import open_workspace

        item = open_workspace(context.scene)
        if item:
            if self.bl_idname == "b3d.export_creature":
                self.report({"ERROR"}, "Open a separate Blender file to export creatures.")
                return {"CANCELLED"}
            if any(obj not in item.collection.all_objects[:] for obj in context.selected_objects):
                self.report({"ERROR"}, "Select objects from the active item project.")
                return {"CANCELLED"}
            context.scene.b3d.identifier = item.identifier
            context.scene.b3d.texture_key = item.model_key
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

    @staticmethod
    def target(context):
        identifier = export_identifier(context)
        return f"Barotrauma3D/Models/Items/{identifier}/{identifier}.glb" if identifier else None

    def run(self, context):
        from .item_workspace import attachments, open_workspace

        state = context.scene.b3d
        item = open_workspace(context.scene)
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
        inverse = item.root.matrix_world.inverted_safe() if item else None
        for ob in selected:
            copy = ob.copy()
            copy.data = ob.data.copy()
            context.collection.objects.link(copy)
            if inverse is not None:
                copy.parent = None
                copy.matrix_world = inverse @ ob.matrix_world
            copies.append(copy)
        select_only(context, copies)
        if len(copies) > 1:
            bpy.ops.object.join()
        joined = context.view_layer.objects.active
        anchors = []
        try:
            select_only(context, [joined])
            bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
            if item:
                for attachment in attachments(item):
                    if attachment.get("b3d_attachment_source") not in {"GLB", "Blender"}:
                        continue
                    anchor = bpy.data.objects.new(attachment.name, None)
                    context.collection.objects.link(anchor)
                    anchor.matrix_world = inverse @ attachment.matrix_world
                    anchor["b3d_attachment_id"] = attachment["b3d_attachment_id"]
                    anchor.select_set(True)
                    anchors.append(anchor)
            export_glb(folder / relative, extras=bool(anchors))
        finally:
            for anchor in anchors:
                bpy.data.objects.remove(anchor, do_unlink=True)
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
    also_items: StringProperty(options={"HIDDEN", "SKIP_SAVE"},
                               description="Other items to draw with the housing piece, comma separated")
    drop_items: StringProperty(options={"HIDDEN", "SKIP_SAVE"},
                               description="Items to stop mapping to the housing piece, comma separated")

    @staticmethod
    def target(context):
        identifier = export_identifier(context)
        return f"Barotrauma3D/Models/Props/{identifier}.glb" if identifier else None

    def run(self, context):
        from . import item_workspace, studio_xml

        state = context.scene.b3d
        project = item_workspace.open_workspace(context.scene)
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
        housing = context.view_layer.objects.active if project else None
        if project:
            if housing not in selected:
                raise RuntimeError("Select the prop meshes and make the fixed housing the active mesh.")
            mapping[housing.name] = state.identifier
            studio_xml.stop_preview()
            context.view_layer.update()
        else:
            for ob in selected:
                target = ob.get("b3d_item") or (state.identifier if len(selected) == 1 else "")
                if target:
                    mapping[ob.name] = plain_name(str(target), f"item for {ob.name}")
        if not mapping:
            raise RuntimeError("Set the Item field, or give each object a b3d_item custom property.")
        first = state.identifier.strip() or next(iter(mapping.values()))
        folder = mod_dir(state)
        relative = f"Barotrauma3D/Models/Props/{plain_name(first, 'item identifier')}.glb"
        # Keep authored pivot empties in the GLB so Classic can animate their descendant meshes.
        anchors = set()
        for mesh in selected:
            parent = mesh.parent
            while parent and parent.type == "EMPTY":
                anchors.add(parent)
                parent = parent.parent
        marker = "b3d_behavior_assembly"
        old_marker = housing.get(marker) if housing else None
        select_only(context, [*selected, *anchors])
        try:
            if housing:
                housing[marker] = True
            alpha = export_glb(folder / relative, extras=True, webp_fallback=bool(housing), settle_alpha=True)
        finally:
            if housing:
                if old_marker is None:
                    del housing[marker]
                else:
                    housing[marker] = old_marker
            select_only(context, selected)
        advanced = state.mount != "auto" or abs(state.zoffset) > 1e-6 or state.overlay
        manifest = None
        for piece, item in mapping.items():
            placement = {"mount": state.mount, "zoffset": f"{state.zoffset:g}",
                         "spritebehindoverlay": "true" if state.overlay else "false"} if advanced else {}
            manifest = update_manifest(folder, "Prop", {"item": item}, {"piece": piece, **placement}, 2 if advanced else 1)
        extras = [plain_name(name.strip(), "related item") for name in self.also_items.split(",") if name.strip()]
        if housing:
            for name in (name.strip() for name in self.drop_items.split(",")):
                if name and name not in extras:
                    remove_manifest(folder, "Prop", {"item": name, "piece": housing.name})
            for item in extras:
                placement = {"mount": state.mount, "zoffset": f"{state.zoffset:g}",
                             "spritebehindoverlay": "true" if state.overlay else "false"} if advanced else {}
                update_manifest(folder, "Prop", {"item": item}, {"piece": housing.name, **placement}, 2 if advanced else 1)
        register_files(folder, state.mod_name, [manifest, relative])
        also = f" (also {', '.join(extras)})" if extras and housing else ""
        settled = [f"{name} {ALPHA_LABELS[mode].lower()}" for name, mode in alpha.items() if mode != "BLEND"]
        fixed = f" Materials: {', '.join(settled)}." if settled else ""
        return f"Saved {relative} with {len(selected)} pieces; mapped {len(mapping)} items{also}.{fixed}"


def save_png_rgba(image, path):
    """Write an image as an 8-bit RGBA PNG with its pixels unchanged.

    Image.save() keeps the bit depth the file was loaded with, so alpha painted onto an RGB PNG is dropped,
    and copies of edited images have no data to save. A temporary scene's PNG settings keep alpha, and the
    Standard view transform leaves the colours as they are.
    """
    scene = bpy.data.scenes.new("B3D RGBA PNG")
    try:
        settings = scene.render.image_settings
        settings.file_format, settings.color_mode, settings.color_depth, settings.compression = "PNG", "RGBA", "8", 15
        if hasattr(settings, "color_management"):
            settings.color_management = "OVERRIDE"
            view = settings.view_settings
            view.view_transform, view.look, view.exposure, view.gamma = "Standard", "None", 0, 1
        image.save_render(str(path), scene=scene)
    finally:
        bpy.data.scenes.remove(scene)


class B3D_OT_export_texture(ExportBase, Operator):
    bl_idname = "b3d.export_texture"
    bl_label = "Texture"
    bl_description = ("Save the active object's active material image as Barotrauma3D/Textures/<model key>/<material>.png. "
                      "Needs Barotrauma 3D 0.1.5 or later")

    @staticmethod
    def target(context):
        ob = context.object
        if ob is None or ob.active_material is None:
            return None
        from .item_workspace import open_workspace

        item = open_workspace(context.scene)
        key = gamedata.model_key(item.model_key if item else (context.scene.b3d.texture_key or ob.get("b3d_model_key", "")))
        if not key:
            return None
        return f"Barotrauma3D/Textures/{key}/{gamedata.material_file_name(base_material_name(ob.active_material))}.png"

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
        save_png_rgba(image, target)
        register_files(folder, state.mod_name, [relative])
        return f"Saved {relative} ({image.size[0]}x{image.size[1]})."


class B3D_OT_export_creature(ExportBase, Operator):
    bl_idname = "b3d.export_creature"
    bl_label = "Creature model"
    bl_description = ("Save the selected armature and its skinned meshes as "
                      "Barotrauma3D/Models/Characters/Creatures/<Species>/<Species>.glb")

    @staticmethod
    def target(context):
        species = context.scene.b3d.species.strip()
        return f"Barotrauma3D/Models/Characters/Creatures/{species}/{species}.glb" if species else None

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

    @classmethod
    def description(cls, context, _properties):
        try:
            return f"{cls.bl_description}\n→ {mod_dir(context.scene.b3d)}"
        except Exception:  # noqa: BLE001 - a tooltip must never fail
            return cls.bl_description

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


class B3D_UL_models(UIList):
    def draw_item(self, context, layout, data, item, icon, active_data, active_property, index):
        layout.label(text=item.key, icon="MESH_DATA")


class B3DPanel:
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Barotrauma"



CLASSES = (
    B3DResult, B3DModel, B3DState, B3DPreferences,
    B3D_OT_load, B3D_OT_import_sprite, B3D_OT_import_item_model, B3D_OT_import_model, B3D_OT_creature_rig,
    B3D_OT_facing_guide,
    B3D_OT_export_item, B3D_OT_export_props, B3D_OT_export_texture, B3D_OT_export_creature, B3D_OT_open_mod,
    B3D_UL_results, B3D_UL_models,
)


def register():
    from . import item_workspace, studio, studio_motion, studio_ui, studio_xml

    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Scene.b3d = bpy.props.PointerProperty(type=B3DState)
    studio.register()
    if DEVELOPMENT_BUILD:
        from . import studio_crate
        studio_crate.register()
    studio_ui.register()
    item_workspace.register()
    studio_motion.register()
    studio_xml.register()


def unregister():
    from . import item_workspace, studio, studio_motion, studio_ui, studio_xml

    studio_xml.unregister()
    studio_motion.unregister()
    item_workspace.unregister()
    studio_ui.unregister()
    if DEVELOPMENT_BUILD:
        from . import studio_crate

        studio_crate.unregister()
    studio.unregister()
    del bpy.types.Scene.b3d
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
