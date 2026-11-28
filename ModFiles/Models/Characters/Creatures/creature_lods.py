"""Level-of-detail meshes for a built creature, run in Blender after creature_build.py:

    blender --background --factory-startup --python-exit-code 1 --python creature_lods.py -- Crawler

Opens <Species>/<species>.blend and, for each level, decimates every limb mesh in place (quadric edge collapse,
which keeps UVs, weights and the closed rim) and exports <Species>/<Species>_LOD<n>.glb with the same rig and
the same node extras, so the runtime can swap levels without remapping bones. The levels carry no images; the
runtime draws them with LOD0's atlas. The file is reopened between
levels, so each level is decimated from the full mesh and the saved .blend is never changed.

Each limb keeps at least MIN_LIMB_TRIS triangles (or all of them, if it has fewer) so small parts such as
claws and teeth do not collapse. The runtime picks a level by the creature's projected size on screen
(Rendering/CharacterModels.Creatures.cs).
"""
import json
import os
import sys

import bpy

HERE = os.path.dirname(os.path.abspath(__file__))
argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
SPECIES = argv[0] if argv else "Crawler"
FOLDER = os.path.join(HERE, SPECIES)
BLEND = os.path.join(FOLDER, f"{SPECIES.lower()}.blend")
# Fraction of LOD0's triangles per level.
LEVELS = {1: 0.5, 2: 0.2, 3: 0.08}
MIN_LIMB_TRIS = 24

report = {}
for level, fraction in LEVELS.items():
    bpy.ops.wm.open_mainfile(filepath=BLEND)
    rig = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    limbs = [o for o in bpy.data.objects if o.type == "MESH" and "limb_id" in o.keys()]
    before = after = 0
    for obj in limbs:
        tris = sum(len(p.vertices) - 2 for p in obj.data.polygons)
        before += tris
        target = max(min(tris, MIN_LIMB_TRIS), int(tris * fraction))
        if target < tris:
            dec = obj.modifiers.new("LOD", "DECIMATE")
            dec.decimate_type = "COLLAPSE"
            dec.ratio = target / tris
            dec.use_collapse_triangulate = True
            bpy.context.view_layer.objects.active = obj
            # Before the armature modifier, so the bind pose is what gets decimated.
            obj.modifiers.move(len(obj.modifiers) - 1, 0)
            bpy.ops.object.modifier_apply(modifier=dec.name)
        after += sum(len(p.vertices) - 2 for p in obj.data.polygons)
    for o in bpy.context.view_layer.objects:
        o.select_set(o is rig or o in limbs)
    bpy.context.view_layer.objects.active = rig
    bpy.ops.export_scene.gltf(
        filepath=os.path.join(FOLDER, f"{SPECIES}_LOD{level}.glb"), export_format="GLB", use_selection=True,
        export_yup=True, export_extras=True, export_texcoords=True, export_normals=True, export_materials="EXPORT",
        export_skins=True, export_animations=False, export_def_bones=True, export_rest_position_armature=True,
        # No images: the levels reuse the atlas already loaded with <Species>.glb.
        export_image_format="NONE")
    report[level] = {"fraction": fraction, "triangles_lod0": before, "triangles": after}

os.makedirs(os.path.join(FOLDER, "work"), exist_ok=True)
with open(os.path.join(FOLDER, "work", "lod_report.json"), "w") as f:
    json.dump(report, f, indent=1)
print("LODS", json.dumps({lvl: r["triangles"] for lvl, r in report.items()}))
