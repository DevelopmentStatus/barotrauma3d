# Ship water

The ship view draws the stock hull water in 3D. The level, waves, gap flow and water particles all come from the live simulation; the renderer only reads them. Start the sandbox with `.\Start-Barotrauma3DTest.ps1` and press **F8** for the ship view.

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d water'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d water fill 60'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d water at 17.73 0.9'
```

| Command | Result |
| --- | --- |
| `:3d water` | Wet hulls, vertex count, active jets, water particles, whether the eye is underwater, post effect state |
| `:3d water on` / `off` | Draws the water, or leaves flooded hulls dry in 3D |
| `:3d water particles on` / `off` | Splash, spatter, drop and bubble billboards |
| `:3d water post on` / `off` | The underwater distortion and blur |
| `:3d water fill <percent>` | Debug: sets the water in the camera's hull through the stock `Hull.WaterVolume` setter, like vanilla's `editwater` tool |
| `:3d water at <X> <Y>` | Hull, fill, surface and local wave height at a submarine-local point in metres |

## How it works

Source: `ModFiles/TestLauncher/Rendering/HullWater.cs` and `WaterRenderer3D.cs`.

1. **State.** `HullWater` reads `Hull.drawSurface` (the client's smoothed surface) and `Hull.waveY` for each hull every frame. Each hull has one wave column every 32 display units (0.32 m). It also reads `Gap.LerpedFlowForce`, `Open` and `FlowTargetHull` for each gap. Values are converted to submarine-local metres the same way `ShipLayout` converts hulls.
2. **Surface.** It's a heightfield with one row of vertices per stock wave column along X and 8 strips across the room depth. Height is the surface plus the wave, plus vanilla's two-sine wiggle and a small ripple across the depth. It's textured with a greyscale copy of `Content/Effects/waterbump.png`, scrolling, and tinted per vertex from the stock lightmap (`ShipLighting.Shade`). Character splashes already move the stock waves, so they show in 3D without extra work.
3. **Body.** Translucent sheets just inside the back, front and end walls run from the floor up to the wavy edge. End-wall sheets are skipped where another hull continues the room.
4. **Jets.** A gap draws one when its stock flow force passes about 60, and alpha rises up to 400.
   - Doorways and wall breaches: an arcing stream from the source surface down to the target surface.
   - Hatches: a falling column down to the water below.
   - Floor breaches: a fountain.
5. **Particles.** Stock particles in the main submarine's hulls draw as camera-facing billboards when their prefab name contains water, bubble, splash, spatter or drop. They keep their sprite, animation frame, size, rotation, colour and blend mode, and are lit by the lightmap. Each pool slot gets a fixed depth across the middle of the room.
6. **Order.** Water draws after every opaque and glass layer: far to near, alpha blended, reading but not writing depth.
7. **Underwater.** When the eye is below its hull's wavy surface:
   - Every 3D effect turns on fog from 0.3 m to 7 m. The fog colour is the water colour dimmed by the lightmap at the eye.
   - The frame is composited through vanilla's own `WaterShaderPostProcess` technique (`watershader.xnb`, bump distortion and a 4-tap blur), taken from `WaterRenderer.Instance.WaterEffect`. The renderer reads the compiled shader's sampler table to see which texture SpriteBatch must bind to slot 0. The test log reports the result.

Sounds, muffling, flow forces on characters and swimming are vanilla and unchanged.

## Verification

All results are from the Humpback sandbox at 1280×720.

- `:3d water fill 35` in the Command Room spread through the stock simulation to neighbouring hulls. Gap jets appeared, and the status showed up to 7 wet hulls, about 3,000 vertices, 2–6 jets and 130–200 water particles.
- At 60% fill the surface, a crew member standing in water, and splash particles were visible.
- At 100% fill the log reported `Underwater post effect: slot 0 samples the bump map`, and the underwater capture showed the fog and distortion.
- With only emergency lights at round start, the water is dark, as in the 2D view.

Not yet checked: frame time with full ballast tanks, a real hull breach from `explosion`, and how the surface looks from below at the split line.

## Limits

- The stock water shader's refraction is screen-space 2D and can't be used on 3D geometry, so the surface is not refractive. Only the underwater post effect uses vanilla's shader.
- The body is a set of wall sheets, not a volume. Looking down through deep water from above, the floor shows through two layers of tint, not a depth-based falloff.
- Particle depth is per pool slot, not per emitter, so spray from a doorway can spread to about ±0.85 m across the room.
