r"""The ethanol power generator for Power.glb, built from parts instead of extruded sprite rows.

exec()'d by build_prop_group.py (GROUP = "power") into its namespace; defines
build_ethanolgenerator(stem, p, coll). Same atlas as the row-built power items
(Refs/groups/power/atlas/11_ethanolpowergenerator.png: sprite front left, side view right).

Parts, placed from the sprite's layout (sprite px, 224 x 160):
* the housing is one chamfered block (corners cut as drawn) with bevelled front edges,
  and the three front panels stand slightly proud of it;
* the two exhaust caps, the four feet and the side knobs are round (16-sided, smooth
  shaded with sharp rims); the right-hand fuel pipe is a bent tube;
* front faces show the sprite, side faces the generated side view, tops and bottoms
  the sprite row at their edge, as in build_prop_machines_oxygenerator.py;
* the side knobs are short round stubs near the front and back edges, as in the side view.
Same axes, scale and origin as build_prop_group.py.
"""
import math


def build_ethanolgenerator(stem, p, coll):
    w, h = p["px"]
    cx, cy = p.get("origin", [w / 2, h / 2])
    X = lambda px: (px - cx) * M
    Z = lambda py: (cy - py) * M
    fx0, fy0, fx1, fy1 = p["front"]
    sx0, _, sx1, _ = p["side"]
    D = p["depth_m"]
    fu = axis_map([X(0), X(w)], [fx0, fx1], inset=0)
    fv = axis_map([Z(h), Z(0)], [fy1, fy0], inset=0)
    su = axis_map([-D, 0.0], [sx0, sx1], inset=3)
    sv = axis_map([Z(h), Z(0)], [fy1, fy0], inset=2)
    ay = lambda py: fy0 + (fy1 - fy0) * py / h          # sprite row -> atlas row
    ax = lambda px: fx0 + (fx1 - fx0) * px / w

    def views(top_row, bottom_row):
        row = lambda r: axis_map([-D, 0.0], [r, r], inset=0)
        return {"-y": view(0, fu, 2, fv), "+y": view(0, fu, 2, fv),
                "-x": view(1, su, 2, sv), "+x": view(1, su, 2, sv),
                "+z": view(0, fu, 1, row(ay(top_row) + 1.5)), "-z": view(0, fu, 1, row(ay(bottom_row) - 1.5))}

    m = Mesh()
    bm = m.bm
    smooth = []                     # faces shaded smooth (cylinder walls)

    def outline(x0, y0, x1, y1, c):
        """Rectangle in sprite px with its corners cut by c px, as (x, z) world points."""
        pts = [(x0 + c, y0), (x1 - c, y0), (x1, y0 + c), (x1, y1 - c),
               (x1 - c, y1), (x0 + c, y1), (x0, y1 - c), (x0, y0 + c)]
        return [(X(a), Z(b)) for a, b in pts]

    def block(x0, y0, x1, y1, c, front, back, bevel=0.0, bevel_px=0.0):
        """Chamfered block from depth -front to -back; with a bevel, the front edge is cut back by
        `bevel` m in depth and `bevel_px` px around the outline."""
        rings = []
        if bevel:
            b = bevel_px
            inner = outline(x0 + b, y0 + b, x1 - b, y1 - b, max(1.0, c - b * 0.4))
            rings.append([(a, -front, z) for a, z in inner])
            rings.append([(a, -front + bevel, z) for a, z in outline(x0, y0, x1, y1, c)])
        else:
            rings.append([(a, -front, z) for a, z in outline(x0, y0, x1, y1, c)])
        rings.append([(a, -back, b) for a, b in outline(x0, y0, x1, y1, c)])
        vs = [[bm.verts.new(co) for co in r] for r in rings]
        n = len(vs[0])
        faces = [bm.faces.new((a[k], a[(k + 1) % n], b[(k + 1) % n], b[k]))
                 for a, b in zip(vs, vs[1:]) for k in range(n)]
        faces += [bm.faces.new(vs[0]), bm.faces.new(list(reversed(vs[-1])))]
        m.groups.append((faces, views(y0, y1)))

    def upright(px, r_px, y0, y1, depth, sides=16):
        """Upright cylinder at sprite column px, rows y0..y1, centred at depth -depth."""
        x, r = X(px), r_px * M
        ring = lambda z: [bm.verts.new((x + r * math.cos(2 * math.pi * (k + .5) / sides),
                                        -depth + r * math.sin(2 * math.pi * (k + .5) / sides), z))
                          for k in range(sides)]
        lo, hi = ring(Z(y1)), ring(Z(y0))
        walls = [bm.faces.new((lo[k], lo[(k + 1) % sides], hi[(k + 1) % sides], hi[k])) for k in range(sides)]
        caps = [bm.faces.new(list(reversed(lo))), bm.faces.new(hi)]
        smooth.extend(walls)
        # Walls show the sprite front-on all round, so a round part looks the same from every side.
        front = view(0, fu, 2, fv)
        m.groups.append((walls + caps, {k: front for k in ("-y", "+y", "-x", "+x")} | {
            "+z": views(y0, y1)["+z"], "-z": views(y0, y1)["-z"]}))

    def pipe(pts_px, depth, r_px, strip_px, rows, seg=12):
        """Tube through sprite points at depth -depth; texture = a sprite column strip over rows."""
        n0 = len(bm.faces)
        m.tube([(X(a), -depth, Z(b)) for a, b in pts_px], r_px * M,
               (ax(strip_px[0]), ax(strip_px[1])), (ay(rows[0]), ay(rows[1])), seg=seg)
        bm.faces.ensure_lookup_table()
        smooth.extend(f for f in list(bm.faces)[n0:] if len(f.verts) == 4)

    # Housing: chamfered block with a bevelled front edge, a little off the wall.
    block(13, 15, 197, 146, 12, D - 0.012, 0.03, bevel=0.018, bevel_px=3)
    # Front panels standing proud of the housing: ribbed panel, control panel, louvre.
    block(33, 29, 103, 139, 2, D, D - 0.02)
    block(110, 34, 188, 70, 2, D - 0.004, D - 0.02)
    block(112, 84, 188, 128, 2, D - 0.004, D - 0.02)
    # Top: the rail between the exhaust stacks, and the two round exhaust caps.
    block(30, 8, 190, 16, 3, D - 0.07, 0.07)
    upright(38, 15, 1, 16, D / 2)
    upright(166, 15, 1, 16, D / 2)
    # Bottom: the skid under the housing and four round feet (stem + pad), front and back.
    block(40, 144, 180, 156, 4, D - 0.06, 0.08)
    for fx in (29, 186):
        for depth in (0.075, D - 0.075):
            upright(fx, 4, 145, 154, depth, sides=12)
            upright(fx, 9, 153, 160, depth)
    # Left side: round bumper knobs sticking out sideways, near the front and back edges.
    for depth in (0.07, D - 0.07):
        for row in (42, 104):
            pipe([(14, row), (2, row)], depth, 6, (2, 12), (row - 6, row + 6))
    # Right side: the machinery block, the fuel pipe coming down and bending into it, and its rails.
    block(195, 72, 216, 130, 3, D - 0.05, 0.06)
    pipe([(210, 10), (210, 58), (207, 66), (200, 70)], D / 2 + 0.06, 5, (205, 215), (10, 70))
    for depth in (0.07, D - 0.07):
        for row in (32, 118):
            pipe([(196, row), (220, row)], depth, 5, (214, 221), (row - 5, row + 5))

    name = object_name(p)
    mat = C["ref_material"](name, os.path.join(SRC, "atlas", p.get("atlas", stem + ".png")),
                            metallic=0.5, roughness=0.55)
    bm.faces.index_update()
    smooth_idx = {f.index for f in smooth}
    ob = m.to_object(name, coll, mat, views(0, h))
    me = ob.data
    for poly in me.polygons:
        poly.use_smooth = poly.index in smooth_idx
    # Sharp rims where a smooth wall meets a flat face, so caps and housing don't bend its shading.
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
