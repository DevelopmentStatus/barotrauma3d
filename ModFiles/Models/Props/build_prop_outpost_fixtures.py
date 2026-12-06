"""Build OutpostFixtures.glb with Blender 4.5.

Run with --background --factory-startup --python-exit-code 1 --python.
Pass -- <Barotrauma directory> to select a different stock sprite source.

Built-in ImageGen prompt for worn_steel.png:
Create one square seamless tileable flat orthographic PBR base-color texture of worn dark
desaturated green-gray painted steel for industrial sci-fi vending cabinet side panels, roof
and a cylindrical recycling bin. Fine pale scratches, mottled dark grime and chipped paint,
restrained dull oxidization. Medium-dark cool steel with subtle mottling, evenly exposed matte
diffuse color. Full bleed uniform material to all edges, no objects, no seams, no panels, no
lines, no rivets, no labels, no directionally lit highlights, no shadows, no perspective.
It should read as an aged painted metal surface at about one meter across. Matching general
atmosphere of the supplied screenshot.
"""

from pathlib import Path
from runpy import run_path
import sys
import tempfile
import xml.etree.ElementTree as ET

import bpy
import numpy as np


HERE = Path(__file__).resolve().parent
GAME = Path(sys.argv[sys.argv.index("--") + 1]) if "--" in sys.argv else HERE.parents[2] / "build/test-game"
PIXEL = 0.005  # metres at the reference item scale of 0.5
FRONT, STEEL = range(2)


def sprite_of(item):
    """The item's main sprite element (the XML files mix <sprite> and <Sprite>)."""
    return next((child for child in item if child.tag.lower() == "sprite"), None)


def stock_front(item, items, expected_size, folder="Content/Map/Outposts"):
    sprite = sprite_of(item)
    parent = items.get(item.get("variantof"))
    inherited = {} if parent is None else sprite_of(parent).attrib
    attributes = {key.lower(): value for key, value in (inherited | sprite.attrib).items()}
    x, y, w, h = map(int, attributes["sourcerect"].split(","))
    if (w, h) != expected_size:
        raise ValueError(f"{item.get('identifier')}: unexpected sprite dimensions {(w, h)}")
    origin = tuple(float(value) * size for value, size in zip(attributes.get("origin", "0.5,0.5").split(","), (w, h)))
    texture = attributes["texture"]
    path = GAME / texture if "/" in texture else GAME / folder / texture
    atlas = bpy.data.images.load(str(path), check_existing=True)
    aw, ah = atlas.size
    pixels = np.empty(aw * ah * 4, dtype=np.float32)
    atlas.pixels.foreach_get(pixels)
    crop = pixels.reshape(ah, aw, 4)[ah - y - h:ah - y, x:x + w].copy()

    # Fill the transparent border with nearby solid colors before projecting an opaque face.
    solid = crop[:, :, 3] >= 0.75
    rows = np.flatnonzero(solid.any(axis=1))
    columns = np.arange(w)
    nearest_x = []
    for row in rows:
        opaque_x = columns[solid[row]]
        nearest_x.append(opaque_x[np.abs(opaque_x[:, None] - columns).argmin(axis=0)])
    nearest_x = np.array(nearest_x)
    x_distance_sq = (nearest_x - columns) ** 2
    for row in range(h):
        clear = columns[~solid[row]]
        nearest_row = ((rows[:, None] - row) ** 2 + x_distance_sq[:, clear]).argmin(axis=0)
        crop[row, clear, :3] = crop[rows[nearest_row], nearest_x[nearest_row, clear], :3]
    crop[:, :, 3] = 1.0

    name = item.get("identifier") + "_front"
    image = bpy.data.images.new(name, width=w, height=h, alpha=False)
    image.pixels.foreach_set(crop.ravel())
    with tempfile.TemporaryDirectory() as temp:
        image.filepath_raw = str(Path(temp) / (name + ".png"))
        image.file_format = "PNG"
        image.save()
        image.pack()
    return image, origin


def material(image):
    result = bpy.data.materials.new(image.name)
    result.use_nodes = True
    nodes = result.node_tree.nodes
    texture = nodes.new("ShaderNodeTexImage")
    texture.image = image
    texture.extension = "EXTEND"
    shader = nodes.get("Principled BSDF")
    shader.inputs["Roughness"].default_value = 0.82
    result.node_tree.links.new(texture.outputs["Color"], shader.inputs["Base Color"])
    return result


def outline(x0, y0, x1, y1, corner):
    return ((x0 + corner, y0), (x1 - corner, y0), (x1, y0 + corner), (x1, y1 - corner),
            (x1 - corner, y1), (x0 + corner, y1), (x0, y1 - corner), (x0, y0 + corner))


