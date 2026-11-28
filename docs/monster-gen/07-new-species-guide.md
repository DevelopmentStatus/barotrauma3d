# New species guide

The order that worked for the Crawler. Expect several profile â†’ geometry â†’ build â†’ render loops per species.

## 1. Investigate the source (don't skip)

- [ ] Find `Content/Characters/<Species>/<Species>.xml` and its `Ragdolls/*.xml`. Note `speciesname` exactly (case included); it is the folder and file name the runtime looks for.
- [ ] Check whether the species inherits or variant-overrides another (`variantof`, `inherit`). Variants with their own ragdoll need their own model. A `<Charactervariant>` in `Content/Characters/Variants/<Species>/<Species>.xml` with no ragdoll of its own is handled by `creature_extract.py`: it uses the parent's ragdoll and the variant's texture. Copy the parent's `anatomy_profile.json`; the ragdoll scale multiplier needs nothing, the runtime reads it from the game.
- [ ] Read the ragdoll: `texturescale`, `jointscale`, `mainlimb`, and whether sprites use another species' texture (`texture` per sprite). Extra textures are handled automatically: `creature_extract.py` packs the used region of each one to the right of the main atlas into one combined atlas, shifts those limbs' rects (the original is kept as `source_rect`) and records the shift in the manifest's `texture_packing` (`dx`, `dy`).
- [ ] `MirrorHorizontally` / `MirrorVertically` limbs are handled automatically: the image is flipped inside the same quad, as the game draws it (origin unchanged), in the segments, the assembled reference and the UVs.
- [ ] Check the view the sprite is drawn from. Some species are drawn from above or the front (Endworm, Latcher, Jove), with left and right parts side by side in the sprite. Those parts stay in the sprite plane, and a body running vertically is lofted along its length (`creature_profile_draft.py` detects both). Mirrored halves of one body (Jove) can be fused with a `revolve` group.
- [ ] List the limbs: hidden ones (`hide`), repeated types, `deformablesprite` vs `sprite`, decorative or conditional sprites, light sources.
- [ ] If the creature does something unusual (tentacles, segmented worm with many limbs, a shell), read its animation controller in the source before choosing a method.

## 2. Extract and confirm the assembly

```powershell
python -I ModFiles\Models\Characters\Creatures\creature_extract.py <Species>
```

- [ ] Open `references/contact_sheet.png`. The pieces must form the creature, with joints (red) on the seams. If not, check the texture scale, a mirrored limb (`mirrorhorizontally`), or a joint whose limb1 and limb2 are swapped.
- [ ] Look at each `references/segments/*.png` and decide what anatomy it is.

## 3. Write `anatomy_profile.json`

Copy the Crawler's into `<Species>/` and edit it. Only invented numbers go here.

### Reference

| Key | Where | Default | Meaning |
|---|---|---|---|
| `px_to_m` | top | n/a | Model metres per atlas pixel. Use the manifest's `game_m_per_px`. |
| `width_ratio` | limb | 0.7 | Lateral half-width Ã· vertical half-height of the cross-section. A number, or `[[s, ratio], â€¦]` along the axis (s 0 = rear or top end, 1 = front or bottom end). Round â‰ˆ 0.8â€“0.9, flat fins and claws â‰ˆ 0.25â€“0.4. |
| `z_px` | limb | 0 | Lateral offset in atlas px; + = creature right (near side). Mirror pairs get Â±. |
| `axis_deg` | limb | PCA | Longitudinal axis in sprite degrees (0 = +X). Set it for bodies, heads and squarish pieces. |
| `open_px` | limb | 5 | Disk radius that strips spines and teeth from the core. About the width of the thickest spine. |
| `thin_k` | limb | 0.85 | Thickness of thin features relative to their 2D half-width. Lower for blades and teeth. |
| `smooth_px` | limb | 4 | Smoothing of the cross-sections along the axis |
| `tuck` | limb | 0.14 | Thinning under a neighbour drawn in front in 2D |
| `grid_px` | limb | 6 | Sample spacing before decimation |
| `alpha_threshold` | defaults | 110 | Alpha that counts as the silhouette |
| `min_island_px` | defaults | 60 | Smaller alpha islands are dropped |
| `rigid` | limb | false | Never blend this limb's vertices (bone, shell, claw, teeth, head) |
| `revolve` | limb | none | Group name. Limbs with the same name become one solid of revolution about a vertical axis: their masks are merged in the rest pose, each row gives a centre and radius, and each limb's depth is `width_ratio Ã— âˆš(RÂ² âˆ’ dxÂ²)`. Use it for radial bodies (the Moloch's core and shell pieces tile one dome). Replaces the per-limb loft for those limbs. |
| `sprite_only` | limb | false | Leave this limb out of the model; it keeps its 2D sprite in game. Use it for glow overlays and effect limbs drawn over the body (Terminalcell, Leucocyte). The drafter sets it on limbs whose sprite `Color` alpha is 0, which are invisible while alive (pet eye scars, Defensebot status lights). Read by `creature_extract.py`, so re-run the whole pipeline after setting it. |
| `role` | limb | n/a | Free text, copied to the mesh |
| `joints.<Joint name>` | joints | `default` | `radius_px` and `sides` (`both`/`child`/`parent`/`none`). Names come from the manifest (`Joint 1 - 2`). |

