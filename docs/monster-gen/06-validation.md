# Validation

Don't call a species done until its renders have been looked at and `report.json` passes. Then check it in game.

## Renders (`<Species>/validation/`)

| File | View | Look for |
|---|---|---|
| `side_silhouette.png` | Neutral near side, white flat, 1 px = 1 atlas px, aligned with `references/assembled_side.png` | Input to IoU |
| `side_flat.png` | Same, unlit texture | Seams between segments, wrong layering, smeared features |
| `view_side.png`, `view_opposite.png` | Near and far sides, studio light | Far side mirrors sensibly; eyes are not doubled on one side |
| `view_front.png`, `view_rear.png` | End on | Body width plausible; legs not too far out or clipping |
| `view_top.png`, `view_bottom.png` | Dorsal, ventral | Taper, stretching (expected with side projection), no holes |
| `view_three_quarter*.png` | Oblique | Overall read; rounded rims |
| `wireframe.png` | Wireframe modifier, oblique | Density, slivers, decimation damage |
| `exploded.png` | Limbs pushed apart, unskinned | Every limb is a closed volume; nothing missing |
| `limits_lower*.png`, `limits_upper*.png` | Every joint at its XML lower or upper limit, skinned | Gaps or tearing at joints, collapsing blends, intersections |
| `silhouette_overlay.png` | Red = sprite only, green = model only, yellow = both | Where the shape misses |
| `texture_diff.png` | Brighter = larger colour error, side view | Texture alignment and layering |

## Metrics (`validation/report.json`)

| Key | Meaning | Target |
|---|---|---|
| `side_iou` | Intersection over union of the sprite alpha (≥ 110) and the model silhouette | ≥ 0.95 (`iou_pass`) |
| `bbox_diff_px` | Model bounding box minus sprite box (left, top, right, bottom) | Within ±3 px |
| `sprite_only_px`, `model_only_px` | Missing and extra pixels | Small; mostly anti-aliased edges and spine tips |
| `anchor_error_px_max` | GLB bone heads (from inverse bind matrices) vs XML pivots, in px | < 0.01 |
| `mesh_nodes_missing_extras` | Mesh nodes without the extras the runtime needs | Empty |
| `max_influences`, `unnormalised_vertices` | Skin weights | ≤ 4, 0 |
| `triangles` | Total after decimation | The budget |
| `texture_mean_abs_error`, `texture_px_within_24` | Per-pixel RGB error in the side view where both are opaque | Informational. Error comes from layering and rim pixels. |
| `non_manifold_edges` | Per limb, from the build | 0 ideally; a few at pinches is acceptable |

The 95 % IoU target is a proposed threshold, not a game requirement. If a species can't reach it (for example thin whiskers below the alpha threshold), record why on its monster page.

## In-game check

1. Build, then start the test launcher and spawn the species (see [Tools](03-tools.md#in-game-test)).
2. `:3d creatures` must list the species under "models for" and count it as drawn.
3. Watch it swim, walk if it can, attack, turn around (near and far legs swap), die and ragdoll. Sever a limb (damage it with a weapon) and check that no vertices stretch back.
4. Compare with `:3d creatures sprites`.
5. Look at it inside and, if it can be outside, from the exterior view.

## What was checked on the Crawler

All metrics above, every render, and a sandbox run where two spawned Crawlers drew with the model (`Creatures: 2 drawn; models for Crawler`). The developer confirmed it looks right in game. Severing and the exterior view were not separately exercised.
