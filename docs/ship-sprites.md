# Phase 5 Humpback sprites

The full-ship view draws live furniture, loose items, crew, and creatures from their original game sprites. Press **F8** in the windowed sandbox to enter the ship view and move the mouse to look around. The existing HUD and simulation stay active.

Run these commands from a separate PowerShell window in the workspace.

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d ship'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d sprites'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d capture'
```

`:3d sprites` reports the items, limbs, wearables, and held items collected within range of the camera. `:3d sprites off` and `:3d sprites on` toggle the layer within the same round.

## Sprite placement

- Fixed furniture and equipment use planes along the room wall. Loose items use upright camera-facing quads and the stock body's draw position and rotation. Items inside inventories, and doors, hatches, and ladders already drawn by the ship renderer, are skipped.
- Each character shares one upright basis. Individual limbs keep their animated offsets, pivots, rotation, facing, and sprite region. Non-human creatures aboard the ship and in open water are drawn as camera-facing billboard sprites, one quad per limb from its active atlas region. `:3d creatures solid` instead extrudes each region's opaque outline, with a slight shared turn to reveal the sides (a limb whose atlas alpha cannot be read keeps its quad); `:3d creatures billboard` switches back, and `:3d creatures` reports the current mode. Wearables follow their limbs, and held items follow the stock item physics body. The local head is omitted so it cannot block the first-person view. The remaining local limbs use the same depth and near clipping as other sprites.
- The layer uses the game textures, uploads its own dynamic buffers by texture, and writes to the same depth buffer as walls and doors. A sprite-layer failure leaves ship geometry and the vanilla toggle available.

Sprites take their light from the [ship lightmap](ship-lighting.md). Character limbs approximate some of the stock tint, overlay, and deformation effects. See the [ship controls](ship-gameplay.md) for 3D aiming and interactions.

## Item layers and animation

Items are drawn by the game's own `Item.Draw`, so they show every layer the 2D view shows. That includes the active, broken or contained sprite, animated decorative sprites such as screen contents and fans, upgrade sprites, lit lamp and screen sprites, and component draws such as the scrolling text of item labels.

- Each item's stock draw goes to a private `SpriteBatch`. A Harmony prefix on the `SpriteBatch.Draw` overloads records the calls made to that batch only and skips them. Draws to every other batch run unchanged.
- Each recorded draw keeps its texture region, origin, scale, rotation, flip, color and layer depth. It becomes a quad on the item's plane: the room wall for fixed equipment, or the camera-facing plane for loose and held items. Layers keep vanilla's order as small offsets towards the camera. The largest layer is the item's 3D pick surface.
- Vanilla advances decorative-sprite animation only for entities its 2D camera can see. For items it culled, the 3D view runs the stock `UpdateSpriteStates` with the frame time, so off-screen screens and fans keep moving. Drawing never advances animation state.
- Wall-mounted layers are lit per pixel from the ship lightmap, so screen and lamp glows show on the props as in 2D. `DualTextureEffect` has no alpha test, so these layers are alpha-blended and drawn from the wall outwards after the opaque geometry. Without lighting they use alpha cutouts like the other sprites.
- If an item's stock draw throws, its prefab falls back to the base sprite for the rest of the session, and the log names it. Deformable mesh draws are counted but not drawn.

`:3d sprites` also reports the recorded items and layers, lit wall layers, fallbacks, unsupported mesh draws, and items animated while outside the 2D view. `:3d sprites dump` logs every recorded layer of items within 3 m of the camera on the next frame.

### Verification

In the Humpback Command Room on Steam build `1.13.5.0`, the stock draw recorded 154 items as 384 layers, 383 of them on the wall. There were no base-sprite fallbacks or unsupported mesh draws. 102 items were animated by the 3D view while outside the 2D camera. The lightmap's minimum alpha was 255, so lit props stay opaque where their sprites are. The developer compared the navigation console with the 2D view and confirmed the crew status figure, sonar display, map monitor, lit keyboard, orange lamp and battery label in 3D.

Not yet checked: that a decorative animation outside the 2D view moves at the same speed as one inside it.

## Hair atlas fix

The renderer resolves inherited wearable rectangles using the limb tile size and the wearable or head sheet index. It also uses the character's hair and facial hair colors. This runs independently of vanilla drawing, which may skip off-screen crew. A test forced a hair sprite's source rectangle to the entire atlas and captured the same stationary view with and without the override. The compared image region was identical and showed one hairstyle.

## Verification

In the live Humpback sandbox, the sprite pass drew the five crew members, fixed equipment, and a loose metal crate. Equipping a wrench increased the held-item count and put the wrench in the crew member's animated hand. Spawning a crawler increased the scene from five to six characters and added 13 limb sprites. Captures showed the crawler, crew, props, and vanilla HUD. Both the sprite-only toggle and the full vanilla fallback worked mid-round.
