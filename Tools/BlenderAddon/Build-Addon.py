"""Package the Blender extension. Development fixtures are excluded by default."""

import argparse
import json
import re
import zipfile
from pathlib import Path

package = Path(__file__).resolve().parent / "barotrauma3d_tools"
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("output", nargs="?", type=Path, default=package.parent / "barotrauma3d_tools.zip")
parser.add_argument("--development", action="store_true", help="Include the internal authoring fixtures")
parser.add_argument("--studio-host", type=Path, help="Include development fixtures and the published StudioPreviewHost files")
parser.add_argument("--preview-host", type=Path, help="Bundle the production character preview host")
args = parser.parse_args()
output = args.output
development = args.development or args.studio_host is not None
release_files = ("__init__.py", "blender_manifest.toml", "gamedata.py", "studio_ui.py", "studio_properties.py",
                 "item_profiles.py", "item_workspace.py", "studio_constraints.py", "studio_motion.py",
                 "behavior_xml.py", "studio_xml.py", "studio_attachments.py", "component_catalog.json",
                 "studio.py", "studio_item_preview.py", "studio_host.py", "studio_package.py", "studio_rig.py")
development_files = ("studio_crate.py",)
host_files = ("StudioPreviewHost.dll", "StudioPreviewHost.runtimeconfig.json", "StudioPreviewHost.deps.json")
host = args.preview_host or args.studio_host
if host is not None:
    for name in host_files:
        if not (host / name).is_file():
            parser.error(f"Studio host build is missing {name}")
output.parent.mkdir(parents=True, exist_ok=True)
design = (package.parents[2] / "docs/Barotrauma3D_Studio_Constraint_System.html").read_text("utf-8")
catalog = {
    title: re.findall(r'<tr><td><a href="#constraint-[^"]+"><code>([^<]+)</code></a></td><td>([^<]+)</td>', table)
    for title, table in re.findall(r'<div class="catalog-group"><h3>([^<]+) <span.*?</h3>(.*?)</table>', design, re.S)
}
if not catalog:
    raise ValueError("Cannot find the constraint catalog in the design HTML.")
# The renderer's stock item -> prop piece table, so Export can tell which items already share a model.
renderer = (package.parents[2] / "ModFiles/TestLauncher/Rendering/EntitySprites.cs").read_text("utf-8")
table_start = renderer.index("PropPieceNames = new(")
stock_props = dict(re.findall(r'\["([^"]+)"\]\s*=\s*"([^"]+)"', renderer[table_start:renderer.index("};", table_start)]))
if len(stock_props) < 50:
    raise ValueError("Cannot find the stock prop table in EntitySprites.cs.")
with zipfile.ZipFile(output, "w", zipfile.ZIP_DEFLATED) as archive:
    for name in release_files:
        archive.write(package / name, f"{package.name}/{name}")
    archive.writestr(f"{package.name}/constraint_catalog.json", json.dumps(catalog))
    archive.writestr(f"{package.name}/stock_props.json", json.dumps(stock_props, sort_keys=True))
    if development:
        for name in development_files:
            archive.write(package / name, f"{package.name}/{name}")
        archive.writestr(f"{package.name}/_development.py", '"""Identifies a development build."""\n')
    if host is not None:
        for name in host_files:
            archive.write(host / name, f"{package.name}/studio_preview/{name}")
print(f"Wrote {output}")
