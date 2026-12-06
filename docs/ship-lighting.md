# Phase 7 ship lighting

The full-ship view uses Barotrauma's own lighting. Lamps, emergency lights, hull ambient light, light sprites, shadows from walls and closed doors, and the halo around the controlled character all come from the game's light pass. Power, flicker, pulse and blink follow the live simulation. Start the windowed sandbox with `.\Start-Barotrauma3DTest.ps1` and press **F8** to enter the ship view.

Run these commands from a separate PowerShell window in the workspace.

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d lighting'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d lighting compare'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d lighting at 17.86 0.87'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d lighting off'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d lighting on'
```

| Command | Result |
| --- | --- |
| `:3d lighting` | Reports the state, light camera zoom, lightmap resolution, refreshed light count and update time |
| `:3d lighting compare` | Prints vanilla's player-view lightmap next to the 3D lightmap at five points along X through the camera |
| `:3d lighting at <X> <Y>` | Reports the lightmap value and scene multiplier at a submarine-local point in metres |
| `:3d lighting off` / `on` | Switches between the lit view and the earlier flat tints in the same round |

The game's own `lights` console command disables vanilla lighting. The 3D view then uses flat tints too, matching the unlit 2D view.

## How it works

Vanilla clears a screen-sized lightmap to each hull's ambient colour, adds every light's texture and light sprite with wall shadows, and multiplies the world by twice that map.

1. Before the vanilla world draws, the renderer calls the stock `LightManager.RenderLightMap` once more with a private `Camera`. The camera stays on the submarine's centre at a zoom that frames every hull with a 1 m margin. In the 1280×720 sandbox this is zoom 0.291, or 3.4 cm per lightmap pixel.
2. Vanilla updates blink, pulse and flicker only for lights in its own view. Before the extra pass, the renderer runs the stock `LightSource.Update` for every enabled lamp on the main submarine with the light manager's clock. Unpowered lamps keep zero brightness because their colour alpha follows the supply voltage.
3. The camera moves with the submarine, so each vertex has a fixed lightmap coordinate. Walls, decks and trim draw with `DualTextureEffect`, which multiplies the surface by twice the lightmap like vanilla. Each coordinate stays two lightmap pixels inside its hull, because vanilla stencils walls black into the map.
4. A wall or deck shared by two hulls has one face per side, 1 cm into each hull. Each face reads its own room's light, so a lit room does not light the floor of a dark room above it.
5. The lightmap is downsampled to 320×180 and read back every four frames. Characters take their tint from that copy at each vertex. Loose (dropped) and held item models are shaded per vertex: the copy at each vertex's own position, plus the 3D lights that reach the item's box with a Lambert term on the vertex normal (`ShipLighting.SampleSolid`). A lamp or flashlight lights the side of a dropped item or gun that faces it, and the rest stays in the room's ambient. Wall-mounted props, ladders, stairs, grates, and door and hatch models read the full lightmap per pixel. A door or hatch fills the gap between two hulls, which the map leaves unlit, so each face reads the room on its own side (the point is pushed 12 cm past the gap). A damaged leaf keeps the crack and hole shader, with one tint per vertex. Panels of openings without a model take one tint at their centre.
6. Vanilla then renders its own lightmap for the player view as usual. The extra pass leaves the 2D view, HUD and simulation unchanged.

### Wall opposite the props

The 2D view shows only the back wall, where props are mounted. The lightmap has no depth, so the shaped highlights and light sprites of props would repeat on the opposite wall. That wall and its trim instead read an 80×45 copy of the lightmap, about 55 cm per pixel. It keeps the room's colour and brightness without the prop-shaped detail.

### Screen size

Lightmap coordinates are baked for the screen size the light camera frames. When the back buffer size changes, the renderer rebuilds the ship geometry and lighting.

### Carried and loose item lights

Vanilla draws a flashlight, diving suit, scooter or gun light as a flat cone into the lightmap. Projected onto 3D walls, that cone would land on the back wall, pointing the way the 2D character faces. Instead, every frame the renderer takes the four nearest lights that are attached to a physics body (held, worn or loose items, and glowing limbs) out of the extra light pass. It draws them as real 3D lights:

- A held item posed in 3D (see [held items](character-models.md#held-items)) shines from its muzzle or front tip along the item. For the controlled character that is the first-person view model, so the beam follows the view.
- A light on a modelled character's body, such as a diving suit's helmet lamp (attached to the head limb), keeps vanilla's position and aim, which follow that limb. It is lifted onto the posed 3D model with the same transform as the character's limbs (`EntitySprites.PosedBody`: body yaw, swim tilt, ladder or seat turn, and depth). So it shines from the helmet along the head's facing, for you and for other divers, and not from the camera. Without character models, the controlled character's lights fall back to just below the eyes, along the view. Loose items' lights use their 2D position and rotation at mid-depth.
- Vanilla's underwater scooter is lit only while aimed (right-click). Its battery powers it through `OnSecondaryUse`, and without that its voltage drains to 0 within about a second, so its light colour is 0 and the 3D pass skips it as too dim. `:3d lighting sources` shows this.
- A light whose texture is a cone from one edge (origin x below 0.25) is a spot with vanilla's cone profile: a smoothstep in angle from full brightness on the axis to nothing at 30°, half at 14°. That matches `lightcone.png`, which flashlights, scooters, diving suits and turret searchlights all draw. Shaders and the CPU tint paths (`ItemLights.Cone`) measure the angle as sqrt(2 − 2 cos), which stays within 1% of radians in that range. Others, including lamps with centred textures, are point lights. The colour includes flicker, pulse and power.
- Brightness falls off with distance as vanilla's textures do (`ItemLights.Falloff`, matched in every light shader). A cone light reaches 1.25 × vanilla's `TextureRange`, because `lightcone.png` is drawn 2 × `range` long and fades out at about 1.9 × `range`. It holds full brightness to 60% of that reach, then fades to nothing with a smoothstep. A point light falls off as about (1 − d/range)^1.5, within the spread of `pointlight_rays`, `_bright` and `_bounce`. Before this, a smooth curve that dropped to 37% at half range left everything a metre or two from a diver's lamp at about a third of its 2D brightness.
- Level 9_3 pixel shaders have 32 constant registers, and HullDamage's lighting pass uses all of them. So the cone fade factor (2.5, `ItemLights.ConeFade`) is sent in each spot light's fourth colour component, the cone's own smoothstep is written out by hand, and HullDamage adds every light slot (unused ones have no colour) instead of testing the light count.
- Walls, authored wall panels, decks, trim and wall-mounted props draw a second additive pass with `Shaders/ItemLights.hlsl`. Wall panels preserve their sprite tint, alpha and layer order. The pass uses a per-pixel facing test. Loose sprites and characters sample the light per vertex.
- The shader is compiled by `Shaders/Build-Shaders.ps1` (fxc, feature level 9_3, which is the game's Reach device) and embedded in the hook. `ItemLightEffect` wraps it in MonoGame's MGFX v8 container at run time. If the effect cannot be created, the lights go back into the 2D pass.
- Any carried lights beyond four stay in the 2D lightmap.

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d lighting items off'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d lighting items on'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d lighting equip divingsuit OuterClothes'
```

