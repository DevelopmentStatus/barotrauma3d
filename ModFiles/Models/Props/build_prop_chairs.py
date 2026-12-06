"""Build the stock chair props with Blender 4.5.

Run blender --background --factory-startup --python-exit-code 1 --python
ModFiles/Models/Props/build_prop_chairs.py from the workspace root.
Pass -- <Barotrauma directory> to select another stock sprite source.
"""

from math import cos, sin, tau
from pathlib import Path
import sys
import tempfile

import bpy
from mathutils import Vector
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.dont_write_bytecode = True
from build_prop_bunks import HERE, PIXEL, material, rectangle, stock_side


XML = "Content/Map/Outposts/OutpostItems.xml"
SIDE, SURFACE, STEEL = range(3)


def surface_texture(side, name, sample, *, fabric=False):
    """Use the stock hue and contrast to make an orthographic material patch."""
    width, height = side.size
    pixels = np.empty(width * height * 4, dtype=np.float32)
    side.pixels.foreach_get(pixels)
    x, y = sample
    patch = pixels.reshape(height, width, 4)[height - y - 4:height - y + 3, x - 3:x + 4, :3]
    color = np.median(patch, axis=(0, 1))
    size = 256
    rng = np.random.default_rng(12 if fabric else 19)
    u, v = np.meshgrid(np.arange(size), np.arange(size))
    mottling = (np.sin(u * 0.029 + v * 0.017) + np.cos(v * 0.041 - u * 0.023)) * 0.009
    detail = rng.normal(0, 0.015, (size, size)) + mottling
    if fabric:
        detail += 0.011 * (np.cos(u * tau / 4) + np.cos(v * tau / 4))
        inset = np.minimum.reduce([u, v, size - 1 - u, size - 1 - v])
        # A subtle seam around the usable surface of each cushion.
        detail -= 0.09 * np.exp(-((inset - 7) / 2.0) ** 2)
    else:
        detail += 0.011 * np.sin(v * 0.68 + np.sin(u * 0.023))
    rgba = np.ones((size, size, 4), dtype=np.float32)
    rgba[:, :, :3] = np.clip(color + detail[:, :, None], 0, 1)
    image = bpy.data.images.new(name, width=size, height=size, alpha=False)
    image.pixels.foreach_set(rgba.ravel())
    with tempfile.TemporaryDirectory() as temp:
        image.filepath_raw = str(Path(temp) / f"{name}.png")
        image.file_format = "PNG"
        image.save()
        image.pack()
    return image


