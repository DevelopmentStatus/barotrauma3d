# Pipeline

Five stages. Each one reads files the previous stage wrote, so you can rerun any stage alone after changing its inputs. `Build-Creature.ps1` runs them in order and stops on the first failure.

```
Content/Characters/<Species>/Ragdolls/*.xml + atlas PNG
   │ 1 creature_extract.py   (Python, Pillow, SciPy)
   ▼
manifest.json, segments/*.png, assembled_side.png, contact_sheet.png, <species>_albedo.png
   │ 2 creature_geometry.py  (Python, OpenCV, SciPy)      + anatomy_profile.json
   ▼
work/geometry.json, depth_maps.png
   │ 3 creature_build.py     (Blender 5.2 --background)
   ▼
<Species>.glb, <species>.blend, work/build_report.json
   │ 4 creature_render.py    (Blender 5.2 --background)
   ▼
validation/*.png, rig.json
   │ 5 creature_metrics.py   (Python, NumPy)
   ▼
validation/report.json, silhouette_overlay.png, texture_diff.png
```

## Units used everywhere

- **Atlas pixels** with **+Y up**, relative to a limb's **sprite origin**. The origin is the limb's physics body centre. The game stores origins as fractions of the source rect with +Y down; stage 1 converts them once.
- **Rest pose**: every ragdoll body at angle 0, positioned only by its joints, with the main limb (Torso) at (0, 0).
- **Model metres** = rest pixels × `px_to_m`. For the Crawler `px_to_m` = 0.00325, the game's own metres per atlas pixel, so the model is at true in-game size and the runtime scale factor `k` is 1.

## Stage 1: extract (`creature_extract.py`)

Inputs: the species folder under `Content/Characters/<Species>`. The default ragdoll is the XML in `Ragdolls/` with "default" in its name.

1. **Ragdoll attributes**: `texturescale`, `limbscale`, `jointscale`, `mainlimb`, and the shared `texture`.
2. **Limbs**: for every `<limb>` with a `<sprite>` or `<deformablesprite>` it records id, name, type, `hide`, `flip`, mirror flags, `scale`, the sprite `sourcerect`, `origin` (converted to pixels), sprite `depth` (2D draw order) and texture.
3. **Joints**: limb1/limb2, anchors, limits, severability, weld.
   - **Anchor conversion.** The game places a joint at `anchor × Limb.Scale` and draws the sprite at `Limb.Scale × TextureScale` (`Limb.cs`; `Limb.Scale` = `Params.Scale × JointScale`). An XML anchor is therefore `anchor / TextureScale` atlas pixels from the sprite origin. The Crawler's `texturescale` is 0.5, so anchors double.
   - **Sprite orientation** (`spriteorientation`) is not applied. The client draws limbs with `-body.DrawRotation` only; the orientation steers AI and attacks.
4. **Hierarchy**: a breadth-first walk from the main limb over the joints, in either direction, skipping hidden limbs (attack helpers). Each child's rest centre = parent centre + parent anchor − child anchor. `pivot_px` is the child's joint point in rest space.
5. **Bone names**: `L<id>_<Name>`, for example `L9_Limb9` or `L15_RightClaw`. Ids are unique; types and names are not.
6. **Outputs**:
   - `<species>_manifest.json`: everything above, plus `game_m_per_px` = JointScale × TextureScale / 100 and the frame of the assembled image.
   - `references/segments/L<id>_<Name>.png`: each sprite at full resolution, with transparency.
   - `references/assembled_side.png`: the rest pose drawn back to front by sprite depth, 1 atlas pixel per pixel. This is the target for the silhouette check.
   - `references/contact_sheet.png`: the assembled pose at 2×, with limb ids and names, body centres (green) and joint pivots (red).
   - `textures/<species>_albedo.png`: the atlas with every transparent pixel filled from its nearest opaque pixel (distance-transform indices), alpha forced to 1.

Look at the contact sheet before going on. If the pieces don't assemble into the creature, the anchor maths or the hierarchy is wrong, and everything after it will be too.

## Stage 2: geometry (`creature_geometry.py`)

For every rigged limb, with its settings from `anatomy_profile.json` (`defaults` overlaid with `limbs.<id>`):

