# Phase 3 Humpback engine room

Open the windowed Humpback sandbox and walk into the aft **Engine Room**, or select the Engineer from the crew list. Select `:3d room` to switch from the full-ship view to the original room demo. Press **F8** to toggle the selected view against vanilla. Move the mouse to look around and press **F9** to release or recapture it. Outside the engine room and its short doorway threshold, this mode automatically draws vanilla.

From a separate PowerShell window in the workspace:

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d room'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d roominfo'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d capture'
```

`:3d roominfo` reports the measured hull dimensions, current door opening, whether the camera is in range, and the fixed prop count. A capture is saved to `build/test-game/humpback-engine-room.png`. The diagnostic corridor is still available with `:3d camera`.

## Geometry and interaction

- The aft `roomname.engineroom` hull supplies the origin, floor, ceiling, and X/Y extents. Its local size is 13.92 × 2.56 m. The fixed visual depth is 2.90 m.
- Live stock `FF_Wall_C3` and `decopanel4` sprite regions supply the wall and trim textures. The far wall reverses U inside each tile. The renderer reuses those game textures and keeps its own geometry buffers.
- The forward wall is cut around the live hull gap. The lined threshold is a short preview of the connection to the central access passage. The door panel retracts with the actual door's `OpenState` and clears when the door is broken.
- The reactor and steel cabinets use fixed planes aligned to their original positions. A cosmetic stock crate demonstrates a camera-facing billboard near the stern. Physics, collision, door access, items, and interaction checks still come from the original game.

The full ship, props beyond these test assets, lighting simulation, and 3D picking are later milestones. Use vanilla view if you need to target an interaction.

## Verification

On Steam build `1.13.5.0`, selecting the Engineer placed the first-person camera inside the aft engine room. Both visual depth limits and the vanilla toggle passed. Frame captures showed the original walls, floor, ceiling, cabinets, and HUD.

A temporary offline fixture held the game's door at 0% and 100% open, and placed the controlled character in the threshold and then in the central passage. The rendered panel cleared at 100%, the camera continued rendering the threshold, and the view fell back to vanilla beyond it. Walking through the door using normal controls remains an interactive check.
