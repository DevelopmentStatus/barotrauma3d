"""Reads what the add-on needs from an installed Barotrauma: items, structures, creatures and their sprites.

Pure Python (no bpy), so it can be tested outside Blender. Nothing in the game folder is written.
"""

from __future__ import annotations

import os
import re
import xml.etree.ElementTree as ET
from dataclasses import dataclass, field
from pathlib import Path

# Metres per sprite pixel at scale 1. The renderer's stock props use 0.005 m/px at the usual item scale of 0.5.
METRES_PER_PIXEL = 0.01


@dataclass
class Sprite:
    texture: Path | None
    rect: tuple[int, int, int, int]  # x, y, w, h in pixels, top-left origin
    origin: tuple[float, float] = (0.5, 0.5)  # pivot, fractions of w and h from the top-left


@dataclass
class Entry:
    kind: str  # "item", "structure" or "creature"
    identifier: str
    name: str
    package: str
    sprite: Sprite | None = None
    scale: float = 1.0
    source: Path | None = None  # the XML file that defines it
    ragdoll: Path | None = None  # creatures only
    fields: dict = field(default_factory=dict)
    package_id: str = ""
    hold_handles: tuple = ()
    two_handed: bool = False
    hold_kind: str = ""  # Classic's HoldKind for held items: Pistol, Rifle, Instrument, Crate, ...


def _attrs(element) -> dict:
    return {key.lower(): value for key, value in element.attrib.items()} if element is not None else {}


def _numbers(value: str) -> list[float]:
    return [float(part) for part in value.replace(";", ",").split(",") if part.strip()]


def _parse(path: Path):
    try:
        return ET.parse(path).getroot()
    except (ET.ParseError, OSError):
        return None


@dataclass
class Package:
    name: str
    directory: Path  # %ModDir%
    files: dict[str, list[Path]]  # content type (lowercase) -> files


def _resolve(game: Path, package: Package, path: str) -> Path:
    text = path.replace("\\", "/").strip()
    lowered = text.lower()
    if lowered.startswith("%moddir%"):
        return package.directory / text[len("%moddir%"):].lstrip("/")
    match = re.match(r"%moddir:([^%]+)%", text, re.IGNORECASE)
    if match:  # %ModDir:OtherMod% - resolved against LocalMods by name, best effort
        return game / "LocalMods" / match.group(1) / text[match.end():].lstrip("/")
    return game / text


def read_package(game: Path, filelist: Path) -> Package | None:
    root = _parse(filelist)
    if root is None:
        return None
    package = Package(root.get("name", filelist.parent.name), filelist.parent, {})
    for entry in root:
        if "file" in entry.attrib:
            package.files.setdefault(entry.tag.lower(), []).append(_resolve(game, package, entry.attrib["file"]))
    return package


def packages(game: Path, include_local_mods: bool) -> list[Package]:
    """Keep local authoring packages browsable. Prefer enabled definitions in the game's priority order."""
    found = []
    vanilla = read_package(game, game / "Content/ContentPackages/Vanilla.xml")
    if vanilla is None:
        raise FileNotFoundError(f"{game} has no Content/ContentPackages/Vanilla.xml. Choose the Barotrauma folder.")
    vanilla.directory = game
    found.append(vanilla)
    if include_local_mods and (game / "LocalMods").is_dir():
        for folder in sorted((game / "LocalMods").iterdir()):
            if (folder / "filelist.xml").is_file() and (package := read_package(game, folder / "filelist.xml")):
                found.append(package)
    if include_local_mods and (config := _parse(game / "config_player.xml")) is not None:
        enabled = []
        for spec in config.findall("./contentpackages/regularpackages/package"):
            location = spec.get("path","")
            path = (game / location).resolve() if location else None
            name = spec.get("name","").casefold()
            chosen = next((p for p in found[1:] if path and (p.directory / "filelist.xml").resolve() == path),None)
            if chosen is None and path and path.is_file():
                chosen = read_package(game,path)
            if chosen is None and name:
                chosen = next((p for p in found[1:] if p.name.casefold() == name),None)
            if chosen and chosen not in enabled:
                enabled.append(chosen)
        found = [p for p in found if p not in enabled] + list(reversed(enabled))
    return found