class Fixture:
    def __init__(self, name, front, origin, steel):
        self.name = name
        self.w, self.h = front.size
        self.cx, self.cy = origin
        self.materials = [material(front), steel]
        self.vertices = []
        self.faces = []
        self.surfaces = []

    def ring(self, points, depth):
        start = len(self.vertices)
        self.vertices.extend((x, y, depth) for x, y in points)
        return tuple(range(start, len(self.vertices)))

    def face(self, corners, surface, steel_uv=None, sample=None):
        self.faces.append(corners)
        if surface == FRONT:
            points = [sample if sample is not None else self.vertices[i][:2] for i in corners]
            uv = [((0.5 + x * (self.w - 1) / self.w) / self.w,
                   1 - (0.5 + y * (self.h - 1) / self.h) / self.h) for x, y in points]
        else:
            uv = steel_uv
        self.surfaces.append((surface, uv))

    def join(self, outer, inner, surface, *, reverse=False):
        for i, a in enumerate(outer):
            j = (i + 1) % len(outer)
            corners = (a, outer[j], inner[j], inner[i])
            if reverse:
                corners = corners[::-1]
            x0, y0, _ = self.vertices[a]
            x1, y1, _ = self.vertices[outer[j]]
            horizontal = abs(x1 - x0) >= abs(y1 - y0)
            uv = [((x / self.w, 0.12 + depth * 1.2) if horizontal else
                   (0.12 + depth * 1.2, 1 - y / self.h)) for x, y, depth in
                  (self.vertices[k] for k in corners)]
            self.face(corners, surface, steel_uv=uv)

    def housing(self, bounds, back_depth, face_depth, *, corner=2, bevel=2,
                opening=None, inset=0, dark_sample=None):
        x0, y0, x1, y1 = bounds
        body = outline(*bounds, corner)
        face = outline(x0 + bevel, y0 + bevel, x1 - bevel, y1 - bevel, corner)
        back = self.ring(body, back_depth)
        edge = self.ring(body, face_depth - bevel * PIXEL)
        front = self.ring(face, face_depth)
        self.face(back, STEEL, steel_uv=[(x / self.w, 1 - y / self.h) for x, y in body])
        self.join(back, edge, STEEL, reverse=True)
        self.join(edge, front, FRONT, reverse=True)
        if opening is None:
            self.face(front[::-1], FRONT)
            return

        ox0, oy0, ox1, oy1, radius = opening
        mouth = self.ring(outline(ox0, oy0, ox1, oy1, radius), face_depth)
        recessed = self.ring(outline(ox0 + 2, oy0 + 2, ox1 - 2, oy1 - 2, radius), face_depth - inset)
        self.join(front, mouth, FRONT, reverse=True)
        self.join(mouth, recessed, FRONT, reverse=True)
        self.face(recessed[::-1], FRONT, sample=dark_sample)

    def outward(self, corners, centre):
        """corners, wound so the face looks away from centre (x, y, depth) in the exported mesh."""
        def world(point):
            x, y, depth = point
            return np.array(((x - self.cx) * PIXEL, -depth, (self.cy - y) * PIXEL))
        a, b, c = (world(self.vertices[i]) for i in corners[:3])
        mid = sum(world(self.vertices[i]) for i in corners) / len(corners)
        return corners if np.dot(np.cross(b - a, c - a), mid - world(centre)) >= 0 else corners[::-1]

    def slat(self, x0, x1, top, bottom, back_depth, front_depth, thickness, dark_sample):
        """A tilted louver blade across the opening: its back edge high at back_depth, its front edge
        low at front_depth. The upper face shows the sprite rows top..bottom; the underside is dark."""
        start = len(self.vertices)
        for dy in (0, thickness):
            self.vertices.extend(((x0, top + dy, back_depth), (x1, top + dy, back_depth),
                                  (x1, bottom + dy, front_depth), (x0, bottom + dy, front_depth)))
        a0, a1, a2, a3, b0, b1, b2, b3 = range(start, start + 8)
        centre = ((x0 + x1) / 2, (top + bottom + thickness) / 2, (back_depth + front_depth) / 2)
        self.face(self.outward((a0, a1, a2, a3), centre), FRONT)                       # upper face
        self.face(self.outward((a3, a2, b2, b3), centre), FRONT)                       # front lip
        for quad in ((b0, b1, b2, b3), (a0, a1, b1, b0), (a0, a3, b3, b0), (a1, a2, b2, b1)):
            self.face(self.outward(quad, centre), FRONT, sample=dark_sample)          # underside, back, ends

    def export_mesh(self):
        mesh = bpy.data.meshes.new(self.name)
        mesh.from_pydata([((x - self.cx) * PIXEL, -depth, (self.cy - y) * PIXEL)
                          for x, y, depth in self.vertices], [], self.faces)
        if mesh.validate():
            raise ValueError(f"{self.name}: invalid mesh")
        mesh.update()
        for mat in self.materials:
            mesh.materials.append(mat)
        uv_layer = mesh.uv_layers.new(name="UVMap")
        for polygon, (surface, uv) in zip(mesh.polygons, self.surfaces):
            polygon.material_index = surface
            for loop, point in zip(polygon.loop_indices, uv):
                uv_layer.data[loop].uv = point
        obj = bpy.data.objects.new(self.name, mesh)
        bpy.context.collection.objects.link(obj)
        obj.select_set(True)


