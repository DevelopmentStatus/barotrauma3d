"""Text Editor integration for the current Studio item project."""

import hashlib
import json
import math
import re
import sys
from functools import lru_cache
from pathlib import Path
from xml.dom import minidom
from xml.parsers.expat import ExpatError
from xml.sax.saxutils import quoteattr
import xml.etree.ElementTree as ET

import bpy
from bpy.app.handlers import persistent
from bpy.props import BoolProperty, CollectionProperty, EnumProperty, FloatProperty, IntProperty, PointerProperty, StringProperty
from bpy.types import Operator, Panel, PropertyGroup

from . import behavior_xml as language, catalog, item_profiles, item_workspace, mod_dir, studio_package


def identity(item, folder, kind):
    return hashlib.sha256(f"{item.identifier}|{item.package_id}|{folder.resolve()}|{kind}".encode()).hexdigest()


def text_for(context, kind=None):
    item = item_workspace.open_workspace(context.scene)
    if not item:
        return None
    key = identity(item, mod_dir(context.scene.b3d), kind or context.scene.b3d_xml.kind)
    return next((t for t in bpy.data.texts if t.get("b3d_xml_key") == key), None)


def targets(item):
    result = {"item": item.root}
    prop_project = any(obj.get("b3d_behavior_part") for obj in item.collection.objects)
    if not prop_project:
        # Projects saved before the XML workspace still have their model key and original mesh names.
        from . import _models
        prop_names = set()
        for key,_,path in _models:
            if key.lower().startswith("props/") and Path(path).stem.casefold() == item.identifier:
                prop_names.update(prop_mesh_names(str(path)))
    else:
        prop_names = set()
    for obj in item.collection.objects:
        if key := obj.get("b3d_attachment_id"):
            if not obj.hide_get() or "attachment:" + key not in result:
                result["attachment:" + key] = obj
        if key := obj.get("b3d_behavior_part"):
            result["part:" + key] = obj
        elif obj.type == "MESH" and not obj.get("b3d_reference") and (prop_project or obj.name in prop_names or obj.get("b3d_item")):
            result["part:" + obj.name] = obj
    if item.pose_xml:
        for chain in ("l", "r"):
            for field in ("goal","pole"):
                obj = item_workspace.arm_attachment(item, chain, field)
                if obj:
                    result["attachment:" + obj["b3d_attachment_id"]] = obj
                    if field == "goal":
                        result["constraint:arm_" + chain] = obj
    return result


@lru_cache(maxsize=16)
def prop_mesh_names(path):
    try:
        with open(path,"rb") as glb:
            header = glb.read(20)
            if header[:4] != b"glTF" or header[16:20] != b"JSON":
                return ()
            length = int.from_bytes(header[12:16],"little")
            if length > 8*1024*1024:
                return ()
            return tuple(n.get("name","") for n in json.loads(glb.read(length)).get("nodes",()) if "mesh" in n)
    except (ValueError,OSError):
        return ()


@lru_cache(maxsize=4)
def cached_schema(data, signature):
    return language.schema(data.packages)


@lru_cache(maxsize=4)
def component_context(data, signature, identifier, draft):
    types, notices = cached_schema(data, signature)
    node = None
    if draft:
        try:
            root,_ = language.parse(draft)
            node = next((n for n in root.iter() if n.tag.lower() == "item" and n.get("identifier","").lower() == identifier), None)
        except (ValueError,ET.ParseError,ExpatError):
            pass
    effective = language.effective(data,identifier,node)
    return types, language.context_types(types,effective), notices


def project_context(context):
    item = item_workspace.open_workspace(context.scene)
    data = catalog()
    paths = (pkg.directory / language.SCHEMA for pkg in data.packages)
    signature = tuple(p.stat().st_mtime_ns if p.is_file() else None for p in paths)
    native_key = identity(item, mod_dir(context.scene.b3d), "ITEM")
    draft = next((t for t in bpy.data.texts if t.get("b3d_xml_key") == native_key), None)
    return data, signature, item.identifier, draft.as_string() if draft else ""


def environment(context):
    types,components,notices = component_context(*project_context(context))
    return types, components, targets(context.scene.b3d_item), notices


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest() if path.is_file() else ""


