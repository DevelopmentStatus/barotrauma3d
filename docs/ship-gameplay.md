# Phase 6 ship controls

In the Humpback sandbox, press **F8** to enter the ship view. Move the mouse to look around. The view locks the pointer to the center by default. **F9** or **`** (backtick) releases or recaptures it. Middle mouse keeps its Barotrauma command-menu binding, and the pointer is available while that menu is open. The view also releases the pointer for blocking menus and when the game loses focus.

The pointer is also released while a stock interface that needs it is open: a selected device or container, a selected character (drag, grab or treatment), the health window, the Tab menu, the campaign interface, or a focused text field. It is recaptured when the interface closes. Ladders and chairs are secondary selections and keep mouse look.

Mouse look reads relative Windows Raw Input at a fixed sensitivity of 0.06 degrees per count. Recentering keeps the pointer in place for the game UI and contributes zero camera movement. `:3d mouse` reports whether raw input is active. `:3d mouse sensitivity 0.04` sets a slower turn rate for the current sandbox session.

**W/S** move forward and backward relative to your heading. **A/D** strafe left and right. Movement along the ship uses Barotrauma's normal physics. Depth movement shifts the camera within the room and stops short of its side walls.

**Ladders** — Hold **Space** to grab a ladder in reach and climb up, or **Ctrl** to grab it and climb down. **W/S** also climb once you are attached. Use **A/D** or press **Shift** to step off. Away from a ladder, **Ctrl** drops through stairs and platforms.

### Swimming

Swimming follows the camera in 3D. **W/S** swim along the view direction, including its pitch, so looking up and pressing W swims upward. **A/D** strafe, and **Space**/**Ctrl** swim straight up or down. **Shift** swims at the fast stock speed. The part of the stroke along the ship and up/down drives Barotrauma's normal swim physics at the stock swim speed. The depth part moves the diver through the 3D scene at the same speed. Depth speed eases in and out, so the diver glides briefly after releasing the keys. Diagonal and analogue input keeps its direction, instead of snapping to the four stock direction keys.

Inside a flooded hull, depth stays within the room. In open water, the depth range extends 4 metres past the side walls in either direction. Normal hull collision applies across that full range, so you can swim above or below a ship or outpost and enter through open hatches.

`:3d pose` reports whether the diver is inside or outside a hull, along with the current depth speed. The test helper `:3d move <dx> <dy>` moves the controlled character by that many metres in the 2D world. Character teleports use the game's own hull lookup.

| Key | Action in the ship view |
| --- | --- |
| **Shift** | Sprint (stock **Run** binding), or step off a ladder |
| **Space** | Grab and climb a ladder, or swim up |
| **Ctrl** | Grab and descend a ladder, swim down, or drop through stairs and platforms |
| **C** | Toggle crouch |
| **V** | Ragdoll while held |
| **`** | Release or recapture the pointer, like F9 |
| **F7** | Switch between first and third person |
| **Mouse wheel** | Third person: zoom the camera boom in or out |

These keys replace the stock **Crouch** (Ctrl) and **Ragdoll** (Space) bindings while the 3D controls are active. Stock actions bound to C, V or backtick, such as crew orders and voice chat by default, are ignored at those times. Keys are not read while a text field has focus.

Stock running is blocked while the character walks backwards, and its facing follows the cursor. With the pointer captured, the cursor stays on the camera heading. When you are not aiming and walk along the ship against that heading, the cursor turns towards the walking direction so Shift sprints with any movement key.

## Periscopes and turrets

When you select a periscope in the ship view, the 3D view switches to a side-on periscope view framed like the vanilla 2D one. The camera moves out in depth on the viewer's side and looks straight at the simulation plane: screen right is along the ship (+X) and up is up. The frame is the stock 2D camera's own frame: its view centre and visible height are read every frame, so the offset towards the cursor and the zoom match vanilla exactly. The hull is drawn cut away from that side, like the vanilla view, and the exterior and seabed are drawn around it. Deselect the periscope to return to the head camera.

