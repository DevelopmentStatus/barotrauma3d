# Creating low-poly item models with Hunyuan3D

The hull repair tool pilot started as an original ImageGen concept. Hunyuan3D 2.1 reconstructed its geometry locally, and Blender MCP imported, simplified, textured, and exported the mesh. For a sprite-based item, use one authorized sprite crop as the image reference and follow the same shape and Blender stages.

## Tool modeling list

| Item | Game identifier |
| --- | --- |
| Welding Tool | `weldingtool` |
| Plasma Cutter | `plasmacutter` |
| Sprayer | `sprayer` |
| Screwdriver | `screwdriver` |
| Wrench | `wrench` |
| Crowbar | `crowbar` |
| Flashlight | `flashlight` |
| Watering Can | `wateringcan` |
| Multi-tool | `repairpack` |
| Fire Extinguisher | `extinguisher` |
| Handheld Sonar | `handheldsonar` |
| Ruin Scanner | `ruinscanner` |

## Tools and weapons from orthographic sheets

Each tool and weapon has one orthographic sheet in `docs/tools3d/gptRefs`, named after the item. A sheet shows SIDE, TOP, BOTTOM and FRONT in one row and was made with `docs/tools3d/chatgpt_prompt.md`. The scripts are in `ModFiles/Models/Items/tools3d`, and `TOOLS` in `build_tools.py` maps each identifier to its sheet.

```powershell
python ModFiles/Models/Items/tools3d/build_tools.py weldingtool plasmacutter
```

**The sheets are AI-generated, so expect artifacts.** The views don't line up pixel for pixel. Their proportions differ slightly, and small parts can disagree between views. The Plasma Cutter's TOP view, for example, draws the two stacked spikes side by side. The SIDE profile matches the game sprite and is the reference; when a view disagrees with it, SIDE wins. Review the renders in `<id>/work/renders` (whole item, plus close-ups of the muzzle from above and below) before enabling a model.

1. `extract_views.py` finds the four views on the grey background and traces each silhouette into polygons in item space. +X points to the muzzle, +Y up and +Z toward the SIDE viewer; units are SIDE pixels. TOP and BOTTOM are stretched to the SIDE length and the FRONT width, and FRONT shares the SIDE rows. TOP and BOTTOM are combined into one depth outline (where both show the part). The script also writes a texture atlas of the views. The pale 2 px outline round each view is trimmed off, and the background is filled with the nearest part colour so edges never pick up white.
2. `build_tool.py` runs in background Blender and builds the visual hull. The SIDE silhouette is extruded across, then intersected (exact boolean) with the depth outline extruded vertically and the FRONT outline extruded lengthways. Each face takes the art of the view its normal points at. Up and down are favoured for slopes and chamfers, and FRONT only covers faces that really point forward. The back mirrors the SIDE art. The rear end has no view, so it takes the SIDE colours just inside the rear edge instead of FRONT (which would put the muzzle on the back the player sees in first person). The script writes `<id>.glb`, `<id>.blend` and the review renders.
3. **Round tips.** When TOP disagrees with SIDE near the muzzle, set `round_from` for the item. It is the fraction of the length, from the rear, where the round parts start: set it at the body's front plate. Past that point the hull stops, and each barrel, nozzle or spike in SIDE is turned round its own axis as 12-sided rings, as deep as it is tall. TOP's width is ignored there. The rings follow the vertical runs of the SIDE silhouette from the tip back toward the body. Stacked barrels are clearly apart near their tips; where they touch nearer the body, the merged run is split between them at the gap they had. Chains shorter than 20 columns (prongs, claws) are not split off. Their art is the SIDE view at each vertex's height.

4. **Depth.** The AI sheets often draw items too deep from above. `depth_scale` scales the body's depth (TOP, BOTTOM and FRONT across) relative to the sheet's FRONT width, and the texture mapping follows it. Turned parts keep their own round size.

| Item | `round_from` | `depth_scale` | Triangles | Size (m) |
| --- | --- | --- | --- | --- |
| Welding Tool (`weldingtool`) | none | 1.0 | 1,476 | 0.40 × 0.23 × 0.12 |
| Plasma Cutter (`plasmacutter`) | 0.877 | 0.4 | 3,836 | 0.40 × 0.22 × 0.05 |

