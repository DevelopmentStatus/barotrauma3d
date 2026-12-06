"""Export the stock table, desk and bench models to Tables.glb with Blender 4.5.

Run from the workspace root:
    blender --background --factory-startup --python-exit-code 1 --python ModFiles/Models/Props/build_prop_tables.py

Pass -- <Barotrauma directory> to select a different stock sprite source.
"""

from math import cos, sin, tau
from pathlib import Path
import sys
import xml.etree.ElementTree as ET

import bpy

sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.dont_write_bytecode = True
from build_prop_bunks import GAME, HERE, opaque_sprite, rectangle, sprite_crop
from build_prop_chairs import ProjectedPropMesh, SIDE, STEEL, SURFACE, surface_texture


class TableMesh(ProjectedPropMesh):
    """Trace the stock elevations in percentages and specify depth in reference sprite pixels."""

    def __init__(self, prefab, sprite, depth, top_sample, metal_sample, fabric=False):
        crop = sprite_crop(sprite)
        height, width, _ = crop.shape
        self.depth = depth
        side = opaque_sprite(prefab + "_side", crop)
        self.width, self.height = width, height
        images = [
            side,
            surface_texture(side, prefab + "_surface", self.sample(top_sample), fabric=fabric),
            surface_texture(side, prefab + "_frame", self.sample(metal_sample)),
        ]
        origin = tuple(float(v) * extent for v, extent in zip(sprite.attrib["origin"].split(","), (width, height)))
        super().__init__("Furniture_" + prefab, images, (width, height), origin)

    def sample(self, point):
        x, y = point
        return round(self.width * x / 100), round(self.height * y / 100)

    def part(self, contour, back=0, front=100, *, top=(), bevel=0, bottom=()):
        self.profile([(self.width * x / 100, self.height * y / 100) for x, y in contour],
                     self.depth * back / 100, self.depth * front / 100,
                     surface_edges=top, bevel=bevel, underside=bottom)

    def slab(self, x0, x1, y0, y1, back=0, front=100, *, bevel=2):
        self.part(rectangle(x0, x1, y0, y1), back, front, top=(0,), bevel=bevel, bottom=(2,))

    def support(self, x0, x1, y0, y1, back=8, front=19):
        for a, b in ((back, front), (100 - front, 100 - back)):
            self.part(rectangle(x0, x1, y0, y1), a, b)

    def brace(self, a, b, thickness):
        a, b = ((*self.sample((x, y)), self.depth * z / 100) for x, y, z in (a, b))
        self.bar(a, b, thickness, thickness)

    def pedestal(self, x, rings):
        """Turn the flared foot and stem around the centre of the tabletop."""
        count = 24
        start = len(self.points)
        for y, rx, rz in rings:
            for i in range(count):
                angle = tau * i / count
                self.points.append(((x + rx * cos(angle)) * self.width / 100,
                                    y * self.height / 100, self.depth * (0.5 + rz * sin(angle) / 100)))
        for ring in range(len(rings) - 1):
            for i in range(count):
                j = (i + 1) % count
                a = start + ring * count
                self.face((a + i, a + j, a + count + j, a + count + i), SIDE)
        for ring, order in ((0, reversed(range(count))), (len(rings) - 1, range(count))):
            a = start + ring * count
            indices = tuple(a + i for i in order)
            uv = [(0.5 + 0.45 * cos(tau * i / count), 0.5 + 0.45 * sin(tau * i / count))
                  for i in (index - a for index in indices)]
            self.face(indices, STEEL, uv)


def dining(table, *, small=False):
    height = 12 if small else 13
    table.slab(0, 100, 0, height, bevel=3)
    radius = 7 if small else 9
    foot = 34 if small else 40
    table.pedestal(50, ((height - 1, radius, 11), (85, radius, 11), (88, radius + 2, 13),
                        (94, foot * 0.64, 28), (98, foot, 39), (99.5, foot, 39)))


def small_table(table):
    table.slab(0, 100, 0, 13, bevel=4)
    table.part(rectangle(10, 90, 12, 18), 10, 90)
    table.part(rectangle(40, 60, 17, 93), 41, 59)
    table.part([(36, 92), (64, 92), (90, 98), (90, 100), (10, 100), (10, 98)], 12, 88)