The pointer is free, as on any selected device. The mouse ray is cast onto the simulation plane, and that point replaces the stock cursor (`Character.CursorPosition`). The stock `Controller` then aims the turret from its barrel pivot. Turning speed, rotation limits, power, ammo, firing (the stock **Shoot** binding) and network sync are all stock. The turret's own HUD still draws its ammo slots, charge bar and pointer sprite. Its crosshair, which marks where the barrel points at the cursor's distance, is placed by the stock code with the 2D camera. The view moves it through the 3D view just before the HUD draws it (`PlaceTurretCrosshair` in `GameplayAdapter.cs`).

- **Zoom:** vanilla's. The mouse wheel does nothing. The stock `Controller` sets the game camera's `TargetPos` to the turret and its `OffsetAmount` to the item's `offsetonselected`. `Camera.MoveCamera` then moves the view towards the cursor and zooms out as the cursor leaves the screen centre. At 1080p a 750-unit gun shows about 8.3 m of height with the cursor centred, and about 17 m at the screen edge. The visible height is the camera's resolution height divided by its zoom.
- **Fallback:** if the stock camera can't be read, or isn't following a turret, the view uses its own frame. That frame is 22 m tall and leans towards the cursor.
- **Framing:** the field of view is 40°, so the camera stands about 11 m out with the cursor centred, and about 24 m out at the screen edge. Fog starts at the plane and ends 80 m beyond it, and the far plane is 250 m.
- **Code:** `Gameplay/TurretLink.cs` reads the turret behind the user's `ViewTarget`: its barrel pivot, its rotation, its arc and whether it is ready. `FirstPersonCamera.SolveTurret` places the camera and maps the cursor.

A periscope only links to its turret while the turret has power. At round start the Humpback's reactor is off, so selecting a periscope leaves the head camera until the reactor is running.

| Command | Result |
| --- | --- |
| `:3d turret` | Reports the turret, its pivot, the frame centre, the cursor on the plane, the barrel angle, the stock arc, whether it is ready to fire, the visible height, and whether the frame comes from the stock camera. With no periscope view, it reports the selected item and the stock view target |
| `:3d turret select 1` | Test helper: moves the controlled character to a working periscope (ordered along the ship, from 0) and selects it through the stock interaction |
| `:3d aim` | In the periscope view, reports the aim from the barrel pivot, and how many updates set the cursor and how many HUD draws placed the crosshair |

## Game controller

The first connected controller (XInput or any SDL-recognised pad) works alongside the mouse and keyboard. Barotrauma has no gamepad support of its own, so `Gameplay/GamepadInput.cs` reads the pad once per game logic step and presses the stock actions directly. The stock checks treat these presses like the bound keys, whatever the key bindings are.

| Control | Action |
| --- | --- |
| **Left stick** | Move and strafe, like W/A/S/D. On a ladder, climbs when pushed forward or back more than 30%, and steps off when pushed sideways more than 60% |
| **Right stick** | Look, at 200°/s at full deflection, with a squared response. Pitch turns at 70% of that rate |
| **X** | Select (interact with the reticle target) |
| **Y** | Use |
| **B** | Deselect (close a device, let go of a character) |
| **RT** / **LT** | Shoot / Aim. Holding LT halves the look speed |
| **A** | Grab and climb a ladder, swim up (like Space) |
| **D-pad down** | Grab and descend a ladder, swim down, or drop through platforms (like Ctrl) |
| **D-pad left** | Toggle crouch (like C) |
| **D-pad right** | Ragdoll while held (like V) |
| **D-pad up** | Health |
| **Left stick click** | Toggle sprint (stock ToggleRun) |
| **Right stick click** | Switch between first and third person, like F7 |
| **LB** / **RB** | Previous / next crew member |
| **Back** | Tab menu |
| **Start** | Escape: closes the open interface or opens the pause menu |

The pad is ignored while the window is unfocused or a text field has focus. Right-stick look pauses under the same conditions as mouse look. Device interfaces, the inventory and menus still need the mouse. In the vanilla view, the left stick presses the stock Up/Down/Left/Right actions and the buttons press the same stock actions as above.

`:3d pad` reports the connected controller and its live stick values. `:3d pad speed 260` sets the look speed (20–720°/s), and `:3d pad invert on` inverts vertical look. Both settings last for the current session.

With the mouse captured, point the center reticle at a nearby prop, door, or ladder and use Barotrauma's existing **Select** binding. The reticle turns green when the stock interaction check accepts the target and orange when it rejects it. Release the mouse with **F9** to use the stock cursor.

