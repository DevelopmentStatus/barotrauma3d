"""Turns a downloaded burger GLB into a Barotrauma 3D item model for the pet food item ("food").

Run by Build-Example.ps1:
    blender --background --factory-startup --python fit_burger.py -- <input.glb> <output.glb> <sprite_w> <sprite_h>

Barotrauma 3D stretches an item model's bounds to the item sprite's opaque area, separately in width and height.
The pet food sprite is a tall can (32 x 51 px), so a burger exported as it is would come out stretched tall.
This script keeps the burger's real proportions instead:
  - stands it upright (its thinnest axis becomes Blender Z, the sprite's height),
  - makes its diameter the sprite's width and sits it on the bottom edge, so it rests on the floor when dropped,
  - adds one tiny triangle at the top centre, which pads the bounds to the sprite's aspect without showing.
"""
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector

args = sys.argv[sys.argv.index("--") + 1:]
source, output = args[0], args[1]
sprite_w, sprite_h = float(args[2]), float(args[3])
TEXTURE_SIZE = 1024  # The download's textures are larger than an item this small needs.

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=source)
meshes = [ob for ob in bpy.context.scene.objects if ob.type == "MESH"]
if len(meshes) != 1:
    raise SystemExit(f"fit_burger: expected one mesh in {source}, found {len(meshes)}.")
burger = meshes[0]
if len(burger.data.materials) != 1:
    raise SystemExit(f"fit_burger: expected one material, found {len(burger.data.materials)}.")

# Bake the import's node transforms into the vertices and drop the empties above the mesh.
world = burger.matrix_world.copy()
burger.parent = None
burger.data.transform(world)
burger.matrix_world = Matrix.Identity(4)
for ob in list(bpy.context.scene.objects):
    if ob is not burger:
        bpy.data.objects.remove(ob)


def bounds():
    xs, ys, zs = zip(*(v.co[:] for v in burger.data.vertices))
    return Vector((min(xs), min(ys), min(zs))), Vector((max(xs), max(ys), max(zs)))


low, high = bounds()
size = high - low
# The thinnest axis is the burger's height: turn it to Z.
up = min(range(3), key=lambda i: size[i])
if up == 0:
    burger.data.transform(Matrix.Rotation(-1.5708, 4, "Y"))
elif up == 1:
    burger.data.transform(Matrix.Rotation(1.5708, 4, "X"))

low, high = bounds()
size = high - low
diameter = max(size.x, size.y)
# Centre in X and Y, bottom on Z = 0, diameter = 1. Only proportions matter: the renderer scales to the sprite.
burger.data.transform(Matrix.Scale(1 / diameter, 4) @ Matrix.Translation(-Vector(((low.x + high.x) / 2, (low.y + high.y) / 2, low.z))))
low, high = bounds()
burger_h = high.z

# Pad the top so the bounds have the sprite's aspect. Width stays the burger's diameter (1).
top = sprite_h / sprite_w
if top < high.z:
    raise SystemExit(f"fit_burger: the burger is taller than the sprite allows ({high.z:.2f} > {top:.2f}).")
bm = bmesh.new()
bm.from_mesh(burger.data)
uv = bm.loops.layers.uv.active
# Borrow the UV of a vertex on the burger's top so the speck, if ever seen, is bun-coloured.
crown = max(bm.verts, key=lambda v: v.co.z)
crown_uv = crown.link_loops[0][uv].uv.copy() if crown.link_loops else Vector((0.5, 0.5))
speck = 0.0005
corners = [bm.verts.new((x, 0, top - z)) for x, z in ((-speck, 0), (speck, 0), (0, speck))]
face = bm.faces.new(corners)
for loop in face.loops:
    loop[uv].uv = crown_uv
bm.to_mesh(burger.data)
bm.free()

for image in bpy.data.images:
    if max(image.size) > TEXTURE_SIZE:
        factor = TEXTURE_SIZE / max(image.size)
        image.scale(max(1, round(image.size[0] * factor)), max(1, round(image.size[1] * factor)))
        image.pack()

bpy.ops.object.select_all(action="DESELECT")
burger.select_set(True)
bpy.context.view_layer.objects.active = burger
# Same export settings as the template's b3d_export.py item mode.
bpy.ops.export_scene.gltf(filepath=output, export_format="GLB", use_selection=True, export_extras=True,
                          export_apply=True, export_yup=True, export_image_format="AUTO",
                          export_animations=False, export_skins=False)
print(f"fit_burger: burger {1:.3f} wide x {burger_h:.3f} tall inside bounds 1 x {top:.3f}; wrote {output}")
