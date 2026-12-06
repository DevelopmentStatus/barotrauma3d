# Barotrauma 3D VR implementation order

This guide starts with the existing Windows client package and ends with a release build for Steam Workshop. It covers implementation and packaging. The [design and playtest checklist](../docs/barotrauma-3d-vr.md#build-and-playtest-checklist) tracks headset validation separately.

## 1. Keep the add-on separate

1. Keep the VR project, OpenXR code, settings, assets, and packaging in [`VR`](README.md). The package in [`Package`](Package/) already requires Barotrauma 3D and declares a Windows client plugin. The current entry point and `b3dvr_probe` are in [`VrPlugin.cs`](Source/VrPlugin.cs).
2. Use the checkout at `A:\gameassets\barotrauma3d` for mod changes. Use [Barotrauma 1.15.33.2 source](../resources/Barotrauma-Source-Code-1.15.33.2/) as the reference for the game's plugin loader, simulation, inventory, and GUI. Build against the matching installed game assemblies.
3. Add a versioned VR integration interface to the base mod alongside [`ViewApi`](../Workshop/WorkshopPlugin.cs#L115). Expose renderer readiness, frame rendering, player and ship transforms, controller-ray picking, and movement and interaction intents. Keep OpenXR ownership and VR-specific state in the add-on. Have the add-on report an incompatible base version or missing runtime and leave the desktop game usable.

## 2. Open a Direct3D 11 session

4. Start from [`OpenXrProbe.cs`](Source/OpenXrProbe.cs). Keep headset discovery, frame submission, swapchains, and actions in the Windows x64 OpenXR session code. The release build calls the supplied native loader through C# bindings kept in the VR project. [OpenXR session](Source/OpenXrSession.cs) · [OpenXR actions](Source/OpenXrActions.cs)
5. Enable `XR_KHR_D3D11_enable` and query the graphics requirements. Compare the required adapter LUID and minimum feature level with the game's SharpDX D3D11 device exposed through `GraphicsDevice.Handle`. Use that device for the OpenXR session and report a mismatch before attempting to create it. [Graphics requirements](https://registry.khronos.org/OpenXR/specs/1.1/man/html/xrGetD3D11GraphicsRequirementsKHR.html) · [D3D11 session binding](https://registry.khronos.org/OpenXR/specs/1.1/man/html/XrGraphicsBindingD3D11KHR.html)
6. Enumerate stereo view sizes, supported swapchain formats, and blend modes. Create the eye swapchains and matching MonoGame render targets. Start with a GPU copy from each MonoGame eye target into its acquired OpenXR texture, using compatible formats and sample counts.
7. Handle OpenXR session events and start, stop, and dispose resources in order. Clear held actions when focus is lost. Release swapchain images before submitting a frame and destroy XR resources during shutdown without disposing the game's graphics device.
8. Add the frame loop in the existing render path. Wait and begin once, locate both eye poses and fields of view at the predicted display time, acquire and wait for images, render, release the images, and submit the stereo projection layer. For frames with `shouldRender` false, end the frame with zero layers. Draw a simple scene first to establish the submission path before routing the submarine renderer through it. [Frame timing](https://registry.khronos.org/OpenXR/specs/1.1/man/html/xrWaitFrame.html)

## 3. Render the submarine and align tracking

9. Split [`SmokeRenderer.Draw3DFrame`](../ModFiles/TestLauncher/Rendering/SmokeRenderer.cs#L790) into shared frame preparation and per-view drawing. Advance water, particles, and world state once. Draw view-dependent geometry, effects, and HUD for both eyes. Keep shared visibility conservative enough for both eyes or compute it per eye.
10. Convert OpenXR tracking-space metres into the mod's scene axes in one place. Attach that tracking origin to the player's body in the current submarine or exterior reference frame. Use the headset's per-eye poses and asymmetric projections. Supply a stable body heading for movement and shoulder placement while the headset can turn independently.
11. Add standing and seated calibration, recentering, and wall clearance. Disable desktop swim banking and stroke-driven FOV for VR. Use the stock crouch input for physical crouching with separate down and up thresholds, and retain button crouch for seated play. Apply the tracked height change once.
12. Preserve the game's graphics state around VR draws and mirror an eye to the desktop if a mirror is enabled. Restore the regular desktop camera and input when the XR session stops.

## 4. Add movement, interaction, and tracked arms

13. Define OpenXR actions for each controller's grip pose, aim pose, trigger, grip, sticks, buttons, and haptics. Bind Quest Touch defaults and expose remapping. Feed walking, snap or smooth turning, crouch, and other actions through [`GameplayAdapter.cs`](../ModFiles/TestLauncher/Gameplay/GameplayAdapter.cs).
14. Add direct reach and a short aim ray. Use the existing scene picker, wall occlusion, and stock reach checks before sending a pickup, button press, or tool action. Give UI focus first claim on its inputs and resolve world grip targets before arming swim strokes.
15. Extend the existing [two-bone arm solver](../ModFiles/TestLauncher/Rendering/CharacterModels.cs#L440) with calibrated palm targets, stable elbow direction, reach and rotation limits, and suit clearance. Apply tracked arms over the normal body pose so the legs and torso retain their animations. Use scene depth for arms and a consistent constrained pose for the hand, tool model, and tool use. Blend the affected arm back toward the stock pose on tracking loss. Let the game's ragdoll take over when it activates.
16. Add **Stick** ladder mode using Barotrauma 3D's existing attach, auto-grab, and dismount rules. Map stick up and down to fixed climb and descend directions. Add **Manual** mode with rung-local hand targets, hand-over-hand pulls, and release to detach. Convert controller motion into the stock climb inputs so the existing speed, collision, and exits still apply.

## 5. Put the UI and equipment in the world

17. Draw the existing inventory and status view to a MonoGame texture once per frame. Render it as a room-anchored panel in both eyes. Convert controller ray hits into panel pixels and route hover, click, drag, and scroll through the game's input path. Keep a drag captured until release, panel closure, or tracking loss. [Game GUI draw](../resources/Barotrauma-Source-Code-1.15.33.2/Barotrauma/BarotraumaClient/ClientSource/Screens/GameScreen.cs#L186) · [Game pointer input](../resources/Barotrauma-Source-Code-1.15.33.2/Barotrauma/BarotraumaClient/ClientSource/PlayerInput.cs#L263)
18. Add the wrist status display, object prompts, repair progress at the breach, and persistent critical-alert icons. Bind those to the game's health, oxygen, equipment, and interaction state. Reuse the panel path for treatment, chat, wiring, navigation, sonar, turret, and camera feeds.
19. Add two adjustable waist clips that mirror specific slots in the equipped toolbelt. Render the stored items, highlight compatible empty clips, draw with grip, and release to stow. Use stock inventory transfers, keep the item in hand if a stow fails, and update the clips from the actual belt contents.

## 6. Add exterior swimming and repair

20. Implement **Stick** swimming first. Send horizontal direction and independent rise or sink through the existing swim movement and cave-depth constraints. Keep head pitch independent of travel by default.
21. Implement **Arm Stroke** using deliberate sweeps from an empty hand with grip held. Build the thrust from controller motion relative to the player, cap it to existing movement limits, and decay it into a brief glide. In **Hybrid**, let the sticks take over while deflected. Clear pending strokes when a hand grabs a rung or tool, a panel opens, or tracking drops.
22. Route the welder through the tracked tool pose and existing repair action. Add breach progress and wrist fuel status. Let the free hand paddle while the tool hand keeps its grip and preserve the ladder-versus-swim handoff around flooded hatches.

## 7. Finish the client and package it

23. Keep movement, inventory, tool use, and damage on the existing gameplay and multiplayer paths. Map VR swimming to the same server inputs as the base mod. Keep tracked arm poses local for the initial release and use stock animation for remote players.
24. Save bindings, height and recenter preferences, wrist side, panel settings, ladder mode, swimming mode, and hip clip offsets through the plugin's settings. Add clear messages for incompatible dependencies, loader errors, headset disconnects, and unsupported graphics devices.
25. Add separate timing for frame preparation, the two eye passes, and GPU copies. Keep shadow updates, UI capture, and other reusable passes shared where possible. Offer an eye render scale and use the game's existing graphics options for expensive effects.
26. Update [`Build.ps1`](Build.ps1) to stage the release plugin, its managed runtime dependencies and dependency manifest, the Windows OpenXR loader, settings, and assets in one package. Keep Barotrauma 3D declared as a required dependency. Document Windows PC VR, Quest Link, the supported base mod version, and the in-game code approval step.
27. Stage the finished add-on under `LocalMods` for Barotrauma's Workshop publisher. Use a separate Workshop listing and declare Barotrauma 3D under Required Items. The release package should contain the VR files subscribers need, with the headset runtime supplied by Meta Horizon Link. [Barotrauma Workshop publishing](https://regalis11.github.io/BaroModDoc/Intro/Publishing.html)