def _english_names(game: Path, vanilla: Package) -> dict[str, str]:
    names = {}
    for path in vanilla.files.get("text", []):
        if "/english/" not in path.as_posix().lower():
            continue
        root = _parse(path)
        for text in root if root is not None else []:
            tag = text.tag.lower()
            if tag.startswith("entityname.") and text.text:
                names[tag.removeprefix("entityname.")] = text.text.strip()
    return names


def _sprite(game: Path, package: Package, xml_file: Path, element) -> Sprite | None:
    a = _attrs(element)
    texture_text = a.get("texture", "")
    texture = None
    if texture_text:
        candidates = [_resolve(game, package, texture_text), xml_file.parent / texture_text.replace("\\", "/")]
        texture = next((path for path in candidates if path.is_file()), candidates[0])
    rect = None
    if "sourcerect" in a:
        values = _numbers(a["sourcerect"])
        if len(values) == 4:
            rect = tuple(int(v) for v in values)
    elif "sheetelementsize" in a:
        w, h = _numbers(a["sheetelementsize"])[:2]
        sx, sy = (_numbers(a.get("sheetindex", "0,0")) + [0, 0])[:2]
        rect = (int(sx * w), int(sy * h), int(w), int(h))
    origin = tuple((_numbers(a.get("origin", "0.5,0.5")) + [0.5, 0.5])[:2])
    if rect is None or rect[2] <= 0 or rect[3] <= 0:
        rect = None
    if texture is None and rect is None:
        return None
    return Sprite(texture, rect or (0, 0, 0, 0), origin)


def _sprite_child(element):
    return next((child for child in element if child.tag.lower() in {"sprite", "deformablesprite"}), None)


def _item_elements(root):
    tag = root.tag.lower()
    if tag == "item":
        yield root
    elif tag in {"items", "override"}:
        for child in root:
            yield from _item_elements(child)


