# Barotrauma 3D renderer smoke test

Launch the windowed Humpback test round with `.\Start-Barotrauma3DTest.ps1`. The round starts in the vanilla view. Select the rotating textured cube with `:3d cube`, then use **F8** to toggle between it and vanilla. The cube remains available alongside the [Phase 2 first-person test scene](first-person-camera.md).

From a separate PowerShell window in the workspace:

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d cube'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d status'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d capture'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d off'
```

Capture saves the next complete cube or vanilla frame as `build/test-game/smoke-3d.png` or `build/test-game/smoke-vanilla.png`. An outpost interior capture saves as `build/test-game/outpost-3d.png`.

Use `:3d audit` in the test launcher to capture a texture audit of the next frame. The test log reports the output path.

## Render integration

- The hook binds `Barotrauma.GameScreen.DrawMap(GraphicsDevice, SpriteBatch, double)` on the Windows client. It runs on the game's render thread and uses the existing MonoGame device.
- The prefix renders the cube into a private depth-buffered target before vanilla world rendering. The postfix composites it over the world without rebinding the back buffer. Vanilla then draws its HUD as usual. The pass restores the viewport, scissor, blend, depth, rasterizer, sampler, texture, vertex, index and shader bindings it uses at those draw boundaries.
- Rendering runs in offline rounds, including single-player campaign outposts. A failed hook or render pass logs the error and allows the vanilla world and HUD to draw. The target follows the viewport size, and resources are recreated after a device reset.

## Verified

On Steam build `1.13.5.0+0a9af9a7f0efeef46d63a4fe80103b4446a21dee`, the windowed Humpback round rendered the cube, switched to vanilla, and switched back without restarting. Frame captures in both modes showed the five-person crew list and inventory HUD. The frame counter stopped while the pass was off and resumed when enabled. The developer confirmed the cube, F8, window resizing, and entering and leaving fullscreen. Those checks close the Phase 1 gate.