def native_override(raw, game):
    attrs, _, pkg, source = raw
    doc = minidom.parseString(source.read_bytes())
    node = next(n for n in doc.getElementsByTagName("*") if n.tagName.lower() == "item" and
                n.getAttribute("identifier").casefold() == attrs["identifier"].casefold())
    for child in [node, *node.getElementsByTagName("*")]:
        for name, value in list(child.attributes.items()):
            if "%moddir%" in value.lower():
                child.setAttribute(name,re.sub("%moddir%", lambda _: f"%ModDir:{pkg.name}%",value,flags=re.I))
            elif name.lower() in {"texture","file","sheet","normalmap"} and value and "%" not in value:
                asset = (source.parent / value).resolve()
                if asset.is_file() and asset.is_relative_to(pkg.directory.resolve()):
                    relative = asset.relative_to(pkg.directory.resolve()).as_posix()
                    child.setAttribute(name,relative if pkg.directory == game else f"%ModDir:{pkg.name}%/{relative}")
    return "<Override>\n" + node.toxml() + "\n</Override>\n"


def open_document(context, kind=None):
    kind = kind or context.scene.b3d_xml.kind
    existing = text_for(context, kind)
    if existing:
        return existing
    item = item_workspace.open_workspace(context.scene)
    if not item:
        raise ValueError("Open an item in Assets first.")
    folder = mod_dir(context.scene.b3d)
    data = catalog()
    raw = data.raw_items.get(item.identifier)
    if not re.fullmatch(r"[\w.-]+",item.identifier) or item.identifier in {".",".."}:
        raise ValueError("Unsupported item identifier for export.")
    if kind == "ITEM":
        relative = (raw[3].resolve().relative_to(folder.resolve()).as_posix()
                    if raw and raw[3].resolve().is_relative_to(folder.resolve()) else f"Items/{item.identifier}.xml")
    else:
        relative = f"{studio_package.PROFILE}/{item.identifier}_behavior.xml"
    path = item_profiles.package_file(folder,relative)
    if path.exists():
        source = path.read_text("utf-8-sig")
    elif kind == "ITEM":
        source = native_override(raw,data.game) if raw else f'<Items>\n  <Item identifier={quoteattr(item.identifier)} />\n</Items>\n'
    else:
        source = '<ItemBehavior schemaVersion="1">\n\n</ItemBehavior>\n'
        for pkg in reversed(data.packages):
            manifest = pkg.directory / studio_package.MANIFEST
            if manifest.is_file():
                found = next((n for n in item_profiles.safe_xml(manifest).findall("VisualDefinition") if
                              n.get("kind") == "itemBehavior" and n.get("key","").lower() == item.identifier),None)
                if found is not None:
                    src = item_profiles.package_file(pkg.directory,found.get("file",""))
                    source = src.read_text("utf-8-sig")
                    break
    text = bpy.data.texts.new(f"{item.identifier}.{kind.lower()}.xml")
    text.from_string(source)
    text.cursor_set(1 if kind == "BEHAVIOR" else 0)
    text.use_fake_user = True
    text["b3d_xml_key"] = identity(item,folder,kind)
    text["b3d_xml_file"], text["b3d_xml_revision"] = relative,digest(path)
    return text


@lru_cache(maxsize=4)
def lint_draft(project, kind, text, names):
    types,components,notices = component_context(*project)
    problems = language.lint(text,kind,project[2],types,components,names)
    return problems + [(1,"WARNING",s) for s in notices]


def diagnostics(context, text, kind=None):
    return lint_draft(project_context(context),kind or context.scene.b3d_xml.kind,text.as_string(),tuple(targets(context.scene.b3d_item)))


def editor(context, text):
    area = next((a for a in context.screen.areas if a.type == "TEXT_EDITOR" and a.spaces.active.text == text), None)
    if not area:
        area = next((a for a in context.screen.areas if a.type == "TEXT_EDITOR"), None)
    if not area and context.area and context.area.type == "VIEW_3D":
        old = {a.as_pointer() for a in context.screen.areas}
        bpy.ops.screen.area_split(direction="VERTICAL",factor=0.52)
        area = next((a for a in context.screen.areas if a.as_pointer() not in old), None)
        if area:
            area.type = "TEXT_EDITOR"
    if area:
        area.spaces.active.text = text
        area.spaces.active.show_line_numbers = True
        area.tag_redraw()