`:3d lighting` lists the active 3D lights. `:3d lighting sources` lists every stock light within 5 m of the viewer and every light the controlled character carries, with its enabled state, brightness, colour and range, and whether the 3D pass takes it or why it skips it. `:3d lighting equip <identifier> <slot>` is a test helper that moves an item from the controlled character's inventory into a slot such as `RightHand`, `RightHand,LeftHand` (two-handed) or `OuterClothes`. Given another carried item instead of a slot, it puts the first item inside it: `:3d lighting equip batterycell flashlight`.

### Screen and lamp glows

A stationary light with a glow sprite (a console screen, a lamp bulb) is shaped like the thing that casts it, so the flat lightmap would stamp that shape onto every wall through the room's depth. The renderer takes those sprites out of the extra light pass and draws them on their own layer:

- Props and items read the stock map plus the sharp glow layer, so a console's screen image (which is its glow sprite) still shows.
- With the **glow layer** (the default), walls, decks and ceilings read the stock map plus a wide blur of the glow layer: a faint wash of each screen's colour, with no shape.
- With **real 3D lights**, the nearest glows (on screen first) are point lights 55 cm in front of the back wall instead, drawn in extra additive passes of four lights each, and the walls get no glow layer.

### Lamps with real 3D lights

A lamp's light in vanilla's map is a flat 2D cone, so the 3D view paints the same cone on the back wall, the front wall and across the floor. With real 3D lights on, the nearest lamps (any stationary light with a range, up to `Real3DLightCount`, on screen first) are drawn as 3D lights instead and taken out of the extra light pass:

- Each sits 55 cm in front of the back wall at its 2D position, with vanilla's colour, brightness (flicker, pulse, power) and drawn range. Lamps are point lights: their vanilla textures (`pointlight_bounce`, `pointlight_rays`) are centred gradients. Only a light whose texture origin sits at an edge (`lightcone.png`, the diving helmet's light, searchlights) is a spot along vanilla's rotation. Treating every textured light as a spot once turned each ceiling lamp into a narrow downward beam.
- **Searchlights are found by item.** A searchlight (`Items.Exterior`: room-unconfined, searchlight reach, its own beam and shadow map) is a cone light of a LightComponent on an item that has a Turret component and sits outside every room. `ItemLights.TurretLights` rescans the items for these when the item count changes and every 300 frames. Before, any cone light outside every room's box counted. A docked outpost's ceiling spotlight, whose light sits in the ceiling above its room, was then treated as a searchlight: no room clip and searchlight reach, so its light and beam crossed the floor into the docked submarine below.
- **Lamps keep to a room.** Every other stationary light, surface light and beam/glow alike, is confined to its room (`ItemLights.LampClip`). That's its hull's box, grown through open room-to-room gaps. A lamp mounted just outside every box uses the room 0.25, 0.5 or 1 m along its beam (cone lamps), or else the room that distance above, below or beside it. The beam shader clips each view ray to that box in X and Y (`Room`, c13, a slab test). Lamps have no shadow map unless **Flashlight and lamp shadows** gives them one, so without the clip a ceiling spot's beam or a flooded room's lamp glow would cross into the next room. `MarchPS` is at 509 of 512 instruction slots with the clip.
- Each lamp is confined to a room box that covers its hull, the hulls linked by open gaps, and the slabs of closed doorways. The box is rectangular, so enabling shadows also helps at corners where the box covers a surface outside the lamp's line of sight.
- Lamps past the count (**3D light count**, `Real3DLightCount`, default 64) or the distance (**3D light view distance**, `Real3DLightDistance`, default 80 m, up to 300 m) stay in the flat map, so far rooms keep the old look. Hull ambient light stays in the map.

In **Mod Gameplay Settings → Barotrauma 3D → Graphics**, enable **Flashlight and lamp shadows** to have hull walls, decks, ladders, traversal pieces (grates and stairs keep their holes), door and hatch panels, props, and characters and creatures block nearby 3D lights. The option defaults to off. With it enabled, nearby lamps use 3D lighting even if **Real 3D screen and lamp lights** is off. **Shadow-casting lights** (`ShadowLightCount`, 4–32, default 16) sets how many lights cast shadows at once, carried lights first. **Shadow view distance** (`ShadowDistance`, 5–300 m, default 60) sets how far from the viewer a light, plus its own range, can be and still cast; farther lamps still light in 3D, without shadows. Searchlights always cast for their beams. In the test launcher, use `:3d lighting set LightShadows 1` to enable shadows and `0` to disable them, and `:3d lighting set ShadowLightCount 24` or `:3d lighting set ShadowDistance 120` to change the limits.

### How the shadows work

Each shadow-casting light renders a 6-face cube of radial depth into one colour atlas: one row per light, `ShadowLightCount` rows (carried lights first, then lamps on screen and nearest). Faces are 256 px up to 16 rows (1536×4096). With more rows the faces shrink to fit feature level 9_3's 4096 px limit (192 px at 21 rows, 128 px at 32), so each shadow is a little softer. The atlas is rebuilt when the count changes. Distance is packed into two 8-bit channels because the game's Reach device can't sample depth textures. Surfaces lit by the 3D light passes compare their own distance from the light with the atlas. A spot light skips the faces behind its cone.

