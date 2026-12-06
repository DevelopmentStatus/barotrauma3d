r"""Shared helpers for the textured structure props (door, hatch, ladder).

exec() this file into a namespace (the prop scripts do it for you).

Textures are the ChatGPT reference images in Refs/generated/ (1024 x 1024, two
orthographic views per image on a light-grey background; see Refs/README.md).
Each mesh is UV-mapped straight onto those views:
* Box faces get a planar projection chosen by their normal ("views"); each view
  maps two world axes to pixel coordinates with piecewise-linear axis maps, so a
  frame can be 9-sliced (borders keep their pixel size, spans stretch).
* Tubes get explicit UVs: around = across a pixel strip, along = down it.
"""
import math
import os

import bmesh
import bpy
from mathutils import Vector

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Props"
REF_DIR = os.path.join(HERE, "Refs", "clean")      # Refs/clean_refs.py output
IMG = 1024.0


def axis_map(geo, px, inset=5):
    """Piecewise-linear map from world coordinate breakpoints to pixel breakpoints.
    The outermost pixel breakpoints move `inset` px inwards so edges never sample
    the anti-aliased background around a view."""
    px = list(px)
    d = 1 if px[-1] > px[0] else -1
    px[0] += d * inset
    px[-1] -= d * inset
    pairs = sorted(zip(geo, px))

    def f(t):
        if t <= pairs[0][0]:
            return pairs[0][1]
        for (g0, p0), (g1, p1) in zip(pairs, pairs[1:]):
            if t <= g1:
                return p0 + (p1 - p0) * (t - g0) / (g1 - g0)
        return pairs[-1][1]
    return f


def view(u_axis, u_map, v_axis, v_map):
    """A projection: world axis index (0=X,1=Y,2=Z) + axis map for image x and y."""
    return (u_axis, u_map, v_axis, v_map)


def ref_material(name, ref_png, metallic=0.4, roughness=0.6):
    mat_name = "Prop_" + name
    m = bpy.data.materials.get(mat_name) or bpy.data.materials.new(mat_name)
    m.use_nodes = True
    nt = m.node_tree
    for n in list(nt.nodes):
        if n.type not in ("BSDF_PRINCIPLED", "OUTPUT_MATERIAL"):
            nt.nodes.remove(n)
    bsdf = nt.nodes.get("Principled BSDF")
    path = os.path.join(REF_DIR, ref_png)
    img = bpy.data.images.get(ref_png)
    if img is None or os.path.normcase(bpy.path.abspath(img.filepath)) != os.path.normcase(path):
        img = bpy.data.images.load(path, check_existing=True)
    img.reload()
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = img
    tex.interpolation = "Linear"
    tex.extension = "EXTEND"
    tex.location = (-400, 200)
    nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    bsdf.inputs["Metallic"].default_value = metallic
    bsdf.inputs["Roughness"].default_value = roughness
    # A reused material name may carry old settings (glow, alpha): reset them.
    bsdf.inputs["Emission Strength"].default_value = 0.0
    bsdf.inputs["Emission Color"].default_value = (0, 0, 0, 1)
    bsdf.inputs["Alpha"].default_value = 1.0
    m.surface_render_method = "DITHERED"
    return m