def selected_target(context, objects):
    return next((k for k,v in objects.items() if v == context.view_layer.objects.active), "item")


def cursor_offset(text):
    return sum(len(line.body)+1 for line in list(text.lines)[:text.current_line_index]) + text.current_character


def opening_tag(text):
    raw = text.as_string()
    pos = cursor_offset(text)
    for m in re.finditer(r"<([\w.-]+)\b(?:[^>\"']|\"[^\"]*\"|'[^']*')*/?>",raw):
        if m.start() <= pos <= m.end():
            return m
    return None


def insert_at(text, offset, snippet):
    prefix = text.as_string()[:offset]
    text.cursor_set(prefix.count("\n"), character=len(prefix.rsplit("\n",1)[-1]))
    text.write(snippet)


def insert_rule(text, snippet):
    pos = text.as_string().rfind("</ItemBehavior>")
    if pos < 0:
        raise ValueError("Close the ItemBehavior element before inserting a rule.")
    insert_at(text,pos,"  " + snippet + "\n")


def set_reference(text, key, value):
    tag = opening_tag(text)
    if tag and tag.group(1) in {"On", "Bind", "Clip"}:
        attribute = re.search(r"\s"+key+r"""\s*=\s*(["'])(.*?)\1""",tag.group(),re.S)
        if attribute:
            raw = text.as_string()
            start = tag.start() + attribute.start(1)
            end = tag.start() + attribute.end()
            # Replace the quoted attribute, preserving the rest of the document.
            def point(offset):
                prefix = raw[:offset]
                return prefix.count("\n"), len(prefix.rsplit("\n",1)[-1])
            text.select_set(*point(start),*point(end))
            text.write(quoteattr(value))
            return
    text.write(value)


def refresh(self,context):
    if active and context:
        preview_frame(context.scene)


def switch_document(self,context):
    stop_preview()
    if not context or not context.screen or not item_workspace.open_workspace(context.scene):
        return
    managed = [a for a in context.screen.areas if a.type == "TEXT_EDITOR" and a.spaces.active.text
               and a.spaces.active.text.get("b3d_xml_key")]
    if managed:
        try:
            document = open_document(context)
        except (OSError,RuntimeError,ValueError,ET.ParseError,ExpatError):
            return  # Open in Text Editor reports the underlying error on demand.
        for area in managed:
            area.spaces.active.text = document


class XMLPreviewValue(PropertyGroup):
    is_boolean: BoolProperty()
    enabled: BoolProperty(name="Preview value", update=refresh)
    value: FloatProperty(name="Preview value", update=refresh)


class XMLState(PropertyGroup):
    kind: EnumProperty(name="Document", items=[("BEHAVIOR","Visual Behavior","Drive the item's visuals"),
                                               ("ITEM","Item Definition","Edit a native Barotrauma item definition")],update=switch_document)
    inputs: CollectionProperty(type=XMLPreviewValue)
    sim_channel: EnumProperty(name="Channel",items=[(k,k,"") for k in sorted(language.CHANNELS)], default="rotation.z")
    clip_id: StringProperty(name="Clip", default="use")


class B3D_OT_xml_open(Operator):
    bl_idname = "b3d.xml_open"
    bl_label = "Open in Text Editor"
    bl_description = "Open this XML document in a Text Editor next to the viewport"
    kind: StringProperty()

    def execute(self,context):
        try:
            if self.kind:
                context.scene.b3d_xml.kind = self.kind
            editor(context,open_document(context))
        except (RuntimeError,ValueError,OSError,ET.ParseError,ExpatError) as e:
            self.report({"ERROR"},str(e)); return {"CANCELLED"}
        return {"FINISHED"}