class ProjectedPropMesh:
    def __init__(self, name, images, size, origin):
        self.name = name
        self.size = size
        self.origin = origin
        self.images = images
        self.points = []
        self.faces = []
        self.surfaces = []

    def face(self, indices, surface, uv=None):
        self.faces.append(indices)
        if surface == SIDE and uv is None:
            w, h = self.size
            uv = [((0.5 + self.points[i][0] * (w - 1) / w) / w,
                   1 - (0.5 + self.points[i][1] * (h - 1) / h) / h)
                  for i in indices]
        self.surfaces.append((surface, uv))

    def profile(self, contour, rear, front, *, surface_edges=(), vertical=False, bevel=0, underside=()):
        """Extrude a clockwise sprite contour between two depths, in sprite pixels."""
        start = len(self.points)
        n = len(contour)
        axis = 1 if vertical else 0
        low = min(p[axis] for p in contour)
        span = max(p[axis] for p in contour) - low
        # Small bevels ease the transition from the projected side into the cushion.
        origin = tuple(sum(p[a] for p in contour) / n for a in (0, 1))
        rings = [(front, 1), (rear, 1)]
        if bevel:
            rings = [(front, 0.90), (front - bevel, 1), (rear + bevel, 1), (rear, 0.90)]
        for depth, scale in rings:
            self.points.extend((origin[0] + (x - origin[0]) * scale,
                                origin[1] + (y - origin[1]) * scale, depth) for x, y in contour)
        self.face(tuple(start + i for i in reversed(range(n))), SIDE)
        self.face(tuple(start + (len(rings) - 1) * n + i for i in range(n)), SIDE)

        for r in range(len(rings) - 1):
            for i in range(n):
                j = (i + 1) % n
                a, b = start + r * n, start + (r + 1) * n
                indices = (a + i, a + j, b + j, b + i)
                if i in surface_edges:
                    uv = [((self.points[k][axis] - low) / span,
                           (self.points[k][2] - rear) / (front - rear)) for k in indices]
                    self.face(indices, SURFACE, uv)
                elif bevel and i not in underside:
                    # The edge roll carries the same fabric as the seat or back.
                    uv = [(0.35, 0.08), (0.65, 0.08), (0.65, 0.92), (0.35, 0.92)]
                    self.face(indices, SURFACE, uv)
                else:
                    self.face(indices, STEEL, [(0, 1), (1, 1), (1, 0), (0, 0)])

    def bar(self, a, b, width, height):
        """A rectangular support between two points in sprite and depth coordinates."""
        a, b = Vector(a), Vector(b)
        direction = (b - a).normalized()
        # Work in model coordinates so the generated box winds outwards.
        direction = Vector((direction.x, -direction.z, -direction.y))
        across = direction.cross(Vector((0, 0, 1)))
        if across.length < 0.001:
            across = Vector((1, 0, 0))
        across = across.normalized() * (width / 2)
        up = direction.cross(across).normalized() * (height / 2)
        start = len(self.points)
        for end in (a, b):
            for offset in (-across - up, across - up, across + up, -across + up):
                self.points.append((end.x + offset.x, end.y - offset.z, end.z - offset.y))
        for face in ((3, 2, 1, 0), (4, 5, 6, 7), (0, 1, 5, 4),
                     (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)):
            self.face(tuple(start + i for i in face), STEEL, [(0, 0), (1, 0), (1, 1), (0, 1)])

    def wheel(self, x, y, radius, rear, front):
        """Model a tire, rim, hub and spokes with open space between spokes."""
        count = 24 if radius > 30 else 16

        def at(r, angle):
            return (x + r * cos(angle), y + r * sin(angle))

        def ring(outer, inner, back, fore, *, tire=False):
            start = len(self.points)
            for depth in (fore, back):
                for r in (outer, inner):
                    self.points.extend((*at(r, tau * i / count), depth) for i in range(count))
            for i in range(count):
                j = (i + 1) % count
                a, b, c, d = (start + k * count for k in range(4))
                self.face((a + j, a + i, b + i, b + j), SIDE)
                self.face((c + i, c + j, d + j, d + i), SIDE)
                uv = [(i / count, 1), (j / count, 1), (j / count, 0), (i / count, 0)]
                if tire:
                    # Wrap a narrow strip of the stock tire around the tread.
                    w, h = self.size
                    tread = [at(outer * fraction, tau * k / count)
                             for fraction, k in ((0.97, i), (0.97, j), (0.92, j), (0.92, i))]
                    uv_tread = [(px / w, 1 - py / h) for px, py in tread]
                    self.face((a + i, a + j, c + j, c + i), SIDE, uv_tread)
                else:
                    self.face((a + i, a + j, c + j, c + i), STEEL, uv)
                self.face((b + j, b + i, d + i, d + j), STEEL, uv)

        ring(radius, radius * 0.79, rear, front, tire=True)
        ring(radius * 0.80, radius * 0.68, rear + 1, front - 1)
        self.profile([at(radius * 0.30, tau * i / 16) for i in range(16)], rear + 1, front - 1)
        for i in range(5):
            angle = i * tau / 5 + 0.24
            self.profile([at(radius * 0.26, angle - 0.30), at(radius * 0.70, angle - 0.17),
                          at(radius * 0.70, angle + 0.17), at(radius * 0.26, angle + 0.30)],
                         rear + 2, front - 2)

    def finish(self):
        cx, cy = self.origin
        mesh = bpy.data.meshes.new(self.name)
        mesh.from_pydata([((x - cx) * PIXEL, -d * PIXEL, (cy - y) * PIXEL)
                          for x, y, d in self.points], [], self.faces)
        if mesh.validate():
            raise ValueError(f"{self.name}: invalid mesh geometry")
        mesh.update()
        for image in self.images:
            mesh.materials.append(material(image))
        uv = mesh.uv_layers.new(name="UVMap")
        for polygon, (surface, values) in zip(mesh.polygons, self.surfaces):
            polygon.material_index = surface
            for index, value in zip(polygon.loop_indices, values):
                uv.data[index].uv = value
        obj = bpy.data.objects.new(self.name, mesh)
        bpy.context.scene.collection.objects.link(obj)
        obj.select_set(True)


class ChairMesh(ProjectedPropMesh):
    def __init__(self, name, prefab, size, upholstery_sample, steel_sample):
        side, origin = stock_side(prefab, XML, size)
        images = [
            side,
            surface_texture(side, f"{prefab}_upholstery", upholstery_sample, fabric=True),
            surface_texture(side, f"{prefab}_steel", steel_sample),
        ]
        super().__init__(name, images, size, origin)


