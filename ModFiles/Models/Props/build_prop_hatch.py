r"""Build the textured low-poly floor/ceiling hatch (frame + two sliding leaves) and export a GLB.

Run inside Blender:
    exec(open(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props\build_prop_hatch.py").read())

Size: vanilla hatch (Content/Items/Door/doors.xml) = sprite 256 x 98 px at scale
0.5 -> 1.28 m wide in a 0.49 m deck. Textures/proportions from Refs/generated/:
  05_hatch_frame.png -> Hatch_Frame (top view x 103..931, y 156..688, opening
                        x 230..800, y 288..559; side view x 107..926, y 786..907)
  06_hatch_leaf.png  -> Hatch_Leaf_A / Hatch_Leaf_B (top view x 113..910,
                        y 256..625; side x 117..911, y 771..851)
The reference opening is only ~0.42 m deep (too tight to climb), so the hatch is
square: 1.28 x 1.28 m with a 0.88 x 0.88 m opening. The frame is 9-sliced, so the
bolted borders keep their size and only the bar spans stretch.

The lid is a double door: two leaves meeting on the centre line, each using the
whole lid image (its ~2:1 aspect fits one leaf). Vanilla has a single open
state per hatch; both leaves follow it, sliding apart in opposite directions
into the deck.

Blender, Z up, metres (glTF export converts to Y up). Origin = centre of the
opening on the walkable top surface; the deck runs Z 0 .. -DECK. The leaves are
parented to the frame with their origin at the hatch centre; open = leaf moved
along its slide_axis (+y for A, -y for B) by open_travel_m * open fraction.
"""
import os

import bpy

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Props"
C = {"__name__": "common"}
exec(open(os.path.join(HERE, "build_prop_common.py"), encoding="utf-8").read(), C)
Mesh, view, axis_map = C["Mesh"], C["view"], C["axis_map"]

OUT = os.path.join(HERE, "Hatch_Watertight.glb")
COLL = "Prop_Hatch_Watertight"

OUTER = 1.28 / 2
S = 1.28 / (931 - 103)                             # metres per reference pixel
BORDER = ((230 - 103) + (931 - 800)) / 2 * S       # ~0.20 m
INNER = OUTER - BORDER                             # opening half-size (~0.44)
DECK = 0.49
LIP = 0.03                                         # frame stands proud of the floor
LID_HALF = INNER + 0.05                            # lid overlaps the opening edge
LID_TOP, LID_T = -0.02, 0.08


def build_frame(coll):
    # inset 24 px: the reference frame has rounded corners with background behind them
    fx = axis_map([-OUTER, -INNER, INNER, OUTER], [103, 230, 800, 931], inset=24)
    fy = axis_map([OUTER, INNER, -INNER, -OUTER], [156, 288, 559, 688], inset=24)
    sx = axis_map([-OUTER, OUTER], [107, 926], inset=16)
    sz = axis_map([LIP, -DECK], [786, 907])
    views = {"+z": view(0, fx, 1, fy), "-z": view(0, fx, 1, fy),
             "-y": view(0, sx, 2, sz), "+y": view(0, sx, 2, sz),
             "-x": view(1, sx, 2, sz), "+x": view(1, sx, 2, sz)}
    m = Mesh()
    m.box(-OUTER, -INNER, -OUTER, OUTER, -DECK, LIP)     # left bar
    m.box(INNER, OUTER, -OUTER, OUTER, -DECK, LIP)       # right bar
    m.box(-INNER, INNER, INNER, OUTER, -DECK, LIP)       # far bar
    m.box(-INNER, INNER, -OUTER, -INNER, -DECK, LIP)     # near bar
    mat = C["ref_material"]("HatchFrame", "05_hatch_frame.png", metallic=0.6, roughness=0.5)
    return m.to_object("Hatch_Frame", coll, mat, views)


def build_leaf(coll, name, y0, y1):
    """One of the two leaves. Each carries the whole lid image (hazard stripes on
    both short ends, bars along its length)."""
    z0, z1 = LID_TOP - LID_T, LID_TOP
    fx = axis_map([-LID_HALF, LID_HALF], [113, 910])
    fy = axis_map([y1, y0], [256, 625])
    sx = axis_map([-LID_HALF, LID_HALF], [117, 911])
    sz = axis_map([z1, z0], [771, 851])
    views = {"+z": view(0, fx, 1, fy), "-z": view(0, fx, 1, fy),
             "-y": view(0, sx, 2, sz), "+y": view(0, sx, 2, sz),
             "-x": view(1, sx, 2, sz), "+x": view(1, sx, 2, sz)}
    m = Mesh()
    m.box(-LID_HALF, LID_HALF, y0, y1, z0, z1)
    mat = C["ref_material"]("HatchLid", "06_hatch_leaf.png", metallic=0.5, roughness=0.55)
    return m.to_object(name, coll, mat, views)


def run():
    coll = C["fresh_collection"](COLL)
    frame = build_frame(coll)
    # Two leaves meeting on the centre line, sliding apart into the deck.
    for name, y0, y1, axis in (("Hatch_Leaf_A", 0.0, LID_HALF, "+y"),
                               ("Hatch_Leaf_B", -LID_HALF, 0.0, "-y")):
        leaf = build_leaf(coll, name, y0, y1)
        leaf.parent = frame
        leaf["part"] = "leaf"
        leaf["slide_axis"] = axis
        leaf["open_travel_m"] = round(LID_HALF + 0.01, 3)
    frame["part"] = "frame"
    frame["opening_m"] = [round(2 * INNER, 3), round(2 * INNER, 3)]
    frame["deck_thickness_m"] = DECK
    for ob in coll.objects:
        ob["prop"] = "hatch_watertight"
    return C["export"](coll, OUT, frame)


if globals().get("RUN_BUILD", True):
    BUILD_RESULT = run()