class B3D_OT_xml_export(Operator):
    bl_idname = "b3d.xml_export"
    bl_label = "Export XML to Mod"
    bl_description = "Check this XML document and write it to the output mod"
    kind: StringProperty()

    @classmethod
    def description(cls, context, properties):
        text = "Check this XML document and write it to the output mod"
        try:
            draft = text_for(context, properties.kind or context.scene.b3d_xml.kind)
            if draft is not None:
                text += "\n→ " + str(item_profiles.package_file(mod_dir(context.scene.b3d), draft["b3d_xml_file"]))
        except (OSError, ValueError, RuntimeError, KeyError):
            pass
        return text

    def execute(self,context):
        try:
            path = export_document(context, self.kind or context.scene.b3d_xml.kind)
            self.report({"INFO"},f"Exported {path.name}")
        except (OSError,ValueError,RuntimeError,ET.ParseError) as e:
            self.report({"ERROR"},str(e)); return {"CANCELLED"}
        return {"FINISHED"}


def has_document(context, kind):
    """True when the item has a draft of this kind with something in it worth exporting."""
    text = text_for(context, kind)
    if text is None:
        return False
    try:
        return len(ET.fromstring(text.as_string())) > 0
    except (ET.ParseError, ExpatError):
        return True  # let the export report the parse error


def export_document(context, kind):
    """Validate the draft of this kind and write it to the mod. Returns the file's full path."""
    text = open_document(context, kind)
    for line,level,message in diagnostics(context,text, kind):
        if level == "ERROR":
            raise ValueError(f"Line {line}: {message}")
    scene = context.scene
    folder = mod_dir(scene.b3d)
    path = item_profiles.package_file(folder,text["b3d_xml_file"])
    if digest(path) != text["b3d_xml_revision"]:
        raise ValueError("The package file changed on disk. Reopen a fresh draft or merge your edits first.")
    studio_package.export_package(folder,scene.b3d.mod_name,scene.b3d_item.identifier,text.as_string(),
                                  kind="itemBehavior",native_path=text["b3d_xml_file"] if kind == "ITEM" else None)
    text["b3d_xml_revision"] = digest(path)
    if kind == "ITEM":
        sys.modules[__package__]._catalog_key = None
    return path


class B3D_OT_xml_line(Operator):
    bl_idname = "b3d.xml_line"
    bl_label = "Go to Diagnostic"
    bl_description = "Jump to this line in the Text Editor"
    line: IntProperty()
    kind: StringProperty()

    def execute(self,context):
        if self.kind:
            context.scene.b3d_xml.kind = self.kind
        text = text_for(context)
        editor(context,text)
        text.cursor_set(max(0,self.line-1))
        return {"FINISHED"}


_choices = []


def choices(self, context):
    if not context or not item_workspace.open_workspace(context.scene):
        return []
    types, components, objects, _ = environment(context)
    options = []
    native = context.scene.b3d_xml.kind == "ITEM"
    text = text_for(context)
    match = opening_tag(text) if text and native else None
    if self.mode == "TARGET":
        options = [(name,name,"Loaded visual target") for name in objects]
        if text:
            try:
                options.extend(("clip:"+n.get("id"), n.get("id")+" · playback speed","Numeric clip speed multiplier")
                               for n in ET.fromstring(text.as_string()).findall("Clip") if n.get("id"))
            except ET.ParseError:
                pass
    else:
        for component, members in sorted(components.items()):
            if native and (not match or match.group(1).lower() != component.lower()):
                continue
            if not native and component != "Wiring":
                options.append((component+".Used",component+".Used","Successful component use"))
            for name, meta in members.items():
                if not (meta["xml"] if native else meta.get("runtime") and (meta["type"] in language.SCALARS or meta["type"] == "signal")):
                    continue
                key = f"{component}.{name}"
                label = f"{key}  ·  {meta['type']}"
                info = (f"Last numeric signal on this {meta['pin']}" if meta.get("pin") else "Mod provider" if
                        meta.get("provider") else f"{meta.get('source','')}:{meta.get('line','')}")
                if meta.get("description"):
                    info = f"{meta['description']}  ·  {info}"
                options.append((key,label,info))
    # Blender retains pointers to enum strings while a search menu is open.
    _choices[:] = options
    return _choices


