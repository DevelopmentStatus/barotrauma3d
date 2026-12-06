"""Build the public numeric modeling catalog from an installed game and the mod's models."""

import argparse
from collections import defaultdict
from functools import lru_cache
import json
from pathlib import Path
import re
import struct
import xml.etree.ElementTree as ET

from PIL import Image

from split_model_batches import MODELS, read_glb


def attrs(element):
    return {key.lower(): value for key, value in element.attrib.items()} if element is not None else {}


def numbers(value):
    return [float(part) for part in value.split(",")]


def union(boxes):
    boxes = list(boxes)
    return [min(box[i] for box in boxes) if i < 3 else max(box[i] for box in boxes) for i in range(6)]


def mesh_bounds(model, node):
    boxes = []
    for primitive in model["meshes"][node["mesh"]]["primitives"]:
        position = model["accessors"][primitive["attributes"]["POSITION"]]
        boxes.append(position["min"] + position["max"])
    return union(boxes)


def stock_props():
    source = (MODELS.parents[1] / "ModFiles/TestLauncher/Rendering/EntitySprites.cs").read_text(encoding="utf-8")
    mappings = dict(re.findall(r'\["([^"]+)"\]\s*=\s*"([^"]+)"', source.split("PropPieceNames =", 1)[1].split("};", 1)[0]))
    pieces = {}
    for path in sorted((MODELS / "Props").glob("*.glb")):
        model, _ = read_glb(path)
        for node in model["nodes"]:
            if "mesh" in node:
                pieces[node.get("name", "")] = mesh_bounds(model, node)
    for path in sorted((MODELS / "Props").glob("*/*.glb")):
        if not (path.parent.parent / (path.parent.name + ".glb")).is_file():
            continue
        model, _ = read_glb(path)
        for node in model["nodes"]:
            if "mesh" in node:
                pieces[node.get("name", "")] = mesh_bounds(model, node)
    return mappings, pieces


@lru_cache(maxsize=16)
def alpha_channel(path):
    with Image.open(path) as image:
        return image.convert("RGBA").getchannel("A")


def item_reference(game, filename, fields, sprite):
    texture = sprite.get("texture", "").replace("\\", "/")
    candidates = [game / texture, filename.parent / texture]
    texture_path = next((p for p in candidates if texture and p.is_file()), None)
    alpha = None
    if texture_path:
        try:
            alpha = alpha_channel(texture_path)
        except (OSError, ValueError):
            pass
    rect = numbers(sprite["sourcerect"]) if "sourcerect" in sprite else None
    if rect is None and "sheetelementsize" in sprite:
        w, h = numbers(sprite["sheetelementsize"])
        sx, sy = numbers(sprite.get("sheetindex", "0,0"))
        rect = [sx * w, sy * h, w, h]
    if rect is None and alpha:
        rect = [0, 0, alpha.width, alpha.height]
    if rect is None:
        return None
    x, y, w, h = map(int, rect)
    if w <= 0 or h <= 0:
        return None
    crop = None
    if alpha and 0 <= x <= alpha.width - w and 0 <= y <= alpha.height - h:
        crop = alpha.crop((x, y, x + w, y + h)).point(lambda value: 255 if value > 96 else 0).getbbox()
    left, top, right, bottom = crop or (0, 0, w, h)
    ox, oy = numbers(sprite.get("origin", "0.5,0.5"))
    scale = float(fields.get("scale", 1)) / 100
    if scale <= 0:
        return None
    depth = min(0.05, max(0.012, min(right - left, bottom - top) * scale * 0.45))
    return {
        "source": "sprite " + ("bounds" if crop else "rectangle"),
        "scale": scale * 100,
        "item": [(left - ox * w) * scale, (oy * h - bottom) * scale, -depth / 2,
                 (right - ox * w) * scale, (oy * h - top) * scale, depth / 2],
        "prop": [(left - ox * w) * .005, (oy * h - bottom) * .005, 0,
                 (right - ox * w) * .005, (oy * h - top) * .005, .05],
    }