def large_table(table):
    table.slab(0, 100, 0, 13, bevel=4)
    table.part(rectangle(5, 95, 12, 19), 8, 92)
    for x0, x1 in ((5, 10), (90, 95)):
        table.support(x0, x1, 17, 97)
        table.support(x0 - 1.4, x1 + 1.4, 93, 100, 6, 21)


def industrial_table(table):
    table.slab(0, 100, 0, 16, bevel=3)
    table.part(rectangle(1, 99, 15, 95), 7, 93)
    table.slab(0, 100, 95, 100, 4, 96, bevel=0)
    for x0, x1 in ((2, 4), (34, 36), (65, 67), (95, 98)):
        table.support(x0, x1, 18, 95, 5, 8)


def cafeteria_table(table):
    table.part([(6, 1), (94, 1), (97, 5), (98, 16), (91, 12), (9, 12), (2, 16), (3, 5)],
               top=(0, 1, 7), bevel=4)
    legs = (
        [(3, 6), (10, 9), (7, 21), (2.5, 99), (0, 99), (1.5, 57)],
        [(90, 9), (97, 6), (98.5, 57), (100, 99), (97.5, 99), (93, 21)],
    )
    for back, front in ((3, 11), (89, 97)):
        for leg in legs:
            table.part(leg, back, front)
        table.brace((8, 26, (back + front) / 2), (94, 54, (back + front) / 2), 4)
        table.brace((92, 25, (back + front) / 2), (7, 56, (back + front) / 2), 4)


def office_console(table, *, open_base=False):
    if open_base:
        table.slab(3, 96, 53, 61, bevel=1)
        table.slab(3, 96, 95, 100, bevel=0)
        table.support(3, 10, 59, 97, 0, 9)
        table.support(89, 96, 59, 97, 0, 9)
        table.part([(3, 58), (48, 39), (92, 39), (96, 42), (96, 58)], 3, 97, top=(0, 1))
        table.part([(56, 17), (70, 8), (81, 15), (84, 39), (75, 40), (73, 17), (65, 22)], 18, 82)
        table.part([(5, 41), (59, 1), (63, 3), (10, 44)], 4, 96, top=(0,), bevel=3)
        table.part([(27, 31), (65, 10), (72, 16), (32, 35)], 15, 85)
        return

    table.part([(5, 54), (46, 32), (90, 32), (95, 36), (95, 82), (88, 88), (12, 88), (5, 82)],
               3, 97, top=(0, 1, 2), bevel=3)
    table.part([(33, 32), (89, 3), (91, 6), (35, 36)], 0, 100, top=(0,), bevel=3)
    table.part([(47, 30), (88, 10), (89, 14), (49, 34)], 12, 88, top=(0,))
    table.part([(74, 32), (81, 22), (85, 21), (91, 33), (87, 35), (82, 27), (78, 33)], 19, 81)
    for back, front in ((5, 14), (86, 95)):
        table.part([(11, 85), (21, 87), (26, 95), (82, 95), (87, 86), (94, 83),
                    (88, 96), (80, 100), (21, 100)], back, front)
    table.slab(19, 87, 95, 100, 13, 87, bevel=0)


def office_desk(table, *, equipped=False):
    top = 46 if equipped else 1
    table.slab(0 if equipped else 2, 100 if equipped else 98, top, top + 12, bevel=2)
    table.part([(1, top + 12), (99, top + 12), (96, 98), (4, 98)], 6, 94)
    if equipped:
        table.part([(5, 3), (32, 3), (34, 45), (4, 45)], 13, 84, top=(0,))
        table.part([(35, 15), (41, 4), (88, 3), (93, 12), (93, 41), (35, 41)],
                   10, 56, top=(0, 1, 2), bevel=3)
        table.part([(66, 37), (94, 33), (99, 43), (98, 46), (65, 46)], 62, 92, top=(0, 1))


def cashier(table):
    table.slab(0, 82, 1, 7, bevel=2)
    table.part([(3, 6), (42, 6), (69, 52), (100, 52), (100, 74), (3, 74)],
               3, 97, top=(0, 1, 2), bevel=3)
    table.slab(3, 100, 73, 79, bevel=0)
    table.support(3, 8, 77, 100, 0, 11)
    table.support(95, 100, 77, 100, 0, 11)
    table.part(rectangle(8, 95, 79, 96), 18, 82)


