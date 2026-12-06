"""Low-poly headgear from Hunyuan3D reference meshes (caps, ushankas, clown masks).

Run inside Blender AFTER build_human_headgear.py (it replaces those items'
<Sex>_<id>_Head pieces):
    exec(open(r"<this file>").read(), {"__name__": "headgear_ref"})

For each item in REF_ITEMS there is a detailed reference mesh,
SourceAssets/Models/Characters/HeadgearRef/<id>_3d.glb (outside ModFiles), generated from the item's game sprite with
resources/Hunyuan3D-2.1-main/gen_shape.py from a clean three-quarter concept
image (HeadgearRef/clean/<id>.png, made from the sprite). The reference is kept
hidden in the .blend (collection Headgear_References, never exported). From it:
0. orient: yaw with the best left/right symmetry, facing chosen by matching
   the sprite's side silhouette (so +X is forward, Z up);
1. fit: the reference's side-view bounding box is mapped onto the sprite's
   opaque bounding box where the game draws it on the head (same origin and
   scale rules as build_human_headgear.py); the width follows the mean scale,
   widened if needed to clear the head;
2. symmetric: cut at Y=0, keep the +Y half, reduce it (collapse) to about
   half the target face count, snap the cut to Y=0 and mirror, so the left
   and right sides match exactly;
3. clear the head: any vertex closer than HEAD_GAP to the skull is pushed out;
4. texture: the mirrored side projection onto the item's uncut sprite (own
   PNG, Textures/HeadgearRef_<id>.png); points landing on transparent texels
   take the nearest opaque one, so the alpha clip never punches holes.
Objects keep the usual name/props; build_style "headgear_ref" (open meshes:
the generated hats have no bottom).
"""
import math
import os

import bmesh
import bpy
import mathutils
import numpy as np
from mathutils.bvhtree import BVHTree

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Characters"
REF_DIR = os.path.join(HERE, "HeadgearRef")
# The reference GLBs never ship, so they live outside ModFiles (same layout under SourceAssets/Models).
REF_GLB_DIR = os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(HERE))),
                           "SourceAssets", "Models", "Characters", "HeadgearRef")
hg = {"RUN_BUILD": False, "__name__": "human_headgear"}
exec(open(os.path.join(HERE, "build_human_headgear.py"), encoding="utf-8").read(), hg)
base = hg["base"]

REF_ITEMS = {                      # id: target face count
    "captainscap1": 900, "captainscap2": 900, "captainscap3": 900,
    "captainsseparatistcap1": 900, "captainsseparatistcap2": 800,
    "baseballcap": 800, "devcap": 800,
    "clownmask": 1600, "clownmaskunique": 1600,
}
REF_ITEMS = {k: v for k, v in REF_ITEMS.items() if not globals().get("ONLY") or k in globals()["ONLY"]}
SHRINK = {                         # id: size factor (rim height kept, texture unchanged)
    "captainsseparatistcap1": 0.86, "captainsseparatistcap2": 0.9, "devcap": 0.9,
}
HEAD_GAP = 1.0                    # display px kept between skull and hat
SNAP = 0.35                        # display px: cut vertices snapped onto Y=0


def import_reference(ident):
    path = os.path.join(REF_GLB_DIR, f"{ident}_ref.glb")       # 100k-face copy of <id>_3d.glb
    col = base["get_collection"]("Headgear_References")
    name = f"REF_{ident}"
    old = bpy.data.objects.get(name)
    if old is not None:
        bpy.data.objects.remove(old, do_unlink=True)
    before = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=path)
    new = [o for o in bpy.data.objects if o not in before]
    mesh_ob = next(o for o in new if o.type == "MESH")
    mw = mesh_ob.matrix_world.copy()
    mesh_ob.parent = None
    mesh_ob.matrix_world = mw
    mesh_ob.data.transform(mw)
    mesh_ob.matrix_world = mathutils.Matrix.Identity(4)
    for o in new:
        if o is not mesh_ob:
            bpy.data.objects.remove(o, do_unlink=True)
    for c in list(mesh_ob.users_collection):
        c.objects.unlink(mesh_ob)
    col.objects.link(mesh_ob)
    mesh_ob.name = name
    mesh_ob.data.name = name
    mesh_ob.hide_set(True)
    mesh_ob.hide_render = True
    return mesh_ob


