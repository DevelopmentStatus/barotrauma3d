"""Inspect and author Blender objects and pose bones independently of the game presets."""

import bpy
from bpy.props import EnumProperty, IntProperty, StringProperty
from bpy.types import Operator, Panel
from mathutils import Matrix

CONSTRAINT_TYPES = [
    ("COPY_TRANSFORMS", "Copy Transforms", "Follow another object or bone"),
    ("COPY_LOCATION", "Copy Location", "Follow a target’s position"),
    ("COPY_ROTATION", "Copy Rotation", "Follow a target’s orientation"),
    ("TRACK_TO", "Track To", "Point an axis at a target"),
    ("LIMIT_LOCATION", "Limit Location", "Constrain motion to selected ranges"),
    ("LIMIT_ROTATION", "Limit Rotation", "Constrain rotation to selected ranges"),
    ("IK", "Inverse Kinematics", "Solve the active pose bone and its parent toward a target"),
]


def owner(context):
    obj = context.object if context is not None else None
    if obj is not None and obj.mode == "POSE":
        return context.active_pose_bone
    return obj if obj is not None and obj.mode == "OBJECT" else None


def rotation_property(target):
    if target.rotation_mode == "QUATERNION":
        return "rotation_quaternion"
    if target.rotation_mode == "AXIS_ANGLE":
        return "rotation_axis_angle"
    return "rotation_euler"


def constraint_types(_operator, context):
    return CONSTRAINT_TYPES if isinstance(owner(context), bpy.types.PoseBone) else CONSTRAINT_TYPES[:-1]


class B3D_OT_create_attachment(Operator):
    bl_idname = "b3d.create_attachment"
    bl_label = "Create Attachment"
    bl_description = "Create a named Empty on the active object or pose bone"
    bl_options = {"REGISTER", "UNDO"}

    name: StringProperty(name="Name", default="Attachment")
    placement: EnumProperty(name="Place At", items=[
        ("PIVOT", "Selection Pivot", "Use the active object or pose bone frame"),
        ("CURSOR", "3D Cursor", "Use the cursor position and orientation"),
    ])

    @classmethod
    def poll(cls, context):
        return isinstance(owner(context), (bpy.types.Object, bpy.types.PoseBone))

    def invoke(self, context, event):
        return context.window_manager.invoke_props_dialog(self)

    def execute(self, context):
        source = owner(context)
        obj = context.object
        bone = source if isinstance(source, bpy.types.PoseBone) else None
        from . import studio_attachments

        with studio_attachments.suspended():
            result = self.create(context, source, obj, bone)
        if result == {"FINISHED"} and bone is None:
            studio_attachments.sync(context, context.view_layer.objects.active)
        return result

    def create(self, context, source, obj, bone):
        attachment = bpy.data.objects.new(self.name.strip() or "Attachment", None)
        from .item_workspace import open_workspace

        item = open_workspace(context.scene)
        if item and obj.name not in item.collection.all_objects:
            bpy.data.objects.remove(attachment)
            self.report({"ERROR"}, "Select an object in the active item project.")
            return {"CANCELLED"}
        (item.collection if item else context.collection or context.scene.collection).objects.link(attachment)
        if item:
            attachment["b3d_attachment_id"] = attachment.name
            attachment["b3d_attachment_source"] = "Blender"
            attachment.show_name = True
            settings = attachment.b3d_attachment_settings
            if obj.type == "MESH" and not obj.get("b3d_reference"):
                settings.part0 = obj.parent or item.root
                settings.part1 = obj
            else:
                settings.part0 = obj
                settings.bone0 = bone.name if bone else ""
        attachment.empty_display_type = "ARROWS"
        attachment.empty_display_size = 0.08
        attachment.show_in_front = True
        attachment.parent = obj
        if bone is not None:
            attachment.parent_type = "BONE"
            attachment.parent_bone = bone.name
        target = context.scene.cursor.matrix.copy() if self.placement == "CURSOR" else obj.matrix_world.copy()
        if self.placement == "PIVOT" and bone is not None:
            target @= bone.matrix
        attachment.matrix_parent_inverse = Matrix.Identity(4)
        attachment.matrix_world = target
        if bone is None:
            obj.select_set(False)
            attachment.select_set(True)
            context.view_layer.objects.active = attachment
        return {"FINISHED"}


