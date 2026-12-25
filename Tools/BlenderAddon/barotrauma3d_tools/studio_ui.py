"""Task navigation for the Barotrauma viewport sidebar."""

import json
import sys
from functools import lru_cache
from pathlib import Path

import bpy
from bpy.props import EnumProperty, PointerProperty, StringProperty
from bpy.types import Operator, Panel, PropertyGroup

from . import (
    B3DPanel, B3D_OT_load, B3D_OT_import_sprite, B3D_OT_import_model, B3D_OT_creature_rig,
    B3D_OT_facing_guide,
    B3D_OT_export_item, B3D_OT_export_props, B3D_OT_export_texture, B3D_OT_export_creature, B3D_OT_open_mod,
    DEVELOPMENT_BUILD, base_material_name, prefs, selected_result,
)
from . import (item_workspace, studio, studio_attachments, studio_constraints, studio_motion, studio_package,
               studio_properties, studio_rig, studio_xml)

if DEVELOPMENT_BUILD:
    from . import studio_crate

addon = sys.modules[__package__]


class StudioNavigation(PropertyGroup):
    workspace: EnumProperty(name="Workspace", items=[
        ("ASSETS", "Assets", "Find game content and bring references into Blender", "ASSET_MANAGER", 0),
        ("RIGS", "Rigging", "Build a creature armature from the game catalog", "ARMATURE_DATA", 1),
        ("CONSTRAINTS", "Constraints", "Edit constraints used by Classic Barotrauma 3D", "CONSTRAINT", 2),
        ("ANIMATION", "Animation", "Keyframe the active object or pose bone", "ACTION", 3),
        ("EXPORT", "Export", "Write model or texture assets for a companion mod", "EXPORT", 4),
        ("SETUP", "Setup", "Choose a game installation and load its asset catalog", "PREFERENCES", 5),
        ("PROPERTIES", "Properties", "Browse the active item's settings, live inputs and events", "OBJECT_DATA", 6),
        ("XML", "XML", "Edit item definitions and bind game state to visual behavior", "TEXT", 7),
    ])
    source: EnumProperty(name="Source", items=[
        ("GAME", "Game Content", "Installed game items, structures and creatures"),
        ("MODELS", "3D Models", "GLB references from Barotrauma 3D and its companions"),
    ])
    constraint: EnumProperty(name="Constraint", items=[
        ("SLIDER", "Slider", "Drive the hatch leaves from Door.OpenFraction"),
        ("FOLLOW", "Follow", "Attach a cosmetic button to the hatch frame"),
        ("CLIP", "Clip Box", "Clip moving leaves against a frame-local box"),
    ])
    leaf: EnumProperty(name="Leaf", items=[
        ("a", "Leaf A", "Edit the first leaf"),
        ("b", "Leaf B", "Edit the second leaf"),
    ])
    rig: EnumProperty(name="Tool", items=[
        ("CREATURE", "Creature Rig", "Build the selected creature’s vanilla ragdoll armature"),
        ("CUSTOM", "Custom Rig", "Add fingers, eyes, jaws, tails and other bones to a body, with drivers, poses and clips"),
        *([("HANDS", "Two-Hand Grip", "Author palm targets from a supported held-item example")] if DEVELOPMENT_BUILD else []),
    ])
    if DEVELOPMENT_BUILD:
        constraint_source: EnumProperty(name="Editor", items=[
            ("SELECTED", "Selected Target", "Edit Blender constraints on any selected object or pose bone"),
            ("HATCH", "Hatch Example", "Author the Classic hatch constraint profile"),
        ])
    key_channel: EnumProperty(name="Channels", options={"ENUM_FLAG"}, default={"LOCATION", "ROTATION", "SCALE"}, items=[
        ("LOCATION", "Location", "Keyframe local position", 1),
        ("ROTATION", "Rotation", "Keyframe local orientation", 2),
        ("SCALE", "Scale", "Keyframe local scale", 4),
    ])
    export_kind: EnumProperty(name="Type", items=[
        ("ITEM", "Item Model", "Export a held or loose item mesh"),
        ("PROP", "Prop Model", "Export a wall or room prop and its placement"),
        ("TEXTURE", "Texture", "Export a material texture override"),
        ("CREATURE", "Creature Model", "Export a creature mesh and armature"),
    ])
    export_scope: EnumProperty(name="Export", items=[
        ("VISIBLE", "Visible", "Export every visible mesh in the item project. Hide what you want to leave out"),
        ("SELECTED", "Selected", "Export only the selected meshes"),
        ("TEXTURE", "Texture Only", "Keep the stock model and export only the active material's texture"),
    ])
    export_model: EnumProperty(name="Model Type", items=[
        ("AUTO", "Automatic", "Prop Assembly when the item has moving parts or a stock prop model, otherwise Item Model"),
        ("ITEM", "Item Model", "One joined mesh with one material, for held and loose items"),
        ("PROP", "Prop Assembly", "Separate pieces and pivots, for wall props and anything with moving parts"),
    ])


