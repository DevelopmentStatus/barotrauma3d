r"""Build the textured low-poly wall ladder as stretchable parts and export a GLB.

Run inside Blender:
    exec(open(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props\build_prop_ladder.py").read())

Vanilla ladders (Content/Items/Ladder/ladder.xml) are resizevertical: every
placed ladder has its own height (item rect height in display units * 0.01 = m).
The ladder is exported as parts the renderer assembles per item; layout(h)
gives the placement rules (also stored on each object as "placement").

Look and proportions from Refs/generated/07_ladder_front.png: plain round steel
rails and rungs close to the wall, no brackets. In that image the rung pitch is
~117.6 px (= 0.25 m here), rail centres 221 px apart (0.47 m), left rail strip
x 258..315, rung strip x 315..479 at y 336..365.

Blender, Z up, metres (glTF export converts to Y up). The wall is the plane
Y = 0; the ladder stands out towards -Y.
* Ladder_Rails: both rails, 1 m tall, open ends -> scale Z to the height.
* Ladder_Rung: one rung at Z = 0 -> instance every PITCH m.
* Ladder_Bottom: foot plates where the rails meet the floor.
* Ladder_Top: rail extension above the top that bends back into the wall
  (hand holds for stepping off through a hatch) + one grab rung.
All origins are on the wall at the ladder's centre line; no parenting.
"""
import math
import os

import bpy

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Props"
C = {"__name__": "common"}
exec(open(os.path.join(HERE, "build_prop_common.py"), encoding="utf-8").read(), C)
Mesh, view, axis_map = C["Mesh"], C["view"], C["axis_map"]

OUT = os.path.join(HERE, "Ladder_Modular.glb")
COLL = "Prop_Ladder_Modular"
REF = "07_ladder_front.png"

PITCH = 0.25
HALF_W = 0.235
OFF = 0.09            # rail centre distance from the wall
R_RAIL, R_RUNG = 0.028, 0.018
TOP_H = 1.00
RAIL_U = (262, 311)   # pixel strip across a rail
RAIL_V = (950, 120)   # pixel run along a rail (1 m of rail)
RUNG_U = (318, 476)   # along a rung
RUNG_V = (338, 363)   # across a rung


def rung(m, z):
    m.tube([(-HALF_W, -OFF, z), (HALF_W, -OFF, z)], R_RUNG, RUNG_U, RUNG_V, along="u")


def metal_views():
    """Boxes (foot plates, wall plates) just sample the middle of a rail."""
    a = axis_map([-1, 1], [270, 300], inset=0)
    b = axis_map([-1, 1], [500, 560], inset=0)
    out = {}
    for k in ("-x", "+x", "-y", "+y", "-z", "+z"):
        ax = "xyz".index(k[1])
        out[k] = view((ax + 1) % 3, a, (ax + 2) % 3, b)
    return out


def build_rails(coll, mat):
    m = Mesh()
    for sx in (-1, 1):
        m.tube([(sx * HALF_W, -OFF, 0.0), (sx * HALF_W, -OFF, 1.0)], R_RAIL, RAIL_U, RAIL_V,
               caps=False)
    return m.to_object("Ladder_Rails", coll, mat, metal_views())


def build_rung(coll, mat):
    m = Mesh()
    rung(m, 0.0)
    return m.to_object("Ladder_Rung", coll, mat, metal_views())


def build_bottom(coll, mat):
    m = Mesh()
    for sx in (-1, 1):
        x = sx * HALF_W
        m.box(x - 0.05, x + 0.05, -OFF - 0.05, -OFF + 0.05, 0.0, 0.012)
    return m.to_object("Ladder_Bottom", coll, mat, metal_views())


def build_top(coll, mat):
    m = Mesh()
    bend_r = OFF / 2
    rise = TOP_H - bend_r
    arc = [(-bend_r - bend_r * math.cos(math.pi * k / 4), rise + bend_r * math.sin(math.pi * k / 4))
           for k in range(5)]
    for sx in (-1, 1):
        x = sx * HALF_W
        pts = [(x, -OFF, 0.0), (x, -OFF, rise)] + [(x, y, z) for y, z in arc[1:]]
        pts.append((x, -0.012, rise - 0.12))
        m.tube(pts, R_RAIL, RAIL_U, RAIL_V)
        m.box(x - 0.04, x + 0.04, -0.012, 0.0, rise - 0.20, rise - 0.04)     # wall plate
    rung(m, rise - 0.10)                                                     # grab rung
    return m.to_object("Ladder_Top", coll, mat, metal_views())


def layout(height):
    """Where each piece goes for a ladder `height` metres tall. Same rules the
    renderer should use."""
    n_rungs = max(1, int((height - PITCH / 2) // PITCH) + 1)
    return {
        "rails_scale_z": height,
        "rungs_z": [PITCH / 2 + i * PITCH for i in range(n_rungs)],
        "bottom_z": 0.0,
        "top_z": height,
    }


def run():
    mat = C["ref_material"]("Ladder", REF, metallic=0.7, roughness=0.45)
    coll = C["fresh_collection"](COLL)
    parts = {"rails": build_rails(coll, mat), "rung": build_rung(coll, mat),
             "bottom": build_bottom(coll, mat), "top": build_top(coll, mat)}
    for part, ob in parts.items():
        ob["prop"] = "ladder_modular"
        ob["part"] = part
    parts["rails"]["placement"] = "scale Z = ladder height in m (item rect height * 0.01)"
    parts["rung"]["placement"] = f"every {PITCH} m starting at {PITCH / 2} m, below the top"
    parts["rung"]["rung_pitch_m"] = PITCH
    parts["bottom"]["placement"] = "ladder bottom"
    parts["top"]["placement"] = "ladder top"
    return C["export"](coll, OUT, parts["rails"])


if globals().get("RUN_BUILD", True):
    BUILD_RESULT = run()