def marble_cashier(table):
    table.part([(0, 13), (21, 0), (80, 0), (100, 13), (100, 17), (0, 17)],
               top=(0, 1, 2), bevel=3)
    table.part(rectangle(1, 16, 16, 99), 4, 96)
    table.part(rectangle(85, 99, 16, 99), 4, 96)
    table.part(rectangle(15, 86, 16, 99), 40, 60)
    table.slab(0, 100, 97, 100, bevel=0)


def research(table):
    table.part([(2, 33), (18, 4), (83, 4), (98, 32), (98, 42), (2, 42)],
               9, 27, top=(0, 1, 2), bevel=2)
    table.slab(0, 100, 40, 53, bevel=3)
    for x0, x1 in ((1, 30), (79, 99)):
        table.part(rectangle(x0, x1, 52, 88), 7, 93)
        table.slab(x0, x1, 76, 83, 3, 97, bevel=1)
        table.support(x0 + 1, x1 - 1, 87, 100, 9, 22)


def autopsy(table):
    table.slab(10, 90, 21, 27, bevel=2)
    table.support(10, 12, 25, 89, 4, 14)
    table.support(70, 72, 53, 89, 5, 15)
    table.slab(11, 72, 75, 78, 7, 90, bevel=0)
    table.part([(55, 30), (70, 26), (73, 41), (70, 63), (66, 66), (56, 64), (53, 51)],
               16, 84, top=(0,))
    table.part(rectangle(69, 72, 0, 22), 16, 23)
    table.part(rectangle(71, 83, 29, 34), 20, 73)


def alien_table(table):
    table.part([(1, 32), (10, 31), (17, 23), (37, 30), (70, 30), (83, 22), (91, 31),
                (99, 32), (92, 45), (7, 45)], 2, 98, top=range(7), bevel=10)
    table.part([(6, 43), (94, 43), (89, 55), (83, 58), (17, 58), (11, 53)], 6, 94)
    table.part([(16, 56), (83, 56), (80, 78), (85, 89), (14, 89), (19, 74)], 21, 79,
               bevel=5)
    for z in (17, 83):
        for points in (((20, 55, z), (11, 68, z), (13, 79, z), (20, 86, z)),
                       ((84, 49, z), (92, 59, z), (87, 73, z), (92, 89, z))):
            for start, end in zip(points, points[1:]):
                table.brace(start, end, 9)


def workbench(table):
    table.slab(0, 100, 48, 53, bevel=3)
    for x0, x1 in ((4, 31), (67, 96)):
        table.part(rectangle(x0, x1, 52, 100), 9, 91, bevel=2)
    table.part(rectangle(30, 69, 52, 77), 8, 21)
    table.part(rectangle(5, 94, 13, 48), 6, 16, bevel=2)
    for x in (7, 90):
        table.part(rectangle(x, x + 2, 2, 16), 6, 16)
    table.slab(6, 93, 0, 3, 5, 28, bevel=0)


def cafeteria_bench(table):
    for y in (0, 11, 22, 33):
        table.slab(7, 96, y, y + 10, 3, 19, bevel=1)
    for x in (16, 80):
        table.part(rectangle(x, x + 2, 41, 62), 7, 16)
    table.slab(0, 100, 61, 73, bevel=4)
    for a, b in ((6, 15), (85, 94)):
        table.support(a, b, 71, 100, 5, 17)


def padded_bench(table, *, style):
    x0, x1 = (5, 95) if style == "office" else (1, 99)
    spans = 4 if style == "hr" else 3
    seat_top, seat_bottom = (2, 43) if style == "hr" else (48, 70)
    table.slab(x0, x1, seat_bottom - 2, 91 if style == "hr" else 83, 3, 97, bevel=2)
    step = (x1 - x0) / spans
    for i in range(spans):
        left = x0 + step * i
        table.slab(left + 0.4, left + step - 0.4, seat_top, seat_bottom, 13, 94, bevel=4)
    if style == "hr":
        return
    table.part([(x0, 50), (x0, 22), (x0 + 10, 10), (41, 3), (63, 3),
                (x1 - 8, 12), (x1, 25), (x1, 53)], 2, 28, bevel=4, top=(1, 2, 3, 4, 5))
    for x in (x0, 32, 62, x1 - 2):
        table.support(x, x + 2, 81, 99, 8, 20)
    if style == "office":
        for left in (0, 94):
            table.part(rectangle(left, left + 6, 30, 83), 5, 96, bevel=4, top=(0,))


