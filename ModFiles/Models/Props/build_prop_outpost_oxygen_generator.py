"""Build the full-size wall-mounted outpost oxygen generator for OutpostFixtures.glb.

The 360 x 410 prefab has a centered origin. At reference scale 0.5 it occupies
1.80 x 2.05 m. Blender uses Z up and the machine projects forward along -Y.
"""

from math import cos, pi, sin
from pathlib import Path
from tempfile import TemporaryDirectory

import bpy
import numpy as np
from mathutils import Vector


def finish(obj, name, material):
    obj.name = name
    obj.data.materials.append(material)
    return obj


def box(name, center, dimensions, material, bevel=0.01, angle=0):
    bpy.ops.mesh.primitive_cube_add(size=1, location=center, rotation=(0, angle, 0))
    obj = bpy.context.object
    obj.scale = dimensions
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    modifier = obj.modifiers.new("Rounded edges", "BEVEL")
    modifier.width = bevel
    modifier.segments = 2
    bpy.ops.object.modifier_apply(modifier=modifier.name)
    return finish(obj, name, material)


def sweep(name, points, radii, material, sides=16):
    """Round profile in the X/Z plane, with room for bends in depth."""
    points = [Vector(point) for point in points]
    vertices, faces = [], []
    for i, (point, radius) in enumerate(zip(points, radii)):
        tangent = (points[min(i + 1, len(points) - 1)] - points[max(i - 1, 0)]).normalized()
        across = tangent.cross(Vector((0, 1, 0))).normalized()
        depth = tangent.cross(across)
        for side in range(sides):
            angle = 2 * pi * side / sides
            vertices.append(point + radius * (cos(angle) * across + sin(angle) * depth))
    for row in range(len(points) - 1):
        a = row * sides
        for side in range(sides):
            first, second = a + side, a + (side + 1) % sides
            faces.append((first, second, second + sides, first + sides))
    faces.extend((tuple(reversed(range(sides))), tuple(range(len(vertices) - sides, len(vertices)))))
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata(vertices, [], faces)
    mesh.update()
    uv = mesh.uv_layers.new(name="UVMap")
    for face in mesh.polygons:
        row, side = divmod(face.index, sides)
        face.use_smooth = row < len(points) - 1
        if face.use_smooth:
            corners = ((side, row), (side + 1, row), (side + 1, row + 1), (side, row + 1))
            for loop, (u, v) in zip(face.loop_indices, corners):
                uv.data[loop].uv = (u / sides, v / (len(points) - 1))
        else:
            for side, loop in enumerate(face.loop_indices):
                angle = 2 * pi * side / sides
                uv.data[loop].uv = (0.5 + 0.4 * cos(angle), 0.5 + 0.4 * sin(angle))
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    return finish(obj, name, material)


def tube(name, points, radius, material):
    return sweep(name, points, [radius] * len(points), material)


def disc(name, center, radius, thickness, material, sides=24):
    bpy.ops.mesh.primitive_cylinder_add(vertices=sides, radius=radius, depth=thickness,
                                       location=center, rotation=(pi / 2, 0, 0))
    obj = bpy.context.object
    for face in obj.data.polygons:
        face.use_smooth = len(face.vertices) == 4
    return finish(obj, name, material)


def label(text, x, y, z, size, material):
    bpy.ops.object.text_add(location=(x, y, z), rotation=(pi / 2, 0, 0))
    obj = bpy.context.object
    obj.data.body = text
    obj.data.size = size
    bpy.ops.object.convert(target="MESH")
    return finish(bpy.context.object, text, material)