The earlier Hunyuan3D models are kept in `<id>/archive_hunyuan` (the .blend files; their GLBs are in `SourceAssets/Models/Items/<id>/archive_hunyuan`). Both identifiers are out of `ItemModels.SpriteTools`, so the game uses the GLB when the tool is held or dropped, still at `CompactToolScale`.

The visual hull can't carve concave detail that every view hides, such as the gap behind the Welding Tool's side pipe.

The Riot Shield (`riotshield`) is modelled procedurally instead: `ModFiles/Models/Items/riotshield/build_riotshield.py` builds a curved panel, a rear frame with a hooked top, and a D-ring grip from the side-view sprite's profile. It keeps sprite-pixel proportions (1 px = 1 cm), so the fit to the sprite scales it evenly. It writes `riotshield.glb` (2,120 triangles) and `riotshield.blend`. The panel's texels are 45% opaque and the material exports as BLEND, so the game draws the panel see-through and the frame solid. See [See-through parts](character-models.md#held-items). The same GLB is used when the shield is held and when it is slung on the back.

```powershell
& 'C:\Program Files\Blender Foundation\Blender 5.2\blender.exe' -b --factory-startup --python-exit-code 1 --python ModFiles/Models/Items/riotshield/build_riotshield.py
```

The nine crates (`metalcrate`, `securemetalcrate`, `explosivecrate`, `chemicalcrate`, `mediccrate`, `sealedsupplycrate`, `magneticsuspensioncrate`, `chemicalcratedamaged`, `clowncrate`) are built procedurally from the orthographic sheets in `docs/crates` (FRONT, SIDE, TOP, BOTTOM in one row). `ModFiles/Models/Items/crates/build_crates.py` lofts the shape from the front and side silhouettes, projects each view onto the faces that point its way, and adds a U-shaped carry handle on both short ends. Each GLB has 244–396 triangles. The secure and sealed crates borrow the metal crate's silhouette, and the damaged chemical crate borrows the clean one's, because locks, chains and smoke break their outlines. The script writes the grip position to `crates_report.json`. It is the same for every crate: 97–99% across and 53% up, which is `CrateGripAcross`/`CrateGripUp` in `EntitySprites.Held.cs`. Two-handed items tagged `crate` use the Crate hold profile. The crate is carried level in front of the belly with its long side across the body, and each hand goes on an end handle. That applies to the local player and to other characters.

```powershell
python ModFiles/Models/Items/crates/build_crates.py
```

The Underwater Scooter (`underwaterscooter`) is a candidate for the held-equipment batch. The game lists it under Diving and Equipment, and the mod uses the Scooter hold profile for its `Propulsion` component. If it joins the batch, capture both grip points and the front light position. The Cargo Scooter (`cargoscooter`) has its own item definition.

## 1. Prepare one reference image

For a sprite atlas, crop to the item's source rectangle and retain transparency. Use the crop as a reference for a single three-quarter render. Show the side, a little of the top, and one end so the model has cues for thickness. Keep the entire object in frame under diffuse lighting, with a clear silhouette and a transparent background. Omit the floor, cast shadow, labels, and additional views.

The pilot used a sea-green wedge housing, two blunt brass contact pads, a dark swept grip with an orange end cap, and an orange inset on the side. Its saved [input PNG](../ModFiles/Models/Items/HullRepairTool/hull_repair_tool_input.png) is 1254 × 1254 RGBA.

Check the alpha channel before inference. Hunyuan3D recenters using every nonzero alpha pixel. In the first pass, faint pixels far outside the tool expanded that crop, and the generated mesh included a rectangular backing sheet. For the successful pass, set alpha values below 48 to zero, scaled the remaining values by `255 / 248` with a clamp at 255, and cropped and centered the result on a fresh transparent square. The saved PNG includes this cleanup. The retry also changed the seed and step count.

## 2. Generate the shape locally

The local runner is `resources/Hunyuan3D-2.1-main/gen_shape.py`. It expects `config.yaml` and `model.fp16.ckpt` in each model subfolder under `resources/hy3d_models/tencent/Hunyuan3D-2.1`:

- `hunyuan3d-dit-v2-1` uses the files in `resources/Hunyuan3Dckpt`. The pilot placed hard links to those two files in the expected subfolder.
- `hunyuan3d-vae-v2-1` uses the separate VAE config and checkpoint already in the model tree.

Run from the project root in PowerShell. This reproduces the shape stage from the saved input and writes the intermediate GLB to `build`.

```powershell
$project = (Get-Location).Path
$inputPng = Join-Path $project 'ModFiles/Models/Items/HullRepairTool/hull_repair_tool_input.png'
$rawGlb = Join-Path $project 'build/hull_repair_tool_hunyuan_clean.glb'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $rawGlb) | Out-Null
$env:HY3DGEN_MODELS = Join-Path $project 'resources/hy3d_models'
$env:HF_HUB_OFFLINE = '1'
Push-Location (Join-Path $project 'resources/Hunyuan3D-2.1-main')
try {
    & ./.venv/Scripts/python.exe -u gen_shape.py $inputPng -o $rawGlb --steps 36 --octree 256 --seed 521 --keep-bg
} finally {
    Pop-Location
}
```

`--keep-bg` keeps the prepared alpha input on the local runner's direct path. Check the run log for the `wrote` line and confirm the file was updated. The runner reports individual failures in its log. The pilot produced 158,684 triangles and reported 7.6 GB peak VRAM. Inspect the raw shape from the front, back, and top before simplifying. A rectangular plane in any view calls for another shape pass with a tighter alpha mask.

## 3. Simplify and texture in Blender

1. In the connected Blender MCP session, create an isolated scene and import the raw GLB. Apply transforms and center the mesh on its bounds. The pilot set the longest dimension to 0.36 m and used the bounds center as the origin.
2. Apply a Collapse Decimate modifier with triangulation enabled and a ratio of `3000 / 158684` for the pilot. Smooth-shade the result. Count the actual triangles after applying the modifier, and inspect the contact pads, grip, and raised ridges.
3. Use the reference RGB for the base color. For the pilot, fit an orthographic UV projection to the image's alpha silhouette, then mirror the projection across the center thickness plane for the back. Before sampling the image, extend the nearest opaque RGB values into the transparent area to avoid dark edges. The pilot used a 1024 × 1024 projection texture packed into the Blender file and connected to Principled BSDF Base Color in sRGB. The back repeats the front-side artwork, including its visible shading. For a sprite with distinct sides, assign separate UVs and side artwork.
4. Save a standalone Blender file with the packed image. Export a binary glTF from the isolated asset scene using **Active Scene**. Verify the exported file contains only the intended asset. In the pilot, the selection-only export picked up a second mesh from another open scene, while the active-scene export produced one mesh.

The pilot used Blender MCP for mesh preparation, material setup, and GLB export. A background Blender process saved a standalone copy from the staged scene and rendered both sides for inspection.

## 4. Verify the deliverables

- Inspect the textured mesh from both sides and inspect its depth from the top. The pilot finished at 3,000 triangles with zero non-manifold edges.
- Reopen the [Blender file](../ModFiles/Models/Items/HullRepairTool/hull_repair_tool.blend) and check for one mesh, one packed base-color image, and no linked libraries.
- Check that the [GLB](../SourceAssets/Models/Items/HullRepairTool/hull_repair_tool.glb) (moved out of ModFiles: it doesn't follow the `Items/<id>/<id>.glb` name, so it doesn't ship) includes one mesh, 9,000 triangle indices, UV coordinates, and an embedded image.

## Use the models in the ship view

For items that use GLB replacements, place the file at `ModFiles/Models/Items/<identifier>/<identifier>.glb`. The ship renderer matches the prefab identifier and fits the mesh to the stock sprite footprint and pivot. The saved tool GLBs in this guide are source assets. The tools use extruded stock sprites when held or dropped, except the Welding Tool and Plasma Cutter, which use their GLBs. Run `:3d hold` to check the held item's mesh source. See [Held items](character-models.md#held-items) for pose and fallback behavior.
