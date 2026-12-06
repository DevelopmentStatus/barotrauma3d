"""Export the planters (pots, trough and large planter) to Garden.glb with Blender 4.5.

Run from the workspace root:
    blender --background --factory-startup --python-exit-code 1 --python ModFiles/Models/Props/build_prop_garden.py

Pass -- <Barotrauma directory> to select a different stock sprite source.

Each planter is turned from its stock sprite: every sprite row gives the outline's half width, the
outline is simplified (Douglas-Peucker), and each kept row becomes a ring. Round pots use a 16-sided
circle; the trough uses a rounded rectangle whose depth shrinks with its width, so its rim and ridges
are the same on all four sides. The sprite is projected straight onto the front (its painted shading
already reads as a cylinder from the front). The trough's ends sample a band just inside the sprite's
edge. A rim, a short inner wall and a soil disk close the top.

Extras on each piece:
* plant_plane_m: depth (from the wall) of the pot's centre, where the stock plant layers are laid.
* soil_y_m: height of the soil surface above the item's origin.
* source_px: the stock sprite's size.
"""

from math import cos, pi, sin
from pathlib import Path
import sys
import tempfile
import xml.etree.ElementTree as ET

import bmesh
import bpy
import numpy as np

HERE = Path(__file__).resolve().parent
GAME = Path(sys.argv[sys.argv.index("--") + 1]) if "--" in sys.argv else HERE.parents[2] / "build/test-game"
PIXEL = 0.005           # metres per sprite pixel at the reference item scale of 0.5
WALL_GAP = 2            # px between the wall and the pot's back
SEGMENTS = 16
GARDENING = "Content/Items/Gardening/gardeningtools.xml"
OUTPOST = "Content/Map/Outposts/OutpostItems.xml"

# name, definitions, identifier, shape, rim width px, soil depth below the rim px
PIECES = (
    ("Planter", GARDENING, "smallplanter", "circle", 5, 9),
    ("GardenPlanterRound", OUTPOST, "op_gardenplanter", "circle", 5, 9),
    ("GardenPlanterTrough", OUTPOST, "op_gardenplanter2", ("trough", 64), 5, 8),
    ("GardenPlanterHanging", OUTPOST, "op_gardenplanter3", "circle", 4, 7),
    # Barotrauma 1.15: the large planter box, a rounded metal tub.
    ("LargePlanter", GARDENING, "largeplanter", ("trough", 80), 6, 8),
)


def base_sprite(item):
    """The item's own sprite (a direct child; component sprites such as the grow light are nested)."""
    for child in item:
        if child.tag.lower() == "sprite":
            return child
    raise ValueError(f"{item.get('identifier')}: no sprite")


def load_crop(sprite):
    x, y, w, h = map(int, sprite.get("sourcerect").split(","))
    atlas = bpy.data.images.load(str(GAME / sprite.get("texture")), check_existing=True)
    aw, ah = atlas.size
    pixels = np.empty(aw * ah * 4, dtype=np.float32)
    atlas.pixels.foreach_get(pixels)
    # Blender rows run bottom-up; flip so row 0 is the sprite's top like the game's sourcerect.
    crop = pixels.reshape(ah, aw, 4)[ah - y - h:ah - y, x:x + w][::-1].copy()
    origin = tuple(float(v) * s for v, s in zip((sprite.get("origin") or "0.5,0.5").split(","), (w, h)))
    return crop, origin


def bleed(crop):
    """Opaque copy: transparent pixels take the nearest solid pixel in their row (or the nearest solid row)."""
    out = crop.copy()
    solid = crop[:, :, 3] >= 0.5
    rows = np.flatnonzero(solid.any(axis=1))
    columns = np.arange(crop.shape[1])
    for r in range(crop.shape[0]):
        src = rows[np.abs(rows - r).argmin()]
        xs = columns[solid[src]]
        nearest = xs[np.abs(xs[:, None] - columns).argmin(axis=0)]
        clear = ~solid[r] if r == src else np.ones_like(columns, dtype=bool)
        out[r, clear, :3] = crop[src, nearest[clear], :3]
    out[:, :, 3] = 1.0
    return out