class Mesh:
    """bmesh builder; faces made by box() are projected later, tubes carry UVs."""

    def __init__(self):
        self.bm = bmesh.new()
        self.uv = self.bm.loops.layers.uv.new("UVMap")
        self.explicit = set()
        self.groups = []            # (faces, views) for per-part projections

    # -- boxes ---------------------------------------------------------------
    def box(self, x0, x1, y0, y1, z0, z1, views=None):
        bm = self.bm
        v = [bm.verts.new((x, y, z)) for x in (x0, x1) for y in (y0, y1) for z in (z0, z1)]
        idx = lambda i, j, k: v[i * 4 + j * 2 + k]
        quads = [
            (idx(0, 0, 0), idx(0, 0, 1), idx(0, 1, 1), idx(0, 1, 0)),   # -X
            (idx(1, 0, 0), idx(1, 1, 0), idx(1, 1, 1), idx(1, 0, 1)),   # +X
            (idx(0, 0, 0), idx(1, 0, 0), idx(1, 0, 1), idx(0, 0, 1)),   # -Y
            (idx(0, 1, 0), idx(0, 1, 1), idx(1, 1, 1), idx(1, 1, 0)),   # +Y
            (idx(0, 0, 0), idx(0, 1, 0), idx(1, 1, 0), idx(1, 0, 0)),   # -Z
            (idx(0, 0, 1), idx(1, 0, 1), idx(1, 1, 1), idx(0, 1, 1)),   # +Z
        ]
        faces = [bm.faces.new(q) for q in quads]
        if views is not None:
            self.groups.append((faces, views))
        return faces

    # -- tubes ---------------------------------------------------------------
    def tube(self, pts, r, u_px, v_px, seg=8, caps=True, along="v"):
        """Prism along a polyline. u_px = (x0, x1) pixel strip across the tube,
        v_px = (y0, y1) pixels along its full length (by arc length).
        along="u": the image strip is horizontal instead - v_px is across the
        tube and u_px runs along it."""
        if along == "u":
            return self._tube(pts, r, v_px, u_px, seg, caps, swap=True)
        return self._tube(pts, r, u_px, v_px, seg, caps, swap=False)

    def _tube(self, pts, r, u_px, v_px, seg, caps, swap):
        uvset = (lambda a, b: (b / IMG, 1 - a / IMG)) if swap else (lambda a, b: (a / IMG, 1 - b / IMG))
        bm, uv = self.bm, self.uv
        pts = [Vector(p) for p in pts]
        lens = [0.0]
        for a, b in zip(pts, pts[1:]):
            lens.append(lens[-1] + (b - a).length)
        total = lens[-1] or 1.0
        rings = []
        for i, p in enumerate(pts):
            if i == 0:
                d = pts[1] - pts[0]
            elif i == len(pts) - 1:
                d = pts[-1] - pts[-2]
            else:
                d = (pts[i + 1] - pts[i]).normalized() + (pts[i] - pts[i - 1]).normalized()
            rot = d.to_track_quat("Z", "Y").to_matrix()
            rings.append([bm.verts.new(p + rot @ Vector((r * math.cos(2 * math.pi * k / seg),
                                                          r * math.sin(2 * math.pi * k / seg), 0)))
                          for k in range(seg)])
        for i in range(len(pts) - 1):
            va = v_px[0] + (v_px[1] - v_px[0]) * lens[i] / total
            vb = v_px[0] + (v_px[1] - v_px[0]) * lens[i + 1] / total
            for k in range(seg):
                k2 = (k + 1) % seg
                f = bm.faces.new((rings[i][k], rings[i][k2], rings[i + 1][k2], rings[i + 1][k]))
                # around: 0..seg/2 across the strip and back (front and back of the tube)
                ua = self._around(k, seg, u_px)
                ub = self._around(k + 1, seg, u_px)
                for loop, (u, vv) in zip(f.loops, ((ua, va), (ub, va), (ub, vb), (ua, vb))):
                    loop[uv].uv = uvset(u, vv)
                self.explicit.add(f)
        if caps:
            uc = (u_px[0] + u_px[1]) / 2
            for ring, vv in ((rings[0], v_px[0]), (rings[-1], v_px[1])):
                f = bm.faces.new(list(reversed(ring)) if ring is rings[0] else ring)
                for loop in f.loops:
                    loop[uv].uv = uvset(uc, vv)
                self.explicit.add(f)

    @staticmethod
    def _around(k, seg, u_px):
        t = (k % seg) / seg
        t = 1 - abs(1 - 2 * t)           # 0 -> 1 -> 0 around the circumference
        return u_px[0] + (u_px[1] - u_px[0]) * t

    # -- projection + output ------------------------------------------------
    def project(self, views):
        """views: {"-y": view(...), "+y": ..., "-x", "+x", "-z", "+z"}"""
        assigned = set()
        for faces, vws in self.groups:
            self._project_faces(faces, vws)
            assigned.update(faces)
        rest = [f for f in self.bm.faces if f not in self.explicit and f not in assigned]
        self._project_faces(rest, views)

    def _project_faces(self, faces, views):
        uv = self.uv
        for f in faces:
            n = f.normal if f.normal.length > 0 else Vector((0, 0, 1))
            f.normal_update()
            n = f.normal
            ax = max(range(3), key=lambda i: abs(n[i]))
            key = ("+" if n[ax] > 0 else "-") + "xyz"[ax]
            ua, um, va, vm = views[key]
            for loop in f.loops:
                co = loop.vert.co
                loop[uv].uv = (um(co[ua]) / IMG, 1 - vm(co[va]) / IMG)

    def to_object(self, name, coll, material, views):
        bmesh.ops.recalc_face_normals(self.bm, faces=list(self.bm.faces))
        self.project(views)
        old = bpy.data.meshes.get(name)
        if old:
            old.name = name + "_prev"
        me = bpy.data.meshes.new(name)
        self.bm.to_mesh(me)
        self.bm.free()
        for p in me.polygons:
            p.use_smooth = False
        me.materials.append(material)
        ob = bpy.data.objects.new(name, me)
        coll.objects.link(ob)
        return ob


def fresh_collection(name):
    coll = bpy.data.collections.get(name)
    if coll:
        for ob in list(coll.objects):
            bpy.data.objects.remove(ob, do_unlink=True)
    else:
        coll = bpy.data.collections.new(name)
        bpy.context.scene.collection.children.link(coll)
    return coll


def split_pieces(out):
    """Turn the exported combined GLB into one GLB per item in its folder (Props/<Group>/), which the game loads."""
    import sys
    tools = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(out)), "..", "..", "..", "Tools"))
    if tools not in sys.path:
        sys.path.insert(0, tools)
    from split_model_batches import split_prop_glb
    return split_prop_glb(out)


def export(coll, out, active):
    bpy.ops.object.select_all(action="DESELECT")
    for ob in coll.objects:
        ob.select_set(True)
    bpy.context.view_layer.objects.active = active
    bpy.ops.export_scene.gltf(filepath=out, use_selection=True, export_extras=True,
                              export_apply=True, export_yup=True, export_image_format="AUTO")
    tris = {ob.name: sum(len(p.vertices) - 2 for p in ob.data.polygons) for ob in coll.objects}
    split_pieces(out)
    return {"out": out, "tris": tris,
            "dims": {ob.name: [round(v, 3) for v in ob.dimensions] for ob in coll.objects}}