def armchair(table):
    table.part([(8, 48), (5, 26), (19, 14), (81, 14), (95, 26), (92, 55)],
               4, 31, top=(1, 2, 3), bevel=5)
    table.slab(10, 90, 36, 64, 22, 93, bevel=7)
    table.slab(9, 91, 63, 84, 5, 97, bevel=4)
    for contour in ([(0, 15), (3, 4), (11, 0), (20, 4), (24, 15), (26, 58), (9, 66), (9, 27)],
                    [(74, 58), (76, 15), (80, 4), (89, 0), (97, 4), (100, 15), (91, 27), (91, 66)]):
        table.part(contour, 5, 96, top=(1, 2, 3), bevel=4)
    table.support(12, 20, 83, 99)
    table.support(80, 88, 83, 99)


# Mesh names use the prefab identifiers so both items and structures can use the same lookup.
PROFILES = {
    "opdeco_diningtable": (dining, 158, (50, 3), (51, 50)),
    "opdeco_diningtablesmall": (lambda mesh: dining(mesh, small=True), 130, (50, 4), (50, 50)),
    "opdeco_smalltable": (small_table, 126, (55, 6), (47, 52)),
    "opdeco_largetable": (large_table, 170, (59, 6), (7, 53)),
    "opdeco_largetable2": (industrial_table, 194, (55, 5), (50, 49)),
    "op_cafeteriatable": (cafeteria_table, 165, (50, 7), (4, 33)),
    "opdeco_officedesk1": (office_console, 174, (62, 18), (68, 49)),
    "opdeco_officedesk2": (lambda mesh: office_desk(mesh, equipped=True), 185, (52, 48), (52, 80)),
    "opdeco_officedesk3": (office_desk, 65, (50, 6), (48, 50)),
    "opdeco_officedesk4": (lambda mesh: office_console(mesh, open_base=True), 172, (61, 14), (80, 52)),
    "opdeco_desk": (cashier, 160, (50, 5), (24, 35)),
    "opdeco_cashier_desk": (marble_cashier, 136, (54, 9), (14, 43)),
    "op_researchtable": (research, 193, (50, 50), (65, 24)),
    "op_husktable": (autopsy, 143, (42, 24), (67, 50)),
    "aliendissectiontable": (alien_table, 246, (52, 32), (32, 67)),
    "workbench": (workbench, 170, (46, 50), (17, 80)),
    "op_cafeteriabench": (cafeteria_bench, 105, (42, 64), (42, 20)),
    "opdeco_hrbench": (lambda mesh: padded_bench(mesh, style="hr"), 98, (12, 16), (18, 68), True),
    "opdeco_officebench": (lambda mesh: padded_bench(mesh, style="office"), 140, (50, 52), (42, 69), True),
    "opdeco_medbench": (lambda mesh: padded_bench(mesh, style="medical"), 119, (52, 42), (48, 62), True),
    "op_smallcouch": (armchair, 144, (50, 50), (17, 91), True),
}


if __name__ == "__main__":
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete()
    sources = ("Content/Map/StructurePrefabs.xml", "Content/Map/Outposts/OutpostStructurePrefabs.xml",
               "Content/Map/Outposts/OutpostItems.xml")
    prefabs = {prefab.get("identifier", "").lower(): prefab for path in sources for prefab in ET.parse(GAME / path).getroot()}
    for identifier, (geometry, *parameters) in PROFILES.items():
        sprite = next(child for child in prefabs[identifier] if child.tag.lower() == "sprite")
        mesh = TableMesh(identifier, sprite, *parameters)
        geometry(mesh)
        mesh.finish()
    bpy.ops.export_scene.gltf(filepath=str(HERE / "Tables.glb"), use_selection=True, export_yup=True)
    # One GLB per item in Tables/ (what the game loads); the combined file is removed.
    sys.path.insert(0, str(HERE.parents[2] / "Tools"))
    from split_model_batches import split_prop_glb
    split_prop_glb(HERE / "Tables.glb")
