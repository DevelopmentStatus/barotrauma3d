"""Builds Items/<identifier>/<identifier>.glb from the item's orthographic sheet (Blender, background).

The shape is the visual hull of the sheet: the SIDE silhouette extruded across, intersected with the TOP
and BOTTOM silhouettes extruded vertically and the FRONT silhouette extruded lengthways. Each face takes the
view it points at as a planar projection from one atlas of the sheet (the back and the rear reuse SIDE and
FRONT). extract_views.py writes <identifier>/work/views.json and atlas.png first; build_tools.py runs both.

Item space (as ItemMesh): +X toward the muzzle, +Y up, +Z out of the side the SIDE view shows. The game refits
X and Y to the sprite footprint (ItemModels.Fit), so only the proportions matter.

    blender -b --factory-startup --python-exit-code 1 --python build_tool.py -- <identifier> [--no-render]
"""
import json
import math
import os
import sys

import bmesh
import bpy
from mathutils import Vector

ARGS = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
IDENT = next(a for a in ARGS if not a.startswith("-"))
HERE = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), IDENT)
WORK = os.path.join(HERE, "work")
LENGTH_M = 0.40          # longest side after scaling
SMOOTH_ANGLE = 35.0      # degrees; sharper edges stay flat-shaded
RENDER = "--no-render" not in ARGS

with open(os.path.join(WORK, "views.json")) as f:
    D = json.load(f)
MAPS = D["maps"]
EXT = D["extent"]
SHEET_W = D["sheet_size"][0]
BAND0, BAND1 = D["band"]


def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def prism(name, shapes, depth, rotation):
    """A filled 2D curve of the silhouette (holes even-odd) extruded both ways, as a mesh object."""
    cu = bpy.data.curves.new(name, "CURVE")
    cu.dimensions = "2D"
    cu.fill_mode = "BOTH"
    cu.extrude = depth
    for s in shapes:
        for loop in [s["outer"]] + s["holes"]:
            sp = cu.splines.new("POLY")
            sp.points.add(len(loop) - 1)
            for p, (a, b) in zip(sp.points, loop):
                p.co = (a, b, 0.0, 1.0)
            sp.use_cyclic_u = True
    ob = bpy.data.objects.new(name, cu)
    bpy.context.collection.objects.link(ob)
    ob.rotation_euler = rotation
    bpy.context.view_layer.objects.active = ob
    for o in bpy.context.selected_objects:
        o.select_set(False)
    ob.select_set(True)
    bpy.ops.object.convert(target="MESH")
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    ob = bpy.context.view_layer.objects.active
    bm = bmesh.new()
    bm.from_mesh(ob.data)
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=0.01)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(ob.data)
    bm.free()
    return ob


def intersect(target, cutter):
    mod = target.modifiers.new("hull", "BOOLEAN")
    mod.operation = "INTERSECT"
    mod.solver = "EXACT"
    mod.object = cutter
    bpy.context.view_layer.objects.active = target
    bpy.ops.object.modifier_apply(modifier=mod.name)
    bpy.data.objects.remove(cutter, do_unlink=True)


def to_sheet(view, co):
    """Item-space point -> sheet pixel (u, v) in the given view."""
    m = MAPS[view]
    (ka, a), (kb, b) = m.items()
    pa = {"x": co.x, "y": co.y, "z": co.z}[ka]
    pb = {"x": co.x, "y": co.y, "z": co.z}[kb]
    return (pa - a[1]) / a[0], (pb - b[1]) / b[0]


# How strongly each view claims a face, per axis (X FRONT, Y TOP/BOTTOM, Z SIDE). Slopes and chamfers near the
# muzzle sit between views; TOP/BOTTOM show them best, while FRONT only suits faces that really face forward.
VIEW_WEIGHT = (0.75, 1.3, 1.0)


def view_for(n):
    ax = max(range(3), key=lambda i: abs(n[i]) * VIEW_WEIGHT[i])
    if ax == 2:
        return "side"           # front and back (the back mirrors the side art)
    if ax == 1:
        return "top" if n.y > 0 else "bottom"
    # The rear has no view of its own. FRONT would put the muzzle on the back the player sees in first person,
    # so rear faces take the SIDE colours just inside the silhouette edge, row by row.
    return "front" if n.x > 0 else "rear"


REAR_INSET = 4.0  # SIDE pixels in from the edge


SQ = D.get("squeeze")


