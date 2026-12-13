"""Item-specific completion and validation. This module is also usable outside Blender."""

import copy
import json
import math
import re
import xml.etree.ElementTree as ET
from functools import lru_cache
from pathlib import Path
from xml.parsers import expat

CHANNELS = {f"{kind}.{axis}" for kind in ("position", "rotation") for axis in "xyz"}
IDENT = re.compile(r"[A-Za-z_][A-Za-z_0-9]*\Z")
SCHEMA = "Barotrauma3D/component-schema.json"
SCALARS = {"float", "double", "int", "uint", "short", "ushort", "byte", "long", "bool"}


@lru_cache(maxsize=1)
def stock():
    return json.loads(Path(__file__).with_name("component_catalog.json").read_text("utf-8"))["components"]


def schema(packages):
    types = dict(stock())
    problems = []
    for package in packages:
        path = package.directory / SCHEMA
        if not path.is_file():
            continue
        try:
            data = json.loads(path.read_text("utf-8-sig"))
            if data["version"] != 1:
                raise ValueError("unsupported schema version")
            additions = {}
            for key, spec in data["components"].items():
                if not IDENT.fullmatch(key) or key in stock():
                    raise ValueError(f"invalid custom component {key}")
                members = {}
                for name, meta in spec["members"].items():
                    if not IDENT.fullmatch(name) or not isinstance(meta["type"], str):
                        raise ValueError(f"invalid member {name}")
                    members[name] = dict(type=meta["type"], xml=meta.get("xml") is True,
                                         runtime=meta.get("binding") == "provider", provider=True)
                additions[key] = dict(parent=spec.get("parent", "ItemComponent"), members=members)
            types.update(additions)
        except (ValueError, TypeError, KeyError, AttributeError, OSError) as error:
            problems.append(f"{package.name}: {error}")
    return types, problems


def members(types, component):
    chain = []
    while component in types and component not in chain:
        chain.append(component)
        component = types[component]["parent"]
    return {name: meta for base in reversed(chain) for name, meta in types[base]["members"].items()}


def merge(base, variant):
    """Mirror the game's positional, case-insensitive child matching and Clear/ClearAll."""
    result = copy.deepcopy(base)
    original = list(result)
    result.attrib.update(variant.attrib)
    counts = {}
    for index, node in enumerate(variant):
        tag = node.tag.lower()
        if tag == "clear":
            result[:] = copy.deepcopy(list(variant)[index + 1:])
            break
        if tag == "clearall":
            removed = {n.tag.lower() for n in node}
            result[:] = [n for n in result if n.tag.lower() not in removed]
            continue
        matches = [n for n in original if n.tag.lower() == tag]
        occurrence = counts.get(tag, 0)
        counts[tag] = occurrence + 1
        if occurrence >= len(matches) or matches[occurrence] not in result:
            result.append(copy.deepcopy(node))
        else:
            old = matches[occurrence]
            at = list(result).index(old)
            result.remove(old)
            if node.attrib or len(node):
                result.insert(at, merge(old, node))
    return result


def effective(catalog, key, draft=None, seen=()):
    if key in seen:
        raise ValueError(f"Cyclic item variant: {key}")
    raw = catalog.raw_items.get(key)
    node = draft if draft is not None else raw[1] if raw else ET.Element("Item")
    parent = node.get("variantof", "").lower()
    return merge(effective(catalog, parent, seen=(*seen, key)), node) if parent in catalog.raw_items else node


def context_types(types, node):
    names = {k.lower(): k for k in types}
    result = {names[c.tag.lower()]: members(types, names[c.tag.lower()]) for c in node if c.tag.lower() in names}
    pins = {}
    for panel in node:
        if panel.tag.lower() != "connectionpanel":
            continue
        for pin in panel:
            if pin.tag.lower() in {"input","output"} and pin.get("name"):
                pins[pin.get("name")] = dict(type="float",xml=False,runtime=True, pin=pin.tag.lower())
    if pins:
        result["Wiring"] = pins
    return result


def parse(text):
    if len(text.encode("utf-8")) > 1024 * 1024 or re.search(r"<!\s*(DOCTYPE|ENTITY)", text, re.I):
        raise ValueError("Unsupported XML declaration or document larger than 1 MiB.")
    parser = expat.ParserCreate()
    lines = []
    parser.StartElementHandler = lambda *_: lines.append(parser.CurrentLineNumber)
    parser.Parse(text, True)
    root = ET.fromstring(text)
    return root, dict(zip(root.iter(), lines))


def finite(text):
    value = float(text)
    if not math.isfinite(value) or abs(value) > 3.4e38:
        raise ValueError("Expected a finite number")
    return value


