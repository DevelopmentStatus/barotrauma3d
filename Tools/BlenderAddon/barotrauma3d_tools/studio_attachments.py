"""Author attachment constraints and compile them into the item's behavior draft."""

import json
import math
import re
import uuid
from contextlib import contextmanager
from functools import lru_cache
from pathlib import Path
import xml.etree.ElementTree as ET
from xml.parsers.expat import ExpatError

import bpy
from bpy.props import EnumProperty, FloatProperty, PointerProperty, StringProperty
from bpy.types import Operator, PropertyGroup
from mathutils import Matrix, Vector

from . import item_workspace, studio_xml as xml


KINDS = (
    ("SPIN", "Spin", "Continuously rotate the part around the pivot's axis"),
    ("SLIDE", "Slide", "Move the part along the pivot's axis using an item property"),
)


def editable_attachments(item):
    return [obj for obj in item_workspace.attachments(item)
            if obj.type == "EMPTY" and obj.get("b3d_attachment_source") == "Blender"]


def active_attachment(context, item):
    editable = editable_attachments(item)
    active = context.view_layer.objects.active
    if active in editable:
        return active
    return editable[0] if len(editable) == 1 else None


def endpoint_poll(owner, obj):
    attachment = owner.id_data
    return (obj != attachment and obj.type in {"MESH", "EMPTY", "ARMATURE"} and not obj.get("b3d_reference")
            and any(obj.name in collection.all_objects for collection in attachment.users_collection))


def source_search(settings, context, query):
    if not context or not item_workspace.open_workspace(context.scene):
        return []
    return [f"{component}.{name}" for component, members in xml.component_context(*xml.project_context(context))[1].items()
            for name, meta in members.items() if meta.get("runtime") and meta["type"] in xml.language.SCALARS
            and query.casefold() in f"{component}.{name}".casefold()]


_suspended = 0


@contextmanager
def suspended():
    """Hold automatic syncing while several settings are filled in at once."""
    global _suspended
    _suspended += 1
    try:
        yield
    finally:
        _suspended -= 1


def on_change(settings, context):
    if not _suspended:
        sync(context, settings.id_data)


class AttachmentSettings(PropertyGroup):
    part0: PointerProperty(name="Mounted On", type=bpy.types.Object, poll=endpoint_poll, update=on_change,
                           description="What the moving part rides on. Usually the item's main body")
    bone0: StringProperty(name="Mounted On Bone", update=on_change)
    part1: PointerProperty(name="Moves", type=bpy.types.Object, poll=endpoint_poll, update=on_change,
                           description="The mesh that spins or slides")
    bone1: StringProperty(name="Moves Bone", update=on_change)
    kind: EnumProperty(name="Motion", items=(("NONE", "Fixed", "Attached to its mount without moving"), *KINDS), update=on_change)
    axis: EnumProperty(name="Axis", items=[(axis, axis.upper(), "") for axis in "xyz"], default="z", update=on_change)
    source: StringProperty(name="Driven By", search=source_search, search_options={"SUGGESTION"}, update=on_change)
    rpm: FloatProperty(name="RPM", default=60, soft_min=-600, soft_max=600, update=on_change)
    rpm_per_unit: FloatProperty(name="RPM per Unit", default=1, soft_min=-60, soft_max=60, update=on_change)
    travel: FloatProperty(name="Metres per Unit", default=0.1, precision=4, update=on_change)
    driven: PointerProperty(type=bpy.types.Object)


@lru_cache(maxsize=1)
def constraint_catalog():
    path = Path(__file__).with_name("constraint_catalog.json")
    return json.loads(path.read_text("utf-8")) if path.is_file() else {}


def draw_catalog(layout, item):
    catalog = constraint_catalog()
    if not catalog:
        return
    header, body = layout.panel("constraint_catalog", default_closed=True)
    header.label(text="Constraint Catalog")
    if body is None:
        return
    from . import item_profiles, studio

    available = {"SpinConstraint", "SliderConstraint"}
    if item.identifier in studio.HATCH_PREFABS:
        available.add("FollowConstraint")
    if item.identifier not in studio.HATCH_PREFABS:
        available.add("TwoBoneIKConstraint")
    for index, (group, entries) in enumerate(catalog.items()):
        title, rows = body.panel(f"constraint_catalog_{index}", default_closed=True)
        title.label(text=group)
        if rows is not None:
            for name, _ in entries:
                row = rows.row()
                row.label(text=name)
                row.label(text="Available" if name in available else "Design only")