def unsqueeze(view, co):
    """Undoes extract_views.squeeze for texture lookup: depth back to the sheet's, per column (TOP, BOTTOM) or
    row (FRONT), so the art is squeezed with the shape."""
    if not SQ or view not in ("top", "bottom", "front"):
        return co
    if view == "front":
        t = SQ["y"]
        i = int(round(t["y0"] - co.y))
    else:
        t = SQ["x"]
        i = int(round(co.x - t["x0"]))
    f = t["f"][min(max(i, 0), len(t["f"]) - 1)]
    return Vector((co.x, co.y, co.z / f))


def to_sheet_view(view, co):
    if view == "rear":
        return to_sheet("side", Vector((co.x + REAR_INSET, co.y, co.z)))
    return to_sheet(view, unsqueeze(view, co))


def uv_unwrap(ob):
    me = ob.data
    while me.uv_layers:  # the converted curve brings its own UVs
        me.uv_layers.remove(me.uv_layers[0])
    uv = me.uv_layers.new(name="UVMap")
    me.uv_layers.active = uv
    for poly in me.polygons:
        view = view_for(poly.normal)
        for li in poly.loop_indices:
            co = me.vertices[me.loops[li].vertex_index].co
            u, v = to_sheet_view(view, co)
            uv.data[li].uv = (u / SHEET_W, 1.0 - (v - BAND0) / (BAND1 - BAND0))


LATHE_SEGMENTS = 12


def add_lathe(ob, parts):
    """Turned parts past round_from: rings round each part's own axis (along X), capped at both ends. Every
    vertex takes the SIDE art at its own x and height, a cylindrical projection that suits round parts."""
    if not parts:
        return
    bm = bmesh.new()
    bm.from_mesh(ob.data)
    uvl = bm.loops.layers.uv.active
    for rings in parts:
        loops = []
        for x, yc, r in rings:
            loop = []
            for k in range(LATHE_SEGMENTS):
                a = 2 * math.pi * k / LATHE_SEGMENTS
                loop.append(bm.verts.new((x, yc + r * math.cos(a), r * math.sin(a))))
            loops.append(loop)
        faces = []
        for la, lb in zip(loops[:-1], loops[1:]):
            for k in range(LATHE_SEGMENTS):
                k2 = (k + 1) % LATHE_SEGMENTS
                faces.append(bm.faces.new((la[k], la[k2], lb[k2], lb[k])))
        faces.append(bm.faces.new(list(reversed(loops[0]))))
        faces.append(bm.faces.new(loops[-1]))
        for f in faces:
            for loop in f.loops:
                u, v = to_sheet("side", loop.vert.co)
                loop[uvl].uv = (u / SHEET_W, 1.0 - (v - BAND0) / (BAND1 - BAND0))
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bmesh.ops.triangulate(bm, faces=bm.faces)
    bm.to_mesh(ob.data)
    bm.free()


def material():
    img = bpy.data.images.load(os.path.join(WORK, "atlas.png"))
    img.pack()
    img.name = IDENT + "_atlas"
    mat = bpy.data.materials.new(IDENT)
    mat.use_nodes = True
    nt = mat.node_tree
    bsdf = nt.nodes["Principled BSDF"]
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = img
    tex.interpolation = "Linear"
    tex.extension = "EXTEND"
    nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    bsdf.inputs["Metallic"].default_value = 0.0
    bsdf.inputs["Roughness"].default_value = 0.75
    return mat


def build():
    reset()
    big = 4 * max(EXT["x"][1], EXT["y"][1], EXT["z"][1])
    P = D["polys"]
    body = prism("side", P["side"], big, (0, 0, 0))
    intersect(body, prism("depth", P["depth"], big, (math.radians(90), 0, 0)))  # TOP and BOTTOM combined
    intersect(body, prism("front", P["front"], big, (0, math.radians(-90), 0)))
    body.name = IDENT
    body.data.name = IDENT

    bm = bmesh.new()
    bm.from_mesh(body.data)
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=0.05)
    bmesh.ops.dissolve_degenerate(bm, edges=bm.edges, dist=0.05)
    bmesh.ops.dissolve_limit(bm, angle_limit=math.radians(1.0), verts=bm.verts, edges=bm.edges)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bmesh.ops.triangulate(bm, faces=bm.faces)
    bm.to_mesh(body.data)
    bm.free()

    uv_unwrap(body)
    add_lathe(body, D.get("lathe", []))

    # Scale to size and centre on the bounds.
    lo = Vector((min(v.co[i] for v in body.data.vertices) for i in range(3)))
    hi = Vector((max(v.co[i] for v in body.data.vertices) for i in range(3)))
    s = LENGTH_M / max(hi - lo)
    c = (lo + hi) / 2
    for v in body.data.vertices:
        v.co = to_blender((v.co - c) * s)
    body.data.update()

    body.data.materials.clear()  # the converted curve leaves an empty slot
    body.data.materials.append(material())
    for p in body.data.polygons:
        p.material_index = 0
    for p in body.data.polygons:
        p.use_smooth = True
    try:
        body.data.set_sharp_from_angle(angle=math.radians(SMOOTH_ANGLE))
    except AttributeError:
        pass

    tris = len(body.data.polygons)
    nm = non_manifold(body)
    size = [round(v, 4) for v in (hi - lo) * s]
    print(f"BUILD {IDENT}: {tris} triangles, {nm} non-manifold edges, size {size}")
    return body, {"triangles": tris, "non_manifold_edges": nm, "size_m": size}


