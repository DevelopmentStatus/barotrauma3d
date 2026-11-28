"""Builds tool and weapon GLBs from their orthographic sheets in docs/tools3d/gptRefs.

For each identifier: extract_views.py traces the sheet into Items/<id>/work, then Blender runs build_tool.py,
which writes Items/<id>/<id>.glb, <id>.blend and review renders in Items/<id>/work/renders.

    python ModFiles/Models/Items/tools3d/build_tools.py weldingtool plasmacutter
    python ModFiles/Models/Items/tools3d/build_tools.py            # every item listed below
"""
from __future__ import annotations

import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", "..", "..", ".."))
SHEETS = os.path.join(ROOT, "docs", "tools3d", "gptRefs")
ITEMS = os.path.join(ROOT, "ModFiles", "Models", "Items")
BLENDER = os.environ.get("BLENDER", r"C:\Program Files\Blender Foundation\Blender 5.2\blender.exe")

# Game identifier -> (sheet file in docs/tools3d/gptRefs, round_from, depth_scale, keep_thin).
# round_from: fraction of the length (from the rear) past which barrels, nozzles and spikes are turned round from
#   the SIDE profile, ignoring TOP/BOTTOM; use it where the AI-generated TOP view disagrees with SIDE near the
#   muzzle. None keeps the hull all the way.
# depth_scale: target depth relative to the sheet's FRONT width. Wider parts are narrowed to it; parts already
#   thinner (nozzles, pipes, grips) keep their own, and turned parts stay round. The AI sheets draw items too deep.
# keep_thin: False scales every part's depth evenly instead (the Plasma Cutter was approved that way).
TOOLS = {
    "weldingtool": ("Welding Tool.png", None, 0.4, True),
    "plasmacutter": ("Plasma Cutter.png", 0.877, 0.4, False),  # TOP draws the two stacked spikes side by side
}


def build(ident: str):
    work = os.path.join(ITEMS, ident, "work")
    sheet, round_from, depth_scale, keep_thin = TOOLS[ident]
    extra = ["--depth-scale", str(depth_scale), "--keep-thin", "1" if keep_thin else "0"]
    if round_from is not None:
        extra += ["--round-from", str(round_from)]
    subprocess.run([sys.executable, "-I", os.path.join(HERE, "extract_views.py"),
                    os.path.join(SHEETS, sheet), work, *extra], check=True)
    out = subprocess.run([BLENDER, "-b", "--factory-startup", "--python-exit-code", "1",
                          "--python", os.path.join(HERE, "build_tool.py"), "--", ident],
                         capture_output=True, text=True)
    for line in out.stdout.splitlines():
        if line.startswith(("BUILD", "WROTE")) or "Error" in line:
            print(line)
    if out.returncode:
        print(out.stdout[-3000:], out.stderr[-3000:])
        raise SystemExit(f"{ident}: Blender failed ({out.returncode})")
    backup = os.path.join(ITEMS, ident, ident + ".blend1")  # Blender's copy of the previous save
    if os.path.exists(backup):
        os.remove(backup)


def main():
    for ident in sys.argv[1:] or TOOLS:
        build(ident)


if __name__ == "__main__":
    main()
