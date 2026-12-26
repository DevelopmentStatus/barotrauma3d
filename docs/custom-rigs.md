# Custom rigs

Status: all six phases are implemented: extra bones, springs, pose drivers, state clips, the Studio tool and an example mod. What was checked, and what wasn't, is listed under [Phases](#phases).

**Example.** [`Extras/Examples/FingeredHuman`](../Extras/Examples/FingeredHuman) is a ready-made mod that gives both human bodies 15 finger bones per hand that close around held items. Its `Build-Example.ps1` builds it with the Studio tool in headless Blender, in the same steps as by hand. Run `Extras\Examples\FingeredHuman\Build-Example.ps1 -Install` to build it, zip it and copy it to LocalMods.

Goal: let a mod ship a human or creature body whose armature has more bones than the ragdoll, for example fingers, eyes, a jaw, ears, tails and cloth strands. Each extra bone can be driven in any of four ways, and the modder picks per bone in Blender.

## How it works today

- **Humans.** The renderer knows 15 bone names (`BoneNames` in `Rendering/CharacterModels.cs`). Each one copies its ragdoll limb every frame. A GLB joint with any other name maps to `-1`, which means the GPU's `UnmappedBone` slot. Its vertices then fall back to the mesh's main bone, so an extra bone is silently rigid with its limb.
- **Creatures.** Joints index the palette directly. A joint that isn't `L<id>_<Name>` has no limb, stays unposed (palette group `-1`), and follows the main bone the same way.
- **Hierarchy.** `GlbModel` reads parent links only for prop nodes, not for skin joints. Bone rest offsets relative to a parent are not available yet.
- **Bone limit.** `SkinnedModelEffect.MaxBones = 60`, and slot 59 is the unmapped slot. This is a 9_3 constant-buffer limit, with 4 `float4` per bone.
- **Secondary motion.** A spring solver already exists (`CharacterModels.BoneSpring.cs`). It is wired only to the Mudraptor tail fixture, behind `BAROTRAUMA3D_BONE_SPRING_FIXTURE=1`.
- **Clips.** Studio already authors keyframed item motion (`studio_motion.py` → `ItemMotionProfile`). Characters have no clips.

## Rules for a custom rig

1. **Driven bones keep the stock names.** The 15 human limb bones, or creature `L<id>_<Name>` bones, are still posed from the ragdoll, exactly as now. Gameplay, physics and netcode don't change, because this is a client-side visual only.
2. **Extra bones** are any other joints in the skin. Each must have a parent chain that reaches a driven bone, for example `RightHand → R_Index1 → R_Index2 → R_Index3`.
3. **Mods replace the body by file.** The same lookup as today applies: `Barotrauma3D/Models/Characters/Human_Male.glb` or `Creatures/<Species>/<Species>.glb`. Outfits and cosmetics may weight to extra bones too. If the body lacks a bone they use, that weight falls back to the nearest driven ancestor.

## Driver per extra bone

Set it as a **bone** custom property in Blender (Bone tab, Custom Properties). The glTF exporter writes these as joint-node extras; it ignores pose-bone custom properties.