def item_catalog(game, listed):
    found = {}
    for path in listed:
        root = ET.parse(path).getroot()
        nodes = [root] if root.tag.lower() == "item" else list(root)
        for node in nodes:
            entries = list(node) if node.tag.lower() == "override" else [node]
            for entry in entries:
                fields = attrs(entry)
                if entry.tag.lower() == "item" and fields.get("identifier"):
                    sprite = next((child for child in entry if child.tag.lower() == "sprite"), None)
                    found[fields["identifier"].lower()] = (fields, sprite, path)

    def resolve(identifier, seen):
        fields, sprite, path = found.get(identifier, ({}, None, game))
        base = fields.get("variantof", "").lower()
        if base and base not in seen:
            inherited, inherited_sprite, inherited_path = resolve(base, seen | {identifier})
            fields = {**inherited, **fields}
            if sprite is None:
                return fields, inherited_sprite, inherited_path
            return fields, {**inherited_sprite, **attrs(sprite)}, path if "texture" in attrs(sprite) else inherited_path
        return fields, attrs(sprite), path

    mappings, pieces = stock_props()
    rows = {}
    for identifier in found:
        fields, sprite, path = resolve(identifier, set())
        reference = item_reference(game, path, fields, sprite) if sprite else None
        key = identifier.removesuffix("wrecked")
        piece = mappings.get(identifier) or mappings.get(key) or next(
            (name for name in ("Furniture_" + identifier, "Logic" + identifier[:1].upper() + identifier[1:]) if name in pieces), None)
        if piece in pieces:
            reference = reference or {}
            reference.update(prop=pieces[piece], piece=piece)
        if reference:
            rows[identifier] = reference
    return rows


def bind_head(matrix):
    # The inverse-bind transform maps the joint's model-space head to the origin.
    a, b, c, _, d, e, f, _, g, h, i, _, x, y, z, _ = matrix
    cof = (e*i-f*h, g*f-d*i, d*h-e*g, h*c-b*i, a*i-g*c, g*b-a*h, b*f-e*c, d*c-a*f, a*e-d*b)
    det = a*cof[0] + b*cof[1] + c*cof[2]
    return [-(cof[j]*x + cof[j+1]*y + cof[j+2]*z) / det for j in (0, 3, 6)]


def existing_rig(path, creature=False):
    model, binary = read_glb(path)
    nodes = model["nodes"]
    skin = model["skins"][0]
    joints = skin["joints"]
    parent = {child: i for i, node in enumerate(nodes) for child in node.get("children", [])}
    accessor = model["accessors"][skin["inverseBindMatrices"]]
    view = model["bufferViews"][accessor["bufferView"]]
    byte = accessor.get("byteOffset", 0) + view.get("byteOffset", 0)
    grouped = defaultdict(list)
    for node in nodes:
        if "mesh" in node:
            extras = node.get("extras", {})
            limb = extras.get("rig_limb") or extras.get("limb_type") or extras.get("limb")
            if limb:
                grouped[limb].append((mesh_bounds(model, node), extras))
    bones = []
    for index, joint in enumerate(joints):
        name = nodes[joint]["name"]
        if creature and not re.match(r"L\d+_", name):
            continue
        ancestor = parent.get(joint)
        while ancestor is not None and ancestor not in joints:
            ancestor = parent.get(ancestor)
        head = bind_head(struct.unpack_from("<16f", binary, byte + index * view.get("byteStride", 64)))
        bone = {"name": name, "head": head, "parent": nodes[ancestor]["name"] if ancestor is not None else None}
        if parts := grouped.get(name):
            bone["bounds"] = union(bounds for bounds, _ in parts)
            bone["extras"] = {key: value for key, value in parts[0][1].items() if key in
                              {"limb_type", "rig_limb", "limb_id", "centre_m", "px_to_m", "sprite_centre_px", "pivot_px"}}
        bones.append(bone)
    return {"source": "stock 3D rig", "bones": bones}


