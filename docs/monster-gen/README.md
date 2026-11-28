# Monster model generation

How the 3D sea monsters are made from the stock 2D sprites and ragdoll XML, and how the game draws them. The Crawler was the pilot. Use these pages to build the next species the same way.

The approach in one sentence: every ragdoll limb sprite becomes a closed, textured 3D volume whose side view matches the sprite. Each volume is skinned to one bone per ragdoll limb. Every frame, each bone copies its limb's physics body, exactly like the humans in [character-models.md](../character-models.md). No animation is authored. Physics, AI and attacks are unchanged.

## Drafting a profile

`python -I creature_profile_draft.py <Species> [--force] [--flat 0.65]` writes a first `anatomy_profile.json` from the manifest (run `creature_extract.py` first). It infers roles, widths, mirror pairs (same sprite at the same rest position, or Left/Right names; limb IDs in brackets are ignored; limbs whose sprite alpha is 0 are marked `sprite_only`), rigid parts and joint blending. Upright rigs with Torso, Left/Right Arm and Thigh types (the husks) get a humanoid preset: torso wider than deep, arms at the shoulders, legs at the hips, with ratios taken from the human model. `--flat` scales widths for laterally flat fish. Every hostile species after the Crawler started from a draft.

## Quick start

```powershell
.\ModFiles\Models\Characters\Creatures\Build-Creature.ps1 Crawler
```

This runs extraction, geometry, the Blender build, the validation renders and the metrics. It writes `ModFiles/Models/Characters/Creatures/Crawler/Crawler.glb`, which the test launcher picks up on its next run. For a new species, follow the [new species guide](07-new-species-guide.md).

## Pages

| Page | Contents |
|---|---|
| [Pipeline](01-pipeline.md) | Every stage, its algorithm, inputs and outputs |
| [Decisions](02-decisions.md) | The questions asked during the Crawler build, what was chosen and why, and the alternatives rejected |
| [Tools](03-tools.md) | Software, versions, exact commands, where every file lives |
| [Rigging](04-rigging.md) | Bones, naming, rest pose, weights, blending, severing, coordinate spaces |
| [Runtime integration](05-runtime-integration.md) | How the model is loaded and driven in the game, which C# files changed, debug commands |
| [Validation](06-validation.md) | Renders, metrics, thresholds, how to read them |
| [New species guide](07-new-species-guide.md) | Step-by-step checklist, the `anatomy_profile.json` reference, troubleshooting |
| [Original plan](barotrauma-creature-reconstruction.html) | The proposal this work started from (phases, algorithms, expansion list). Where it differs from these pages, these pages describe what was built. |

## Monsters

