r"""The oxygen generator for Machines.glb, built from parts instead of extruded sprite rows.

exec()'d by build_prop_group.py (GROUP = "machines") into its namespace; defines
build_oxygenerator(stem, p, coll). Uses the same atlas as the other machines
(Refs/groups/machines/atlas/03_oxygenerator.png: sprite front left, side view right).

Parts are boxes and prisms placed from the sprite's layout (sprite px, 416 x 384):
* front faces (-Y) show the sprite, side faces (+-X) the generated side view, both by
  planar projection so neighbouring parts line up;
* tops and bottoms repeat the sprite row at their edge (no smeared side view on them);
* the duct and the storage tank are 12-sided prisms, the blue hose a thin tube.
Under 1000 triangles. Same axes, scale and origin as build_prop_group.py.
"""
import math


def build_oxygenerator(stem, p, coll):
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

    def part(x0, x1, y0, y1, front, back):
        """Box over sprite px x0..x1, rows y0..y1, from depth -front to -back (m)."""
        m.box(X(x0), X(x1), -front, -back, Z(y1), Z(y0), views=views(y0, y1))

    # Housing: the vent tower, the O2 panel around its window, and the tank bar below.
    part(183, 242, 0, 80, 0.92, 0.50)                    # vent tower
    part(149, 242, 80, 192, 0.98, 0.18)                  # panel, left of the window
    part(242, 278, 80, 106, 0.98, 0.18)                  # above the window
    part(278, 341, 80, 112, 0.98, 0.18)                  # O2 badge corner
    part(278, 324, 112, 192, 0.98, 0.18)                 # right of the window
    part(242, 278, 106, 190, 0.40, 0.18)                 # window: set-back inner wall
    part(7, 346, 190, 248, 1.00, 0.12)                   # tank bar, gauge rail and right ledge
    part(7, 290, 248, 302, 1.00, 0.12)                   # tank bar lower half
    # Legs and the pump block between them.
    part(16, 46, 302, 384, 0.96, 0.14)
    part(196, 226, 302, 384, 0.96, 0.14)
    part(46, 172, 302, 352, 0.82, 0.26)
    part(60, 160, 352, 372, 0.70, 0.40)                  # drain valve
    # Machinery on top of the bar, set back behind the panel's face.
    part(98, 183, 84, 190, 0.76, 0.24)
    part(104, 150, 28, 84, 0.66, 0.40)                   # gauge and valve stack

    def prism_y(px, py, r_px, front, back, sides=12):
        """Cylinder along Y (the duct mouth): front cap shows the sprite, wall the side view."""
        bm, x, z, r = m.bm, X(px), Z(py), r_px * M
        ring = lambda y: [bm.verts.new((x + r * math.cos(2 * math.pi * (k + .5) / sides), y,
                                        z + r * math.sin(2 * math.pi * (k + .5) / sides))) for k in range(sides)]
        a, b = ring(-front), ring(-back)
        faces = [bm.faces.new((a[k], b[k], b[(k + 1) % sides], a[(k + 1) % sides])) for k in range(sides)]
        faces += [bm.faces.new(a), bm.faces.new(list(reversed(b)))]
        top, bottom = py - r_px, py + r_px
        m.groups.append((faces, views(top, bottom)))

    def prism_z(px, depth, r_px, y0, y1, sides=12):
        """Upright cylinder (the storage tank) centred at sprite column px, depth -depth."""
        bm, x, r = m.bm, X(px), r_px * M
        ring = lambda z: [bm.verts.new((x + r * math.cos(2 * math.pi * (k + .5) / sides),
                                        -depth + r * math.sin(2 * math.pi * (k + .5) / sides), z)) for k in range(sides)]
        lo, hi = ring(Z(y1)), ring(Z(y0))
        faces = [bm.faces.new((lo[k], lo[(k + 1) % sides], hi[(k + 1) % sides], hi[k])) for k in range(sides)]
        faces += [bm.faces.new(list(reversed(lo))), bm.faces.new(hi)]
        # Every face shows the sprite (front-on), so the round tank keeps its look from any side.
        front = view(0, fu, 2, fv)
        m.groups.append((faces, {k: front for k in ("-y", "+y", "-x", "+x")} | {
            "+z": views(y0, y1)["+z"], "-z": views(y0, y1)["-z"]}))

    prism_y(290, 304, 40, 0.94, 0.30)                    # ribbed intake duct
    prism_z(51, 0.55, 28, 138, 190)                      # storage tank
    prism_z(49, 0.55, 12, 126, 138, sides=8)             # tank neck and flange

    # Blue hose: out of the badge corner's side, looping round to the ledge.
    pts = [(326, 170), (352, 180), (364, 205), (358, 232), (336, 246), (312, 250)]
    hose = [(X(a), -0.58, Z(b)) for a, b in pts]
    blue = (ax(362) - 1, ax(362) + 1)
    m.tube(hose, 5 * M, blue, (ay(200), ay(230)), seg=6, caps=False)

    name = object_name(p)
    mat = C["ref_material"](name, os.path.join(SRC, "atlas", p.get("atlas", stem + ".png")),
                            metallic=0.5, roughness=0.55)
    ob = m.to_object(name, coll, mat, views(0, h))
    ob["prop"] = p["id"]
    ob["depth_m"] = round(D, 3)
    ob["source_px"] = p.get("source", p["px"])
    return ob
