# Barotrauma 3D Workshop build

From the workspace root, run:

```powershell
.\Workshop\Build-Workshop.ps1
```

The script compiles the shared 3D renderer and gameplay code as a Windows client plugin for the game's own plugin loader (Barotrauma 1.15 and later; LuaCs is no longer needed) and writes the content package to `Workshop\Barotrauma 3D`. It also builds the optional dedicated-server relay from `Relay\` into `bin/Server`; `PluginInfo.xml` marks the package `notSyncedInMultiplayer`, so a server running it never asks players to download the mod (see `docs/multiplayer-support.md`). A successful build replaces the previous package. The package includes the embedded shaders and GLBs for characters, outfits, headgear, creatures, items such as crates, and ship props.

Build with a .NET SDK that can target .NET 8. The script defaults to the local Steam installation. It compiles against publicized copies of that installation's `Barotrauma.dll` and `BarotraumaCore.dll`, which `Tools\Publicize-GameAssemblies.ps1` writes to `build\publicized` once per game version. Pass `-BarotraumaDirectory` for a different installation or `-ModVersion` to set the package version.

Install or update the generated package in Barotrauma's `LocalMods`:

```powershell
.\Workshop\Install-LocalMod.ps1
```

Pass `-BarotraumaDirectory` for a different game installation or `-WhatIf` to preview the destination. Enable **Barotrauma 3D** in the Mods tab. The game asks you to approve the mod's code the first time, and again whenever the DLL changes. Start or load a single-player round and press **F8** after taking control of a character. Startup and rendering diagnostics go to `barotrauma3d-workshop.log` in the game directory.

For Steam publication, use Barotrauma's in-game Workshop publisher. To update an item you already own, put its ID in `Workshop\workshop-id.txt` (ignored by git) or pass `-SteamWorkshopId` before building; without one, the package has no ID and publishes as a new item. No required items are needed. Code mods only install through the Workshop, never from a server, so multiplayer players need the Workshop copy.

Open **Settings → Mod Settings → Barotrauma 3D** to change the 3D controls, mouse sensitivity, field of view and lighting. Click a binding and press a key or mouse button, or scroll the wheel; **Esc** cancels. Use **Apply** to save your changes. The game keeps them in `ModData\Barotrauma 3D` under its save folder, so bindings made under LuaCs need to be set again once. Interaction, tools, inventory, and other standard Barotrauma actions use the game's **Controls** tab.

Under **Water**, adjust underwater brightness, fog density, and screen distortion. Underwater brightness defaults to **40%** for diving, flooded rooms, and periscope views. Set it to **100%** for the previous brightness. Setting distortion to **0%** turns off the screen ripples and blur.

**F7** switches first and third person and **F8** turns 3D on and off.

Auto-Play is a separate mod, **Barotrauma Auto-Play** (see `Extras\AutoPlay\README.md`). It runs on its own in 2D; with both mods enabled, it follows crewmates with the 3D camera. Other mods can use the same camera link through the public `Barotrauma3D.Workshop.ViewApi` class.