def section(layout, key, label, closed=True):
    header, body = layout.panel(key, default_closed=closed)
    header.label(text=label)
    return body


def mod_folder(state):
    try:
        return addon.mod_dir(state)
    except Exception:  # noqa: BLE001 - drawing must never fail
        return None


def draw_mod(layout, state):
    """The output mod's name, an open-folder button, and its full path on its own line."""
    row = layout.row(align=True)
    row.prop(state, "mod_name", text="Mod")
    row.operator(B3D_OT_open_mod.bl_idname, text="", icon="FILE_FOLDER")
    folder = mod_folder(state)
    layout.label(text=str(folder) if folder else "Set the game folder under Setup.", icon="BLANK1")


def package(layout, state, operator, *, ready=True, label=""):
    draw_mod(layout, state)
    action = layout.column()
    action.enabled = ready
    if label:
        action.operator(operator, text=label, icon="EXPORT")
    else:
        action.operator(operator, icon="EXPORT")


_item_models = {}


def has_item_model(identifier):
    key = (identifier, str(addon.game_dir()) if addon.prefs().game_dir else "")
    if key not in _item_models:
        try:
            _item_models[key] = addon.gamedata.find_item_model(
                addon.game_dir(), identifier, bpy.path.abspath(addon.prefs().b3d_mod_dir)) is not None
        except Exception:  # noqa: BLE001
            _item_models[key] = False
    return _item_models[key]


def moving_parts(item):
    return [a for a in studio_attachments.editable_attachments(item) if a.b3d_attachment_settings.part1]


def model_kind(context, item):
    choice = context.scene.b3d_navigation.export_model
    if choice != "AUTO":
        return choice
    if moving_parts(item):
        return "PROP"
    if has_item_model(item.identifier):
        return "ITEM"
    props = [file for key, _, file in (addon._models or ())
             if key.casefold().startswith("props/") and file.stem.casefold() == item.identifier.casefold()]
    return "PROP" if props else "ITEM"


def export_meshes(context, item):
    members = item.collection.all_objects
    if context.scene.b3d_navigation.export_scope == "SELECTED":
        pool = [obj for obj in context.selected_objects if obj.name in members]
    else:
        pool = [obj for obj in members if obj.visible_get()]
    return [obj for obj in pool if obj.type == "MESH" and "b3d_reference" not in obj]


def housing_for(context, item, meshes):
    """The fixed piece a prop assembly hangs from: never a mesh that a moving part carries."""
    def fixed(obj):
        while obj is not None:
            if obj.get("b3d_attachment_id"):
                return False
            obj = obj.parent
        return True

    active = context.view_layer.objects.active
    if active in meshes and fixed(active):
        return active
    for attachment in moving_parts(item):
        mount = attachment.b3d_attachment_settings.part0
        if mount in meshes:
            return mount
    return next((obj for obj in meshes if fixed(obj)), meshes[0] if meshes else None)


@lru_cache(maxsize=1)
def stock_props():
    """The renderer's stock item -> prop piece table, written into the add-on by Build-Addon.py."""
    path = Path(__file__).with_name("stock_props.json")
    return json.loads(path.read_text("utf-8")) if path.is_file() else {}


