"""Build low-poly per-limb human bodies (male + female) for Barotrauma 3D.

Run inside Blender:  exec(open(r"<this file>").read())

Each limb of the vanilla ragdoll (HumanDefaultRagdoll.xml) becomes its own mesh
object. The side profile of every limb is traced from the alpha of its sprite,
and UVs are an orthographic projection along Y onto that same sprite, so the
+Y and -Y sides of the mesh share mirrored UVs.

Conventions (Blender space): Z up, character faces +X, character's left is +Y.
Object origins sit on the joint to the parent limb; the torso origin is the
torso sprite origin. Parenting follows the ragdoll joints.
"""
import math
import os
import xml.etree.ElementTree as ET

import bpy
import numpy as np

CONTENT = r"A:\gameassets\barotrauma3d\build\test-game\Content\Characters\Human"
RAGDOLL = os.path.join(CONTENT, "Ragdolls", "HumanDefaultRagdoll.xml")
TARGET_HEIGHT_M = 1.80
SIDES = 8            # vertices per cross-section ring
ALPHA_CUT = 0.5
UV_EDGE_INSET = 3.0  # sprite px; keeps front/back faces off the dark outline
SEX_OFFSET_Y = {"Male": 0.0, "Female": -1.0}   # where each body stands

# Rings per limb (along its long axis), lateral half-width as a ratio of the
# front/back half-width, and the axis the limb runs along in its sprite.
LIMB_SHAPE = {
    # width_curve: half-width (px) by height (px) above a reference point,
    # because the side sprite's depth says nothing about width. Every knot
    # inside the limb also gets its own ring, so the shape changes where the
    # curve does (shoulder ledge, neck) instead of between coarse rings.
    # Torso reference: the shoulder joint. Waist reference: its own centre.
    "Torso":    dict(rings=9, ratio=None, curve_ref="shoulder", width_curve={
        "Male":   [(-88, 26), (-60, 27), (-30, 29), (-8, 30), (0, 29.5), (5, 27),
                   (9, 22), (12, 15), (15, 10), (45, 10)],
        "Female": [(-88, 22.5), (-60, 22), (-30, 25), (-8, 26), (0, 25.5), (5, 23),
                   (9, 18.5), (12, 12.5), (15, 8.5), (45, 8.5)]}),
    "Waist":    dict(rings=4, ratio=None, curve_ref="self", width_curve={
        "Male":   [(-32, 27), (-20, 30), (-6, 29), (6, 26.5), (16, 24), (32, 20)],
        "Female": [(-32, 31), (-20, 34), (-6, 31), (6, 24), (16, 21.5), (32, 18)]}),
    "Head":     dict(rings=7, ratio={"Male": 0.76, "Female": 0.74}),
    "Arm":      dict(rings=6, ratio={"Male": 0.85, "Female": 0.82}),
    "Forearm":  dict(rings=5, ratio={"Male": 0.85, "Female": 0.82}),
    "Hand":     dict(rings=4, ratio={"Male": 0.45, "Female": 0.42}),
    "Thigh":    dict(rings=6, ratio={"Male": 0.95, "Female": 0.86}),
    "Leg":      dict(rings=6, ratio={"Male": 0.90, "Female": 0.88}),
    # Feet run along X. Width follows a foot outline (fraction of the length
    # from heel to toe -> fraction of full half-width): narrow heel and ankle
    # (kept inside the shin), widest at the ball, rounded toe. Square-ish
    # section with a flat sole and top; toes kept at least min_height px tall.
    "Foot":     dict(rings=9, ratio=None, axis="x", offset=0.5, expo=3.2, min_height=5.0,
                     width={"Male": 9.5, "Female": 8.3},
                     plan=[(0.0, 0.62), (0.3, 0.74), (0.55, 0.92), (0.75, 1.0), (0.92, 0.9), (1.0, 0.78)]),
}


def limb_kind(limb_type):
    for k in ("Forearm", "Arm", "Hand", "Thigh", "Leg", "Foot"):
        if limb_type.endswith(k):
            return k
    return limb_type  # Torso / Waist / Head


