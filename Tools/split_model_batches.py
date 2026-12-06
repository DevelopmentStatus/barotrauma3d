"""Extract stock prop pieces and cosmetic variants without re-exporting their meshes."""

import argparse
import copy
import json
import re
import struct
from pathlib import Path


MODELS = Path(__file__).resolve().parents[1] / "ModFiles" / "Models"
COSMETIC_BATCH = re.compile(r"(Hair|Beard|FaceAttachment)_(Male|Female)")
SAFE_NAME = re.compile(r"[a-zA-Z0-9_-]+")
MATERIAL_EXTENSIONS = {"KHR_materials_specular", "KHR_materials_emissive_strength"}


def read_glb(path):
    with path.open("rb") as stream:
        magic, version, length, json_length, chunk_type = struct.unpack("<4sIII4s", stream.read(20))
        if (magic, version, length, chunk_type) != (b"glTF", 2, path.stat().st_size, b"JSON"):
            raise ValueError(f"{path}: expected a GLB 2 file")
        model = json.loads(stream.read(json_length))
        size, chunk_type = struct.unpack("<I4s", stream.read(8))
        binary = stream.read(size)
        if chunk_type != b"BIN\0" or len(binary) != size or stream.read(1):
            raise ValueError(f"{path}: expected one embedded BIN chunk")
    return model, binary


def glb_bytes(model, binary):
    metadata = json.dumps(model, separators=(",", ":"), ensure_ascii=False).encode()
    metadata += b" " * (-len(metadata) % 4)
    binary += b"\0" * (-len(binary) % 4)
    return (struct.pack("<4sIII4s", b"glTF", 2, 28 + len(metadata) + len(binary), len(metadata), b"JSON")
            + metadata + struct.pack("<I4s", len(binary), b"BIN\0") + binary)


def extract(model, binary, target):
    """Retain a mesh node, its skin and ancestors, and the data those objects reference."""
    nodes = model["nodes"]
    parents = {child: i for i, node in enumerate(nodes) for child in node.get("children", [])}
    skin_index = nodes[target].get("skin")
    skin = copy.deepcopy(model["skins"][skin_index]) if skin_index is not None else None
    retained = {target}
    if skin is not None:
        retained.update(skin["joints"])
        if "skeleton" in skin:
            retained.add(skin["skeleton"])
    for node in list(retained):
        while node in parents:
            node = parents[node]
            retained.add(node)

    order = sorted(retained)
    remap = {old: new for new, old in enumerate(order)}
    output = {key: copy.deepcopy(model[key]) for key in ("asset", "extensionsUsed", "extensionsRequired")
              if key in model}
    output["nodes"] = []
    output["scene"] = 0
    output["scenes"] = [{"nodes": [remap[i] for i in order if i not in parents]}]
    data = bytearray()
    indices = {}

    def keep(table, old):
        mapping = indices.setdefault(table, {})
        if old in mapping:
            return mapping[old]
        value = copy.deepcopy(model[table][old])
        if table == "meshes":
            for primitive in value["primitives"]:
                attributes = [primitive["attributes"], *primitive.get("targets", [])]
                for group in attributes:
                    for attribute, accessor in group.items():
                        group[attribute] = keep("accessors", accessor)
                reference(primitive, "indices", "accessors")
                reference(primitive, "material", "materials")
        elif table == "materials":
            material_textures(value)
        elif table == "textures":
            reference(value, "source", "images")
            reference(value, "sampler", "samplers")
        elif table in ("accessors", "images"):
            reference(value, "bufferView", "bufferViews")
            if "sparse" in value:
                for key in ("indices", "values"):
                    reference(value["sparse"][key], "bufferView", "bufferViews")
        elif table == "bufferViews":
            if value["buffer"] != 0:
                raise ValueError("Expected all data in the embedded buffer")
            offset = value.get("byteOffset", 0)
            end = offset + value["byteLength"]
            if end > len(binary):
                raise ValueError("Buffer view extends beyond the embedded data")
            data.extend(b"\0" * (-len(data) % 4))
            value["byteOffset"] = len(data)
            data.extend(binary[offset:end])
        values = output.setdefault(table, [])
        mapping[old] = len(values)
        values.append(value)
        return mapping[old]

    def reference(value, key, table):
        if key in value:
            value[key] = keep(table, value[key])

    def material_textures(value):
        for key, child in value.items():
            if key == "extras" or not isinstance(child, dict):
                continue
            if key.endswith("Texture") and "index" in child:
                child["index"] = keep("textures", child["index"])
            else:
                material_textures(child)

    for old in order:
        node = copy.deepcopy(nodes[old])
        children = [remap[child] for child in node.pop("children", []) if child in retained]
        if children:
            node["children"] = children
        if old == target:
            node["mesh"] = keep("meshes", node["mesh"])
            if skin is not None:
                node["skin"] = 0
        else:
            node.pop("mesh", None)
            node.pop("skin", None)
        output["nodes"].append(node)

    if skin is not None:
        skin["joints"] = [remap[joint] for joint in skin["joints"]]
        if "skeleton" in skin:
            skin["skeleton"] = remap[skin["skeleton"]]
        reference(skin, "inverseBindMatrices", "accessors")
        output["skins"] = [skin]
    output["buffers"] = [{"byteLength": len(data)}]
    return glb_bytes(output, data)