def relatives(item):
    """Related items for this item's prop model; empty until game data is loaded."""
    data = addon._catalog
    raw = getattr(data, "raw_items", None) or {}
    if not raw:
        return []
    return addon.gamedata.model_relatives(raw, stock_props(), item.identifier)


def chosen(item, relative):
    entry = item.also_replace.get(relative.identifier)
    return relative.default if entry is None else entry.enabled


def behavior_components(context):
    """Components the Behavior XML reads (Vent for Vent.SmoothedTotalOxygenFlow)."""
    text = studio_xml.text_for(context, "BEHAVIOR")
    if text is None:
        return set()
    try:
        root = studio_xml.ET.fromstring(text.as_string())
    except (studio_xml.ET.ParseError, studio_xml.ExpatError):
        return set()
    return {value.split(".", 1)[0].lower() for node in root.iter() for key, value in node.attrib.items()
            if key == "source" and "." in value}


def shares_behavior(context, identifier):
    raw = getattr(addon._catalog, "raw_items", None) or {}
    return behavior_components(context) <= addon.gamedata.item_components(raw, identifier)


def also_items(context, item):
    """(identifier, gets the behavior too) for each ticked related item this export maps to the model."""
    if model_kind(context, item) != "PROP":
        return []
    return [(r.identifier, shares_behavior(context, r.identifier))
            for r in relatives(item) if not r.automatic and chosen(item, r)]


class B3D_OT_toggle_also_replace(Operator):
    bl_idname = "b3d.toggle_also_replace"
    bl_label = "Also Replace"
    bl_description = "Draw this item with the exported model too, or leave it as it is"
    bl_options = {"UNDO", "INTERNAL"}

    identifier: StringProperty()

    def execute(self, context):
        item = item_workspace.open_workspace(context.scene)
        relative = next((r for r in relatives(item) if r.identifier == self.identifier), None) if item else None
        if relative is None or relative.automatic:
            return {"CANCELLED"}
        entry = item.also_replace.get(self.identifier)
        if entry is None:
            entry = item.also_replace.add()
            entry.name = self.identifier
            entry.enabled = relative.default
        entry.enabled = not entry.enabled
        return {"FINISHED"}


ALPHA_ICONS = {"OPAQUE": "MATERIAL", "MASK": "MOD_MASK", "BLEND": "NODE_MATERIAL"}
ALPHA_HINTS = {"OPAQUE": "solid", "MASK": "cut-out: pixels fully drawn or skipped",
               "BLEND": "see-through glass, drawn last without hiding what's behind"}


def draw_materials(layout, meshes):
    """Each material the export writes and how the game will draw it (see material_alpha)."""
    body = section(layout, "studio_export_materials", "Materials", closed=False)
    if body is None:
        return
    seen = {}
    for ob in meshes:
        for slot in ob.material_slots:
            if slot.material is not None:
                seen.setdefault(slot.material.name, slot.material)
    for name, material in sorted(seen.items()):
        try:
            mode = addon.material_alpha(material, meshes)
        except Exception:  # noqa: BLE001 - drawing must never fail
            mode = "OPAQUE"
        row = body.row()
        row.label(text=name, icon=ALPHA_ICONS[mode])
        row.label(text=addon.ALPHA_LABELS[mode])
        if mode == "BLEND":
            body.label(text=ALPHA_HINTS[mode], icon="BLANK1")


def draw_also_replaces(layout, context, item):
    body = section(layout, "studio_also_replaces", "Also Replaces", closed=False)
    if body is None:
        return
    if addon._catalog is None:
        body.label(text="Load game data to see related items.", icon="INFO")
        return
    found = relatives(item)
    if not found:
        body.label(text=f"No other item uses {item.identifier}'s model.", icon="CHECKMARK")
        return
    for relative in found:
        row = body.row(align=True)
        if relative.automatic:
            row.label(text=relative.identifier, icon="LINKED")
        else:
            ticked = chosen(item, relative)
            row.operator(B3D_OT_toggle_also_replace.bl_idname, text=relative.identifier, depress=ticked,
                         icon="CHECKBOX_HLT" if ticked else "CHECKBOX_DEHLT").identifier = relative.identifier
        note = relative.reason
        if not relative.automatic and studio_xml.has_document(context, "BEHAVIOR") and \
                not shares_behavior(context, relative.identifier):
            note += " · model only (no matching component for the behavior)"
        body.label(text=note, icon="BLANK1")


