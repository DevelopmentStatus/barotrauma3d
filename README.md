# Barotrauma 3D

A client mod that renders Barotrauma's submarines, characters, creatures and items in 3D, with first-person, third-person and side-view cutaway cameras.

## License

Code is GPL-3.0-only, with a permission to link with Barotrauma. Original models and textures are CC BY-SA 4.0, and docs are CC BY 4.0. The logo and the official Workshop page are reserved. See [LICENSING.md](LICENSING.md), [BRANDING.md](BRANDING.md) and [CONTRIBUTING.md](CONTRIBUTING.md).

You may upload your own version to the Workshop, such as a Linux or Mac port. Mark it as unofficial and link to its source code, for example a GitHub fork.

## Repository layout

| Path | What it is |
| --- | --- |
| [`ModFiles/TestLauncher/`](ModFiles/TestLauncher/) | Main client plugin: renderer (`Rendering/`), gameplay hooks (`Gameplay/`), shaders and textures |
| [`ModFiles/Models/`](ModFiles/Models/) | The mod's own 3D assets (`.glb` runtime models, `.blend` sources) and the Python/Blender scripts that build them |
| [`Workshop/`](Workshop/) | Workshop packaging: plugin entry point, settings, texts, changelog, `Build-Workshop.ps1` |
| [`Relay/`](Relay/) | Server-side relay plugin for multiplayer |
| [`Shared/`](Shared/) | Code shared between client and relay (settings, relay protocol) |
| [`Extras/AutoPlay/`](Extras/AutoPlay/) | Companion auto-play mod used for automated testing |
| [`Extras/VR/`](Extras/VR/) | VR companion add-on |
| [`Extras/site/`](Extras/site/) | Modding website, ZIP builder and `Publish-Site.ps1` |
| [`Tools/`](Tools/) | Assembly publicizer and update/playtest helper scripts |
| [`docs/`](docs/) | Design notes, modeling workflows, performance plans |
| [`Extras/Examples/ExtensionTemplate/`](Extras/Examples/ExtensionTemplate/) | Example mod that extends Barotrauma 3D with its own models ([docs/extending.md](docs/extending.md)) |
| [`Extras/Examples/FingeredHuman/`](Extras/Examples/FingeredHuman/) | Example mod: human bodies with finger bones that grip held items ([docs/custom-rigs.md](docs/custom-rigs.md)) |
| `Start-*.ps1` | Local test launchers (single instance, no-Steam mirror, second instance) |

## Where the code is

The 3D renderer is in [`ModFiles/TestLauncher/Rendering/`](ModFiles/TestLauncher/Rendering/). Despite the folder name, the Workshop build uses the same code as the test launcher.

