"""Build Bunks.glb with Blender in background mode.

Run blender --background --factory-startup --python build_prop_bunks.py
from this directory. Optionally pass -- <Barotrauma directory> to read the
stock side sprites from a different installation.
"""

from itertools import accumulate
from math import cos, dist, pi, sin, tau
from pathlib import Path
import sys
import tempfile
import xml.etree.ElementTree as ET

import bpy
import numpy as np


HERE = Path(__file__).resolve().parent
GAME = Path(sys.argv[sys.argv.index("--") + 1]) if "--" in sys.argv else HERE.parents[2] / "build/test-game"
TEXTURES = HERE / "Refs/bunks"
PIXEL = 0.005  # prop geometry is authored at the game's stock item scale of 0.5
SIDE, TOP, BOTTOM = range(3)


def stock_item(item_id, xml_path):
    return next(item for item in ET.parse(GAME / xml_path).iter("Item") if item.get("identifier") == item_id)


def sprite_crop(sprite):
    x, y, w, h = map(int, sprite.attrib["sourcerect"].split(","))
    atlas = bpy.data.images.load(str(GAME / sprite.attrib["texture"]))
    aw, ah = atlas.size
    data = np.empty(aw * ah * 4, dtype=np.float32)
    atlas.pixels.foreach_get(data)
    crop = data.reshape(ah, aw, 4)[ah - y - h:ah - y, x:x + w].copy()
    bpy.data.images.remove(atlas)
    return crop


def opaque_sprite(name, crop):
    h, w, _ = crop.shape
    # Extend the nearest opaque color past the silhouette for filtering on the mesh edges.
    solid = crop[:, :, 3] >= 0.75
    rows = np.flatnonzero(solid.any(axis=1))
    columns = np.arange(w)
    nearest_x = []
    for row in rows:
        opaque_x = columns[solid[row]]
        nearest_x.append(opaque_x[np.argmin(np.abs(opaque_x[:, None] - columns), axis=0)])
    nearest_x = np.array(nearest_x)
    x_dist_sq = (nearest_x - columns) ** 2
    for y in range(h):
        clear = columns[~solid[y]]
        nearest_row = np.argmin((rows[:, None] - y) ** 2 + x_dist_sq[:, clear], axis=0)
        crop[y, clear, :3] = crop[rows[nearest_row], nearest_x[nearest_row, clear], :3]
    crop[:, :, 3] = 1.0
    image = bpy.data.images.new(name, width=w, height=h, alpha=False)
    image.pixels.foreach_set(crop.ravel())
    # Save as PNG first so the exporter embeds exactly the projected color data.
    with tempfile.TemporaryDirectory() as temp:
        image.filepath_raw = str(Path(temp) / (name + ".png"))
        image.file_format = "PNG"
        image.save()
        image.pack()
    return image


def stock_side(item_id, xml_path, expected_size):
    sprite = stock_item(item_id, xml_path).find("sprite")
    crop = sprite_crop(sprite)
    h, w, _ = crop.shape
    if (w, h) != expected_size:
        raise ValueError(f"{item_id}: expected a {expected_size[0]}×{expected_size[1]} side sprite")
    origin = tuple(float(n) * extent for n, extent in zip(sprite.attrib["origin"].split(","), (w, h)))
    return opaque_sprite(item_id + "_side", crop), origin


def material(image):
    mat = bpy.data.materials.new(image.name)
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    tex = nodes.new("ShaderNodeTexImage")
    tex.image = image
    tex.extension = "EXTEND"
    shader = nodes.get("Principled BSDF")
    shader.inputs["Roughness"].default_value = 0.8
    mat.node_tree.links.new(tex.outputs["Color"], shader.inputs["Base Color"])
    return mat