class B3D_OT_add_object_constraint(Operator):
    bl_idname = "b3d.add_object_constraint"
    bl_label = "Add Blender Constraint"
    bl_description = "Add a Blender constraint of this type to the active object or bone"
    bl_options = {"INTERNAL", "UNDO"}

    kind: EnumProperty(name="Type", items=constraint_types)

    @classmethod
    def poll(cls, context):
        return owner(context) is not None

    def execute(self, context):
        target = owner(context)
        if self.kind == "IK" and not isinstance(target, bpy.types.PoseBone):
            self.report({"ERROR"}, "Select a bone in Pose Mode to add IK.")
            return {"CANCELLED"}
        constraint = target.constraints.new(self.kind)
        constraint.show_expanded = True
        if self.kind == "IK":
            constraint.chain_count = 2
        return {"FINISHED"}


class B3D_OT_remove_object_constraint(Operator):
    bl_idname = "b3d.remove_object_constraint"
    bl_label = "Remove Blender Constraint"
    bl_description = "Remove this Blender constraint"
    bl_options = {"INTERNAL", "UNDO"}

    index: IntProperty()

    @classmethod
    def poll(cls, context):
        return owner(context) is not None

    def execute(self, context):
        constraints = owner(context).constraints
        if not 0 <= self.index < len(constraints):
            return {"CANCELLED"}
        constraints.remove(constraints[self.index])
        return {"FINISHED"}


class B3D_OT_insert_target_key(Operator):
    bl_idname = "b3d.insert_target_key"
    bl_label = "Insert Keyframe"
    bl_description = "Key the active object's or bone's transform at the current frame"
    bl_options = {"REGISTER", "UNDO"}

    channel: EnumProperty(options={"ENUM_FLAG"}, default={"LOCATION", "ROTATION", "SCALE"}, items=[
        ("LOCATION", "Location", "Keyframe local position", 1),
        ("ROTATION", "Rotation", "Keyframe local orientation", 2),
        ("SCALE", "Scale", "Keyframe local scale", 4),
    ])

    @classmethod
    def poll(cls, context):
        return owner(context) is not None

    def execute(self, context):
        from . import studio_item_preview
        from .item_workspace import action_curves, companion_strum, open_workspace, track_native_action

        if not self.channel:
            self.report({"ERROR"}, "Choose at least one channel to key.")
            return {"CANCELLED"}
        target = owner(context)
        frame = context.scene.frame_current_final
        # While the character preview runs, the item's own transform is its held motion.
        view = studio_item_preview.motion_view(target)
        if view is not None:
            studio_item_preview.key_motion(context.scene, view, self.channel, frame)
            return {"FINISHED"}
        item = open_workspace(context.scene)
        strum = companion_strum(item, target)
        if strum and self.channel != {"LOCATION"}:
            self.report({"ERROR"}, "The strum clip keys only the attachment’s local Z position.")
            return {"CANCELLED"}
        for channel in ("LOCATION", "ROTATION", "SCALE"):
            if channel not in self.channel:
                continue
            field = rotation_property(target) if channel == "ROTATION" else channel.lower()
            if not target.keyframe_insert(data_path=field, index=2 if strum else -1, frame=frame):
                self.report({"ERROR"}, "Blender could not insert the keyframe.")
                return {"CANCELLED"}
        if strum:
            animation = target.animation_data
            for curve in action_curves(animation.action, getattr(animation, "action_slot", None)):
                if curve.data_path == "location" and curve.array_index == 2:
                    for key in curve.keyframe_points:
                        if abs(key.co.x - frame) < 1e-5:
                            key.interpolation = "LINEAR"
        if item and context.object.name in item.collection.all_objects:
            track_native_action(item, context.object)
        return {"FINISHED"}


def draw_properties(layout, context, *, studio=True):
    target = owner(context)
    if target is None:
        layout.label(text="Select an object or pose bone.", icon="INFO")
        return
    layout.operator(B3D_OT_create_attachment.bl_idname, icon="EMPTY_ARROWS")
    if studio:
        layout.operator("b3d.studio_navigate", text="Edit Game Constraints", icon="CONSTRAINT").destination = "CONSTRAINTS"


