"""Read item companion definitions without importing or executing Blender data."""

from dataclasses import dataclass
import math
from pathlib import Path
import re
import xml.etree.ElementTree as ET

MANIFEST = Path("Barotrauma3D/Barotrauma3D.xml")
CRATES = {"metalcrate", "securemetalcrate"}


@dataclass
class Profile:
    folder: Path | None
    label: str
    pose: ET.Element
    clip: ET.Element | None


def safe_xml(path):
    with path.open("rb") as stream:
        data = stream.read(1024 * 1024 + 1)
    if len(data) > 1024 * 1024 or b"\0" in data or re.search(br"<!\s*(DOCTYPE|ENTITY)", data, re.I):
        raise ValueError(f"{path.name} is oversized or contains unsupported XML declarations.")
    return ET.fromstring(data)


def package_file(folder, name):
    name = name.strip()
    if name.casefold().startswith("%moddir%"):
        name = name[8:].lstrip("/\\")
    relative = Path(name.replace("\\", "/"))
    if not name or relative.is_absolute() or relative.drive or ".." in relative.parts or ":" in name:
        raise ValueError(f"Expected a path inside the companion package: {name}")
    path = (folder / relative).resolve()
    if not path.is_relative_to(folder.resolve()):
        raise ValueError(f"Expected a path inside the companion package: {name}")
    return path


def numbers(value, size):
    values = tuple(float(part) for part in value.split(","))
    if len(values) != size or not all(math.isfinite(part) and abs(part) <= 3.4e38 for part in values):
        raise ValueError("Expected finite coordinates.")
    return values


def validate(identifier, pose, clip):
    """Accept what Classic accepts: static grips for crates, and grips with optional elbow poles, hold offsets and
    one looping grip clip for every other held item."""
    def check(node, tag, fields):
        if node.tag != tag or node.attrib.keys() - set(fields.split()) or (node.text or "").strip():
            raise ValueError(f"Unsupported {tag} format.")

    crate = identifier.casefold() in CRATES
    check(pose, "ItemPose", "schemaVersion" if crate else "schemaVersion referenceScale holdFirstOffset holdThirdOffset")
    if pose.get("schemaVersion") != "1":
        raise ValueError("Unsupported item pose schema.")
    attachments = {}
    for node in pose.findall("VirtualAttachment"):
        check(node, "VirtualAttachment", "id parent position rotation")
        key = node.get("id", "")
        if not re.fullmatch(r"[A-Za-z0-9_-]{1,64}", key) or key in attachments or node.get("parent") != "ItemRoot" or len(node):
            raise ValueError("Expected unique attachment IDs parented to ItemRoot.")
        position = numbers(node.get("position", ""), 3)
        if not crate and math.hypot(*position) > 4:
            raise ValueError("Grips and elbow poles must stay within four metres of the item origin.")
        if "rotation" in node.attrib and abs(sum(x*x for x in numbers(node.get("rotation"), 4)) - 1) > 0.001:
            raise ValueError("Attachment rotation must be a unit quaternion.")
        attachments[key] = node

    bindings, used, poles = {}, set(), []
    for node in pose.findall("TwoBoneIKConstraint"):
        check(node, "TwoBoneIKConstraint", "chain goal" if crate else "chain goal pole")
        chain, goal = node.get("chain"), node.get("goal", "")
        key = goal.removeprefix("item:")
        if (len(node) or chain not in {"character:arm_l", "character:arm_r"} or chain in bindings
                or not goal.startswith("item:") or key not in attachments or key in used):
            raise ValueError("Expected one item attachment per authored arm.")
        bindings[chain] = key
        used.add(key)
        if "pole" in node.attrib:
            poles.append(node.get("pole"))
    for reference in poles:
        key = reference.removeprefix("item:")
        if (not reference.startswith("item:") or key not in attachments or key in used
                or "rotation" in attachments[key].attrib):
            raise ValueError("Each elbow pole needs its own item attachment with position only.")
        used.add(key)
    layers = pose.findall("AnimationClipConstraint")
    if not bindings or used != attachments.keys() or len(pose) != len(attachments) + len(bindings) + len(layers):
        raise ValueError("The profile contains unbound attachments or unsupported settings.")
    if crate:
        if layers or clip is not None:
            raise ValueError("Crate poses support static grips only.")
        return

    if "referenceScale" in pose.attrib and not 0.01 <= numbers(pose.get("referenceScale"), 1)[0] <= 10:
        raise ValueError("Invalid reference scale.")
    if any(abs(x) > 2 for field in ("holdFirstOffset", "holdThirdOffset") for x in numbers(pose.get(field, "0,0,0"), 3)):
        raise ValueError("Hold offsets must stay within two metres per axis.")
    if len(layers) > 1:
        raise ValueError("An item pose supports one looping clip.")
    if not layers:
        if clip is not None:
            raise ValueError("A clip document needs its AnimationClipConstraint.")
        return
    layer = layers[0]
    check(layer, "AnimationClipConstraint", "target file activation blendInSeconds blendOutSeconds")
    target = layer.get("target")
    if (len(layer) or target not in bindings.values() or layer.get("activation") != "Item.InstrumentPlaying"
            or not all(0.01 <= numbers(layer.get(field, ""), 1)[0] <= 2
                       for field in ("blendInSeconds", "blendOutSeconds"))):
        raise ValueError("A clip needs a bound grip target, Item.InstrumentPlaying and blend times of 0.01–2 s.")
    if clip is None:
        raise ValueError("The clip constraint needs its clip document.")
    check(clip, "AnimationClip", "schemaVersion target channel loop")
    if clip.attrib != dict(schemaVersion="1", target=target, channel="Translation.Y", loop="true") or not 2 <= len(clip) <= 301:
        raise ValueError("The clip must loop its grip's local Translation.Y.")
    previous = -1
    for index, node in enumerate(clip):
        check(node, "Key", "time offset")
        time, offset = numbers(node.get("time", ""), 1)[0], numbers(node.get("offset", ""), 1)[0]
        if len(node) or not previous < time <= 5 or abs(offset) > 0.25:
            raise ValueError("Clip keys need increasing times and offsets within 0.25 m.")
        if (index == 0 and (time or offset)) or (index == len(clip) - 1 and (time < 0.05 or offset)):
            raise ValueError("The clip must start at zero and loop through its resting position.")
        previous = time