def split_prop_glb(path):
    """Split a prop builder's combined GLB into one GLB per item in the folder of the same name
    (Props/Command.glb -> Props/Command/<Item>.glb), drop pieces no longer in it, delete the combined file.
    The game loads the folder; the builders call this right after exporting."""
    path = Path(path)
    model, binary = read_glb(path)
    folder = path.parent / path.stem
    pieces = {}
    for index, node in enumerate(model["nodes"]):
        if "mesh" not in node:
            continue
        name = node["name"]
        if not SAFE_NAME.fullmatch(name) or name.lower() in pieces:
            raise ValueError(f"{path}: unsafe or duplicate piece name {name!r}")
        pieces[name.lower()] = (folder / f"{name}.glb", extract(model, binary, index))
    if not pieces:
        raise ValueError(f"{path}: no mesh nodes to split")
    folder.mkdir(exist_ok=True)
    for stale in folder.glob("*.glb"):
        if stale.stem.lower() not in pieces:
            stale.unlink()
    for destination, contents in pieces.values():
        temporary = destination.with_suffix(".tmp")
        temporary.write_bytes(contents)
        temporary.replace(destination)
    path.unlink()
    print(f"Split {path.name} into {len(pieces)} pieces in {folder}")
    return sorted(str(d) for d, _ in pieces.values())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--replace", action="store_true", help="Overwrite previously extracted pieces.")
    args = parser.parse_args()
    # Combined prop GLBs left in Props/ always become their folders (and are removed).
    prop_count = sum(len(split_prop_glb(p)) for p in sorted((MODELS / "Props").glob("*.glb")))
    cosmetic_paths = sorted(p for p in (MODELS / "Characters").glob("*.glb") if COSMETIC_BATCH.fullmatch(p.stem))
    totals = [prop_count]
    for paths, cosmetics in ((cosmetic_paths, True),):
        count = 0
        for path in paths:
            model, binary = read_glb(path)
            if model.get("animations") or set(model.get("extensionsUsed", ())) - MATERIAL_EXTENSIONS:
                raise ValueError(f"{path}: unsupported animations or glTF extensions")
            targets = [(i, n) for i, n in enumerate(model["nodes"]) if "mesh" in n]
            if not targets:
                continue
            pieces = {}
            for index, node in targets:
                if cosmetics:
                    x, y = node["extras"]["sheet_index"]
                    name = f"{x}_{y}"
                else:
                    name = node["name"]
                if not SAFE_NAME.fullmatch(name) or name.lower() in pieces:
                    raise ValueError(f"{path}: unsafe or duplicate piece name {name!r}")
                pieces[name.lower()] = (path.parent / path.stem / f"{name}.glb", extract(model, binary, index))

            for destination, contents in pieces.values():
                if destination.exists() and not args.replace:
                    continue
                destination.parent.mkdir(exist_ok=True)
                temporary = destination.with_suffix(".tmp")
                temporary.write_bytes(contents)
                temporary.replace(destination)
                count += 1
        totals.append(count)
    print(f"Wrote {totals[0]} prop pieces and {totals[1]} cosmetic variants.")


if __name__ == "__main__":
    main()
