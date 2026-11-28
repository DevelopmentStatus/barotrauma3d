# Particle effects

The 3D ship view draws the game's own particles (fire, smoke, sparks, muzzle flashes, explosions, debris, blood, tracers) as billboards with their original textures. `Rendering/ParticleRenderer3D.cs` reads the stock particle pool each frame. The stock particle manager still spawns, moves, grows, animates and fades every particle; the renderer only draws them. Water particles inside the Humpback (splashes, spatter, drops, bubbles) stay with the [water renderer](ship-water.md). Water particles outside the hull are drawn here.

## What it copies from vanilla

- **Look:** each particle uses its sprite, its sprite-sheet animation frame, its size (including the grow-in), its rotation and its colour multiplied by its colour multiplier.
- **Blending:** the stock particle textures are not premultiplied. As in the stock draw, the vertex colour is the particle colour scaled by its alpha in all four channels, and the batch blends by source alpha: `NonPremultiplied` for alpha-blended particles and `Additive` for additive ones. The first version assumed premultiplied textures. That added full colour wherever a texture had colour at low alpha, and the shockwave sprite, whose border is white at alpha 58, showed as a large square. The water particles had the same mistake and were fixed the same way.
- **Air or water:** a particle draws only where its draw target allows. It counts as in water outside every hull, or below its hull's water surface. Explosions spawn both kinds, and the water kind is dark smoke.

## Depth

A 2D particle has no depth, so one is chosen when it spawns and kept for its life. A pooled particle that is reused counts as a new spawn, which the renderer detects when its remaining life goes up.

- **Next to the local player:** a particle that spawns within 1.6 m of the local head (a muzzle flash, a weld spark, a wound) is placed in the frame of the turned 3D body. This is the same turn about the head that the body and held items use (`CharacterModels.TurnOf`), so a muzzle flash leaves the 3D gun's side of the body. In first person, the held item is drawn as a view model in front of the camera, so the flash can sit a little away from the view model's muzzle.
- **Inside a hull:** particles spread across the room's depth, by a stable value per pool slot.
- **Outside:** particles stay within 0.3 m of the hull's centre line, where the turrets are.

## Drawing

- **Billboards:** particles face the camera. A sprite drawn more than 2.5 times longer than it is wide (tracers, sparks) instead turns its long side along its 2D direction in 3D, then rolls to face the eye. A spark therefore streaks along its flight path from any view.
- **Light:** additive particles are emissive. Alpha-blended ones take the ship's lightmap inside, and a dim 0.45 outside.
- **Near the camera:** a billboard fades out as the eye gets within its own radius of it, so a large puff or blast at the camera does not cover the view.
- **Order and batching:** particles are sorted back to front after the water and before the first-person foreground. They read the depth buffer without writing it, and fog fades additive particles to black and the others to the fog colour. Runs of the same texture and blend draw together, from private vertex and index buffers, up to 4096 particles. Particles more than 90 m from the eye are skipped.

## Commands

| Command | Result |
| --- | --- |
| `:3d vfx` | Reports how many particles were drawn last frame, how many sit in the local body's frame, and how many were too far away |
| `:3d vfx list` | Lists the particle kinds drawn last frame, most numerous first |
| `:3d vfx on` / `:3d vfx off` | Turns the particles on or off. `on` also clears a failure |

## Verification

On Steam build `1.13.5.0` with cheats on, `explosion 150 0 0 0 0` (no force or damage) at the Captain drew sparks, explosion debris, explosion fire, explosion smoke, smoke and a shockwave (`:3d vfx list`). After the blending fix, the frames showed no square, and the sparks streaked along their paths. In the periscope view, the same command outside the hull drew the water kinds only: an underwater explosion flash, bubbles, rising bubbles and debris, with no air fire or shockwave. A railgun shot drew its muzzle flash, its tracer to the cursor and the shockwave ring at the turret. Fire from a burning room, welding sparks and hand-held weapon muzzle flashes have not been captured yet.
