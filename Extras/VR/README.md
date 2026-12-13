# Barotrauma 3D VR

This Windows PC VR add-on uses Barotrauma 3D's world renderer and the game's Direct3D 11 device. It requires a Barotrauma 3D build with the VR interface and a Quest connected through a Windows OpenXR runtime. [VR design and checklist](../docs/barotrauma-3d-vr.md)

See the [implementation guide](Implementation.md) for the design and source references, from the OpenXR session through Workshop packaging.

## Build the add-on

Run from the repository root with an SDK that can target .NET 8. Pass `-BarotraumaDirectory` if Barotrauma is installed somewhere other than the default in the script. To include OpenXR support in this build, supply the path to your existing Windows x64 Khronos loader DLL. [Khronos OpenXR loader releases](https://github.com/KhronosGroup/OpenXR-SDK-Source/releases)

```powershell
.\Extras\VR\Build.ps1 -OpenXrLoaderPath 'C:\path\to\openxr_loader.dll'
```

The add-on builds to `Extras/VR/build/Barotrauma 3D VR`. This script builds only the VR add-on; build Barotrauma 3D separately. The loader is required for headset output. A build without it can still report the game's Direct3D 11 feature level.

## Start VR

Copy the VR package and a Barotrauma 3D package into Barotrauma's `LocalMods` and enable them. Approve the game plugins and start a round as a playable character. Connect the Quest over Link and select Meta Horizon Link as the active Windows OpenXR runtime.

Open the **F3** console, enter `b3dvr start`, then close the console. Use `b3dvr stop` to return to desktop play. Press the right stick to recenter, or use `b3dvr recenter`. The `b3dvr_probe` command reports the Direct3D device feature level, runtime availability, and headset detection.

Use `b3dvr status` during a session to check the OpenXR runtime's reported cadence, the mod's submitted frame rate, and eye resolution. `:3d profile` reports the CPU time to draw each eye and the full VR frame time including OpenXR's wait. For compositor drops or reprojection in Quest Link, use the Oculus Debug Tool performance HUD.

## Record in OBS

After the headset starts drawing, Barotrauma's desktop window mirrors the right eye. Use **Game Capture → Capture specific window → [Barotrauma.exe]**. The desktop view returns while the F3 console or a blocking menu is open. Toggle **Show VR view in the desktop window** in the mod's settings to choose the desktop view during VR.

## Touch controls

| Input | Default action |
| --- | --- |
| Left stick | Walk or swim. In Stick ladder mode, push up to climb or down to descend. |
| Right stick | Turn left or right. Push up or down to rise or sink while swimming. |
| Triggers | Select with an empty hand, use an equipped tool, or click an open panel. |
| Grips | Pick up an item, draw or stow a hip tool, grab a rung in Manual ladder mode, or paddle with an empty hand. |
| Hold B + right stick | Browse the stock hotbar while both hands are occupied. Press A while holding B to select. |
| B | Close an open station or treatment screen. |
| X / Y | Toggle an equipped lamp, or toggle crouch on foot and cycle swimming modes in water. |

Use **Settings → Mod Settings → Barotrauma 3D VR** to choose Stick, Arms, or Hybrid swimming, enable manual ladders or smooth turning, change physical crouch or wrist settings, adjust the toolbelt clips, and set eye render scale.

## Forearm HUD

Look at the outside of the off-hand forearm for the stock inventory. Rotate it palm-up for stock health and affliction icons. Point with the opposite controller to use the slots or open the treatment window. While starting an inventory drag, hold A or X to take one item, or B or Y to take half the stack. Release a drag over empty space to cancel. Build the accompanying base package for solved forearm attachment.

The add-on is a release-build candidate. Quest tracking, gameplay feel, and performance require a live headset pass before publishing.