| Part | Files |
| --- | --- |
| Main renderer (start here) | [SmokeRenderer.cs](ModFiles/TestLauncher/Rendering/SmokeRenderer.cs) |
| Camera and head movement | [FirstPersonCamera.cs](ModFiles/TestLauncher/Rendering/FirstPersonCamera.cs), [HeadLook.cs](ModFiles/TestLauncher/Rendering/HeadLook.cs), [BodyYaw.cs](ModFiles/TestLauncher/Rendering/BodyYaw.cs) |
| Submarine interior | [ShipInterior.cs](ModFiles/TestLauncher/Rendering/ShipInterior.cs), [ShipLayout.cs](ModFiles/TestLauncher/Rendering/ShipLayout.cs), [RoomGraph.cs](ModFiles/TestLauncher/Rendering/RoomGraph.cs), [StairMesh.cs](ModFiles/TestLauncher/Rendering/StairMesh.cs) |
| Hull damage | [HullDamage.cs](ModFiles/TestLauncher/Rendering/HullDamage.cs), [HullDamageEffect.cs](ModFiles/TestLauncher/Rendering/HullDamageEffect.cs) |
| Characters and clothes | [EntitySprites.cs](ModFiles/TestLauncher/Rendering/EntitySprites.cs), [CharacterModels.cs](ModFiles/TestLauncher/Rendering/CharacterModels.cs), [CharacterModels.Rig.cs](ModFiles/TestLauncher/Rendering/CharacterModels.Rig.cs), [CharacterModels.Creatures.cs](ModFiles/TestLauncher/Rendering/CharacterModels.Creatures.cs) |
| Held items | [EntitySprites.Held.cs](ModFiles/TestLauncher/Rendering/EntitySprites.Held.cs), [EntitySprites.Slung.cs](ModFiles/TestLauncher/Rendering/EntitySprites.Slung.cs), [ItemMesh.cs](ModFiles/TestLauncher/Rendering/ItemMesh.cs), [ItemModels.cs](ModFiles/TestLauncher/Rendering/ItemModels.cs) |
| Hand grips, hatch poses and moving item parts | [VisualConstraints/](ModFiles/TestLauncher/VisualConstraints/) |
| Ship props | [PropModels.cs](ModFiles/TestLauncher/Rendering/PropModels.cs), [PropModels.Instanced.cs](ModFiles/TestLauncher/Rendering/PropModels.Instanced.cs) |
| Wires | [WireMesh.cs](ModFiles/TestLauncher/Rendering/WireMesh.cs), [EntitySprites.Wiring.cs](ModFiles/TestLauncher/Rendering/EntitySprites.Wiring.cs), [WireLaying.cs](ModFiles/TestLauncher/Gameplay/WireLaying.cs) |
| Lighting | [ShipLighting.cs](ModFiles/TestLauncher/Rendering/ShipLighting.cs), [ItemLights.cs](ModFiles/TestLauncher/Rendering/ItemLights.cs), [VolumetricBeams.cs](ModFiles/TestLauncher/Rendering/VolumetricBeams.cs) |
| Water and particles | [WaterRenderer3D.cs](ModFiles/TestLauncher/Rendering/WaterRenderer3D.cs), [HullWater.cs](ModFiles/TestLauncher/Rendering/HullWater.cs), [ParticleRenderer3D.cs](ModFiles/TestLauncher/Rendering/ParticleRenderer3D.cs) |
| Outside the submarine | [ExteriorRenderer.cs](ModFiles/TestLauncher/Rendering/ExteriorRenderer.cs), [ExteriorTerrain.cs](ModFiles/TestLauncher/Rendering/ExteriorTerrain.cs), [BiomeLook.cs](ModFiles/TestLauncher/Rendering/BiomeLook.cs) |
| Skipping what is out of view | [ViewCull.cs](ModFiles/TestLauncher/Rendering/ViewCull.cs), [OcclusionCull.cs](ModFiles/TestLauncher/Rendering/OcclusionCull.cs) |
| Model loading | [GlbModel.cs](ModFiles/TestLauncher/Rendering/GlbModel.cs), [ModelSources.cs](ModFiles/TestLauncher/Rendering/ModelSources.cs) |
| Shaders (HLSL) | [Shaders/](ModFiles/TestLauncher/Shaders/) |
| Controls, aiming and interaction | [GameplayAdapter.cs](ModFiles/TestLauncher/Gameplay/GameplayAdapter.cs), [GamepadInput.cs](ModFiles/TestLauncher/Gameplay/GamepadInput.cs), [AimOverlay.cs](ModFiles/TestLauncher/Gameplay/AimOverlay.cs), [AttachPlacement.cs](ModFiles/TestLauncher/Gameplay/AttachPlacement.cs) |
| Plugin entry point | [WorkshopPlugin.cs](Workshop/WorkshopPlugin.cs) |
| Settings | [WorkshopSettings.cs](Workshop/WorkshopSettings.cs) (Mod Settings page), [English.xml](Workshop/Texts/English.xml) (labels), [RenderSettings.cs](ModFiles/TestLauncher/Rendering/RenderSettings.cs) (values the renderer reads) |
| Support for other mods | [WorkshopExtensions.cs](Workshop/WorkshopExtensions.cs) |
| Multiplayer relay | [RelayPlugin.cs](Relay/RelayPlugin.cs) (server), [RelayClient.cs](Workshop/RelayClient.cs) (client), [RelayProtocol.cs](Shared/RelayProtocol.cs) |

## Not in the repo

The mod's models, textures and images are not in the repo. They ship in the Steam Workshop item.

Kept local and excluded by `.gitignore`: build output and packaged mod copies (`build/`, `bin/`, `obj/`, `Workshop/Barotrauma 3D/`), game binaries and publicized assemblies, third-party sources and AI model checkpoints (`resources/`), reference sheets and sprite extracts used while modeling, QA renders, and Blender `.blend1` backups.

Building requires a local Barotrauma install; game assemblies are publicized locally by `Tools/Publicize-GameAssemblies.ps1` and are never committed.

## Building

```powershell
./Workshop/Build-Workshop.ps1
```

## Extending

Other mods can add or replace models without editing this mod's files: drop GLBs in `<YourMod>/Barotrauma3D/Models`, tag items with `b3d_*` attributes, or use a `Barotrauma3D.xml` manifest. See [docs/extending.md](docs/extending.md).