def lint(text, kind, identifier, types, components, targets):
    issues = []
    try:
        root, lines = parse(text)
    except (ValueError, expat.ExpatError, ET.ParseError) as error:
        return [(getattr(error, "lineno", 1), "ERROR", str(error))]

    def issue(node, message, level="ERROR"):
        issues.append((lines[node], level, message))

    if kind == "ITEM":
        if root.tag.lower() not in {"item", "items", "override"}:
            issue(root, "Use an Item, Items, or Override document.")
        items = [node for node in root.iter() if node.tag.lower() == "item" and node.get("identifier", "").lower() == identifier]
        if len(items) != 1:
            issue(root, f"Expected exactly one definition for {identifier}.")
        names = {k.lower(): k for k in types}
        for item in items:
            for node in item:
                component = names.get(node.tag.lower())
                if not component:
                    if node.tag.lower() not in {"sprite","body","decorativesprite","upgrade","inventoryicon","clear","clearall","trigger","fabricate","deconstruct","preferredcontainer","brokenSprite".lower()}:
                        issue(node, f"Unverified element <{node.tag}>; preserved.", "INFO")
                    continue
                lookup = {k.lower(): (k,v) for k,v in members(types, component).items()}
                for key, value in node.attrib.items():
                    if key.lower() not in lookup:
                        issue(node, f"Unverified {component}.{key}.", "WARNING")
                        continue
                    name, meta = lookup[key.lower()]
                    if not meta["xml"]:
                        issue(node, f"{component}.{name} is runtime state. Use it in Visual Behavior.")
                    elif meta["type"] == "bool" and value.lower() not in {"true", "false"}:
                        issue(node, f"{name} expects true or false.")
                    elif meta["type"] in SCALARS - {"bool"}:
                        try:
                            scalar = value.lstrip("*+") if item.get("variantof") else value
                            if meta["type"] in {"float", "double"}:
                                finite(scalar)
                            else:
                                int(scalar)
                        except ValueError:
                            issue(node, f"{name} expects {meta['type']}.")
        return issues

    if root.tag != "ItemBehavior" or root.attrib != {"schemaVersion":"1"}:
        issue(root, "Expected <ItemBehavior schemaVersion=\"1\">.")
    for element in root.iter():
        if (element.text or "").strip() or (element.tail or "").strip():
            issue(element, "Behavior elements accept XML attributes and child elements.")
    clips = {n.get("id") for n in root.findall("Clip")}
    written = set()
    triggered = set()
    for n in root:
        tag = n.tag
        allowed = {"Bind":{"source","target","channel","factor","offset"}, "On":{"source","clip"},
                   "Clip":{"id","target","channel"}}.get(tag)
        if allowed is None or n.attrib.keys() - allowed:
            issue(n, f"Unsupported element or attributes on {tag}.")
            continue
        if tag in {"Bind","On"}:
            component, _, name = n.get("source","").partition(".")
            meta = components.get(component, {}).get(name, {})
            event = name == "Used" and component != "Wiring" or meta.get("type") == "signal" and meta.get("runtime")
            if component not in components:
                issue(n, f"This item has no {component} component.")
            elif tag == "On" and not event:
                issue(n, f"Unknown signal {component}.{name}.")
            elif tag == "Bind" and (not meta.get("runtime") or meta.get("type") not in SCALARS):
                issue(n, f"No scalar runtime binding for {component}.{name}.")
            for attr in ("factor","offset"):
                if attr in n.attrib:
                    try:
                        finite(n.get(attr))
                    except ValueError as error:
                        issue(n, str(error))
        if tag == "On":
            if not n.get("clip") or n.get("clip") not in clips or n.get("clip") in triggered:
                issue(n, "Choose an existing clip with a single event trigger.")
            triggered.add(n.get("clip"))
        else:
            target, channel = n.get("target",""), n.get("channel","")
            speed = tag == "Bind" and target.startswith("clip:") and target[5:] in clips and channel == "speed"
            if target not in targets and not speed:
                issue(n, f"Missing or unsupported target {target}.")
            if channel not in CHANNELS and not speed:
                issue(n, f"Unknown motion channel {channel}.")
            if (target, channel) in written:
                issue(n, "This target channel already has a driver.")
            written.add((target, channel))
        if tag == "Clip":
            if not n.get("id") or sum(k.get("id")==n.get("id") for k in root.findall("Clip")) != 1:
                issue(n, "A clip needs a unique ID.")
            previous = -1
            if not 2 <= len(n) <= 601:
                issue(n, "Use 2–601 clip keys.")
            for idx, key in enumerate(n):
                try:
                    t = finite(key.get("time",""))
                    finite(key.get("value",""))
                    if key.tag != "Key" or set(key.attrib) != {"time","value"} or len(key) or not previous < t <= 10 or idx == 0 and t != 0:
                        raise ValueError("Clip times must increase from zero, up to 10 seconds.")
                    previous = t
                except ValueError as error:
                    issue(key, str(error))
        elif len(n):
            issue(n, f"{tag} cannot contain children.")
    return issues
