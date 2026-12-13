"""Run in background Blender with the packaged extension enabled and B3D_TEST_REPO set."""
import json
import os
from pathlib import Path
import shutil
import tempfile
import xml.etree.ElementTree as ET

import bpy
from mathutils import Vector
from bl_ext.user_default import barotrauma3d_tools as addon
from bl_ext.user_default.barotrauma3d_tools import studio_xml as xml
from bl_ext.user_default.barotrauma3d_tools import studio_attachments as attachments
from bl_ext.user_default.barotrauma3d_tools import studio_ui

compact = '<ItemBehavior schemaVersion="1" />'
assert ET.fromstring(attachments.generated_draft(compact, "test", [ET.Element("Clip")])).find("Clip") is not None

repo = Path(os.environ["B3D_TEST_REPO"])
source = repo / "build/test-game"
folder = Path(tempfile.mkdtemp(dir=repo / "build/xml-studio"))
game = folder / "game"
package = game / "LocalMods/Test Components"
package.mkdir(parents=True)
vanilla = ET.parse(source / "Content/ContentPackages/Vanilla.xml")
for node in vanilla.getroot():
    if node.get("file","").startswith("Content/"):
        if node.get("file","").lower().endswith("/oxygengenerator/oxygengenerator.xml"):
            local = game / node.get("file")
            local.parent.mkdir(parents=True,exist_ok=True)
            shutil.copyfile(source / node.get("file"),local)
            shutil.copyfile((source / node.get("file")).parent / "oxygengenerator.png",local.parent / "oxygengenerator.png")
        else:
            node.set("file",(source / node.get("file")).as_posix())
catalog = game / "Content/ContentPackages/Vanilla.xml"
catalog.parent.mkdir(parents=True)
vanilla.write(catalog)
(package / "filelist.xml").write_text('<contentpackage name="Test Components"><Item file="%ModDir%/items.xml"/></contentpackage>')
(package / "items.xml").write_text('<Items><Item identifier="studio_air" variantof="vent"><AirMeter /></Item>'
                                  '<Item identifier="studio_rewire"><ConnectionPanel><input name="spin_in"/></ConnectionPanel></Item></Items>')
overrides = game / "LocalMods/Test Overrides"
overrides.mkdir()
(overrides / "filelist.xml").write_text('<contentpackage name="Test Overrides"><Item file="%ModDir%/override.xml"/></contentpackage>')
(overrides / "override.xml").write_text('<Override><Item identifier="studio_air" variantof="vent"><AirMeter />'
                                       '<ConnectionPanel><output name="pressure_out"/></ConnectionPanel></Item></Override>')
schema = package / xml.language.SCHEMA
schema.parent.mkdir()
schema.write_text(json.dumps({"version":1,"components":{"AirMeter":{"members":{"Pressure":{"type":"float","binding":"provider"}}}}}))
addon.prefs().game_dir = str(game)
addon.prefs().b3d_mod_dir = str(repo / "ModFiles/Models")
addon.prefs().studio_projects = str(folder / "projects")
addon.prefs().include_local_mods = True
bpy.context.scene.b3d_navigation.workspace = "SETUP"
assert bpy.ops.b3d.load_catalog() == {"FINISHED"}
assert bpy.context.scene.b3d_navigation.workspace == "ASSETS"

def open_item(name):
    assert bpy.ops.b3d.open_item(identifier=name,switch="DISCARD") == {"FINISHED"}
    ctx = bpy.context
    ctx.scene.b3d.mod_name = "XML Roundtrip"
    ctx.scene.b3d_navigation.workspace = "XML"
    return ctx

ctx = open_item("studio_air")
_, comps, _, _ = xml.environment(ctx)
assert comps["AirMeter"]["Pressure"]["runtime"] and comps["Vent"]["SmoothedTotalOxygenFlow"]["runtime"]
assert comps["Vent"]["IsActive"]["runtime"] and comps["Wiring"]["pressure_out"]["pin"] == "output"
assert addon.catalog().raw_items["studio_air"][2].name == "Test Overrides"
ctx = open_item("crowbar")
assert "Vent" not in xml.environment(ctx)[1]
ctx = open_item("vent")
t = xml.open_document(ctx)
viewport = next(a for a in ctx.screen.areas if a.type == "VIEW_3D")
region = next(r for r in viewport.regions if r.type == "WINDOW")
with ctx.temp_override(area=viewport,region=region):
    assert bpy.ops.b3d.xml_open() == {"FINISHED"}
