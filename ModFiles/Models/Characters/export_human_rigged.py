"""Export the rigged humans and everything worn on them as skinned .glb files.

Run inside Blender after build_human_rig.py:
    ns = {}; exec(open(r"<this file>").read(), ns); ns["EXPORT_RESULT"]

Every file holds the <Sex>_Rig armature (glTF skin, joints named after the
ragdoll limbs) plus the meshes of one collection, in body space with the feet
at the origin (+Y up, character facing +X, its right on +Z):
    Human_<Sex>.glb                 the 15 limb meshes
    Hair_<Sex>.glb, Beard_Male.glb, FaceAttachment_<Sex>.glb
    Outfits/Outfit_<id>_<Sex>.glb   one per outfit collection
    Headgear/Headgear_<id>_<Sex>.glb
Mesh extras keep the custom properties (limb_type / limb, rig_limb, item,
hide_limb, hides_head, ...). The rig is exported in its rest pose.
"""
import os

import bpy

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Characters"
SEXES = globals().get("SEXES", ("Male", "Female"))
ONLY = globals().get("ONLY")          # optional set of file stems to export


def jobs(sex):
    out = [(f"Human_{sex}", os.path.join(HERE, f"Human_{sex}.glb"))]
    for col, stem in ((f"Human_{sex}_Hair", f"Hair_{sex}"), (f"Human_{sex}_Beard", f"Beard_{sex}"),
                      (f"Human_{sex}_FaceAttachment", f"FaceAttachment_{sex}")):
        if bpy.data.collections.get(col) is not None:
            out.append((col, os.path.join(HERE, stem + ".glb")))
    for parent, sub in ((f"Outfits_{sex}", "Outfits"), (f"Headgear_{sex}", "Headgear")):
        pc = bpy.data.collections.get(parent)
        if pc is None:
            continue
        for c in sorted(pc.children, key=lambda c: c.name):
            out.append((c.name, os.path.join(HERE, sub, c.name + ".glb")))
    return out


def export_one(rig, col, fp):
    vl = bpy.context.view_layer
    meshes = [o for o in col.objects if o.type == "MESH" and o.parent is rig]
    if not meshes:
        return 0
    hid = {o: o.hide_get() for o in meshes + [rig]}
    for o in vl.objects:
        o.select_set(False)
    for o in meshes + [rig]:
        o.hide_set(False)
        o.select_set(True)
    vl.objects.active = rig
    try:
        bpy.ops.export_scene.gltf(
            filepath=fp, export_format="GLB", use_selection=True, export_yup=True,
            export_extras=True, export_texcoords=True, export_normals=True,
            export_materials="EXPORT", export_skins=True, export_animations=False,
            export_def_bones=True, export_rest_position_armature=True)
    finally:
        for o, h in hid.items():
            o.select_set(False)
            o.hide_set(h)
    return len(meshes)


def export_all():
    done = {}
    for sex in SEXES:
        rig = bpy.data.objects[f"{sex}_Rig"]
        root = bpy.data.objects[f"{sex}_Root"]
        keep = root.location.copy()
        for pb in rig.pose.bones:                     # rest pose
            pb.rotation_euler = (0.0, 0.0, 0.0)
            pb.location = (0.0, 0.0, 0.0)
        root.location = (0.0, 0.0, 0.0)               # feet at the origin
        bpy.context.view_layer.update()
        try:
            for cname, fp in jobs(sex):
                stem = os.path.splitext(os.path.basename(fp))[0]
                if ONLY and stem not in ONLY:
                    continue
                n = export_one(rig, bpy.data.collections[cname], fp)
                if n:
                    done[stem] = n
        finally:
            root.location = keep
            bpy.context.view_layer.update()
    return done


if globals().get("RUN_BUILD", True):
    EXPORT_RESULT = export_all()
