# Tester feedback: to-do

Based on player feedback (2026-11-29). Each item gives the cause found in the code and a fix direction. Nothing here is implemented yet.

Priority order: 1 → 6.

## Status (2026-11-29, uncommitted)

All six are implemented and build (test launcher and Workshop variant). In-game checks so far are on the test corridor only.

1. Ladder auto-grab: setting `LadderAutoGrab`, off by default. W/S grab a ladder under the crosshair; on the ladder W/S follow camera pitch. **Not yet tested in game.**
2. Character targeting: limb cutouts padded 10 cm, plus a near-miss pick (limb centre within 30 cm of the ray, line of sight checked) that also catches bodies lying on the floor. Vanilla's own rule, confirmed by decompiling: heal reach is 1.6 m and grab reach 2.0 m, with no facing check. **Heal range left unchanged** (changing it would desync online), so that's your call. **Not yet tested in game.**
3. Signs over props: decor structures in front of a back-wall prop (by sprite depth) stand on its front face (`LiftOver`). The corridor has no such signs (log: 0 lifted). **Needs a vanilla sub with a sign over a cabinet.**
4. Tinted walls: background walls with colour alpha < 250 become `TintedGlass`: back wall opened to the sea, drawn translucent. **Not yet tested in game.**
5. Modded character textures: limbs, hair/beard and outfits whose sprite file is outside `Content/` draw from their sprites instead of the baked models, logged once per file. **Not tested with a texture mod.**
6. Aim marker: settings `AimMarker` (off by default), glow/solid, size, hue, saturation, opacity, plus per-interaction colours (usable item green, ladder yellow, character blue, out of reach red; plain surfaces use the marker hue). Drawn on the current camera ray with eased distance and colour. **Seen in game** (solid and glow), before the colour and smoothing change.

---

## 1. Ladders in first person: auto-grab on W

**Report:** In first person, pressing W at a ladder walks through it instead of climbing. Third person is easy. Climbing is still tricky once learned.

**Cause:** `GameplayAdapter.cs:606-618`. W/S only climb once attached, and attaching takes Space/Ctrl. Before that, W goes through `camera.ProjectMovement` / `camera.Strafe`, so facing a ladder walks you into the depth, through it.

- [ ] Add a setting to toggle ladder auto-grab, **off by default**. The current Space/Ctrl grab stays the default behaviour.
- [ ] When on: auto-grab when the player pushes W (or S) toward a ladder that is in reach and under the crosshair (or roughly ahead).
- [ ] Show a "can grab ladder" highlight or prompt in first person.
- [ ] Check that dismount (sideways / sprint) and platform drop still behave, offline and online.

## 2. Healing and interacting with characters

**Report:** Healing others is hard in both camera modes. The range feels too short, only the torso registers (not limbs or head), and it's worst when the target lies on the floor. Grab (G) has more range and works fine.

**Causes:**
- `ShipInterior.Pick` (`ShipInterior.cs:1089`) tests the ray against each limb's **flat 2D sprite rectangle**, upright at the character's centre depth (`EntitySprites.cs:827-833`), not against the 3D model. Small limb and head rectangles are easy to miss.
- A body lying down becomes a strip about 20–30 cm tall that is seen edge-on from above. The floor (solid surface) usually stops the ray first.
- Heal goes through vanilla `CanBeHealedBy(player, true)` (`CharacterHover.cs:101`), which is likely a facing check and maybe a shorter range than grab. In 3D the 2D facing often doesn't match where the camera looks. **Unverified:** read vanilla `CanBeHealedBy` to confirm.

- [ ] Replace the per-sprite targets with a forgiving shape: an upright box per character covering head and limbs, or a flat box on the floor when lying down. Or pick the nearest character within a small cone around the crosshair.
- [ ] Let a character hit win over the floor when the floor is only slightly closer.
- [ ] Confirm what vanilla's `CanBeHealedBy` checks. If it's facing, turn the player's 2D facing toward the target before checking, or skip facing when the 3D aim already confirms the target.
- [ ] Compare heal and grab reach. Match the heal prompt to grab's reach if vanilla's is shorter.

