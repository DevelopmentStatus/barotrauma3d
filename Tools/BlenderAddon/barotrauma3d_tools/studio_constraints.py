"""Edit the item pose (hand grips, elbow poles, a looping grip clip) consumed by Classic Barotrauma 3D.

Every held item uses the same pose: each stock arm can be bound to one grip attachment under the item root.
Nothing here is specific to one item; item presets live in item_profiles.PRESETS and are applied only on request.
"""

import xml.etree.ElementTree as ET

import bpy
from bpy.props import BoolProperty, EnumProperty, FloatProperty, StringProperty
from bpy.types import Operator
from mathutils import Vector

from . import catalog, item_profiles, item_workspace
from .studio_package import glb_coordinates, xyz

HANDS = (
    ("l", "Left Hand", "LeftHandIK"),
    ("r", "Right Hand", "RightHandIK"),
)


def is_crate(state):
    return state.identifier.casefold() in item_profiles.CRATES


def load_pose(state):
    return ET.fromstring(state.pose_xml) if state.pose_xml else ET.Element("ItemPose", schemaVersion="1")


def store_pose(state, pose):
    has_grips = pose.find("TwoBoneIKConstraint") is not None
    state.pose_xml = ET.tostring(pose, encoding="unicode") if has_grips else ""


def binding(pose, hand):
    return next((node for node in pose.findall("TwoBoneIKConstraint") if node.get("chain") == f"character:arm_{hand}"), None)


def is_grip_target(state, obj, hand):
    return (obj is not None and obj.type == "EMPTY" and obj.parent == state.root
            and obj.name in state.collection.objects and obj.get("b3d_attachment_id")
            and obj != item_workspace.palm(state, "r" if hand == "l" else "l")
            and all(obj != item_workspace.arm_attachment(state, side, "pole") for side in ("l", "r")))


def release_grip(obj, key):
    if obj is not None:
        obj["b3d_attachment_source"] = "Blender"
        obj["b3d_attachment_id"] = f"{key}_unbound"


def drop_clip(state, pose, key):
    """Remove the looping clip when its grip goes away."""
    layer = pose.find("AnimationClipConstraint")
    if layer is not None and layer.get("target") == key:
        pose.remove(layer)
        for index in reversed(range(len(state.clips))):
            if state.clips[index].companion:
                state.clips.remove(index)


class B3D_OT_bind_game_grip(Operator):
    bl_idname = "b3d.bind_game_grip"
    bl_label = "Set Hand Grip"
    bl_description = "Bind this hand to the selected attachment Empty, or remove the hand's grip"
    bl_options = {"UNDO"}
    hand: EnumProperty(items=[(side, label, "") for side, label, _ in HANDS])
    use_default: BoolProperty(name="Remove", description="Remove this hand's grip and leave the hand to the game")

    def execute(self, context):
        state = item_workspace.open_workspace(context.scene)
        if state is None:
            return {"CANCELLED"}
        pose = load_pose(state)
        node = binding(pose, self.hand)
        old = item_workspace.palm(state, self.hand)
        key = node.get("goal")[5:] if node is not None else next(
            default for hand, _, default in HANDS if hand == self.hand)
        attachment = next((n for n in pose.findall("VirtualAttachment") if n.get("id") == key), None)
        if self.use_default:
            if node is None or attachment is None:
                return {"CANCELLED"}
            pole = node.get("pole", "")[5:]
            if pole:
                for n in pose.findall("VirtualAttachment"):
                    if n.get("id") == pole:
                        pose.remove(n)
                release_grip(item_workspace.arm_attachment(state, self.hand, "pole"), pole)
            pose.remove(node)
            pose.remove(attachment)
            drop_clip(state, pose, key)
            release_grip(old, key)
        else:
            target = context.object
            if not is_grip_target(state, target, self.hand):
                self.report({"ERROR"}, "Select a separate attachment Empty parented directly to the item root.")
                return {"CANCELLED"}
            if old is not target:
                release_grip(old, key)
            if node is None:
                ET.SubElement(pose, "TwoBoneIKConstraint", chain=f"character:arm_{self.hand}", goal=f"item:{key}")
            if attachment is None:
                attachment = ET.SubElement(pose, "VirtualAttachment", id=key, parent="ItemRoot")
            if old is not target:
                attachment.attrib.pop("rotation", None)
            local = target.matrix_parent_inverse @ target.matrix_basis
            attachment.set("position", xyz(glb_coordinates(local.translation)))
            target["b3d_attachment_id"] = key
            target["b3d_attachment_source"] = "Companion"
        store_pose(state, pose)
        return {"FINISHED"}


