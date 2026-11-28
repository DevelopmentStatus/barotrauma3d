r"""Build the textured low-poly wall-mounted items and export one GLB.

Run inside Blender:
    exec(open(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props\build_prop_wallitems.py").read())

Inputs: Refs/clean/<item>.png (texture) and Refs/wall_profiles.json (made by
Refs/wall_profiles.py: front/side view boxes, side-view depth per image row,
front silhouette per row/column). Every item is modelled in reference-pixel
space and converted with s = item height (m) / front-view height (px), so the
mesh lines up with its texture exactly:
* faces facing the room (or the wall) take the front view,
* faces facing sideways take the side view at their depth and row.
Depths come from the side view (pixels from the wall edge).

Heights = vanilla sprite height px x 0.5 x 0.01 (widths follow the reference).
Objects (one per item, origin = centre of the front view on the wall plane
Y = 0, sticking out towards -Y; Blender Z up, glTF export converts to Y up):
  Button, DoorButton, Switch, Lever, Valve, Lamp, EmergencyLight, AlarmBuzzer,
  ExtinguisherBracket, DuctBlock
Light-emitting faces (lamp lens, emergency tube, alarm dome, switch lamps) use
a second "<Name>Glow" material that has the texture as emission, so the
renderer can dim or brighten them with the item's light state.
"""
import json
import math
import os

import bmesh
import bpy
from mathutils import Vector

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Props"
C = {"__name__": "common"}
exec(open(os.path.join(HERE, "build_prop_common.py"), encoding="utf-8").read(), C)
with open(os.path.join(HERE, "Refs", "wall_profiles.json")) as _f:
    PROF = json.load(_f)

OUT = os.path.join(HERE, "WallItems.glb")
COLL = "Prop_WallItems"
IMG = 1024.0


