r"""Build the textured low-poly docking port and docking hatch and export one GLB.

Run inside Blender:
    exec(open(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props\build_prop_docking.py").read())

In the game both are docking tunnels drawn as a side-on cross-section
(Content/Items/Door/doors.xml, scale 0.5):
* dockingport  226 x 418 px -> 1.13 x 2.09 m, IsHorizontal: the passage runs
  along X (in/out of the sub's side), ~1.4 m high between the end blocks.
* dockinghatch 256 x 224 px -> 1.28 x 1.12 m, vertical: the passage runs along
  Z (through the top/bottom of the hull), ~0.6 m wide between the cable boxes.
The references (Refs/generated/08_dockingport.png, 09_dockinghatch.png) redraw
that same cross-section, so each model is its cross-section extruded DEPTH
metres along Y:
* solid parts (end blocks, cable boxes, clamps) = stepped bands following the
  front silhouette (Refs/wall_profiles.json runs), full depth;
* the tunnel region is open; its two side walls (Y = +-DEPTH/2) are thin
  plates showing the reference's ribbed interior;
* the reference's bars become real geometry: handrails along the port's
  tunnel walls, ladder rungs inside the hatch's tunnel.
All faces take the front view (extruded faces repeat their edge pixels).
Height = vanilla sprite height; width follows the reference.

Blender, Z up, metres (glTF export converts to Y up). Origin = centre of the
front view (the item's position in the game). Objects: DockingPort, DockingHatch.
"""
import json
import os

import bpy

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Props"
C = {"__name__": "common"}
exec(open(os.path.join(HERE, "build_prop_common.py"), encoding="utf-8").read(), C)
Mesh, view, axis_map = C["Mesh"], C["view"], C["axis_map"]
with open(os.path.join(HERE, "Refs", "wall_profiles.json")) as _f:
    PROF = json.load(_f)

OUT = os.path.join(HERE, "Docking.glb")
COLL = "Prop_Docking"
DEPTH = 1.0
PLATE = 0.03


class Tunnel:
    def __init__(self, key, height_m):
        p = PROF[key]
        self.key = key
        self.fx0, self.fy0, self.fx1, self.fy1 = p["front"]
        self.s = height_m / (self.fy1 - self.fy0)
        self.cx, self.cy = (self.fx0 + self.fx1) / 2, (self.fy0 + self.fy1) / 2
        self.runs = {int(k): v for k, v in p["runs"].items()}
        self.m = Mesh()

    def X(self, px):
        return (px - self.cx) * self.s

    def Z(self, py):
        return (self.cy - py) * self.s

    def views(self, k=10):
        """Front view for every face. Extruded faces (+-X, +-Z) repeat the pixels
        k px inside their edge, not the light outline right on it."""
        def fx(shift=0):
            return axis_map([self.X(self.fx0), self.X(self.fx1)],
                            [self.fx0 + shift, self.fx1 + shift], inset=0)

        def fz(shift=0):
            return axis_map([self.Z(self.fy1), self.Z(self.fy0)],
                            [self.fy1 + shift, self.fy0 + shift], inset=0)
        return {"-y": view(0, fx(), 2, fz()), "+y": view(0, fx(), 2, fz()),
                "+x": view(0, fx(-k), 2, fz()), "-x": view(0, fx(k), 2, fz()),
                "+z": view(0, fx(), 2, fz(k)), "-z": view(0, fx(), 2, fz(-k))}

    def box_px(self, x0, x1, y0, y1, d0, d1):
        self.m.box(self.X(x0), self.X(x1), d0, d1, self.Z(y1), self.Z(y0))

    def bands(self, y0, y1, step=10, cut=None, min_run=8):
        """Solid stepped relief over rows y0..y1, minus the x interval `cut`."""
        cur, out = None, []
        for ys in range(int(y0), int(y1), step):
            ye = min(int(y1), ys + step)
            runs = []
            for a, b in self.runs.get((ys + ye) // 2, []):
                parts = [(a, b)] if not cut else [(a, min(b, cut[0])), (max(a, cut[1]), b)]
                runs += [r for r in parts if r[1] - r[0] >= min_run]
            if cur and len(cur[1]) == len(runs) and all(
                    abs(p[0] - q[0]) <= 6 and abs(p[1] - q[1]) <= 6 for p, q in zip(cur[1], runs)):
                cur[2] = ye
                continue
            if cur:
                out.append(cur)
            cur = [ys, runs, ye]
        if cur:
            out.append(cur)
        for ys, runs, ye in out:
            for a, b in runs:
                self.box_px(a, b, ys, ye, -DEPTH / 2, DEPTH / 2)

    def walls(self, x0, x1, y0, y1):
        """The tunnel's two side walls (thin plates at Y = +-DEPTH/2)."""
        self.box_px(x0, x1, y0, y1, DEPTH / 2 - PLATE, DEPTH / 2)
        self.box_px(x0, x1, y0, y1, -DEPTH / 2, -DEPTH / 2 + PLATE)

    def finish(self, name, coll):
        mat = C["ref_material"](name, self.key + ".png", metallic=0.55, roughness=0.5)
        ob = self.m.to_object(name, coll, mat, self.views())
        ob["prop"] = name.lower()
        ob["tunnel_depth_m"] = DEPTH
        return ob


def docking_port(coll):
    t = Tunnel("08_dockingport", 2.09)
    TOP, BOT = 180, 745                    # tunnel interior rows (between the end blocks)
    t.bands(t.fy0, TOP)                    # top block + clamps
    t.bands(BOT, t.fy1)                    # bottom block + clamps
    t.walls(207, 673, TOP, BOT)
    # Ribbed handrails along both tunnel walls (the reference's vertical bars).
    r = 0.022
    for px in (309, 419, 527, 637):
        for sy in (-1, 1):
            y = sy * (DEPTH / 2 - PLATE - r - 0.02)
            t.m.tube([(t.X(px), y, t.Z(BOT - 4)), (t.X(px), y, t.Z(TOP + 4))], r,
                     (px - 9, px + 9), (BOT - 4, TOP + 4), seg=6)
    ob = t.finish("DockingPort", coll)
    ob["passage_axis"] = "x"
    ob["passage_m"] = [round((673 - 207) * t.s, 3), round((BOT - TOP) * t.s, 3)]
    return ob


def docking_hatch(coll):
    t = Tunnel("09_dockinghatch", 1.12)
    CUT = (322, 712)                       # tunnel between the cable boxes
    t.bands(t.fy0, t.fy1, cut=CUT)         # cable boxes + clamps
    t.walls(CUT[0], CUT[1], 213, t.fy1)
    # Ladder rungs inside the tunnel, on one wall (the reference's horizontal bars).
    r = 0.016
    y = DEPTH / 2 - PLATE - 0.09
    for py in (315, 419, 523, 622):
        t.m.tube([(t.X(CUT[0]), y, t.Z(py)), (t.X(CUT[1]), y, t.Z(py))], r,
                 (CUT[0], CUT[1]), (py - 7, py + 7), seg=6, along="u")
    ob = t.finish("DockingHatch", coll)
    ob["passage_axis"] = "z"
    ob["passage_m"] = [round((CUT[1] - CUT[0]) * t.s, 3), DEPTH - 2 * PLATE]
    return ob


def run():
    coll = C["fresh_collection"](COLL)
    port = docking_port(coll)
    docking_hatch(coll)
    return C["export"](coll, OUT, port)


if globals().get("RUN_BUILD", True):
    BUILD_RESULT = run()