# ---------------------------------------------------------------- ragdoll data
def parse_ragdoll():
    root = ET.parse(RAGDOLL).getroot()
    limbs, joints = {}, []
    for el in root.iter():
        tag = el.tag.lower()
        if tag == "limb":
            spr = next(c for c in el if c.tag.lower() == "sprite")
            rect = [float(v) for v in spr.get("SourceRect").split(",")]
            org = [float(v) for v in spr.get("Origin", "0.5,0.5").split(",")]
            limbs[int(el.get("ID"))] = dict(
                id=int(el.get("ID")), type=el.get("Type"),
                scale=float(el.get("Scale", "1")), rect=rect, origin=org,
                head_sheet=bool(spr.get("Texture")))
        elif tag == "joint":
            joints.append(dict(
                a=int(el.get("Limb1")), b=int(el.get("Limb2")),
                anchor_a=[float(v) for v in el.get("Limb1Anchor").split(",")],
                anchor_b=[float(v) for v in el.get("Limb2Anchor").split(",")]))
    return limbs, joints


def solve_layout(limbs, joints, main=0):
    """Limb centres (sprite origins) in px, y up, all limbs at angle 0."""
    pos = {main: np.array([0.0, 0.0])}
    parent, pivot = {main: None}, {main: np.array([0.0, 0.0])}
    pending = list(joints)
    while pending:
        progressed = False
        for j in list(pending):
            for p, c, ap, ac in ((j["a"], j["b"], j["anchor_a"], j["anchor_b"]),
                                 (j["b"], j["a"], j["anchor_b"], j["anchor_a"])):
                if p in pos and c not in pos:
                    world_joint = pos[p] + np.array(ap)
                    pos[c] = world_joint - np.array(ac)
                    parent[c], pivot[c] = p, world_joint
                    pending.remove(j)
                    progressed = True
                    break
        if not progressed:
            break
    return pos, parent, pivot


# ---------------------------------------------------------------- sprite alpha
_alpha_cache = {}


def load_image(path):
    img = bpy.data.images.load(path, check_existing=True)
    return img


def alpha_of(path):
    if path not in _alpha_cache:
        img = load_image(path)
        w, h = img.size
        px = np.empty(w * h * 4, np.float32)
        img.pixels.foreach_get(px)
        _alpha_cache[path] = (px.reshape(h, w, 4)[::-1, :, 3] > ALPHA_CUT, w, h)
    return _alpha_cache[path]


def trace_profile(mask, rect, origin, scale, rings, axis, extra=()):
    """Return (stations, lo, hi, tip_lo, tip_hi) in limb-local px.

    extra: additional stations (limb-local px along the axis) to ring at.

    axis 'z': stations are heights, lo/hi are front-back x extents.
    axis 'x': stations are x positions, lo/hi are z extents.
    """
    rx, ry, rw, rh = (int(round(v)) for v in rect)
    sub = mask[ry:ry + rh, rx:rx + rw]
    ox, oy = origin[0] * rw, origin[1] * rh
    if axis == "z":
        idx = np.where(sub.any(axis=1))[0]          # opaque rows (top->down)
    else:
        idx = np.where(sub.any(axis=0))[0]          # opaque columns
    first, last = idx[0], idx[-1]
    span = last - first
    inset = max(1.0, span * 0.06)
    samples = list(np.linspace(first + inset, last - inset, rings))
    for e in extra:   # station -> sprite row/column
        s = (oy - e / scale - 0.5) if axis == "z" else (ox + e / scale - 0.5)
        if first + inset < s < last - inset and all(abs(s - t) > 1.5 for t in samples):
            samples.append(s)
    samples.sort()
    stations, lo, hi = [], [], []
    for s in samples:
        cols = np.array([], dtype=int)
        for grow in (1, 3, 6):                      # widen the band over gaps
            a, b = int(math.floor(s)) - grow, int(math.floor(s)) + 1 + grow
            band = sub[max(a, 0):b, :] if axis == "z" else sub[:, max(a, 0):b].T
            cols = np.where(band.any(axis=0))[0]
            if cols.size:
                break
        if cols.size == 0:                          # sprite has a gap here: no ring
            continue
        c0, c1 = cols[0] + 1.0, max(cols[-1], cols[0] + 1.0)   # 1px inside the silhouette
        if axis == "z":
            stations.append(-(s + 0.5 - oy) * scale)
            lo.append((c0 - ox) * scale)
            hi.append((c1 - ox) * scale)
        else:
            stations.append((s + 0.5 - ox) * scale)
            lo.append(-(c1 - oy) * scale)          # image rows -> z (up)
            hi.append(-(c0 - oy) * scale)
    if axis == "z":
        tip_a, tip_b = -(first + 0.5 - oy) * scale, -(last + 0.5 - oy) * scale
    else:
        tip_a, tip_b = (first + 0.5 - ox) * scale, (last + 0.5 - ox) * scale
    return stations, lo, hi, tip_a, tip_b