assert any(a.type == "TEXT_EDITOR" and a.spaces.active.text == t for a in ctx.screen.areas)
assert any(a.type == "VIEW_3D" for a in ctx.screen.areas)
objects = xml.targets(ctx.scene.b3d_item)
assert "part:Vent" in objects, list(objects)
ctx.view_layer.objects.active = objects["part:Vent"]
assert bpy.ops.b3d.xml_insert(choice="Vent.SmoothedTotalOxygenFlow") == {"FINISHED"}
rule = ET.fromstring(t.as_string()).find("Bind")
assert rule.get("source") == "Vent.SmoothedTotalOxygenFlow" and rule.get("target") == "part:Vent"
script = '''<ItemBehavior schemaVersion="1">
  <!-- Keep this comment. -->
  <Bind source="Vent.SmoothedTotalOxygenFlow" target="part:Vent" channel="rotation.z" factor="0.01"/>
</ItemBehavior>'''
t.from_string(script)
assert not xml.diagnostics(ctx,t), xml.diagnostics(ctx,t)
t.cursor_set(2,character=10)
xml.set_reference(t,"target","item")
assert 'target="item"' in t.as_string()
t.from_string(script)
t.from_string(script.replace("part:Vent","part:missing"))
assert xml.diagnostics(ctx,t)[0][0] == 3
t.from_string(script)
assert bpy.ops.b3d.xml_preview() == {"FINISHED"}
ctx.scene.b3d_xml.inputs["Vent.SmoothedTotalOxygenFlow"].value = 50
ctx.view_layer.update()
assert abs(objects["part:Vent"].matrix_local.to_euler().z - .5) < .0001
assert bpy.ops.b3d.xml_preview() == {"FINISHED"}
assert bpy.ops.b3d.xml_export() == {"FINISHED"}
mod = game / "LocalMods/XML Roundtrip"
assert (mod / t["b3d_xml_file"]).read_text() == script
bpy.data.texts.remove(t)
assert xml.open_document(ctx).as_string() == script
# A component event starts the authored clip; going to another item removes its inputs.
t = xml.open_document(ctx)
t.from_string('<ItemBehavior schemaVersion="1">\n  <On source="Vent.Used" clip="use"/>\n</ItemBehavior>')
ctx.view_layer.objects.active = objects["part:Vent"]
assert bpy.ops.b3d.xml_clip() == {"FINISHED"}
assert not xml.diagnostics(ctx,t), xml.diagnostics(ctx,t)
assert bpy.ops.b3d.xml_preview() == {"FINISHED"}
assert bpy.ops.b3d.xml_fire(source="Vent.Used") == {"FINISHED"}
first = ctx.scene.frame_current
ctx.scene.frame_set(first+round(ctx.scene.render.fps*.25))
ctx.view_layer.update()
assert abs(objects["part:Vent"].matrix_local.to_euler().z-.1) < .001
assert bpy.ops.b3d.xml_preview() == {"FINISHED"}
t.from_string(script)
ctx.scene.b3d_xml.kind = "ITEM"
t = xml.open_document(ctx)
original = t.as_string()
assert 'texture="Content/Items/OxygenGenerator/oxygengenerator.png"' in original
where = original.index("<Vent>") + 2
t.cursor_set(original[:where].count("\n"),character=len(original[:where].rsplit("\n",1)[-1]))
assert bpy.ops.b3d.xml_insert(choice="Vent.ShouldOxygenFlowToHull") == {"FINISHED"}
assert 'ShouldOxygenFlowToHull="true"' in t.as_string()
t.from_string(original.replace("<Vent>",'<Vent SmoothedTotalOxygenFlow="12">'))
assert any("runtime state" in msg for _,_,msg in xml.diagnostics(ctx,t))
t.from_string(original.replace("<Vent>",'<Vent ShouldOxygenFlowToHull="false"><!-- saved -->'))
assert bpy.ops.b3d.xml_export() == {"FINISHED"}
assert "<!-- saved -->" in (mod / t["b3d_xml_file"]).read_text()
assert any(n.tag == "Item" for n in ET.parse(mod / "filelist.xml").getroot())
ctx.scene.b3d_xml.kind = "BEHAVIOR"
t = xml.open_document(ctx)
t.from_string('''<ItemBehavior schemaVersion="1">
  <!-- Keep hand-written XML. -->
  <Clip id="motor_old" target="part:Vent" channel="rotation.z">
    <Key time="0" value="0" />
    <Key time="1" value="6.28318531" />
  </Clip>
  <Bind source="Vent.SmoothedTotalOxygenFlow" target="clip:motor_old" channel="speed" />
</ItemBehavior>
''')
assert bpy.ops.b3d.remove_motor_clip(clip_id="motor_old") == {"FINISHED"}
assert not list(ET.fromstring(t.as_string()))
housing = objects["part:Vent"]
rotor = housing.copy()
rotor.name = "Test Rotor"
rotor.data = housing.data.copy()
rotor_material = housing.data.materials[0].copy()
rotor.data.materials[0] = rotor_material
webp = bpy.data.images.new("Rotor WebP", width=4, height=4, alpha=True)
webp.file_format = "WEBP"
webp.filepath_raw = str(folder / "rotor.webp")
webp.save()
image_node = next(node for node in rotor_material.node_tree.nodes if node.type == "TEX_IMAGE")
image_node.image = bpy.data.images.load(webp.filepath_raw)
rotor["b3d_behavior_part"] = "TestRotor"
ctx.scene.b3d_item.collection.objects.link(rotor)
rotor.location.x += .2
ctx.view_layer.update()
ctx.view_layer.objects.active = rotor
assert bpy.ops.b3d.create_attachment(name="Test Motor") == {"FINISHED"}
pivot = ctx.view_layer.objects.active
settings = pivot.b3d_attachment_settings
settings.part0 = housing
settings.kind = "SPIN"
assert bpy.ops.b3d.use_attachment_source(source="Vent.SmoothedTotalOxygenFlow") == {"FINISHED"}
rest = rotor.matrix_world.copy()
assert bpy.ops.b3d.attachment_constraint(object_name=pivot.name) == {"FINISHED"}
assert pivot.parent == housing and rotor.parent == pivot
ctx.view_layer.update()
assert (rotor.matrix_world.translation - rest.translation).length < 1e-5
assert len(ET.fromstring(t.as_string()).findall("Clip")) == 1
settings.axis = "x"
assert bpy.ops.b3d.attachment_constraint(object_name=pivot.name) == {"FINISHED"}
root = ET.fromstring(t.as_string())
assert len(root.findall("Clip")) == 1 and root.find("Clip").get("channel") == "rotation.x"
assert root.find("Clip").get("target") == "attachment:Test Motor"
assert root.find("Bind").get("source") == settings.source
assert bpy.ops.b3d.xml_preview(kind="BEHAVIOR") == {"FINISHED"}
ctx.scene.b3d_xml.inputs[settings.source].value = 60
ctx.scene.frame_set(ctx.scene.frame_current + round(ctx.scene.render.fps * .25))
ctx.view_layer.update()
assert abs(pivot.matrix_local.to_euler().x - 1.5708) < .15
assert bpy.ops.b3d.xml_preview(kind="BEHAVIOR") == {"FINISHED"}
settings.kind = "SLIDE"
assert bpy.ops.b3d.attachment_constraint(object_name=pivot.name) == {"FINISHED"}
root = ET.fromstring(t.as_string())
assert root.find("Clip") is None and root.find("Bind").get("channel") == "position.x"
settings.kind = "SPIN"
assert bpy.ops.b3d.attachment_constraint(object_name=pivot.name) == {"FINISHED"}
assert bpy.ops.b3d.xml_export(kind="BEHAVIOR") == {"FINISHED"}
addon.select_only(ctx, [housing, rotor])
assert bpy.ops.b3d.export_props() == {"FINISHED"}
glb = (mod / "Barotrauma3D/Models/Props/vent.glb").read_bytes()
gltf = json.loads(glb[20:20 + int.from_bytes(glb[12:16], "little")])
nodes = gltf["nodes"]
assert any("EXT_texture_webp" in texture.get("extensions", {})
           and gltf["images"][texture["source"]]["mimeType"] == "image/png" for texture in gltf["textures"])
