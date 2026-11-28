"""Phase 3b-5 + 8 of the creature pipeline, run in Blender (4.5+):

    blender --background --factory-startup --python-exit-code 1 --python creature_build.py -- Crawler

Reads <species>_manifest.json, anatomy_profile.json and work/geometry.json, then per rigged limb:
  - constrained Delaunay triangulation of the silhouette and its sample points (mathutils.geometry.delaunay_2d_cdt);
  - lifts it into a closed volume: front sheet at +depth, back sheet at -depth, sharing the silhouette rim;
  - orthographic UVs from the sprite on both sides (mirrored projection on the far side);
  - one bone per ragdoll limb, its head on the XML joint pivot, named L<id>_<Name> so duplicate limb types stay unique;
  - weight 1 on its own bone, linear 50/50 blending with the neighbour near organic joints (anatomy_profile.json);
  - quadric (collapse) decimation to the triangle budget.
Exports <Species>/<Species>.glb and saves <species>.blend for inspection.

Spaces. Model space (glTF) is +X forward, +Y up, +Z the creature's right (towards the 2D viewer when it faces +X).
Blender is Z-up and the glTF exporter maps Blender (x, y, z) to glTF (x, z, -y), so a model point (x, y, z) is
built at Blender (x, -z, y). Rest pose: every ragdoll body at angle 0, the main limb's body centre at the origin.
"""
import json
import math
import os
import sys

import bpy
import bmesh
from mathutils import Vector
from mathutils.geometry import delaunay_2d_cdt

HERE = os.path.dirname(os.path.abspath(__file__))
argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
SPECIES = argv[0] if argv else "Crawler"
TRI_BUDGET = int(argv[1]) if len(argv) > 1 else 9000
FOLDER = os.path.join(HERE, SPECIES)


def load_json(name):
    with open(os.path.join(FOLDER, name)) as f:
        return json.load(f)


manifest = load_json(f"{SPECIES.lower()}_manifest.json")
profile = load_json("anatomy_profile.json")
geometry = load_json(os.path.join("work", "geometry.json"))
PX = float(profile["px_to_m"])
limbs = {l["id"]: l for l in manifest["limbs"]}
tex_w, tex_h = manifest["texture_size"]


def B(x, y, z=0.0):
    """Model (glTF) metres to Blender coordinates."""
    return Vector((x, -z, y))


def rest_px(lid):
    return limbs[lid]["rest_centre_px"]


bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene

# Material: the bled, opaque atlas.
image = bpy.data.images.load(os.path.join(FOLDER, "textures", f"{SPECIES.lower()}_albedo.png"))
image.pack()
mat = bpy.data.materials.new(f"{SPECIES}_Skin")
mat.use_nodes = True
nodes = mat.node_tree.nodes
bsdf = nodes.get("Principled BSDF")
tex = nodes.new("ShaderNodeTexImage")
tex.image = image
tex.interpolation = "Linear"
mat.node_tree.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
bsdf.inputs["Roughness"].default_value = 0.85

# Armature: bones on the joint pivots.
arm_data = bpy.data.armatures.new(f"{SPECIES}_Rig")
rig = bpy.data.objects.new(f"{SPECIES}_Rig", arm_data)
scene.collection.objects.link(rig)
bpy.context.view_layer.objects.active = rig
bpy.ops.object.mode_set(mode="EDIT")
rigged = [l for l in manifest["limbs"] if l["in_rig"]]
children = {l["id"]: [c["id"] for c in rigged if c["parent"] == l["id"]] for l in rigged}
edit = {}
for l in rigged:
    head = Vector(l["pivot_px"]) * PX
    centre = Vector(l["rest_centre_px"]) * PX
    kids = children[l["id"]]
    if len(kids) == 1:
        tail = Vector(limbs[kids[0]]["pivot_px"]) * PX
    elif (centre - head).length > 1e-4:
        tail = head + (centre - head) * 2.0
    else:
        tail = head + Vector((0.08, 0.0))
    if (tail - head).length < 0.02:
        tail = head + (tail - head).normalized() * 0.05 if (tail - head).length > 1e-6 else head + Vector((0.05, 0))
    z = profile["limbs"].get(str(l["id"]), {}).get("z_px", 0.0) * PX
    eb = arm_data.edit_bones.new(l["bone"])
    eb.head = B(head.x, head.y, z)
    eb.tail = B(tail.x, tail.y, z)
    edit[l["id"]] = eb