class B3D_OT_xml_insert(Operator):
    bl_idname = "b3d.xml_insert"
    bl_label = "Insert Property or Signal"
    bl_description = "Insert a component property or signal at the text cursor"
    bl_property = "choice"
    mode: StringProperty(default="SOURCE")
    choice: EnumProperty(items=choices)
    def invoke(self,context,event):
        if not choices(self,context):
            self.report({"INFO"},"Place the text cursor in a component start tag to insert a native property.")
            return {"CANCELLED"}
        context.window_manager.invoke_search_popup(self)
        return {"RUNNING_MODAL"}
    def execute(self,context):
        text = text_for(context)
        state = context.scene.b3d_xml
        if not text:
            return {"CANCELLED"}
        _, components, objects, _ = environment(context)
        key = self.choice
        match = opening_tag(text)
        if self.mode == "TARGET":
            set_reference(text,"target",key)
            if key.startswith("clip:"):
                set_reference(text,"channel","speed")
        elif state.kind == "ITEM":
            component, name = key.split(".",1)
            if not match or match.group(1).lower() != component.lower():
                return {"CANCELLED"}
            if re.search(r"\s"+re.escape(name)+r"\s*=",match.group(),re.I):
                self.report({"INFO"},"This attribute is already present."); return {"CANCELLED"}
            type_name = components[component][name]["type"]
            default = components[component][name].get("default")
            if default is None:
                default = "false" if type_name == "bool" else "0" if type_name in language.SCALARS else ""
            insert_at(text,match.end()-(2 if match.group().endswith("/>") else 1),f' {name}={quoteattr(str(default))}')
        else:
            component, name = key.split(".",1)
            event = name == "Used" or components[component].get(name,{}).get("type") == "signal"
            if match and match.group(1) in {"Bind","On"}:
                set_reference(text,"source",key)
            elif event:
                insert_rule(text,f'<On source={quoteattr(key)} clip={quoteattr(state.clip_id)} />')
            else:
                target = selected_target(context,objects)
                insert_rule(text,f'<Bind source={quoteattr(key)} target={quoteattr(target)} channel="{state.sim_channel}" factor="1" />')
        return {"FINISHED"}


class B3D_OT_xml_target(Operator):
    bl_idname = "b3d.xml_target"
    bl_label = "Insert Selected Target"
    bl_description = "Insert the selected object as a target at the text cursor"
    def execute(self,context):
        text = text_for(context)
        objects = targets(context.scene.b3d_item)
        obj = context.view_layer.objects.active
        if obj not in objects.values():
            self.report({"WARNING"},"Select the item root, a supported attachment, or a prop mesh."); return {"CANCELLED"}
        set_reference(text,"target",selected_target(context,objects))
        return {"FINISHED"}


