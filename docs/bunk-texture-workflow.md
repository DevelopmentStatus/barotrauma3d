# Bunk texture projection workflow

The bed models use the stock sprites for their vertical faces, new orthographic artwork for the mattress tops and steel undersides, and hand-built geometry for the frames. Humpback’s medbay uses the military bunk. The Orca 2, Typhon, and medical outposts use the hospital bed.

| Variant | Game prefab | GLB node | Triangles |
| --- | --- | --- | ---: |
| Standard | `bunk` | `BunkProjected` | 136 |
| Wrecked | `bunkwrecked` | `BunkWrecked` | 152 |
| Military | `opdeco_bunkbeds` | `BunkMilitary` | 204 |
| Hospital Bed | `opdeco_hospitalbed` | `HospitalBed` | 780 |

## 1. Crop the side sprites

Look up each prefab in the installed game's content XML. Its `<sprite>` element gives the texture path, source rectangle in `x, y, width, height` order, and normalized origin. Crop the atlas to that rectangle and preserve its alpha. Use the crop as both the ImageGen reference and the guide for tracing the mesh.

| Prefab | Definition and atlas relative to the game directory | Source rectangle |
| --- | --- | --- |
| `bunk` | `Content/Items/Misc/misc.xml`<br>`Content/Map/MiscStructures.png` | `1416, 1163, 173, 129` |
| `bunkwrecked` | `Content/Items/Shipwrecks/wreckeditems.xml`<br>`Content/Items/Shipwrecks/BackgroundStructuresWrecked.png` | `497, 692, 173, 129` |
| `opdeco_bunkbeds` | `Content/Map/Outposts/OutpostItems.xml`<br>`Content/Map/Outposts/Art/Storage.png` | `1600, 1760, 384, 264` |
| `opdeco_hospitalbed` | `Content/Map/Outposts/OutpostItems.xml`<br>`Content/Map/Outposts/Art/MedBayAssets.png` | `96, 304, 416, 192` |

These coordinates are from the game build used for the bunk export. The Blender script reads the installed definitions at build time and checks each crop size against its mesh profile.

## 2. Generate and prepare the top and underside textures

Use the built-in ImageGen tool with the side crop as a reference. Request one sheet per variant with two separate views of a **single berth**. This was the shared prompt structure.

> Create two opaque rectangular UV texture patches stacked on a square canvas with a wide gutter and a pure magenta background. In the upper patch, look straight down onto the mattress. In the lower patch, look straight up at the steel deck and braces. Keep both patches horizontal, roughly 2:1, and keep the left end of the bed on image-left in both views. Fill each rectangle to the corners. Match the reference sprite’s materials with matte color and even light. Omit perspective, visible vertical faces, legs, drawers, labels, scenery, and cast shadows.

Add the material cues for the variant:

- **Standard** uses lightly wrinkled off-white canvas and worn cool-gray steel with ribs and rivets.
- **Wrecked** uses torn, dirty canvas over exposed rust, with dark corrosion and steel braces underneath.
- **Military** uses worn slate blue-gray fabric and an olive-gray gunmetal underside with diagonal braces and rivets.
- **Hospital Bed** uses green perforated upholstery and a scuffed gray steel underside. Request a single continuous mattress texture. The mesh supplies the angled sections, and the sprite supplies the red cross and adjustment wheels.

Crop each patch a few pixels inside its edges, removing the magenta margins and any antialiasing along the border. Resize each crop to **512 × 256 RGB** with Lanczos filtering. Check the edges at full size and keep the left end on the same side in both files. The finished assets are named `<prefab>_top.png` and `<prefab>_bottom.png`. Rebuilding the GLB uses these PNGs directly. [Bed texture PNGs](../ModFiles/Models/Props/Refs/bunks)

## 3. Build the mesh and project the textures

The Blender script traces each mattress contour and deck from the side image. Each contour is extruded to the chosen depth, with separate posts at the front and rear so the space between berths stays open. The military variant adds the diagonal braces and lower drawer base visible in its sprite. The model depths are `0.45 m` for the standard and wrecked bunks and `0.90 m` for the military bunk at the renderer’s reference item scale of `0.5`. The game then applies the live item scale.

The hospital bed uses separate profiles for the angled mattress and deck, with the top and bottom textures projected continuously across their bends. Side panels and shallow adjustment wheels use the stock sprite. Two pedestal blocks leave an opening underneath, and their broad ends sample the generated steel plate texture. The model is `0.83 m` deep at reference scale.

The script extends the nearest opaque sprite color into transparent pixels before setting the crop to opaque. This prevents transparent borders from bleeding into the vertical faces during texture filtering. The mesh geometry defines the silhouette and the gaps. Vertical faces use the side crop, and vertical end faces sample a narrow neighboring strip for thickness. The top and underside textures each map across the full width and depth of their assigned surface. The script embeds all three textures per model in the GLB.

Use Blender 4.5 from the workspace root. This command replaces `ModFiles/Models/Props/Bunks.glb` and reads stock sprites from `build/test-game`.

```powershell
& 'C:/Program Files/Blender Foundation/Blender 4.5/blender.exe' --background --factory-startup --python-exit-code 1 --python ModFiles/Models/Props/build_prop_bunks.py
```

To use a different installation, append `-- 'A:/SteamLibrary/steamapps/common/Barotrauma'` and substitute the actual installation path. [Blender build script](../ModFiles/Models/Props/build_prop_bunks.py)

## 4. Load and verify the props

The ship’s prop loader reads `Bunks.glb`. The sprite renderer maps the prefab IDs to their nodes and places each bunk with the existing wall-prop transform and ship lighting. The pick surface follows the model’s transform. The standard bunk can use the legacy model from `Lights.glb` if the new model is unavailable. [Prop loader](../ModFiles/TestLauncher/Rendering/PropModels.cs) · [Prefab mapping](../ModFiles/TestLauncher/Rendering/EntitySprites.cs)

1. Re-import the exported GLB into an empty Blender scene. Inspect each model from above, below, and at an angle. Check that the posts and braces have depth, the gaps stay open, and the mattress and deck textures land on the correct faces.
2. Check that the node names match the table and each node has three materials with embedded textures. For this export, the horizontal textures matched the saved PNGs pixel for pixel, and fully opaque pixels in the side textures matched their stock crops.
3. Launch the Humpback sandbox, switch to ship view with `F8` or `:3d ship`, and look at the bunk in the medbay. From an oblique angle, check the mattress tops, frame depth, and open space between berths. Aim at the bunk and run `:3d target`. The verified run reported `3D target: Ready. Military Bunk.` The standard and wrecked variants were verified in the exported GLB and Blender views. [Sandbox launch guide](test-launch.md)
4. For the hospital bed, enter ship view aboard an Orca 2 and check its stock medbay placement. The Orca 2 sandbox run showed the angled mattress, adjustment wheels, and frame under the ship lighting. The same targeting command reported `3D target: Ready. Hospital Bed.`