class B3D_OT_add_hand_grip(Operator):
    bl_idname = "b3d.add_hand_grip"
    bl_label = "Add Hand Grip"
    bl_description = "Create a grip Empty for this hand, starting at the game's handle, and bind it"
    bl_options = {"UNDO"}
    hand: EnumProperty(items=[(side, label, "") for side, label, _ in HANDS])

    def execute(self, context):
        state = item_workspace.open_workspace(context.scene)
        if state is None:
            return {"CANCELLED"}
        pose = load_pose(state)
        if binding(pose, self.hand) is not None:
            return {"CANCELLED"}
        key = next(default for hand, _, default in HANDS if hand == self.hand)
        reserved = {n.get("id") for n in pose.findall("VirtualAttachment")} | {
            obj.get("b3d_attachment_id") for obj in item_workspace.attachments(state)}
        while key in reserved:
            key += "_"
        entry = catalog().get("item", state.identifier)
        handles = {name: (x, y) for name, x, y in entry.hold_handles} if entry else {}
        # Classic: the right hand takes handle 1, the left handle 2 (or handle 1 when there is no second handle).
        name = "handle1" if self.hand == "r" else ("handle2" if "handle2" in handles else "handle1")
        scale = entry.scale * 0.01 if entry else 0.01
        x, y = handles.get(name, (0.0, 0.0))
        position = (x * scale, y * scale, 0.0)
        grip = item_workspace.new_attachment(state, key, position, "Companion")
        grip.name = "Left Hand Grip" if self.hand == "l" else "Right Hand Grip"
        ET.SubElement(pose, "VirtualAttachment", id=key, parent="ItemRoot", position=xyz(position))
        ET.SubElement(pose, "TwoBoneIKConstraint", chain=f"character:arm_{self.hand}", goal=f"item:{key}")
        if not is_crate(state) and "referenceScale" not in pose.attrib and entry:
            pose.set("referenceScale", f"{entry.scale:.8g}")
        store_pose(state, pose)
        item_workspace.select_only(context, [grip])
        return {"FINISHED"}


class B3D_OT_game_clip_blend(Operator):
    bl_idname = "b3d.game_clip_blend"
    bl_label = "Edit Clip Blend"
    bl_description = "Set how long the looping clip takes to fade in and out"
    bl_options = {"UNDO"}
    blend_in: FloatProperty(name="Blend In (s)", min=0.01, max=2, precision=3)
    blend_out: FloatProperty(name="Blend Out (s)", min=0.01, max=2, precision=3)

    @classmethod
    def poll(cls, context):
        state = item_workspace.open_workspace(context.scene)
        return bool(state and state.pose_xml and ET.fromstring(state.pose_xml).find("AnimationClipConstraint") is not None)

    def invoke(self, context, _event):
        layer = ET.fromstring(context.scene.b3d_item.pose_xml).find("AnimationClipConstraint")
        self.blend_in = float(layer.get("blendInSeconds"))
        self.blend_out = float(layer.get("blendOutSeconds"))
        return context.window_manager.invoke_props_dialog(self)

    def execute(self, context):
        state = context.scene.b3d_item
        pose = ET.fromstring(state.pose_xml)
        layer = pose.find("AnimationClipConstraint")
        if layer is None:
            return {"CANCELLED"}
        layer.set("blendInSeconds", xyz((self.blend_in,)))
        layer.set("blendOutSeconds", xyz((self.blend_out,)))
        state.pose_xml = ET.tostring(pose, encoding="unicode")
        return {"FINISHED"}


