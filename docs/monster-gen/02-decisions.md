# Decisions

The questions that came up while building the Crawler, what was decided and why. Before a new species, read the open ones. They may need a different answer.

## Source of truth

**Q: Is there an animation set to reproduce?**
No. Barotrauma creatures, like humans, are driven by physics bodies (`FishAnimController`, `HumanoidAnimController`). The `Animations/*.xml` files only tune forces and cycle speeds. So the model needs no clips: each bone copies its limb body every frame. Swimming, walking, attacks, latching, ragdolling and severing then come for free and always match the 2D game. This is the same decision as the humans in [character-models.md](../character-models.md).

**Q: What is measured and what is invented?**
Measured: the side silhouette of each limb, the joint pivots, the joint limits, the 2D draw order, scale, texture.
Invented: body width, how far the leg chains sit to each side, top, bottom, front and rear shape, blending radii.
Everything invented lives in `anatomy_profile.json` and nowhere in code, so it can be tuned or audited per species. The meshes also carry `inferred_depth: true`.

**Q: Derive the hierarchy from the human rig?**
No. It comes from the creature's own joints (a BFS from `mainlimb`). The Crawler has 15 rigged limbs, a 6-segment tail and two 3-piece legs. Nothing about it is humanoid.

## Coordinates and scale

**Q: How do XML anchors map to sprite pixels?**
Checked in source rather than assumed. `Limb.cs` sets `LocalAnchor = anchor × Limb.Scale` (sim units after /100), and the client draws the sprite at `Limb.Scale × TextureScale`. So an anchor is `anchor / TextureScale` atlas pixels. The contact sheet confirmed it: the assembled pieces form the Crawler with no gaps.

**Q: Does `spriteorientation` rotate the drawn sprite?**
No. The client draws with `-body.DrawRotation`, and `GetSpriteOrientation()` is used only by AI and attack code. Applying it would have rotated the head and tail pieces wrongly.

**Q: `limbscale` or `jointscale` for size?**
`Limb.Scale` is `Params.Scale × JointScale`; `limbscale` sizes physics shapes. Both are 0.65 on the Crawler, so it made no difference here. The extractor uses `jointscale`, which is correct in general.

**Q: What model unit?**
`px_to_m` = the game's metres per atlas pixel (0.00325), so the model is true size and the runtime `k` = 1. The runtime still computes `k` from live limb scale, so scaled variants work.

**Q: Which side faces the 2D viewer?**
glTF +X forward, +Y up, +Z the creature's right, same as the humans. When the creature faces +X, the 2D viewer sees its right side. Limbs drawn in front in 2D (lower sprite depth) go to +Z; the far leg chain goes to −Z. Turning around is a 180° yaw, so near and far swap like a real body.

## Bones

**Q: Name bones by limb type, like the humans?**
No. The Crawler has two `RightThigh`, two `RightLeg` and two `RightFoot` limbs: the far leg reuses the near leg's types, and its names (`LeftArm`, `LeftClaw`) don't match the types either. Bones are `L<id>_<Name>` and the runtime matches by `LimbParams.ID`.

**Q: Where does each bone head go?**
On the joint pivot to its parent (the root at its body centre), so the joint-limit poses rotate about the right point. The runtime does not use the bone head for posing. It uses `centre_m` (the body centre) per mesh, because the game pose is the body's position and angle.

**Q: Skip hidden limbs?**
Yes. `hide="True"` limbs (`Jump Attack`, `Water Attack C`, `Structure Attack`) are invisible attack helpers welded to the head. They get no bone and no mesh, and the runtime skips them because they're hidden.

## Geometry method

**Q: Lofting, inflation, or AI-generated meshes (Hunyuan3D, TRELLIS)?**
Procedural lofting with a distance-transform term. Reasons:
- It reproduces the side silhouette exactly by construction. An AI mesh would need fitting and rarely hits 95 % IoU on a profile.
- It is deterministic and re-runnable when a profile number changes.
- It keeps one closed mesh per ragdoll limb, which skinning needs.
- It needs no GPU time.

Hunyuan3D remains an option for a reference shape on complex anatomy (Moloch, Charybdis), not as the shipped mesh.

**Q: Why combine an ellipse loft with a distance term?**
- A plain loft (an ellipse per column) makes dorsal spines as wide as the body, because the spine's column run includes the body.
- Plain inflation (thickness from distance to the edge) makes round blobs with no body axis.