for l in rigged:
    if l["parent"] is not None:
        edit[l["id"]].parent = edit[l["parent"]]
bpy.ops.object.mode_set(mode="OBJECT")
rig["species"] = SPECIES

joint_cfg = profile["joints"]
joint_default = joint_cfg.get("default", {"radius_px": 0, "sides": "none"})


def blend_partners(lid):
    """(other limb id, pivot px, radius px) for joints whose blending reaches this limb's vertices."""
    out = []
    if profile["limbs"].get(str(lid), {}).get("rigid", profile["defaults"].get("rigid", False)):
        return out
    for l in rigged:
        if l["parent"] is None:
            continue
        cfg = joint_cfg.get(l["parent_joint"], joint_default)
        r, sides = float(cfg.get("radius_px", 0)), cfg.get("sides", "none")
        if r <= 0 or sides == "none":
            continue
        child, parent = l["id"], l["parent"]
        if lid == child and sides in ("both", "child"):
            out.append((parent, l["pivot_px"], r))
        elif lid == parent and sides in ("both", "parent"):
            out.append((child, l["pivot_px"], r))
    return out


def build_limb(geo):
    lid = geo["id"]
    limb = limbs[lid]
    pts = geo["points"]
    loops = geo["loops"]
    coords = [Vector((p[0], p[1])) for p in pts]
    verts, _, faces, orig_verts, _, _ = delaunay_2d_cdt(coords, [], loops, 1, 1e-5, True)
    depth_in = [p[2] for p in pts]
    depth = []
    for i, v in enumerate(verts):
        ids = orig_verts[i]
        if ids:
            depth.append(depth_in[ids[0]])
        else:
            j = min(range(len(coords)), key=lambda k: (coords[k] - v).length_squared)
            depth.append(depth_in[j])
    tris = []
    for f in faces:
        for k in range(1, len(f) - 1):
            tris.append((f[0], f[k], f[k + 1]))
    # The silhouette rim: every vertex on an edge used by a single triangle. Front and back share it.
    count = {}
    for t in tris:
        for a, b in ((t[0], t[1]), (t[1], t[2]), (t[2], t[0])):
            key = (min(a, b), max(a, b))
            count[key] = count.get(key, 0) + 1
    rim = set()
    for (a, b), n in count.items():
        if n == 1:
            rim.update((a, b))
    used = sorted({i for t in tris for i in t})

    cx, cy = rest_px(lid)
    z0 = float(geo["z_px"])
    ox, oy = limb["origin_px"]
    rx, ry = limb["rect"][:2]
    bm = bmesh.new()
    uv_layer = bm.loops.layers.uv.new("UVMap")
    front, back = {}, {}
    for i in used:
        v = verts[i]
        d = 0.0 if i in rim else depth[i]
        front[i] = bm.verts.new(B((cx + v.x) * PX, (cy + v.y) * PX, (z0 + d) * PX))
        back[i] = front[i] if i in rim else bm.verts.new(B((cx + v.x) * PX, (cy + v.y) * PX, (z0 - d) * PX))

    rw, rh = limb["rect"][2:]

    def uv(i):
        # Segment pixel of the vertex; mirrored limbs (MirrorHorizontally/Vertically) read the atlas flipped back.
        v = verts[i]
        sx, sy = ox + v.x, oy - v.y
        if limb.get("mirror_h"):
            sx = rw - sx
        if limb.get("mirror_v"):
            sy = rh - sy
        return ((rx + sx) / tex_w, 1.0 - (ry + sy) / tex_h)

    for a, b, c in tris:
        va, vb, vc = verts[a], verts[b], verts[c]
        ccw = (vb.x - va.x) * (vc.y - va.y) - (vb.y - va.y) * (vc.x - va.x) > 0
        if not ccw:
            b, c = c, b
        for sheet, order in ((front, (a, b, c)), (back, (a, c, b))):
            vs = [sheet[i] for i in order]
            if len(set(vs)) < 3:
                continue
            try:
                face = bm.faces.new(vs)
            except ValueError:
                continue
            for loop, i in zip(face.loops, order):
                loop[uv_layer].uv = uv(i)
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-7)
    mesh = bpy.data.meshes.new(limb["bone"])
    bm.to_mesh(mesh)
    bm.free()
    for p in mesh.polygons:
        p.use_smooth = True
    mesh.materials.append(mat)
    obj = bpy.data.objects.new(limb["bone"], mesh)
    scene.collection.objects.link(obj)
    obj.parent = rig
    mod = obj.modifiers.new("Armature", "ARMATURE")
    mod.object = rig

    # Extras read by the runtime (CharacterModels.Creatures.cs).
    obj["rig_limb"] = limb["bone"]
    obj["limb_id"] = lid
    obj["limb_name"] = limb["name"]
    obj["limb_type"] = limb["type"]
    obj["species"] = SPECIES
    obj["px_to_m"] = PX
    obj["sprite_centre_px"] = [cx, cy]
    obj["pivot_px"] = list(limb["pivot_px"])
    obj["centre_m"] = [cx * PX, cy * PX, 0.0]
    obj["role"] = geo.get("role", "")
    obj["inferred_depth"] = True
    return obj