def packed_image(name, rgba):
    h, w, _ = rgba.shape
    image = bpy.data.images.new(name, width=w, height=h, alpha=False)
    image.pixels.foreach_set(rgba[::-1].ravel())
    with tempfile.TemporaryDirectory() as temp:
        image.filepath_raw = str(Path(temp) / (name + ".png"))
        image.file_format = "PNG"
        image.save()
        image.pack()
    return image


def material(name, image, roughness):
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    tex = nodes.new("ShaderNodeTexImage")
    tex.image = image
    tex.extension = "REPEAT" if name == "GardenSoil" else "EXTEND"
    bsdf = nodes.get("Principled BSDF")
    bsdf.inputs["Roughness"].default_value = roughness
    bsdf.inputs["Metallic"].default_value = 0.0
    mat.node_tree.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    return mat


def soil_image():
    """A 64 px tileable potting soil: dark brown value noise with lighter grains and a few pale flecks."""
    rng = np.random.default_rng(7)
    size = 64
    value = np.zeros((size, size))
    for cells, weight in ((4, 0.5), (8, 0.3), (16, 0.2)):
        grid = rng.random((cells, cells))
        idx = np.arange(size) * cells / size
        i0 = idx.astype(int)
        t = idx - i0
        t = t * t * (3 - 2 * t)
        i1 = (i0 + 1) % cells
        a = grid[i0][:, i0] * (1 - t)[None, :] + grid[i0][:, i1] * t[None, :]
        b = grid[i1][:, i0] * (1 - t)[None, :] + grid[i1][:, i1] * t[None, :]
        value += weight * (a * (1 - t)[:, None] + b * t[:, None])
    value += 0.25 * (rng.random((size, size)) - 0.5)
    base = np.array([0.150, 0.098, 0.060])
    light = np.array([0.300, 0.210, 0.135])
    rgb = base + (light - base) * np.clip(value, 0, 1)[:, :, None]
    flecks = rng.random((size, size)) > 0.985
    rgb[flecks] = [0.34, 0.30, 0.24]
    rgba = np.concatenate([rgb, np.ones((size, size, 1))], axis=2).astype(np.float32)
    return packed_image("garden_soil", rgba)


def simplify(points, tolerance):
    """Douglas-Peucker on (y, half width) points."""
    if len(points) < 3:
        return points
    (y0, r0), (y1, r1) = points[0], points[-1]
    worst, index = 0.0, 0
    for i, (y, r) in enumerate(points[1:-1], 1):
        t = (y - y0) / (y1 - y0) if y1 != y0 else 0.0
        d = abs(r - (r0 + (r1 - r0) * t))
        if d > worst:
            worst, index = d, i
    if worst <= tolerance:
        return [points[0], points[-1]]
    return simplify(points[:index + 1], tolerance)[:-1] + simplify(points[index:], tolerance)


def outline_profile(crop):
    """Rows (top to bottom) as (y, half width) and the turning axis column."""
    solid = crop[:, :, 3] >= 0.5
    rows = np.flatnonzero(solid.any(axis=1))
    widths = solid.sum(axis=1)
    # Skip thin highlight rows above the rim (the trough's top edge), so the rim starts at full width.
    while widths[rows[0]] < 0.6 * widths.max():
        rows = rows[1:]
    left = np.array([np.flatnonzero(solid[r]).min() for r in rows])
    right = np.array([np.flatnonzero(solid[r]).max() + 1 for r in rows])
    axis = float(np.median((left + right) / 2))
    half = (right - left) / 2
    top, bottom = int(rows[0]), int(rows[-1]) + 1
    # A ring at each row's top and bottom edge keeps steps (rims, ridges) square.
    points = []
    for r, hw in zip(rows, half):
        points += [(float(r), float(hw)), (float(r) + 1, float(hw))]
    return simplify(points, 0.9), axis, top, bottom


