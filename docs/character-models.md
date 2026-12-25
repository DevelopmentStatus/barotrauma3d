# 3D character models

Humans in the 3D ship view are drawn with the low-poly per-limb models from `ModFiles/Models/Characters`. If a model is missing, the human falls back to the limb sprites described in [ship-sprites.md](ship-sprites.md).

The [Character Builder](https://developmentstatus.github.io/barotrauma3d-docs/builder/characters.html) provides untextured bounds, an editable Blender armature, and companion ZIPs for humans, wearables, cosmetics, and creatures. Run `Tools/Build-ModelReferences.py <game-directory> site/builder/references.json` to regenerate the numeric vanilla catalog from an installed game and the local model exports.

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d models'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d models off'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d models on'
```

`:3d models` reports the characters and triangles drawn in the last frame, the number of model files loaded, and any load error.

## No animation sets

Barotrauma has no keyframed character animation. `HumanoidAnimController` moves the 15 Farseer limb bodies procedurally, and the `Characters/Human/Animations/*.xml` files only tune that motion (step size, torques, cycle speed). Every frame, each bone of the model copies its limb body's draw position, rotation and facing (`Dir`). Walking, running, swimming, climbing, ragdolling, being dragged, CPR and severed limbs therefore all match the 2D game without any authored animation.

The physics joints already enforce the joint limits from `HumanDefaultRagdoll.xml`, so the renderer applies none.

## Files

These files are built in Blender. The scripts run in this order: `build_human_base`, `_hair`, `_accessories`, `_outfits`, `_headgear`, `_headgear_ref`, `build_goggles_sheet`, `build_human_rig`, then `export_human_rigged`. Each file holds the `<Sex>_Rig` skin plus the meshes of one collection, in body space with the feet at the origin.

`build_goggles_sheet.py` replaces the planter and thermal goggles that `_headgear` builds. It models them from an AI orthographic sheet in `HeadgearRef/sheets/<item>.webp`. The game sprite gives the SIDE outline and art, and it wins where the two disagree. From the sheet, only the FRONT view (top left) is used. The housing is the SIDE outline intersected with the FRONT outline and with a band that wraps the face at eye level. The strap is a thin band round the head that follows the sprite strap's height. The thermal sprite barely clears the face, so its housing is stretched forward to 6 display px (`min_depth`). Every housing is at least 92% as wide as the head (`MIN_WIDTH`). Re-run it after `_headgear`, or the plain sprite versions come back.

| File | Contents | Selected by |
|---|---|---|
| `Human_<Sex>.glb` | the 15 limb meshes | `Character.IsFemale` |
| `Hair_<Sex>.glb`, `Beard_Male.glb`, `FaceAttachment_<Sex>.glb` | one mesh per atlas tile | the head limb's wearable type and `SheetIndex` |
| `Outfits/Outfit_<item>_<Sex>.glb` | one mesh per limb the outfit covers, plus glass | the worn item's identifier |
| `Headgear/Headgear_<item>_<Sex>.glb` | the head piece, plus glass | the worn item's identifier |

### Bag-slot gear

The outfit pass skips Bag-slot items, because a pouch or pack can't be re-traced from a limb sprite. `build_human_bags.py` models three of them by hand: `toolbelt`, `backpack`, and `bandolier` (the security vest). It writes them to the same `Outfits/Outfit_<item>_<Sex>.glb` files, so the game swaps them in when the item is equipped with no runtime changes.

```powershell
python ModFiles/Models/Characters/build_bag_textures.py
& 'C:\Program Files\Blender Foundation\Blender 5.2\blender.exe' -b ModFiles/Models/Characters/HumanBase.blend --factory-startup --python-exit-code 1 --python ModFiles/Models/Characters/build_human_bags.py -- --export --save
```

- **Textures.** `build_bag_textures.py` crops each worn sprite into `Textures/Bag_<item>.png`. It bleeds the nearest opaque colour into the transparent pixels and adds a 16 px webbing strip below the crop for belts and straps.
- **Fit.** The pieces sit where the game draws the sprite: on the torso sprite centre, at 1 sprite px = 1 body-sheet px. They are fitted over clothing, not bare skin, because outfits stand 2–9 cm off the body. Each ray takes the 80th-percentile surface across the Torso and Waist pieces of every outfit except the exosuits and the mudraptor shell, then adds 6 mm. Over thin clothes, pieces stand off a little.
- **Toolbelt** (636 triangles): a belt on the hips with a buckle, a big pouch on each hip and a small pouch in front of and behind each. It is skinned to Waist, so it follows the pelvis.
- **Backpack** (1,268 triangles): a rounded pack conformed to the back, with a carry handle and two shoulder straps that come back under the arms. It is skinned to Torso.
- **Bandolier** (2,056 triangles): the vest the sprite shows. It has a full wrap over the belly, front and back panels up to the chest, shoulder straps, and three rows of pouches across the front. It is skinned to Torso.
- **Not handled.** Exosuits can cover the pieces. Guns and the riot shield in the Bag slot are drawn as [slung items](#slung-items) instead.
- **Checked** in the Humpback sandbox, in third person (`enablecheats`, `spawnitem <item> inventory`, `:3d lighting equip <item> Bag`, `:3d view third`). The test helper can't move an item out of the Bag slot, so restart the sandbox to test the next one.

Skin joints are named after the ragdoll limbs: Torso, Head, Waist, Left/RightArm, Forearm, Hand, Thigh, Leg and Foot. Each mesh node's extras carry the limb (`rig_limb`) and the wearable flags (`hide_limb`, `hides_head`, `hide_other_wearables`, `hide_wearable_types`). The body meshes also carry `sprite_centre_px`, `pivot_px` and `px_to_m`.

### Rig

- Bone heads sit on the joint pivots.
- Every piece has weight 1 on its own limb's bone.
- The arm chains are drawn 3 cm further out than in the .glb files (`ArmSpread` in `CharacterModels.cs`), so the upper arms clip less into the torso. The shift is applied to the bone matrices, so the body, clothes and headgear all follow it, and to the IK shoulders. The models themselves are unchanged.
- Near the joints, vertices are blended linearly with the neighbouring bone, 50/50 at the joint itself. The blend applies at the elbow and knee on both sides, and at the hip and shoulder on the limb side only.
- Head, hands and feet are rigid.
- `check_human_rig.py` verifies the bones and weights, and renders the joints at their XML limits.
- A modded body may add extra bones under any of the 15 limb bones (`Rendering/CharacterModels.Rig.cs`). They take slots after the limb bones and follow their nearest limb ancestor in their exported pose, after arm IK and the head turn. A mesh whose `rig_limb` is an extra bone is hidden, culled and drawn in the foreground with that ancestor's limb. Outfits, headgear and cosmetics map their joints to the body's by name; a joint the body lacks takes its nearest ancestor's slot. Drivers set per bone (`b3d_driver`) can move them:
  - `spring` swings;
  - `look` turns toward `CharacterRequest.LookTarget`;
  - `grip`, `blink` and `talk` blend to named poses from the GLB's animations. They use the hand IK targets, a blink timer, and `CharacterRequest.Talking` (a speech bubble).
  - State clips (`b3d_<state>` animations) set the base pose of the bones they key, chosen from `CharacterRequest.States` with the stride from `CharacterRequest.Cycle`.

  See [custom-rigs.md](custom-rigs.md); [`Extras/Examples/FingeredHuman`](../Extras/Examples/FingeredHuman) is a working example.
- A primitive that uses a slot past the palette's last one (59) is remapped when uploaded. Its triangles are split into chunks of at most 59 bones, each with its own palette cut from the character's full bone list. `:3d models` reports the extra bones, remapped primitives and extra palettes per frame.

## Pose formula

Model space (glTF) is +X forward, +Y up and +Z on the character's right. Game space is the 2D X/Y plane with +Z towards the 2D viewer. For each limb body (position `P` in submarine-local metres, rotation `Î¸`, facing `Dir`):

```
bone = T(-centre.xy) Â· S(k) Â· (Dir < 0 ? Ry(180Â°) : I) Â· Rz(Î¸) Â· T(P.x, P.y, depth)
```

- `centre` is the limb's sprite origin (the body centre) in model space: the bone head plus `(sprite_centre_px - pivot_px) Â· px_to_m`.
- `k` converts model metres to game metres: `Limb.Scale Â· TextureScale / Params.Scale / 100 / px_to_m`, taken from the torso.
- Turning around is a real 180Â° yaw instead of a mirror, so the near and far limbs swap.
- Vertices are skinned on the GPU with up to four weights (`Shaders/Skinned.hlsl`, `Rendering/CharacterModels.Gpu.cs`). Each primitive is uploaded once in its bind pose; each frame sends one 60-slot bone palette per character. `:3d skinning cpu` switches back to the per-vertex CPU path for comparison, and the CPU path is also used if the effect fails to build or a rig has more than 59 limbs. `:3d models` reports the skinning mode, draw calls and CPU time. Severed limbs, glass, first-person arms and large swarms were confirmed in game on the GPU path.
- The models are drawn with the sprite cut-out effect and lit by the ship lightmap sampled at each bone, with a small directional shade. Glass (`BLEND` materials) is drawn last, back to front.

## First person

- The local player's Head bone pieces are hidden: head, hair, beard, headgear, face accessories and glass.
- The rest of the body is drawn, so looking down shows the torso, legs and arms.
- The local body follows the camera's sideways depth offset (`:3d depth`, strafing, hatch alignment), so they always stay under the view.
- The local body turns to the visual body yaw from `BodyYaw` (see [first-person-camera.md](first-person-camera.md)). It turns around the head, starting from the ragdoll's facing (`Dir`). Standing, it stays put until the view passes Â±60Â°, then it is dragged along at the edge. While moving, it eases to the view, so walking motion plays in the direction the player is looking.
- In third person (F7), the head, hair, beard, headgear and glass are drawn as well.
- The camera sits at the eyes: 0.09 m in front of the head centre along the view yaw and 0.03 m up. Looking down pushes it up to 0.15 m further out, so the body below comes into view instead of filling the screen. `FirstPersonCamera.Head` is still the head centre.

## Held items

Items in a modelled human's hands are solid meshes, and the arms reach for them with IK (`Rendering/EntitySprites.Held.cs`, `Rendering/ItemMesh.cs`). The game still aims and fires in 2D; this is only the picture.

The [item model creation guide](item-model-creation.md) records the Hunyuan3D and Blender workflow used to build the hull repair tool pilot.

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d hold'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d hold off'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d hold on'
```

`:3d hold` lists each posed item with its profile, placement, hands, aim and recoil state. `:3d hold off` returns to camera-facing sprites.

Test helpers pose the local player as if a key were held: `:3d hold aim on|off` (aiming down the sights), `:3d hold use on|off` (consumables, strumming), `:3d hold fire` (one recoil kick), `:3d hold swing` (one melee swing), and `:3d hold game on|off`, which poses the local player with the other-character path. That path is otherwise hard to see, because AI crew put their items away as soon as control passes to them. Spawning items needs `enablecheats` (it disables achievements for that session); `:3d lighting equip <item> RightHand,LeftHand` puts a two-handed item in both hands, and `:3d lighting equip batterycell flashlight` loads a flashlight.

- **Mesh.** Held items such as guitars, guns, and the tools with archived custom models use the stock sprite's cut-out front and back with extruded edges. The mesh uses five stacked slices if the texture format prevents alpha readback. Those tools also use the sprite mesh when dropped. Other items can use a textured GLB at `ModFiles/Models/Items/<identifier>/<identifier>.glb`, fitted to the stock sprite's bounds and pivot. Decorative layers and contained items such as magazines and batteries are omitted from held meshes. `:3d hold` reports the active mesh source.
- **Profile.** Each item gets a profile from its components and tags: Scooter (`Propulsion`), Instrument (tag `instrument`), Pistol or Rifle (`RangedWeapon`, one- or two-handed slots), Tool (`RepairTool`), Melee (`MeleeWeapon`), Flashlight (`LightComponent`), Consumable (tags `medical`, `chem`, `food`, `drink`, `syringe`, `pill`; these win over a melee component, which medical items have so they can be used on others), or Generic. The hold positions keep the grip inside the bottom of the 65Â° first-person view.
- **Hands.** The `<Holdable>` handles place the hands: the right hand on `handle1`, the left hand on `handle2`. Two-bone IK keeps each shoulder on the torso, bends the elbow down and outward, and puts the palm (the centre of the hand mesh) on the handle. While the local player aims a one-handed pistol with the other hand free, that hand cups the gripping hand. While climbing, the arms stay on the ladder and items keep the game's placement.
- **Other characters.** The item keeps the game's own 2D position and angle, so hold and aim positions, hold angles and melee swings match vanilla. It is lifted into 3D on the holding hand's side, 0.17 m out (0.07 m for two-handed items).
- **Local player (view model).** The grip sits at a fixed offset from the eye along the view: low and to the right at the hip, or centred under the crosshair while aiming down the sights (the item's top 3.5 cm below the eye). The offset is mirrored for an item in the left hand only. It lags the view slightly, bobs with walking, kicks back and up when a gun fires (its reload timer restarts), and swings down when a melee weapon hits. Consumables rise to the mouth while Use is held. Instruments sit across the chest with the neck up to the left, and the right hand strums while Use is held. Scooters are held in front with both hands. In third person, the same poses are placed in front of the head.
- **Foreground.** In first person, the posed arms and items are drawn after the scene and the water, with the depth buffer cleared, so they never sink into a wall.
- **Body turn.** While the local player holds a posed item, the standing body follows the view within Â±15Â° instead of Â±60Â°, including in third person, so the arms stay in reach.
- **Slung items.** <a id="slung-items"></a>A holdable item worn on the torso with no outfit model, such as a gun or the riot shield in the Bag slot, is drawn with its held mesh instead of the flat worn sprite (`Rendering/EntitySprites.Slung.cs`). The mesh is placed the way the game places the worn sprite: its origin on the torso centre, turned by the torso rotation plus the wearable's rotation, and mirrored with the facing. Items longer than they are tall, like guns, lie flat across the back on a 30° diagonal from the spine, centred on it, with the muzzle keeping the game's up or down. The rest, like the riot shield, keep the game's angle but are drawn at 70% size and 8 cm lower, so they stay below the head. The game's full size rose above it. Both are then pushed back until they clear the back of typical clothing (0.17 m from the torso centre). `:3d hold` lists them as "slung on the back", and `:3d hold off` returns them to sprites. The riot shield hangs upside down, as it does in 2D.
- **See-through parts.** An item GLB may use BLEND with partly transparent texels. When it loads, each triangle whose texel at its UV centre has alpha below 250 is sorted last (`ItemMesh.GlassFrom`). Those triangles are drawn with the visor glass, blended back to front, and the rest stay solid. Glass writes no depth, so in the ship view the characters' glass is drawn after the 3D props and end windows (`EntitySprites.DeferGlass`, `DrawGlass`). Otherwise a wall fixture or console behind it would paint over it. The riot shield's panel is 45% opaque and its frame and grip are solid. In the first-person foreground the whole item is drawn solid.
- **Lights.** A flashlight, gun or scooter light shines from the item's muzzle (`barrelpos`) or front tip along the item, using the pose from the previous frame. For the local player that is the view model, so the beam follows the view with the same slight lag.

## Severed limbs and prosthetics (Barotrauma 1.15)

- **Severed limbs.** Since 1.15 arms and legs can come off a living character. A severed human limb (`Limb.IsSevered`) leaves the skinned body: its bone gets no pose, so neighbouring vertices fall back to their own limb instead of stretching to where it fell, and its body, outfit and cosmetic meshes are not drawn. The fallen limb is drawn in 3D by a second model request (`severedRequest` in `Rendering/EntitySprites.cs`) that poses only the severed bones, with the character's skin, outfit and cosmetics, so it lies where the ragdoll piece landed. It keeps the 3D depth the character had when the limb came off (`severedDepths`), so it stays put while the character moves in depth. It disappears when vanilla's severed fade ends; the fade itself is not applied.
- **Prosthetics.** A prosthetic hides the limbs it replaces (`Limb.HiddenByProsthesis`) and is worn on them as a wearable. Those limbs stay posed but are flagged in `CharacterRequest.ReplacedLimbs`, so no skin, clothing or cosmetic mesh is drawn on them. The prosthetics are 3D models (`Outfits/Outfit_<id>_<Sex>.glb`, built by `build_human_prosthetics.py` from the stock wearable sprites): round parts (sleeves, the horn, the hook's cuff, the peg leg) are turned on a lathe from the sprite rows, and the hand, the hook and the foot are their sprite silhouettes extruded to the limb's thickness. Both sides are in one file; every piece carries the extra `prosthetic=1`, and the renderer draws such a piece only on a limb in `ReplacedLimbs`, while every other mesh is drawn only on limbs not in it. On a game without the field (before 1.15) the binding reads false. To test: `enablecheats`, `severlimb /me RightArm RightForearm`, `spawnitem prostheticbasicarm inventory`, then `:3d prosthetic` moves the carried prosthetic into the prosthetic slots (`Rendering/EntitySprites.Prosthetic.cs`). Confirmed in the sandbox: the forearm and hand show only the prosthetic, with no skin or sleeve.

## Limits

- A moustache or any other wearable without a model keeps its sprite quad.
- The planter goggles have no model yet and keep their sprite.
- Opacity fades (severing, invisibility) are not applied to the models.

## Creatures

Non-human creatures with a model in `ModFiles/Models/Characters/Creatures/<Species>/<Species>.glb` are skinned from their ragdoll the same way as humans (`Rendering/CharacterModels.Creatures.cs`). The pilot is the Crawler. Creatures without a model keep the sprite path (`:3d creatures solid|billboard`). The full process, decisions and per-monster notes are in [monster-gen](monster-gen/README.md).

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d creatures'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d creatures sprites'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d creatures models'
```

- **Extra bones** (joints without an `L<id>_` name) follow their nearest limb ancestor in their exported pose, after the tail spring, and share its severed state. Rigs with more joints than one palette no longer fall back to the CPU path; they are remapped into chunks like the humans.
- **Bones** are keyed by the ragdoll XML limb id, named `L<id>_<Name>`, because creature limb types repeat (the Crawler has two `RightThigh`, `RightLeg` and `RightFoot`). Mesh extras carry `limb_id`, `centre_m` (body centre in model space), `px_to_m`, `sprite_centre_px` and `pivot_px`.
- **Pose formula** is the human one. `k` comes from the live limb scale, so scaled variants work.
- **Severing**: a blended vertex ignores any bone whose `IsSevered` state differs from its own limb's, so a severed limb never drags its old neighbour along.
- Hidden limbs (attack helpers) have no mesh.
- **Levels of detail**: `creature_lods.py` decimates the saved `.blend` (the full build-budget mesh, which is not shipped) into the shipped `<Species>.glb` (20 % of the triangles, with the atlas) and `<Species>_LOD3.glb` (8 %, same rig, no images, drawn with the base atlas). Non-manifold fin edges are split first so the collapse can reach its target. A level is picked from the creature's projected radius on screen (LOD1 below 160 px, LOD2 below 70, LOD3 below 30, with hysteresis); a level without a file is covered by the next finer one, so the built-in creatures draw the base model down to 30 px and LOD3 below that. A mod may still ship `_LOD1.glb` / `_LOD2.glb`. `:3d lod on|off` switches it; `:3d lod` reports how many creatures used each level. Culled creatures are skipped entirely (`:3d cull`).

### Pipeline

`Creatures/Build-Creature.ps1 <Species>` runs, in order:

| Step | Script | Output |
|---|---|---|
| extract | `creature_extract.py` (Python) | `<species>_manifest.json`, `references/segments/*.png`, `references/assembled_side.png`, `references/contact_sheet.png`, `textures/<species>_albedo.png` (colour bled into transparent pixels) |
| geometry | `creature_geometry.py` (OpenCV/SciPy) | `work/geometry.json`, `references/depth_maps.png` |
| build | `creature_build.py` (Blender 5.2) | `<Species>.glb`, `<species>.blend`, `work/build_report.json` |
| render | `creature_render.py` (Blender) | `validation/*.png` |
| metrics | `creature_metrics.py` (Python) | `validation/report.json`, `silhouette_overlay.png`, `texture_diff.png` |

- An XML joint anchor is `anchor / TextureScale` atlas pixels from the sprite origin; sprites are drawn at `Params.Scale Â· JointScale Â· TextureScale` with the body rotation (sprite orientation only steers AI). The rest pose is every body at angle 0.
- Each limb is a closed volume: the silhouette is traced and simplified (RDP), sampled, triangulated with a constrained Delaunay, then lifted into a front and a back sheet that share the rim. Depth is a lofted ellipse across the limb's longitudinal axis, over the silhouette with spines opened away; spines, teeth and fins get a rounded thickness proportional to their 2D width. Where a neighbour is drawn in front in 2D, the limb is tucked slightly under it so the sprite layering holds.
- UVs are the sprite projected orthographically, mirrored on the far side.
- Weights: 1 on the own limb, linear 50/50 blending at organic joints (tail, neck, shoulders, knees); head, jaw and claws are rigid. Quadric decimation to 9000 triangles.
- `anatomy_profile.json` holds everything inferred per species (width ratios, leg lateral offsets, blending radii), kept apart from the code.

### Crawler validation

Neutral side-view silhouette IoU 0.983 against the assembled sprites (target 0.95), bounding box within 2 px, GLB joint heads match the XML pivots to 0.0001 px, at most 2 weights per vertex, 8982 triangles. In the test sandbox two spawned Crawlers drew with the model.

### Limits

- Body width, leg spacing and everything off the side view are inferred.
- Top and bottom surfaces reuse the side texture, so they stretch.
- There is no separate mouth-interior mesh.
- The jaw, both claws and one tail segment have a few non-manifold rim edges where the silhouette pinches.
- Sprite deformations (the torso's breathing inflate) and severed-limb fades are not applied.
- The workshop build does not package `Characters/Creatures` yet.

## Far characters keep full physics

Vanilla switches an AI character to simple physics once it is more than `SimplePhysicsDistanceOffscreen` (5 m for humans) off the 2D camera's screen: only its collider moves, and every limb body is disabled. The 3D view sees far past that screen, and a limb without a body has no pose, so crew used to vanish about 25 m down a corridor. `FarCharacterPhysics` patches the `Ragdoll.SimplePhysicsEnabled` setter so a character within the character render distance of the 3D camera stays on full physics. Creatures outside the hulls get this only within 60 m, so large swarms keep vanilla's cheaper physics. The patch applies only while the 3D view is drawing.

`:3d characters` lists every character the last frame scanned, its distance, and whether it was drawn, culled or skipped (disabled by the game, `InvisibleTimer`, another submarine, past the render distance, or no posed limbs). `:3d characters physics off` restores vanilla's rule for comparison.