def generated_draft(source, key, rules=()):
    start, end = f"  <!-- b3d-attachment:{key} -->\n", f"  <!-- /b3d-attachment:{key} -->\n"
    block = re.compile(re.escape(start) + r".*?" + re.escape(end), re.S)
    source = block.sub("", source)
    if not rules:
        return source
    payload = []
    for node in rules:
        ET.indent(node, space="  ", level=1)
        payload.append("  " + ET.tostring(node, encoding="unicode") + "\n")
    block = start + "".join(payload) + end
    closing = re.search(r"</ItemBehavior\s*>(?=(?:\s+|<!--.*?-->|<\?.*?\?>)*\Z)", source, re.S)
    if closing:
        index = closing.start()
        return source[:index] + block + source[index:]
    compact = re.match(r"(?:\s+|<!--.*?-->|<\?.*?\?>)*<ItemBehavior\b[^>]*?(?P<end>/\s*>)", source, re.S)
    if compact:
        return source[:compact.start("end")] + ">\n" + block + "</ItemBehavior>" + source[compact.end():]
    raise ValueError("Close the ItemBehavior root before applying the attachment.")


def strip_motor_clip(source, clip_id):
    """Remove a Clip and the Bind/On rules that drive it from Behavior XML text."""
    key = re.escape(clip_id)
    source = re.sub(r'[ \t]*<Clip\b(?=[^>]*\bid\s*=\s*["\']' + key + r'["\'])[^>]*>.*?</Clip\s*>\n?', "", source, flags=re.S)
    return re.sub(r'[ \t]*<(?:Bind|On)\b(?=[^>]*(?:\btarget\s*=\s*["\']clip:|\bclip\s*=\s*["\'])'
                  + key + r'["\'])[^>]*/>\n?', "", source, flags=re.S)


def attach_at_world(obj, parent, matrix, bone=""):
    obj.parent = parent
    obj.parent_type = "BONE" if bone else "OBJECT"
    obj.parent_bone = bone
    obj.matrix_parent_inverse = Matrix.Identity(4)
    # Assign world space after Blender has evaluated the new parent.
    bpy.context.view_layer.update()
    obj.matrix_world = matrix


def release_driven(context, attachment):
    settings = attachment.b3d_attachment_settings
    driven = settings.driven
    if driven and driven.parent == attachment:
        matrix = driven.matrix_world.copy()
        attach_at_world(driven, attachment.parent, matrix, attachment.parent_bone)
    settings.driven = None
    context.view_layer.update()


def validate_endpoints(item, attachment, require_rigid):
    settings = attachment.b3d_attachment_settings
    base, driven = settings.part0, settings.part1
    bone0 = settings.bone0 if base and base.type == "ARMATURE" else ""
    bone1 = settings.bone1 if driven and driven.type == "ARMATURE" else ""
    for part, bone in ((base, bone0), (driven, bone1)):
        if not part or part.name not in item.collection.all_objects or not endpoint_poll(settings, part):
            raise ValueError("Choose both parts from the active item project.")
        if bone and bone not in part.pose.bones:
            raise ValueError(f"Choose an existing bone on {part.name}.")
    distinct_bones = bone0 and bone1 and bone0 != bone1
    if ((base == driven and not distinct_bones) or base in driven.children_recursive
            or base in attachment.children_recursive):
        raise ValueError("Part 0 must be outside the moving part and attachment hierarchies.")
    if require_rigid and (driven.type == "ARMATURE"
                          or not any(node.type == "MESH" for node in (driven, *driven.children_recursive))):
        raise ValueError("This visual constraint requires Part 1 to be a rigid mesh or an Empty with mesh children.")
    return bone0, bone1


