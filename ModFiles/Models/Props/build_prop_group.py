r"""Build one group of textured low-poly props (sprite fronts extruded to measured depth) and export its GLB.

Run `python Refs/groups/prep_group.py <group>` first (plain Python), then inside Blender:
    GROUP = "power"
    exec(open(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props\build_prop_group.py").read())
(GROUP defaults to "storage"; the build_prop_<group>.py wrappers set it for you.)

Each item is its vanilla sprite extruded from the wall:
* the front silhouette comes from the sprite's alpha, row by row, merged into bands;
  holes inside a row are filled except for the open racks (HOLLOW);
* the depth of each band comes from the ChatGPT side view (prep's depth_rows);
* on the open shelves (RECESSED) the sprite's near-black areas are set back to a thin
  back panel, so the shelves have real depth; on loaders (BAYS) the see-through ammo bay
  inside the outline is set back the same way;
* texture = Refs/groups/<group>/atlas/NN_id.png: the front faces show the sprite, the
  sides show the generated side view, tops and bottoms repeat the band's edge row.
Scale: 0.005 m per sprite px (stock item scale 0.5). Blender Z up; the wall is Y = 0
and the item sticks out along -Y; origin = centre of the sprite on the wall plane
(the item's position in the game), like WallItems.glb.
Objects are named in CamelCase (SteelCabinet, JunctionBox, ...), each with a `prop`
extra holding the game identifier.
"""
import json
import os

import bpy

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Props"
C = {"__name__": "common"}
exec(open(os.path.join(HERE, "build_prop_common.py"), encoding="utf-8").read(), C)
Mesh, view, axis_map = C["Mesh"], C["view"], C["axis_map"]

GROUP = globals().get("GROUP", "storage")
CONFIG = {
    "storage": {"out": "Storage.glb", "hollow": {"railgunshellrack"},
                "recessed": {"crateshelf", "coilgunammoshelf", "oxygentankshelf2"},
                "names": {"toxcabinet": "ToxCabinet", "medcabinet": "MedCabinet",
                          "mediumwindowedsteelcabinet": "MediumWindowedSteelCabinet",
                          "oxygentankshelf2": "OxygenTankShelf", "loosepanel2": "LoosePanel2"}},
    # Every group builds two-view hulls (build_hull), not stacked rows; "hull": False brings rows back.
    # Power's ethanol generator is modelled from parts instead.
    "power": {"out": "Power.glb", "hollow": set(), "recessed": set(),
              "names": {"reactor1": "Reactor", "ethanolpowergenerator": "EthanolPowerGenerator"},
              # The ethanol generator is modelled from parts (build_prop_power_ethanolgenerator.py), not rows.
              "custom": {"ethanolpowergenerator": ("build_prop_power_ethanolgenerator.py", "build_ethanolgenerator")}},
    "command": {"out": "Command.glb", "hollow": set(), "recessed": set(),
                "names": {"navterminal": "NavTerminal", "shuttlenavterminal": "ShuttleNavTerminal",
                          "camera": "SecurityCamera"},
                # The periscope and its base are modelled from parts (build_prop_command_periscope.py), not rows.
                "custom": {"periscope": ("build_prop_command_periscope.py", "build_periscope"),
                           "blankperiscope": ("build_prop_command_periscope.py", "build_periscope")}},
    # The oxygen generator is modelled from parts (build_prop_machines_oxygenerator.py), not rows.
    "machines": {"out": "Machines.glb", "hollow": set(), "recessed": set(), "names": {},
                 "custom": {"oxygenerator": ("build_prop_machines_oxygenerator.py", "build_oxygenerator")}},
    # Bunk: built at stock scale 0.5 but its item scale is 1, so 0.45 m here is 0.9 m in the game.
    "lights": {"out": "Lights.glb", "hollow": {"bunk"}, "recessed": set(), "names": {},
               "depth": {"bunk": 0.45},
               # Items kept on the old row build (the user preferred the old bunk).
               "rows": {"bunk"}},
    # Turrets: base and barrel parts (prep_group.py), rows centred in depth; the discharge coil's
    # side view came from a stacked layout and measures far too deep.
    "turrets": {"out": "Turrets.glb", "hollow": set(), "recessed": set(), "names": {},
                "centre_rows": True, "depth": {"dischargecoil": 0.4}},
    # The 35 signal logic modules: no references, a fixed 4 cm depth (prep_group.FIXED_DEPTH), one shared atlas.
    "logic": {"out": "Logic.glb", "hollow": set(), "recessed": set(), "names": {}},
    # The text display: no reference, a fixed 5 cm depth like the logic modules. Its screen and text are the
    # stock draw's light sprite and label, overlaid on the model's front by the renderer.
    "displays": {"out": "Displays.glb", "hollow": set(), "recessed": set(), "names": {"textdisplay": "TextDisplay"}},
    "electrical": {"out": "Electrical.glb", "hollow": set(), "recessed": set(),
                   "names": {"lightcomponent90": "LightComponent90", "lightcomponentround": "LightComponentRound"},
                   # Turned round (vertical axis) instead of extruded: the hanging detectors and the round lamp.
                   "round": {"oxygendetector", "waterdetector", "smokedetector", "motiondetector", "lightcomponentround"}},
    "loaders": {"out": "Loaders.glb", "hollow": set(), "recessed": {"depthchargeloader"},
                "bays": {"railgunloadersmall", "coilgunloader", "chaingunloader", "flakcannonloader", "pulselaserloader"},
                "names": {}},
}[GROUP]
SRC = os.path.join(HERE, "Refs", "groups", GROUP)
OUT = os.path.join(HERE, CONFIG["out"])
COLL = "Prop_" + GROUP.capitalize()
M = 0.005
HOLLOW = CONFIG["hollow"]
RECESSED = CONFIG["recessed"]
BAYS = CONFIG.get("bays", set())
CENTRE_ROWS = CONFIG.get("centre_rows", False)
ROUND = CONFIG.get("round", set())
ROUND_SIDES = 12