def find_profile(folder, identifier, model_key):
    manifest = folder / MANIFEST
    if not manifest.is_file():
        return None
    document = safe_xml(manifest)
    definitions = [node for node in document.findall("VisualDefinition") if node.get("kind") == "itemPose"
                   and node.get("key", "").casefold() in {identifier.casefold(), model_key.casefold()}]
    if not definitions:
        return None
    if len(definitions) != 1:
        raise ValueError("This item has an ambiguous pose profile.")
    pose = safe_xml(package_file(folder, definitions[0].get("file", "")))
    layer = pose.find("AnimationClipConstraint")
    clip = safe_xml(package_file(folder, layer.get("file", ""))) if layer is not None else None
    validate(identifier, pose, clip)
    listing = folder / "filelist.xml"
    label = safe_xml(listing).get("name", folder.name) if listing.is_file() else folder.name
    return Profile(folder, label, pose, clip)


def installed_profiles(game, identifier, model_key, include_local):
    folders = []
    for root in (game / "LocalMods", game.parent.parent / "workshop/content/602960"):
        if root.name == "LocalMods" and not include_local:
            continue
        if root.is_dir():
            folders.extend(p for p in sorted(root.iterdir()) if p.is_dir())
    matches, problems = [], []
    for folder in folders:
        try:
            profile = find_profile(folder, identifier, model_key)
            if profile:
                matches.append(profile)
        except (OSError, ValueError, ET.ParseError) as error:
            problems.append(f"{folder.name}: {error}")
    return matches, problems


def grips_from_handles(entry):
    """The vanilla Holdable handles as an editable pose: handle 1 for the right hand, handle 2 for the left."""
    scale = entry.scale * 0.01
    pose = ET.Element("ItemPose", schemaVersion="1", referenceScale=f"{entry.scale:.8g}")
    handles = {name: (x * scale, y * scale) for name, x, y in entry.hold_handles}
    if not handles:
        return None
    for name, key, chain in (("handle1", "RightHandIK", "character:arm_r"), ("handle2", "LeftHandIK", "character:arm_l")):
        if name in handles:
            x, y = handles[name]
            ET.SubElement(pose, "VirtualAttachment", id=key, parent="ItemRoot", position=f"{x:.8g},{y:.8g},0")
    for name, key, chain in (("handle1", "RightHandIK", "character:arm_r"), ("handle2", "LeftHandIK", "character:arm_l")):
        if name in handles:
            ET.SubElement(pose, "TwoBoneIKConstraint", chain=chain, goal=f"item:{key}")
    return Profile(None, "Vanilla handles", pose, None)


def guitar_starter(scale):
    pose = ET.Element("ItemPose", schemaVersion="1", referenceScale=str(scale))
    for key, value in (("fret_grip", "-0.0025,0.175,0.025"), ("strum_ik_end", "-0.0025,-0.255,0.025")):
        ET.SubElement(pose, "VirtualAttachment", id=key, parent="ItemRoot", position=value)
    ET.SubElement(pose, "TwoBoneIKConstraint", chain="character:arm_l", goal="item:fret_grip")
    ET.SubElement(pose, "TwoBoneIKConstraint", chain="character:arm_r", goal="item:strum_ik_end")
    ET.SubElement(pose, "AnimationClipConstraint", target="strum_ik_end", file="guitar_strum.xml",
                  activation="Item.InstrumentPlaying", blendInSeconds="0.10", blendOutSeconds="0.12")
    clip = ET.fromstring('<AnimationClip schemaVersion="1" target="strum_ik_end" channel="Translation.Y" loop="true">'
                         '<Key time="0" offset="0"/><Key time="0.4" offset="0"/></AnimationClip>')
    return Profile(None, "Guitar starter pose", pose, clip)


# Optional starting points offered in the Constraints workspace. Nothing applies them automatically.
PRESETS = {"guitar": ("Guitar Starter Pose", guitar_starter)}