def export_plan(context, item):
    """(what, path inside the mod) for every file Export will write, in order."""
    nav = context.scene.b3d_navigation
    identifier = item.identifier
    if nav.export_scope == "TEXTURE":
        return [("Texture", B3D_OT_export_texture.target(context) or "select an object with a textured material")]
    plan = [("Model", B3D_OT_export_item.target(context) if model_kind(context, item) == "ITEM"
             else B3D_OT_export_props.target(context))]
    for kind, label in (("BEHAVIOR", "Behavior"), ("ITEM", "Item Definition")):
        if studio_xml.has_document(context, kind):
            plan.append((label, studio_xml.text_for(context, kind)["b3d_xml_file"]))
    if studio_motion.has_motion(context.scene):
        plan.append(("Motion", f"{studio_package.PROFILE}/{identifier}_motion.xml"))
    if item.pose_xml:
        plan.append(("Hold Pose", f"{studio_package.PROFILE}/{identifier}.xml"))
    return plan


def link_behavior(context, item, extras, previous):
    """Point each ticked related item that has the right components at this item's Behavior XML."""
    text = studio_xml.text_for(context, "BEHAVIOR")
    if text is None or not text.get("b3d_xml_file"):
        return
    folder, relative = addon.mod_dir(context.scene.b3d), text["b3d_xml_file"]
    keep = {name for name, shares in extras if shares} if studio_xml.has_document(context, "BEHAVIOR") else set()
    for name in {*previous, *(name for name, _ in extras)} - keep:
        addon.remove_manifest(folder, "VisualDefinition", {"kind": "itemBehavior", "key": name, "file": relative})
    for name in sorted(keep):
        addon.update_manifest(folder, "VisualDefinition", {"kind": "itemBehavior", "key": name}, {"file": relative}, 3)


class B3D_OT_export_project(Operator):
    bl_idname = "b3d.export_project"
    bl_label = "Export"
    bl_description = "Write the model and everything authored for this item to the output mod"
    bl_options = {"REGISTER"}

    @classmethod
    def description(cls, context, _properties):
        item = item_workspace.open_workspace(context.scene)
        folder = mod_folder(context.scene.b3d)
        if not item or folder is None:
            return cls.bl_description
        try:
            lines = [f"→ {folder / path}" for _, path in export_plan(context, item)]
            if context.scene.b3d_navigation.export_scope != "TEXTURE" and (extras := also_items(context, item)):
                lines.append("Also replaces: " + ", ".join(name for name, _ in extras))
        except Exception:  # noqa: BLE001 - a tooltip must never fail
            lines = [f"→ {folder}"]
        return "\n".join([cls.bl_description, *lines])

    def execute(self, context):
        item = item_workspace.open_workspace(context.scene)
        if item is None:
            return {"CANCELLED"}
        nav = context.scene.b3d_navigation
        if context.object is not None and context.object.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        selected = list(context.selected_objects)
        active = context.view_layer.objects.active
        written = []
        try:
            if nav.export_scope == "TEXTURE":
                if active is None or active.name not in item.collection.all_objects:
                    raise RuntimeError("Select a textured object of this item.")
                addon.select_only(context, [active])
                bpy.ops.b3d.export_texture()
                written.append(B3D_OT_export_texture.target(context))
            else:
                meshes = export_meshes(context, item)
                if not meshes:
                    raise RuntimeError("No meshes to export. Show or select the item's meshes."
                                       if nav.export_scope == "VISIBLE" else "Select the item's meshes to export.")
                if model_kind(context, item) == "ITEM":
                    addon.select_only(context, meshes)
                    bpy.ops.b3d.export_item()
                    written.append(B3D_OT_export_item.target(context))
                else:
                    extras = also_items(context, item)
                    previous = [name for name in item.also_written.split(",") if name]
                    addon.select_only(context, meshes)
                    context.view_layer.objects.active = housing_for(context, item, meshes)
                    bpy.ops.b3d.export_props(also_items=",".join(name for name, _ in extras),
                                             drop_items=",".join(previous))
                    written.append(B3D_OT_export_props.target(context))
                for kind in ("BEHAVIOR", "ITEM"):
                    if studio_xml.has_document(context, kind):
                        studio_xml.export_document(context, kind)
                        written.append(studio_xml.text_for(context, kind)["b3d_xml_file"])
                if model_kind(context, item) == "PROP":
                    link_behavior(context, item, extras, previous)
                    item.also_written = ",".join(name for name, _ in extras)
                if studio_motion.has_motion(context.scene):
                    written.append(studio_motion.export_motion(context.scene, item))
                if item.pose_xml and item.identifier not in studio.HATCH_PREFABS:
                    written.append(item_workspace.write_profile(context.scene, item))
        except Exception as error:  # noqa: BLE001 - shown to the user
            done = f" Already written: {', '.join(written)}." if written else ""
            self.report({"ERROR"}, f"{str(error).removeprefix('Error: ').strip()}{done}")
            return {"CANCELLED"}
        finally:
            addon.select_only(context, [obj for obj in selected if obj.name in bpy.data.objects])
            if active is not None and active.name in bpy.data.objects:
                context.view_layer.objects.active = active
        self.report({"INFO"}, f"Exported {len(written)} file{'s' if len(written) != 1 else ''} to "
                              f"{context.scene.b3d.mod_name}: {', '.join(written)}")
        return {"FINISHED"}