def draw_item_properties(layout, context, item):
    from . import studio_attachments, studio_xml as xml

    layout.operator("b3d.xml_open", text="Open Item Definition", icon="TEXT").kind = "ITEM"
    data, signature, identifier, draft = xml.project_context(context)
    types, components, _ = xml.component_context(data, signature, identifier, draft)
    node = xml.language.effective(data, identifier)
    if draft:
        try:
            root, _ = xml.language.parse(draft)
            authored = next((n for n in root.iter() if n.tag.lower() == "item"
                             and n.get("identifier", "").casefold() == identifier), None)
            node = xml.language.effective(data, identifier, authored)
        except (ValueError, xml.ET.ParseError, xml.ExpatError):
            pass
    attachment = studio_attachments.active_attachment(context, item)
    if node is not None and node.attrib:
        header, attributes = layout.panel("item_prefab_attributes", default_closed=True)
        header.label(text="Item Attributes")
        if attributes is not None:
            for name, value in sorted(node.attrib.items()):
                attributes.label(text=f"{name}  ·  {value}")
    for component, members in sorted(components.items()):
        header, body = layout.panel(f"item_property_{component}", default_closed=False)
        header.label(text=component)
        if body is None:
            continue
        instance = next((child for child in node.iter() if child.tag.casefold() == component.casefold()), None) if node is not None else None
        values = {name.casefold(): value for name, value in instance.attrib.items()} if instance is not None else {}
        declared = types.get(component, {}).get("members", {})
        for title, names in (
            ("Runtime Inputs", [name for name, meta in members.items() if meta.get("runtime") and meta["type"] in xml.language.SCALARS]),
            ("Prefab Settings", [name for name, meta in members.items() if meta["xml"] and name in declared]),
            ("Events", ([] if component == "Wiring" else ["Used"]) + [name for name, meta in members.items() if meta["type"] == "signal"]),
        ):
            if not names:
                continue
            box = body.box()
            box.label(text=title)
            for name in sorted(names):
                row = box.row()
                row.label(text=name)
                if title == "Runtime Inputs" and attachment:
                    button = row.operator("b3d.use_attachment_source", text="", icon="LINKED")
                    button.source = f"{component}.{name}"
                if title == "Runtime Inputs" and xml.active and xml.active["scene"] == context.scene:
                    control = context.scene.b3d_xml.inputs.get(f"{component}.{name}")
                    if control is not None:
                        row.prop(control, "enabled" if control.is_boolean else "value", text="Preview")
                if title == "Prefab Settings":
                    value = values.get(name.casefold(), members[name].get("default"))
                    if value is not None:
                        row.label(text=str(value) or '""')
        other = [name for name, meta in members.items()
                 if (name not in declared and meta["xml"])
                 or (not meta.get("runtime") and not meta["xml"])]
        if other:
            header, extra = body.panel(f"item_other_property_{component}", default_closed=True)
            header.label(text="Inherited settings and other members")
            if extra:
                for name in sorted(other):
                    meta = members[name]
                    value = values.get(name.casefold(), meta.get("default")) if meta["xml"] else meta["type"]
                    extra.label(text=f"{name}  ·  {value}" if value is not None else name)


def draw_animation(layout, context, nav):
    from .item_workspace import companion_strum, open_workspace

    target = owner(context)
    if target is None:
        layout.label(text="Select an object or pose bone.", icon="INFO")
        return
    from . import studio_item_preview

    layout.label(text=target.name, icon="ACTION")
    if companion_strum(open_workspace(context.scene), target):
        layout.operator(B3D_OT_insert_target_key.bl_idname, icon="KEY_HLT").channel = {"LOCATION"}
        return
    layout.row(align=True).prop(nav, "key_channel", expand=True)
    layout.operator(B3D_OT_insert_target_key.bl_idname, icon="KEY_HLT").channel = nav.key_channel
    view = studio_item_preview.motion_view(target)
    if view is not None:
        label = "First Person" if view == "firstPerson" else "Full Body"
        layout.label(text=f"Keys Item Motion · Held {label}", icon="INFO")
        if studio_item_preview.has_own_transform_keys(target):
            layout.label(text="The item has its own transform keys. They fight the motion.", icon="ERROR")
    layout.label(text="Edit keys in Blender’s Timeline.")


class B3D_PT_object_properties(Panel):
    bl_space_type = "PROPERTIES"
    bl_region_type = "WINDOW"
    bl_context = "object"
    bl_label = "Barotrauma Studio"
    bl_options = {"DEFAULT_CLOSED"}

    def draw(self, context):
        draw_properties(self.layout, context, studio=False)


CLASSES = (B3D_OT_create_attachment, B3D_OT_add_object_constraint, B3D_OT_remove_object_constraint,
           B3D_OT_insert_target_key, B3D_PT_object_properties)
