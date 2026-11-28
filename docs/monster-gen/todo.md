# Monster to-do list

Every non-human species, enemies and pets, in `Content/Characters` (taken from the staged copy in `build/test-game`). Tick a box when the species has a `<Species>/<Species>.glb` that draws in game, and add its page under `monsters/`.

The runtime looks a model up by `speciesname` (`CharacterModels.Creatures.cs`, `CreatureOf`). A variant with no GLB of its own falls back to its parent's model when it keeps the parent's texture (`VariantParent`); variants with their own texture need their own GLB.

## Hostile monsters

Built 2026-11-24 from drafted profiles (`creature_profile_draft.py`) and checked in the validation renders. Not yet checked in game.

- [x] Crawler
- [x] Crawlerbroodmother
- [x] Crawlerhusk (Crawler profile reused; the ovipositors' diving-suit texture is packed into a combined atlas; IoU 0.982)
- [x] Mudraptor
- [x] Mudraptor_unarmored
- [x] Hammerhead
- [x] Hammerheadgold
- [x] Hammerheadmatriarch (20k triangle budget for the thin tentacles)
- [x] Hammerheadspawn
- [x] Tigerthresher
- [x] Bonethresher
- [x] Spineling (IoU 0.935: misses are only the rim of the spiky outline)
- [x] Spineling_giant
- [x] Spineling_morbusine (own ragdoll file; IoU 0.941, rim only)
- [x] Swarmfeeder (IoU 0.947, rim only)
- [x] Mantis
- [x] Watcher
- [x] Coelanth
- [x] Carrier
- [x] Moloch (core and shell are one `revolve` dome; 36k triangles for the thin skirt strands; IoU 0.950)
- [x] Molochbaby
- [x] Molochblack (same profile as Moloch; IoU 0.950)

## Large and abyss monsters

Built 2026-11-25 and checked in the validation renders. Not yet checked in game. Several of these are drawn from above or the front (left and right parts side by side in the sprite); the drafter now keeps those in the sprite plane and lofts vertical bodies along their length.

- [x] Endworm (drawn from above, armour plates at the sides; 40k triangles; IoU 0.994)
- [x] Charybdis (30k triangles; IoU 0.986)
- [x] Charybdisold (16k triangles; IoU 0.989)
- [x] Latcher (legs typed `Tail` in the XML, classified by name; 31k triangles; IoU 0.985)
- [x] Cyborgworm (Endworm body plus pieces of three ruin textures, packed into one atlas; 40k triangles; IoU 0.995)
- [x] Ancient (IoU 0.980)
- [x] Jove (front view built from mirrored halves; torso and head halves fused with `revolve` groups; 25k triangles; IoU 0.997)

## Husks

Built 2026-11-25 and checked in the validation renders. Not yet checked in game. The human model path only takes characters whose `IsHuman` is true (species Human), so every husk below goes through the creature path. The drafter detects human-shaped rigs (Torso, Left/Right Arm and Thigh types, upright body) and gives them human widths, with arms at the shoulders and legs at the hips.

- [x] Husk (humanoid; limb widths and offsets match Human_Male.glb in the broken diving suit, with the arms 3 cm further out like the drawn human (ArmSpread); IoU 0.966)
- [ ] Humanhusk (humanoid; no ragdoll of its own: it uses the Human ragdoll, the infected crewmember's head and their clothing, so it should be routed through the human model instead, which is a runtime change)
- [x] Husk_exosuit (humanoid; head limb hidden; torso narrowed by hand; IoU 0.970)
- [x] Husk_chimera (leg chains spread sideways by hand; IoU 0.973)
- [x] Husk_prowler (front paws typed as feet; arms and legs pulled in by hand; IoU 0.962)

## Ruins, wrecks and machines

Built 2026-11-25 and checked in the validation renders. Not yet checked in game. The guardians are drawn from the front, like Jove; their arms stay in the sprite plane.

- [x] Fractalguardian (IoU 0.956)
- [x] Fractalguardian2 (same ragdoll and texture as Fractalguardian; IoU 0.956)
- [x] Fractalguardian_emp (IoU 0.968)
- [x] Guardianrepairbot (a mostly translucent sphere with opaque lights; alpha threshold 10; built as a solid sphere, so the see-through centre counts against IoU 0.876)
- [x] Portalguardian (IoU 0.969)
- [x] Terminalcell (translucent membrane, alpha threshold 30; the attack limb is a glow overlay and stays a 2D sprite (`sprite_only`); IoU 0.940)
- [x] Leucocyte (body revolved into a round blob; glow overlay stays a 2D sprite; alpha threshold 80; IoU 0.873, misses are its ragged amoeba edge)

## Pets

Every species with a `<PetBehavior>` block. The first four hatch from the eggs in `PetEggs.xml`.

- [x] Peanut (eye scars are invisible while alive, kept as 2D sprites; IoU 0.954)
- [x] Orangeboy (eye scar kept as a 2D sprite; IoU 0.951)
- [x] Psilotoad (eye scar kept as a 2D sprite; IoU 0.949, misses are the rim)
- [x] Balloon (wings flattened by hand; eye scar kept as a 2D sprite; IoU 0.950)
- [x] Mudraptor_pet (variant of Mudraptor_unarmored, own texture, scale 0.7; built from the parent ragdoll and profile with its own texture, the runtime applies the scale; IoU 0.974)
- [x] Defensebot (front view; the four status lights are invisible while alive and stay 2D sprites; IoU 0.963)
- [x] Huskcontainer (tentacle chains spread sideways by hand; the gap between case and tentacles is in the game's own joint anchors; IoU 0.933)

## Variants (`Content/Characters/Variants`)

Variants with their own texture need their own model, or at least a re-textured copy of the parent's:

- [x] Crawler_hatchling (inherits Crawler, own texture, scale 0.5; the half-size texture is scaled up to the Crawler layout and `px_to_m` doubled; IoU 0.979)
- [x] Mudraptor_hatchling (inherits Mudraptor_unarmored, own texture, scale 0.5; IoU 0.982)
- [x] Mudraptor_veteran (inherits Mudraptor, own texture, scale 1.375; IoU 0.980)
- [x] Tigerthresher_hatchling (inherits Tigerthresher, own texture, scale 0.5; IoU 0.973)
- [x] Hammerhead_mNamed (inherits Hammerhead, own texture Mopingjack.png, scale 1.3; IoU 0.973)
- [x] Mudraptor_passive (inherits Mudraptor; its texture is Mudraptor's own, so it uses Mudraptor's model through the runtime fallback)

Scale-only and stat-only variants use the parent's GLB through the runtime fallback:

- [x] Crawler_large (Crawler, 1.3)
- [x] Crawlerbroodmother_m (Crawlerbroodmother)
- [x] Doomworm (Endworm, 1.5)
- [x] Fractalguardian3 (Fractalguardian2)
- [x] Hammerhead_m (Hammerhead)
- [x] Hammerheadgold_m (Hammerheadgold)
- [x] Moloch_m (Moloch, 1.2)
- [x] Molochblack_m (Molochblack, 1.2)
- [x] Runtime: fall back to the `inherit` species' model (`VariantParent`); `scalemultiplier` is already in `MetresPerPixel`

## Legacy (low priority)

Old versions of current monsters, kept in the game files with their own textures. Vanilla levels don't normally spawn them.

- [ ] Legacycrawler
- [ ] Legacycharybdis
- [ ] Legacyendworm
- [ ] Legacyfractalguardian
- [ ] Legacyfractalguardian2
- [ ] Legacyhusk (humanoid)
- [ ] Legacymantis
- [ ] Legacymoloch
- [ ] Legacytigerthresher
- [ ] Legacywatcher
