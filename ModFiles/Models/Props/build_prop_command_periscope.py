r"""The periscope and the periscope base (blank periscope) for Command.glb, built from parts.

exec()'d by build_prop_group.py (GROUP = "command") into its namespace; defines
build_periscope(stem, p, coll) for both items. Atlases: Refs/groups/command/atlas/07_periscope.png
and 08_blankperiscope.png (sprite front left, generated side view right). The references and the
prompts that made them are in Refs/groups/command/periscope/.

Both share one ceiling mount (same parts, same depth: the periscope's), so a base swapped in for a
periscope keeps its top. Parts are placed from the sprite (sprite px, 134 x 203, both sprites the
same size; the base only draws its top 88 rows):
* mount: top lip, body, left knob box, hazard collar;
* periscope: an oval column (sprite on the front, the side view's round column on the sides), the
  eyepiece hood with two goggle eyecups facing left (towards the operator; the sprite's black tube
  is its edge), the round drum at the bottom (axis front to back, a round face front and back), the
  plate on the right and its two cables;
* base: three hoses on the left and a tapered cap under the collar.
Depth runs t = 0 (room side, y = -D) .. 1 (wall, y = 0), as in the side view (room side at its left).
Both are symmetric front to back about t = 0.5: every part is placed symmetrically, and the back half's
sides show the front half's side view mirrored (su_sym), so the back looks like the front.
Front and back faces show the sprite, side faces the side view, tops and bottoms the sprite row at
their edge.
Same axes, scale and origin as build_prop_group.py.
"""
import json
import math


