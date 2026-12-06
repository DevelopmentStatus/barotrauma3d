# Tools

| Tool | Version used | Used for |
|---|---|---|
| Python | 3.14 (system) | Stages 1, 2, 5 |
| Pillow | installed | Cropping sprites, composing references and contact sheets |
| NumPy / SciPy | 2.3.5 / 1.18.0 | Masks, distance transforms, Gaussian smoothing, bleed fill |
| OpenCV (`cv2`) | 4.13.0 | Contours (border following), RDP simplification, rotation warps |
| Blender | 5.2 LTS (`C:\Program Files\Blender Foundation\Blender 5.2\blender.exe`) | Stages 3, 4: CDT triangulation, bmesh, armature, weights, decimation, GLB export, Workbench renders |
| Blender MCP | official add-on | Optional: inspecting the saved `<species>.blend` interactively and refining by hand |
| .NET SDK | 10.0 (targets .NET 8) | Building the test launcher |
| Barotrauma source | `resources/Barotrauma-Source-Code` | Checking how limbs, joints and sprites are placed and drawn |
| Barotrauma install | `A:\SteamLibrary\steamapps\common\Barotrauma` | Ragdoll XML and atlas (read only). Override with `BAROTRAUMA_DIR`. |

scikit-image is not installed and not needed; OpenCV covers contours. Hunyuan3D and TRELLIS are in `resources/` but were not used for the Crawler (see [Decisions](02-decisions.md#geometry-method)).

## Commands

The whole pipeline:

```powershell
.\ModFiles\Models\Characters\Creatures\Build-Creature.ps1 Crawler
```

Optional arguments: `-Triangles 12000` and `-Blender <path to blender.exe>`.

Single stages, run from `ModFiles\Models\Characters\Creatures`:

```powershell
python -I creature_extract.py Crawler
```

```powershell
python -I creature_geometry.py Crawler
```

```powershell
& 'C:\Program Files\Blender Foundation\Blender 5.2\blender.exe' --background --factory-startup --python-exit-code 1 --python creature_build.py -- Crawler 9000
```

Shipped meshes (`<Species>.glb` at 20 % and `_LOD3.glb` at 8 % of the saved `.blend`; replaces the build's full-budget export; also run by `Build-Creature.ps1`):

```powershell
& 'C:\Program Files\Blender Foundation\Blender 5.2\blender.exe' --background --factory-startup --python-exit-code 1 --python creature_lods.py -- Crawler
```

```powershell
& 'C:\Program Files\Blender Foundation\Blender 5.2\blender.exe' --background --factory-startup --python-exit-code 1 --python creature_render.py -- Crawler
```

```powershell
python -I creature_metrics.py Crawler
```

Usual rerun after editing `anatomy_profile.json`: geometry → build → render → metrics. Extraction only needs rerunning if the game files or the extractor change.

To check that the launcher compiles without starting the game:

```powershell
dotnet build ModFiles\TestLauncher\Barotrauma3D.TestLauncher.csproj -c Release "-p:BarotraumaDirectory=A:\SteamLibrary\steamapps\common\Barotrauma"
```

## In-game test

```powershell
.\Start-Barotrauma3DTest.ps1
```

Then, from another PowerShell window, once `:status` answers:

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d ship'
```

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 'enablecheats'
```

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 'spawn crawler inside'
```

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d creatures'
```

`enablecheats` disables achievements for that session. `:3d creatures` reports how many creatures were drawn with a model and which species loaded. Load errors also go to `build/test-game/barotrauma3d-test.log`.

## Inspecting in Blender

Open `ModFiles/Models/Characters/Creatures/<Species>/<species>.blend`. It holds the rig, the limb meshes with their custom properties, vertex groups and the material. With the Blender MCP add-on connected, you can inspect and adjust it from Claude Code. Hand edits are lost on the next build, so put lasting changes into `anatomy_profile.json` or the scripts.