def compile_rules(attachment, key):
    settings = attachment.b3d_attachment_settings
    target = "attachment:" + attachment["b3d_attachment_id"]
    source = settings.source.strip()
    if settings.kind == "SLIDE":
        if not source:
            raise ValueError("Choose a source for the slider.")
        return [ET.Element("Bind", source=source, target=target, channel="position." + settings.axis,
                           factor=f"{settings.travel:.9g}")]
    if settings.kind != "SPIN":
        return []
    rpm = settings.rpm_per_unit if source else settings.rpm
    if not rpm or (not source and abs(rpm) < 6):
        raise ValueError("Enter a nonzero speed. A fixed-speed motor needs at least 6 RPM.")
    clip_id = "motor_" + key
    clip = ET.Element("Clip", id=clip_id, target=target, channel="rotation." + settings.axis)
    ET.SubElement(clip, "Key", time="0", value="0")
    ET.SubElement(clip, "Key", time=f"{(1 if source else 60 / abs(rpm)):.9g}", value=f"{math.copysign(math.tau, rpm):.9g}")
    if not source:
        return [clip]
    bind = ET.Element("Bind", source=source, target="clip:" + clip_id, channel="speed", factor=f"{abs(rpm) / 60:.9g}")
    return [clip, bind]


APPLY_ERRORS = (OSError, RuntimeError, ValueError, ET.ParseError, ExpatError)


def apply_attachment(context, item, attachment, align=False):
    """Parent the parts through the attachment and write its rules into the Behavior XML.

    Returns the ids of older direct motor clips this attachment replaced."""
    settings = attachment.b3d_attachment_settings
    bone0, bone1 = validate_endpoints(item, attachment, settings.kind != "NONE")
    key = attachment.get("b3d_constraint_key") or uuid.uuid4().hex
    rules = compile_rules(attachment, key)
    text = xml.text_for(context, "BEHAVIOR")
    replaced = []
    if rules or (text and attachment.get("b3d_constraint_key") and "b3d-attachment:" + key in text.as_string()):
        text = text or xml.open_document(context, "BEHAVIOR")
        source = text.as_string()
        root = ET.fromstring(source)
        if root.tag != "ItemBehavior":
            raise ValueError("This draft is missing its ItemBehavior root.")
        updated = generated_draft(source, key, rules)
        types, components, targets, _ = xml.environment(context)
        if rules and settings.kind == "SPIN":
            # An older direct motor on the moving part spins it about its own origin. This motor replaces it.
            legacy_target = "part:" + settings.part1.get("b3d_behavior_part", settings.part1.name)
            for node in root.findall("Clip"):
                if node.get("target") == legacy_target and node.get("id", "").startswith("motor_"):
                    updated = strip_motor_clip(updated, node.get("id"))
                    replaced.append(node.get("id"))
        problems = xml.language.lint(updated, "BEHAVIOR", item.identifier, types, components, targets)
        if error := next((msg for _, level, msg in problems if level == "ERROR"), None):
            raise ValueError(error)
    else:
        text = None

    xml.stop_preview()
    context.view_layer.update()
    pivot = attachment.matrix_world.copy()
    if align:
        rotation = settings.part1.matrix_world.to_quaternion()
        if bone1:
            rotation @= settings.part1.pose.bones[bone1].matrix.to_quaternion()
        pivot = Matrix.LocRotScale(pivot.translation, rotation, pivot.to_scale())
    if settings.driven != settings.part1:
        release_driven(context, attachment)
    driven = settings.part1
    driven_world = driven.matrix_world.copy()
    fixed_children = [(child, child.matrix_world.copy()) for child in attachment.children if child != driven]
    attach_at_world(attachment, settings.part0, pivot, bone0)
    context.view_layer.update()
    for child, matrix in fixed_children:
        child.matrix_world = matrix
    if driven.type != "ARMATURE":
        attach_at_world(driven, attachment, driven_world)
        settings.driven = driven
    attachment["b3d_constraint_key"] = key
    if text and updated != source:
        text.from_string(updated)
    return replaced


def sync(context, attachment):
    """Apply after every settings change, so the scene and the XML never drift apart."""
    item = item_workspace.open_workspace(context.scene) if context else None
    if not item or attachment not in editable_attachments(item):
        return
    with suspended():
        try:
            apply_attachment(context, item, attachment)
            attachment.pop("b3d_sync_error", None)
        except APPLY_ERRORS as error:
            attachment["b3d_sync_error"] = str(error)