1. **Mask**: alpha ≥ `alpha_threshold` (110). Islands under `min_island_px` are removed, holes are filled, and a 2×2 opening removes one-pixel whiskers.
2. **Distance transform** `dt` (Euclidean, pixels to the silhouette).
3. **Core**: the mask opened with a disk of `open_px`. This strips dorsal spines, teeth and fin rays, leaving the body. If the opening removes more than 75 % of the mask, the whole mask is used.
4. **Longitudinal axis**: `axis_deg` from the profile (0 = sprite +X, used for the body, head and jaw), else PCA of the core with the sign chosen to point forward or down.
5. **Lofted depth**:
   - The core is rotated so the axis runs along the image columns.
   - In every column, the longest run gives a centre and a half-height.
   - The centre and half-height are Gaussian-smoothed along the axis (`smooth_px`, default 4). This stops jagged spine bases from showing up as ridges.
   - Every pixel gets the ellipse half-depth `width_ratio(s) × half × sqrt(1 − t²)`. `s` is the normalised position along the axis (0 = rear or top end, 1 = front or bottom end), and `t` the normalised offset across it.
   - The result is rotated back.
6. **Thin features**: `thin_k × dt`. A spine whose 2D half-width is w gets a half-thickness of about `thin_k × w`, so it stays a thin blade.
7. **Depth** = max(loft, thin) → Gaussian σ 1.2 → × mask.
8. **Layer tuck**: for each neighbour (parent or child) with a lower sprite depth (drawn in front in 2D), its mask is shifted into this limb's pixels using the rest pose. Inside the blurred overlap, depth is scaled by `1 − tuck` (default 0.14). The front limb's surface then wins where they intersect, which preserves the sprite layering in 3D.
9. **Sample points**:
   - Outer contours from `cv2.findContours` (border following, the marching-squares equivalent), simplified with `approxPolyDP` (Ramer-Douglas-Peucker, ε 0.75 px) and resampled so edges stay under 0.8 × grid. Depth is 0.
   - Two inner rings from `dt > 1.6` and `dt > 4.0`. These hold the curvature of the rounded rim.
   - A staggered triangular grid of `grid_px` spacing, at least 4 + 0.55 × grid from the edge.
10. **Output**: `work/geometry.json`, holding per limb its points (limb-local px, +Y up, plus half-depth), the contour index loops, the axis, `z_px`, rigidity and role. Also `references/depth_maps.png`, where brightness is half-depth normalised per limb and blue marks the mask.

## Stage 3: build (`creature_build.py`, Blender)

1. Factory-empty scene.
2. Material `<Species>_Skin`: Principled BSDF with the bled atlas packed in, roughness 0.85.
3. Armature `<Species>_Rig`: see [Rigging](04-rigging.md).
4. Per limb:
   - `mathutils.geometry.delaunay_2d_cdt(points, [], loops, output_type=1)` gives a constrained Delaunay triangulation inside the silhouette loops, with every interior point included.
   - The **rim** is every vertex on a triangle edge used only once. It gets depth 0 and is shared.
   - **Front sheet** at `z_px + depth`, **back sheet** at `z_px − depth` with reversed winding. Front and back meet at the rim, giving a closed volume.
   - **UVs**: `(rect.x + origin.x + x) / W`, `1 − (rect.y + origin.y − y) / H` on both sheets. This is an orthographic projection, mirrored on the far side.
   - Smooth shading, an Armature modifier, and the custom properties the runtime reads (`rig_limb`, `limb_id`, `centre_m`, `px_to_m`, `sprite_centre_px`, `pivot_px`, `role`, `inferred_depth`).
5. **Weights**: see [Rigging](04-rigging.md#weights).
6. **Decimation**: one Collapse (quadric edge collapse) ratio for all limbs, `TRI_BUDGET / total` (budget 9,000 by default; the second script argument overrides it). Applied as a modifier, so UVs and weights are interpolated.
7. **Manifold report** per limb (non-manifold edge count) into `work/build_report.json`.
8. Save `<species>.blend`, then export GLB: selection only, +Y up, extras on, skins on, no animations, rest-position armature, embedded image.

## Stage 4: render (`creature_render.py`, Blender)

Workbench engine, orthographic camera, transparent film. See [Validation](06-validation.md) for the list and how to read each render.

## Stage 5: metrics (`creature_metrics.py`)

Compares the renders with the references, and reads the GLB back with a small GLB parser (no extra libraries). See [Validation](06-validation.md).

## Runtime

The GLB is loaded by `CharacterModels.Creatures.cs` when a character of that species first appears. See [Runtime integration](05-runtime-integration.md).