- The hull, ladders, traversal pieces and door panels draw with the hull-damage shader's `ShadowDepth` technique.
- Props and characters draw with `Shaders/ShadowCaster.hlsl` (`ShadowCasterEffect`). Props use one instanced draw per mesh primitive per face, reusing the instancing buffers. Characters are skinned on the GPU from their bone palette. Both use the previous frame's queue, because the atlas renders before this frame's sprites are posed. Props are recorded before view culling, so a prop behind the camera still casts into view.
- Every surface tests its own pixel against the cube map, so a shadow wraps over whatever it meets: the floor, a bunk, then the wall. It is never a flat silhouette on one plane. Walls, decks, grates, door panels, props and wall sprites receive per pixel in their additive light passes. GPU-skinned characters and creatures do too (`SkinnedLights` / `SkinnedShadowedLights` in `Shaders/Skinned.hlsl`): their bone palette keeps only the stock lightmap, and the 3D lights are added per pixel with a slightly wrapped Lambert term. A character standing in another's shadow, or in a doorway's, darkens. Each pass draws only the limbs its lights reach. Held and loose items, glass and CPU-skinned models still take the 3D lights per vertex, without shadows.
- A prop whose box holds the light, such as a lamp's own fixture, and a limb within 35 cm of the light, such as the hand holding a flashlight, don't block that light. First-person arms, glass and CPU-skinned models don't cast.
- `:3d lighting` reports the shadow pass's CPU time, the prop copies and draws, the skinned draws, and each shadow light.
- **Shadow edge softness** (`LightShadowSoftness`, 0–3, default 1; 0 is hard edges with one sample) softens the edges like a contact-hardening PCSS. Four taps find the average blocker depth. Then nine taps blur by the penumbra a light of real size would cast across the gap: 8 cm for carried lights and 25 cm for lamps, times the setting. Shadows stay sharp where a foot meets the floor and blur on the wall behind. In the test launcher, use `:3d lighting set LightShadowSoftness 0`.
- Carried spot lights also spill dim light past their cone: 30% of the hotspot, fading out at about 63°. Without it, a beam aimed level leaves the floor ahead almost unlit, so a character's shadow showed only on the wall and floated there. Lamps keep vanilla's cone.

The ±X cube faces must be looked up with the same handedness as `Matrix.CreateLookAt` renders them. Before this was fixed, shadows along the ship's length were mirrored in depth and didn't line up with their light.

### Volumetric beams

Spot lights show a visible beam in the water or air they cross: flashlights, scooters, diving suit lamps, turret searchlights and the periscope lamp. One shader (`Shaders/VolumetricBeams.hlsl`, wrapped by `VolumetricBeamEffect`) draws all of them. The beams differ only in colour, range and the medium they cross.