def orient_reference(ref_ob, alpha):
    """Turn the reference so it faces +X like the sprite: the generator makes it
    in the concept image's three-quarter view. The yaw is the one with the best
    left/right mirror symmetry; of the two facing directions that gives, keep
    the one whose side silhouette matches the sprite best."""
    from mathutils.kdtree import KDTree
    V = np.array([v.co[:] for v in ref_ob.data.vertices])
    rng = np.random.default_rng(0)
    S = V[rng.choice(len(V), min(4000, len(V)), replace=False)]
    S = S - S.mean(0)
    best = None
    for deg in range(0, 180, 3):
        a = math.radians(deg)
        R = np.array([[math.cos(a), -math.sin(a), 0], [math.sin(a), math.cos(a), 0], [0, 0, 1]])
        P = S @ R.T
        kd = KDTree(len(P))
        for i, p in enumerate(P):
            kd.insert(p, i)
        kd.balance()
        err = sum(kd.find((p[0], -p[1], p[2]))[2] for p in P[::4])
        if best is None or err < best[0]:
            best = (err, deg)
    h, w = alpha.shape
    ys, xs = np.nonzero(alpha)
    target = np.zeros((h, w), bool)
    target[ys, xs] = True

    def iou(deg):
        a = math.radians(deg)
        x = V[:, 0] * math.cos(a) - V[:, 1] * math.sin(a)
        z = V[:, 2]
        u = (x - x.min()) / (np.ptp(x) + 1e-9) * (xs.max() - xs.min()) + xs.min()
        v = (z.max() - z) / (np.ptp(z) + 1e-9) * (ys.max() - ys.min()) + ys.min()
        m = np.zeros((h, w), bool)
        m[np.clip(v.astype(int), 0, h - 1), np.clip(u.astype(int), 0, w - 1)] = True
        m = hg["dilate"](m, 2)
        return (m & target).sum() / max((m | target).sum(), 1)
    deg = best[1]
    deg = deg if iou(deg) >= iou(deg + 180) else deg + 180
    R = mathutils.Matrix.Rotation(math.radians(deg), 4, "Z")
    ref_ob.data.transform(R)
    ref_ob["yaw_applied"] = float(deg)
    return deg


def uncut_texture(it):
    """The sprite's SourceRect as its own PNG, nothing cleared."""
    full = hg["rgba_of"](it["texture"])
    rx, ry, rw, rh = (int(round(v)) for v in it["rect"])
    crop = full[ry:ry + rh, rx:rx + rw].copy()
    name = f"HeadgearRef_{it['id']}.png"
    path = os.path.join(hg["TEX_DIR"], name)
    img = bpy.data.images.get(name)
    if img is not None and tuple(img.size) != (rw, rh):
        bpy.data.images.remove(img)
        img = None
    if img is None:
        img = bpy.data.images.new(name, rw, rh, alpha=True)
    img.pixels.foreach_set(crop[::-1].ravel())
    img.filepath_raw = path
    img.file_format = "PNG"
    img.save()
    img.filepath = path
    img.reload()
    return img, crop


def head_bvh(head):
    """Head mesh in display px, for clearance queries."""
    me = head.ob.data
    verts = [((v.co.x / head.s) - head.cx + head.px, v.co.y / head.s,
              (v.co.z / head.s) - head.cz + head.pz) for v in me.vertices]
    return BVHTree.FromPolygons(verts, [tuple(p.vertices) for p in me.polygons]), verts


