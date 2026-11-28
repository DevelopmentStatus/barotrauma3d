# Barotrauma 3D test launcher

Run the launcher from the workspace in PowerShell:

```powershell
.\Start-Barotrauma3DTest.ps1
```

The launcher builds the .NET 8 hook, stages the game under `build/test-game`, and opens it at 1280×720 in windowed mode. It defaults to `A:\SteamLibrary\steamapps\common\Barotrauma`. Use `-BarotraumaDirectory` to select another installation that supplies `0Harmony.dll`. The first launch stages the game content. Subsequent launches reuse those files.

The staged configuration uses the vanilla content package and a save directory inside the workspace. The launcher uses the existing executable, Steam integration, and Harmony binaries. Its .NET startup hook is scoped to the child process. The original Steam installation and source folder are read-only inputs.

The offline test launch dismisses the Steam initialization warning and closes the console it opened. Steam initialization still runs. Its diagnostic remains available with **F3**. The sandbox opens the crew list and keeps running while the window is unfocused, so a separate PowerShell window can send commands.

## Inspect the R-29 captain's window

```powershell
.\Start-Barotrauma3DTest.ps1 -R29
```

The test loads the stock R-29 and starts in first person at the captain's bridge spawn, aimed at the end-wall window. Close the debug console with **F3** if it is open. **F8** switches between the 3D view and the stock side view.

From a second PowerShell window, reset the heading and capture the 3D scene without the HUD or dialogs.

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d look 0 7'
.\Send-Barotrauma3DDebugCommand.ps1 ':3d capture world'
```

The image is saved to `build/test-game/r29-ship-world.png`. In an unpowered round, `:3d lighting off` makes the end-wall geometry easier to inspect. Use `:3d capture` for a full frame with the HUD at `build/test-game/r29-ship.png`.

## Test corridor (testing only)

```powershell
.\Start-Barotrauma3DTest.ps1 -Corridor
```

Loads a generated 60 m corridor instead of a stock sub: five 12 m rooms joined by open doorways, a lamp every 3 m (alternating warm and cool, running without power), a ladder up to a platform in each room, stairs up to a landing in every other room, cabinets and lockers against the back wall, loose crates and tools on the floor, and one crew member per room. Use it for lighting, shadow and culling checks along a long sight line. Regenerate it with `python Tools\make_test_corridor.py`, which writes `ModFiles\TestSubs\TestCorridor.sub`. The launcher registers it in the staged copy of `Vanilla.xml` only; the next launch without `-Corridor` restores the stock file.

## Inspect another biome

```powershell
.\Start-Barotrauma3DTest.ps1 -Biome HydrothermalWastes
```

The sandbox normally rolls its biome from the fixed seed. `-Biome` forces one of `ColdCaverns`, `EuropanRidge`, `TheAphoticPlateau`, `TheGreatSea`, `HydrothermalWastes` or `EndZone` (tab completion lists them). The level difficulty moves to the middle of that biome's range, so level parameters and creatures match the biome. Use `-Difficulty 0-100` to override the difficulty. Use `-Seed` with up to 32 letters or digits for a different layout in the same biome. The default seed `abcd` keeps the layout repeatable. These options combine with `-R29`, `-Mule` and `-Beacon`. They do not apply to `-Campaign`. The log line records the biome, seed and difficulty that loaded. [biomes.md](biomes.md) describes each biome and its 3D look.

## Play a campaign or visit an outpost

```powershell
.\Start-Barotrauma3DTest.ps1 -Campaign
```

Start or load a single-player campaign from the main menu. The launcher reads campaign saves from `build/test-game/Data/Saves`. Press **F8** once you control a character. While docked, the submarine and outpost share a 3D scene, so opening the docking passage reveals the room on the other side before you cross. Nearby outpost and submarine geometry also appears in the exterior view. The selected view carries over when the campaign loads a new level.

## Send a debug command

Once the sandbox has loaded, run these from the workspace in a separate PowerShell window:

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':status'
.\Send-Barotrauma3DDebugCommand.ps1 'showperf'
```

`:status` reports the crew, player control, elapsed round time, and open overlays. The bridge accepts `:status` and `:3d` commands in offline rounds. In the original sandbox it also forwards commands to the built-in Barotrauma console and returns any immediate messages. In a campaign, enter Barotrauma console commands in the game.

## Barotrauma 1.15 update checklist

