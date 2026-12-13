# Barotrauma Auto-Play

A single-player client mod that hands your crew to vanilla AI under an automatic captain. It works on its own with the stock 2D camera. When **Barotrauma 3D** is also enabled, Auto-Play follows crewmates with the 3D camera and uses the 3D mod's movement bindings. Neither mod requires the other.

## Build and install

From the workspace root:

```powershell
.\Extras\AutoPlay\Build-AutoPlay.ps1
```

```powershell
.\Extras\AutoPlay\Install-LocalMod.ps1
```

The build writes the content package to `Extras\AutoPlay\Barotrauma Auto-Play`. Both scripts take `-BarotraumaDirectory`, and the build also takes `-ModVersion`, the same as the 3D mod's scripts. It runs on the game's own plugin loader (Barotrauma 1.15 and later), so LuaCs is not needed. Enable **Barotrauma Auto-Play** in the Mods tab and approve its code when the game asks. Diagnostics go to `barotrauma-autoplay.log` in the game directory.

For Steam publication, no required items are needed. Barotrauma 3D is optional, so don't list it as required.

## Playing

In a single-player round, press **F6** to let the current crewmate run on vanilla AI and follow them. The stock crew-switch keys (**Z**/**X**, the controller bumpers) or a pick in the crew list ride along with a crewmate (you see their HUD and view while they keep working). A movement key takes control. Press **F6** again to take control of the original crewmate, or another survivor if the original crewmate died. In a campaign, Auto-Play resumes after a normal level transition. Rebind **F6** under **Settings → Mod Settings → Barotrauma Auto-Play**.

During a voyage, Auto-Play staffs the helm, reactor, and weapons, and assigns crew to repairs and emergencies. Weapons skill leads gunner selection. Job, travel distance, and the need for repair specialists also count. The captain respects existing crew orders and holds position for crew outside the submarine. Temporary captain orders clear when you take over.

At an outpost, the Auto-Play captain can choose an unlocked route and cargo missions, hire crewmates, and buy supplies from the campaign budget. Route scoring accounts for progress, risk, depth, mission pay, and hiring opportunities. The captain can buy a hull upgrade before a deep route when a merchant, funds, and materials are available.

## Barotrauma 3D compatibility

At run time, Auto-Play looks for the loaded `Barotrauma3D.Workshop` assembly and its public `Barotrauma3D.Workshop.ViewApi` class (version 1 or later). If that class is there, Auto-Play uses it to spectate, change targets, stop spectating, and read movement keys. If it's missing or the version is incompatible, Auto-Play logs it once and stays on the 2D camera. See `Source\ThreeDView.cs`.