def build(name, item_id, xml_path, size, geometry):
    side, (cx, cy) = stock_side(item_id, xml_path, size)
    w, h = size
    images = [side, *(bpy.data.images.load(str(TEXTURES / f"{item_id}_{surface}.png"))
                      for surface in ("top", "bottom"))]
    vertices, faces, face_uvs = [], [], []

    def extrude(profile, back, front, *, top_edges=0, underside_edges=(), metal_ends=()):
        # Profile runs along the top from left to right, then around the bottom.
        start, count = len(vertices), len(profile)
        vertices.extend(((px - cx) * PIXEL, -depth, (cy - py) * PIXEL)
                        for depth in (front, back) for px, py in profile)
        x0 = min(px for px, _ in profile)
        x1 = max(px for px, _ in profile)

        def add(corners, surface, metal_end=False):
            faces.append(tuple(start + index for index in corners))
            uv = []
            for index in corners:
                px, py = profile[index % count]
                if metal_end:
                    # Broad support ends use the plate interior from the underside texture.
                    y0, y1 = sorted(profile[corner % count][1] for corner in corners[:2])
                    uv.append((0.34 + 0.32 * (index < count), 0.65 - 0.30 * (py - y0) / (y1 - y0)))
                elif surface == SIDE:
                    uv.append(((0.5 + px * (w - 1) / w) / w, 1 - (0.5 + py * (h - 1) / h) / h))
                else:
                    # Both source images keep the left end on image-left.
                    u = (px - x0) / (x1 - x0)
                    v = float(index < count)
                    uv.append((u, v if surface == BOTTOM else 1 - v))
            face_uvs.append((surface, uv))

        add(tuple(reversed(range(count))), SIDE)
        add(tuple(range(count, count * 2)), SIDE)
        for i in range(count):
            j = (i + 1) % count
            metal_end = i in metal_ends
            surface = TOP if i < top_edges else BOTTOM if metal_end or i in underside_edges else SIDE
            add((i, j, j + count, i + count), surface, metal_end)
            if surface == SIDE and profile[i][0] == profile[j][0]:
                # Map the thickness of a metal end/post into the adjacent sprite strip.
                # Depth otherwise collapses to a single texel under a side projection.
                _, uv = face_uvs[-1]
                edge = 2.0 if i == count - 1 else -2.0
                uv[2:] = [(u + edge / w, v) for u, v in uv[2:]]

    geometry(extrude)
    add_mesh(name, images, vertices, faces, face_uvs)


def add_mesh(name, images, vertices, faces, face_uvs):
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata(vertices, [], faces)
    mesh.update()
    for image in images:
        mesh.materials.append(material(image))
    uv_layer = mesh.uv_layers.new(name="UVMap")
    for polygon, (surface, uvs) in zip(mesh.polygons, face_uvs):
        polygon.material_index = surface
        for index, uv in zip(polygon.loop_indices, uvs):
            uv_layer.data[index].uv = uv
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    obj.select_set(True)


def rectangle(x0, x1, top, bottom):
    return [(x0, top), (x1, top), (x1, bottom), (x0, bottom)]


def build_bunk(name, item_id, xml_path, mattresses, decks, post_columns, *, size=(173, 129),
               depth=0.45, braces=(), drawer_base=None):
    def geometry(extrude):
        for x0, x1 in post_columns:
            profile = rectangle(x0, x1, 1, size[1] - 1)
            extrude(profile, 0, 0.037)
            extrude(profile, depth - 0.037, depth)

        deck_left, deck_right = post_columns[0][0] + 3, post_columns[-1][1] - 3
        for (top, bottom), contour in zip(decks, mattresses):
            extrude(rectangle(deck_left, deck_right, top, bottom), 0.002, depth - 0.002, underside_edges=(2,))
            mattress = [*contour, (contour[-1][0], top), (contour[0][0], top)]
            extrude(mattress, 0.008, depth - 0.008, top_edges=len(contour) - 1)

        for brace in braces:
            extrude(brace, 0.003, 0.029)
            extrude(brace, depth - 0.029, depth - 0.003)
        if drawer_base is not None:
            extrude(rectangle(deck_left, deck_right, *drawer_base), 0.01, depth - 0.008, underside_edges=(2,))

    build(name, item_id, xml_path, size, geometry)