class B3D_OT_studio_navigate(Operator):
    bl_idname = "b3d.studio_navigate"
    bl_label = "Open Studio Workspace"
    bl_description = "Switch the Studio sidebar to this page"
    bl_options = {"INTERNAL"}

    destination: EnumProperty(items=[
        ("SETUP", "Setup", ""), ("CREATURES", "Choose Creature", ""), ("CONSTRAINTS", "Constraints", ""),
    ])

    def execute(self, context):
        scene = context.scene
        if self.destination == "SETUP":
            scene.b3d_navigation.workspace = "SETUP"
        elif self.destination == "CONSTRAINTS":
            if DEVELOPMENT_BUILD:
                scene.b3d_navigation.constraint_source = "SELECTED"
            scene.b3d_navigation.workspace = "CONSTRAINTS"
        else:
            scene.b3d_navigation.source = "GAME"
            scene.b3d_navigation.workspace = "ASSETS"
            scene.b3d.asset_kind = "creature"
        return {"FINISHED"}


def draw_assets(layout, context, nav):
    state = context.scene.b3d
    current = item_workspace.open_workspace(context.scene)
    layout.prop(nav, "source")
    active = context.object
    if not current and item_workspace.legacy_root(active):
        layout.operator("b3d.adopt_item", icon="RECOVER_LAST")
    if active is not None and (active.get("b3d_reference") or active.get("b3d_model_key")):
        layout.operator(B3D_OT_facing_guide.bl_idname, icon="EMPTY_SINGLE_ARROW")
    if addon._catalog is None:
        layout.label(text="Load game data to browse assets.", icon="INFO")
        layout.operator(B3D_OT_studio_navigate.bl_idname, text="Open Setup", icon="PREFERENCES").destination = "SETUP"
        return
    if nav.source == "MODELS":
        if not addon._models:
            layout.label(text="No installed models found.", icon="INFO")
            layout.operator(B3D_OT_studio_navigate.bl_idname, text="Open Setup", icon="PREFERENCES").destination = "SETUP"
            return
        layout.prop(state, "model_search", text="", icon="VIEWZOOM")
        layout.template_list("B3D_UL_models", "", state, "models", state, "models_index", rows=5)
        if 0 <= state.models_index < len(state.models):
            layout.label(text=state.models[state.models_index].source, icon="FILE_FOLDER")
            model = state.models[state.models_index]
            if model.key.casefold().startswith("items/"):
                op = layout.operator("b3d.open_item", icon="IMPORT")
                op.identifier, op.model_key, op.model_path = model.key.split("/")[-1], model.key, model.path
            elif not current:
                layout.operator(B3D_OT_import_model.bl_idname, icon="IMPORT")
        return
    layout.prop(state, "asset_kind")
    layout.prop(state, "search", text="", icon="VIEWZOOM")
    layout.template_list("B3D_UL_results", "", state, "results", state, "results_index", rows=5)
    entry = selected_result(state)
    if entry is None:
        return
    layout.label(text=entry.identifier, icon="DOT")
    if entry.kind == "item":
        layout.operator("b3d.open_item", icon="IMPORT").identifier = entry.identifier
    elif entry.kind == "creature" and not current:
        layout.operator(B3D_OT_creature_rig.bl_idname, text="Build Creature Rig", icon="ARMATURE_DATA")
    elif not current:
        layout.operator(B3D_OT_import_sprite.bl_idname, text="Sprite", icon="IMAGE_PLANE")
    info = section(layout, "studio_asset_details", "Asset Details")
    if info is not None:
        info.label(text=entry.package)
        if entry.sprite is not None and entry.sprite.rect[2]:
            width, height = entry.sprite.rect[2:]
            info.label(text=f"{width} × {height} px · scale {entry.scale:g}")


