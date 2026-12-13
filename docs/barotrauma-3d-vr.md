# Barotrauma 3D VR

Barotrauma 3D VR is a proposed client mod for playing Barotrauma 3D on a Quest 3. The first playable milestone is a complete repair trip: walk to an airlock, open it by hand, swim outside with either the sticks or arm strokes, weld a breach, and get back inside.

## Platform and integration

- Ship VR as a separate Windows client package with Barotrauma 3D as a required dependency. The PC runs the game and renders through OpenXR. The Quest 3 connects through wired Link or Air Link. Start testing over wired Link so wireless streaming is one fewer variable when diagnosing frame timing. [Meta Quest Link setup](https://www.meta.com/help/quest/509273027107091/) · [Khronos OpenXR reference guide](https://registry.khronos.org/OpenXR/specs/1.0/refguide/openxr-10-reference-guide.pdf)
- Add a small, versioned interface to Barotrauma 3D for rendering from supplied eye poses and projections, picking with a supplied ray, and accepting movement and gameplay actions. The existing public APIs cover model extensions and limited view controls. The VR package owns the OpenXR session, controller bindings, hands, HUD, and comfort settings. [Extension documentation](extending.md) · [View API](../Workshop/WorkshopPlugin.cs)
- Prove that the existing Windows MonoGame graphics device can deliver stereo frames to OpenXR early. Prepare the world once per frame and render from each eye. Update water, particles, gameplay input, and other time-dependent state once. Check that doors, windows, and other portal views remain visible to both eyes. [World renderer](../ModFiles/TestLauncher/Rendering/SmokeRenderer.cs)
- Use the player's existing body location as the tracking origin. Apply headset orientation and local lean there, test wall clipping, and keep interactions subject to the character's reach. Offer seated height calibration, recentering, and optional smooth turning. Use the headset's projection and remove the desktop camera's swim banking and stroke-driven FOV changes in VR. [First-person camera](../ModFiles/TestLauncher/Rendering/FirstPersonCamera.cs)

## Quest 3 controls

| Input | Default action |
| --- | --- |
| Headset | Look around and lean. Looking up or down leaves travel direction alone by default. |
| Left stick | Walk or swim relative to your headset's horizontal heading. In Stick ladder mode, push up to climb or down to descend. |
| Right stick left or right | Snap turn in 30° steps. Smooth turning is available in settings. |
| Right stick up or down | Rise or sink while swimming. |
| Either grip | Pick up an item, draw or stow a hip tool, grab a ladder or rung, or arm a swim stroke with an empty hand. |
| Either trigger | Use the tool in that hand or activate the control you're pointing at. |
| A | Open inventory and the expanded status readout. |
| B | Cancel or close the current panel. |
| X | Toggle the headlamp. |
| Y | Toggle crouch on foot or cycle swim modes in water. |

Make bindings remappable and let players choose which wrist shows status. An active panel takes priority over world controls. On loss of tracking or headset focus, clear held actions and any in-progress stroke.

## Object and tool interaction

- **Direct reach.** Grip a loose item to pick it up. Bring a hand to a door button or lever and squeeze the trigger to operate it. Highlight the target and give a brief controller pulse when it's ready.
- **Controller ray.** Use a short ray for small switches and crowded objects. Test walls and closed doors before choosing a target, then run the existing character reach and interaction checks. Show an out-of-reach prompt when the item is visible but unusable.
- **Held tools.** Aim from the tracked tool pose. Point the welder at a breach and hold the trigger. The other hand can still paddle or grab a ladder.
- **Stations.** Start with the game's existing inventory, treatment, navigation, and wiring interfaces on floating panels. Add dedicated VR station controls after the repair loop works. [Gameplay adapter](../ModFiles/TestLauncher/Gameplay/GameplayAdapter.cs)

## Visible toolbelt and hip storage

When a toolbelt is equipped in the Bag slot, show two clips slightly forward of the avatar's hips. Each clip represents a fixed slot in the actual toolbelt and displays the 3D model of the item in that slot. Changes made from the inventory panel update the clips, and unequipping or handing over the belt takes its contents with it. The rest of the belt stays accessible from the inventory panel. [Equipped toolbelt check](../resources/Barotrauma-Source-Code-1.15.33.2/Barotrauma/BarotraumaClient/ClientSource/GameSession/HintManager.cs#L770) · [Item inventory](../resources/Barotrauma-Source-Code-1.15.33.2/Barotrauma/BarotraumaShared/SharedSource/Items/ItemInventory.cs#L115)

- **Draw.** Reach for a visible tool with an empty hand and squeeze grip. Move the item into that hand using the game's inventory rules. A highlighted hip tool takes priority over arming a swim stroke with that hand.
- **Stow.** Bring a held item to a compatible empty clip. Highlight the clip and give a short controller pulse when it can accept the item. Release grip in range to stow it. If the slot is full, the item doesn't fit, or the inventory transfer fails, keep the item in hand.
- **Position.** Anchor the clips to the avatar's waist so they follow crouching, swimming, and turns while staying put when you look over your shoulder. Let players adjust the clips forward or higher for seated reach and suit clearance. Reuse Barotrauma 3D's body-mounted item rendering for the visible tools. [Body-mounted item rendering](../ModFiles/TestLauncher/Rendering/EntitySprites.Slung.cs#L68)

Into the Radius 2 lets players reposition and rotate holsters on equipped gear. Skyrim VR's VRIK shows stored items at fixed points on the body. Half-Life: Alyx's Body Holsters mod uses a haptic pulse to tell players when releasing grip will stow an item. Those are the references for clip placement, visibility, and input feedback. [Into the Radius 2](https://store.steampowered.com/app/2307350/Into_the_Radius_2/) · [Skyrim VR VRIK](https://www.nexusmods.com/skyrimspecialedition/mods/23416) · [Body Holsters](https://steamcommunity.com/sharedfiles/filedetails/?id=3144612716)

## Ladder climbing

Offer a **Ladder Climbing** setting with two modes. Start with Stick as the default and let players switch in VR settings.

| Mode | How it works |
| --- | --- |
| Stick | Use Barotrauma 3D's existing ladder attachment, reach, movement, and dismount rules, including its auto-grab setting. Push the left stick up to climb and down to descend. Keep the stick direction consistent when you look at your feet. |
| Manual | Reach for a rung and hold grip. Pull the controller down to climb or slide it up to descend. Reach for the next rung with your free hand, then release the first to continue hand over hand. One hand can hold you in place. Releasing both hands detaches you through the game's ladder logic. |

In Manual mode, attach the hand IK target to the rung in ladder-local coordinates so the grip follows a moving submarine. Convert controller motion along the ladder into up or down climb input through the existing gameplay adapter. Keep the stock climb speed, leg animation, collision, and top and bottom exits. When both hands grip, use the most recently grabbed rung to drive movement so one pull produces one climb input. Clear the grip and climb input when tracking is lost. While on the ladder, a rung grip takes priority over a swim stroke in flooded areas. [Existing ladder input](../ModFiles/TestLauncher/Gameplay/GameplayAdapter.cs#L653)

## Tracked arms and crouching

Use each Touch controller's grip pose to position and orient the avatar's palm. Barotrauma 3D already builds the stock body pose and then runs two-bone inverse kinematics (IK) on any arm with a `HandTarget`. Supply VR targets through that path for the local character. The solver replaces the upper arm, forearm, and hand on each tracked side. The stock torso and legs continue to animate for walking, swimming, and crouching. Anchor the shoulders to the body pose so turning your head leaves your shoulders and held tools steady. [Arm solver](../ModFiles/TestLauncher/Rendering/CharacterModels.cs#L440) · [Held-item hand targets](../ModFiles/TestLauncher/Rendering/EntitySprites.Held.cs#L496)

Skyrim VR's VRIK added shoulder motion to its arm and hand IK. VRChat's IK 2.0 addressed elbows clipping through the torso with headset-and-controller setups. RootMotion's Final IK documents controller-to-hand offsets, elbow bend goals, elbow swivel, and shoulder rotation. Use these as design references for extending the existing C# solver. [Skyrim VR VRIK](https://www.nexusmods.com/skyrimspecialedition/mods/23416?tab=description) · [VRChat IK 2.0](https://hello.vrchat.com/blog/vrchat-ik-2) · [Final IK arm reference](https://www.root-motion.com/finalikdox/html/class_root_motion_1_1_final_i_k_1_1_i_k_solver_v_r_1_1_arm.html)

| Limit | Proposed behavior |
| --- | --- |
| Arm length and elbow flexion | Keep each avatar's upper-arm and forearm lengths fixed. Ease into the reach limit and preserve a small elbow bend near full extension. Limit how tightly the elbow can fold when the controller is close to the shoulder. |
| Elbow direction | Start with elbows down and slightly out in chest space. Bias them outward on cross-body reaches and let them rise on overhead reaches. Retain the last stable bend direction near full extension to avoid flips. |
| Shoulder and wrist rotation | Allow a small shoulder lift or forward shift near long and overhead reaches. Calibrate each controller's offset to the palm, limit wrist bend, and distribute some wrist roll through the forearm to reduce sleeve twist. |
| Torso and world clearance | Steer an elbow outward if it intersects the torso or suit. Constrain the displayed hand and held tool together near walls and use the resulting pose for contact and tool use. Draw the arms with scene depth so walls and doorframes can hide them. |

Blend the two arms independently. A free hand follows the controller during a swim stroke while the other keeps its tool aligned with the grip. A hand gripping a ladder can use the rung as its target. If tracking drops, blend that arm back to the stock pose. Let the game's ragdoll take over both arms when it activates.

For physical crouching, measure the headset's drop from a calibrated standing height and feed the existing crouch input. Use separate thresholds for entering and leaving the crouch so it stays stable near the cutoff. The body animation lowers the legs, torso, and shoulders, while the tracked headset supplies eye height without applying the animated drop a second time. Keep button crouch available for seated play. [Existing crouch input](../ModFiles/TestLauncher/Gameplay/GameplayAdapter.cs#L691)

## Swimming

| Mode | Behavior |
| --- | --- |
| Stick | Left stick steers in the horizontal plane. Right stick raises or lowers the diver. Best for holding position near a breach or lining up with a hatch. |
| Arm Stroke | Hold grip on an empty hand to arm a stroke. Sweep back to move forward, push down to rise, or push up to sink. Release grip and reach forward to reset. Either hand works independently, with a brief glide between strokes. |
| Hybrid (default) | Stick input takes priority while deflected. Arm strokes take over when the sticks return to neutral. |

A nearby grabbable item, highlighted hip tool, or ladder gets first claim on grip. A hand holding a tool is ineligible for stroke input. Detect deliberate sweeps using controller movement relative to the player, with a minimum travel threshold and capped thrust. Clear pending strokes when switching modes or grabbing a target so residual input can't push the diver past an airlock.

Both swimming styles feed the existing movement path so game speed, collision, and cave-depth constraints still apply. The current multiplayer path maps motion in the simulation plane to eight stock directions and handles the added depth separately. Verify the diver's movement from a desktop crewmate's perspective before adding multiplayer hand poses. [Swimming implementation](../ModFiles/TestLauncher/Gameplay/GameplayAdapter.cs) · [Multiplayer notes](multiplayer-support.md)

## VR HUD

| Surface | Content and behavior |
| --- | --- |
| Wrist display | Turn the left wrist inward for health, suit oxygen, active conditions such as bleeding or pressure exposure, and the equipped tool's fuel or charge. Press **A** for the larger readout alongside inventory. |
| Object prompts | Show the object name and available action near the highlighted target. The prompt follows the target rather than the player's gaze. |
| Tool feedback | Show repair progress at the breach while welding. Keep the indicator near the point of work. |
| Headset alerts | Use a brief visual alert and a distinct sound for low oxygen, dangerous pressure, or critical injury. Offer optional haptics and retain a small icon while the condition persists. |
| Floating panels | Open inventory, treatment, chat, and station interfaces in front of the player. Keep the panel where it opens in the room or station's reference frame. Point and trigger to select, use the stick to scroll, and press **B** to close. Put turret and camera feeds on a panel so head movement remains independent of the feed. |

For the first release, build the wrist display, object prompts, tool feedback, and critical alerts as VR UI. Render existing game interfaces to panels and translate controller-ray hits into their usual pointer input. While a panel has focus, route clicks and scrolling to it and suppress tool use and swim strokes.

During an exterior repair, the player can paddle with one hand and weld with the other. Repair progress appears at the breach. A low-oxygen warning stays visible while both hands are occupied, and a glance at the wrist gives the exact reading.

### Screen rendering and controller input

Unity's XR Interaction Toolkit puts ordinary UI on a world-space canvas and converts tracked controller rays into pointer events. Valheim's VHVR brings the existing game GUI into VR, and SubmersedVR's laser pointer handles both UI and world hits. Use that same ray-to-pointer pattern with Barotrauma's MonoGame renderer and input. [Unity XR UI setup](https://docs.unity.cn/Packages/com.unity.xr.interaction.toolkit%403.1/manual/tracked-device-graphic-raycaster.html) · [VHVR source](https://github.com/brandonmousseau/vhvr-mod#valheimvrmod-c-project) · [SubmersedVR laser pointer](https://github.com/Okabintaro/SubmersedVR/blob/master/SubmersedVR/Input/LaserPointer.cs)

1. **Render the panel.** Capture the existing inventory UI to a MonoGame render target once per frame and draw the same texture on a rectangle in both eye views. Barotrauma draws its character HUD and GUI at separate call sites. Determine which calls draw the inventory so the capture contains the panel content. [Barotrauma GUI draw calls](../resources/Barotrauma-Source-Code-1.15.33.2/Barotrauma/BarotraumaClient/ClientSource/Screens/GameScreen.cs#L186)
2. **Route controller input.** Intersect the controller ray with the panel and map the hit to the UI's pixel coordinates. Send pointer movement, trigger press and release, and stick scrolling through the game's UI input path. Keep a drag active until release, even if the ray leaves the panel. Clear it when the panel closes or tracking is lost. [Barotrauma pointer input](../resources/Barotrauma-Source-Code-1.15.33.2/Barotrauma/BarotraumaClient/ClientSource/PlayerInput.cs#L263)
3. **Anchor each screen.** Attach inventory to the room where it opened, sonar to its console, and the wrist display to the tracked hand. Draw these screens with scene depth so walls can occlude them. If pause-menu text looks soft on Quest 3, try submitting that menu as an OpenXR quad layer. The runtime presents the texture and the mod still handles pointer input. [OpenXR quad layers](https://registry.khronos.org/OpenXR/specs/1.1/man/html/XrCompositionLayerQuad.html)

Use **Silk.NET.OpenXR** for headset and controller access and Barotrauma's existing UI for the first screens. **Myra** is an optional C# widget library for new screens such as VR settings. Verify compatibility with Barotrauma's MonoGame build before adding it. Unity's XR Interaction Toolkit depends on Unity, and StereoKit provides its own XR engine and frame loop. [Silk.NET.OpenXR on NuGet](https://www.nuget.org/packages/Silk.NET.OpenXR) · [Myra on NuGet](https://www.nuget.org/packages/Myra) · [StereoKit UI guide](https://stereokit.net/Pages/Guides/User-Interface.html)

## Build and playtest checklist

See the [implementation order](../Extras/VR/Implementation.md) for the development steps from the current probe through Workshop packaging.

### 1. Stereo in one room

- [x] Set up the separate Windows client package with Barotrauma 3D as a required dependency.
- [ ] Verify that the existing MonoGame graphics device can deliver stereo frames to OpenXR on Quest 3 over wired Link.
- [ ] Add versioned hooks for per-eye rendering, controller-ray picking, movement, and gameplay actions.
- [ ] Render both eyes from one world update. Check that water and particles advance once and that windows and hatches render correctly in both eyes.
- [ ] Verify world scale, head tracking, frame timing, and leaning against a wall. Test recentering and height calibration while seated and standing.

### 2. A usable submarine

- [ ] Bind tracked controllers and add walking, snap turns, optional smooth turns, and remapping.
- [ ] Feed controller poses into the existing arm IK. Tune reach, elbow direction, shoulder and wrist rotation, clearance, and fallback when tracking drops.
- [ ] Connect physical crouching to the stock crouch input and verify seated button crouch.
- [ ] On Quest 3, hold the welder still while turning your head, reach across your chest and overhead, then crouch and weld beside a wall. Check from the headset and a side view for shoulder drift, elbow flips, sleeve twist, and suit clipping.
- [ ] Add direct reach, controller-ray targeting, highlights, and haptics. Test reach limits and closed doors.
- [ ] Pick up an item and operate an airlock button.
- [ ] Add two adjustable hip clips to the equipped toolbelt. Verify visible items, grip and release transfers, inventory panel updates, belt removal, and rejected stows.
- [ ] Add the Ladder Climbing setting and implement Stick mode using the existing ladder rules. Verify up and down, auto-grab, and dismount while looking in different directions.
- [ ] Implement Manual mode with rung grips, hand IK targets, and climb input from controller motion. Test switching hands, letting go, and stepping off at both ends.
- [ ] Render inventory and the expanded status readout to a floating panel. Connect controller hover, click, drag, and scroll to the existing UI.
- [ ] On Quest 3, open inventory, drag an oxygen tank into a suit slot, and close the panel. Verify readability, pointer accuracy, and that panel input cannot fire the welder or start a swim stroke.
- [ ] Add the wrist display, object prompts, critical alerts, and left- or right-wrist selection.

### 3. Airlock and exterior repair

- [ ] Implement stick swimming with independent rise and sink controls.
- [ ] Implement one-handed strokes and gliding, then add Hybrid priority, grip target priority, and swim mode switching.
- [ ] Aim and use the welder from a tracked hand. Show repair progress at the breach and tool fuel or charge on the wrist.
- [ ] Draw the welder underwater without looking down, repair a breach, and stow it while the other hand paddles. Check clip reach while seated and while crouched in a diving suit.
- [ ] Swim out of a moving submarine, hold position to weld, check oxygen, and re-enter through the airlock.
- [ ] Repeat the repair trip in a dark, flooded airlock. Check warning readability while both hands are occupied.
- [ ] Interrupt controller tracking and headset focus mid-stroke. Verify that pending strokes and tool actions clear.
- [ ] Test both climbing modes in a moving, flooded submarine. Verify that a rung grab takes priority over swimming and that tracking loss clears a manual grip.

### 4. A full round

- [ ] Complete treatment, chat, wiring, navigation, turret, and camera panels.
- [ ] Play with a desktop crewmate and compare diver movement and airlock interactions from both views.
- [ ] Repeat the repair trip over Air Link and profile frame timing with flooding, exterior lighting, and combat.
- [ ] Use the playtest results to decide when to add dedicated VR station controls and networked hand poses.