def hospital_bed(extrude):
    # Trace the mattress and articulated steel deck independently so each UV projection spans
    # the complete surface across the bends. The separate side rails carry the stock cross.
    mattress = [(19, 21), (25, 12), (34, 9), (77, 25), (84, 32), (91, 32), (140, 49),
                (146, 57), (154, 52), (176, 52), (183, 58), (191, 50), (255, 25), (264, 23),
                (272, 28), (282, 22), (293, 23), (330, 33), (338, 39), (345, 38), (387, 50), (393, 59)]
    extrude([*mattress, (390, 65), (286, 39), (270, 38), (184, 66), (145, 66), (16, 27)],
            0.065, 0.765, top_edges=len(mattress) - 1)
    deck = [(16, 24), (145, 65), (181, 65), (273, 36), (392, 62),
            (386, 86), (275, 65), (189, 91), (130, 92), (6, 49)]
    extrude(deck, 0.045, 0.785, underside_edges=range(5, 9))

    extrude(rectangle(16, 389, 92, 155), 0.12, 0.71, underside_edges=(2,), metal_ends=(1, 3))
    extrude([(17, 135), (178, 135), (179, 188), (13, 190)], 0.115, 0.715, underside_edges=(2,), metal_ends=(1, 3))
    extrude([(261, 136), (387, 136), (389, 190), (263, 189)], 0.115, 0.715, underside_edges=(2,), metal_ends=(1, 3))

    for panel in (
        [(29, 111), (40, 101), (105, 100), (122, 68), (210, 68), (215, 101),
         (275, 102), (292, 115), (292, 129), (29, 129)],
        [(309, 111), (327, 96), (362, 95), (395, 81), (410, 101), (409, 129), (309, 129)],
    ):
        extrude(panel, 0.045, 0.085)
        extrude(panel, 0.745, 0.785)

    for x, y, radius in [(138, 88, 22), (184, 88, 22), (272, 54, 21), (379, 90, 25)]:
        wheel = [(x + radius * cos(tau * i / 16), y + radius * sin(tau * i / 16)) for i in range(16)]
        extrude(wheel, 0, 0.06)
        extrude(wheel, 0.77, 0.83)