def draw_rigs(layout, context, nav):
    if item_workspace.open_workspace(context.scene):
        layout.label(text="Creature rigs open in a separate Blender file.", icon="INFO")
        return
    layout.prop(nav, "rig")
    if nav.rig == "CUSTOM":
        studio_rig.draw(layout, context, section, package)
        return
    if DEVELOPMENT_BUILD and nav.rig == "HANDS":
        studio_crate.draw_workflow(layout, context, section, package)
        return
    entry = selected_result(context.scene.b3d) if addon._catalog else None
    if entry is None or entry.kind != "creature":
        layout.operator(B3D_OT_studio_navigate.bl_idname, text="Choose Creature", icon="VIEWZOOM").destination = "CREATURES"
    else:
        layout.label(text=entry.name, icon="ARMATURE_DATA")
        layout.operator(B3D_OT_creature_rig.bl_idname, text="Build Creature Rig", icon="ADD")
        layout.operator(B3D_OT_studio_navigate.bl_idname, text="Choose Another Creature").destination = "CREATURES"


def draw_export(layout, context, nav):
    state = context.scene.b3d
    item = item_workspace.open_workspace(context.scene)
    if item:
        if item.identifier in studio.HATCH_PREFABS:
            package(layout, state, "b3d.studio_export")
            return
        draw_mod(layout, state)
        layout.row().prop(nav, "export_scope", expand=True)
        if nav.export_scope == "TEXTURE":
            material = context.object.active_material if context.object else None
            layout.label(text=base_material_name(material) if material else "Select a textured object.",
                         icon="MATERIAL")
        else:
            kind = model_kind(context, item)
            row = layout.row()
            row.prop(nav, "export_model")
            if nav.export_model == "AUTO":
                row.label(text="Prop Assembly" if kind == "PROP" else "Item Model")
            meshes = export_meshes(context, item)
            layout.label(text=f"{len(meshes)} mesh{'es' if len(meshes) != 1 else ''} · "
                              f"{'visible' if nav.export_scope == 'VISIBLE' else 'selected'}",
                         icon="MESH_DATA" if meshes else "ERROR")
            if kind == "PROP":
                draw_materials(layout, meshes)
                draw_also_replaces(layout, context, item)
                placement = section(layout, "studio_prop_mount", "Prop Placement")
                if placement is not None:
                    for field in ("mount", "zoffset", "overlay"):
                        placement.prop(state, field)
        files = layout.box().column(align=True)
        files.label(text="Writes")
        extras = also_items(context, item) if nav.export_scope != "TEXTURE" else []
        for what, path in export_plan(context, item):
            files.label(text=what, icon="FILE")
            files.label(text=path, icon="BLANK1")
            if what == "Model" and extras:
                files.label(text="Also for " + ", ".join(name for name, _ in extras), icon="LINKED")
        action = layout.row()
        action.scale_y = 1.4
        action.operator(B3D_OT_export_project.bl_idname, icon="EXPORT")
        return
    layout.prop(nav, "export_kind")
    if nav.export_kind == "TEXTURE":
        layout.prop(state, "texture_key")
        if context.object and context.object.active_material:
            layout.label(text=base_material_name(context.object.active_material), icon="MATERIAL")
        operator = B3D_OT_export_texture
    elif nav.export_kind == "CREATURE":
        layout.prop(state, "species")
        operator = B3D_OT_export_creature
    else:
        layout.prop(state, "identifier")
        operator = B3D_OT_export_item
        if nav.export_kind == "PROP":
            operator = B3D_OT_export_props
            placement = section(layout, "studio_prop_mount", "Placement", closed=False)
            if placement is not None:
                for field in ("mount", "zoffset", "overlay"):
                    placement.prop(state, field)
    package(layout, state, operator.bl_idname, label=f"Export {operator.bl_label.title()}")