class B3D_OT_game_clip(Operator):
    bl_idname = "b3d.game_clip"
    bl_label = "Looping Grip Clip"
    bl_description = "Add or remove a looping clip that moves this hand's grip up and down while the item is played"
    bl_options = {"UNDO"}
    hand: EnumProperty(items=[(side, label, "") for side, label, _ in HANDS])
    remove: BoolProperty()

    def execute(self, context):
        state = item_workspace.open_workspace(context.scene)
        if state is None or not state.pose_xml or is_crate(state):
            return {"CANCELLED"}
        pose = ET.fromstring(state.pose_xml)
        node = binding(pose, self.hand)
        grip = item_workspace.palm(state, self.hand)
        if node is None or grip is None:
            return {"CANCELLED"}
        key = node.get("goal")[5:]
        if self.remove:
            drop_clip(state, pose, key)
            if grip.animation_data:
                grip.animation_data.action = None
        else:
            if pose.find("AnimationClipConstraint") is not None:
                self.report({"ERROR"}, "An item pose has one looping clip. Remove the other hand's clip first.")
                return {"CANCELLED"}
            ET.SubElement(pose, "AnimationClipConstraint", target=key, file=f"{state.identifier}_clip.xml",
                          activation="Item.InstrumentPlaying", blendInSeconds="0.1", blendOutSeconds="0.12")
            clip = ET.fromstring(f'<AnimationClip schemaVersion="1" target="{key}" channel="Translation.Y" loop="true">'
                                 '<Key time="0" offset="0"/><Key time="0.4" offset="0"/></AnimationClip>')
            item_workspace.import_clip(context.scene, state, grip, clip, "Grip Clip")
            item_workspace.select_only(context, [grip])
        state.pose_xml = ET.tostring(pose, encoding="unicode")
        return {"FINISHED"}


class B3D_OT_set_game_pole(Operator):
    bl_idname = "b3d.set_game_pole"
    bl_label = "Set Elbow Pole"
    bl_description = "Use the selected Empty as this arm's elbow direction, or clear it"
    bl_options = {"UNDO"}
    hand: EnumProperty(items=[(side, label, "") for side, label, _ in HANDS])
    clear: BoolProperty()

    def execute(self, context):
        state = item_workspace.open_workspace(context.scene)
        if not state or not state.pose_xml or is_crate(state):
            return {"CANCELLED"}
        pose = ET.fromstring(state.pose_xml)
        node = binding(pose, self.hand)
        grip = item_workspace.palm(state, self.hand)
        if node is None or grip is None:
            return {"CANCELLED"}
        current = item_workspace.arm_attachment(state, self.hand, "pole")
        if self.clear:
            key = node.attrib.pop("pole", "")[5:]
            if not key:
                return {"CANCELLED"}
            for n in pose.findall("VirtualAttachment"):
                if n.get("id") == key:
                    pose.remove(n)
            release_grip(current, key)
        else:
            if node.get("pole"):
                return {"CANCELLED"}
            reserved = {n.get("id") for n in pose.findall("VirtualAttachment")}
            label = "Left Elbow Pole" if self.hand == "l" else "Right Elbow Pole"
            key = label.replace(" ", "")
            while key in reserved:
                key += "_"
            delta = -0.24 if self.hand == "l" else 0.24
            local = (grip.matrix_parent_inverse @ grip.matrix_basis).translation + Vector((delta, 0.15, -0.18))
            position = glb_coordinates(local)
            pole = item_workspace.new_attachment(state, key, position, "Companion")
            pole.name = label
            node.set("pole", f"item:{key}")
            ET.SubElement(pose, "VirtualAttachment", id=key, parent="ItemRoot", position=xyz(position))
            item_workspace.select_only(context, [pole])
        state.pose_xml = ET.tostring(pose, encoding="unicode")
        return {"FINISHED"}


class B3D_OT_apply_item_preset(Operator):
    bl_idname = "b3d.apply_item_preset"
    bl_label = "Apply Preset"
    bl_description = "Replace this item's grips with a ready-made starting pose"
    bl_options = {"UNDO"}
    key: StringProperty()

    def invoke(self, context, event):
        return context.window_manager.invoke_confirm(self, event)

    def execute(self, context):
        state = item_workspace.open_workspace(context.scene)
        preset = item_profiles.PRESETS.get(self.key) if state else None
        if preset is None or self.key != state.identifier:
            return {"CANCELLED"}
        entry = catalog().get("item", state.identifier)
        item_workspace.apply_profile(context.scene, state, preset[1](entry.scale if entry else 0.5))
        return {"FINISHED"}