# ---------------------------------------------------------------- mesh build
def ring_points(c, r, lat, offset=0.0, expo=2.0):
    """SIDES points (u, w) around a cross-section. u runs along the sprite's
    depth axis (front/back, or up/down for feet), w along Y. offset=0.5 puts
    flat faces at the u extremes instead of vertices; expo>2 squares the shape
    (superellipse). Extremes are normalised to reach c±r and ±lat exactly."""
    ts = [2 * math.pi * (k + offset) / SIDES for k in range(SIDES)]
    sp = lambda v: math.copysign(abs(v) ** (2.0 / expo), v)
    cmax = max(abs(sp(math.cos(t))) for t in ts)
    smax = max(abs(sp(math.sin(t))) for t in ts)
    return [(c + r * sp(math.cos(t)) / cmax, lat * sp(math.sin(t)) / smax) for t in ts]


def ring_arc_positions(ring, c, offset):
    """For each ring point, the 0..1 arc position from the u-max end to the
    u-min end along its own side. Mirror points (+Y/-Y) get the same value."""
    half = SIDES // 2
    if offset == 0:
        path = [ring[0]] + ring[1:half] + [ring[half]]
        side = list(range(0, half + 1))
    else:
        mid = lambda p, q: ((p[0] + q[0]) * 0.5, (p[1] + q[1]) * 0.5)
        path = [mid(ring[-1], ring[0])] + ring[0:half] + [mid(ring[half - 1], ring[half])]
        side = list(range(0, half))
    arc = [0.0]
    for i in range(1, len(path)):
        arc.append(arc[-1] + math.dist(path[i], path[i - 1]))
    pos = {}
    for idx, k in enumerate(side):
        pos[k] = arc[idx if offset == 0 else idx + 1] / max(arc[-1], 1e-9)
    out = []
    for k in range(SIDES):
        if k not in pos:
            k = int(round(SIDES - k - 2 * offset)) % SIDES   # mirror across Y
        out.append(pos[k])
    return out


def build_limb_geometry(prof, axis, lateral, scale=1.0, offset=0.0, expo=2.0, geo_lohi=None,
                        uv_inset=None, pole_uv_inset=0.0):
    """Rings of SIDES verts plus two pole verts. Returns verts (px, local to
    limb centre, (x, y, z)), faces, and per-vertex projection points used for
    UVs (pulled UV_EDGE_INSET px inside the silhouette).

    geo_lohi: optional (lo, hi) lists to shape the mesh with instead of the
    silhouette; UVs always stay on the silhouette so they never leave the art."""
    stations, lo, hi, tip_a, tip_b = prof
    glo, ghi = geo_lohi if geo_lohi else (lo, hi)
    verts, faces, uvpts = [], [], []
    for st, a, b, ga, gb, lat in zip(stations, lo, hi, glo, ghi, lateral):
        c, r = (a + b) * 0.5, (b - a) * 0.5
        inset = UV_EDGE_INSET if uv_inset is None else uv_inset
        r_uv = max(r - inset * scale, r * 0.5)
        ring = ring_points((ga + gb) * 0.5, max((gb - ga) * 0.5, 0.5), max(lat, 0.5), offset, expo)
        arcpos = ring_arc_positions(ring, c, offset)
        for k in range(SIDES):
            u, w = ring[k]
            verts.append((u, w, st) if axis == "z" else (st, w, u))
            # Mirrored wrap: same arc position on +Y and -Y sides -> same UV.
            u2 = c + r_uv * (1.0 - 2.0 * arcpos[k])
            uvpts.append((u2, 0.0, st) if axis == "z" else (st, 0.0, u2))
    n = len(stations)
    for i in range(n - 1):
        for k in range(SIDES):
            a0, a1 = i * SIDES + k, i * SIDES + (k + 1) % SIDES
            b0, b1 = a0 + SIDES, a1 + SIDES
            faces.append((a0, a1, b1, b0))
    c0 = (glo[0] + ghi[0]) * 0.5
    c1 = (glo[-1] + ghi[-1]) * 0.5
    pole_a = len(verts)
    verts.append((c0, 0.0, tip_a) if axis == "z" else (tip_a, 0.0, c0))
    pole_b = len(verts)
    verts.append((c1, 0.0, tip_b) if axis == "z" else (tip_b, 0.0, c1))
    # Pole UVs, optionally pulled inside the sprite's end rows/columns.
    d = pole_uv_inset * scale
    for p, sign in ((verts[pole_a], -1.0), (verts[pole_b], 1.0)):
        uvpts.append((p[0], 0.0, p[2] + sign * d) if axis == "z" else (p[0] - sign * d, 0.0, p[2]))
    last = (n - 1) * SIDES
    for k in range(SIDES):
        k1 = (k + 1) % SIDES
        faces.append((pole_a, k1, k))
        faces.append((pole_b, last + k, last + k1))
    # Orient outward. The ring runs front->left (z axis) or top->left (x axis);
    # either way its winding normal opposes the station direction, so flip.
    faces = [tuple(reversed(f)) for f in faces]
    return verts, faces, uvpts