def prism(m, x, y, r, z0, z1, views, sides=ROUND_SIDES):
    """A vertical n-sided prism (radius r around (x, y), from z0 up to z1), UV-projected like a box."""
    bm = m.bm
    import math
    ring = lambda z: [bm.verts.new((x + r * math.cos(2 * math.pi * (k + 0.5) / sides),
                                    y + r * math.sin(2 * math.pi * (k + 0.5) / sides), z)) for k in range(sides)]
    lo, hi = ring(z0), ring(z1)
    faces = [bm.faces.new((lo[k], lo[(k + 1) % sides], hi[(k + 1) % sides], hi[k])) for k in range(sides)]
    faces.append(bm.faces.new(list(reversed(lo))))
    faces.append(bm.faces.new(hi))
    m.groups.append((faces, views))
BACK_PANEL = 0.03


def object_name(p):
    """CamelCase of the sheet label ("Medium steel cabinet" -> MediumSteelCabinet) unless overridden."""
    return CONFIG["names"].get(p["id"]) or "".join(w[:1].upper() + w[1:] for w in p["name"].split())


def segments(p, r):
    """[(x0, x1, recessed)] for sprite row r."""
    if p["id"] in BAYS:
        # Gaps inside the outline are a recess with a thin back panel (ammo bays), not holes.
        runs, outline = p["runs_solid"][r], p["runs"][r]
        if not outline:
            return []
        a, b = outline[0][0], outline[-1][1]
        out, x = [], a
        for ra, rb in runs:
            if ra > x:
                out.append((x, ra, True))
            out.append((ra, rb, False))
            x = rb
        if x < b:
            out.append((x, b, True))
        # Slivers inside the bay (cables, hanging parts) fold into the recess; neighbours of one kind merge.
        merged = []
        for sa, sb, rec in out:
            rec = rec or (sb - sa < 6 and a < sa and sb < b)
            if merged and merged[-1][2] == rec:
                merged[-1] = (merged[-1][0], sb, rec)
            else:
                merged.append((sa, sb, rec))
        return [seg for seg in merged if seg[1] - seg[0] >= 2]
    runs = p["runs"][r]
    if not runs:
        return []
    if p["id"] not in HOLLOW:
        runs = [[runs[0][0], runs[-1][1]]]
    if p["id"] not in RECESSED or not p["dark"][r]:
        return [(a, b, False) for a, b in runs]
    out = []
    for a, b in runs:
        x = a
        for da, db in p["dark"][r]:
            da, db = max(da, a), min(db, b)
            if db - da < 8:
                continue
            if da > x:
                out.append((x, da, False))
            out.append((da, db, True))
            x = db
        if x < b:
            out.append((x, b, False))
    return out