def build_outpost_bunks():
    item = stock_item("opdeco_bunks1", "Content/Map/Outposts/OutpostItems.xml")
    sprite = item.find("sprite")
    crop = sprite_crop(sprite)
    h, w, _ = crop.shape
    if (w, h) != (463, 387):
        raise ValueError("opdeco_bunks1: expected a 463×387 front sprite")
    cx, cy = (float(n) * extent for n, extent in zip(sprite.attrib["origin"].split(","), (w, h)))
    rung_rows = (107, 144, 176, 208, 240, 272, 304)
    frame = crop.copy()
    # The unpainted steel behind the modeled rungs takes its color from either side.
    for y in rung_rows:
        for py in range(y - 7, y + 12):
            row = frame[h - 1 - py]
            for x in range(39, 103):
                blend = (x - 38) / 65
                weight = min(1, (x - 38) / 5, (103 - x) / 5, (py - y + 8) / 4, (y + 12 - py) / 4)
                steel = row[38, :3] * (1 - blend) + row[103, :3] * blend
                row[x, :3] = row[x, :3] * (1 - weight) + steel * weight

    hardware, shell, lining, canvas, plate = range(5)
    images = [
        opaque_sprite("outpost_bunk_hardware", crop),
        opaque_sprite("outpost_bunk_shell", frame),
        opaque_sprite("outpost_bunk_lining", sprite_crop(item.find("DecorativeSprite"))),
        bpy.data.images.load(str(TEXTURES / "bunk_top.png")),
        bpy.data.images.load(str(TEXTURES / "bunk_bottom.png")),
    ]
    vertices, faces, face_uvs = [], [], []

    def front_uv(point):
        x, y, _ = point
        return x / w, 1 - y / h

    def add(points, surface, project=front_uv):
        corners = list(dict.fromkeys(points))
        start = len(vertices)
        vertices.extend(((x - cx) * PIXEL, -depth, (cy - y) * PIXEL) for x, y, depth in corners)
        faces.append(tuple(range(start, start + len(corners))))
        face_uvs.append((surface, [project(point) for point in corners]))

    def rounded(x0, y0, x1, y1, radii, depth):
        corners = ((x1, y0, -1, 1), (x1, y1, -1, -1), (x0, y1, 1, -1), (x0, y0, 1, 1))
        points = []
        for index, ((x, y, sx, sy), radius) in enumerate(zip(corners, radii)):
            for step in range(5):
                angle = (index - 1 + step / 4) * pi / 2
                points.append((x + radius * (sx + cos(angle)), y + radius * (sy + sin(angle)), depth))
        return points

    def join(first, second, surface, project=front_uv):
        for i in range(len(first)):
            j = (i + 1) % len(first)
            add([first[i], second[i], second[j], first[j]], surface, project)

    back = rounded(19, 10, 442, 381, (21,) * 4, 0)
    case = rounded(15, 6, 446, 385, (24,) * 4, 0.79)
    face = rounded(24, 15, 437, 376, (15,) * 4, 0.84)
    add(back, shell)
    # Wrap the outer steel across the depth using a band from inside the edge.
    join(back, case, shell, lambda p: front_uv((p[0] + (cx - p[0]) * (0.06 - 0.06 * p[2] / 0.79),
                                                p[1] + (cy - p[1]) * (0.06 - 0.06 * p[2] / 0.79), p[2])))
    join(case, face, shell)

    for offset, top, bottom, radii in ((0, 15, 191, (15, 0, 0, 15)), (157, 191, 376, (0, 15, 15, 0))):
        facade = rounded(24, top, 437, bottom, radii, 0.84)
        rim = rounded(108, 47 + offset, 410, 179 + offset, (12,) * 4, 0.84)
        mouth = rounded(116, 55 + offset, 403, 170 + offset, (8,) * 4, 0.802)
        rear = rounded(116, 55 + offset, 403, 170 + offset, (8,) * 4, 0.025)
        join(facade, rim, shell)
        join(rim, mouth, hardware)
        # Unwrap the lining from the back to the opening, with the seam in an upper corner.
        next_mouth = mouth[1:] + mouth[:1]
        next_rear = rear[1:] + rear[:1]
        lengths = list(accumulate((dist(a, b) for a, b in zip(mouth, next_mouth)), initial=0))
        for i, (a, b, c, d) in enumerate(zip(mouth, rear, next_rear, next_mouth)):
            add([a, b, c, d], lining,
                lambda p: (lengths[i + (p in (c, d))] / lengths[-1], 0.15 + p[2] * 0.8))
        add(reversed(rear), lining, lambda p: ((p[0] - 116) / 287, 1 - (p[1] - 55 - offset) / 115))

        def berth(x0, x1, y0, y1, back_depth, front_depth, top_surface):
            # Clip the four corners of the footprint so the mattress and its deck have soft edges.
            dx, dz = 4, 0.024
            footprint = [(x0 + dx, front_depth), (x1 - dx, front_depth), (x1, front_depth - dz),
                         (x1, back_depth + dz), (x1 - dx, back_depth), (x0 + dx, back_depth),
                         (x0, back_depth + dz), (x0, front_depth - dz)]
            upper = [(x, y0 + offset, depth) for x, depth in footprint]
            lower = [(x, y1 + offset, depth) for x, depth in footprint]

            def horizontal_uv(p):
                return (p[0] - x0) / (x1 - x0), (p[2] - back_depth) / (front_depth - back_depth)

            def edge_uv(p):
                return front_uv((182 + 214 * (p[0] - x0) / (x1 - x0), p[1], p[2]))

            add(upper, top_surface, horizontal_uv)
            add(reversed(lower), plate, horizontal_uv)
            join(upper, lower, hardware, edge_uv)

        berth(119, 401, 149, 165, 0.044, 0.784, plate)
        berth(122, 398, 134, 150, 0.060, 0.755, canvas)

        # Cross-sections trace the curtain's gathered hem and give the vertical folds depth.
        sections = ((60, 117, 222), (77, 117, 219), (96, 117, 213), (114, 117, 202),
                    (133, 118, 187), (150, 119, 168), (163, 121, 149), (168, 123, 136))
        curtain = []
        for section, (y, left, right) in enumerate(sections):
            row = []
            for column in range(13):
                t = column / 12
                fold = sin(t * tau * 3.25 + section * 0.29)
                row.append((left + (right - left) * t, y + offset,
                            0.813 + fold * (right - left) * 0.0003))
            curtain.append(row)
        for upper, lower in zip(curtain, curtain[1:]):
            for i in range(len(upper) - 1):
                add([upper[i], lower[i], lower[i + 1], upper[i + 1]], hardware)

    for y in rung_rows:
        base = rounded(42, y - 3.5, 99, y + 4, (3,) * 4, 0.831)
        barrel = rounded(42, y - 3.5, 99, y + 4, (3,) * 4, 0.88)
        cap = rounded(44, y - 2, 97, y + 2.5, (2,) * 4, 0.896)
        join(base, barrel, shell, lambda p: front_uv((p[0], p[1] + 9 * (0.88 - p[2]) / 0.049, p[2])))
        join(barrel, cap, hardware)
        add(reversed(cap), hardware)

    add_mesh("OutpostBunks", images, vertices, faces, face_uvs)