assert any(node.get("extras", {}).get("b3d_behavior_assembly") for node in nodes)
anchor = next(node for node in nodes if node.get("extras", {}).get("b3d_attachment_id") == "Test Motor")
assert nodes[anchor["children"][0]]["name"] == rotor.name
assert bpy.ops.b3d.attachment_constraint(object_name=pivot.name, action="DELETE") == {"FINISHED"}
assert rotor.parent == housing and "Test Motor" not in bpy.data.objects
assert "Keep hand-written XML" in t.as_string() and not list(ET.fromstring(t.as_string()))
# An old direct motor converts into a moving part with the same speed and axis.
t.from_string('<ItemBehavior schemaVersion="1">\n  <Clip id="motor_old" target="part:TestRotor" channel="rotation.y">\n'
              '    <Key time="0" value="0" />\n    <Key time="2" value="6.28318531" />\n  </Clip>\n'
              '  <Bind source="Vent.SmoothedTotalOxygenFlow" target="clip:motor_old" channel="speed" factor="0.5" />\n'
              '</ItemBehavior>\n')
rest = rotor.matrix_world.copy()
assert bpy.ops.b3d.convert_motor_clip(clip_id="motor_old") == {"FINISHED"}
converted = ctx.view_layer.objects.active
moving = converted.b3d_attachment_settings
root = ET.fromstring(t.as_string())
assert not converted.get("b3d_sync_error") and rotor.parent == converted and converted.parent == housing
assert [c.get("target") for c in root.findall("Clip")] == ["attachment:" + converted.name]
assert moving.axis == "y" and abs(moving.rpm_per_unit - 15) < 1e-4
# Settings changes write the XML without an Apply click.
moving.rpm_per_unit = 30
assert abs(float(ET.fromstring(t.as_string()).find("Bind").get("factor")) - .5) < 1e-6
# Snapping the pivot leaves the part where it was.
ctx.scene.cursor.location = converted.matrix_world.translation + Vector((.05, 0, 0))
assert bpy.ops.b3d.snap_attachment_pivot(object_name=converted.name, target="CURSOR") == {"FINISHED"}
ctx.view_layer.update()
assert (rotor.matrix_world.translation - rest.translation).length < 1e-5
assert (converted.matrix_world.translation - ctx.scene.cursor.location).length < 1e-5
assert bpy.ops.b3d.attachment_constraint(object_name=converted.name, action="DELETE") == {"FINISHED"}
# One click makes the selected mesh spin around its centre.
addon.select_only(ctx, [rotor])
assert bpy.ops.b3d.make_moving_part() == {"FINISHED"}
made = ctx.view_layer.objects.active
assert not made.get("b3d_sync_error") and rotor.parent == made and made.parent == housing
assert ET.fromstring(t.as_string()).find("Clip").get("target") == "attachment:" + made.name
# One Export writes the prop assembly and the behavior, and its tooltip lists where they go.
(mod / "Barotrauma3D/Models/Props/vent.glb").unlink()
ctx.scene.b3d_navigation.export_scope = "VISIBLE"
assert studio_ui.model_kind(ctx, ctx.scene.b3d_item) == "PROP"
tooltip = studio_ui.B3D_OT_export_project.description(ctx, None)
assert "Models/Props/vent.glb" in tooltip.replace("\\", "/") and "_behavior.xml" in tooltip
class Layout:
    """Accepts any UILayout call, so panel code runs headless."""
    def __getattr__(self, _name):
        return self

    def __call__(self, *args, **_kwargs):
        return (Layout(), Layout()) if args and isinstance(args[0], str) and args[0].startswith("studio_") else self

    def __setattr__(self, _name, _value):
        pass