def same(s1, s2, tol=2):
    return len(s1) == len(s2) and all(
        abs(a[0] - b[0]) <= tol and abs(a[1] - b[1]) <= tol and a[2] == b[2] for a, b in zip(s1, s2))


def build(stem, p, coll):
    w, h = p["px"]
    # Origin: the sprite's origin (the item's position); a turret barrel's is its rotation pivot.
    cx, cy = p.get("origin", [w / 2, h / 2])
    X = lambda px: (px - cx) * M
    Z = lambda py: (cy - py) * M
    fx0, fy0, fx1, fy1 = p["front"]
    sx0, _, sx1, _ = p["side"]
    D = p["depth_m"]
    rmax = 0.0
    if p["id"] in ROUND:
        # Turned shapes: each row is a ring as wide as the sprite's row, so the depth is the widest row.
        rmax = max(((r[-1][1] - r[0][0]) * M / 2 for r in p["runs"] if r), default=0.05)
        D = 2 * rmax
        p["depth_rows"] = [0.0] * h
    if p["id"] in CONFIG.get("depth", {}):
        # A depth set by hand (the side view drew it too shallow): scale the measured profile to it.
        k = CONFIG["depth"][p["id"]] / D
        D *= k
        p["depth_rows"] = [d * k for d in p["depth_rows"]]
    ax = lambda px: fx0 + (fx1 - fx0) * px / w           # sprite px -> atlas px
    ay = lambda py: fy0 + (fy1 - fy0) * py / h
    fu = axis_map([X(0), X(w)], [fx0, fx1], inset=0)
    fv = axis_map([Z(h), Z(0)], [fy1, fy0], inset=0)
    su = axis_map([-D, 0.0], [sx0, sx1], inset=4)
    # A part (turret base or barrel) covers only some of the composite's side-view rows.
    sv0, sv1 = p.get("side_v", [fy0, fy1])
    sv = axis_map([Z(h), Z(0)], [sv1, sv0], inset=2)

    # Merge rows into bands of equal segments and similar depth.
    bands, cur = [], None
    for r in range(h):
        seg, d = segments(p, r), p["depth_rows"][r]
        tol = 8 if p["id"] in BAYS else 5 if p["id"] in RECESSED else 2
        if cur and same(cur["seg"], seg, tol) and abs(cur["d"] - d) <= 0.012:
            cur["r1"] = r + 1
            continue
        if cur and cur["seg"]:
            bands.append(cur)
        cur = {"r0": r, "r1": r + 1, "seg": seg, "d": d}
    if cur and cur["seg"]:
        bands.append(cur)

    m = Mesh()
    for b in bands:
        top, bot = ay(b["r0"]) + 1.5, ay(b["r1"]) - 1.5
        const = lambda row: axis_map([-D, 0.0], [row, row], inset=0)
        views = {"-y": view(0, fu, 2, fv), "+y": view(0, fu, 2, fv),
                 "-x": view(1, su, 2, sv), "+x": view(1, su, 2, sv),
                 "+z": view(0, fu, 1, const(top)), "-z": view(0, fu, 1, const(bot))}
        if p["id"] in ROUND:
            # One ring per band around the row's outline, its back touching the wall (Y = 0).
            a, c = b["seg"][0][0], b["seg"][-1][1]
            prism(m, (X(a) + X(c)) / 2, -rmax, (c - a) * M / 2, Z(b["r1"]), Z(b["r0"]), views)
            continue
        for a, c, recessed in b["seg"]:
            depth = BACK_PANEL if recessed else b["d"]
            if CENTRE_ROWS:
                # Round hull-mounted parts: each row's depth is centred on the item's mid-depth.
                m.box(X(a), X(c), -(D + depth) / 2, -(D - depth) / 2, Z(b["r1"]), Z(b["r0"]), views=views)
            else:
                m.box(X(a), X(c), -depth, 0.0, Z(b["r1"]), Z(b["r0"]), views=views)
    name = object_name(p)
    mat = C["ref_material"](name, os.path.join(SRC, "atlas", p.get("atlas", stem + ".png")), metallic=0.5, roughness=0.55)
    full = {"-y": view(0, fu, 2, fv), "+y": view(0, fu, 2, fv), "-x": view(1, su, 2, sv),
            "+x": view(1, su, 2, sv), "+z": view(0, fu, 1, su), "-z": view(0, fu, 1, su)}
    ob = m.to_object(name, coll, mat, full)
    ob["prop"] = p["id"]
    ob["depth_m"] = round(D, 3)
    ob["source_px"] = p.get("source", p["px"])          # the game sprite's size (finds a barrel's draw)
    return ob


