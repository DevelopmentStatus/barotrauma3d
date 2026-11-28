r"""Build the textured low-poly door (frame + sliding panels) and export a GLB.

Run inside Blender:
    exec(open(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props\build_prop_door.py").read())

Size: vanilla door (Content/Items/Door/doors.xml) = sprite 49 x 416 px at scale
0.5 -> 2.08 m tall in a 0.245 m wall. The opening is 2.08 m tall; everything
else takes its proportions from the reference images (Refs/generated/):
  01_door_frame.png          -> Door_Frame (front view x 133..678, y 61..954,
                                opening x 209..598, y 155..905; side x 798..901)
  02_door_leaf.png           -> Door_Leaf (front x 171..654, y 70..935; side 809..898)
  03_door_leaf_windowed.png  -> Door_Leaf_Windowed (front 179..663; side 817..906)
The frame is 9-sliced: posts/beam keep the reference border width.

Blender, Z up, metres (glTF export converts to Y up). Origin = floor centre of
the opening, front faces -Y. Panels: origin at their bottom centre, parented to
the frame; the game slides doors UP, so open = panel moved +Z by open_travel_m.
Both panel variants are exported; the renderer shows the one matching the item
(door / doorwbuttons -> Door_Leaf, windoweddoor* -> Door_Leaf_Windowed).
The windowed panel has a real hole (glass at x 272..570, y 310..577 in its
reference) filled by Door_Leaf_Windowed_Glass, a child pane with a
semi-transparent tinted material (glTF alphaMode BLEND, alpha 0.18).
"""
import os

import bpy

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Props"
C = {"__name__": "common"}
exec(open(os.path.join(HERE, "build_prop_common.py"), encoding="utf-8").read(), C)
Mesh, view, axis_map = C["Mesh"], C["view"], C["axis_map"]

OUT = os.path.join(HERE, "Door_Watertight.glb")
COLL = "Prop_Door_Watertight"

OPEN_H = 2.08
S = OPEN_H / (905 - 155)                 # metres per reference pixel (frame image)
OPEN_W = (598 - 209) * S                 # 1.08
BORDER = ((209 - 133) + (678 - 598)) / 2 * S
FRAME_W = OPEN_W + 2 * BORDER
Z_BOT = -(954 - 905) * S                 # sill sinks into the floor
Z_TOP = OPEN_H + (155 - 61) * S
DEPTH = (901 - 798) * S                  # ~0.29 m, a little proud of the 0.245 m wall
LEAF_T = 0.10
WINDOW_PX = (272, 310, 570, 577)          # glass in 03_door_leaf_windowed.png
GLASS_RGB = (160, 171, 166)               # its average colour


def build_frame(coll):
    fx = axis_map([-FRAME_W / 2, -OPEN_W / 2, OPEN_W / 2, FRAME_W / 2], [133, 209, 598, 678])
    fz = axis_map([Z_BOT, 0.0, OPEN_H, Z_TOP], [954, 905, 155, 61])
    side = axis_map([-DEPTH / 2 - 0.03, DEPTH / 2 + 0.03], [798, 901])
    band = axis_map([-DEPTH / 2 - 0.03, DEPTH / 2 + 0.03], [96, 124])   # beam bar, for top/under faces
    views = {"-y": view(0, fx, 2, fz), "+y": view(0, fx, 2, fz),
             "-x": view(1, side, 2, fz), "+x": view(1, side, 2, fz),
             "-z": view(0, fx, 1, band), "+z": view(0, fx, 1, band)}
    m = Mesh()
    d = DEPTH / 2
    m.box(-FRAME_W / 2, -OPEN_W / 2, -d, d, Z_BOT, Z_TOP)          # left post
    m.box(OPEN_W / 2, FRAME_W / 2, -d, d, Z_BOT, Z_TOP)            # right post
    m.box(-OPEN_W / 2, OPEN_W / 2, -d, d, OPEN_H, Z_TOP)           # header beam
    m.box(-OPEN_W / 2, OPEN_W / 2, -d, d, Z_BOT, 0.0)              # sill (in the floor)
    # Corner blocks stand proud of the posts (reference: chunky bolted brackets).
    blk_top = OPEN_H - (205 - 155) * S
    blk_bot = (905 - 830) * S
    for sx in (-1, 1):
        x0, x1 = sorted((sx * (OPEN_W / 2 - 0.01), sx * (FRAME_W / 2 + 0.01)))
        m.box(x0, x1, -d - 0.025, d + 0.025, blk_top, Z_TOP + 0.01)
        m.box(x0, x1, -d - 0.025, d + 0.025, Z_BOT, blk_bot)
    mat = C["ref_material"]("DoorFrame", "01_door_frame.png", metallic=0.6, roughness=0.5)
    return m.to_object("Door_Frame", coll, mat, views)