if __name__ == "__main__":
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete()
    build_bunk("BunkProjected", "bunk", "Content/Items/Misc/misc.xml",
          [[(6, 21), (13, 16.5), (40, 13.5), (62, 14), (157, 16.5), (164, 18), (167, 22)],
           [(6, 89), (13, 84.5), (40, 81.5), (62, 82), (157, 84.5), (164, 86), (167, 89)]],
          [(24, 31), (91, 99)], [(0, 6), (167, 173)])
    build_bunk("BunkWrecked", "bunkwrecked", "Content/Items/Shipwrecks/wreckeditems.xml",
          [[(6, 21), (10, 17), (20, 14.5), (38, 18), (79, 20), (110, 17), (147, 18), (158, 16), (167, 21)],
           [(6, 88), (11, 85), (19, 82.5), (44, 86), (79, 89), (112, 88), (137, 86), (158, 85), (167, 88)]],
          [(23, 31), (90, 98)], [(1, 6), (167, 172)])
    build_bunk("BunkMilitary", "opdeco_bunkbeds", "Content/Map/Outposts/OutpostItems.xml",
          [[(24, 46), (32, 35), (54, 31), (170, 29), (242, 32), (336, 32), (352, 38), (359, 47)],
           [(20, 181), (27, 170), (52, 164), (141, 165), (305, 163), (337, 164), (351, 170), (363, 181)]],
          [(51, 70), (186, 206)], [(0, 20), (365, 384)], size=(384, 264), depth=0.90,
          braces=[[(18, 109), (55, 69), (69, 69), (18, 120)],
                  [(315, 69), (328, 69), (366, 109), (366, 120)]],
          drawer_base=(206, 262))
    build("HospitalBed", "opdeco_hospitalbed", "Content/Map/Outposts/OutpostItems.xml", (416, 192), hospital_bed)
    build_outpost_bunks()
    bpy.ops.export_scene.gltf(filepath=str(HERE / "Bunks.glb"), use_selection=True, export_yup=True)
    # One GLB per item in Bunks/ (what the game loads); the combined file is removed.
    sys.path.insert(0, str(HERE.parents[2] / "Tools"))
    from split_model_batches import split_prop_glb
    split_prop_glb(HERE / "Bunks.glb")