def build_low(ref_ob, it, sex, head_sub, img, crop, target):
    head = hg["Head"](sex)
    rh, rw = crop.shape[:2]
    org = (it["origin"][0] * rw, it["origin"][1] * rh)
    sk = it["k"] * hg["HEAD_TEXEL"]
    alpha = crop[..., 3] > 0.5
    rows = np.where(alpha.any(axis=1))[0]
    cols = np.where(alpha.any(axis=0))[0]
    x0, x1 = (cols[0] - org[0]) * sk, (cols[-1] + 1 - org[0]) * sk
    zt, zb = (org[1] - rows[0]) * sk, (org[1] - rows[-1] - 1) * sk

    # 1. fit the reference's side-view box onto the sprite's
    rv = np.array([v.co[:] for v in ref_ob.data.vertices])
    mn, mx = rv.min(0), rv.max(0)
    sx = (x1 - x0) / (mx[0] - mn[0])
    sz = (zt - zb) / (mx[2] - mn[2])
    sy = (sx + sz) * 0.5
    bvh, hverts = head_bvh(head)
    hv = np.array(hverts)
    band = hv[(hv[:, 2] > zb) & (hv[:, 2] < zt)]
    need = (np.abs(band[:, 1]).max() + HEAD_GAP + 0.5) if len(band) else 0.0
    half = max(abs(mn[1]), abs(mx[1])) * sy
    if need > half:
        sy *= need / half
    cy = (mn[1] + mx[1]) * 0.5
    f = SHRINK.get(it["id"], 1.0)
    xc = (x0 + x1) * 0.5

    bm = bmesh.new()
    bm.from_mesh(ref_ob.data)
    for v in bm.verts:
        x, y, z = v.co
        x, z = x0 + (x - mn[0]) * sx, zb + (z - mn[2]) * sz
        v.co = (xc + (x - xc) * f, (y - cy) * sy * f, zb + (z - zb) * f)

    # 2. keep +Y half, reduce, snap the cut, mirror
    geom = bm.verts[:] + bm.edges[:] + bm.faces[:]
    bmesh.ops.bisect_plane(bm, geom=geom, plane_co=(0, 0, 0), plane_no=(0, 1, 0),
                           clear_inner=True)
    tmp = bpy.data.meshes.new("_ref_half")
    bm.to_mesh(tmp)
    bm.free()
    tob = bpy.data.objects.new("_ref_half", tmp)
    bpy.context.scene.collection.objects.link(tob)
    mod = tob.modifiers.new("dec", "DECIMATE")
    mod.ratio = min(1.0, (target / 2) / max(len(tmp.polygons), 1))
    dg = bpy.context.evaluated_depsgraph_get()
    low = bpy.data.meshes.new_from_object(tob.evaluated_get(dg))
    bpy.data.objects.remove(tob, do_unlink=True)
    bpy.data.meshes.remove(tmp)

    bm = bmesh.new()
    bm.from_mesh(low)
    bpy.data.meshes.remove(low)
    # 3. clear the head (on the half, so the mirror stays exact)
    for v in bm.verts:
        p = mathutils.Vector(v.co)
        loc, nrm, _, dist = bvh.find_nearest(p)
        if loc is None:
            continue
        d = p - loc
        if d.dot(nrm) < HEAD_GAP:
            v.co = loc + nrm * HEAD_GAP
    for v in bm.verts:
        if abs(v.co.y) < SNAP or v.co.y < 0:
            v.co.y = 0.0 if abs(v.co.y) < SNAP else abs(v.co.y)
    bmesh.ops.remove_doubles(bm, verts=bm.verts[:], dist=1e-4)
    bmesh.ops.delete(bm, geom=[e for e in bm.edges if not e.link_faces], context="EDGES_FACES")
    bmesh.ops.delete(bm, geom=[v for v in bm.verts if not v.link_faces], context="VERTS")
    bmesh.ops.mirror(bm, geom=bm.verts[:] + bm.edges[:] + bm.faces[:], axis="Y", merge_dist=1e-4)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    verts = [tuple(v.co) for v in bm.verts]
    faces = [tuple(v.index for v in f.verts) for f in bm.faces]
    bm.free()

    # 4. texels: mirrored side projection, transparent -> nearest opaque
    ys, xs = np.nonzero(alpha)
    tex = []
    for x, _, z in verts:
        x, z = xc + (x - xc) / f, zb + (z - zb) / f     # sample the sprite at full size
        tx =min(max(org[0] + x / sk, 0.5), rw - 0.5)
        ty = min(max(org[1] - z / sk, 0.5), rh - 0.5)
        if not alpha[int(ty), int(tx)]:
            i = int(np.argmin((xs + 0.5 - tx) ** 2 + (ys + 0.5 - ty) ** 2))
            tx, ty = xs[i] + 0.5, ys[i] + 0.5
        tex.append((tx, ty))
    part = hg["Part"]()
    part.add(verts, faces, tex)
    return part, head, rw, rh


def build_all():
    items = {it["id"]: it for it in hg["collect_headgear"]() if it["id"] in REF_ITEMS}
    out = {}
    for ident, target in REF_ITEMS.items():
        if not os.path.exists(os.path.join(REF_GLB_DIR, f"{ident}_ref.glb")):
            out[ident] = "no reference"
            continue
        it = items[ident]
        ref = import_reference(ident)
        img, crop = uncut_texture(it)
        orient_reference(ref, crop[..., 3] > 0.5)
        mat = hg["shell_material"](dict(it, id=f"{ident}_ref"), img)
        for sex in ("Male", "Female"):
            dmask, _, _ = base["alpha_of"](os.path.join(base["CONTENT"], f"Human_{sex.lower()}_heads.png"))
            part, head, rw, rh = build_low(ref, it, sex, dmask[0:128, 0:128], img, crop, target)
            col, kind = hg["target_collection"](sex, ident)
            for o in list(col.objects):                  # replace the earlier version
                if o.name.startswith(f"{sex}_{ident}_Head"):
                    bpy.data.objects.remove(o, do_unlink=True)
            ob = hg["to_object"](f"{sex}_{ident}_Head", part, head, [mat], col, rw, rh)
            hg["tag"](ob, it, "headgear_ref")
            ob["sprite_rect"] = [0.0, 0.0, float(rw), float(rh)]
            ob["reference"] = ref.name
            out.setdefault(ident, {})[sex] = len(ob.data.polygons)
    return out


if globals().get("RUN_BUILD", True):
    REF_RESULT = build_all()