def vending(fixture):
    # The inset product window uses the stock glass and merchandise artwork.
    fixture.housing((3, 16, 235, 370), 0.006, 0.55, corner=3,
                    opening=(18, 33, 184, 354, 9), inset=0.032)
    fixture.housing((0, 2, 238, 23), 0, 0.566, corner=2, bevel=1)
    fixture.housing((191, 105, 220, 134), 0.545, 0.564, corner=2, bevel=1)
    fixture.housing((0, 356, 238, 395), 0, 0.565, corner=2, bevel=1)
    for top in (365, 375, 385):
        fixture.housing((12, top, 226, top + 6), 0.563, 0.577, corner=1, bevel=1)


def trash_can(fixture):
    fixture.housing((4, 104, 119, 205), 0.008, 0.291, corner=4, bevel=3)
    # Form the rounded rectangular hood and a dark, recessed slot in the front face.
    fixture.housing((0, 0, 125, 118), 0, 0.353, corner=4, bevel=3,
                    opening=(17, 18, 104, 39, 4), inset=0.09, dark_sample=(60, 29))


def intake_vent(fixture):
    # A shallow louvered wall grille (1.15 intakevent): a square frame around a dark recess
    # holding six slats that tilt down towards the room, matching the six bars on the sprite.
    dark = (71, 33)
    fixture.housing((18, 18, 125, 127), 0, 0.05, corner=2, bevel=2,
                    opening=(33, 32, 110, 110, 1), inset=0.042, dark_sample=dark)
    for i in range(6):
        top = 33.5 + i * 12.5
        fixture.slat(35, 108, top, top + 10.5, 0.014, 0.04, 1.5, dark)


def main():
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete()
    definitions = ET.parse(GAME / "Content/Map/Outposts/OutpostItems.xml")
    items = {item.get("identifier"): item for item in definitions.iter("Item") if sprite_of(item) is not None}
    oxygen_folder = "Content/Items/OxygenGenerator"
    oxygen = ET.parse(GAME / oxygen_folder / "oxygengenerator.xml")
    oxygen_items = {item.get("identifier"): item for item in oxygen.iter("Item") if sprite_of(item) is not None}
    steel = material(bpy.data.images.load(str(HERE / "Refs/outpost-fixtures/worn_steel.png")))
    for name, item_id, dimensions, geometry, source, folder in (
        ("VendingMachineDrinks", "op_vendingmachine1", (238, 396), vending, items, "Content/Map/Outposts"),
        ("VendingMachineSnacks", "op_vendingmachine2", (238, 396), vending, items, "Content/Map/Outposts"),
        ("OutpostTrashCan", "opdeco_trashcan", (125, 205), trash_can, items, "Content/Map/Outposts"),
        ("IntakeVent", "intakevent", (143, 143), intake_vent, oxygen_items, oxygen_folder),
    ):
        front, origin = stock_front(source[item_id], source, dimensions, folder)
        fixture = Fixture(name, front, origin, steel)
        geometry(fixture)
        fixture.export_mesh()
    generator = run_path(str(HERE / "build_prop_outpost_oxygen_generator.py"))
    generator["build"](steel)
    bpy.ops.export_scene.gltf(filepath=str(HERE / "OutpostFixtures.glb"), use_selection=True,
                              export_extras=True, export_yup=True)
    # One GLB per item in OutpostFixtures/ (what the game loads); the combined file is removed.
    sys.path.insert(0, str(HERE.parents[2] / "Tools"))
    from split_model_batches import split_prop_glb
    split_prop_glb(HERE / "OutpostFixtures.glb")


if __name__ == "__main__":
    main()