HULL_SHARP_DEG = 35          # hull edges sharper than this stay creased; gentler ones shade smooth


def _temp_mat(name):
    return bpy.data.materials.get(name) or bpy.data.materials.new(name)


def _prism_object(name, ring_pairs, mat):
    """One closed object of prisms, each from two matching rings of 3D points (caps triangulated)."""
    import bmesh
    bm = bmesh.new()
    for ring_a, ring_b in ring_pairs:
        a = [bm.verts.new(co) for co in ring_a]
        b = [bm.verts.new(co) for co in ring_b]
        n = len(a)
        for k in range(n):
            bm.faces.new((a[k], a[(k + 1) % n], b[(k + 1) % n], b[k]))
        caps = [bm.faces.new(a), bm.faces.new(list(reversed(b)))]
        bmesh.ops.triangulate(bm, faces=caps, quad_method="BEAUTY", ngon_method="EAR_CLIP")
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    me.materials.append(mat)
    ob = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(ob)
    return ob


def _simplify(pts, eps):
    """Douglas-Peucker on a 2D polyline (end points kept)."""
    if len(pts) < 3:
        return pts
    (x0, y0), (x1, y1) = pts[0], pts[-1]
    dx, dy = x1 - x0, y1 - y0
    norm = (dx * dx + dy * dy) ** 0.5 or 1.0
    dists = [abs(dy * (x - x0) - dx * (y - y0)) / norm for x, y in pts[1:-1]]
    i = max(range(len(dists)), key=dists.__getitem__)
    if dists[i] <= eps:
        return [pts[0], pts[-1]]
    return _simplify(pts[:i + 2], eps)[:-1] + _simplify(pts[i + 1:], eps)