class Catalog:
    """Every item, structure and creature found in the chosen packages, by kind and lowercase identifier."""

    def __init__(self, game: str | os.PathLike, include_local_mods: bool = False):
        self.game = Path(game)
        self.packages = packages(self.game, include_local_mods)
        self.game_version = ""
        root = _parse(self.game / "Content/ContentPackages/Vanilla.xml")
        if root is not None:
            self.game_version = root.get("gameversion", "")
        names = _english_names(self.game, self.packages[0])
        self.entries: dict[tuple[str, str], Entry] = {}
        raw_items: dict[str, tuple[dict, object, Package, Path]] = {}
        for package in self.packages:
            for path in package.files.get("item", []):
                root = _parse(path)
                if root is None:
                    continue
                for element in _item_elements(root):
                    a = _attrs(element)
                    if a.get("identifier"):
                        raw_items[a["identifier"].lower()] = (a, element, package, path)
            for path in package.files.get("structure", []):
                root = _parse(path)
                if root is None:
                    continue
                elements = [root] if "identifier" in root.attrib else list(root)
                for element in elements:
                    if element.tag.lower() == "override":
                        elements.extend(element)
                        continue
                    a = _attrs(element)
                    if not a.get("identifier"):
                        continue
                    sprite = _sprite_child(element)
                    identifier = a["identifier"].lower()
                    self.entries[("structure", identifier)] = Entry(
                        "structure", identifier, names.get(a.get("nameidentifier", identifier).lower()) or a.get("name") or identifier,
                        package.name, _sprite(self.game, package, path, sprite) if sprite is not None else None,
                        float(a.get("scale", 1) or 1), path, fields=a)
            for path in package.files.get("character", []):
                self._read_character(package, path)
        self.raw_items = raw_items
        for identifier in raw_items:
            self._add_item(identifier, raw_items, names)

    def _add_item(self, identifier, raw_items, names):
        def resolve(key, seen):
            a, element, package, path = raw_items[key]
            base = a.get("variantof", "").lower()
            sprite_element = _sprite_child(element)
            if base and base in raw_items and base not in seen:
                parent_a, parent_sprite, parent_package, parent_path = resolve(base, seen | {key})
                merged = {**parent_a, **a}
                if sprite_element is None:
                    return merged, parent_sprite, parent_package, parent_path
                sprite_attrs = {**(parent_sprite.attrib if parent_sprite is not None else {}), **sprite_element.attrib}
                combined = ET.Element("sprite", sprite_attrs)
                own_texture = "texture" in _attrs(sprite_element)
                return merged, combined, package if own_texture else parent_package, path if own_texture else parent_path
            return a, sprite_element, package, path

        a, sprite_element, package, path = resolve(identifier, set())
        name = names.get(a.get("nameidentifier", identifier).lower()) or names.get(identifier) or a.get("name") or identifier
        sprite = _sprite(self.game, package, path, sprite_element) if sprite_element is not None else None
        try:
            scale = float(a.get("scale", 1) or 1)
        except ValueError:
            scale = 1.0
        self.entries[("item", identifier)] = Entry("item", identifier, name, raw_items[identifier][2].name, sprite, scale, path, fields=a)
        entry = self.entries[("item", identifier)]
        folder = raw_items[identifier][2].directory
        entry.package_id = folder.relative_to(self.game).as_posix() if folder.is_relative_to(self.game) else folder.as_posix()
        self._classify_hold(entry, identifier, raw_items)
        node, seen = identifier, set()
        while node in raw_items and node not in seen:
            seen.add(node)
            attrs, element, _, _ = raw_items[node]
            holdable = next((child for child in element if child.tag.lower() == "holdable"), None)
            if holdable is None:
                holdable = next((child for child in element if {"handle1", "handle2"} & _attrs(child).keys()), None)
            if holdable is not None:
                values = _attrs(holdable)
                handles = []
                for key in ("handle1", "handle2"):
                    try:
                        point = _numbers(values.get(key, ""))
                        if len(point) == 2 and all(abs(v) < 100000 for v in point):
                            handles.append((key, *point))
                    except ValueError:
                        pass
                entry.hold_handles = tuple(handles)
                break
            node = attrs.get("variantof", "").lower()

    @staticmethod
    def _classify_hold(entry, identifier, raw_items):
        """Mirror Classic's hold classification (EntitySprites.Held InfoOf) from the item XML."""
        components, slots, node, seen = set(), [], identifier, set()
        while node in raw_items and node not in seen:
            seen.add(node)
            attrs, element, _, _ = raw_items[node]
            for child in element:
                tag = child.tag.lower()
                components.add(tag)
                if "slots" in _attrs(child):
                    slots.append(_attrs(child)["slots"])
            node = attrs.get("variantof", "").lower()
        entry.two_handed = any("righthand" in group.lower() and "lefthand" in group.lower()
                               for value in slots for group in value.split(",") if "+" in group)
        tags = (entry.fields.get("tags") or "").lower()
        tag_list = {tag.strip() for tag in tags.split(",")}
        ranged = bool(components & {"rangedweapon"})
        entry.hold_kind = (
            "Scooter" if "propulsion" in components
            else "Crate" if entry.two_handed and "crate" in tag_list
            else "Instrument" if "instrument" in tags
            else ("Rifle" if entry.two_handed else "Pistol") if ranged
            else "Consumable" if any(word in tags for word in ("medical", "chem", "food", "drink", "syringe", "pill"))
            else "Tool" if "repairtool" in components
            else "Melee" if "meleeweapon" in components
            else "Flashlight" if "lightcomponent" in components
            else "Generic")

    def _read_character(self, package: Package, path: Path):
        root = _parse(path)
        if root is None:
            return
        if root.tag.lower() == "override":
            root = next(iter(root), root)
        a = _attrs(root)
        species = (a.get("speciesname") or path.stem).lower()
        ragdoll = find_ragdoll(path, root)
        self.entries[("creature", species)] = Entry("creature", species, a.get("speciesname") or path.stem, package.name,
                                                     None, 1.0, path, ragdoll, a)

    def search(self, text: str, kinds: set[str], limit: int = 400) -> list[Entry]:
        terms = text.lower().split()
        found = [entry for (kind, _), entry in self.entries.items()
                 if kind in kinds and all(term in f"{entry.name} {entry.identifier}".lower() for term in terms)]
        found.sort(key=lambda entry: (entry.name.casefold(), entry.identifier))
        return found[:limit]

    def get(self, kind: str, identifier: str) -> Entry | None:
        return self.entries.get((kind, identifier.lower()))