def build_periscope(stem, p, coll):
    w, h = p["px"]
    cx, cy = p.get("origin", [w / 2, h / 2])
    X = lambda px: (px - cx) * M
    Z = lambda py: (cy - py) * M
    fx0, fy0, fx1, fy1 = p["front"]
    sx0, sy0, sx1, sy1 = p["side"]
    r0, r1 = p.get("side_rows", [0, h])
    # One depth for both: the periscope's, so the mount is the same model.
    with open(os.path.join(SRC, "profiles.json")) as f:
        D = json.load(f)["07_periscope"]["depth_m"]
    T = lambda t: -D * (1 - t)
    fu = axis_map([X(0), X(w)], [fx0, fx1], inset=0)
    fv = axis_map([Z(h), Z(0)], [fy1, fy0], inset=0)
    su_front = axis_map([-D, 0.0], [sx0, sx1], inset=3)
    su = lambda y: su_front(min(y, -D - y))              # mirrored about the middle (t = 0.5)
    sv = axis_map([Z(r1), Z(r0)], [sy1, sy0], inset=2)
    ay = lambda py: fy0 + (fy1 - fy0) * py / h          # sprite row -> atlas row
    ax = lambda px: fx0 + (fx1 - fx0) * px / w

    def views(top_row, bottom_row):
        row = lambda r: axis_map([-D, 0.0], [r, r], inset=0)
        return {"-y": view(0, fu, 2, fv), "+y": view(0, fu, 2, fv),
                "-x": view(1, su, 2, sv), "+x": view(1, su, 2, sv),
                "+z": view(0, fu, 1, row(ay(top_row) + 1.5)), "-z": view(0, fu, 1, row(ay(bottom_row) - 1.5))}

    import bmesh
    m = Mesh()
    bm = m.bm
    smooth = []
    # Smooth shading as a face flag (made before any face, as adding a layer drops face references),
    # so the middle cut below copies it onto the pieces.
    flag = bm.faces.layers.int.new("smooth")

    def loft(rings, top_row, bottom_row, round_walls=False):
        """Closed part through rings of world points (same count each), capped at both ends."""
        vs = [[bm.verts.new(co) for co in r] for r in rings]
        n = len(vs[0])
        walls = [bm.faces.new((a[k], a[(k + 1) % n], b[(k + 1) % n], b[k]))
                 for a, b in zip(vs, vs[1:]) for k in range(n)]
        caps = [bm.faces.new(vs[0]), bm.faces.new(list(reversed(vs[-1])))]
        if round_walls:
            smooth.extend(walls)
        m.groups.append((walls + caps, views(top_row, bottom_row)))

    def block(x0, y0, x1, y1, t0, t1):
        """Box over sprite px x0..x1, rows y0..y1, depth t0..t1."""
        m.box(X(x0), X(x1), T(t0), T(t1), Z(y1), Z(y0), views=views(y0, y1))

    def slab(outline_px, t0, t1, borrow=None):
        """Flat part: a sprite-px outline pushed through depth t0..t1. borrow = (row0, row1): its sides show
        the side view's rows row0..row1 instead of their own (to keep the goggles off them)."""
        ys = [b for _, b in outline_px]
        y0, y1 = min(ys), max(ys)
        loft([[(X(a), T(t), Z(b)) for a, b in outline_px] for t in (t0, t1)], y0, y1)
        if borrow:
            side_v = axis_map([Z(y1), Z(y0)], [sv(Z(borrow[1])), sv(Z(borrow[0]))], inset=0)
            m.groups[-1][1]["-x"] = m.groups[-1][1]["+x"] = view(1, su, 2, side_v)

    def frustum(top, bottom, y0, y1):
        """Tapered block: rectangles (x0, x1, t0, t1) at rows y0 (top) and y1 (bottom)."""
        ring = lambda r, y: [(X(r[0]), T(r[2]), Z(y)), (X(r[1]), T(r[2]), Z(y)),
                             (X(r[1]), T(r[3]), Z(y)), (X(r[0]), T(r[3]), Z(y))]
        loft([ring(top, y0), ring(bottom, y1)], y0, y1)

    def oval(cx_px, rx_px, tc, ry_m, rows, borrow=None, sides=16):
        """Upright oval column: centre column cx_px, half-width rx_px, centre depth tc, half-depth ry_m,
        in segments between `rows`. borrow = {segment: (row0, row1)}: that segment's sides show the side
        view's rows row0..row1 instead of its own (the column without the goggles drawn in front of it)."""
        ring = lambda y: [(X(cx_px) + rx_px * M * math.cos(2 * math.pi * (k + .5) / sides),
                           T(tc) + ry_m * math.sin(2 * math.pi * (k + .5) / sides), Z(y)) for k in range(sides)]
        vs = [[bm.verts.new(co) for co in ring(y)] for y in rows]
        n = sides
        caps = [bm.faces.new(vs[0]), bm.faces.new(list(reversed(vs[-1])))]
        m.groups.append((caps, views(rows[0], rows[-1])))
        for i, (a, b) in enumerate(zip(vs, vs[1:])):
            walls = [bm.faces.new((a[k], a[(k + 1) % n], b[(k + 1) % n], b[k])) for k in range(n)]
            smooth.extend(walls)
            vw = dict(views(rows[i], rows[i + 1]))
            if borrow and i in borrow:
                b0, b1 = borrow[i]
                side_v = axis_map([Z(rows[i + 1]), Z(rows[i])], [sv(Z(b1)), sv(Z(b0))], inset=0)
                vw["-x"] = vw["+x"] = view(1, su, 2, side_v)
            m.groups.append((walls, vw))

    def drum(cx_px, cy_px, r_px, t0, t1, band_rows, sides=20):
        """Disc with its axis front to back, t0..t1 (symmetric about 0.5): round faces front and back.
        Its edge is the same all the way round: one strip of the side view's drum band (rows band_rows,
        the yellow rim at the front, mirrored at the back) wrapped round it."""
        r = r_px * M
        ring = lambda t: [bm.verts.new((X(cx_px) + r * math.cos(2 * math.pi * (k + .5) / sides), T(t),
                                        Z(cy_px) + r * math.sin(2 * math.pi * (k + .5) / sides)))
                          for k in range(sides)]
        ts = [t0, 0.5, t1]
        rings = [ring(t) for t in ts]
        caps = [bm.faces.new(rings[0]), bm.faces.new(list(reversed(rings[-1])))]
        m.groups.append((caps, views(cy_px - r_px, cy_px + r_px)))
        va, vb = sv(Z(band_rows[0])), sv(Z(band_rows[1]))
        around = lambda k: va + (vb - va) * (1 - abs(1 - 2 * (k % sides) / sides))
        for (a, ta), (b, tb) in zip(zip(rings, ts), zip(rings[1:], ts[1:])):
            ua, ub = su(T(ta)), su(T(tb))
            for k in range(sides):
                k2 = (k + 1) % sides
                f = bm.faces.new((a[k], a[k2], b[k2], b[k]))
                for loop, (u, v) in zip(f.loops, ((ua, around(k)), (ua, around(k + 1)),
                                                   (ub, around(k + 1)), (ub, around(k)))):
                    loop[m.uv].uv = (u / C["IMG"], 1 - v / C["IMG"])
                m.explicit.add(f)
                smooth.append(f)

    def cup(x0, x1, row, tc, r_px, sides=12):
        """Eyecup: a short tube along X from sprite column x0 to x1, its open end facing left."""
        r = r_px * M
        ring = lambda x: [(X(x), T(tc) + r * math.cos(2 * math.pi * (k + .5) / sides),
                           Z(row) + r * math.sin(2 * math.pi * (k + .5) / sides)) for k in range(sides)]
        loft([ring(x0), ring(x1)], row - r_px, row + r_px, round_walls=True)

    def hose(pts_px, t, r_px, strip_px, rows, seg=8):
        n0 = len(bm.faces)
        m.tube([(X(a), T(t), Z(b)) for a, b in pts_px], r_px * M,
               (ax(strip_px[0]), ax(strip_px[1])), (ay(rows[0]), ay(rows[1])), seg=seg)
        bm.faces.ensure_lookup_table()
        smooth.extend(f for f in list(bm.faces)[n0:] if len(f.verts) == 4)

    # Ceiling mount, shared by both: top lip (full depth), body, left knob box, hazard collar.
    block(26, 0, 123, 7, 0.0, 1.0)
    block(28, 7, 123, 53, 0.05, 0.95)
    block(3, 1, 28, 32, 0.25, 0.75)
    block(33, 53, 95, 71, 0.03, 0.97)

    if p["id"] == "periscope":
        # Oval column under the collar: sprite width x 30..92, the side view's round column t 0.15..0.85.
        oval(61, 31, 0.5, 0.35 * D, [71, 114, 146, 194], borrow={1: (82, 114)})
        for t0, t1 in ((0.10, 0.30), (0.70, 0.90)):
            block(33, 82, 72, 93, t0, t1)                        # clamp bars across the pistons
        # Plate on the right, tapering in towards the drum, and a cable down its edge on each face
        # (in three bands: the middle one, level with the goggles, borrows the side view's rows above them).
        slab([(92, 53), (121, 53), (121, 114), (92, 114)], 0.30, 0.70)
        slab([(92, 114), (121, 114), (121, 146), (92, 146)], 0.30, 0.70, borrow=(82, 114))
        slab([(92, 146), (121, 146), (112, 170), (96, 198), (92, 198)], 0.30, 0.70)
        for t in (0.25, 0.75):
            hose([(119, 56), (125, 80), (127, 120), (125, 160), (116, 184), (103, 193)],
                 t, 1.6, (123, 128), (56, 193))
        # Eyepiece: the goggle hood (the sprite's black tube is its edge) and two eyecups facing left.
        block(16, 118, 58, 142, 0.08, 0.92)
        for tc in (0.27, 0.73):
            cup(5, 17, 130, tc, 10)
        # Drum at the bottom: round faces front and back, standing proud of the column.
        drum(66, 170, 32, 0.05, 0.95, band_rows=(165, 175))
    else:
        # Base: three hoses curling from the knob box into the body, and the tapered cap.
        for k, rad in enumerate((23, 18, 13)):
            arc = [(33 - rad * math.cos(math.radians(a)), 40 + rad * math.sin(math.radians(a)))
                   for a in range(-40, 91, 26)]
            hose(arc, 0.35 + 0.15 * k, 2.2, (6, 12), (34, 70))
        slab([(95, 53), (121, 53), (121, 62), (110, 72), (95, 72)], 0.30, 0.70)
        frustum((30, 101, 0.02, 0.98), (38, 100, 0.10, 0.90), 70, 88)

    # Cut every projected part along the middle (t = 0.5): su_sym folds there, so a face crossing it
    # would get the same side-view column at both ends and smear. Tubes and the drum carry their own UVs.
    for f in smooth:
        f[flag] = 1
    for i, (faces, vws) in enumerate(m.groups):
        edges = list({e for f in faces for e in f.edges})
        verts = list({v for f in faces for v in f.verts})
        out = bmesh.ops.bisect_plane(bm, geom=list(faces) + edges + verts, dist=1e-6,
                                     plane_co=(0.0, T(0.5), 0.0), plane_no=(0.0, 1.0, 0.0))
        m.groups[i] = ([g for g in out["geom"] if isinstance(g, bmesh.types.BMFace)], vws)
    smooth = [f for f in bm.faces if f[flag]]

    name = object_name(p)
    mat = C["ref_material"](name, os.path.join(SRC, "atlas", p.get("atlas", stem + ".png")),
                            metallic=0.5, roughness=0.55)
    bm.faces.index_update()
    smooth_idx = {f.index for f in smooth}
    ob = m.to_object(name, coll, mat, views(0, h))
    me = ob.data
    for poly in me.polygons:
        poly.use_smooth = poly.index in smooth_idx
    edge_faces = {}
    for poly in me.polygons:
        for ek in poly.edge_keys:
            edge_faces.setdefault(ek, []).append(poly.use_smooth)
    for e in me.edges:
        flags = edge_faces.get(e.key, [])
        e.use_edge_sharp = len(set(flags)) > 1 or not all(flags)
    ob["prop"] = p["id"]
    ob["depth_m"] = round(D, 3)
    ob["source_px"] = p.get("source", p["px"])
    return ob
