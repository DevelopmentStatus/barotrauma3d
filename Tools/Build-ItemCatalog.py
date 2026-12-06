"""Export item identifiers and English display names from an installed copy of Barotrauma."""

import argparse
import json
import xml.etree.ElementTree as etree
from pathlib import Path


def prefabs(element):
    if element.tag.lower() == "item":
        yield {key.lower(): value for key, value in element.attrib.items()}
    elif element.tag.lower() in {"items", "override"}:
        for child in element:
            yield from prefabs(child)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    package = etree.parse(args.game / "Content/ContentPackages/Vanilla.xml").getroot()
    names = {}
    items = {}

    for entry in package:
        path = entry.get("file", "").replace("\\", "/")
        if entry.tag == "Text" and path.lower().startswith("content/texts/english/"):
            for text in etree.parse(args.game / path).getroot():
                if text.tag.lower().startswith("entityname.") and text.text:
                    names[text.tag.lower().removeprefix("entityname.")] = text.text.strip()
        elif entry.tag == "Item":
            for item in prefabs(etree.parse(args.game / path).getroot()):
                if identifier := item.get("identifier"):
                    items[identifier.lower()] = item

    rows = []
    for identifier, item in items.items():
        name_key = item.get("nameidentifier", identifier).lower()
        name = names.get(name_key) or names.get(identifier) or item.get("name") or identifier
        rows.append([identifier, name])
    rows.sort(key=lambda row: (row[1].casefold(), row[0]))
    data = {"gameVersion": package.attrib["gameversion"], "items": rows}
    args.output.write_text(json.dumps(data, ensure_ascii=False, separators=(",", ":")) + "\n", encoding="utf-8")
    print(f"Exported {len(rows)} item identifiers from Barotrauma {data['gameVersion']}.")


if __name__ == "__main__":
    main()