While holding the stock **Aim** binding, the camera's forward direction is projected onto Barotrauma's X/Y plane and passed to the original cursor and weapon code. In a near-sideways view, the last valid direction is retained. `:3d aim` reports the projected direction and whether it was applied. The existing weapon mechanics determine the shot. A ranged weapon's stock HUD draws a ring at the cursor and a + crosshair where the 2D barrel points on the 2D screen. The cursor stays at the screen centre, so the ring marks the 3D aim; the + would land somewhere unrelated in the 3D view, so it is hidden while the 3D aim is active (its scale is zeroed after each HUD update). `:3d aim` reports how many HUD updates hid it.

Near an open doorway or hatch, the allowed depth narrows gradually into the frame as you approach its plane, so the view never clips through the frame and is not pulled sideways all at once. The narrowed depth becomes your own, so it does not spring back after you pass. Closed doors and hatches leave depth alone. While climbing, the player and camera line up with the centre of the ladder's rungs, and the camera eases toward the climbing depth. The simulation supplies the climbing and door states. Weapon behavior, interaction range, visibility, and item permissions use the game's existing checks.

## Wiring

Wires work as they do in 2D. Each wire is a run of segments between the stock nodes, laid on the back wall, and an unplugged end dangles. All wires and all wire placement are on the back wall.

- **Cables**: wall wires follow their nodes as camera-facing ribbons with rounded bends. Their centrelines sit about 2 cm from the back wall, behind mounted displays. Wires take their stock colours and the ship lightmap. A highlighted wire turns green and thicker.
- **Connection panel**: select a junction box or other device with a screwdriver equipped, as in 2D. The panel is the stock HUD and frees the mouse. Vanilla only lets you take a wire from the world while the panel of a device it is plugged into is open and its other end is loose. The pointer ray is cast through the 3D view and tested against the wires' segments on their wall plane. The wire under the pointer takes the stock focus and the stock click picks it up. While a panel is open, nothing else in the world takes focus from the pointer.
- **Laying wire**: plug a held wire into a connector at a panel as in 2D, close the panel, and point the reticle at the back wall. While you hold a wire that is being laid and the mouse is captured, the reticle ray is intersected with that wire's back-wall plane, and the hit becomes the stock cursor. The stock `Wire.Update` clamps it to the reach and snaps it to the grid, Use (left click) places the node, and secondary use removes the last one. The character faces the point, as it faces the cursor in 2D. When the reticle is not on the back wall (looking away from it, or at a nearer wall, floor or closed door), Use is refused, so a node never lands somewhere you can't see. The preview is drawn in 3D: a paler cable from the last node to where the next node would snap, a square marker there (green where the game accepts a node, red where it refuses), and the loose end sagging from the wall to the wire in your hand. Plug the end into the target device's panel to finish, as in 2D. The 2D view (F8) uses the stock cursor.
- **Attaching components**: hold an attachable item (a signal component, button, light and so on) and hold the stock **Aim** binding, as in 2D. While you aim, the reticle ray is intersected with the back-wall layer the item will sit on, and the hit becomes the stock cursor. A half-transparent copy of the item shows where it will attach: the stock attach position, with the game's grid snap, reach and wall stop. It is white where it can go and red where the game refuses (overlapping a door or a disallowed item, or outside a hull). Use (left click) attaches it there. While the reticle is off the back wall, Use is refused. The held item is a posed 3D model, so the stock preview (`Holdable.Draw`) never reaches the 3D scene. The mod draws the same sprite and tint instead.
- **Where you can wire**: wherever the game allows it. That covers your sub, a docked shuttle, outposts, beacon stations, wrecks and ruins, and the outside of a hull while swimming, where a node needs a wall behind it. The game refuses wire that runs from one sub to another, and locked or non-interactable panels. Docked subs share power through the docking ports' own hidden wire. In the 3D view the reticle hit is taken back to the world through the laid wire's own sub and its origin in the scene. So laying works the same when your sub and a docked outpost share one scene. Outside every hull the cursor is a world position, as in the stock code.
- **Electrician's goggles**: the goggles' StatusHUD turns on the stock debug-wiring flag. The green screen tint and the signal values in the panel are stock HUD. The red pulse on powered wires and the dots that run along wires carrying a signal come from the stock `Wire.DebugDraw`. They are recorded every frame for the wires in view and drawn additively in front of the cables. The `debugwiring` console command shows the same overlay.