for scope in ("VISIBLE", "SELECTED", "TEXTURE"):
    ctx.scene.b3d_navigation.export_scope = scope
    studio_ui.draw_export(Layout(), ctx, ctx.scene.b3d_navigation)
ctx.scene.b3d_navigation.export_scope = "VISIBLE"
# loosevent draws the stock Vent model too, so it is ticked; ventwrecked follows the model by itself.
related = {r.identifier: r for r in studio_ui.relatives(ctx.scene.b3d_item)}
assert related["loosevent"].default and not related["loosevent"].automatic, related
assert related["ventwrecked"].automatic, related
assert studio_ui.also_items(ctx, ctx.scene.b3d_item) == [("loosevent", True)]
assert bpy.ops.b3d.export_project() == {"FINISHED"}
assert (mod / "Barotrauma3D/Models/Props/vent.glb").is_file()
assert f'target="attachment:{made.name}"' in (mod / t["b3d_xml_file"]).read_text()
assert ctx.view_layer.objects.active == made
manifest = ET.parse(mod / "Barotrauma3D/Barotrauma3D.xml").getroot()
props = {node.get("item"): node.get("piece") for node in manifest.findall("Prop")}
behaviors = {node.get("key"): node.get("file") for node in manifest.findall("VisualDefinition")
             if node.get("kind") == "itemBehavior"}