def ragdoll_rig(xml_path):
    root = ET.parse(xml_path).getroot()
    fields = attrs(root)
    texture_scale = float(fields.get("texturescale", 1))
    px = texture_scale / 100
    limbs = {}
    graph = defaultdict(list)
    for child in root:
        a = attrs(child)
        if child.tag.lower() == "limb" and a.get("hide", "false").lower() != "true":
            sprite = next((attrs(node) for node in child if node.tag.lower() in {"sprite", "deformablesprite"}), {})
            if "sourcerect" in sprite:
                limbs[int(a["id"])] = (a, sprite)
        elif child.tag.lower() == "joint":
            one, two = int(a["limb1"]), int(a["limb2"])
            first, second = numbers(a.get("limb1anchor", "0,0")), numbers(a.get("limb2anchor", "0,0"))
            graph[one].append((two, first, second))
            graph[two].append((one, second, first))
    if not limbs:
        return None
    main = next((key for key, (a, _) in limbs.items() if a.get("type", "").lower() == fields.get("mainlimb", "torso").lower()), min(limbs))
    names = {key: f"L{key}_" + re.sub(r"[^a-zA-Z0-9]", "", a.get("name", a.get("type", "Limb")).title())
             for key, (a, _) in limbs.items()}
    state = {main: ([0, 0], [0, 0], None)}
    queue = [main]
    for here in queue:
        centre, _, _ = state[here]
        for there, a, b in graph[here]:
            if there in limbs and there not in state:
                pivot = [centre[i] + a[i] / 100 for i in range(2)]
                state[there] = ([pivot[i] - b[i] / 100 for i in range(2)], pivot, here)
                queue.append(there)
    bones = []
    for key, (centre, pivot, parent) in state.items():
        attrs_limb, sprite = limbs[key]
        _, _, w, h = numbers(sprite["sourcerect"])
        ox, oy = numbers(sprite.get("origin", "0.5,0.5"))
        thickness = max(.001, min(w, h) * px * .08)
        bone = {"name": names[key], "head": [*pivot, 0], "parent": names.get(parent),
                "bounds": [centre[0]-ox*w*px, centre[1]-(1-oy)*h*px, -thickness,
                           centre[0]+(1-ox)*w*px, centre[1]+oy*h*px, thickness],
                "extras": {"limb_id": key, "rig_limb": names[key], "centre_m": [*centre, 0], "px_to_m": px}}
        bones.append(bone)
    return {"source": "ragdoll rectangles", "bones": bones}


def character_catalog(listed):
    root = MODELS / "Characters"
    humans = {sex: existing_rig(root / f"Human_{sex}.glb") for sex in ("Male", "Female")}
    creatures = {}
    definitions = {}
    for path in listed:
        fields = attrs(ET.parse(path).getroot())
        species = fields.get("speciesname", path.stem).lower()
        if species != "human":
            definitions[species] = (path, fields.get("inherit", "").lower())
    for species, (path, base) in definitions.items():
        model = root / "Creatures" / species / f"{species}.glb"
        if model.is_file():
            creatures[species] = existing_rig(model, creature=True)
            continue
        seen = {species}
        while base in definitions and base not in seen:
            seen.add(base)
            path, base = definitions[base]
        ragdolls = sorted((path.parent / "Ragdolls").glob("*.xml"))
        ragdolls = ragdolls or sorted(path.parent.glob("*ragdoll*.xml"))
        default = next((file for file in ragdolls if "default" in file.stem.lower()), ragdolls[0] if ragdolls else None)
        if default and (rig := ragdoll_rig(default)):
            creatures[species] = rig
        else:
            creatures[species] = None
    slots = {}
    for folder in root.iterdir():
        if folder.is_dir() and re.fullmatch(r"(Hair|Beard|FaceAttachment)_(Male|Female)", folder.name):
            slots[folder.name] = sorted(path.stem.replace("_", ",") for path in folder.glob("*.glb"))
    # The beard is stored in a batch on older checkouts.
    for path in root.glob("*.glb"):
        if re.fullmatch(r"(Hair|Beard|FaceAttachment)_(Male|Female)", path.stem) and path.stem not in slots:
            model, _ = read_glb(path)
            slots[path.stem] = sorted({",".join(map(str, node["extras"]["sheet_index"])) for node in model["nodes"]
                                       if "sheet_index" in node.get("extras", {})})
    return {"humans": humans, "creatures": creatures, "slots": slots}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    package = ET.parse(args.game / "Content/ContentPackages/Vanilla.xml").getroot()
    by_type = defaultdict(list)
    for entry in package:
        if entry.tag in {"Item", "Character"}:
            by_type[entry.tag].append(args.game / entry.attrib["file"].replace("\\", "/"))
    items = item_catalog(args.game, by_type["Item"])
    characters = character_catalog(by_type["Character"])
    data = {"gameVersion": package.attrib["gameversion"], "items": items, **characters}
    args.output.write_text(json.dumps(data, separators=(",", ":"), allow_nan=False) + "\n", encoding="utf-8")
    print(f"Exported {len(items)} item references and {len(characters['creatures'])} creature entries.")


if __name__ == "__main__":
    main()
