# Phase 2 first-person camera

Launch the windowed Humpback sandbox with `.\Start-Barotrauma3DTest.ps1` and select the diagnostic corridor with `:3d camera`. Move the mouse to look around and press **F9** to release or recapture it. Use **WASD** to move relative to the camera. Press **F8** to toggle the diagnostic view against vanilla.

The view contains textured test decks and markers. They are anchored to Humpback's translation and give the camera fixed reference points while the character walks or changes decks. Humpback's room geometry, entities, and depth-aware interactions are later phases. Use the vanilla view for ordinary interactions that require seeing the submarine and crew.

## Debug commands

Send commands with `.\Send-Barotrauma3DDebugCommand.ps1 '<command>'`.

| Command | Result |
| --- | --- |
| `:3d camera` | Opens the first-person test scene |
| `:3d pose` | Reports controlled character, head position, yaw, pitch, and visual depth |
| `:3d look 90 -10` | Sets yaw and pitch in degrees |
| `:3d depth 0.4` | Sets the visual depth offset in metres |
| `:3d mouse` | Reports whether the cursor is locked and whether capture is requested |
| `:3d view third` / `:3d view first` | Switches between first and third person, like **F7** |
| `:3d bodyturn 60` | Sets the first-person standing body-turn cone in degrees. `0` locks the body to the view. |
| `:3d boom 2.5` | Sets the third-person boom length (0.8–3.5 m) |
| `:3d shoulder -0.3` | Sets the third-person shoulder offset in metres; negative is the left shoulder |
| `:3d capture` | Saves the next complete first-person frame to `build/test-game/camera-first-person.png` |
| `:3d cube` | Opens the Phase 1 cube test |
| `:3d off` | Returns to the vanilla view |

F8 toggles the last selected 3D mode against vanilla. The initial selection is the [full Humpback interior](humpback-ship.md). Cursor capture pauses when the window loses focus, a blocking UI opens, or the mode is turned off. F9 changes whether the view requests capture.

## Body turn and third person

Barotrauma's own facing is only left or right (`Dir`), and the stock cursor still sets it. The 3D body yaw is purely visual (`Rendering/BodyYaw.cs`). It follows the standing cone from [the porting guide](references/FP_CAMERA_PORTING.md); the hips, waist and backpedal parts of that guide are not used.

- **First person, standing:** the view turns freely within ±60° of the body. Past that, the body is dragged so it stays 60° behind the view.
- **First person, moving:** a held movement key, or a smoothed speed above 0.3 m/s, eases the body back to the view yaw.
- The shown yaw eases at 9/s. `:3d bodyturn 0` restores the old locked body.

**F7** switches to a free-orbit third person, built on the pivot/boom rig from [the orbit guide](references/orbit_camera_universal.md). The camera can circle the character through 360°. The character keeps its facing while idle or in a fixed pose and turns toward its direction of travel when you move.
- The pivot sits 0.05 m above the head centre, 0.30 m to the right shoulder.
- The boom points straight back along the view. Its default length is 2.0 m, and the mouse wheel changes it by 0.25 m while the pointer is captured.
- In the ship view, five rays against the hull walls and closed door or hatch panels shrink the boom instantly, with a 0.15 m skin. It recovers outward at 6/s.
- Pitch is limited to ±80°. The head, hair and headgear are drawn.
- Interaction picking starts at the point on the view ray nearest the head, so the reach is the same as in first person.

`:3d pose` also reports the view, the body yaw, whether the body counts as moving, and the actual and requested boom.

## Coordinate contract

The camera reads the controlled character's non-severed head via `AnimController.GetLimb` and `Limb.WorldPosition`. Convert the head and Humpback's world origin from display units at 100 units per metre. X runs along the simulation plane, Y points up, and Z is visual depth. The test scene origin is the first valid head position relative to Humpback. Yaw wraps through 360°, with 0° facing +X and 90° facing +Z. Pitch is bounded to ±89°. Base depth is +0.30 m, and the additional visual offset clamps to ±0.60 m.

Changing crew reattaches the camera, centers pitch and depth, and starts yaw in the new crew member's facing direction. Losing the controlled head returns rendering to the vanilla world until a valid head is available. The camera reads game positions and writes its own view and projection matrices.

## Verification

On Steam build `1.13.5.0`, the camera followed the Captain, switched to the Engineer in a different part of the submarine, and reattached when control returned to the Captain. Debug commands verified yaw wrapping, the pitch limit, both visual depth limits, and switching among first person, vanilla, and the cube in the same round. The first-person frame showed the vanilla crew and inventory HUD. The developer confirmed that walking to the stern, middle-mouse look, and F8 worked in-game. Climbing was not checked separately.

The renderer uploads its geometry to private GPU buffers. The first live pass used MonoGame's shared dynamic index buffer, which grew and invalidated a binding used by vanilla. The private buffers resolved that crash in the subsequent live runs.