def cafeteria(chair):
    p = chair.profile
    for rear, front in ((14, 22), (83, 91)):
        p([(6, 6), (16, 5), (40, 108), (36, 112), (29, 90)], rear, front)
    p([(8, 3), (15, 0), (20, 5), (28, 49), (27, 59), (21, 60), (16, 52)],
      7, 98, surface_edges=(2, 3, 4), vertical=True, bevel=4)
    p([(35, 105), (41, 100), (66, 97), (113, 97), (130, 100), (135, 106),
       (130, 111), (41, 111)], 1, 104, surface_edges=range(5), bevel=4, underside=(6,))
    p([(38, 108), (133, 108), (136, 119), (133, 125), (39, 125), (34, 121)], 0, 105)
    for rear, front in ((0, 9), (96, 105)):
        p([(37, 118), (49, 120), (41, 139), (25, 239), (20, 239), (30, 153)], rear, front)
        p([(121, 120), (135, 119), (142, 169), (150, 239), (144, 239), (127, 143)], rear, front)
        p([(45, 121), (127, 121), (130, 145), (113, 132), (101, 126),
           (78, 124), (61, 128), (42, 144)], rear, front)


def metal_set(chair):
    p = chair.profile
    for x in (24, 164):
        p([(x + 3, 1), (x + 80, 1), (x + 79, 44), (x + 83, 75),
           (x + 77, 82), (x, 81), (x + 2, 56)], 1, 13)
        p([(x + 9, 8), (x + 76, 8), (x + 78, 18), (x + 77, 36),
           (x + 71, 42), (x + 11, 42), (x + 7, 36), (x + 7, 16)], 12, 23, bevel=2)
        p([(x + 2, 73), (x + 77, 73), (x + 83, 79), (x + 80, 86),
           (x + 2, 86), (x - 2, 81)], 9, 83, surface_edges=(0, 1), bevel=3, underside=(3,))
    p([(8, 79), (261, 79), (267, 86), (262, 93), (11, 93), (2, 87)], 35, 74)
    for rear, front in ((12, 22), (69, 80)):
        p([(16, 88), (24, 88), (17, 158), (12, 162), (7, 158)], rear, front)
        p([(242, 88), (250, 88), (264, 158), (259, 162), (253, 158)], rear, front)


def wheelchair(chair):
    p = chair.profile
    p([(44, 5), (54, 9), (64, 23), (73, 58), (74, 86), (60, 90),
       (53, 39), (48, 20)], 13, 109, surface_edges=(1, 2, 3), vertical=True)
    p([(70, 82), (147, 82), (164, 87), (167, 108), (161, 115),
       (71, 117)], 14, 108, surface_edges=(0, 1))
    p(rectangle(79, 159, 115, 126), 17, 105)
    for rear, front, foot_inner in ((7, 16, 50), (106, 115, 72)):
        for rail in (
            [(6, 4), (27, 1), (40, 0), (54, 9), (59, 20), (54, 22), (47, 14), (36, 8), (10, 12)],
            [(62, 77), (65, 67), (79, 59), (146, 58), (161, 63), (168, 72), (165, 79),
             (158, 69), (146, 65), (79, 65), (69, 71), (66, 82)],
            [(160, 72), (169, 76), (169, 186), (163, 191), (160, 169)],
            [(75, 112), (80, 105), (170, 156), (165, 165)],
            [(81, 164), (154, 164), (163, 171), (161, 181), (87, 177)],
            [(151, 137), (174, 137), (190, 142), (204, 169), (217, 203), (211, 206),
             (198, 172), (187, 149), (174, 144), (151, 144)],
        ):
            p(rail, rear, front)
        p([(211, 202), (240, 191), (245, 197), (218, 209), (211, 209)],
          min(rear, foot_inner), max(front, foot_inner))
    chair.bar((69, 154, 8), (69, 154, 114), 7, 7)
    chair.bar((158, 203, 9), (158, 203, 113), 5, 5)
    for rear, front in ((0, 12), (110, 122)):
        chair.wheel(68, 155, 67, rear, front)
        chair.wheel(158, 204, 20, rear + 2, front - 2)


def swivel_base(chair, x, seat, foot, depth, reach):
    p = chair.profile
    p(rectangle(x - 9, x + 9, seat, seat + 15), depth - 12, depth + 12)
    p(rectangle(x - 5, x + 5, seat + 15, foot - 15), depth - 7, depth + 7)
    p([(x - 10, foot - 19), (x + 10, foot - 19), (x + 12, foot),
       (x - 12, foot)], depth - 11, depth + 11)
    # The stock sprite shows a splayed pedestal. Give it feet on both axes.
    for i in range(5):
        angle = (i + 0.5) * tau / 5
        dx, dd = cos(angle), sin(angle)
        chair.bar((x + 6 * dx, foot - 11, depth + 6 * dd),
                  (x + reach * dx, foot - 3, depth + reach * 0.85 * dd), 15, 6)