def thinnest_axis(obj):
    """Guess a spin axis: the part's flattest local dimension (a fan's blades lie across it)."""
    if obj.type != "MESH" or not obj.bound_box:
        return "z"
    spans = [max(c[i] for c in obj.bound_box) - min(c[i] for c in obj.bound_box) for i in range(3)]
    return "xyz"[spans.index(min(spans))]


def part_centre(obj):
    if obj.type != "MESH" or not obj.bound_box:
        return obj.matrix_world.translation.copy()
    return obj.matrix_world @ (sum((Vector(c) for c in obj.bound_box), Vector()) / 8)


def mounted_on(item, part):
    parent = part.parent
    if parent is not None and not parent.get("b3d_attachment_id") and parent.name in item.collection.all_objects:
        return parent
    return item.root


def new_moving_part(context, item, part, location, rotation, kind="SPIN", axis=None):
    """Create a pivot Empty for part and attach it. Returns the Empty."""
    attachment = bpy.data.objects.new(f"{part.name} Pivot", None)
    item.collection.objects.link(attachment)
    attachment["b3d_attachment_id"] = attachment.name
    attachment["b3d_attachment_source"] = "Blender"
    attachment.empty_display_type = "ARROWS"
    attachment.empty_display_size = 0.08
    attachment.show_in_front = True
    attachment.show_name = True
    attachment.matrix_world = Matrix.LocRotScale(location, rotation, None)
    with suspended():
        settings = attachment.b3d_attachment_settings
        settings.part0 = mounted_on(item, part)
        settings.part1 = part
        settings.kind = kind
        settings.axis = axis or thinnest_axis(part)
    return attachment


class B3D_OT_make_moving_part(Operator):
    bl_idname = "b3d.make_moving_part"
    bl_label = "Make Selected Move"
    bl_description = "Spin the selected mesh around a pivot at its centre. Drag the pivot or snap it to the 3D cursor afterwards"
    bl_options = {"UNDO"}

    @classmethod
    def poll(cls, context):
        item = item_workspace.open_workspace(context.scene)
        obj = context.view_layer.objects.active
        return (item is not None and obj is not None and obj.mode == "OBJECT" and obj.type in {"MESH", "EMPTY"}
                and not obj.get("b3d_reference") and not obj.get("b3d_attachment_id")
                and obj.name in item.collection.all_objects)

    def execute(self, context):
        item = item_workspace.open_workspace(context.scene)
        part = context.view_layer.objects.active
        if any(a.b3d_attachment_settings.part1 == part for a in editable_attachments(item)):
            self.report({"ERROR"}, f"{part.name} already moves. Select it in the list to edit it.")
            return {"CANCELLED"}
        attachment = new_moving_part(context, item, part, part_centre(part), part.matrix_world.to_quaternion())
        sync(context, attachment)
        item_workspace.select_only(context, [attachment])
        if error := attachment.get("b3d_sync_error"):
            self.report({"WARNING"}, error)
        return {"FINISHED"}


class B3D_OT_snap_attachment_pivot(Operator):
    bl_idname = "b3d.snap_attachment_pivot"
    bl_label = "Snap Pivot"
    bl_description = "Move the pivot without moving the part"
    bl_options = {"UNDO"}

    TARGETS = (("CURSOR", "3D Cursor", "Move the pivot to the 3D cursor without moving the part"),
               ("CENTRE", "Part Centre", "Move the pivot to the centre of the moving part's bounds"),
               ("AXES", "Part Axes", "Turn the pivot to match the moving part's own axes"))
    object_name: StringProperty()
    target: EnumProperty(items=TARGETS)

    @classmethod
    def description(cls, context, properties):
        return next((d for k, _, d in cls.TARGETS if k == properties.target), "")

    def execute(self, context):
        attachment = bpy.data.objects.get(self.object_name)
        if attachment is None:
            return {"CANCELLED"}
        settings = attachment.b3d_attachment_settings
        if self.target != "CURSOR" and settings.part1 is None:
            self.report({"ERROR"}, "Choose the part that moves first.")
            return {"CANCELLED"}
        xml.stop_preview()
        context.view_layer.update()
        current = attachment.matrix_world
        location, rotation = current.translation.copy(), current.to_quaternion()
        if self.target == "CURSOR":
            location = context.scene.cursor.location.copy()
        elif self.target == "CENTRE":
            location = part_centre(settings.part1)
        else:
            rotation = settings.part1.matrix_world.to_quaternion()
        children = [(child, child.matrix_world.copy()) for child in attachment.children]
        attachment.matrix_world = Matrix.LocRotScale(location, rotation, current.to_scale())
        context.view_layer.update()
        for child, matrix in children:
            child.matrix_world = matrix
        return {"FINISHED"}