def _lathe_object(name, p, X, Z, mat, sides=16):
    """Round items: the sprite's row widths as a radius profile (simplified, sloped between points)
    turned about a vertical axis whose back touches the wall. Returns (object, depth)."""
    import bmesh
    import math
    prof = []
    for r, runs in enumerate(p["runs"]):
        if runs:
            prof.append((runs[0][0], runs[-1][1], r))
    cxs = sum((a + b) / 2 for a, b, _ in prof) / len(prof)
    pts = [((b - a) / 2, r + 0.5) for a, b, r in prof]
    pts = [(pts[0][0], prof[0][2])] + pts + [(pts[-1][0], prof[-1][2] + 1)]
    pts = _simplify(pts, 0.75)
    rmax = max(r for r, _ in pts) * M
    bm = bmesh.new()
    rings = []
    for rad, row in pts:
        rr = max(rad, 0.5) * M
        rings.append([bm.verts.new((X(cxs) + rr * math.cos(2 * math.pi * (k + .5) / sides),
                                    -rmax + rr * math.sin(2 * math.pi * (k + .5) / sides), Z(row)))
                      for k in range(sides)])
    for a, b in zip(rings, rings[1:]):
        for k in range(sides):
            bm.faces.new((a[k], a[(k + 1) % sides], b[(k + 1) % sides], b[k]))
    bm.faces.new(rings[0])
    bm.faces.new(list(reversed(rings[-1])))
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    me.materials.append(mat)
    ob = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(ob)
    return ob, 2 * rmax