def executive(chair):
    p = chair.profile
    p([(37, 1), (46, 0), (50, 8), (48, 44), (54, 68), (64, 95),
       (66, 111), (61, 129), (54, 139), (43, 138), (41, 128), (46, 106),
       (47, 90), (39, 71), (34, 50), (34, 14)], 10, 112,
      surface_edges=range(1, 9), vertical=True, bevel=5)
    p([(56, 146), (68, 142), (137, 141), (155, 144), (166, 152),
       (173, 162), (173, 173), (161, 173), (149, 167), (59, 168), (55, 162)],
      6, 116, surface_edges=range(6), bevel=5, underside=(7, 8))
    p([(37, 163), (143, 166), (134, 178), (105, 186), (70, 184), (47, 178)], 13, 109)
    for rear, front in ((0, 13), (109, 122)):
        p([(89, 117), (103, 117), (99, 136), (87, 176), (76, 176), (83, 148)], rear, front)
        p(rectangle(72, 141, 114, 121), rear, front)
        p([(36, 77), (35, 87), (22, 99), (20, 142), (27, 170), (46, 184),
           (75, 189), (97, 176), (103, 184), (82, 201), (53, 197), (27, 186),
           (15, 165), (11, 136), (13, 98), (21, 87)], rear + 2, front - 2)
    swivel_base(chair, 74, 185, 266, 61, 59)


def office_left(chair):
    p = chair.profile
    p([(119, 2), (129, 0), (126, 10), (121, 31), (119, 60), (114, 69),
       (110, 67), (111, 37), (112, 15)], 9, 99,
      surface_edges=(5, 6, 7), vertical=True, bevel=4)
    for rear, front in ((6, 15), (93, 102)):
        p([(125, 30), (137, 38), (140, 47), (127, 78), (103, 145),
           (95, 151), (94, 137), (121, 64), (129, 43), (123, 40)], rear, front)
    p([(7, 122), (18, 118), (72, 118), (97, 121), (105, 129), (103, 143),
       (96, 149), (70, 151), (14, 149), (5, 143), (4, 132)], 2, 106,
      surface_edges=(0, 1, 2, 3, 10), bevel=4, underside=(6, 7))
    swivel_base(chair, 63, 149, 238, 55, 61)


def office_right(chair):
    p = chair.profile
    p([(9, 1), (17, 0), (23, 8), (25, 23), (24, 48), (31, 66), (41, 90),
       (48, 111), (49, 141), (42, 164), (32, 175), (19, 174), (16, 168),
       (20, 147), (25, 117), (18, 85), (8, 56), (4, 35), (4, 13)], 9, 109,
      surface_edges=range(1, 10), vertical=True, bevel=4)
    p([(36, 142), (48, 136), (91, 132), (122, 134), (137, 140), (144, 151),
       (141, 160), (129, 162), (108, 158), (51, 160), (37, 167)], 4, 114,
      surface_edges=range(5), bevel=5, underside=(7, 8))
    p([(37, 159), (98, 158), (102, 175), (86, 183), (57, 178), (36, 171)], 15, 103)
    for rear, front in ((0, 13), (105, 118)):
        p(rectangle(66, 115, 96, 102), rear, front)
        p([(78, 102), (89, 102), (93, 173), (86, 182), (76, 177)], rear + 1, front - 1)
    swivel_base(chair, 73, 172, 238, 59, 58)


def main():
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete()
    for name, prefab, size, upholstery, steel, geometry in (
        ("CafeteriaChair", "op_cafeteriachair", (152, 240), (83, 102), (40, 130), cafeteria),
        ("MetalChairSet", "op_metalchair", (269, 162), (58, 24), (65, 57), metal_set),
        ("Wheelchair", "opdeco_wheelchair2", (249, 225), (131, 97), (135, 62), wheelchair),
        ("ExecutiveChair", "opdeco_officechair", (180, 267), (148, 151), (90, 176), executive),
        ("OfficeChairLeft", "opdeco_chair1", (144, 240), (66, 130), (85, 227), office_left),
        ("OfficeChairRight", "opdeco_chair2", (144, 240), (106, 143), (79, 164), office_right),
    ):
        chair = ChairMesh(name, prefab, size, upholstery, steel)
        geometry(chair)
        chair.finish()
    bpy.ops.export_scene.gltf(filepath=str(HERE / "Chairs.glb"), use_selection=True, export_yup=True)
    # One GLB per item in Chairs/ (what the game loads); the combined file is removed.
    sys.path.insert(0, str(HERE.parents[2] / "Tools"))
    from split_model_batches import split_prop_glb
    split_prop_glb(HERE / "Chairs.glb")


if __name__ == "__main__":
    main()