def material(name, color, wear=None):
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    shader = nodes.get("Principled BSDF")
    shader.inputs["Base Color"].default_value = (*color, 1)
    shader.inputs["Roughness"].default_value = 0.72
    if wear is not None:
        height, width = wear.shape
        pixels = np.ones((height, width, 4), dtype=np.float32)
        pixels[..., :3] = np.clip(np.array(color) * wear[..., None], 0, 1)
        image = bpy.data.images.new(name, width, height, alpha=False)
        image.pixels.foreach_set(pixels.ravel())
        with TemporaryDirectory() as temp:
            image.filepath_raw = str(Path(temp) / (name + ".png"))
            image.file_format = "PNG"
            image.save()
            image.pack()
        texture = nodes.new("ShaderNodeTexImage")
        texture.image = image
        mat.node_tree.links.new(texture.outputs["Color"], shader.inputs["Base Color"])
    return mat


def build(worn_steel):
    existing = set(bpy.context.collection.objects)
    texture = next(node.image for node in worn_steel.node_tree.nodes if node.type == "TEX_IMAGE")
    width, height = texture.size
    pixels = np.empty(width * height * 4, dtype=np.float32)
    texture.pixels.foreach_get(pixels)
    grain = pixels.reshape(height, width, 4)[::2, ::2, :3].mean(axis=2)
    wear = (grain - grain.mean()) * (0.24 / max(grain.std(), 0.001)) + 1.0
    steel = material("Generator brushed steel", (0.36, 0.34, 0.28), wear)
    gray = material("Generator oxidized steel", (0.23, 0.26, 0.23), wear)
    cream = material("Generator enamel", (0.55, 0.52, 0.42), wear)
    rubber = material("Generator rubber", (0.053, 0.052, 0.046))
    brass = material("Generator brass", (0.37, 0.23, 0.12), wear)
    teal = material("Generator gauge and lettering", (0.07, 0.25, 0.22))
    amber = material("Generator ochre", (0.59, 0.34, 0.079))

    # Pressure vessels with formed shoulders, connected by the high-pressure manifold.
    for x in (0.065, 0.638):
        z = (-0.17, -0.137, -0.085, 0.56, 0.64, 0.692, 0.728)
        r = (0.17, 0.221, 0.242, 0.242, 0.224, 0.157, 0.065)
        sweep("Pressure vessel", [(x, -0.262, h) for h in z], r, steel, sides=32)
        tube("Tank union", [(x, -0.262, 0.716), (x, -0.262, 0.791)], 0.038, brass)
        tube("Tank seam", [(x, -0.262, 0.528), (x, -0.262, 0.542)], 0.245, gray)
    tube("Pressure manifold", [(0.065, -0.262, 0.783), (0.065, -0.262, 0.892),
         (0.091, -0.262, 0.943), (0.14, -0.262, 0.96), (0.559, -0.262, 0.96),
         (0.61, -0.262, 0.939), (0.638, -0.262, 0.891), (0.638, -0.262, 0.783)], 0.014, brass)
    for x in (0.29, 0.42):
        disc("Manifold valve", (x, -0.282, 0.96), 0.035, 0.056, gray, sides=12)
    tube("Panel feed", [(0.35, -0.262, 0.96), (0.35, -0.262, 0.813),
         (0.35, -0.403, 0.751), (0.35, -0.403, 0.726)], 0.014, brass)

    box("Electrical enclosure", (0.351, -0.375, 0.513), (0.422, 0.235, 0.469), gray, 0.021)
    box("Door seal", (0.351, -0.498, 0.513), (0.385, 0.022, 0.431), rubber)
    box("Access door", (0.351, -0.526, 0.513), (0.367, 0.043, 0.408), cream, 0.016)
    box("Latch", (0.189, -0.555, 0.51), (0.022, 0.025, 0.083), brass, 0.005)
    for z in (0.38, 0.657):
        box("Hinge", (0.53, -0.515, z), (0.038, 0.058, 0.06), steel, 0.006)
    label("O", 0.268, -0.548, 0.507, 0.161, teal)
    label("2", 0.399, -0.548, 0.494, 0.073, teal)
    label("REFILL", 0.282, -0.548, 0.424, 0.035, teal)

    # Deep intake housing and a ribbed return hose on the side opposite the tank bank.
    box("Intake support", (-0.589, -0.132, -0.111), (0.54, 0.264, 0.739), gray, 0.034)
    box("Intake cover", (-0.583, -0.282, -0.104), (0.463, 0.088, 0.636), steel, 0.024)
    box("Grille recess", (-0.645, -0.333, -0.073), (0.274, 0.025, 0.397), rubber)
    for i in range(8):
        box("Intake louver", (-0.645, -0.348, -0.241 + 0.046 * i),
            (0.25, 0.037, 0.019), gray, 0.004)
    box("Intake caution plate", (-0.69, -0.33, -0.37), (0.112, 0.009, 0.036), amber, 0.003)
    duct = [(-0.62, -0.157, -0.44), (-0.613, -0.162, -0.54),
            (-0.548, -0.16, -0.658), (-0.455, -0.153, -0.703),
            (-0.36, -0.137, -0.727), (-0.326, -0.121, -0.799),
            (-0.325, -0.114, -0.977)]
    tube("Lower return duct", duct, 0.102, gray)
    tube("Return flange", [duct[-1], (-0.325, -0.114, -1.017)], 0.113, steel)
    hose = [(-0.521, -0.385, -0.335 + i * 0.024) for i in range(39)]
    hose.extend([(-0.322 - 0.199 * cos(i * pi / 30), -0.385, 0.577 + 0.193 * sin(i * pi / 30))
                 for i in range(1, 29)])
    sweep("Ribbed bypass hose", hose, [0.052 if i % 2 == 0 else 0.043 for i in range(len(hose))], steel)
    for z in (-0.202, 0.439):
        box("Hose clamp", (-0.521, -0.386, z), (0.133, 0.112, 0.045), gray, 0.008)

    # The bay centers and height follow the prefab's contained-item draw offsets.
    for z, height in ((-0.192, 0.096), (-0.636, 0.061)):
        box("Refill rack crossmember", (0.345, -0.431, z), (1.113, 0.26, height), steel)
    for column in range(6):
        x = -0.19 + column * 0.214
        box("Bay divider", (x, -0.431, -0.411), (0.035, 0.26, 0.41), steel, 0.006)
    box("Bay backplate", (0.345, -0.307, -0.41), (1.073, 0.026, 0.421), rubber)
    for column in range(5):
        x = -0.083 + column * 0.214
        box("Refill nozzle", (x, -0.467, -0.266), (0.092, 0.112, 0.064), gray, 0.008)
        disc("Gauge bezel", (x, -0.568, -0.194), 0.041, 0.024, rubber)
        disc("Gauge face", (x, -0.583, -0.194), 0.032, 0.006, teal)
        box("Gauge needle", (x, -0.588, -0.194), (0.004, 0.004, 0.045), cream, 0.001, 0.52)
    for x in (-0.095, 0.779):
        box("Mounting leg", (x, -0.166, -0.808), (0.115, 0.332, 0.345), gray, 0.015)
        box("Mounting foot", (x, -0.202, -0.988), (0.147, 0.373, 0.056), steel, 0.009)
    box("Lower pump block", (0.342, -0.223, -0.744), (0.52, 0.291, 0.157), gray, 0.018)
    tube("Pump feed", [(0.12, -0.345, -0.772), (0.12, -0.345, -0.873),
         (0.161, -0.345, -0.9), (0.537, -0.345, -0.9), (0.573, -0.345, -0.855),
         (0.573, -0.345, -0.769)], 0.022, brass)

    bpy.ops.object.select_all(action="DESELECT")
    for obj in bpy.context.collection.objects:
        if obj not in existing:
            obj.select_set(True)
    bpy.context.view_layer.objects.active = next(iter(bpy.context.selected_objects))
    bpy.ops.object.join()
    generator = bpy.context.object
    generator.name = "OutpostOxygenGenerator"
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    generator["contents_depth_m"] = 0.46
    for obj in existing:
        obj.select_set(True)