Tips:
- Measure the body's height in the side view and decide the width from what the creature is: fish are laterally flat (0.4â€“0.6), worms round (0.9), crabs wide (>1).
- Put each mirrored leg chain at Â±z, with each segment slightly further out than the one before so they splay.
- Make blend radii about a third of the smaller segment's length.

## 4. Generate, build, render, measure

```powershell
.\ModFiles\Models\Characters\Creatures\Build-Creature.ps1 <Species>
```

- [ ] `references/depth_maps.png`: smooth gradients, no streaks, spines darker (thin).
- [ ] Renders: see [Validation](06-validation.md). Fix in this order: silhouette (IoU), then width and offsets (front and top views), then layering seams (`side_flat`), then joints (limit poses).
- [ ] `report.json` passes.

## 5. Wire into the game

No code change is needed for a typical species. The runtime finds `Creatures/<SpeciesName>/<SpeciesName>.glb` by name. Check:
- [ ] The file name matches `speciesname` exactly (for example `Mudraptor/Mudraptor.glb`).
- [ ] In game, `:3d creatures` lists it.

Code changes are only needed for new behaviour, such as a species-specific deformation or a decorative sprite that must follow the model.

## 6. Document

- [ ] Copy [monsters/crawler.md](monsters/crawler.md) to `monsters/<species>.md` and fill in its limb table, profile choices, metrics, renders, open issues.
- [ ] Update the table in the [README](README.md).

## Troubleshooting

| Symptom | Likely cause | Fix |
|---|---|---|
| Contact sheet pieces scattered | Anchor scale, or a hidden limb chosen as the hierarchy root | Check `texturescale` and `mainlimb` |
| Streaky depth map | Jagged run extents | Raise `smooth_px` or `open_px` |
| Cross-section skewed | PCA picked a diagonal axis | Set `axis_deg` |
| Spines as fat as the body | `open_px` too small | Raise it to the spine width |
| Spines vanish | `thin_k` too low, or alpha under the threshold | Raise `thin_k` or lower `alpha_threshold` |
| Seams or wrong limb in front in `side_flat` | Overlapping volumes | Raise `tuck`, or narrow the back limb's `width_ratio` |
| Gaps at joints in limit poses | No blending, or radius too small | Raise `radius_px`, use `both` |
| Rubbery head or claws | Blending into a rigid part | `rigid: true` on that limb |
| Model invisible in game | Name mismatch or load error | `:3d creatures` "no model:" list; `build/test-game/barotrauma3d-test.log` |
| Model mirrored or legs on the wrong side | `z_px` sign | Near side (drawn in front in 2D) is + |
| Huge or tiny in game | `px_to_m` differs from `game_m_per_px` | The runtime compensates through `k`; check `MetresPerPixel` if it still looks wrong |
| Non-manifold edges | Silhouette pinches to one pixel | Usually harmless; raise the whisker opening in `clean_mask` if it shows |
| Blender "Mesh is not valid" warning at export | Same pinch | As above |