def get_collection(name):
    col = bpy.data.collections.get(name)
    if col is None:
        col = bpy.data.collections.new(name)
        bpy.context.scene.collection.children.link(col)
    return col


def make_material(name, image_path):
    mat = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = load_image(image_path)
    tex.interpolation = "Closest"
    tex.extension = "CLIP"
    bsdf.inputs["Roughness"].default_value = 0.8
    nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    out.location, bsdf.location, tex.location = (300, 0), (0, 0), (-350, 0)
    return mat


def build_body(sex, limbs, joints, px_to_m=None):
    tex_body = os.path.join(CONTENT, f"Human_{sex.lower()}.png")
    tex_head = os.path.join(CONTENT, f"Human_{sex.lower()}_heads.png")
    mat_body = make_material(f"M_{sex}_Body", tex_body)
    mat_head = make_material(f"M_{sex}_Head", tex_head)

    pos, parent, pivot = solve_layout(limbs, joints)

    # Trace every limb profile first (px, limb-local).
    left_arm = next(l for l, L in limbs.items() if L["type"] == "LeftArm")
    shapes = {}
    for lid, L in limbs.items():
        kind = limb_kind(L["type"])
        spec = LIMB_SHAPE[kind]
        path = tex_head if L["head_sheet"] else tex_body
        mask, iw, ih = alpha_of(path)
        axis = spec.get("axis", "z")
        extra, zs = (), 0.0
        if "width_curve" in spec:
            zs = pivot[left_arm][1] - pos[lid][1] if spec["curve_ref"] == "shoulder" else 0.0
            extra = [k + zs for k, _ in spec["width_curve"][sex]]
        prof = trace_profile(mask, L["rect"], L["origin"], L["scale"], spec["rings"], axis, extra)
        if "width_curve" in spec:
            xs, ys = zip(*spec["width_curve"][sex])
            lateral = [float(np.interp(st - zs, xs, ys)) for st in prof[0]]
        elif "plan" in spec:
            fx, fy = zip(*spec["plan"])
            heel, toe = prof[3], prof[4]
            lateral = [spec["width"][sex] * float(np.interp((st - heel) / (toe - heel), fx, fy))
                       for st in prof[0]]
        else:
            lateral = [(b - a) * 0.5 * spec["ratio"][sex] for a, b in zip(prof[1], prof[2])]
        geo_lohi = None
        if "min_height" in spec:
            mh = spec["min_height"]
            geo_lohi = (list(prof[1]), [max(b, a + mh) for a, b in zip(prof[1], prof[2])])
        shapes[lid] = dict(prof=prof, axis=axis, lateral=lateral, img=(iw, ih), path=path,
                           offset=spec.get("offset", 0.0), expo=spec.get("expo", 2.0),
                           geo_lohi=geo_lohi)

    by_type = {L["type"]: lid for lid, L in limbs.items()}

    # Lateral (Y) offsets of the arm and leg chains, in px.
    torso, waist = by_type["Torso"], by_type["Waist"]
    shoulder_z = pivot[by_type["LeftArm"]][1] - pos[torso][1]
    st = shapes[torso]["prof"][0]
    torso_lat = float(np.interp(-shoulder_z, [-s for s in st], shapes[torso]["lateral"]))
    arm_lat = max(shapes[by_type["LeftArm"]]["lateral"])
    shoulder_y = torso_lat * 0.88 + arm_lat * 0.40
    hip_y = max(shapes[waist]["lateral"]) * 0.50
    y_off = {}
    for lid, L in limbs.items():
        kind = limb_kind(L["type"])
        side = 1.0 if L["type"].startswith("Left") else -1.0
        if kind in ("Arm", "Forearm", "Hand"):
            y_off[lid] = side * shoulder_y
        elif kind in ("Thigh", "Leg", "Foot"):
            y_off[lid] = side * hip_y
        else:
            y_off[lid] = 0.0

    # World-space px geometry, to find height and floor.
    geo = {}
    for lid, S in shapes.items():
        geo[lid] = build_limb_geometry(S["prof"], S["axis"], S["lateral"], limbs[lid]["scale"],
                                       S["offset"], S["expo"], S["geo_lohi"])
    zmin = min(pos[l][1] + p[2] for l, (v, _, _) in geo.items() for p in v)
    zmax = max(pos[l][1] + p[2] for l, (v, _, _) in geo.items() for p in v)
    if px_to_m is None:
        px_to_m = TARGET_HEIGHT_M / (zmax - zmin)

    col = get_collection(f"Human_{sex}")
    for ob in list(col.objects):
        bpy.data.objects.remove(ob, do_unlink=True)
    root = bpy.data.objects.new(f"{sex}_Root", None)
    root.empty_display_type = "ARROWS"
    root.empty_display_size = 0.3
    root.location = (0.0, SEX_OFFSET_Y[sex], 0.0)
    col.objects.link(root)

    def to_world(lid, p):   # px limb-local -> metres, relative to root
        return ((pos[lid][0] + p[0]) * px_to_m,
                (y_off[lid] + p[1]) * px_to_m,
                (pos[lid][1] + p[2] - zmin) * px_to_m)

    objs = {}
    for lid in sorted(limbs):
        L, S = limbs[lid], shapes[lid]
        verts_px, faces, uv_px = geo[lid]
        pv = pivot[lid]
        piv_w = (pv[0] * px_to_m, y_off[lid] * px_to_m + SEX_OFFSET_Y[sex], (pv[1] - zmin) * px_to_m)
        verts = []
        for p in verts_px:
            w = to_world(lid, p)
            verts.append((w[0] - piv_w[0], w[1] + SEX_OFFSET_Y[sex] - piv_w[1], w[2] - piv_w[2]))
        name = f"{sex}_{L['type']}"
        me = bpy.data.meshes.get(name)
        if me is not None:
            bpy.data.meshes.remove(me)
        me = bpy.data.meshes.new(name)
        me.from_pydata(verts, [], faces)
        # Side projection UVs: sprite pixel = origin + local (x, -z) / scale.
        uv = me.uv_layers.new(name="UVMap")
        iw, ih = S["img"]
        rx, ry, rw, rh = L["rect"]
        ox, oy = rx + L["origin"][0] * rw, ry + L["origin"][1] * rh
        sc = L["scale"]
        for loop in me.loops:
            x, _, z = uv_px[loop.vertex_index]
            px_x, px_y = ox + x / sc, oy - z / sc
            uv.data[loop.index].uv = (px_x / iw, 1.0 - px_y / ih)
        me.materials.append(mat_head if L["head_sheet"] else mat_body)
        for poly in me.polygons:
            poly.use_smooth = True
        me.validate()
        me.update()
        ob = bpy.data.objects.new(name, me)
        ob.location = piv_w
        ob["limb_id"] = lid
        ob["limb_type"] = L["type"]
        ob["sprite_rect"] = list(L["rect"])
        ob["px_to_m"] = px_to_m
        ob["sprite_centre_px"] = [float(pos[lid][0]), float(pos[lid][1])]
        ob["pivot_px"] = [float(pivot[lid][0]), float(pivot[lid][1])]
        col.objects.link(ob)
        objs[lid] = ob

    # Parent along the ragdoll joints, keeping world transforms.
    bpy.context.view_layer.update()
    for lid, ob in objs.items():
        par = objs[parent[lid]] if parent[lid] is not None else root
        mw = ob.matrix_world.copy()
        ob.parent = par
        ob.matrix_parent_inverse = par.matrix_world.inverted()
        ob.matrix_world = mw
    return px_to_m, objs


def build_all():
    sc = bpy.context.scene
    sc.unit_settings.system = "METRIC"
    sc.unit_settings.scale_length = 1.0
    limbs, joints = parse_ragdoll()
    s, male = build_body("Male", limbs, joints)
    _, female = build_body("Female", limbs, joints, px_to_m=s)
    stray = bpy.data.collections.get("Collection")
    if stray is not None and not stray.objects and not stray.children:
        bpy.data.collections.remove(stray)
    tris = {sex: sum(len(p.vertices) - 2 for o in objs.values() for p in o.data.polygons)
            for sex, objs in (("Male", male), ("Female", female))}
    return {"px_to_m": s, "limbs": len(limbs), "tris": tris}


if globals().get("RUN_BUILD", True):
    BUILD_RESULT = build_all()
