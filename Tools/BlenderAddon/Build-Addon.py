"""Zips the Blender add-on with its package folder at the root: python Build-Addon.py <out.zip>"""

import sys
import zipfile
from pathlib import Path

package = Path(__file__).resolve().parent / "barotrauma3d_tools"
output = Path(sys.argv[1]) if len(sys.argv) > 1 else package.parent / "barotrauma3d_tools.zip"
output.parent.mkdir(parents=True, exist_ok=True)
with zipfile.ZipFile(output, "w", zipfile.ZIP_DEFLATED) as archive:
    for path in sorted(package.iterdir()):
        if path.is_file() and path.suffix in {".py", ".toml"}:
            archive.write(path, f"{package.name}/{path.name}")
print(f"Wrote {output}")