assert props["loosevent"] == props["vent"] == housing.name and "ventwrecked" not in props, props
assert behaviors["loosevent"] == behaviors["vent"] == t["b3d_xml_file"], behaviors
# Unticking it and exporting again removes both lines.
assert bpy.ops.b3d.toggle_also_replace(identifier="loosevent") == {"FINISHED"}
assert bpy.ops.b3d.export_project() == {"FINISHED"}
manifest = ET.parse(mod / "Barotrauma3D/Barotrauma3D.xml").getroot()
assert "loosevent" not in {node.get("item") for node in manifest.findall("Prop")}
assert "loosevent" not in {node.get("key") for node in manifest.findall("VisualDefinition")}
assert "vent" in {node.get("item") for node in manifest.findall("Prop")}
assert bpy.ops.b3d.toggle_also_replace(identifier="loosevent") == {"FINISHED"}


def alpha_plane(name, alpha, uv_right_half=False):
    """A plane whose material wires image alpha into the BSDF, which Blender's exporter writes as BLEND."""
    image = bpy.data.images.new(name, 8, 8, alpha=True)
    pixels = [0.5] * (8 * 8 * 4)
    for y in range(8):
        for x in range(8):
            pixels[(y * 8 + x) * 4 + 3] = alpha(x, y)
    image.pixels[:] = pixels
    material = bpy.data.materials.new(name)
    material.use_nodes = True
    tree = material.node_tree
    texture = tree.nodes.new("ShaderNodeTexImage")
    texture.image = image
    bsdf = next(node for node in tree.nodes if node.type == "BSDF_PRINCIPLED")
    tree.links.new(texture.outputs["Color"], bsdf.inputs["Base Color"])
    tree.links.new(texture.outputs["Alpha"], bsdf.inputs["Alpha"])
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata([(0, 0, 0), (1, 0, 0), (1, 1, 0), (0, 1, 0)], [], [(0, 1, 2, 3)])
    uv = mesh.uv_layers.new()
    corners = [(0.5, 0), (1, 0), (1, 1), (0.5, 1)] if uv_right_half else [(0, 0), (1, 0), (1, 1), (0, 1)]
    for loop, value in zip(uv.data, corners):
        loop.uv = value
    mesh.materials.append(material)
    obj = bpy.data.objects.new(name, mesh)
    ctx.scene.collection.objects.link(obj)
    return obj


# Prop materials: a cut-out grate, a solid texture with unused empty space, and real glass.
grate = alpha_plane("AlphaGrate", lambda x, y: 1.0 if y % 2 else 0.0)
solid = alpha_plane("AlphaSolid", lambda x, y: 1.0 if x >= 4 else 0.0, uv_right_half=True)
glass = alpha_plane("AlphaGlass", lambda x, y: 0.4)
pieces = [grate, solid, glass]
assert [addon.material_alpha(o.active_material, [o]) for o in pieces] == ["MASK", "OPAQUE", "BLEND"]
addon.select_only(ctx, pieces)
alpha_glb = folder / "alpha.glb"
settled = addon.export_glb(alpha_glb, extras=False, settle_alpha=True)
assert settled == {"AlphaGrate": "MASK", "AlphaSolid": "OPAQUE", "AlphaGlass": "BLEND"}, settled
data = alpha_glb.read_bytes()
written = {m["name"]: (m.get("alphaMode", "OPAQUE"), m.get("alphaCutoff"))
           for m in json.loads(data[20:20 + int.from_bytes(data[12:16], "little")])["materials"]}
assert written == {"AlphaGrate": ("MASK", 0.5), "AlphaSolid": ("OPAQUE", None), "AlphaGlass": ("BLEND", None)}, written
assert int.from_bytes(data[8:12], "little") == len(data)
for obj in pieces:
    bpy.data.objects.remove(obj)
assert bpy.ops.b3d.attachment_constraint(object_name=made.name, action="DELETE") == {"FINISHED"}
assert rotor.parent == housing and not list(ET.fromstring(t.as_string()))
assert sum(map(len, attachments.constraint_catalog().values())) == 49
ctx = open_item("studio_air")
ctx.scene.b3d.mod_name = "Test Overrides"
ctx.scene.b3d_xml.kind = "ITEM"
t = xml.open_document(ctx)
assert t["b3d_xml_file"] == "override.xml"
t.from_string(t.as_string().replace("<AirMeter", "<!-- untouched by exporter --><AirMeter"))
assert bpy.ops.b3d.xml_export() == {"FINISHED"}
assert (overrides / "override.xml").read_text() == t.as_string()
print("STUDIO_XML_PASS",mod)