| Command | Result |
| --- | --- |
| `:3d wiring` | Selected panel and its connections, any held wire, the wire under the pointer, the stock focus, where the reticle meets the back wall while laying or attaching (or how many Use presses were refused), the cable count, and whether the goggles overlay is on |
| `:3d wiring kit` | Test helper (offline rounds): puts electrician's goggles on your head and gives you a screwdriver, a wrench, 12 wires (red, blue, orange, green, black) and signal components (and, or, not, relay, signal check, delay, memory, oscillator, wifi, buttons, lights, alarm buzzer, terminal, battery cell), through the stock spawner. Items that do not fit drop at your feet |
| `:3d wiring select 0` | Test helper: equips a screwdriver from the inventory, moves to junction box 0 (ordered along the ship) and opens its panel through the stock interaction |
| `:3d wiring loose` | Test helper: frees the far end of a wire on the open panel, so it becomes pickable from the world |
| `:3d wiring aim` | Test helper: moves the mouse pointer onto that freed wire in the 3D view |

## Debug commands

Run these commands from a separate PowerShell window in the workspace.

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d target'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d aim'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d mouse'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d controls off'
```

`:3d controls on` restores the movement and interaction adapter. F8 switches view and returns to the vanilla controls. In the offline Humpback sandbox, camera-relative movement works in the ship, engine room, and diagnostic corridor views. Reticle picking and projected aim are available in the ship view. The 3D ray stops at hull surfaces and closed panels. Its item result must pass the game’s ordinary range and visibility checks and appear in the stock interaction list. The original Select flow invokes the item.

Aim the reticle at a character to see their name and any title above their head. When an action is available in range, its prompt shows the game's binding for Grab, Health, or Use. Use opens the character's interaction, such as conversation or the medical clinic. Walls and closed doors block character targeting.

## Verification

The pointer release, backtick toggle and the Shift, Space, Ctrl, C and V keys have been built but not yet checked in-game.

On Steam build `1.13.5.0`, the gamepad hooks installed and detected an Xbox 360 Controller as player 1. `:3d pad` reported it with neutral sticks, and `:3d pad speed` changed the look speed. Physical stick and button input has not been checked in-game yet.

On Steam build `1.13.5.0`, the same Humpback door was rejected from 3.2 metres and opened through Barotrauma's Select action at close range. The ray stopped on the wall, and projected aim held its last valid direction when the camera turned sideways. The camera centered its visual depth while the controlled character climbed.

### Periscope view checks

On Steam build `1.13.5.0` with cheats on and the reactor powered (`enablecheats`, `power`), `:3d turret select` opened the periscope view on the Humpback's coilgun and on its bottom railgun. In about 900 updates the cursor came from the 3D view, and in about 430 HUD draws the crosshair was placed through it. The barrel followed the cursor. A frame capture showed the cut-away hull from the side, the bottom turrets, the seabed, the stock turret pointer and the ammo HUD. A railgun shot was fired from the window during the session. Mouse-wheel zoom and firing through the scripted test have not been checked.

### Raw mouse attachment fix

On Barotrauma's SDL platform, `GameWindow.Handle` is the SDL window pointer, not a Win32 window. Subclassing it failed on every capture, and the log reported `Could not attach raw mouse handler. Game window thread: 0`. Look then fell back to cursor deltas, which ignore the sensitivity setting. The camera now passes `GameWindow.Hwnd`, the window handle that MonoGame reads from SDL when it creates the window.

After the fix, entering the ship view logged no fallback, and `:3d mouse` reported `captured (raw input)` at a sensitivity of 0.06. Moving a physical mouse turned the camera to a yaw of 176.2° and a pitch of −29.6°. Relative motion sent with `SendInput` did not turn the camera, so that check used the physical device.

### Input checks

Injected keyboard and mouse input in that build confirmed that W moved the Captain in opposite directions at headings of 0° and 180°, S backed up, and A/D hit both visual depth limits at 0°. The mouse recentered at (640, 360) in the 1280 × 720 window. F9 toggled capture. Middle mouse opened the stock command menu, which let the pointer move without changing camera heading. Capture resumed after Escape closed the menu.