| Species | Status | Page |
|---|---|---|
| Crawler | Done. Side IoU 0.983, 8,982 triangles. Drawn in game. | [monsters/crawler.md](monsters/crawler.md) |
| Crawlerbroodmother | Built. Side IoU 0.992, 8,981 triangles. Not checked in game. | n/a |
| Mudraptor | Built. Side IoU 0.975, 8,962 triangles. Not checked in game. | n/a |
| Mudraptor_unarmored | Built. Side IoU 0.974, 8,968 triangles. Not checked in game. | n/a |
| Hammerhead | Built. Side IoU 0.972, 8,983 triangles. Mirrored limbs fixed 2026-11-25. Not checked in game. | n/a |
| Hammerheadgold | Built. Side IoU 0.972, 8,981 triangles. Mirrored limbs fixed 2026-11-25. Not checked in game. | n/a |
| Hammerheadmatriarch | Built. Side IoU 0.954, 19,945 triangles. Not checked in game. | n/a |
| Hammerheadspawn | Built. Side IoU 0.969, 3,852 triangles. Not checked in game. | n/a |
| Tigerthresher | Built. Side IoU 0.969, 8,986 triangles. Not checked in game. | n/a |
| Bonethresher | Built. Side IoU 0.974, 8,988 triangles. Not checked in game. | n/a |
| Spineling | Built. Side IoU 0.935 (rim of the spikes only), 8,976 triangles. Not checked in game. | n/a |
| Spineling_giant | Built. Side IoU 0.985, 8,980 triangles. Not checked in game. | n/a |
| Spineling_morbusine | Built. Side IoU 0.941 (rim only), 8,986 triangles. Not checked in game. | n/a |
| Swarmfeeder | Built. Side IoU 0.949 (rim only), 1,464 triangles. Mirrored limbs fixed 2026-11-25. Not checked in game. | n/a |
| Mantis | Built. Side IoU 0.962, 8,967 triangles. Not checked in game. | n/a |
| Watcher | Built. Side IoU 0.992, 8,973 triangles. Not checked in game. | n/a |
| Coelanth | Built. Side IoU 0.986, 8,982 triangles. Not checked in game. | n/a |
| Carrier | Built. Side IoU 0.990, 8,997 triangles. Not checked in game. | n/a |
| Molochbaby | Built. Side IoU 0.969, 3,707 triangles. Not checked in game. | n/a |
| Moloch | Built. Core and shell revolved into one dome (`revolve` group), tentacles and skirts spread around it. Side IoU 0.950, 35,921 triangles. Not checked in game. | n/a |
| Molochblack | Built, same profile as Moloch. Side IoU 0.950, 35,916 triangles. Not checked in game. | n/a |
| Endworm | Built. Drawn from above; vertical loft, armour plates in the sprite plane. Side IoU 0.994, 39,906 triangles. Not checked in game. | n/a |
| Charybdis | Built. Side IoU 0.986, 29,946 triangles. Not checked in game. | n/a |
| Charybdisold | Built. Side IoU 0.989, 15,967 triangles. Not checked in game. | n/a |
| Latcher | Built. Side IoU 0.985, 31,134 triangles. Not checked in game. | n/a |
| Cyborgworm | Built. Four textures packed into one atlas. Side IoU 0.995, 39,925 triangles. Not checked in game. | n/a |
| Ancient | Built. Side IoU 0.980, 8,991 triangles. Not checked in game. | n/a |
| Jove | Built. Mirrored halves fused with `revolve` groups. Side IoU 0.997, 24,950 triangles. Not checked in game. | n/a |
| Crawlerhusk | Built. Crawler profile reused for the shared limbs; ovipositors use the diving-suit texture through the combined atlas. Side IoU 0.982, 8,976 triangles. Not checked in game. | n/a |
| Husk | Built. Humanoid preset from the drafter, measured against Human_Male.glb in the broken diving suit (limbs within about 1 cm; arms 3 cm further out to match the drawn human). Side IoU 0.966, 8,980 triangles. Not checked in game. | n/a |
| Husk_exosuit | Built. Humanoid, torso narrowed by hand. Side IoU 0.970, 8,968 triangles. Not checked in game. | n/a |
| Husk_prowler | Built. Humanoid, arms and legs pulled in by hand. Side IoU 0.962, 8,973 triangles. Not checked in game. | n/a |
| Husk_chimera | Built. Leg chains spread sideways by hand. Side IoU 0.973, 8,952 triangles. Not checked in game. | n/a |
| Fractalguardian | Built. Front view, arms in the sprite plane. Side IoU 0.956, 8,986 triangles. Not checked in game. | n/a |
| Fractalguardian2 | Built, same ragdoll and texture as Fractalguardian. Side IoU 0.956, 8,986 triangles. Not checked in game. | n/a |
| Fractalguardian_emp | Built. Side IoU 0.968, 8,987 triangles. Not checked in game. | n/a |
| Portalguardian | Built. Side IoU 0.969, 8,987 triangles. Not checked in game. | n/a |
| Guardianrepairbot | Built. Solid sphere for a mostly translucent sprite (alpha threshold 10). Side IoU 0.876, 2,354 triangles. Not checked in game. | n/a |
| Terminalcell | Built. Glow overlay limb kept as a 2D sprite (`sprite_only`). Side IoU 0.940, 1,020 triangles. Not checked in game. | n/a |
| Leucocyte | Built. Revolved blob; glow overlay kept as a 2D sprite. Side IoU 0.873 (ragged edge), 2,033 triangles. Not checked in game. | n/a |
| Peanut | Built. Eye scars kept as 2D sprites. Side IoU 0.954, 2,276 triangles. Not checked in game. | n/a |
| Orangeboy | Built. Side IoU 0.951, 2,332 triangles. Not checked in game. | n/a |
| Psilotoad | Built. Side IoU 0.949 (rim only), 2,577 triangles. Not checked in game. | n/a |
| Balloon | Built. Wings flattened by hand. Side IoU 0.950, 4,382 triangles. Not checked in game. | n/a |
| Mudraptor_pet | Built. Variant: Mudraptor_unarmored ragdoll and profile with its own texture. Side IoU 0.974, 8,968 triangles. Not checked in game. | n/a |
| Defensebot | Built. Status lights kept as 2D sprites. Side IoU 0.963, 3,674 triangles. Not checked in game. | n/a |
| Huskcontainer | Built. Tentacle chains spread sideways by hand. Side IoU 0.933, 2,844 triangles. Not checked in game. | n/a |
| Crawler_hatchling | Built. Variant: Crawler ragdoll and profile, half-size texture scaled up. Side IoU 0.979, 8,983 triangles. Not checked in game. | n/a |
| Mudraptor_hatchling | Built. Variant of Mudraptor_unarmored. Side IoU 0.982, 8,976 triangles. Not checked in game. | n/a |
| Mudraptor_veteran | Built. Variant of Mudraptor. Side IoU 0.980, 8,966 triangles. Not checked in game. | n/a |
| Tigerthresher_hatchling | Built. Variant of Tigerthresher. Side IoU 0.973, 8,227 triangles. Not checked in game. | n/a |
| Hammerhead_mNamed | Built. Variant of Hammerhead (Mopingjack texture). Side IoU 0.973, 8,983 triangles. Not checked in game. | n/a |
| Scale-only variants | Crawler_large, Crawlerbroodmother_m, Doomworm, Fractalguardian3, Hammerhead_m, Hammerheadgold_m, Moloch_m, Molochblack_m and Mudraptor_passive use their parent's model through the runtime fallback. Not checked in game. | n/a |
| Humanhusk | Not started (uses the Human ragdoll and clothing; belongs on the human model path) | n/a |