objects = [build_limb(g) for g in geometry["limbs"]]

# Weights.
for obj in objects:
    lid = obj["limb_id"]
    own = obj.vertex_groups.new(name=limbs[lid]["bone"])
    partners = blend_partners(lid)
    groups = {other: obj.vertex_groups.new(name=limbs[other]["bone"]) for other, _, _ in partners}
    for v in obj.data.vertices:
        # Back to model pixels (x, y) for the distance to each pivot.
        mx, my = v.co.x / PX, v.co.z / PX
        others = []
        for other, pivot, radius in partners:
            r = math.hypot(mx - pivot[0], my - pivot[1])
            w = 0.5 * max(0.0, 1.0 - r / radius)
            if w > 1e-3:
                others.append((other, w))
        others.sort(key=lambda p: -p[1])
        others = others[:3]
        total = sum(w for _, w in others)
        if total > 0.8:
            others = [(o, w * 0.8 / total) for o, w in others]
            total = 0.8
        own.add([v.index], 1.0 - total, "REPLACE")
        for other, w in others:
            groups[other].add([v.index], w, "REPLACE")

# Decimation to the triangle budget (quadric edge collapse; keeps UVs, weights and the closed rim).
total = sum(len(o.data.polygons) for o in objects)
ratio = min(1.0, TRI_BUDGET / max(total, 1))
if ratio < 0.999:
    for obj in objects:
        dec = obj.modifiers.new("Decimate", "DECIMATE")
        dec.decimate_type = "COLLAPSE"
        dec.ratio = ratio
        dec.use_collapse_triangulate = True
        bpy.context.view_layer.objects.active = obj
        obj.modifiers.move(len(obj.modifiers) - 1, 0)
        bpy.ops.object.modifier_apply(modifier=dec.name)
final = sum(len(o.data.polygons) for o in objects)

# Manifold check.
report = {}
for obj in objects:
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    open_edges = sum(1 for e in bm.edges if not e.is_manifold)
    report[obj.name] = {"tris": len(bm.faces), "verts": len(bm.verts), "non_manifold_edges": open_edges}
    bm.free()

bpy.ops.wm.save_as_mainfile(filepath=os.path.join(FOLDER, f"{SPECIES.lower()}.blend"), compress=True)

for o in bpy.context.view_layer.objects:
    o.select_set(o is rig or o in objects)
bpy.context.view_layer.objects.active = rig
bpy.ops.export_scene.gltf(
    filepath=os.path.join(FOLDER, f"{SPECIES}.glb"), export_format="GLB", use_selection=True, export_yup=True,
    export_extras=True, export_texcoords=True, export_normals=True, export_materials="EXPORT",
    export_skins=True, export_animations=False, export_def_bones=True, export_rest_position_armature=True,
    export_image_format="AUTO")
summary = {"triangles_before": total, "triangles": final, "limbs": report}
with open(os.path.join(FOLDER, "work", "build_report.json"), "w") as f:
    json.dump(summary, f, indent=1)
print("BUILD", json.dumps({"triangles_before": total, "triangles": final,
                           "non_manifold": sum(r["non_manifold_edges"] for r in report.values())}))
