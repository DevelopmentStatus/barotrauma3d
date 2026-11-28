# Crawler

Pilot species for the monster pipeline. Status: done and drawn in game.

| | |
|---|---|
| Species name | `Crawler` |
| Game files | `Content/Characters/Crawler/Crawler.xml`, `Ragdolls/CrawlerDefaultRagdoll.xml`, `crawler.png` (512 × 512) |
| Ragdoll scales | `texturescale` 0.5, `jointscale` 0.65, `limbscale` 0.65, `mainlimb` Torso |
| Model | `ModFiles/Models/Characters/Creatures/Crawler/Crawler.glb` (653 KB, texture embedded) |
| Size | 922 × 534 atlas px assembled, about 3.0 m × 1.7 m in game (`px_to_m` 0.00325) |
| Rigged limbs | 15 (3 hidden attack helpers skipped) |
| Triangles | 30,031 → 8,982 after decimation |
| Build | `.\ModFiles\Models\Characters\Creatures\Build-Creature.ps1 Crawler` |

![Three-quarter view](../../../ModFiles/Models/Characters/Creatures/Crawler/validation/view_three_quarter.png)

## Anatomy read from the sprites

An arthropod-like quadruped-swimmer:
- a heavy skull with four eyes in a row and an upper row of teeth;
- a separate lower jaw with long teeth;
- a deep torso with a dorsal spine ridge;
- a six-segment tapering tail ending in a fin;
- two legs (shoulder, upper leg, paddle-like claw), one each side.

The far leg reuses the near leg's sprites (same source rects) at sprite depth 0.5, behind the body.

![Contact sheet](../../../ModFiles/Models/Characters/Creatures/Crawler/references/contact_sheet.png)

## Limbs

| Id | Bone | XML type / name | Parent (joint) | Sprite depth | Role | Width ratio | z px | Rigid | Tris |
|---|---|---|---|---|---|---|---|---|---|
| 1 | L1_Torso | Torso / Torso | root | 0.20 | torso | 0.66 → 0.78 → 0.72 | 0 | | 1836 |
| 0 | L0_Head | Head / Head | 1 (Joint 0 - 1) | 0.10 | head | 0.62 → 0.9 → 0.82 → 0.55 | 0 | yes | 1008 |
| 8 | L8_Jaw | Jaw / Jaw | 0 (Joint 0 - 8) | 0.11 | lower jaw | 0.7 → 0.5 | 0 | yes | 446 |
| 2 | L2_Limb2 | Tail / Limb 2 | 1 (Joint 1 - 2) | 0.21 | tail 1 | 0.68 | 0 | | 1074 |
| 3 | L3_Limb3 | Tail / Limb 3 | 2 | 0.22 | tail 2 | 0.64 | 0 | | 864 |
| 4 | L4_Limb4 | Tail / Limb 4 | 3 | 0.023 | tail 3 | 0.60 | 0 | | 530 |
| 5 | L5_Limb5 | Tail / Limb 5 | 4 | 0.24 | tail 4 | 0.56 | 0 | | 275 |
| 6 | L6_Limb6 | Tail / Limb 6 | 5 | 0.025 | tail 5 | 0.52 | 0 | | 208 |
| 7 | L7_Limb7 | Tail / Limb 7 | 6 | 0.26 | tail fin | 0.25 → 0.4 → 0.5 | 0 | | 202 |
| 9 | L9_Limb9 | RightThigh / Limb 9 | 1 (Joint 1 - 9) | 0.11 | near shoulder | 0.75 | +46 | | 486 |
| 10 | L10_RightArm | RightLeg / RightArm | 9 | 0.05 | near upper leg | 0.80 | +58 | | 340 |
| 15 | L15_RightClaw | RightFoot / RightClaw | 10 | 0.0 | near claw | 0.32 | +62 | yes | 445 |
| 13 | L13_Limb13 | RightThigh / Limb 13 | 1 (Joint 1 - 13) | 0.5 | far shoulder | 0.75 | −46 | | 486 |
| 12 | L12_LeftArm | RightLeg / LeftArm | 13 | 0.5 | far upper leg | 0.80 | −58 | | 340 |
| 11 | L11_LeftClaw | RightFoot / LeftClaw | 12 | 0.5 | far claw | 0.32 | −62 | yes | 445 |
| 14, 16, 17 | none | None / Jump Attack, Water Attack C, Structure Attack | welded to head | n/a | hidden attack helpers | n/a | n/a | n/a | none |