def build_hull(stem, p, coll):
    """No rows. Each item is the sprite's front outline pushed back through the depth, intersected with
    the side view's outline pushed across the width (a two-view visual hull), so slopes, bevels and round
    shaft housings come out as drawn with no stepped layers. Round items (ROUND) are turned from the
    sprite's width profile instead. Recesses are cut in: see-through holes right through (HOLLOW),
    near-black areas (RECESSED) and faded ammo bays (BAYS) back to a thin back panel.
    Faces facing sideways show the side view; the rest, and every recess wall, show the sprite.
    Edges under HULL_SHARP_DEG shade smooth."""
    import bmesh
    import math
    w, h = p["px"]
    cx, cy = p.get("origin", [w / 2, h / 2])
    X = lambda px: (px - cx) * M
    Z = lambda py: (cy - py) * M
    fx0, fy0, fx1, fy1 = p["front"]
    sx0, _, sx1, _ = p["side"]
    D = p["depth_m"]
    if p["id"] in CONFIG.get("depth", {}):
        D = CONFIG["depth"][p["id"]]
    oy, hc = p.get("rows", [0, h])
    pad = 0.02
    mat_a, mat_b = _temp_mat("_hull_shell"), _temp_mat("_hull_cut")

    temps = []
    if p["id"] in ROUND:
        shape, D = _lathe_object("_hull_lathe", p, X, Z, mat_a)
        temps.append(shape)
    else:
        shape = _prism_object("_hull_front", [
            ([(X(x), pad, Z(y)) for x, y in poly], [(X(x), -D - pad, Z(y)) for x, y in poly])
            for poly in p["front_poly"]], mat_a)
        if CENTRE_ROWS:
            # Turrets: the side view's barrel and base can be separate shapes, so its single outline may
            # miss a part. Use the part's per-row depths centred on mid-depth instead (as the row build
            # did), simplified into sloped runs.
            k = D / p["depth_m"]
            ds = [max(d * k, 0.01) for d in p["depth_rows"]]
            # (half depth m, height m from the part's top), simplified to 4 mm.
            half = _simplify([(ds[0] / 2, 0.0)] + [(d / 2, (r + 0.5) * M) for r, d in enumerate(ds)]
                             + [(ds[-1] / 2, h * M)], 0.004)
            side_ring = ([(-D / 2 + r, Z(t / M)) for r, t in half]
                         + [(-D / 2 - r, Z(t / M)) for r, t in reversed(half)])
        else:
            side_ring = [(-D * (1 - td), Z(tr * hc - oy)) for td, tr in p["side_poly"][0]]
        side = _prism_object("_hull_side", [([(X(0) - pad, y, z) for y, z in side_ring],
                                             [(X(w) + pad, y, z) for y, z in side_ring])], mat_a)
        temps += [shape, side]
        mod = shape.modifiers.new("hull", "BOOLEAN")
        mod.operation, mod.solver, mod.object = "INTERSECT", "EXACT", side
        mod.material_mode = "TRANSFER"
        # Front islands can touch (twin guns, twin rails): the operand then intersects itself.
        mod.use_self = mod.use_hole_tolerant = True
        cuts, back = [], BACK_PANEL
        if p["id"] in HOLLOW:
            cuts, back = p.get("hole_poly") or [], -pad
        elif p["id"] in BAYS:
            cuts = p.get("bay_poly") or []
        elif p["id"] in RECESSED:
            cuts = p.get("dark_poly") or []
        if cuts:
            cutter = _prism_object("_hull_cut", [
                ([(X(x), -back, Z(y)) for x, y in poly], [(X(x), -D - 2 * pad, Z(y)) for x, y in poly])
                for poly in cuts], mat_b)
            temps.append(cutter)
            mod = shape.modifiers.new("recess", "BOOLEAN")
            mod.operation, mod.solver, mod.object = "DIFFERENCE", "EXACT", cutter
            mod.material_mode = "TRANSFER"
            mod.use_self = mod.use_hole_tolerant = True

    su = axis_map([-D, 0.0], [sx0, sx1], inset=4)
    fu = axis_map([X(0), X(w)], [fx0, fx1], inset=0)
    fv = axis_map([Z(h), Z(0)], [fy1, fy0], inset=0)
    sv0, sv1 = p.get("side_v", [fy0, fy1])
    sv = axis_map([Z(h), Z(0)], [sv1, sv0], inset=2)

    dg = bpy.context.evaluated_depsgraph_get()
    ev = shape.evaluated_get(dg)
    me_eval = ev.to_mesh()
    cut_slots = {i for i, m in enumerate(me_eval.materials) if m == mat_b}
    bm = bmesh.new()
    bm.from_mesh(me_eval)
    ev.to_mesh_clear()
    bmesh.ops.dissolve_degenerate(bm, edges=list(bm.edges), dist=1e-5)
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    uv = bm.loops.layers.uv.verify()
    for f in bm.faces:
        n = f.normal
        f.smooth = True
        cut = f.material_index in cut_slots
        f.material_index = 0
        side_face = not cut and abs(n.x) > abs(n.y) and abs(n.x) > abs(n.z)
        for loop in f.loops:
            co = loop.vert.co
            u = su(co.y) if side_face else fu(co.x)
            v = sv(co.z) if side_face else fv(co.z)
            loop[uv].uv = (u / C["IMG"], 1 - v / C["IMG"])
    sharp = math.radians(HULL_SHARP_DEG)
    for e in bm.edges:
        e.smooth = not (len(e.link_faces) != 2 or e.calc_face_angle(0.0) > sharp)

    name = object_name(p)
    old = bpy.data.meshes.get(name)
    if old:
        old.name = name + "_prev"
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    for ob in temps:
        bpy.data.objects.remove(ob, do_unlink=True)
    mat = C["ref_material"](name, os.path.join(SRC, "atlas", p.get("atlas", stem + ".png")), metallic=0.5, roughness=0.55)
    me.materials.append(mat)
    ob = bpy.data.objects.new(name, me)
    coll.objects.link(ob)
    ob["prop"] = p["id"]
    ob["depth_m"] = round(D, 3)
    ob["source_px"] = p.get("source", p["px"])
    return ob


def run():
    with open(os.path.join(SRC, "profiles.json")) as f:
        prof = json.load(f)
    coll = C["fresh_collection"](COLL)
    first = None
    for i, (stem, p) in enumerate(sorted(prof.items())):
        if custom := CONFIG.get("custom", {}).get(p["id"]):
            exec(open(os.path.join(HERE, custom[0]), encoding="utf-8").read(), globals())
            ob = globals()[custom[1]](stem, p, coll)
        elif (CONFIG.get("hull", True) and p["id"] not in CONFIG.get("rows", ())
              and p.get("front_poly") and p.get("side_poly")):
            ob = build_hull(stem, p, coll)
        else:
            ob = build(stem, p, coll)
        ob.location.x = 0.0
        first = first or ob
    return C["export"](coll, OUT, first)


if globals().get("RUN_BUILD", True):
    BUILD_RESULT = run()