class B3D_OT_convert_motor_clip(Operator):
    bl_idname = "b3d.convert_motor_clip"
    bl_label = "Convert to Moving Part"
    bl_description = "Replace this direct motor with a moving part whose pivot you can place"
    bl_options = {"UNDO"}

    clip_id: StringProperty()

    def execute(self, context):
        item = item_workspace.open_workspace(context.scene)
        text = xml.text_for(context, "BEHAVIOR")
        if not item or not text:
            return {"CANCELLED"}
        try:
            root = ET.fromstring(text.as_string())
        except (ET.ParseError, ExpatError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        clip = next((node for node in root.findall("Clip") if node.get("id") == self.clip_id), None)
        if clip is None or not clip.get("target", "").startswith("part:"):
            return {"CANCELLED"}
        name = clip.get("target")[5:]
        part = next((obj for obj in item.collection.all_objects
                     if obj.get("b3d_behavior_part", obj.name) == name), None)
        keys = clip.findall("Key")
        channel = clip.get("channel", "")
        if part is None or not channel.startswith("rotation.") or len(keys) < 2:
            self.report({"ERROR"}, f"Can't convert {self.clip_id}: its part or keys aren't a simple spin.")
            return {"CANCELLED"}
        period = float(keys[-1].get("time", 1)) or 1
        turn = float(keys[-1].get("value", math.tau)) - float(keys[0].get("value", 0))
        revolutions_per_second = turn / math.tau / period
        bind = next((node for node in root.findall("Bind")
                     if node.get("target") == "clip:" + self.clip_id and node.get("channel") == "speed"), None)
        world = part.matrix_world
        attachment = new_moving_part(context, item, part, world.translation.copy(), world.to_quaternion(),
                                     axis=channel[-1])
        with suspended():
            settings = attachment.b3d_attachment_settings
            if bind is not None:
                settings.source = bind.get("source", "")
                settings.rpm_per_unit = revolutions_per_second * 60 * float(bind.get("factor", 1))
            else:
                settings.rpm = revolutions_per_second * 60
        sync(context, attachment)
        if error := attachment.get("b3d_sync_error"):
            self.report({"ERROR"}, error)
        item_workspace.select_only(context, [attachment])
        return {"FINISHED"}


class B3D_OT_attachment_constraint(Operator):
    bl_idname = "b3d.attachment_constraint"
    bl_label = "Apply Attachment"
    bl_description = "Write this moving part to the Behavior XML"
    bl_options = {"UNDO"}

    object_name: StringProperty()
    action: EnumProperty(items=(("APPLY", "Apply", ""), ("ALIGN", "Align Pivot to Part 1", ""),
                                ("DELETE", "Delete Attachment", "")), default="APPLY")

    def invoke(self, context, event):
        if self.action == "DELETE":
            return context.window_manager.invoke_confirm(self, event)
        return self.execute(context)

    def execute(self, context):
        item = item_workspace.open_workspace(context.scene)
        attachment = bpy.data.objects.get(self.object_name)
        if not item or attachment not in editable_attachments(item):
            return {"CANCELLED"}
        settings = attachment.b3d_attachment_settings
        try:
            if self.action == "DELETE":
                xml.stop_preview()
                key = attachment.get("b3d_constraint_key")
                if key:
                    for text in bpy.data.texts:
                        if text.get("b3d_xml_key"):
                            source = text.as_string()
                            updated = generated_draft(source, key)
                            if updated != source:
                                text.from_string(updated)
                context.view_layer.update()
                for child in list(attachment.children):
                    attach_at_world(child, attachment.parent, child.matrix_world.copy(), attachment.parent_bone)
                bpy.data.objects.remove(attachment, do_unlink=True)
                return {"FINISHED"}

            replaced = apply_attachment(context, item, attachment, align=self.action == "ALIGN")
            attachment.pop("b3d_sync_error", None)
            if replaced:
                self.report({"INFO"}, f"Replaced the older direct motor ({', '.join(replaced)}) with this attachment's spin.")
        except APPLY_ERRORS as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


class B3D_OT_remove_motor_clip(Operator):
    bl_idname = "b3d.remove_motor_clip"
    bl_label = "Remove Direct Motor Clip"
    bl_description = "Delete this old motor clip and its speed binding from the Behavior XML"
    bl_options = {"UNDO"}

    clip_id: StringProperty()

    def invoke(self, context, event):
        return context.window_manager.invoke_confirm(self, event)

    def execute(self, context):
        text = xml.text_for(context, "BEHAVIOR")
        if not text:
            return {"CANCELLED"}
        xml.stop_preview()
        source = text.as_string()
        try:
            root = ET.fromstring(source)
        except (ValueError, ET.ParseError, ExpatError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        if not any(node.get("id") == self.clip_id for node in root.findall("Clip")):
            return {"CANCELLED"}
        text.from_string(strip_motor_clip(source, self.clip_id))
        return {"FINISHED"}


class B3D_OT_use_attachment_source(Operator):
    bl_idname = "b3d.use_attachment_source"
    bl_label = "Use as Constraint Input"
    bl_options = {"UNDO"}

    source: StringProperty()

    @classmethod
    def description(cls, context, properties):
        if "." not in properties.source or not item_workspace.open_workspace(context.scene):
            return "Use this game property as the attachment's constraint input"
        component, member = properties.source.split(".", 1)
        meta = xml.component_context(*xml.project_context(context))[1].get(component, {}).get(member, {})
        return meta.get("description") or f"Use {properties.source} as the attachment's constraint input"

    def execute(self, context):
        item = item_workspace.open_workspace(context.scene)
        attachment = active_attachment(context, item) if item else None
        if not attachment:
            self.report({"ERROR"}, "Select an authored attachment first.")
            return {"CANCELLED"}
        attachment.b3d_attachment_settings.source = self.source
        context.scene.b3d_navigation.workspace = "CONSTRAINTS"
        return {"FINISHED"}


MOTION_LABELS = {"SPIN": "Spin", "SLIDE": "Slide", "NONE": "Fixed"}


def summary(attachment):
    settings = attachment.b3d_attachment_settings
    part = settings.part1.name if settings.part1 else attachment.name
    bits = [part, f"{MOTION_LABELS[settings.kind]} {settings.axis.upper()}" if settings.kind != "NONE" else "Fixed"]
    if settings.kind != "NONE" and settings.source:
        bits.append(settings.source.split(".", 1)[-1])
    return " · ".join(bits)


def draw_moving_part(box, context, attachment):
    settings = attachment.b3d_attachment_settings
    col = box.column()
    col.prop(settings, "part1")
    if settings.part1 and settings.part1.type == "ARMATURE":
        col.prop_search(settings, "bone1", settings.part1.data, "bones", text="Bone")
    col.row().prop(settings, "kind", expand=True)

    pivot = col.box()
    pivot.label(text=f"Pivot · {attachment.name}", icon="PIVOT_CURSOR")
    row = pivot.row(align=True)
    for target, label, icon in (("CURSOR", "To 3D Cursor", "CURSOR"), ("CENTRE", "To Part Centre", "PIVOT_BOUNDBOX"),
                                ("AXES", "Match Part Axes", "ORIENTATION_LOCAL")):
        button = row.operator("b3d.snap_attachment_pivot", text=label, icon=icon)
        button.object_name, button.target = attachment.name, target
    pivot.prop(context.scene.tool_settings, "use_transform_skip_children", text="Drag Pivot Without the Part")

    if settings.kind != "NONE":
        col.row().prop(settings, "axis", expand=True)
        col.prop(settings, "source", text="Speed From" if settings.kind == "SPIN" else "Position From")
        if settings.kind == "SPIN":
            col.prop(settings, "rpm_per_unit" if settings.source else "rpm")
        else:
            col.prop(settings, "travel")

    error = attachment.get("b3d_sync_error")
    key = attachment.get("b3d_constraint_key")
    text = xml.text_for(context, "BEHAVIOR")
    if error:
        status = col.row()
        status.alert = True
        status.label(text=error, icon="ERROR")
    elif settings.kind == "NONE":
        col.label(text="Attached, not moving", icon="CHECKMARK")
    elif key and text and "b3d-attachment:" + key in text.as_string():
        col.label(text="Saved to Behavior XML", icon="CHECKMARK")
    else:
        col.label(text="Not in Behavior XML yet", icon="ERROR")
        col.operator("b3d.attachment_constraint", text="Save to Behavior XML").object_name = attachment.name

    header, advanced = col.panel("moving_part_advanced", default_closed=True)
    header.label(text="Advanced")
    if advanced is not None:
        advanced.prop(settings, "part0")
        if settings.part0 and settings.part0.type == "ARMATURE":
            advanced.prop_search(settings, "bone0", settings.part0.data, "bones", text="Bone")
        advanced.label(text="Change only when this part rides on another moving part.")


def draw(layout, context, item):
    layout.prop(context.scene.b3d, "mod_name", text="Output Mod")
    box = layout.box()
    box.label(text="Moving Parts", icon="EMPTY_ARROWS")
    box.operator("b3d.make_moving_part", icon="ADD")
    editable = editable_attachments(item)
    active = active_attachment(context, item)
    for obj in editable:
        row = box.row(align=True)
        row.alert = bool(obj.get("b3d_sync_error"))
        row.operator("b3d.select_item_attachment", text=summary(obj), depress=obj == active).object_name = obj.name
        button = row.operator("b3d.attachment_constraint", text="", icon="TRASH")
        button.object_name, button.action = obj.name, "DELETE"
    if active:
        draw_moving_part(box, context, active)
    elif editable:
        box.label(text="Select a moving part to edit it.")
    else:
        box.label(text="Select the mesh that should move, then click above.", icon="INFO")
    # Hand grips and elbow poles are listed under Hand Grips.
    imported = [obj for obj in item_workspace.attachments(item) if obj not in editable and not obj.hide_get()
                and obj.get("b3d_attachment_source") != "Companion"]
    if imported:
        header, body = layout.panel("imported_anchors", default_closed=True)
        header.label(text="Imported Anchors")
        if body is not None:
            for obj in imported:
                body.operator("b3d.select_item_attachment", text=obj.name, icon="EMPTY_ARROWS").object_name = obj.name
    text = xml.text_for(context, "BEHAVIOR")
    if text:
        try:
            root = ET.fromstring(text.as_string())
            legacy = [clip for clip in root.findall("Clip") if clip.get("id", "").startswith("motor_")
                      and not clip.get("target", "").startswith("attachment:")]
            if legacy:
                existing = layout.box()
                existing.label(text="Old Motors (spin around the part's origin)", icon="ERROR")
                for clip in legacy:
                    row = existing.row(align=True)
                    row.label(text=clip.get("target"))
                    row.operator("b3d.convert_motor_clip", text="Convert", icon="FILE_REFRESH").clip_id = clip.get("id")
                    row.operator("b3d.remove_motor_clip", text="", icon="TRASH").clip_id = clip.get("id")
        except ET.ParseError:
            pass
        layout.operator("b3d.xml_open", text="Open Behavior XML", icon="TEXT").kind = "BEHAVIOR"
        xml.draw_behavior_actions(layout, context, text)
    draw_catalog(layout, item)


CLASSES = (AttachmentSettings, B3D_OT_attachment_constraint, B3D_OT_remove_motor_clip, B3D_OT_use_attachment_source,
           B3D_OT_make_moving_part, B3D_OT_snap_attachment_pivot, B3D_OT_convert_motor_clip)


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Object.b3d_attachment_settings = PointerProperty(type=AttachmentSettings)


def unregister():
    del bpy.types.Object.b3d_attachment_settings
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