class B3D_OT_xml_motor(Operator):
    bl_idname = "b3d.xml_motor"
    bl_label = "Add Rotation Motor"
    bl_description = "Add a clip that spins the selected part around its own origin"
    axis: EnumProperty(name="Local Axis", items=[(a,a.upper(),"") for a in "xyz"], default="y")
    rpm: FloatProperty(name="RPM", default=60, soft_min=-600, soft_max=600)
    source: StringProperty(name="Speed Input", description="Optional numeric input. RPM is then measured per unit of input")

    def invoke(self,context,event):
        components = environment(context)[1]
        self.source = "Vent.SmoothedTotalOxygenFlow" if "Vent" in components else ""
        self.rpm = 1 if self.source else 60
        return context.window_manager.invoke_props_dialog(self)

    def execute(self,context):
        try:
            item = item_workspace.open_workspace(context.scene)
            objects = targets(item)
            target = selected_target(context,objects)
            obj = objects[target]
            if obj != context.view_layer.objects.active:
                raise ValueError("Select the motor pivot Empty or the rotating mesh.")
            if target.startswith("attachment:") and not any(child.type == "MESH" for child in obj.children_recursive):
                raise ValueError("Parent the separate rotor mesh to this motor Empty first, keeping its transform.")
            if not self.rpm or (not self.source and abs(self.rpm) < 6):
                raise ValueError("Enter a nonzero speed. A fixed-speed motor needs at least 6 RPM.")
            seconds = 60 / abs(self.rpm) if not self.source else 1
            state = context.scene.b3d_xml
            state.kind = "BEHAVIOR"
            draft = open_document(context)
            root = ET.fromstring(draft.as_string())
            base = "motor_" + re.sub(r"[^a-zA-Z0-9_]","_",obj.name)
            ids = {n.get("id") for n in root.findall("Clip")}
            key = base
            index = 2
            while key in ids:
                key = f"{base}_{index}"
                index += 1
            clip = ET.Element("Clip",id=key,target=target,channel=f"rotation.{self.axis}")
            ET.SubElement(clip,"Key",time="0",value="0")
            ET.SubElement(clip,"Key",time=f"{seconds:.9g}",value=f"{math.copysign(math.tau,self.rpm):.9g}")
            rules = [clip]
            if self.source:
                rules.append(ET.Element("Bind",source=self.source.strip(),target="clip:"+key,channel="speed",factor=f"{abs(self.rpm)/60:.9g}"))
            for rule in rules:
                root.append(rule)
            types,components,_,_ = environment(context)
            errors = language.lint(ET.tostring(root,encoding="unicode"),"BEHAVIOR",item.identifier,types,components,objects)
            if error := next((msg for _,level,msg in errors if level == "ERROR"),None):
                raise ValueError(error)
            for rule in rules:
                ET.indent(rule,space="  ",level=1)
                insert_rule(draft,ET.tostring(rule,encoding="unicode"))
            context.scene.b3d_navigation.workspace = "XML"
            editor(context,draft)
        except (OSError,RuntimeError,ValueError,ET.ParseError,ExpatError) as error:
            self.report({"ERROR"},str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


class B3D_OT_xml_clip(Operator):
    bl_idname = "b3d.xml_clip"
    bl_label = "Insert Animation Clip"
    bl_description = "Sample the selected object's active action on this channel, or insert editable keys"

    def execute(self,context):
        text = text_for(context)
        scene = context.scene
        state = scene.b3d_xml
        objects = targets(scene.b3d_item)
        key = selected_target(context,objects)
        channel = state.sim_channel
        try:
            if not language.IDENT.fullmatch(state.clip_id):
                raise ValueError("Use a unique clip name containing letters, digits or underscores.")
            if any(n.get("id") == state.clip_id for n in ET.fromstring(text.as_string()).findall("Clip")):
                raise ValueError("This document already contains that clip.")
            curve = None
            target = objects[key]
            animation = target.animation_data
            if animation and animation.action:
                data_path = "location" if channel.startswith("position") else "rotation_euler"
                curve = next((c for c in item_workspace.action_curves(animation.action,getattr(animation,"action_slot",None))
                              if c.data_path == data_path and c.array_index == "xyz".index(channel[-1])),None)
            keys = [(0,0),(.25,.1),(.5,0)]
            if curve:
                first,last = curve.range()
                fps = scene.render.fps / scene.render.fps_base
                duration = (last-first)/fps
                if not 0 < duration <= 10:
                    raise ValueError("Choose an animated channel up to ten seconds long.")
                count = min(600,max(1,math.ceil(last-first)))
                baseline = curve.evaluate(first)
                keys = [(duration*i/count,curve.evaluate(first+(last-first)*i/count)-baseline) for i in range(count+1)]
            clip = ET.Element("Clip",id=state.clip_id,target=key,channel=channel)
            for t,v in keys:
                ET.SubElement(clip,"Key",time=f"{t:.8g}",value=f"{v:.8g}")
            ET.indent(clip,space="  ",level=1)
            insert_rule(text,ET.tostring(clip,encoding="unicode"))
        except (ValueError,ET.ParseError) as e:
            self.report({"ERROR"},str(e))
            return {"CANCELLED"}
        return {"FINISHED"}


active = None


@persistent
def stop_preview(*_):
    global active
    if active:
        for obj,constraints,proxy in active["handles"].values():
            try:
                for c in constraints:
                    obj.constraints.remove(c)
            except (ReferenceError,RuntimeError):
                pass
            try:
                bpy.data.objects.remove(proxy,do_unlink=True)
            except ReferenceError:
                pass
        active = None


@persistent
def clean_restored_preview(*_):
    helpers = {obj for obj in bpy.data.objects if obj.get("b3d_xml_preview_helper")}
    if helpers:
        for obj in bpy.data.objects:
            for c in list(obj.constraints):
                if getattr(c,"target",None) in helpers:
                    obj.constraints.remove(c)
        for helper in helpers:
            bpy.data.objects.remove(helper,do_unlink=True)


@persistent
def preview_frame(scene,*_):
    if not active or active["scene"] != scene:
        return
    state = scene.b3d_xml
    values = {v.name: float(v.enabled) if v.is_boolean else v.value for v in state.inputs}
    time = scene.frame_current_final * scene.render.fps_base / scene.render.fps
    dt = max(0,time-active["time"])
    active["time"] = time
    channels = {}
    speeds = {}
    for n in active["root"].findall("Bind"):
        v = values.get(n.get("source"),0) * float(n.get("factor",1)) + float(n.get("offset",0))
        if n.get("channel") == "speed":
            speeds[n.get("target")[5:]] = max(0,min(1000,v))
        else:
            channels[n.get("target"),n.get("channel")] = v
    for n in active["root"].findall("Clip"):
        key = n.get("id")
        triggered = key in active["triggers"]
        t = active["phase"].get(key,math.inf if triggered else 0) + dt*speeds.get(key,1)
        end = float(n[-1].get("time"))
        if not triggered:
            t %= end
        active["phase"][key] = t
        v = 0
        if t <= end:
            for a,b in zip(n,n[1:]):
                at,bt = float(a.get("time")),float(b.get("time"))
                if t <= bt:
                    av,bv = float(a.get("value")),float(b.get("value"))
                    v = av+(bv-av)*(t-at)/(bt-at)
                    break
        channels[n.get("target"),n.get("channel")] = v
    for (target,channel),value in channels.items():
        proxy = active["handles"][target][2]
        kind,axis = channel.split(".")
        vector = proxy.location if kind == "position" else proxy.rotation_euler
        vector["xyz".index(axis)] = value


class B3D_OT_xml_preview(Operator):
    bl_idname = "b3d.xml_preview"
    bl_label = "Preview Behavior"
    bl_description = "Play the Behavior XML on the model with sliders for its inputs, or stop it"
    kind: StringProperty()

    def execute(self,context):
        global active
        if active:
            stop_preview(); return {"FINISHED"}
        scene = context.scene
        kind = self.kind or scene.b3d_xml.kind
        text = text_for(context, kind)
        if not text:
            return {"CANCELLED"}
        for line,level,message in diagnostics(context,text, kind):
            if level == "ERROR":
                self.report({"ERROR"},f"Line {line}: {message}"); return {"CANCELLED"}
        root = ET.fromstring(text.as_string())
        objects = targets(scene.b3d_item)
        components = environment(context)[1]
        remembered = {v.name:(v.value,v.enabled) for v in scene.b3d_xml.inputs}
        scene.b3d_xml.inputs.clear()
        for source in dict.fromkeys(n.get("source") for n in root.findall("Bind")):
            component,member = source.split(".",1)
            v = scene.b3d_xml.inputs.add()
            v.name = source
            v.is_boolean = components[component][member]["type"] == "bool"
            v.value,v.enabled = remembered.get(source,(0,False))
        active = dict(scene=scene,root=root,handles={},phase={},time=scene.frame_current_final*scene.render.fps_base/scene.render.fps,
                      triggers={n.get("clip"):n.get("source") for n in root.findall("On")})
        for target in dict.fromkeys(n.get("target") for n in root if n.get("target") in objects):
            obj = objects[target]
            proxy = bpy.data.objects.new("Studio XML Preview",None)
            proxy["b3d_xml_preview_helper"] = True
            scene.collection.objects.link(proxy)
            proxy.hide_viewport = False
            proxy.hide_set(True)
            proxy.hide_render = True
            constraints = []
            for kind in ("COPY_LOCATION","COPY_ROTATION"):
                c = obj.constraints.new(kind)
                c.target = proxy
                c.owner_space = "LOCAL"
                c.target_space = "WORLD"
                if kind == "COPY_LOCATION":
                    c.use_offset = True
                else:
                    c.mix_mode = "AFTER"
                constraints.append(c)
            active["handles"][target] = (obj,constraints,proxy)
        preview_frame(scene)
        return {"FINISHED"}


class B3D_OT_xml_fire(Operator):
    bl_idname = "b3d.xml_fire"
    bl_label = "Fire Event"
    bl_description = "Trigger this event once in the preview"
    source: StringProperty()
    def execute(self,context):
        if not active:
            return {"CANCELLED"}
        for key,source in active["triggers"].items():
            if source == self.source:
                active["phase"][key] = 0
        preview_frame(context.scene)
        return {"FINISHED"}


def draw(layout,context,item):
    if not item:
        layout.label(text="Open an item in Assets.",icon="INFO")
        return
    state = context.scene.b3d_xml
    layout.prop(state,"kind")
    layout.prop(context.scene.b3d,"mod_name",text="Output mod")
    layout.operator("b3d.xml_open",icon="TEXT")
    try:
        text = text_for(context)
        if not text:
            return
        layout.label(text=text.name)
        layout.operator("b3d.xml_insert",text="Insert Property / Signal",icon="VIEWZOOM")
        if state.kind == "BEHAVIOR":
            layout.operator("b3d.xml_target",icon="EMPTY_ARROWS")
            layout.operator("b3d.xml_insert",text="Find Target").mode = "TARGET"
            layout.prop(state,"sim_channel")
            row = layout.row(align=True)
            row.prop(state,"clip_id")
            row.operator("b3d.xml_clip",text="Insert Clip")
            draw_behavior_actions(layout, context, text)
        else:
            draw_export_actions(layout, context, text, "ITEM")
    except (OSError,RuntimeError,ValueError) as e:
        layout.label(text=str(e),icon="ERROR")


def draw_behavior_actions(layout, context, text):
    layout.operator("b3d.xml_preview", text="Stop Preview" if active else "Preview Behavior", icon="PLAY").kind = "BEHAVIOR"
    if active:
        for value in context.scene.b3d_xml.inputs:
            layout.prop(value, "enabled" if value.is_boolean else "value", text=value.name)
        for source in sorted(set(active["triggers"].values())):
            layout.operator("b3d.xml_fire", text="Fire " + source).source = source
    draw_export_actions(layout, context, text, "BEHAVIOR")


def draw_export_actions(layout, context, text, kind):
    issues = diagnostics(context, text, kind)
    for line, level, message in issues:
        button = layout.operator("b3d.xml_line", text=f"{line} · {message}", icon="ERROR" if level == "ERROR" else "INFO")
        button.line, button.kind = line, kind
    row = layout.row()
    row.enabled = all(level != "ERROR" for _, level, _ in issues)
    row.operator("b3d.xml_export", icon="EXPORT").kind = kind


class B3D_PT_xml(Panel):
    bl_label = "Item XML"
    bl_space_type = "TEXT_EDITOR"
    bl_region_type = "UI"
    bl_category = "Barotrauma"
    def draw(self,context):
        draw(self.layout,context,item_workspace.open_workspace(context.scene))


CLASSES = (XMLPreviewValue,XMLState,B3D_OT_xml_open,B3D_OT_xml_export,B3D_OT_xml_line,B3D_OT_xml_insert,B3D_OT_xml_target,
           B3D_OT_xml_motor,B3D_OT_xml_clip,B3D_OT_xml_preview,B3D_OT_xml_fire,B3D_PT_xml)
HANDLERS = (("frame_change_post",preview_frame),("load_pre",stop_preview),("save_pre",stop_preview),
            ("undo_pre",stop_preview),("redo_pre",stop_preview),("undo_post",clean_restored_preview),
            ("redo_post",clean_restored_preview),("load_post",clean_restored_preview))


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Scene.b3d_xml = PointerProperty(type=XMLState)
    for event,func in HANDLERS:
        getattr(bpy.app.handlers,event).append(func)


def unregister():
    stop_preview()
    for event,func in HANDLERS:
        getattr(bpy.app.handlers,event).remove(func)
    del bpy.types.Scene.b3d_xml
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
