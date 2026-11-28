# Ambient creatures

The level's stock background creatures (`Content/BackgroundCreatures/BackgroundCreaturePrefabs.xml`) swim in the open water on both sides of the swim lane, not on a 2D parallax layer.

- **Data**: `AmbientCreatureCatalog` reads `BackgroundCreaturePrefab.Prefabs` by reflection when a level loads: sprite or deformable sprite, light sprite, speed, wander, school size and radius, cohesion, depth band, rotation and flipping flags, `MaxCount`, flash timing, and `GetCommonness(LevelData)` for biome weighting. Species with zero commonness in the current level are left out, as in vanilla. The number of schools follows the biome's `BackgroundCreatureAmount` (80 gives 12 schools, 0 gives none).
- **Depth**: stock parallax depth 0–10000 maps to 4–34 m beyond the hull's half-depth, on one side of the centre plane per school.
- **Size**: stock pixels × `scale` ÷ 100 m. Creatures under 4 m wide are doubled so they still read at 10–35 m.
- **Movement** (`AmbientCreatures`): wander, cohesion and alignment within each school, separation by body width, depth wander inside the band, half the level current, and rock avoidance. Avoidance probes the exterior terrain's clearance field (`ExteriorTerrain.Clearance`) ahead of each creature about three times a second. Turns are smoothed and speed is clamped.
- **Spawning**: schools spawn 34–55 m from the eye, are checked for open water, and fade in. They fade out past 78 m. The first frames and camera jumps over 60 m prepopulate the area from 8 m out. The cap is 400 creatures.
- **Rendering**: each creature is an upright camera-facing quad split into an 8 × 2 grid and turned toward its on-screen heading. Fish swim with a tail wave; creatures that don't rotate (jellyfish and similar) breathe like vanilla's inflate deformation; large ones and lightning drift. Body sprites are alpha-blended back to front with the exterior fog. Light sprites are drawn additively. Lightning flashes on vanilla's interval.
- **Draw order**: through closed glazing the creatures are part of the backdrop, drawn before the depth clear. Outside, at an open hatch and in the turret view, they draw after the hull so depth testing against it works.

Debug commands: `:3d exterior fish` (status and species list), `:3d exterior fish on`, `:3d exterior fish off`. The catalog summary is also written to the log when a level loads.
