# Barotrauma 3D

A client mod that renders Barotrauma's submarines, characters, creatures and items in 3D, with first-person, third-person and side-view cutaway cameras.

## License

Code is GPL-3.0-only, with a permission to link with Barotrauma. Original models and textures are CC BY-SA 4.0, and docs are CC BY 4.0. The logo and the official Workshop page are reserved. See [LICENSING.md](LICENSING.md), [BRANDING.md](BRANDING.md) and [CONTRIBUTING.md](CONTRIBUTING.md).

You may upload your own version to the Workshop, such as a Linux or Mac port. Mark it as unofficial and link to its source code, for example a GitHub fork.

## Repository layout

| Path | What it is |
| --- | --- |
| `ModFiles/TestLauncher/` | Main client plugin: renderer (`Rendering/`), gameplay hooks (`Gameplay/`), shaders and textures |
| `ModFiles/Models/` | The mod's own 3D assets (`.glb` runtime models, `.blend` sources) and the Python/Blender scripts that build them |
| `Workshop/` | Workshop packaging: plugin entry point, settings, texts, changelog, `Build-Workshop.ps1` |
| `Relay/` | Server-side relay plugin for multiplayer |
| `Shared/` | Code shared between client and relay (settings, relay protocol) |
| `Extras/AutoPlay/` | Companion auto-play mod used for automated testing |
| `Extras/VR/` | VR companion add-on |
| `Extras/site/` | Modding website, ZIP builder and `Publish-Site.ps1` |
| `Tools/` | Assembly publicizer and update/playtest helper scripts |
| `docs/` | Design notes, modeling workflows, performance plans |
| `Extras/Examples/ExtensionTemplate/` | Example mod that extends Barotrauma 3D with its own models ([docs/extending.md](docs/extending.md)) |
| `Extras/Examples/FingeredHuman/` | Example mod: human bodies with finger bones that grip held items ([docs/custom-rigs.md](docs/custom-rigs.md)) |
| `Start-*.ps1` | Local test launchers (single instance, no-Steam mirror, second instance) |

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
