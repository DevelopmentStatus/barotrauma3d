"""Blender preview of the in-game ore rocks: a Python port of ModFiles/TestLauncher/Rendering/OreMesh.cs.

Builds the same inflated, lumpy rock from each ore's stock sprite (loose ore from Minerals.png, wall deposits from
MineralEnvironment.png), textured with that sprite's own pixels, then lays them out in a grid and renders a preview.
Run in Blender:  blender --background --python build_ore_preview.py -- <BarotraumaDirectory> <output folder>
"""
import math
import os
import sys

import bpy
import numpy as np

SOLID_ALPHA = 96 / 255
MAX_CELLS = 30
ROUNDNESS = 0.8
METRES_PER_PIXEL = 0.5 / 100  # item scale 0.5, 100 display units per metre

# identifier, loose sprite rect (Minerals.png), attached deposit rect (MineralEnvironment.png)
ORES = [
    ("titanite", (396, 635, 118, 123), (512, 730, 86, 147)),
    ("ironore", (520, 637, 128, 120), (0, 438, 86, 148)),
    ("diamond", (389, 510, 123, 122), (938, 0, 86, 147)),
    ("uraniumore", (911, 773, 107, 116), (768, 731, 86, 147)),
    ("quartz", (255, 760, 128, 128), (512, 585, 86, 147)),
    ("chalcopyrite", (785, 639, 101, 113), (512, 438, 86, 148)),
    ("galena", (135, 889, 114, 123), (341, 877, 86, 147)),
    ("lazulite", (647, 769, 119, 123), (341, 731, 86, 147)),
]


def hash01(i, j):
    x = ((i * 73856093) & 0xFFFFFFFF) ^ ((j * 19349663) & 0xFFFFFFFF)
    x ^= x >> 13
    x = (x * 0x5BD1E995) & 0xFFFFFFFF
    x ^= x >> 15
    return (x & 0xFFFF) / 65535


def sheet_pixels(path):
    image = bpy.data.images.load(path, check_existing=True)
    w, h = image.size
    pixels = np.array(image.pixels[:], dtype=np.float32).reshape(h, w, 4)[::-1]  # top row first, like the game
    return pixels


def opaque_skin(name, rgba):
    h, w, _ = rgba.shape
    colours = rgba.copy()
    known = colours[:, :, 3] > SOLID_ALPHA
    for _ in range(max(w, h)):
        if known.all():
            break
        total = np.zeros((h, w, 3), np.float32)
        count = np.zeros((h, w), np.float32)
        padded_c = np.pad(colours[:, :, :3] * known[:, :, None], ((1, 1), (1, 1), (0, 0)))
        padded_k = np.pad(known.astype(np.float32), 1)
        for dy in (-1, 0, 1):
            for dx in (-1, 0, 1):
                total += padded_c[1 + dy:1 + dy + h, 1 + dx:1 + dx + w]
                count += padded_k[1 + dy:1 + dy + h, 1 + dx:1 + dx + w]
        grow = (~known) & (count > 0)
        if not grow.any():
            break
        colours[grow, :3] = total[grow] / count[grow][:, None]
        known |= grow
    colours[:, :, 3] = 1.0
    image = bpy.data.images.new(name, w, h, alpha=False)
    image.pixels[:] = colours[::-1].ravel()
    image.pack()
    return image