- [x] Connect the ethanol generator prefab to its 3D model.
- [x] Rebuild the Workshop package with the generator, grow light, intake vent, and planter goggles. Run `Tools\Test-Update115Package.ps1` after each rebuild to check the manifest and model files.
- [ ] Check the generator and other new fixtures in game.
- [ ] Walk the updated outposts and docking extensions.
- [ ] Walk the Mule and board both types of NPC encounter subs.
- [ ] Swap a turret and compare both new pulse-laser ammo effects.
- [ ] Check planter interactions, wiring, and placement with Alt.
- [ ] Check a rotating engine and its exhaust.

Run a scenario from PowerShell. The example starts the stock Mule in a fixed-seed sandbox.

```powershell
.\Tools\Test-Update115Package.ps1
.\Tools\Invoke-Update115Playtest.ps1 Mule -Action Launch
.\Tools\Invoke-Update115Playtest.ps1 Mule -Action Prepare
.\Tools\Invoke-Update115Playtest.ps1 Mule -Action Check -Capture
```

Use `Outposts`, `Mule`, `Encounters`, `Turrets`, `Farming`, `Engines`, or `Fixtures`. Run the script with just the scenario name to print its checklist. After launching, enter a round and take control of a character before running `Prepare`. In the farming sandbox, use a character with free inventory slots and both hands free before running it. For campaign scenarios and fixed fixture placement, `Prepare` prints the commands to enter in the F3 console.

Start with a fresh staged campaign for Meltwater. Use staged saves or campaign travel for the named outposts, encounters and turret purchases. The engine scenario requires a staged test sub with a powered item that combines the Engine and Turret components. Use a second fixture with particles disabled for the exhaust check.

Run `Check` at each point you want to record. It verifies that the 3D ship view has rendered and the interior is loaded, then writes scenario diagnostics and optionally a screenshot to `build/update115-playtests`. Use the printed checklist to judge visual and interaction results in game. The sandbox reads workspace models. For a final release check, also enable and exercise the rebuilt Workshop package through the game's plugin loader.

## Startup sequence

1. The launcher passes `--barotrauma3d-test -skipintro`. The mod recognizes the first flag, and the game recognizes the second. Starting the executable normally leaves the test hook inactive.
2. The hook checks for the installed `GameMain.Update(GameTime)` and `MainMenuScreen.QuickStart(bool, Identifier, float, LevelGenerationParams)` signatures. It waits for content loading and any splash screen to finish, then temporarily clears the game's loading-screen keypress requirement while `Update` runs. A Harmony finalizer restores the original value even if `Update` throws.
3. Once the loading screen closes, the hook requires the main menu and cancels if there is an active connection, a pending connection, or a game session. It checks the first matching entry against the selected stock submarine file to avoid the game's random-sub fallback.
4. The hook consumes the launch request, then calls `QuickStart` with the stock submarine, fixed seed `abcd`, and difficulty `50`. With `-Biome` or `-Seed`, a Harmony prefix on `LevelData.CreateRandom` replaces the seed and biome, and the difficulty passed to `QuickStart` follows the biome. A startup failure uses `GameMain.QuitToMainMenu(save: false)` to return to the menu.

## Verification

- Two windowed launches of Steam build `1.13.5.0+0a9af9a7f0efeef46d63a4fe80103b4446a21dee` entered the Humpback sandbox without menu input and reported seed `abcd`.
- A launch without the test flag left the hook inactive. A pending loopback connection canceled the test. Temporarily removing Humpback from the staged copy canceled the test after content loaded, without substituting another submarine.
- An injected exception after `QuickStart` initialized the round returned to the main menu and cleared the game session.
- A frame capture confirmed a 1280×720 window and the vanilla crew and inventory HUD. The updated launch reported five crew, an assigned player character, advancing round time, zero open message boxes, and a closed debug console. Keyboard movement still needs an interactive check.
- The live command sender returned confirmation when `showperf` enabled and disabled the performance display.
- The stock Humpback file contains one fuel rod already loaded in its reactor. Spare rods from round-generated supplies were not counted.
- Check `build/test-game/barotrauma3d-test.log` for the build, submarine, seed, and outcome. Each run appends to this file. The [renderer smoke test](render-smoke-test.md) runs in the same scene.
- For a manual test, enter `quickstart Humpback` in the main-menu console. The console command uses a random seed. [Official console documentation](https://www.barotraumagame.com/wiki/Console_Commands)
