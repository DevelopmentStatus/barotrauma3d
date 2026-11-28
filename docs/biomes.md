# Biomes in the 3D exterior

Barotrauma has five main biomes plus the end zone. In 2D, each biome gets its look from its level colours, its wall textures and its level objects. The 3D exterior now does the same through a per-biome look in [BiomeLook.cs](../ModFiles/TestLauncher/Rendering/BiomeLook.cs). Inspect a biome with:

```powershell
.\Start-Barotrauma3DTest.ps1 -Biome HydrothermalWastes
```

Use `:3d turret select 0` to look outside through a periscope, or swim out of the sub. `:3d exterior` reports the loaded level, and the log line `Exterior level …, biome look …` names the look in use.

## Design notes from the wiki and developers

Under Europa's surface ice, trenches run down into the moon. The deeper a crew goes, the warmer the water and the more life there is. The Cold Caverns near the top are relatively safe and well settled. The Hydrothermal Wastes at the bottom are crowded with aggressive fauna and have almost no human settlements. Sources: the [Biomes wiki page](https://barotraumagame.com/wiki/Biomes) (pasted by the user, since the wiki blocks automated reading) and the developers' [environment overhaul preview](https://devtrackers.gg/barotrauma/p/402b9a39-sneak-peek-the-environment-overhaul).

| Biome | Developer summary | Wiki details used in the 3D design |
|---|---|---|
| Cold Caverns | icy | Colonies of feathered tubeworms on the walls; ice spires |
| Europan Ridge | temperate | Rocky pack ice dotted with unknown flora; strong currents; webs on ceilings; floating icebergs; purple-pink sonar flora |
| Aphotic Plateau | mushroom gardens | Many monsters, little settlement; garden levels with more caves |
| The Great Sea | crushing depths | Little or no floor above the abyss; floating rocks with piezo crystals; ice spires jutting from the walls; drifting ice boulders |
| Hydrothermal Wastes | fiery views | The deepest and most hostile biome; volcanoes |

## How each biome looks in stock

The values come from `Content/Map/Biomes` in game build 1.15.33.2. Colours are RGB 0–255.

| Biome | Difficulty | Ambient light | Background | Background texture | Wall texture | Character |
|---|---|---|---|---|---|---|
| Cold Caverns | 0–15 | 4,6,8 | 0,0,5 | 0,25,40 | dark blue-grey, frosted edge | Icy blue water. Translucent teal ice chunks in the background, ice spires, ice and crystal caves |
| Europan Ridge | 15–35 | 4,16,4 | 0,20,15 | 4,16,4 | near-black, green specks | Green water. Lush reef of mossy mounds, orange-red coral, swaying imp's claw and tangle bush, rock, forest caves |
| Aphotic Plateau | 35–50 | 10,10,0 | 4,2,1 | 60,60,0 | dark brown | Olive-brown gloom. Ochre sponges, mushroom-like mounds, spiky bushes, mushroom and forest caves, ballast flora spores |
| The Great Sea | 50–65 | 4,6,8 | 2,4,5 | 8,16,20 | grey-black speckle | Dark steel-blue open water. Pale cracked boulders, black spiky crystalline edge rock, lightning, thunderclouds, ice clouds, bioluminescent algae |
| Hydrothermal Wastes | 65–80 | 32,8,0 | 16,8,0 | 128,64,0 | black rock with glowing orange lava cracks | Orange murk. Lava vents, black smokers, devil spikes, fleshy growths and blistered hearts, upward current (0, 25) |
| End zone | any | 8,4,16 | 8,4,16 | 16,8,30 | reuses the Hydrothermal Wastes walls | Violet. Its own background and edge chunks only; darkened particles |

Transition levels between biomes (`coldcavernstransition`, `ridgetransition`, `plateautransition`, `greatseatransition`) blend the neighbours' colours and objects.

### Caves by biome

| Cave | Found in |
|---|---|
| Ice cave | Cold Caverns |
| Crystal cave | Cold Caverns, Great Sea (basic levels) |
| Rock cave | Cold Caverns, Europan Ridge, Hydrothermal Wastes |
| Forest cave | Europan Ridge, Aphotic Plateau |
| Mushroom cave | Aphotic Plateau |
| Bioluminescent cave | Great Sea, Hydrothermal Wastes |

### Background fish by biome

Fish come from `BackgroundCreaturePrefabs.xml`. The 3D ambient creatures already use these weights (see [ambient-creatures.md](ambient-creatures.md)).

| Biome | Main background creatures |
|---|---|
| Cold Caverns | Obsidianfish, Ferrulus, a few Decaporoid and Illusoroid |
| Europan Ridge | Decaporoid, Illusoroid, Thistlefish, Flutterfish, Tatterfish, Crawless |
| Aphotic Plateau | Devilstail, Ashacle, Tatterfish |
| The Great Sea | Charyb, ice clouds, bioluminescent algae, lightning, a rare Behemoth |
| Hydrothermal Wastes | Devilstail and Ashacle only |
| Everywhere | Irma and glowing jellyfish |

## Stock set dressing and its 3D treatment

Stock places level objects at a parallax depth. Background chunks sit far back (500–3500), plants sit at 1–20, and edge chunks sit at −1 to 1, in front of the wall.

| Objects | Biomes | 3D today |
|---|---|---|
| Lava vents, black smokers, devil spikes, sonar flora, webs, ice and crystal shards, stalactites, mushroom bulbs, cave vents, forest roots | Hydrothermal, Europan, Aphotic, caves | Modelled solids ([HazardMesh.cs](../ModFiles/TestLauncher/Rendering/HazardMesh.cs)) |
| Reefs, imp's claw, tangle bush, Aphotic plants, spiky bush (depth 1–20) | Europan Ridge, Aphotic Plateau | Flat sprite cards, 7–8 m behind the wall plane, in the biome's card tint |
| Background chunks (depth 500–3500) | all | Flat cards near 52 m, mostly lost in the fog |
| Edge chunks (depth −1 to 0), Hydrothermal growths and blistered hearts (−1 to 1) | Cold, Europan, Aphotic, end zone, Hydrothermal | Front-layer copies are skipped |

## The 3D biome look

### Terrain shape

The stock 2D outline differs from level to level, but the 3D rock grown around it used one recipe for every biome. Each biome now has its own relief (`TerrainRelief` in [ExteriorTerrain.cs](../ModFiles/TestLauncher/Rendering/ExteriorTerrain.cs)):

| Biome | Relief | Shapes |
|---|---|---|
| Cold Caverns | Glacial | Smooth ice-carved masses, vertical fluting, scalloped hollows |
| Europan Ridge | Reef | Sharp ridge crests, fractured flat-faced pack-ice slabs, lumpy growth |
| Aphotic Plateau | Terraced | Flat-topped shelves stacked every 5 m |
| The Great Sea | Abyssal | Huge smooth swells with sparse pale ice spires |
| Hydrothermal Wastes | Volcanic | Pillow-lava lobes and vertical chimney pillars |
| End zone | Alien | Heavily warped, folded forms |
| Modded biomes | Classic | The original buttresses, crags and roughness |

### Entrance formations, cave plugs and wrecks

The landmark rock in each level's approach is also biome-specific (`Formations` in [ExteriorTerrain.cs](../ModFiles/TestLauncher/Rendering/ExteriorTerrain.cs)). Every set stays behind the swim lane and keeps the recess that opens toward the lower hatch.

| Biome | Entrance formations | Breakable cave plugs | Wreck scrap |
|---|---|---|---|
| Cold Caverns | Smooth fluted ice shelf hung with icicles, polished arch, rounded ice mound | Polished ice with shallow scallops | Frosted |
| Europan Ridge | Shelf and buttress broken into pack-ice slabs, arch crusted with growth, a floating iceberg beside the approach | Stepped ice facets with a lumpy crust | Lightly frosted |
| Aphotic Plateau | Two flat-topped mesas with stepped sides | Horizontal bands | Silted |
| The Great Sea | No floor: a floating rock island bristling with ice spires, under a vast smooth arch | Smooth, almost glassy | Unchanged |
| Hydrothermal Wastes | Pillow-lava shelf, arch, and a volcanic cone with an open crater | Bulging pillow lava | Scorched |
| End zone | The classic set, bent through a strong warp | Swirled folds | Stone-stained |
| Modded biomes | Classic shelf, arch, roots and buttress | Classic ripples | Unchanged |

### Stock wall textures and water atmosphere

The 2D level draws each biome's `LevelWall.png` across its rock, tiled at one texel per display unit (a 1024 px texture repeats every 10.24 m). The 3D rock now samples the same texture, projected along all three axes so curved rock doesn't stretch it. The texture's light-dark detail modulates the rock colour. In the Hydrothermal Wastes and the end zone, the texture's warm, saturated texels (the lava cracks) glow. The shader packs these settings into spare components because feature level 9_3 pixel shaders are limited to 32 constant registers (see [Terrain.hlsl](../ModFiles/TestLauncher/Shaders/Terrain.hlsl)).

Each biome also has a water-particle texture (`BackgroundParticles.png`). Stock draws it over the background in four parallax layers that drift with the level's current. It carries most of the biome's atmosphere:

| Biome | Water particle texture |
|---|---|
| Hydrothermal Wastes | Vertical orange light shafts and drifting murk, rising with the 0, 25 current |
| Europan Ridge | Streaked specks |
| Aphotic Plateau | Green murk with bright specks |
| Cold Caverns, The Great Sea | Sparse single specks |
| End zone | Dark mottled clouds, at scale 2–3 |

[WaterParticleLayers.cs](../ModFiles/TestLauncher/Rendering/WaterParticleLayers.cs) draws the same texture on four vertical planes 5, 12, 21 and 33 m behind the simulation plane. The planes are anchored to the level, tiled at stock's scale, tinted with `WaterParticleColor`, drift with the current and fade with the fog. They use additive blending and depth testing, so rock in front hides them. `:3d exterior layers` reports them, and `:3d exterior layers off` turns them off.

### Darkness and lamp light

Like stock's 2D light map, the water and everything in it are dark unless something lights them. Every powered turret searchlight (a cone light fixed outside the hulls) lights the exterior with its own visible beam, as do the controlled turret's periscope lamp, carried lights and the open hatch. Each biome's tuned colours are its full-strength look. They're in Settings → Mod Settings → Barotrauma 3D → Water. In the test launcher, use `:3d lighting set <Name> <value>` and check them with `:3d water`.

| Setting | Default | What it changes |
|---|---|---|
| `UnlitWaterLight` | 0.25 | Brightness of the open water where no lamp shines: the biome's haze, fog colour and particle layers. Lamps light the murk to full brightness regardless. |
| `UnlitSurfaceLight` | 0.30 | How much of the biome's light from above and below reaches rock and background cards where no lamp shines. The water's haze and particle layers are unaffected. 1.00 is each biome at full brightness. Lamps, glowing plants and lava cracks are unaffected. |
| `WaterLampScatter` | 1.00 | How strongly lamps light the suspended murk and particle layers, and how visible a searchlight beam is. |
| `WaterLayerBrightness` | 1.00 | The biome's water particle layers, such as the Wastes' light shafts. 0 hides them. |
| `WaterFogDensity` | 1.00 | How quickly things fade into the water. |
| `UnderwaterBrightness` | 40% | Dims the unlit water haze, rock ambient, background cards and the particle layers' unlit base, on top of the two settings above. Lamps, carried lights and their beams stay at full strength, as in 2D. |

Inside a beam the scene returns to the biome's full brightness. The particle layers also draw an untextured haze lift, the biome's full haze minus the dark unlit haze, scaled by the lamps' light. Searchlights use vanilla's cone like every spot light (half brightness at 14 degrees from the aim, gone by 30). Their aim has Z exactly 0, which tells the rock shader to test the cone in the simulation plane, so rock in front of and behind the plane is lit all along the beam. Searchlights also join the ship's item light passes, so they light the hull and docked outposts.

The particle layers are lit grids. Each vertex takes the unlit water light plus every exterior lamp's range falloff and spot cone, measured in the simulation plane as stock's light map does, so each layer shows a beam's whole cone in the biome's colours.

### Colour, light and plants

Each look sets:

- The water haze (clear colour and fog), the light from above and below, the caustic strength and how fast red fades with distance.
- The rock and silt albedo, frost patches (heavy in the Cold Caverns, lighter on the Europan Ridge), and glowing veins in Hydrothermal Wastes (orange) and the end zone (faint violet).
- The tint of stock background cards.
- The mix and colours of the procedural flora: seagrass, kelp, coral, sponges, glowing bulbs, glowing mushroom stands (Aphotic Plateau) and feathered tubeworm colonies (Cold Caverns, some on the Europan Ridge).

| Look | Water and light | Rock | Flora |
|---|---|---|---|
| Cold Caverns | Icy blue, strong caustics | Blue-grey with rime, pale silt | Sparse; tubeworm colonies, frosted coral, cyan glows |
| Europan Ridge | Green, caustics | Green-grey with frost patches | Lush kelp and grass, orange-red coral, a few tubeworms |
| Aphotic Plateau | Dim olive, faint caustics | Ochre | Mushroom gardens with glowing gills, sponges |
| The Great Sea | Dark steel blue, almost no caustics | Grey, with pale ice spires | Bare, grey coral, many cold glows |
| Hydrothermal Wastes | Orange murk, lit from below, no caustics, little red loss | Black ash with lava veins | Almost no plants, rust spikes, orange glows |
| End zone | Violet gloom | Violet-grey, faint violet veins | Glows only |

Modded biomes recolour the Cold Caverns look toward their level's background texture and ambient colours.