- **Shape from vanilla.** Every vanilla spot light draws the same cone texture, `Content/Lights/lightcone.png`. `divinghelmetlight.png` has the same profile. Measured from the texture, brightness is full on the axis, half at 14° and gone by 30°, following a smoothstep in angle. Along the axis it holds full brightness to about 1.1× the light's `range` and fades out by about 1.9×, because the texture is 2 × `range` wide. Relative to `TextureRange` (1.5 × `range` for an origin at the edge), that is 0.75 to 1.25. Beams and surface lights share this profile. Vanilla ranges are 8 m for a flashlight, 5 m for a scooter, 2 m for a diving suit and 25 m for searchlights and turret lights. Turret lights are tinted 1.0/0.8/0.8.
- **Depth view.** Before the scene target is bound, `VolumetricBeams` draws a half-resolution radial depth view of the camera with the shadow atlas's depth shaders: hull, ladders, door panels, props, characters and exterior rock (the loaded terrain chunks plus standing cave plugs and spires, drawn position-only by `ExteriorRenderer.Shadows.cs` through `ShadowCaster.hlsl`'s Rock technique). So beams end where they hit rock. Feature level 9_3 can't sample a depth buffer.
- **March.** Each beam draws the back faces of a cone mesh around its light into a half-resolution target, which works with the camera inside the beam. The pixel shader marches from where the view ray enters the cone to where it leaves it or meets the depth view. Each step samples a drifting two-octave noise in the medium, applies a Henyey-Greenstein phase and an exponential transmittance, tests the hull (below), and makes one hard tap of the light's cube shadow when the light casts. Level 9_3 allows 512 instruction slots, which fits four such steps (508 slots), so longer marches draw the cone again (`VolumetricBeamSteps`, default 10, rounded up to 12).
- **Hull occlusion.** Walls, floors, ceilings, ledges, wreck shells, the outer skin and closed door and hatch panels always stop beams and water glows, whatever the shadow settings and the atlas budget (`BeamHullOcclusion`). Before, a searchlight above the ship lit the air inside it: with beam shadows off it flooded every room below, and with them on its range-scaled bias let a band under the ceiling through. Every hull plate that runs through the ship's depth is a segment in the ship's plane with the depth band it fills (`HullOccluder`, collected in `ShipInterior`'s `Surface`). An end window's plate leaves the middle band open, as do door and hatch cuts. For each beam light the CPU fills a row of 2048 directions (about 0.25°) with the distance to the first plate through the whole depth and to the first plate with an open band, plus that band's half-depth. The hull part of each row is cached by the light's position, so a searchlight costs nothing per frame. Closed doors and hatches are drawn over a copy each frame, only across the directions they cover, so a moving door doesn't rebuild the rows (a full row took about 0.8 ms for a 38 m searchlight on the Humpback). Each march step finds where the segment from the light crosses those plates and at what depth, so light through an R-29's captain window still reaches the room, and light passing in front of or behind the hull isn't cut. Lamps keep their room clip and use the open row. Plates within 6 cm of a light don't stop it, so a turret or lamp set into the hull still shines out. Limits: only the first open-band plate per direction is tested (a door cut behind a window lets a little light through around the door), the back and front walls don't occlude, and hull damage holes don't let light in.
- **Lights in water.** Vanilla's 2D view multiplies the water background by the lightmap, so every light underwater shows as lit water across its whole texture, round lamps included. In 3D, point lights that sit in water (the open sea, in front of or behind the hull, or below a flooded room's surface) glow in a sphere of their range. The glow isn't marched. It's integrated exactly along each view ray, in one pass, in the spirit of Sun et al. 2005 (*A Practical Analytic Single Scattering Model*). With the falloff (1 − d²/r²)³, which follows vanilla's round lamp textures to within about 0.1, the brightness along the ray is a polynomial, so its integral between where the ray enters the sphere and where it leaves it or meets the scene is exact. That means no step banding, and one evaluation per pixel instead of ten steps. Transmittance, phase and the medium's noise are taken at the ray's closest point to the light, and the glow casts no shadows. Every powered stationary lamp of the submarine is a candidate (`ItemLights.Lamps`), as are glowing limbs. Point lights in dry rooms show no glow. Spot beams use water density in water and air density elsewhere. Up to 10 beams and glows draw, nearest first, within 40 m plus their range.
- **Composite.** The half-resolution result is added over the scene after the water and before particles, with One + One blending. The beam target's alpha stays 0, and an earlier alpha-weighted blend (`BlendState.Additive`) added nothing at all.
- **Underwater brightness.** `UnderwaterBrightness` dims only the unlit water haze, rock ambient and background cards (`UnderwaterLook`) and the particle layers' unlit base. Before, it was a black overlay at 60% over the finished underwater frame that dimmed lamps, carried lights and beams too.

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d lighting beams'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d lighting beams off'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d lighting set VolumetricBeamStrength 2'
```

Settings (Workshop menu: Settings → Mod Settings → Barotrauma 3D → **Volumetric lighting**, or `:3d lighting set`): `VolumetricBeams` (0/1, default on), `VolumetricShadows` (**Beam shadows**, 0/1, default on, needs beams), `VolumetricBeamStrength` (0–4, default 0.55), `VolumetricBeamSteps` (5–30, default 10), `VolumetricAirDensity` (default 0.06), `VolumetricWaterDensity` (default 0.3) and `VolumetricBeamNoise` (0–1, default 0.5). `:3d lighting beams shadows on|off` toggles beam shadows.

Prototype limits:

- The depth view leaves out wall sprites, loose items, hazards and nearby docked interiors.
- **Beam shadows.** With **Beam shadows** on (the default), `ShipLighting.PrepareShadows` gives atlas rows to the beam lights even when surface shadows are off: carried cone lights first, then the periscope lamp, then the turret searchlights (`Items.Exterior`), up to the atlas's 12 rows. Their casters are the hull, props, characters and exterior rock, so rock outcrops cut dark shafts out of a searchlight beam. With **Flashlight and lamp shadows** also on, lamps get rows after them, and every light with a row also shadows the surfaces it lights (the hull, docked outposts). Without surface shadows the rows serve only the beams, except a searchlight's: its light on surfaces always reads its row, because a searchlight has no room clip and would otherwise light the floors, ceilings and walls of every room in its cone through the hull (a docked outpost's turret light lit the docked submarine's interior this way). A searchlight with no row (beam shadows off or the atlas full) lights only the rock and water. Each ship collects its own lights, so the searchlights of nearby interiors (your own ship while you're inside a wreck) are added to the beams and the rock's lamps, moved into the current interior's frame (`SmokeRenderer.AddNearbySearchlights`). Those beams have no shadow map, but the hull still stops them. The beam's hard shadow tap uses a per-light bias in `Shadow.w`: 12 cm plus 0.4% of the range, at most 2%. Before, a fixed 2% of the range (over half a metre for a 31 m searchlight) let beams through thin floors. The rock itself doesn't receive shadows: `Terrain.hlsl` is at feature level 9_3's 32 constant registers. Round lamp glows in water cast no shadows (they are integrated, not marched). While the volumetric beams draw, the older billboard beam from `ExteriorRenderer.DrawBeam` is skipped.
- The medium is chosen per light, by where the light sits, not per sample, so a beam crossing a flooded room's surface keeps one medium.
- There is no temporal filtering. The upsample is plain bilinear, so beam edges against a near silhouette can bleed by one half-resolution pixel.

## Verification

All results are from Steam build `1.13.5.0` in the Humpback sandbox at 1280×720, standing at the Captain's start position in the Command Room.

- `:3d lighting compare` matched vanilla's player-view lightmap within 0.005 per channel at four of five points. At the head the values were 0.071/0.086/0.110 for vanilla and 0.075/0.091/0.123 for the 3D view, within 0.013. Next to the red emergency lamp at x 15.86 m the values were 0.141/0.031/0.063 and 0.136/0.032/0.063. The point 4 m forward read zero in both. The remaining difference comes from the 320×180 readback.
- The status report showed 76 submarine lights refreshed per frame and an update time of 0.18–0.26 ms. That time covers issuing the extra pass on the CPU, not its GPU cost.
- A vanilla frame of the same round had a mean luminance of 14.1 on the 0–255 scale over the central world region, with 90% of pixels at or below 37. The Humpback interior is dark at round start: only battery emergency lights and the character halo are lit.
- `:3d lighting off` and `on` switched between the flat and lit views mid-round. The developer compared the lit Command Room with the 2D view and confirmed the result in-game.

Not yet checked: lighting changes when the reactor powers the main lamps, light through a door as it opens and closes, and a moving light source.

## Limits

- The extra pass uses vanilla's `VisibleLightLimit`. If a submarine has more shadow-casting lights than the limit, vanilla drops the lowest-priority ones from the 3D view as it does in 2D.
- Vanilla draws characters into the lightmap as solid silhouettes, so in 2D they hide the light sprites behind them. The 3D view would stamp those silhouettes onto the walls through the room's depth, so its light pass skips that step (a Harmony prefix on `RenderLightMap`'s local `DrawCharacters`, active only during the 3D pass). Characters cast no shadow in the flat map. With **Flashlight and lamp shadows** on, they block the 3D lights instead. The halo vanilla draws around the controlled character stays.
- Line-of-sight darkening is not applied to the 3D view.
- The engine room demo and diagnostic corridor stay unlit. Outside the hulls the view returns to vanilla, as before.
- Props draw every stock layer and are lit per pixel. See [item layers and animation](ship-sprites.md#item-layers-and-animation).