def to_blender(co):
    """Item space (Y up) -> Blender space, so the glTF exporter (+Y up) writes item space back out."""
    return Vector((co.x, -co.z, co.y))


def non_manifold(ob):
    bm = bmesh.new()
    bm.from_mesh(ob.data)
    n = sum(1 for e in bm.edges if not e.is_manifold)
    bm.free()
    return n


def export(body):
    for o in bpy.context.scene.objects:
        o.select_set(o == body)
    bpy.context.view_layer.objects.active = body
    glb = os.path.join(HERE, IDENT + ".glb")
    bpy.ops.export_scene.gltf(filepath=glb, export_format="GLB", use_selection=True,
                              export_apply=True, export_yup=True, export_texcoords=True,
                              export_normals=True, export_materials="EXPORT", export_image_format="AUTO")
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, IDENT + ".blend"), compress=True)
    return glb


def render(body):
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_EEVEE_NEXT" if "BLENDER_EEVEE_NEXT" in [
        e.identifier for e in bpy.types.RenderSettings.bl_rna.properties["engine"].enum_items] else "BLENDER_EEVEE"
    scene.render.resolution_x, scene.render.resolution_y = 900, 600
    scene.render.film_transparent = False
    world = bpy.data.worlds.new("w")
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.55, 0.57, 0.6, 1)
    world.node_tree.nodes["Background"].inputs["Strength"].default_value = 1.0
    scene.world = world
    sun = bpy.data.objects.new("sun", bpy.data.lights.new("sun", "SUN"))
    sun.data.energy = 3.0
    sun.rotation_euler = (math.radians(50), math.radians(10), math.radians(30))
    scene.collection.objects.link(sun)
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
    cam.data.lens = 60
    scene.collection.objects.link(cam)
    scene.camera = cam
    out = os.path.join(WORK, "renders")
    os.makedirs(out, exist_ok=True)
    # Directions in item space (Y up), converted to Blender space like the mesh.
    shots = {
        "side": (0.0, 0.0, 1.0),
        "back_side": (0.0, 0.0, -1.0),
        "three_quarter": (0.8, 0.45, 0.75),
        "rear_fp": (-1.0, 0.45, 0.25),
        "top": (0.0, 1.0, 0.02),
        "bottom": (0.02, -1.0, 0.3),
        # Close-ups of the front third, where the views disagree most.
        "muzzle_above": ((0.5, 0.9, 0.45), 0.35),
        "muzzle_below": ((0.5, -0.9, 0.45), 0.35),
    }
    for name, d in shots.items():
        d, dist = (d, 0.75) if isinstance(d[0], float) else d
        target = to_blender(Vector((0.12, 0.0, 0.0))) if dist < 0.75 else Vector()
        dvec = to_blender(Vector(d)).normalized()
        cam.location = target + dvec * dist
        cam.rotation_mode = "QUATERNION"
        up = Vector((0, 0, 1)) if abs(dvec.z) < 0.95 else Vector((0, 1, 0))
        cam.rotation_quaternion = look(dvec, up)
        scene.render.filepath = os.path.join(out, name + ".png")
        bpy.ops.render.render(write_still=True)


def look(dvec, up):
    """Quaternion pointing the camera's -Z at the origin from dvec, with its +Y toward up."""
    from mathutils import Matrix
    f = (-dvec).normalized()
    r = f.cross(up).normalized()
    u = r.cross(f)
    m = Matrix((r, u, -f)).transposed()
    return m.to_quaternion()


if __name__ == "__main__":
    body, info = build()
    glb = export(body)
    with open(os.path.join(WORK, "build_report.json"), "w") as f:
        json.dump(info, f, indent=2)
    if RENDER:
        render(body)
    print("WROTE", glb)
