"""Pre-build the .blend rig templates the character builder adds to its ZIPs.

The builder runs in the browser and cannot write .blend files, so this script saves one per rig variant
into Extras/site/builder/rigs. Save with the oldest supported Blender (3.3 LTS) so every newer version opens them:

& 'C:\\Program Files\\Blender Foundation\\Blender 3.3\\blender.exe' --background --factory-startup --python-exit-code 1 --python Extras/site/build_rig_blends.py

Variants (mirrors templates() in builder/characters.mjs):
  humans/<Sex>.blend          every guide (human body, outfit)
  humans/<Sex>_Head.blend     Head guide only (headgear)
  humans/<Sex>_HeadSlot.blend Head guide only with a placeholder sheet_index the browser patches (cosmetics)
  creatures/<species>.blend   every guide
"""

import importlib.util
import json
import math
import shutil
from pathlib import Path

import bpy
from mathutils import Euler, Vector

SITE = Path(__file__).resolve().parent
BUILDER = SITE / "builder"
OUT = BUILDER / "rigs"
# characters.mjs searches for these two little-endian int32s and writes the chosen slot over them.
SHEET_SENTINEL = [0x7B3D5EC1, 0x6E7D1D2A]

spec = importlib.util.spec_from_file_location("build_rig", BUILDER / "BuildRig.py")
build_rig = importlib.util.module_from_spec(spec)
spec.loader.exec_module(build_rig)


def variant(rig, head_only, slot):
    bones = []
    for bone in rig["bones"]:
        guide = dict(bone)
        show = not head_only or bone["name"] == "Head"
        if not show:
            guide.pop("bounds", None)
        if slot and show:
            guide["extras"] = {**guide.get("extras", {}), "sheet_index": list(slot)}
        bones.append(guide)
    if not any("bounds" in bone for bone in bones):
        raise RuntimeError("rig has no guide bounds")
    return {"bones": bones}


def frame_view():
    points = [obj.matrix_world @ Vector(corner) for obj in bpy.data.objects if obj.type == "MESH"
              for corner in obj.bound_box]
    low = Vector(min(p[i] for p in points) for i in range(3))
    high = Vector(max(p[i] for p in points) for i in range(3))
    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type != "VIEW_3D":
                continue
            view = area.spaces.active.region_3d
            view.view_location = (low + high) / 2
            view.view_distance = max((high - low).length * 1.4, 0.5)
            view.view_rotation = Euler((math.radians(80), 0, math.radians(-30))).to_quaternion()
            view.view_perspective = "PERSP"


def save(data, path):
    bpy.ops.wm.read_homefile(use_factory_startup=True)
    for obj in list(bpy.data.objects):
        bpy.data.objects.remove(obj)
    build_rig.build(data)
    frame_view()
    path.parent.mkdir(parents=True, exist_ok=True)
    # Blender 3+ compresses with Zstandard, which the browser cannot unpack, so the patched variant stays raw.
    compress = not path.stem.endswith("_HeadSlot")
    bpy.ops.wm.save_as_mainfile(filepath=str(path), compress=compress, relative_remap=False)
    for backup in path.parent.glob(path.name + "1"):
        backup.unlink()


def main():
    catalog = json.loads((BUILDER / "references.json").read_text(encoding="utf-8"))
    if OUT.exists():
        shutil.rmtree(OUT)
    for sex, rig in catalog["humans"].items():
        save(variant(rig, False, None), OUT / "humans" / f"{sex}.blend")
        save(variant(rig, True, None), OUT / "humans" / f"{sex}_Head.blend")
        save(variant(rig, True, SHEET_SENTINEL), OUT / "humans" / f"{sex}_HeadSlot.blend")
    for species, rig in catalog["creatures"].items():
        if not rig:  # the builder offers no template for these either
            continue
        save(variant(rig, False, None), OUT / "creatures" / f"{species}.blend")
    print(f"Saved {len(list(OUT.rglob('*.blend')))} rig templates to {OUT}")


main()