def draw_setup(layout):
    p = prefs()
    layout.prop(p, "game_dir", text="Game Folder")
    layout.prop(p, "studio_projects")
    layout.operator(B3D_OT_load.bl_idname, icon="FILE_REFRESH")
    options = section(layout, "studio_setup_options", "Asset Options")
    if options is not None:
        options.prop(p, "include_local_mods", text="Include LocalMods")
        options.prop(p, "facing_guides")
        options.prop(p, "b3d_mod_dir", text="Model Folder Override")
        if DEVELOPMENT_BUILD:
            options.prop(p, "studio_host", text="Preview Host")


class B3D_PT_workbench(B3DPanel, Panel):
    bl_label = "Barotrauma 3D Studio"

    def draw(self, context):
        layout = self.layout
        nav = context.scene.b3d_navigation
        layout.prop(nav, "workspace", text="")
        layout.separator()
        item = item_workspace.open_workspace(context.scene)
        if item and nav.workspace != "SETUP":
            item_workspace.draw_header(layout, item)
        if nav.workspace == "ASSETS":
            draw_assets(layout, context, nav)
        elif nav.workspace == "RIGS":
            draw_rigs(layout, context, nav)
        elif nav.workspace == "CONSTRAINTS":
            if item and item.identifier in studio.HATCH_PREFABS:
                studio.draw_workflow(layout, context, nav, section, package, managed=True)
            else:
                if DEVELOPMENT_BUILD and not item:
                    layout.prop(nav, "constraint_source")
                if DEVELOPMENT_BUILD and not item and nav.constraint_source == "HATCH":
                    studio.draw_workflow(layout, context, nav, section, package)
                else:
                    studio_constraints.draw(layout, context, item)
            if item:
                studio_attachments.draw(layout, context, item)
        elif nav.workspace == "ANIMATION":
            if item:
                item_workspace.draw_animations(layout, item)
                item_workspace.draw_hold(layout, item)
                studio_properties.draw_animation(layout, context, nav)
                studio_motion.draw(layout, context.scene)
            else:
                studio_properties.draw_animation(layout, context, nav)
        elif nav.workspace == "PROPERTIES":
            if item:
                studio_properties.draw_item_properties(layout, context, item)
            else:
                studio_properties.draw_properties(layout, context)
        elif nav.workspace == "XML":
            studio_xml.draw(layout,context,item)
        elif nav.workspace == "EXPORT":
            draw_export(layout, context, nav)
        else:
            draw_setup(layout)


CLASSES = (StudioNavigation, B3D_OT_studio_navigate, B3D_OT_export_project, B3D_OT_toggle_also_replace,
           *studio_properties.CLASSES, *studio_constraints.CLASSES, B3D_PT_workbench)


def register():
    studio_attachments.register()
    studio_rig.register()
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Scene.b3d_navigation = PointerProperty(type=StudioNavigation)


def unregister():
    del bpy.types.Scene.b3d_navigation
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
    studio_rig.unregister()
    studio_attachments.unregister()
