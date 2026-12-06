# Phase 4 Humpback interior

Start the windowed sandbox with `.\Start-Barotrauma3DTest.ps1` and press **F8** to enable the 3D ship view. Move the mouse to look around and press **F9** to release or recapture it. Use **WASD** to walk relative to the camera. Open the lower exterior hatch in the airlock to see the terrain, then swim out. **W/S** swim where you look, **A/D** strafe, and **Space**/**Ctrl** rise or sink. Outside, you can swim up to 4 m in front of or behind the hull and pass the ship there. The stock HUD remains active.

Use the workspace debug sender to select and inspect the view:

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d ship'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d shipinfo'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d exterior'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d portal -6.96 0.32'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d capture'
```

The portal command reports the opening nearest the given submarine-local X/Y in metres. The capture goes to `build/test-game/humpback-ship.png`. `:3d room` still opens the Engine Room demo. The full-ship view also runs the [Phase 5 sprite layer](ship-sprites.md) and the [Phase 7 lighting](ship-lighting.md). When the [3D prop models](ship-props.md#in-the-renderer) are found, doors, hatches, ladders, wall items and docking parts use them instead of sprites (`:3d props off` restores the sprites). Rooms are 4.4 m deep; `:3d roomdepth <metres>` changes that. Use F8 for the existing 2D interaction view.

## Geometry and caching

The renderer snapshots the main submarine's loaded hull rectangles and connected gaps. It groups overlapping hull boundaries on the same plane, cuts the wall or deck at each associated gap, and gives the interior a consistent 2.90 m visual depth. Actual stock background structures select the wall textures by overlap with each hull. The opposite wall mirrors the texture horizontally.

Doors and hatches have cached panel meshes whose visible size depends on the original component's live opening state. Stock ladder and stair sprites mark vertical routes; with the prop models, ladders use models and stairs get generated grate steps between sprite-cut stringers (see `ship-props.md`). The renderer never opens or closes a door. Hull geometry stays in submarine-relative coordinates, and the camera subtracts the submarine's current world translation each frame. Humpback uses the game's fixed-rotation submarine body.

Static surfaces upload once per sandbox or graphics device reset, grouped by texture and tint. A single door changing state changes its draw transform. It does not rebuild the room geometry.

## Underwater exterior

The 3D view starts preparing terrain and debris as soon as it loads. An opening exterior hatch prioritizes nearby chunks on its outward side. If a chunk is still building, the opening shows water haze. The terrain and ship share a depth buffer, so the hatch panel covers the opening as it moves. Closing it keeps nearby chunks cached. Use `:3d exterior` to check the cache and `:3d exterior reload` to repeat a cold reveal.

Marching cubes builds rock from the stock solid level cells, including the seafloor and abyss islands. The existing XY collision outline runs through the diver's Z range unchanged. Deeper into the scene, seeded 3D gradient noise (`Noise3D.cs`) adds broad domain-warped buttresses, ridged crags and fine roughness, and wreck fragments sit on the slopes. Voxels are 0.5 × 0.5 × 1 m. Normals come from the density gradient, so the rock shades smoothly. Vertex colours hold the albedo only: patchy stone, silt on up-facing ledges, and darker crevices. Stock background decorations use world-space sprite cards. The cave, cards, and debris remain anchored to the level as the ship travels.

The rock shader (`Shaders/Terrain.hlsl`, compiled by `Shaders/Build-Shaders.ps1`) lights the rock with faint light from the surface, so undersides and overhangs go dark. It adds a slow caustic web on up-facing rock and up to four lamps: the diver's suit lamp and flashlight, glowing creatures nearby, and warm light from an open hatch. Its exponential-squared fog absorbs red first. `UnderwaterLook.cs` holds the shared haze colour and fog, and the ship's linear fog matches it outside. Plants grow on the rock (`ExteriorTerrain.Flora.cs`): seagrass tufts and kelp on floors and ledges, branching coral and tube sponges on slopes, and glowing bulbs that also cling to walls. Noise patches alternate dense meadows with bare rock. Nothing grows within 1 m of the room depth, so no plant pokes through the hull. Vertex alpha packs a sway and a glow value. The shader bends plants in a slow surge that ripples across a meadow, and the bulbs light themselves. `:3d exterior` reports the plant count. Drifting marine snow surrounds the diver in open water as soft round motes, rides the level's `WaterParticleVelocity` current, and glints in lamp beams. Use `:3d exterior snow on|off` to toggle it. `:3d exterior` also reports the last chunk build time and the lamps on the rock.

The camera carries its yaw, pitch, and depth through the hatch and into open water. In free swimming, the first-person view banks slightly during sideways strokes. Under **Mod Settings → Barotrauma 3D → Camera**, **Swimming camera follows head tilt** can align the top of the view with the swimmer's head. It is off by default. **Swimming body drift** is on by default and eases the torso away from the camera during steep looks and backstrokes while head tilt is off. Your look input controls aim and swimming direction in either mode. `:3d pose` reports the current roll.

## Verification

The live Steam build `1.13.5.0` produced 18 hulls, 26 cut openings, 20 live door or hatch panels, six ladder or stair markers, and 15 static batches. Mid-round toggling restored vanilla and resumed the ship renderer.

A temporary offline fixture sampled a route from the Engine Room through central access and medbay to the Command Room and upper docking deck. It moved the controlled character to those checkpoints and drove one stock door and one stock hatch through their closed and open states. The camera stayed in the corresponding hull, and the renderer reported both panels at 0% and 100%. A stationary crew member's head moved 259 display units vertically in world coordinates while the camera's submarine-local Y stayed at 0.87 m.

Walking and climbing this route without the fixture remains an interactive check.

## Door occlusion regression

The initial door pass read existing depth and left it unwritten, so a farther panel could draw over a nearer closed panel. Doors, hatches, and traversal sprites now use a cutout shader and write depth. Transparent atlas pixels are discarded.

An in-game fixture held the camera stationary and captured all four open/closed combinations of two aligned doors. Opening the far door produced zero RGB change in the central image region when the near door was closed. With the near door open, the same change produced a mean difference of 30.4 per RGB channel on the 0–255 scale.