def ring_offsets(shape, hw, max_hw):
    """Cross-section points (dx, dz) around the pot, counter-clockwise from +x seen from above."""
    if shape == "circle":
        return [(hw * cos(2 * pi * k / SEGMENTS), hw * sin(2 * pi * k / SEGMENTS)) for k in range(SEGMENTS)]
    _, depth = shape
    hz = max(hw - (max_hw - depth / 2), 2.0)
    corner = min(4.0, hz, hw)
    points = []
    for cx, cz, start in ((hw - corner, hz - corner, 0), (-(hw - corner), hz - corner, 90),
                          (-(hw - corner), -(hz - corner), 180), (hw - corner, -(hz - corner), 270)):
        for step in range(4):
            a = (start + 30 * step) * pi / 180
            points.append((cx + corner * cos(a), cz + corner * sin(a)))
    return points


class Pot:
    def __init__(self, name, item, shape, rim, soil, soil_mat):
        sprite = base_sprite(item)
        crop, (self.ox, self.oy) = load_crop(sprite)
        self.h, self.w, _ = crop.shape
        self.name, self.shape = name, shape
        self.profile, self.axis, self.top, self.bottom = outline_profile(crop)
        self.max_hw = max(r for _, r in self.profile)
        self.half_depth = self.max_hw if shape == "circle" else shape[1] / 2
        self.zc = WALL_GAP + self.half_depth
        image = packed_image(item.get("identifier") + "_garden", bleed(crop))
        self.materials = [material(name, image, 0.78), soil_mat]
        lum = crop[:, int(self.axis), :3].mean(axis=1)
        # The rim's lit top and the dark shadow band under it colour the rim and inner wall.
        self.rim_row = self.top + 1.5
        window = lum[self.top + 2:self.top + 22]
        self.inner_row = self.top + 2 + int(window.argmin()) + 0.5
        self.rim, self.soil_depth = rim, soil
        self.bm = bmesh.new()
        self.uv = self.bm.loops.layers.uv.new("UVMap")

    # sprite px -> Blender metres: x right, -y into the room, z up
    def co(self, dx, y, dz):
        return ((self.axis + dx - self.ox) * PIXEL, -(self.zc + dz) * PIXEL, (self.oy - y) * PIXEL)

    def uv_front(self, dx, y, dz, side):
        if side and self.shape != "circle":
            # Trough ends: a 16 px band just inside the sprite's edge, front to back.
            t = (dz + self.half_depth) / (2 * self.half_depth)
            hw = abs(dx)
            u = self.axis + (1 if dx > 0 else -1) * (hw - 2 - 16 * (1 - t))
        else:
            u = self.axis + dx
        u = min(max(u, 0.5), self.w - 0.5)
        y = min(max(y, 0.5), self.h - 0.5)
        return (u / self.w, 1 - y / self.h)

    def ring(self, y, hw):
        return [(dx, y, dz) for dx, dz in ring_offsets(self.shape, hw, self.max_hw)]

    def strip(self, a, b, mat, uv=None):
        bm = self.bm
        va = [bm.verts.new(self.co(*p)) for p in a]
        vb = [bm.verts.new(self.co(*p)) for p in b]
        n = len(a)
        for k in range(n):
            k2 = (k + 1) % n
            corners = (va[k], va[k2], vb[k2], vb[k])
            pts = (a[k], a[k2], b[k2], b[k])
            try:
                face = bm.faces.new(corners)
            except ValueError:
                continue
            face.material_index = mat
            mid_dx = sum(p[0] for p in pts) / 4
            mid_dz = sum(p[2] for p in pts) / 4
            hw = max(abs(p[0]) for p in pts)
            side = abs(mid_dx) > hw - 1.0 and abs(mid_dz) < self.half_depth - 3
            for loop, p in zip(face.loops, pts):
                loop[self.uv].uv = uv(p) if uv else self.uv_front(*p, side)

    def fan(self, rim, mat, uv):
        bm = self.bm
        y = rim[0][1]
        centre = bm.verts.new(self.co(0, y, 0))
        verts = [bm.verts.new(self.co(*p)) for p in rim]
        for k in range(len(rim)):
            k2 = (k + 1) % len(rim)
            face = bm.faces.new((centre, verts[k], verts[k2]))
            face.material_index = mat
            for loop, p in zip(face.loops, ((0, y, 0), rim[k], rim[k2])):
                loop[self.uv].uv = uv(p)

    def build(self):
        rings = [self.ring(y, hw) for y, hw in self.profile]
        for a, b in zip(rings, rings[1:]):
            self.strip(a, b, 0)
        top_hw = self.profile[0][1]
        inner_hw = top_hw - self.rim
        soil_y = self.top + self.soil_depth
        inner_top = self.ring(self.top, inner_hw)
        inner_soil = self.ring(soil_y, inner_hw)
        rim_uv = lambda p: self.uv_front(p[0], self.rim_row, p[2], False)
        wall_uv = lambda p: self.uv_front(p[0] * 0.8, self.inner_row, p[2], False)
        soil_uv = lambda p: (p[0] / 64, p[2] / 64)
        self.strip(rings[0], inner_top, 0, rim_uv)
        self.strip(inner_top, inner_soil, 0, wall_uv)
        self.fan(inner_soil[::-1], 1, soil_uv)
        bottom_uv = lambda p: self.uv_front(p[0], self.bottom - 1.5, p[2], False)
        self.fan(rings[-1], 0, bottom_uv)

        bmesh.ops.remove_doubles(self.bm, verts=self.bm.verts, dist=1e-5)
        bmesh.ops.recalc_face_normals(self.bm, faces=list(self.bm.faces))
        mesh = bpy.data.meshes.new(self.name)
        self.bm.to_mesh(mesh)
        self.bm.free()
        for mat in self.materials:
            mesh.materials.append(mat)
        for poly in mesh.polygons:
            poly.use_smooth = True
        mesh.set_sharp_from_angle(angle=0.70)
        obj = bpy.data.objects.new(self.name, mesh)
        bpy.context.collection.objects.link(obj)
        obj["plant_plane_m"] = round(self.zc * PIXEL, 4)
        obj["soil_y_m"] = round((self.oy - soil_y) * PIXEL, 4)
        obj["source_px"] = [self.w, self.h]
        obj.select_set(True)
        return obj


def main():
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete()
    soil = material("GardenSoil", soil_image(), 0.95)
    defs = {}
    report = {}
    for name, xml, identifier, shape, rim, soil_depth in PIECES:
        if xml not in defs:
            defs[xml] = {i.get("identifier"): i for i in ET.parse(GAME / xml).getroot().iter("Item")}
        obj = Pot(name, defs[xml][identifier], shape, rim, soil_depth, soil).build()
        report[name] = (len(obj.data.polygons), sum(len(p.vertices) - 2 for p in obj.data.polygons),
                        [round(v, 3) for v in obj.dimensions])
    bpy.ops.export_scene.gltf(filepath=str(HERE / "Garden.glb"), use_selection=True,
                              export_extras=True, export_yup=True)
    # One GLB per item in Garden/ (what the game loads); the combined file is removed.
    sys.path.insert(0, str(HERE.parents[2] / "Tools"))
    from split_model_batches import split_prop_glb
    split_prop_glb(HERE / "Garden.glb")
    for name, (faces, tris, dims) in report.items():
        print(f"GARDEN {name}: {tris} tris, {dims} m")


if __name__ == "__main__":
    main()