class B3D_OT_use_vanilla_grips(Operator):
    bl_idname = "b3d.use_vanilla_grips"
    bl_label = "Reset to Vanilla Handles"
    bl_description = "Replace this item's grips with grips at the game's Holdable handles"
    bl_options = {"UNDO"}

    def invoke(self, context, event):
        return context.window_manager.invoke_confirm(self, event)

    def execute(self, context):
        state = item_workspace.open_workspace(context.scene)
        entry = catalog().get("item", state.identifier) if state else None
        profile = item_profiles.grips_from_handles(entry) if entry else None
        if profile is None:
            self.report({"ERROR"}, "This item has no vanilla Holdable handles.")
            return {"CANCELLED"}
        if is_crate(state):
            profile.pose.attrib.pop("referenceScale", None)
        item_workspace.apply_profile(context.scene, state, profile)
        return {"FINISHED"}


def draw(layout, context, state):
    if not state:
        layout.label(text="Open an item to edit its game constraints.", icon="INFO")
        return
    crate = is_crate(state)
    pose = ET.fromstring(state.pose_xml) if state.pose_xml else None
    layer = pose.find("AnimationClipConstraint") if pose is not None else None
    entry = catalog().get("item", state.identifier)

    grips = layout.box()
    grips.label(text="Hand Grips", icon="CONSTRAINT")
    if entry and entry.hold_kind:
        grips.label(text=f"{entry.hold_kind} · {'two-handed' if entry.two_handed else 'one-handed'}")
    for hand, label, _ in HANDS:
        target = item_workspace.palm(state, hand)
        column = grips.column(align=True)
        row = column.row(align=True)
        if target:
            row.operator("b3d.select_item_attachment", text=f"{label} · {target.name}",
                         icon="EMPTY_ARROWS").object_name = target.name
            op = row.operator("b3d.bind_game_grip", text="", icon="TRASH")
            op.hand, op.use_default = hand, True
        else:
            row.label(text=f"{label} · game default")
            row.operator("b3d.add_hand_grip", text="", icon="ADD").hand = hand
        bind = column.row()
        bind.enabled = bool(is_grip_target(state, context.object, hand) and context.object != target)
        bind.operator("b3d.bind_game_grip", text=f"Use Selected for {label}").hand = hand
        if crate or not target:
            continue
        pole = item_workspace.arm_attachment(state, hand, "pole")
        pole_row = column.row(align=True)
        if pole:
            pole_row.operator("b3d.select_item_attachment", text=pole.name, icon="EMPTY_ARROWS").object_name = pole.name
            op = pole_row.operator("b3d.set_game_pole", text="", icon="X")
            op.hand, op.clear = hand, True
        else:
            pole_row.operator("b3d.set_game_pole", text=f"Add {label.split()[0]} Elbow Pole", icon="ADD").hand = hand
        animated = layer is not None and layer.get("target") == target.get("b3d_attachment_id")
        if animated:
            op = column.operator("b3d.game_clip", text="Remove Looping Clip", icon="X")
            op.hand, op.remove = hand, True
        elif layer is None:
            column.operator("b3d.game_clip", text="Add Looping Clip", icon="ACTION").hand = hand
    if entry and entry.hold_handles:
        grips.operator("b3d.use_vanilla_grips", icon="LOOP_BACK")
    preset = item_profiles.PRESETS.get(state.identifier)
    if preset:
        grips.operator("b3d.apply_item_preset", text=f"Apply {preset[0]}", icon="PRESET").key = state.identifier
    if layer is not None:
        clip = layout.box()
        clip.label(text="Looping Grip Clip", icon="ACTION")
        clip.label(text=f"On {layer.get('target')} · while the item is played")
        clip.label(text=f"Blend in {float(layer.get('blendInSeconds')):.3g} s · out {float(layer.get('blendOutSeconds')):.3g} s")
        clip.operator("b3d.game_clip_blend")
    item_workspace.draw_preview(layout, state)


CLASSES = (B3D_OT_bind_game_grip, B3D_OT_add_hand_grip, B3D_OT_game_clip_blend, B3D_OT_game_clip, B3D_OT_set_game_pole,
           B3D_OT_apply_item_preset, B3D_OT_use_vanilla_grips)