## 3. Signs over cabinets disappear

**Report:** Sprites placed over cabinets and circuit boxes (used to tell them apart) vanish in 3D. Some decor appearing on the opposite wall is a separate, known oddity.

**Cause (likely):** Wall decor structures (signs, labels, posters) are pinned to the back wall a few mm out (`EntitySprites.Decor.cs:39`, `DecorLift`). Cabinet models stick out from the wall and hide them. Wall *items* already get lifted in front of overlapped props (`EntitySprites.Decor.cs:490+`). Decor *structures* don't.

- [ ] The tester's sub isn't available, so reproduce on a vanilla sub (e.g. the Humpback): in the sub editor, place sign/label decor structures over a cabinet and a circuit box, in front of them in sprite depth, then check them in 3D. Save it as a test sub for the fix.
- [ ] Run the "stand in front of overlapped prop" pass for decor structures whose sprite depth is in front of the prop (place them on the prop's front face).
- [ ] Check that text never renders mirrored after the move.
- [ ] (Optional) Document why `FrontDecorPrefixes` decor (`decopanel`, `bgpanels`, `vent`, `pipes`…) also shows on the front wall.

## 4. Semi-transparent background walls as glass

**Report:** Builders use semi-transparent background walls as windows. The shuttle glass works, so they want this too.

**Cause:** Glass is a hardcoded prefab list (`ShipLayout.cs:359-372`). Other background walls become `Panel`:
- Panels draw through the alpha-tested opaque pass (`translucent: layer.Window` at `EntitySprites.Decor.cs:485`), so partial alpha is either solid or cut out.
- `ShipWallMap.ExteriorOpenings` only opens the sea for glass kinds, so the default hull plate (`ff_wall_c3`) is still drawn behind.

- [ ] Classify a background wall whose structure colour alpha is below a threshold (about 250) as a `Glass`-type layer.
- [ ] Give it an exterior opening and a translucent draw that keeps its tint and alpha.
- [ ] Make sure panels with higher sprite depth behind it still back it (same rule as stock panes).
- [ ] Test on a sub with tinted walls over hull and over other rooms (interior glass vs sea view).

## 5. Texture-replacement mods (characters)

**Report:** With a character-texture mod, characters show default clothes and no head.

**Cause:** Humans are baked `.glb` models with vanilla textures inside them (`CharacterModels.cs:180-182`). The face is chosen by shifting UVs on the *baked* head sheet with the game's `SheetIndex` (`CharacterModels.cs:370-374`). A modded sheet layout or extra faces index empty space, so the head is invisible. Modded clothing textures are ignored.

- [ ] Detect when a limb's live texture isn't the vanilla file, and render that character (or that limb) with the 2D sprite path.
- [ ] If `SheetIndex` is outside the baked head sheet, draw the head as a sprite.
- [ ] Log which characters fell back, for diagnosis.
- [ ] Consider the same check for other baked models (items, creatures) later.

## 6. First-person orientation and scale

**Report:** Hard to judge room size and interaction reach in first person. Swimming in a wreck with destroyed walls feels cramped and disorienting. The tester thinks this is mostly vanilla's interior scale.

- [ ] **Aim-point marker (optional setting):** place a sphere where the interaction ray (`ShipInterior.Pick` from `camera.PickOrigin`) actually hits, so the player sees what the cursor is really touching. Also useful for diagnosing item 2.
  - [ ] Settings: on/off, size, colour, transparency.
  - [ ] Style: solid sphere, or a small light (glow) that lights nearby surfaces.
  - [ ] Client-only: drawn and lit only on the local player's view, never sent over the network or seen by other players.
  - [ ] Decide what to show when the ray hits nothing within reach (hide, or show at max reach dimmed).
  - [ ] Optionally change its colour by target state (ready / denied / wall), reusing `TargetState`.
- [ ] Highlight interactables in reach in first person (outline or crosshair change).
- [ ] Try a wider FOV, or a slight camera pull-back while swimming.
- [ ] Consider a faint body shadow or outline so the player can tell where their body is.
- [ ] Don't rescale interiors (tied to vanilla physics).