| `b3d_driver` | What moves the bone | Extra properties |
|---|---|---|
| `static` (default) | Follows its parent at the rest pose from Blender. | — |
| `look` | Turns its head→tail direction toward where the character looks (local player: the view; others: their cursor), within a cone. Eyes, head lamps. | `b3d_cone` |
| `blink` | Blends to its blink pose and back on a random timer. Eyelids. | `b3d_pose`, `b3d_interval` |
| `grip` | Blends to its grip pose while its hand holds an item. Fingers. | `b3d_pose`, `b3d_hand` |
| `talk` | Opens and closes irregularly while the character has a chat speech bubble. Jaw, mouth. | `b3d_pose` |
| `spring` | Lags behind and swings around its exported pose. Tails, antennae, hair strands, cloth. See [Spring bones](#spring-bones). | `b3d_stiffness`, `b3d_damping`, `b3d_gravity`, `b3d_max_angle` |
| `clip` | Optional label: any extra bone a state clip keys plays it. | see [Clips](#clips) |

See [Pose drivers](#pose-drivers) for the properties and how to make the poses.

### Clips

State clips are Blender actions in the body GLB named `b3d_<state>`. They move extra bones while the game is in that state (`ReadClips`, `PoseClips` in `Rendering/CharacterModels.Rig.cs`).

| Clip | Plays while | Timing |
|---|---|---|
| `b3d_dead` | the character is dead | once, then holds the last key |
| `b3d_ragdoll` | unconscious or ragdolled | once, then holds the last key |
| `b3d_climb` | on a ladder | loops on the clock |
| `b3d_swim` | in water | one loop per stride |
| `b3d_use` | using or firing a held item | loops on the clock |
| `b3d_aim` | aiming a held item | loops on the clock |
| `b3d_run` | moving fast | one loop per stride |
| `b3d_walk` | moving | one loop per stride |
| `b3d_hold` | holding an item | loops on the clock |
| `b3d_idle` | always (the fallback) | loops on the clock |

- **Which one plays.** Several states can hold at once. The first in the table that the rig has a clip for plays. A state without its own clip falls back to the state it implies: run → walk, dead → ragdoll, aim or use → hold, and anything → idle. A rig with none of them keeps its exported pose.
- **Stride.** Walk, run and swim clips play one loop per stride (two steps), following the game's leg cycle (`WalkPos`). They run forward whichever way the character faces, and stand still when the legs do.
- **Cross-fades.** A change of clip cross-fades over 0.2 s.
- **Extra bones only.** Keys on the 15 limb bones (or a creature's `L<id>_` bones) are ignored and logged, because the ragdoll owns those. A clip that keys no extra bones is ignored.
- **Keys.** Linear and step keys play as exported. Bezier keys (`CUBICSPLINE`) play their key values, blended linearly between keys.
- **Order of application.** The clip pose comes first. Named poses (`grip`, `blink`, `talk`) then blend from the clip pose, moving only the parts they keyed. Then `look`, then `spring`. So a clipped tail can still swing, and a clipped jaw still talks.
- **Export.** In the glTF exporter, turn **Animation** on, set mode to **Actions**, and turn **Always Sample Animations** off (`export_force_sampling=False`). Then each action carries only the bones it keys.

  With sampling on, every action keys every bone, and unkeyed bones come out at their unposed rest. The game spots this because the clip keys limb bones too. It then treats tracks that only hold a bone's unposed rest as unkeyed, and logs a warning. A bone deliberately keyed at its unposed rest is lost in that case, so export without sampling.

Test commands:
- `:3d clips` reports each character's clip, its time, any fade and the largest turn it gives a bone.
- `:3d clips on|off` toggles clips.
- `:3d clips force <state>|none` makes every rig play that state's clip, or the clip it falls back to.
- `:3d walk left|right|up <seconds>` holds a direction, for checking walk clips (`up` climbs a ladder in view with `LadderAutoGrab` on). Single-player rounds pause while the debug console is open, which it does on its own after some startup errors; `:3d console close` closes it.

## Rendering past 59 bones

- At load, each mesh primitive gets the set of palette bones its vertices use. A primitive that fits stays as one draw with one palette, as now.
- A primitive with more than 58 distinct bones (plus the unmapped slot) is split by triangle into chunks of at most 58 bones each. Each chunk gets a local slot map and its own palette upload. The split is done once at load.
- Each character keeps one full bone array. Per chunk, the renderer copies the needed bones into the palette.
- The CPU skinning fallback needs no limit; today it is capped only because the GPU palette is reused.
- `:3d models` reports rig bone count, extra bones, chunks and palette uploads per frame.

## Spring bones

Set the properties as **bone** custom properties: Bone tab, Custom Properties. The glTF exporter writes those as joint extras. It ignores pose-bone custom properties.

| Property | Default | Range | Meaning |
|---|---|---|---|
| `b3d_driver` | — | `spring` | Turns the bone into a spring. Without it, or with `static`, the bone holds its exported pose. |
| `b3d_stiffness` | 3 | 0.2–10 | How fast the bone swings back, in swings per second (Hz). Low values are floppy; high values are stiff. |
| `b3d_damping` | 0.4 | 0.05–2 | How quickly the swinging dies down. Below 1 it overshoots and wobbles; 1 settles without overshooting. |
| `b3d_gravity` | 0 | −2–2 | Droop, as a share of real gravity (game down). Negative values float upward. |
| `b3d_max_angle` | 60 | 1–180 | Furthest the bone may swing from its pose, in degrees. |

Values outside the range are clamped, and the game log says so. An unknown `b3d_driver` is logged, and that bone holds its pose.

How it works (`Rendering/CharacterModels.Rig.cs`):
- **Tip spring.** Each spring bone has a tip: the head of its first child joint or, for the last bone in a chain, one more segment along the parent→bone direction. The tip is a damped spring toward where the pose puts it, plus gravity, and it stays at the bone's length from the head. The bone then turns to point at the tip.
- **Chains.** Extra bones are posed parent first, so a child hangs from its swung parent. A chain of spring bones whips like a tail.
- **Steps.** The tip steps at 60 Hz or finer, on a steady wall clock. The sandbox's `Timing.TotalTimeUnpaused` stood still during a round, so it can't drive this.
- **Restarts.** Springs restart at rest after a gap of more than 0.25 s (a pause, or a character out of view). A target that jumps more than 0.6 m in one frame snaps its spring (teleports, or a flip of facing on a long tail).
- **Per character.** State is kept per character. A severed limb's copy holds its pose.
- **Checks.** `:3d springs on|off` toggles springs for comparison. `:3d springs` reports the characters with springs and the largest current swing. `:3d models` lists spring counts per rig.

The Mudraptor tail experiment (`CharacterModels.BoneSpring.cs`, `BAROTRAUMA3D_BONE_SPRING_FIXTURE=1`) is a separate thing and is left as it was. It springs a stock limb bone about one axis, while these springs act on extra bones only.

## Pose drivers

`look`, `blink`, `grip` and `talk` (`Rendering/CharacterModels.Rig.cs`).

**Named poses.** `blink`, `grip` and `talk` blend from the exported pose to a named pose: a Blender action exported as a glTF animation.
- The defaults are `b3d_blink`, `b3d_grip` and `b3d_talk`. `b3d_pose` on the bone picks another action.
- To make one: pose the bones, key them on frame 1 in a new action with that name, and keep the action (fake user). Export with **Animation** on, mode **Actions**, and **Always Sample Animations** off (see [Clips](#clips)).
- Only the first key counts. Unkeyed properties keep the exported pose.
- The blend is per bone, in the bone's local space (translation, rotation and scale), so a pose works whatever the limbs are doing.
- A bone whose pose is missing is logged and holds its exported pose.

| Property | Default | Range | Meaning |
|---|---|---|---|
| `b3d_pose` | `b3d_<driver>` | action name | The named pose for `blink`, `grip` or `talk`. |
| `b3d_cone` | 35 | 1–90 | `look`: largest turn from the exported pose, in degrees. |
| `b3d_interval` | 4 | 0.5–30 | `blink`: mean seconds between blinks (each one 0.5–1.5 × this). A blink takes 0.16 s. All of a character's blink bones blink together. |
| `b3d_hand` | from the ancestor | `left`, `right` | `grip`: the hand whose held item closes the bone. Without it, the bone's `LeftHand`/`RightHand` ancestor decides. |

How each one decides:
- **grip.** Closes when the game's hand IK has a target for that hand (holding an item), easing over about 0.12 s.
- **talk.** Opens three to six times a second, irregularly, while the character has a chat speech bubble (`SpeechBubbleManager`). Voice chat isn't read.
- **blink.** Runs on a random timer per character.
- **look.** Turns after the bone is posed. The local player looks 8 m ahead along the view. Other characters look at their cursor (what they aim at) when it is between 0.3 and 20 m away; otherwise their look bones hold their pose.
- **Order.** Named poses first, then `look`, then `spring`, so springs react to the rest.

Test commands:
- `:3d drivers` reports the largest look turn and the grip, talk and blink weights per character.
- `:3d drivers on|off` toggles all four drivers.
- `:3d drivers hold grip|blink|talk|none` holds every bone with that driver fully in its pose, to preview a pose in game.
- `:3d drivers talk on|off` makes the local player count as talking.

At load, the game log reports the largest turn in the named poses. It also rebuilds each bone's exported offset from its local pose and logs the largest difference, which should be about 1e-6.

## Phases

1. **Foundation (done).** Read the skin joint hierarchy and exported pose in `GlbModel`. Pose extra bones as `static` children of driven bones for humans and creatures. Do the palette split for more than 59 bones. Add a test body with 30 finger bones and 2 eyes.
   - **Code.** `GlbModel.JointParents` and `JointPoses`, `Rendering/CharacterModels.Rig.cs`, and `GpuChunks` / `PaletteOf` in `CharacterModels.Gpu.cs`.
   - **Test body** (`ModFiles/Models/Characters/build_custom_rig_test.py`). The stock male body plus 30 curled finger bones, 2 turned eyes and 16 bent antenna bones (63 slots). All extra pieces and a marker on every limb joint are in one mesh, so it must split into two chunks.
   - **Checked in the Humpback sandbox,** in third person with `BAROTRAUMA3D_EXTENSIONS` pointing at the test mod. The fingers follow the hands and keep their curl, and the eyes and antennae follow the head. GPU and CPU skinning look the same. `:3d models` reported `+48` extra bones and one primitive split into 2 palettes. A spawned Crawler still drew as a 3D model.
   - **Not checked:** a creature with extra bones (same code path, no test asset), and severed limbs with extra bones.
2. **Springs (done).** `spring` bones and chains on any rig, set per bone in Blender. This is a tip spring rather than the Mudraptor fixture's one-axis heading spring, which only reacted to turning; that fixture is unchanged.
   - **Test body.** The test body's 16 antenna bones are springs (stiffness 2.5, damping 0.3, gravity 0.3, max 70°).
   - **Checked in the Humpback sandbox.** At rest they droop 18–25° from the exported pose. A 0.3 m nudge swings them to 48°, and they settle within about 2 s. With `:3d springs off` they return to the exported bend. Skinning time stayed at about 0.05 ms per frame.
   - **Not checked:** springs on a creature, and long tails during a facing flip.
3. **Procedural (done).** `look`, `blink`, `grip` and `talk` drivers; see [Pose drivers](#pose-drivers).
   - **Code.** `GlbModel` reads joint local transforms, inverse binds and animation tracks (`Animations`). `CharacterRequest.LookTarget` and `Talking` are filled in `EntitySprites`. Grip uses the existing hand IK targets rather than Studio grips, so it works for every held item.
   - **Test body.** Adds 2 blinking lids, a talking jaw, look eyes and grip fingers, with `b3d_grip`, `b3d_blink` and `b3d_talk` actions. The script also builds `Human_Female.glb`, since the Captain's sex is random.
   - **Checked in the Humpback sandbox.** Rebuilt offsets match the export within 4e-7, and the poses turn up to 80°. With `:3d drivers hold`, the lids close over the eyes, the jaw drops, and both hands make fists. Holding a revolver gave grip 1.00 on its own. The eyes turned their full 35° toward the view, and the blink count rose at about the set interval.
   - **Not checked:** talk from a real chat bubble (the test switch was used); look on NPCs and creatures (their cursor); and the eyes' turn in a capture (the test lids hide them).
4. **Clips (done).** State clips, chosen by game state, cross-faded, and layered under the pose drivers and springs; see [Clips](#clips).
   - **Code.** `RigStates`, `ClipFor`, `PoseClips` and `SampleClip` in `CharacterModels.Rig.cs`. `EntitySprites.RigStateOf` reads dead, unconscious and ragdolled, climbing, in water, `TargetMovement`, `IsMovingFast` and `WalkPos`, plus the held-item aim and use already worked out for held items. Creatures get the same states without hold, aim and use.
   - **Test body.** A 3-bone tail off the waist (`b3d_driver = "clip"`), with `b3d_idle` (a 2 s up-and-down wave), `b3d_walk` (a sideways swing, one per stride) and `b3d_dead` (a 40° droop).
   - **Checked in the Humpback sandbox.** Idle loops at 2 s. `:3d walk right 4` switched to walk with a 0.2 s cross-fade; its time followed the stride and ran forward when walking left too. It went back to idle when the walk stopped. `kill` switched to dead, which held its 40°. Captures show the tail angled back with clips off, drooping when dead and swung sideways in walk. A force-sampled export kept only the 3 tail bones per clip and logged the 15 limb bones and 159 rest-only tracks it ignored.
   - **Not checked:** swim, climb, run, hold, aim, use and ragdoll clips (no test clips); creature clips; and how a walk clip's phase lines up with the feet. Stride phase 0 is where the game's leg cycle (`sin(WalkPos)`) crosses zero.
5. **Studio (done).** **Rigging → Tool: Custom Rig** in the Blender add-on (`Tools/BlenderAddon/barotrauma3d_tools/studio_rig.py`; how to use it is in [the add-on README](../Tools/BlenderAddon/README.md#custom-rig)).
   - **What it does.**
     - Imports the stock human body.
     - Adds bones from presets (fingers, eyes, eyelids, jaw, chain), with drivers set. Finger and head bones are placed from the vertices weighted to the hand or head.
     - Sets the driver and its settings per bone, as bone custom properties with slider ranges.
     - Edits and saves named poses, and edits state clips. The exported pose is stashed on the armature and restored afterwards.
     - Previews a named pose with a blend slider.
     - Checks the rig and exports with `export_force_sampling=False` and `export_rest_position_armature=False`.
   - **Checked headlessly in Blender 5.2** (a script runs each operator and draws the panel into a stand-in layout):
     - Imported the male and female bodies and added all five presets (38 bones).
     - The check flagged the three unsaved poses, then passed once they were saved.
     - The exported pose came back exactly after every pose and clip edit.
     - The preview blended a 15° → 70° grip to 42.5° at 0.5, and restored it at 0.
     - The export had 53 joints, with driver extras and only keyed bones in each action.
   - **Checked in the Humpback sandbox,** with the bodies from a test mod: 38 extra bones, every driver, and the idle clip loaded with no warnings. Holding a revolver closed the fingers (grip 1.00) around its grip, and the eyes followed the view.
   - **Not checked:** clicking through the panel in Blender's interface (it was drawn only into a stand-in layout), and a creature rig through the panel. A release zip from `Build-Addon.py` includes `studio_rig.py` and enables in Blender 5.2.
6. **Docs and example (done).** `extending.md`, `character-models.md` and the add-on README describe drivers and clips. [`Extras/Examples/FingeredHuman`](../Extras/Examples/FingeredHuman) is the example mod.
   - **Build.** `Tools/build_fingered_human.py` runs the Studio operators in headless Blender. For each body it imports it, adds the Fingers preset, gives each hand a mesh of finger tubes weighted to the new bones, cuts the stock mitten at the knuckles, records a 12° → 75° grip pose, checks and exports. The check passed with 30 grip bones on each body.
   - **Fix found while building it.** The Fingers preset placed fingers from the hand's bounding box, so the knuckles sat below the hand and the fingers hung past it. It now measures the hand's length and width from the wrist, starts the knuckles a little past the middle of the hand, and ends the fingertips where the hand ends. Finger meshes sampled the sprite's dark outline, so the example now pulls their UVs toward the middle of the hand.
   - **Checked in the Humpback sandbox,** with the built mod through `BAROTRAUMA3D_EXTENSIONS`: both bodies loaded with 30 grip bones, no warnings and rebuilt offsets within 3e-7. The Captain held a revolver at grip 1.00. With the uniform dropped, a capture shows skin-coloured fingers hanging below the palm with drivers off and curled around the grip with them on.
   - **Not checked:** the zip installed through the Mods tab of the real game (only the extension path was used), an empty-handed NPC, and gloved outfits. Outfit gloves still draw over the hand, and are not weighted to the fingers, so with a glove on the fingers show through it or poke out of it.

## Open points

- **Severed limbs.** Extra bones should belong to the group of their nearest driven ancestor, so fingers go with a severed hand. This follows from rule 2, but it needs a test.
- **Gloves and sleeves.** Outfit meshes that cover the hand are weighted to the stock hand bone only, so they don't close with the fingers. A body mod with fingers needs matching outfits, or outfits that hide the finger mesh.
- **Prosthetics.** A prosthetic hand on a fingered body: hide the finger meshes on that hand. The `ReplacedLimbs` flags already do this for meshes owned by that limb.
- **Performance budget.** Target: under 0.1 ms extra skinning per fingered character on the CPU, measured with `:3d models` at 16 crew.