def find_ragdoll(character_file: Path, root=None) -> Path | None:
    """The species' default ragdoll: <ragdolls folder="..."> or the Ragdolls folder next to the character file."""
    folder = character_file.parent / "Ragdolls"
    element = next((child for child in (root if root is not None else []) if child.tag.lower() == "ragdolls"), None)
    named = _attrs(element).get("folder", "") if element is not None else ""
    if named and named.lower() != "default":
        candidate = Path(named.replace("\\", "/"))
        folder = candidate if candidate.is_absolute() else character_file.parent / candidate
    files = sorted(folder.glob("*.xml")) if folder.is_dir() else []
    files = files or sorted(character_file.parent.glob("*ragdoll*.xml"))
    return next((file for file in files if "default" in file.stem.lower()), files[0] if files else None)


@dataclass
class Limb:
    id: int
    name: str  # bone name, L<id>_<Name>
    parent: str | None
    head: tuple[float, float]  # joint pivot in metres (sprite plane X, Z)
    centre: tuple[float, float]
    sprite: Sprite


def ragdoll_limbs(game: Path, ragdoll_file: Path) -> tuple[list[Limb], Path | None, float]:
    """Limbs laid out from the ragdoll's joints, the same way the site's Character Builder does."""
    root = _parse(ragdoll_file)
    if root is None:
        return [], None, 0.01
    fields = _attrs(root)
    px = float(fields.get("texturescale", 1) or 1) / 100
    shared_texture = fields.get("texture")
    texture_path = (game / shared_texture.replace("\\", "/")) if shared_texture else None
    limbs, graph = {}, {}
    for child in root:
        a = _attrs(child)
        tag = child.tag.lower()
        if tag == "limb" and a.get("hide", "false").lower() != "true":
            sprite_element = _sprite_child(child)
            if sprite_element is None:
                continue
            sa = _attrs(sprite_element)
            if "sourcerect" not in sa:
                continue
            x, y, w, h = (int(v) for v in _numbers(sa["sourcerect"])[:4])
            texture = sa.get("texture")
            tex = (game / texture.replace("\\", "/")) if texture else texture_path
            origin = tuple((_numbers(sa.get("origin", "0.5,0.5")) + [0.5, 0.5])[:2])
            limbs[int(a["id"])] = (a, Sprite(tex, (x, y, w, h), origin))
        elif tag == "joint":
            one, two = int(a["limb1"]), int(a["limb2"])
            first = (_numbers(a.get("limb1anchor", "0,0")) + [0, 0])[:2]
            second = (_numbers(a.get("limb2anchor", "0,0")) + [0, 0])[:2]
            graph.setdefault(one, []).append((two, first, second))
            graph.setdefault(two, []).append((one, second, first))
    if not limbs:
        return [], texture_path, px
    main_type = fields.get("mainlimb", "torso").lower()
    main = next((key for key, (a, _) in limbs.items() if a.get("type", "").lower() == main_type), min(limbs))
    names = {key: f"L{key}_" + re.sub(r"[^a-zA-Z0-9]", "", a.get("name", a.get("type", "Limb")).title())
             for key, (a, _) in limbs.items()}
    state = {main: ((0.0, 0.0), (0.0, 0.0), None)}
    queue = [main]
    for here in queue:
        centre = state[here][0]
        for there, a, b in graph.get(here, []):
            if there in limbs and there not in state:
                pivot = (centre[0] + a[0] / 100, centre[1] + a[1] / 100)
                state[there] = ((pivot[0] - b[0] / 100, pivot[1] - b[1] / 100), pivot, here)
                queue.append(there)
    result = []
    for key, (centre, pivot, parent) in state.items():
        result.append(Limb(key, names[key], names.get(parent), pivot, centre, limbs[key][1]))
    result.sort(key=lambda limb: limb.id)
    return result, texture_path, px


# ---- Barotrauma 3D model folders -------------------------------------------------------------------------------