The fix: loft over the core (the mask with spines opened away), take the thin-feature thickness from the distance transform, and use the max. Bodies get elliptical cross-sections and spines and teeth stay blades.

**Q: Why did the first depth maps have streaks?**
Each column's run jumped by a few pixels at jagged spine bases. Smoothing the run centre and half-height along the axis (σ 4) removed it.

**Q: Why an explicit axis for the body?**
PCA picked a diagonal axis for the squarish torso and the jaw, which skewed the cross-sections. `axis_deg: 0` is set for the head, jaw, torso and tail. PCA is fine for the legs and claws.

**Q: Segments overlap in the sprites. What happens in 3D?**
The volumes interpenetrate, and whichever is fatter shows. That broke the 2D layering, with seams on the flank. The fix is the layer tuck (stage 2, step 8): where a neighbour is drawn in front in 2D, this limb is 14 % thinner, so the front one wins as in the sprite.

**Q: Triangulation?**
Plain Delaunay plus centroid filtering left the rim ragged, and an interior vertex could end up on the boundary and open the seam. Blender's constrained Delaunay (`delaunay_2d_cdt`, output type 1) keeps the silhouette edges and only the inside triangles, so the rim is exactly the contour.

**Q: Separate mouth interior?**
Not for the Crawler. The head and the jaw are separate limbs and the gap shows their closed inner surfaces. **Open question** for Charybdis and other big-mouth species.

**Q: Triangle budget?**
9,000 after quadric decimation from about 30,000. A human body plus clothes is about 7,700, so a Crawler costs about one human. Skinning runs on the GPU since 2026-11-25 (see [character models](../character-models.md)), so the per-vertex CPU cost is gone; draw calls (one per limb primitive) and fill rate are what grow with many spawns.

## Texture

**Q: Alpha cut-out or opaque?**
Opaque. The geometry defines the silhouette. Rim UVs land on the anti-aliased alpha edge, which would cut holes under alpha testing. The atlas is bled (nearest-opaque fill) and made opaque.

**Q: What covers the far side, the top and the bottom?**
The same orthographic side projection, mirrored. That's fine for a bilateral creature (the eyes appear on both sides, which is correct). The top and bottom stretch because they take the silhouette-edge texels. **Open question**: a reconstructed top and bottom texture (sampled from nearby pixels or generated) would improve top-down views.

**Q: Normal maps?**
Not used. The renderer shades per-vertex colour with no normal maps.

## Rigging

**Q: Rigid or blended?**
- Hard parts (head, jaw, claws) are rigid.
- Organic joints (neck on the torso side, torso and tail, tail segments, shoulders on the leg side, knees) blend linearly, 50/50 at the pivot, fading to the own limb at `radius_px`. That is the humans' rule.
- At most 3 partners, total blend ≤ 0.8, so in practice at most 2 influences per vertex.

**Q: What about severing?**
Barotrauma flags the detached limbs `IsSevered`. A blended vertex uses a neighbour's bone only if both bones have the same severed state. So a cut tail doesn't stretch back to the torso, and the torso doesn't keep a flap of tail.

## Runtime

**Q: New renderer or extend the human one?**
Extend. `CharacterModels` became `partial`, and creatures reuse its texture-batched opaque queue, lighting and draw call. Only the skinning loop is new, because creatures have a variable bone count keyed by limb id.

**Q: What happens when a model is missing or broken?**
`HasCreature` loads on first sight and caches failures. A missing or broken GLB returns false and the creature keeps its sprite path (billboards or `:3d creatures solid`). `:3d creatures sprites` turns all creature models off.

**Q: Per-species variants (Crawler_large, husks)?**
Matched by exact `SpeciesName`. Variants with their own ragdoll need their own model folder. **Open question**: falling back to the base species when the ragdoll is identical.

## Known gaps, to decide later

- Sprite deformations (the Crawler torso's breathing `inflate`) are not reproduced.
- Severed-limb and invisibility fades are not applied to models (the same limit as humans).
- A few non-manifold rim edges where a silhouette pinches to one pixel (jaw, claws, a tail segment). They're not visible in game. The fix would be a wider whisker opening or a pinch split before contouring.
- The workshop build doesn't package `Characters/Creatures` yet (`Workshop/Build-Workshop.ps1` lists only `Characters`, `Outfits`, `Headgear`, `Props`).