When you finish a species, add its page under `monsters/` using the [Crawler page](monsters/crawler.md) as the template, and update this table.

The full list of species and variants still to model is in the [to-do list](todo.md).

## File map

```
ModFiles/Models/Characters/Creatures/
    Build-Creature.ps1        runs the whole pipeline for one species
    creature_profile_draft.py writes a first anatomy_profile.json from the manifest
    creature_extract.py       stage 1: XML + atlas -> manifest, segments, references, bled texture
    creature_geometry.py      stage 2: silhouettes, depth fields, sample points
    creature_build.py         stage 3: Blender meshes, UVs, rig, weights, decimation, GLB export
    creature_render.py        stage 4: Blender validation renders and joint-limit poses
    creature_metrics.py       stage 5: IoU, bounding box, anchor, extras and texture checks
    <Species>/
        <Species>.glb             the runtime model
        <species>.blend           the built scene, for inspection in Blender or through Blender MCP
        <species>_manifest.json   everything measured from the game files
        anatomy_profile.json      everything inferred (hand-tuned per species)
        textures/                 bled opaque atlas
        references/               segment PNGs, assembled sprite, contact sheet, depth maps
        validation/               renders, overlays, report.json
        work/                     geometry.json, build_report.json (intermediates)

ModFiles/TestLauncher/Rendering/
    CharacterModels.Creatures.cs   loads and skins creature models
    CharacterModels.cs             shared draw queue (made partial)
    EntitySprites.cs               gathers creature limb poses and submits them
    SmokeRenderer.cs               :3d creatures debug commands
```