class Item:
    def __init__(self, key, height_m):
        p = PROF[key]
        self.key = key
        fx0, fy0, fx1, fy1 = p["front"]
        self.front = p["front"]
        self.side = p["side"]
        self.s = height_m / (fy1 - fy0)
        self.cx, self.cy = (fx0 + fx1) / 2, (fy0 + fy1) / 2
        self.depth = {int(k): v for k, v in p["depth"].items()}
        self.runs = {int(k): v for k, v in p["runs"].items()}
        self.cols = {int(k): v for k, v in p["cols"].items()}
        sx0, _, sx1, _ = p["side"]
        self.wall_x = sx1 if p["wall"] == "right" else sx0
        self.wsign = -1 if p["wall"] == "right" else 1
        self.bm = bmesh.new()
        self.uv = self.bm.loops.layers.uv.new("UVMap")
        self.glow = set()
        self.lathe_axis = None          # (axis depth px) for lathe items

    # -- pixel space -> metres ----------------------------------------------
    def P(self, px, py, d):
        return Vector(((px - self.cx) * self.s, -d * self.s, (self.cy - py) * self.s))

    def dmax(self, y0, y1):
        vals = [self.depth[y] for y in range(int(y0), int(y1)) if y in self.depth]
        return max(vals) if vals else 0

    # -- outlines (image pixels, y down) --------------------------------------
    @staticmethod
    def rrect(x0, y0, x1, y1, ch):
        return [(x0 + ch, y1), (x1 - ch, y1), (x1, y1 - ch), (x1, y0 + ch),
                (x1 - ch, y0), (x0 + ch, y0), (x0, y0 + ch), (x0, y1 - ch)]

    @staticmethod
    def ellipse(cx, cy, rx, ry, seg=20, a0=0.0, a1=2 * math.pi):
        closed = abs(a1 - a0 - 2 * math.pi) < 1e-6
        n = seg if closed else seg + 1
        return [(cx + rx * math.cos(a0 + (a1 - a0) * i / seg),
                 cy - ry * math.sin(a0 + (a1 - a0) * i / seg)) for i in range(n)]

    # -- solids --------------------------------------------------------------
    def prism(self, outline, d0, d1, inset=0.0, center=None, glow=False):
        """Outline extruded from depth d0 to d1; the far face shrinks by `inset` px
        (a bevel, like the plates' rounded fronts in the side views)."""
        bm = self.bm
        c = center or (sum(p[0] for p in outline) / len(outline),
                       sum(p[1] for p in outline) / len(outline))

        def shrink(p):
            vx, vy = p[0] - c[0], p[1] - c[1]
            ln = math.hypot(vx, vy) or 1.0
            k = max(ln - inset, 0.0) / ln
            return (c[0] + vx * k, c[1] + vy * k)

        back = [bm.verts.new(self.P(x, y, d0)) for x, y in outline]
        front = [bm.verts.new(self.P(*shrink(p), d1)) for p in outline]
        faces = [bm.faces.new(back), bm.faces.new(list(reversed(front)))]
        n = len(outline)
        for i in range(n):
            j = (i + 1) % n
            faces.append(bm.faces.new((back[i], back[j], front[j], front[i])))
        if glow:
            self.glow.update(faces[1:])
        return faces

    def dome(self, outline, center, d0, d1, rings=4, glow=False):
        """Rounded cap over an outline: rings shrink towards `center` while rising."""
        bm = self.bm
        cx, cy = center
        layers = []
        for i in range(rings):
            t = (math.pi / 2) * i / rings
            k, d = math.cos(t), d0 + (d1 - d0) * math.sin(t)
            layers.append([bm.verts.new(self.P(cx + (x - cx) * k, cy + (y - cy) * k, d))
                           for x, y in outline])
        apex = bm.verts.new(self.P(cx, cy, d1))
        faces = [bm.faces.new(layers[0])]
        n = len(outline)
        for a, b in zip(layers, layers[1:]):
            for i in range(n):
                j = (i + 1) % n
                faces.append(bm.faces.new((a[i], a[j], b[j], b[i])))
        for i in range(n):
            faces.append(bm.faces.new((layers[-1][i], layers[-1][(i + 1) % n], apex)))
        if glow:
            self.glow.update(faces[1:])

    def bands(self, y0, y1, step, xclip=(0, IMG), min_run=10):
        """Stepped relief: per band of rows, one box per silhouette run (front view)
        at the side view's depth for those rows. Equal neighbouring bands merge."""
        cur = None                      # (ystart, runs, depth)
        out = []
        for ys in range(int(y0), int(y1), step):
            ye = min(int(y1), ys + step)
            runs = [(max(a, xclip[0]), min(b, xclip[1])) for a, b in self.runs.get((ys + ye) // 2, [])]
            runs = [r for r in runs if r[1] - r[0] >= min_run]
            d = self.dmax(ys, ye)
            if cur and len(cur[1]) == len(runs) and abs(cur[2] - d) <= 4 and all(
                    abs(a[0] - b[0]) <= 6 and abs(a[1] - b[1]) <= 6 for a, b in zip(cur[1], runs)):
                cur = (cur[0], cur[1], max(cur[2], d), ye)
                continue
            if cur:
                out.append(cur)
            cur = (ys, runs, d, ye)
        if cur:
            out.append(cur)
        for ys, runs, d, ye in out:
            for a, b in runs:
                self.prism([(a, ye), (b, ye), (b, ys), (a, ys)], 0, d)

    def lathe(self, x0, x1, glow_x=None, seg=10, gap=2, tol=3):
        """Round part lying along X (pipe valve, tube light): radius per column from
        the front silhouette, revolved around an axis just off the wall."""
        prof, last = [], None
        cols = [x for x in range(int(x0), int(x1)) if x in self.cols]
        zc = sum((self.cols[x][0] + self.cols[x][1]) / 2 for x in cols) / len(cols)
        for i, x in enumerate(cols):
            r = (self.cols[x][1] - self.cols[x][0]) / 2
            if last is None or i == len(cols) - 1 or abs(r - last[1]) > tol:
                if last is not None and prof[-1][0] != cols[i - 1] and i != len(cols) - 1:
                    prof.append((cols[i - 1], last[1]))
                prof.append((x, r))
                last = (x, r)
        rmax = max(r for _, r in prof)
        yc = rmax + gap
        self.lathe_axis = yc
        bm = self.bm
        rings = [[bm.verts.new(self.P(x, zc - r * math.cos(2 * math.pi * k / seg),
                                      yc + r * math.sin(2 * math.pi * k / seg)))
                  for k in range(seg)] for x, r in prof]
        for (xa, _), a, b in zip(prof, rings, rings[1:]):
            for k in range(seg):
                f = bm.faces.new((a[k], a[(k + 1) % seg], b[(k + 1) % seg], b[k]))
                if glow_x and glow_x[0] <= xa < glow_x[1]:
                    self.glow.add(f)
        bm.faces.new(rings[0])
        bm.faces.new(list(reversed(rings[-1])))

    # -- UVs + object --------------------------------------------------------
    def finish(self, name, coll):
        bm = self.bm
        bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
        fx0, fy0, fx1, fy1 = self.front
        sx0, sy0, sx1, sy1 = self.side
        clamp = lambda v, lo, hi: min(max(v, lo + 3), hi - 3)
        for f in bm.faces:
            n = f.normal
            ax = max(range(3), key=lambda i: abs(n[i]))
            for loop in f.loops:
                co = loop.vert.co
                fpx, fpy, dpx = self.cx + co.x / self.s, self.cy - co.z / self.s, -co.y / self.s
                if ax == 1 or (ax == 2 and self.lathe_axis is not None):
                    u, v = clamp(fpx, fx0, fx1), clamp(fpy, fy0, fy1)
                elif ax == 0 and self.lathe_axis is not None:     # tube end: side view is end-on
                    u = clamp((sx0 + sx1) / 2 - (dpx - self.lathe_axis), sx0, sx1)
                    v = clamp(fpy, sy0, sy1)
                else:
                    u = clamp(self.wall_x + self.wsign * dpx, sx0, sx1)
                    v = clamp(fpy, sy0, sy1)
                loop[self.uv].uv = (u / IMG, 1 - v / IMG)
            if f in self.glow:
                f.material_index = 1
        old = bpy.data.meshes.get(name)
        if old:
            old.name = name + "_prev"
        me = bpy.data.meshes.new(name)
        bm.to_mesh(me)
        bm.free()
        for p in me.polygons:
            p.use_smooth = False
        ref = self.key + ".png"
        me.materials.append(C["ref_material"](name, ref, metallic=0.5, roughness=0.5))
        if self.glow:
            me.materials.append(glow_material(name + "Glow", ref))
        ob = bpy.data.objects.new(name, me)
        coll.objects.link(ob)
        ob["prop"] = name.lower()
        ob["height_m"] = round((fy1 - fy0) * self.s, 3)
        return ob


def glow_material(name, ref):
    m = C["ref_material"](name, ref, metallic=0.0, roughness=0.3)
    nt = m.node_tree
    tex = next(n for n in nt.nodes if n.type == "TEX_IMAGE")
    bsdf = nt.nodes.get("Principled BSDF")
    nt.links.new(tex.outputs["Color"], bsdf.inputs["Emission Color"])
    bsdf.inputs["Emission Strength"].default_value = 1.5
    return m


# -- items (all coordinates are pixels in the item's reference image) ----------
def button(coll, key, name, plate, ch, btn_c, btn_r, d_plate, d_btn):
    it = Item(key, 0.255)
    it.prism(it.rrect(*plate, ch), 0, d_plate, inset=22)
    ring = it.ellipse(*btn_c, btn_r, btn_r, seg=16)
    it.prism(ring, d_plate - 4, d_btn - 16)
    it.dome(it.ellipse(*btn_c, btn_r * 0.96, btn_r * 0.96, seg=16), btn_c, d_btn - 16, d_btn, rings=2)
    return it.finish(name, coll)


def switch(coll):
    it = Item("12_switch", 0.20)
    it.prism(it.rrect(149, 145, 591, 769, 60), 0, 172, inset=22)
    for c in ((367, 352), (367, 545)):                     # red / green lamps
        it.prism(it.ellipse(*c, 64, 64, seg=14), 168, 178)
        it.dome(it.ellipse(*c, 50, 50, seg=14), c, 178, 188, rings=2, glow=True)
    return it.finish("Switch", coll)


def lever(coll):
    it = Item("13_lever", 0.31)
    it.bands(189, 720, 14)
    return it.finish("Lever", coll)


def valve(coll):
    it = Item("14_valve", 0.32)
    it.lathe(48, 710, seg=10, tol=10)
    return it.finish("Valve", coll)


def lamp(coll):
    it = Item("15_lamp", 0.48)
    it.prism(it.ellipse(322.5, 462, 241, 323, seg=24), 0, 205, inset=18)
    it.dome(it.ellipse(322.5, 462, 205, 285, seg=24), (322.5, 462), 200, 335, rings=4, glow=True)
    return it.finish("Lamp", coll)


def emergency_light(coll):
    it = Item("16_emergencylight", 0.08)
    it.lathe(51, 771, glow_x=(112, 712), seg=8)
    return it.finish("EmergencyLight", coll)


def alarm(coll):
    it = Item("17_alarmbuzzer", 0.285)
    it.prism(it.rrect(60, 330, 644, 777, 40), 0, 203, inset=18)
    half = it.ellipse(348, 342, 194, 213, seg=12, a0=0, a1=math.pi)
    it.dome(half, (348, 342), 0, 238, rings=4, glow=True)
    return it.finish("AlarmBuzzer", coll)


def extinguisher(coll):
    it = Item("18_extinguisherbracket", 1.02)
    it.prism(it.rrect(175, 48, 581, 262, 6), 0, 18)           # sign plate on the wall
    it.bands(308, 865, 16, xclip=(240, 520))
    return it.finish("ExtinguisherBracket", coll)


def duct_block(coll):
    it = Item("10_ductblock", 0.32)
    it.prism(it.rrect(82, 237, 715, 720, 10), 0, 191, inset=18)
    return it.finish("DuctBlock", coll)


def run():
    coll = C["fresh_collection"](COLL)
    obs = [
        button(coll, "11_button", "Button", (86, 163, 652, 769), 45, (362, 340), 110, 175, 229),
        button(coll, "04_door_button", "DoorButton", (93, 202, 620, 768), 40, (353, 369), 105, 170, 231),
        switch(coll), lever(coll), valve(coll), lamp(coll), emergency_light(coll),
        alarm(coll), extinguisher(coll), duct_block(coll),
    ]
    obs[1]["variants"] = "doorwbuttons,windoweddoorwbuttons,hatchwbuttons (integrated buttons)"
    return C["export"](coll, OUT, obs[0])


if globals().get("RUN_BUILD", True):
    BUILD_RESULT = run()