def glass_material(rgb, alpha=0.18):
    m = bpy.data.materials.get("Prop_DoorGlass") or bpy.data.materials.new("Prop_DoorGlass")
    m.use_nodes = True
    bsdf = m.node_tree.nodes.get("Principled BSDF")
    lin = [(c / 255) ** 2.2 for c in rgb]
    bsdf.inputs["Base Color"].default_value = (*lin, 1.0)
    bsdf.inputs["Alpha"].default_value = alpha
    bsdf.inputs["Metallic"].default_value = 0.0
    bsdf.inputs["Roughness"].default_value = 0.08
    bsdf.inputs["Specular IOR Level"].default_value = 0.25    # keep reflections from fogging it
    m.surface_render_method = "BLENDED"          # glTF alphaMode BLEND
    m.use_backface_culling = False
    m.diffuse_color = (*lin, alpha)
    return m


def build_glass(coll, name, x0, x1, z0, z1, rgb):
    """Single semi-transparent quad filling the window hole. One face only (the
    material has backface culling off), so the tint isn't doubled up."""
    import bmesh
    bm = bmesh.new()
    vs = [bm.verts.new((x, 0.0, z)) for x, z in ((x0, z0), (x1, z0), (x1, z1), (x0, z1))]
    bm.faces.new(vs)
    me = bpy.data.meshes.get(name)
    if me:
        me.name = name + "_prev"
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    me.materials.append(glass_material(rgb))
    ob = bpy.data.objects.new(name, me)
    coll.objects.link(ob)
    return ob


def build_leaf(coll, name, ref, front_x, side_x, top_bar, bot_bar, window=None):
    x0p, x1p = front_x
    s = OPEN_H / (935 - 70)
    w = (x1p - x0p) * s                       # ~1.16 m: edges run in the posts' slot
    fx = axis_map([-w / 2, w / 2], [x0p, x1p])
    fz = axis_map([0.0, OPEN_H], [935, 70])
    side = axis_map([-LEAF_T / 2 - 0.02, LEAF_T / 2 + 0.02], list(side_x))
    band = axis_map([-LEAF_T / 2 - 0.02, LEAF_T / 2 + 0.02], [80, 120])
    views = {"-y": view(0, fx, 2, fz), "+y": view(0, fx, 2, fz),
             "-x": view(1, side, 2, fz), "+x": view(1, side, 2, fz),
             "-z": view(0, fx, 1, band), "+z": view(0, fx, 1, band)}
    m = Mesh()
    t = LEAF_T / 2
    hole = None
    if window is None:
        m.box(-w / 2, w / 2, -t, t, 0.0, OPEN_H)
    else:
        # Panel around a real hole: below, above, left and right of the window.
        wx0, wy0, wx1, wy1 = window
        hx0, hx1 = -w / 2 + (wx0 - x0p) * s, -w / 2 + (wx1 - x0p) * s
        hz0, hz1 = (935 - wy1) * s, (935 - wy0) * s
        m.box(-w / 2, w / 2, -t, t, 0.0, hz0)
        m.box(-w / 2, w / 2, -t, t, hz1, OPEN_H)
        m.box(-w / 2, hx0, -t, t, hz0, hz1)
        m.box(hx1, w / 2, -t, t, hz0, hz1)
        hole = (hx0, hx1, hz0, hz1)
    # Raised top/bottom cross bars (same pixels, just given some depth).
    inset = 80 * s
    for py0, py1 in (top_bar, bot_bar):
        z0, z1 = (935 - py1) * s, (935 - py0) * s
        m.box(-w / 2 + inset, w / 2 - inset, -LEAF_T / 2 - 0.015, LEAF_T / 2 + 0.015, z0, z1)
    mat = C["ref_material"](name, ref, metallic=0.5, roughness=0.55)
    ob = m.to_object(name, coll, mat, views)
    if hole:
        glass = build_glass(coll, name + "_Glass", *hole, GLASS_RGB)
        glass.parent = ob
        glass["part"] = "glass"
    return ob


def run():
    coll = C["fresh_collection"](COLL)
    frame = build_frame(coll)
    leaf = build_leaf(coll, "Door_Leaf", "02_door_leaf.png", (171, 654), (809, 898),
                      (75, 128), (862, 925))
    win = build_leaf(coll, "Door_Leaf_Windowed", "03_door_leaf_windowed.png", (179, 663),
                     (817, 906), (78, 125), (865, 925), window=WINDOW_PX)
    for ob in (leaf, win):
        ob.parent = frame
        ob["part"] = "leaf"
        ob["slide_axis"] = "up"
        ob["open_travel_m"] = OPEN_H
    leaf["variants"] = "door,doorwbuttons"
    win["variants"] = "windoweddoor,windoweddoorwbuttons"
    frame["part"] = "frame"
    frame["opening_m"] = [round(OPEN_W, 3), OPEN_H]
    for ob in coll.objects:
        ob["prop"] = "door_watertight"
    return C["export"](coll, OUT, frame)


if globals().get("RUN_BUILD", True):
    BUILD_RESULT = run()