def build_rock(name, rgba, origin, s):
    h, w, _ = rgba.shape
    alpha = rgba[:, :, 3]
    step = max(1, math.ceil(max(w, h) / MAX_CELLS))
    gw, gh = (w + step - 1) // step + 1, (h + step - 1) // step + 1
    px = lambda i: min(i * step, w)
    py = lambda j: min(j * step, h)
    inside = np.zeros((gh, gw), bool)
    half = max(1, step // 2)
    for j in range(gh):
        for i in range(gw):
            cx, cy = px(i), py(j)
            solid = total = 0
            for y in range(cy - half, cy + half):
                for x in range(cx - half, cx + half):
                    total += 1
                    if 0 <= x < w and 0 <= y < h and alpha[y, x] > SOLID_ALPHA:
                        solid += 1
            inside[j, i] = solid * 2 >= total

    far, diag = 1e6, math.sqrt(2)
    dist = np.where(inside, far, 0.0)
    at = lambda i, j: 0.0 if i < 0 or j < 0 or i >= gw or j >= gh else dist[j, i]
    for j in range(gh):
        for i in range(gw):
            if inside[j, i]:
                dist[j, i] = min(dist[j, i], at(i - 1, j) + 1, at(i, j - 1) + 1, at(i - 1, j - 1) + diag, at(i + 1, j - 1) + diag)
    for j in range(gh - 1, -1, -1):
        for i in range(gw - 1, -1, -1):
            if inside[j, i]:
                dist[j, i] = min(dist[j, i], at(i + 1, j) + 1, at(i, j + 1) + 1, at(i + 1, j + 1) + diag, at(i - 1, j + 1) + diag)
    reach = dist.max() - 1
    if reach <= 0:
        return None
    centre_half = min(max(reach * step * s * ROUNDNESS, 0.015), 0.8)

    height = np.zeros((gh, gw))
    for j in range(gh):
        for i in range(gw):
            if inside[j, i]:
                t = min(max((dist[j, i] - 1) / reach, 0), 1)
                dome = math.sqrt(1 - (1 - t) ** 2)
                lump = 1 + 0.22 * (hash01(i, j) - 0.5) if t > 0 else 1
                height[j, i] = centre_half * dome * lump

    faces = []
    for j in range(gh - 1):
        for i in range(gw - 1):
            a, b, d = j * gw + i, j * gw + i + 1, (j + 1) * gw + i
            c = d + 1
            ia, ib, ic, id_ = inside.flat[a], inside.flat[b], inside.flat[c], inside.flat[d]
            if ia and ib and ic and id_:
                faces += [(a, b, c), (a, c, d)]
            elif ia and ib and ic:
                faces.append((a, b, c))
            elif ia and ic and id_:
                faces.append((a, c, d))
            elif ia and ib and id_:
                faces.append((a, b, d))
            elif ib and ic and id_:
                faces.append((b, c, d))

    # Blender: X right, Z up (the sprite's up), -Y toward the viewer (the sprite's +Z thickness).
    used = sorted({k for f in faces for k in f})
    verts, uvs, index_front, index_back = [], [], {}, {}
    for k in used:
        j, i = divmod(k, gw)
        x, y, z = (px(i) - origin[0]) * s, (origin[1] - py(j)) * s, height[j, i]
        u = min(max(px(i), 0.5), w - 0.5) / w
        v = 1 - min(max(py(j), 0.5), h - 0.5) / h
        index_front[k] = len(verts); verts.append((x, -z, y)); uvs.append((u, v))
        if z > 1e-9:
            index_back[k] = len(verts); verts.append((x, z, y)); uvs.append((u, v))
        else:
            index_back[k] = index_front[k]  # the outline is shared, so the rock is closed
    polys = []
    for a, b, c in faces:
        polys.append((index_front[a], index_front[c], index_front[b]))
        polys.append((index_back[a], index_back[b], index_back[c]))

    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata(verts, [], polys)
    layer = mesh.uv_layers.new(name="UVMap")
    for poly in mesh.polygons:
        for loop in poly.loop_indices:
            layer.data[loop].uv = uvs[mesh.loops[loop].vertex_index]
    mesh.shade_smooth()
    mesh.validate()
    mesh.update()
    return mesh


def material(name, image):
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    bsdf = nodes["Principled BSDF"]
    bsdf.inputs["Roughness"].default_value = 0.75
    tex = nodes.new("ShaderNodeTexImage")
    tex.image = image
    tex.extension = "EXTEND"
    mat.node_tree.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    return mat


def main(game, out_dir):
    os.makedirs(out_dir, exist_ok=True)
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.name = "OrePreview"
    materials = os.path.join(game, "Content", "Items", "Materials")
    sheets = {
        "loose": sheet_pixels(os.path.join(materials, "Minerals.png")),
        "deposit": sheet_pixels(os.path.join(materials, "MineralEnvironment.png")),
    }
    built = []
    for column, (ore, loose, deposit) in enumerate(ORES):
        for row, (kind, rect) in enumerate((("deposit", deposit), ("loose", loose))):
            x0, y0, w, h = rect
            rgba = sheets[kind][y0:y0 + h, x0:x0 + w]
            name = f"{ore}_{kind}"
            mesh = build_rock(name, rgba, (w * 0.5, h * 0.5), METRES_PER_PIXEL)
            if mesh is None:
                continue
            mesh.materials.append(material(name, opaque_skin(name + "_skin", rgba)))
            obj = bpy.data.objects.new(name, mesh)
            obj.location = (column * 0.85 - (len(ORES) - 1) * 0.425, 0, 0.55 - row * 0.8)
            obj.rotation_euler = (0, 0, math.radians(-28))
            scene.collection.objects.link(obj)
            built.append((name, len(mesh.polygons)))

    world = bpy.data.worlds.new("World")
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.03, 0.05, 0.07, 1)
    world.node_tree.nodes["Background"].inputs["Strength"].default_value = 1.0
    scene.world = world
    for name, rotation, energy in (("Key", (50, 10, -35), 3.5), ("Fill", (70, 0, 140), 1.2)):
        light = bpy.data.objects.new(name, bpy.data.lights.new(name, "SUN"))
        light.data.energy = energy
        light.rotation_euler = tuple(math.radians(a) for a in rotation)
        scene.collection.objects.link(light)
    cam = bpy.data.objects.new("Camera", bpy.data.cameras.new("Camera"))
    cam.data.type = "ORTHO"
    cam.data.ortho_scale = 7.4
    cam.location = (0, -10, 2.6)
    cam.rotation_euler = (math.radians(77), 0, 0)
    scene.collection.objects.link(cam)
    scene.camera = cam
    scene.render.engine = "BLENDER_EEVEE_NEXT" if "BLENDER_EEVEE_NEXT" in {
        e.identifier for e in bpy.types.RenderSettings.bl_rna.properties["engine"].enum_items} else "BLENDER_EEVEE"
    scene.render.resolution_x, scene.render.resolution_y = 1800, 760
    scene.render.filepath = os.path.join(out_dir, "ore_preview.png")
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(out_dir, "ore_preview.blend"))
    bpy.ops.render.render(write_still=True)
    return built


if __name__ == "__main__":
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    print(main(*args))