def model_roots(game: Path, b3d_mod: str = "") -> list[tuple[str, Path]]:
    """Models folders, lowest priority first: the Barotrauma 3D mod's own, then every LocalMods extension."""
    roots = []
    candidates = [Path(b3d_mod)] if b3d_mod else []
    candidates += [game / "LocalMods" / "Barotrauma 3D", game.parent.parent / "workshop/content/602960/3847199015"]
    for candidate in candidates:
        for models in (candidate / "ModFiles/Models", candidate / "Models", candidate):
            if (models / "Characters").is_dir() or (models / "Props").is_dir():
                roots.append(("Barotrauma 3D", models))
                break
        if roots:
            break
    if (game / "LocalMods").is_dir():
        for folder in sorted((game / "LocalMods").iterdir()):
            models = folder / "Barotrauma3D" / "Models"
            if models.is_dir():
                roots.append((folder.name, models))
    return roots


WRECKED_SUFFIX = "wrecked"


@dataclass
class Relative:
    """An item that could share an exported prop model, and why."""
    identifier: str
    reason: str
    default: bool  # ticked unless the author unticks it
    automatic: bool = False  # the renderer already follows the model; nothing to write


def item_components(raw_items: dict, identifier: str) -> set[str]:
    """Lower-case component tags of an item, inherited ones from its variantof chain included."""
    components, node, seen = set(), identifier.lower(), set()
    while node in raw_items and node not in seen:
        seen.add(node)
        attrs, element, _, _ = raw_items[node]
        components.update(child.tag.lower() for child in element if isinstance(child.tag, str))
        node = attrs.get("variantof", "").lower()
    return components


def model_relatives(raw_items: dict, stock: dict, identifier: str) -> list[Relative]:
    """Items an export of identifier's prop model would sensibly also cover.

    Items that draw the same stock model today are ticked, so replacing one doesn't leave the others stock.
    Plain variants are offered unticked. The wrecked version follows the clean item on its own in the renderer.
    """
    identifier = identifier.lower()
    stock = {key.lower(): piece for key, piece in stock.items()}
    found = {}
    piece = stock.get(identifier)
    if piece:
        for other, other_piece in stock.items():
            if other_piece == piece and other != identifier and (not raw_items or other in raw_items):
                found[other] = Relative(other, f"Draws the stock {piece} model too", True)
    wrecked = identifier + WRECKED_SUFFIX
    for other, (attrs, _, _, _) in raw_items.items():
        if other in found or other == identifier:
            continue
        if other == wrecked:
            found[other] = Relative(other, "Wrecked version: follows this model by itself", False, True)
        elif attrs.get("variantof", "").lower() == identifier:
            found[other] = Relative(other, f"Variant of {identifier}", False)
    return sorted(found.values(), key=lambda r: (r.automatic, not r.default, r.identifier))


def model_key(relative: str) -> str:
    """The texture-override key for a GLB: its path under Models, no .glb, with Items/x/x folded to Items/x."""
    parts = [part for part in relative.replace("\\", "/").split("/") if part]
    if parts and parts[-1].lower().endswith(".glb"):
        parts[-1] = parts[-1][:-4]
    if len(parts) >= 2 and parts[-1].lower() == parts[-2].lower():
        parts = parts[:-1]
    return "/".join(parts)


def material_file_name(material: str) -> str:
    name = material.strip()
    for extension in (".png", ".jpg", ".jpeg"):
        if name.lower().endswith(extension):
            name = name[: -len(extension)]
            break
    name = re.sub(r'[<>:"/\\|?*\x00-\x1f]', "_", name)
    return name or "_"


def stock_models(game: Path, b3d_mod: str = "") -> list[tuple[str, str, Path]]:
    """(model key, source name, path) for every GLB, highest priority last, so a later key replaces an earlier one."""
    found = {}
    for source, root in model_roots(game, b3d_mod):
        for path in sorted(root.rglob("*.glb")):
            relative = path.relative_to(root).as_posix()
            found[model_key(relative).lower()] = (model_key(relative), source, path)
    return sorted(found.values(), key=lambda row: row[0].casefold())


def find_item_model(game: Path, identifier: str, b3d_mod: str = "") -> Path | None:
    for _, root in reversed(model_roots(game, b3d_mod)):
        path = root / "Items" / identifier / f"{identifier}.glb"
        if path.is_file():
            return path
    return None
