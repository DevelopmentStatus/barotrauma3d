"""Shipped meshes for a built creature, run in Blender after creature_build.py:

    blender --background --factory-startup --python-exit-code 1 --python creature_lods.py -- Crawler

Opens <Species>/<species>.blend (the full build-budget mesh, which is never shipped) and, for each level,
decimates every limb mesh in place (quadric edge collapse, which keeps UVs and weights), then exports:
    <Species>/<Species>.glb        the base level the runtime loads: rig, node extras and the texture atlas
    <Species>/<Species>_LOD3.glb   the far level: same rig, no images (the runtime draws it with the base atlas)
The file is reopened between levels, so each level is decimated from the full mesh and the saved .blend is
never changed. A stale <Species>_LOD1.glb / _LOD2.glb from older builds is deleted.

Before decimating, wire edges are removed and edges shared by more than two faces (fins meeting a body) are
split: Blender's collapse will not touch non-manifold edges, which left some creatures (Latcher, Moloch,
Spineling) barely reduced.

Each limb keeps at least MIN_LIMB_TRIS triangles (or all of them, if it has fewer) so small parts such as
claws and teeth do not collapse. The runtime picks a level by the creature's projected size on screen
(Rendering/CharacterModels.Creatures.cs).
"""
import json
import os
import sys

import bmesh
import bpy

HERE = os.path.dirname(os.path.abspath(__file__))
argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
SPECIES = argv[0] if argv else "Crawler"
FOLDER = os.path.join(HERE, SPECIES)
BLEND = os.path.join(FOLDER, f"{SPECIES.lower()}.blend")
# Fraction of the .blend mesh's triangles per shipped level (0 = <Species>.glb).
LEVELS = {0: 0.2, 3: 0.08}
MIN_LIMB_TRIS = 24


def triangles(obj):
    return sum(len(p.vertices) - 2 for p in obj.data.polygons)


def make_collapsible(obj):
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    wires = [e for e in bm.edges if e.is_wire]
    if wires:
        bmesh.ops.delete(bm, geom=wires, context="EDGES")
    shared = [e for e in bm.edges if len(e.link_faces) > 2]
    if shared:
        bmesh.ops.split_edges(bm, edges=shared)
    bm.to_mesh(obj.data)
    bm.free()


report = {}
for level, fraction in LEVELS.items():
    bpy.ops.wm.open_mainfile(filepath=BLEND)
    rig = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    limbs = [o for o in bpy.data.objects if o.type == "MESH" and "limb_id" in o.keys()]
    before = after = 0
    for obj in limbs:
        tris = triangles(obj)
        before += tris
        target = max(min(tris, MIN_LIMB_TRIS), int(tris * fraction))
        if target < tris:
            make_collapsible(obj)
            dec = obj.modifiers.new("LOD", "DECIMATE")
            dec.decimate_type = "COLLAPSE"
            dec.ratio = min(1.0, target / max(triangles(obj), 1))
            dec.use_collapse_triangulate = True
            bpy.context.view_layer.objects.active = obj
            # Before the armature modifier, so the bind pose is what gets decimated.
            obj.modifiers.move(len(obj.modifiers) - 1, 0)
            bpy.ops.object.modifier_apply(modifier=dec.name)
        after += triangles(obj)
    for o in bpy.context.view_layer.objects:
        o.select_set(o is rig or o in limbs)
    bpy.context.view_layer.objects.active = rig
    name = f"{SPECIES}.glb" if level == 0 else f"{SPECIES}_LOD{level}.glb"
    bpy.ops.export_scene.gltf(
        filepath=os.path.join(FOLDER, name), export_format="GLB", use_selection=True,
        export_yup=True, export_extras=True, export_texcoords=True, export_normals=True, export_materials="EXPORT",
        export_skins=True, export_animations=False, export_def_bones=True, export_rest_position_armature=True,
        # The base carries the atlas; the far level reuses it.
        export_image_format="AUTO" if level == 0 else "NONE")
    report[level] = {"fraction": fraction, "triangles_full": before, "triangles": after}

for stale in (1, 2):
    path = os.path.join(FOLDER, f"{SPECIES}_LOD{stale}.glb")
    if os.path.exists(path):
        os.remove(path)

os.makedirs(os.path.join(FOLDER, "work"), exist_ok=True)
with open(os.path.join(FOLDER, "work", "lod_report.json"), "w") as f:
    json.dump(report, f, indent=1)
print("LODS", json.dumps({lvl: r["triangles"] for lvl, r in report.items()}))
