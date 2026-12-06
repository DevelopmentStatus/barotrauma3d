# Barotrauma 3D

A client mod that renders Barotrauma's submarines, characters, creatures and items in 3D, with first-person, third-person and side-view cutaway cameras. Source is published here for transparency.

## Repository layout

| Path | What it is |
| --- | --- |
| `ModFiles/TestLauncher/` | Main client plugin: renderer (`Rendering/`), gameplay hooks (`Gameplay/`), shaders and textures |
| `ModFiles/Models/` | The mod's own 3D assets (`.glb` runtime models, `.blend` sources) and the Python/Blender scripts that build them |
| `Workshop/` | Workshop packaging: plugin entry point, settings, texts, changelog, `Build-Workshop.ps1` |
| `Relay/` | Server-side relay plugin for multiplayer |
| `Shared/` | Code shared between client and relay (settings, relay protocol) |
| `AutoPlay/` | Companion auto-play mod used for automated testing |
| `Tools/` | Assembly publicizer and update/playtest helper scripts |
| `docs/` | Design notes, modeling workflows, performance plans |
| `Examples/ExtensionTemplate/` | Example mod that extends Barotrauma 3D with its own models ([docs/extending.md](docs/extending.md)) |
| `Start-*.ps1` | Local test launchers (single instance, no-Steam mirror, second instance) |

## Not in the repo

Kept local and excluded by `.gitignore`: build output and packaged mod copies (`build/`, `bin/`, `obj/`, `Workshop/Barotrauma 3D/`), game binaries and publicized assemblies, third-party sources and AI model checkpoints (`resources/`), reference sheets and sprite extracts used while modeling, QA renders, and Blender `.blend1` backups.

Building requires a local Barotrauma install; game assemblies are publicized locally by `Tools/Publicize-GameAssemblies.ps1` and are never committed.

## Building

```powershell
./Workshop/Build-Workshop.ps1
```

## Extending

Other mods can add or replace models without editing this mod's files: drop GLBs in `<YourMod>/Barotrauma3D/Models`, tag items with `b3d_*` attributes, or use a `Barotrauma3D.xml` manifest. See [docs/extending.md](docs/extending.md).