Other settings: `axis_deg: 0` on the head, jaw, torso and tail. `open_px` is 9 on the torso and front tail (wide spines), down to 3–4 on claws and fin. `thin_k` is 0.55 on the spined body (thin spines), 0.6 on the jaw (teeth), 0.45 on claws and fin. Joint blending is in [Rigging](../04-rigging.md#crawler-joint-table).

## Notable decisions for this species

- **Repeated types.** Two `RightThigh`, two `RightLeg` and two `RightFoot` limbs, with misleading names (`LeftArm`, `LeftClaw` on the far chain). This drove the id-based bone naming used for every species.
- **Alternating tail draw order.** Tail 3 and tail 5 have sprite depth 0.023 and 0.025, in front of everything else, while tail 2, 4 and 6 sit behind. The layer tuck reproduces this so the overlaps look the same as in 2D.
- **Body width** is guessed at about 0.7 of height, a moderately compressed body. The skull is rounder (up to 0.9), the fin flat.
- **Leg spacing**: the shoulders sit at ±46 px (about ±15 cm), inside the torso's ±75 px half-width, so the shoulder bulges out of the flank. Upper legs and claws splay a little further.
- **Head and jaw** are rigid with a hard hinge. There's no mouth-interior mesh.
- The **Watcher gaze light** on the head (a conditional light source) is not modelled; it stays off unless the gaze status is active.
- **Breathing**: the torso's `inflate` sprite deformation is not reproduced.

## Validation (2026-11-24)

| Metric | Value |
|---|---|
| Side-view IoU | **0.983** (target 0.95) |
| Bounding box diff (l, t, r, b) | 0, 0, −1, −2 px |
| Sprite-only / model-only px | 1,712 / 237 of 116,684 |
| Anchor error (GLB vs XML) | 0.0001 px max |
| Texture mean abs error | 11.5 / 255; 87.7 % of pixels within 24 |
| Max influences / unnormalised | 2 / 0 |
| Non-manifold edges | L5 3, L8 8, L11 3, L15 3 (silhouette pinches, not visible) |
| In game | Two spawned Crawlers drawn with the model in the Humpback sandbox; developer confirmed it looks right |

Not yet exercised separately: severing a limb in game, the exterior view.

| Side (flat texture) | Silhouette overlay |
|---|---|
| ![](../../../ModFiles/Models/Characters/Creatures/Crawler/validation/side_flat.png) | ![](../../../ModFiles/Models/Characters/Creatures/Crawler/validation/silhouette_overlay.png) |

| Lower joint limits | Upper joint limits (3/4) | Exploded |
|---|---|---|
| ![](../../../ModFiles/Models/Characters/Creatures/Crawler/validation/limits_lower.png) | ![](../../../ModFiles/Models/Characters/Creatures/Crawler/validation/limits_upper_3q.png) | ![](../../../ModFiles/Models/Characters/Creatures/Crawler/validation/exploded.png) |

## Build history

1. First depth fields had column streaks, and PCA axes were diagonal on the torso and jaw. Fixed with cross-section smoothing and `axis_deg: 0`.
2. The first textured side view showed seams where tail segments poked through the torso. Fixed with the layer tuck.
3. Final build: IoU 0.983, then the in-game check.

## Open issues

- Top and bottom texture stretch (side projection).
- The non-manifold pinch edges listed above.
- Variants (`Crawler_large`, `Crawlerhusk`, broodmother) have no model. Check whether they share this ragdoll before reusing it.
- Not packaged by the workshop build yet.
