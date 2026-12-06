# Multiplayer support plan

Goal: players who subscribe to Barotrauma 3D get the 3D view and controls on any multiplayer server, including one they host from the menu. Players without it, and the server, need nothing. Checked against the Barotrauma 1.15.33.2 source in `resources/Barotrauma-Source-Code-1.15.33.2`.

## Why it doesn't work today

The mod turns itself off when `GameMain.NetworkMember` is set:

- [SmokeRenderer.cs:446](../ModFiles/TestLauncher/Rendering/SmokeRenderer.cs) `IsPlaying` requires `!hasConnection()`, so the 3D view never starts.
- [GameplayAdapter.cs](../ModFiles/TestLauncher/Gameplay/GameplayAdapter.cs) suspends sampling (line 276), `Allowed` (476), `Move` (506) and turret aim (639).
- The `wiring kit` debug command is offline only (432).

Hosting from the menu starts a separate `DedicatedServer` process and the host joins it as a client, so the host is blocked too.

## What the source says is already fine

**The plugin stays loaded on join.** `ModDownloadScreen.enableAndSelect` keeps every package where `HasMultiplayerSyncedContent` is false. Ours qualifies: the `PluginInfo` file is client-only (so it's not synced), and the `Other` and `Text` files are all `[NotSyncedInMultiplayer]`. The server never sees the mod and never asks players for it.

**Nothing server-side is needed.** A client controls its character only through `NetInputMem`, built in `Character.UpdateNetInput` (client `CharacterNetworking.cs:43-110`), plus a few component events. Every hook the mod uses feeds into one of these:

| Mod feature | What the server receives | Status |
|---|---|---|
| Walk, climb, crouch, run, ragdoll (`SetInput` in `Move`) | Key flags: `Left/Right/Up/Down/Run/Crouch/Ragdoll` | Works. `Move` runs in the `DoInteractionUpdate` prefix inside `ControlLocalPlayer`, before `UpdateNetInput` reads the keys. |
| 3D aim (`ApplyAim` sets `CursorPosition`) | `intAim`: the angle from `AimRefPosition`. The server rebuilds the cursor 500 units out (server `CharacterNetworking.cs:122`). | Works. Only the direction matters for weapons. |
| Turret / periscope aim | Same angle. For a turret, `AimRefPosition` is the barrel position (`Character.cs:660`). | Works once the 639 gate is removed. |
| 3D item / character focus (`ChooseItem`, `ChooseCharacter`) | `interact` = `focusedItem.ID` / `FocusedCharacter.ID`. The server checks it again with its own `CanInteractWith`. | Works, but see risk R2. |
| Attach placement | `Holdable.ClientEventWrite` sends the client's attach position. | Works. Check that the server accepts the position (R3). |
| Wire laying | `Wire.ClientEventWrite` sends the client's last node position. | Works. Same check (R3). |
| Connection panel wire pick | The panel's own client event | Works |
| 3D depth (`Strafe`, `SwimDepth`) | Nothing. It's only a camera/body offset across the hull. | Fine, as long as it stays visual only. |
| Renderer patches (`FarCharacterPhysics`, lighting, sprites) | Nothing. Client simulation isn't authoritative. | Fine |

## What breaks if we just remove the gates

**B1 – Swimming rubber-bands.** The `TargetMovement` postfix replaces swim movement with the analog camera stroke (`swimWish.XY * swimSpeed`). The server doesn't have the mod, so it runs stock `GetTargetMovement` from the four flags: an 8-way direction at full speed. Client prediction (`memLocalState`) won't match, and the server keeps correcting the diver. Example: a shallow dive at -13° sends `Right+Down`, so the server swims at -45°.
Fix: in multiplayer, skip the `swimActor` override and leave swimming to the flags. Choose flags by octant (a component above sin 22.5° ≈ 0.38 instead of 0.12) so the 8-way direction is the one closest to the stroke. Keep the Z part (depth), since it's local.

**B2 – Dropping through platforms with Ctrl.** `dropActor` forces `TargetMovement.Y ≤ -0.5` on the client, and `AfterInteraction` then releases `Down` when no ladder was grabbed. `UpdateNetInput` runs after that, so the server sees no `Down` and doesn't ignore the platform, while the client does.
Fix: in multiplayer, keep `Down` held for the drop and skip the `dropActor` override. Stock `Down` gives `Y = -1`, which already sets `IgnorePlatforms` on both sides. Check that this doesn't grab a ladder by accident; that was the reason for the release.

**B3 – Debug commands that change the simulation.** `WirePick.GiveKitForTest` calls `TeleportTo` and `TryInteract` directly. Keep these offline only.

## Plan

### Phase 0 – Correct the Workshop text (now)
- In `workshop-description.txt:39`, say single-player only for now. Ship this right away so no one else follows instructions that can't work.

### Phase 1 – Turn it on in multiplayer
1. Add one `GameSession` helper, `IsMultiplayer => NetworkMember is not null`. Replace every `network.GetValue(null) is not null` check with it, used as a mode switch rather than a block.
2. `SmokeRenderer.IsPlaying`: remove `!hasConnection()`. Keep the `GameScreen` and `GameSession` checks so the lobby and menus stay 2D.
3. `GameplayAdapter`: remove the gates in `Sample`, `Allowed`, `Move` and turret `ApplyAim`. Keep `wiring kit` (and any other debug command that teleports or forces interaction) offline only.
4. Fix B1 (swimming uses flags in multiplayer) and B2 (drop holds `Down`).
5. Add a settings toggle, "Allow in multiplayer" (default on), so a player can stay in 2D on a server without disabling the mod.

### Phase 2 – Round lifecycle in multiplayer
These states don't happen in single-player, so check that each one falls back cleanly:
- Spectating, dead or waiting to respawn (`Character.Controlled == null`): stay in 2D or use a free camera, and never keep the previous actor.
- Respawn shuttle, and controlling a new character mid-round (`camera.Actor` changes).
- Round end → lobby → next round: `TrackLevel` and the ship caches must reset, the same as for a new single-player level.
- Disconnect or kick mid-round: no stale Harmony state. `Dispose` already unpatches.
- Server-forced control changes (GM `control` command, possession) and `ViewTarget` set by the server.
- Chat box and voice: `InputAvailable` already blocks typing, but check the voice key against `SuppressBinding` (V is claimed).

### Phase 3 – Other players
- Without the relay below, remote players have no 3D depth or camera pitch. The renderer draws them at depth 0 (`EntitySprites.cs:703`), facing from `Dir` and the aim angle. Your own body may look off-centre to you, while others see you centred.
- Remote players' held items and aim pose come from the synced cursor angle. Check that `EntitySprites.Held` reads the angle and not the cursor distance (the server uses 500 units).

## Optional 3D relay (server plugin)

Goal: 3D players see each other at the right depth, turned and looking the way they really are. It must stay optional: a server without the relay works as in Phase 1, and players without the mod never download anything or see an error. Everything below is checked against the 1.15.33.2 source.

### What the source allows
- **One package, two assemblies.** `PluginInfo` takes several `MainAssemblyInfo` entries. Each side loads only the one whose `Targets` matches (`PluginAssemblyInfo.ShoudLoad`). The dedicated server has no approval prompt.
- **Still not required to join.** A package with both client and server assemblies counts as synced by default (`PluginInfoFile.cs:64-75`), and then everyone has to download it. An explicit `notSyncedInMultiplayer="true"` on the `<PluginInfo>` root overrides that. With it, `HasMultiplayerSyncedContent` stays false: the server doesn't list the package, clients aren't asked to download it, and a client's copy stays enabled on join.
- **Messages:** `IGameNetwork` (`Send`, `SendToClient`, `RegisterHandler`) with `[NetworkSerialize]` record structs, which support arrays (`ArrayMaxSize`). Delivery is always reliable.
- **The trap:** every plugin message is tagged with a hash of the whole content package (`PluginLoader.cs:438`). If the receiver has no plugin with that hash, it logs an error (`PluginData.NetReadInit`: "Received a message from a plugin … that is not loaded"). So no plugin message may ever reach a client or server that doesn't have exactly this version.
- **The way around it:** plugin settings travel the same way but are silent when the hash is unknown (`SettingsServiceNetworking.TryResolveService`: "server-side plugins with an optional client"). They're also silent when a setting id isn't registered on the receiver (`ReadSetting`). Every client asks for all plugin settings when it reaches the lobby (`NetLobbyScreen.cs:2365`).

### Handshake
1. **Server → client, silent:** the server plugin registers a hidden `ServerAuthority` setting, `RelayProtocol = 1`. The client plugin registers the same id with the same sync mode, using a custom `BaseSetting<int>` whose `Load`/`Save` do nothing and whose `ReadMessage` records the current connection. Clients without the mod, or with a different version (a different hash), ignore it without any message.
2. **Client → server:** only after receiving `RelayProtocol` on the current connection, the client sends `Hello(protocol)`. The hashes are guaranteed to match by then, so the server never sees an unknown hash. Reset the flag whenever `NetworkMember` changes or is cleared.
3. **Server bookkeeping:** keep a set of clients that said hello. Remove a client when it disconnects. Only those clients get relay messages, so nobody else can get an error.

### Data
- Client → server, `ViewState` (`RelayView`), 13 bytes as built (protocol 2): `ushort CharacterId`, `short DepthMm` (body depth), `ushort Yaw` (body yaw mapped to 0…65535), `short SwimElevationMrad`, `byte SwimBlend`, `short HeadYawMrad`, `short HeadPitchMrad`. The last two carry the "Head follows where you look" setting: the head's turn from the body and the look's elevation, with `HeadPitchMrad = short.MinValue` meaning the head keeps vanilla's angle. Receivers turn the head bone and helmet lamp side to side and feed the pitch to `HeadLook`, which aims vanilla's neck-clamped `RotateHead` at it. Protocol 1 had no head fields. Each member has its own `[NetworkSerialize]`, so the field order follows the source line in both assemblies. Sent at 10 Hz while it changes beyond a small threshold, plus once a second as a keepalive. Sent only while the 3D view is on and the player controls a character.
- Server → each hello'd client, `ViewBatch`: an array of `ViewState` (max 32), at 10 Hz. Skip the receiver's own entry, drop entries older than 2 s, and skip the message when nothing changed.
- The server checks each message: `CharacterId` must be `client.Character.ID` (anything else is dropped), depth is clamped to the hull depth, and at most 20 messages per second are accepted per client. The server never applies the data to the simulation; it only forwards it.
- Bandwidth: 16 players × 9 bytes × 10 Hz ≈ 1.5 KB/s down per 3D client. Negligible.

### Client rendering
- As built, `Rendering/RemoteViews.cs` keeps only the latest update per character ID. The drawn values ease towards it at 12/s; yaw takes the shortest arc. That's simpler than buffering two samples, and a burst of late updates can never pull a body backwards. After 1.5 s with no update, the body eases back to depth 0 and stock facing, then the entry is dropped.
- What gets sent is the body's own depth, `PlayerViewState.Head.Z`, the same value the local body is drawn at. Remote bodies therefore land in the same frame.
- In `EntitySprites.cs`, non-player humans use the remote depth when no seat or station applies (those keep their fixed depth, same as now; ladders still override later).
- Modelled remote humans turn with `CharacterModels.TurnTo`, the same turn the local body uses, about their torso. A machine they're operating takes priority. Swim tilt goes through a `SwimTilt` overload.
- No head pitch: the character rig has no head-pitch support, so pitch isn't sent. Add it to `RelayView` (as a protocol bump) if the rig ever gets it.
- Sprite-only humans keep facing the camera; they get only the depth.

### Build and packaging
- New project `Relay/Barotrauma3D.Relay.csproj` (net8.0) that references publicized copies of `DedicatedServer.dll` and `BarotraumaCore.dll`, plus `IgnoresAccessChecksTo("DedicatedServer")`, and compiles a shared `Shared/RelayProtocol.cs` (header enum, structs, protocol number). The client project compiles the same shared file. It outputs `bin/Server/Barotrauma3D.Relay.dll`.
- `PluginInfo.xml`:
  ```xml
  <PluginInfo notSyncedInMultiplayer="true">
    <MainAssemblyInfo AssemblyPath="%ModDir%/bin/Client/Windows/Barotrauma3D.Workshop.dll" Targets="Client" Platforms="Windows" />
    <MainAssemblyInfo AssemblyPath="%ModDir%/bin/Server/Barotrauma3D.Relay.dll" Targets="Server" />
  </PluginInfo>
  ```
  The server assembly has no `Platforms` value, so Linux dedicated servers load it too (managed code, and only `IGameNetwork`/`Client`/`Character` are used).
- `Build-Workshop.ps1` builds both projects and adds the server DLL to the filelist as `Other`.

### Steps
1. *(Built, not yet tested in game.)* Packaging only: add an empty server plugin and the new `PluginInfo`. `Relay/` holds the project; it logs "[Barotrauma 3D] Server relay loaded" on the server console. Check that a client without the mod can join a server that has it (no download prompt), and that a client with it keeps it enabled.
2. *(Handshake confirmed in game on 2026-11-28: a Steam window and a no-Steam window joined the no-Steam dedicated server from `Start-NoSteamInstance.ps1 -Server`, and both logged "The server relay answered", the second with "3D players connected: 2". The no-download join and the version-mismatch checks still need testing.)* Handshake: the setting and hello, with log lines on both sides. The protocol types live in `Shared/RelayProtocol.cs`, the client half in `Workshop/RelayClient.cs`. Expected logs: server console "&lt;name&gt; has the 3D mod. 3D players connected: N"; client `barotrauma3d-workshop.log` "This server runs the Barotrauma 3D relay. Said hello." then "The server relay answered". Check with mismatched versions (rebuild with a different `-ModVersion`) that neither side logs an error.
3. *(Confirmed working in game, 2026-11-28.)* Relay: `RelayView` (`ViewState`) and `RelayViewBatch`, with the server checks (own living character only, at most one every 40 ms, depth clamped). The server sends batches from `PluginOnPostUpdateDelegate`, drops players through `PluginClientDisconnectedDelegate`, and stops relaying a view after 2 s. Expected client logs: "Sending this player's 3D view to the relay", then "Receiving other players' 3D views".
4. *(Confirmed working in game, 2026-11-28.)* Rendering: `RemoteViews`, easing, depth, yaw and swim tilt. There's no pitch (see above).
5. *(Done.)* Docs and Workshop text: the description has a Multiplayer section and the changelog has an unreleased entry.

### To check during testing
- When hosting from the menu, `DedicatedServer.exe` reads the same `config_player.xml`, so it should enable the package. Confirm the server log lists it.
- A Linux dedicated server loading a DLL built against the Windows `DedicatedServer.dll`.
- Reliable delivery at 10 Hz under packet loss: old updates may arrive in a burst. Interpolation should hide that, and a stale update must never move a character backwards.

## Risks to check in testing

- **R1 Prediction drift:** with B1/B2 fixed, walking should cause no more corrections than stock. Measure by logging how often the client corrects its position (`ClientReadPosition` error) in 3D and in 2D.
- **R2 Direct-focus items:** `previewDirectFocus` focuses door buttons and controls outside the stock `FindClosestItem` list. If the server's `CanInteractWith` rejects them, the click does nothing, or the server resets the Holdable (server `CharacterNetworking.cs:145`). Test doors, buttons and ladders reached only through the 3D pick.
- **R3 Attach and wire positions:** the server may clamp attach and wire node positions by reach. Test attaching to a far wall and laying long wires.
- **R4 Latency:** interaction labels and wire previews are client-side. Check that they stay correct at about 150 ms ping.

## Test setup

- Start `DedicatedServer.exe` from the game folder on localhost, and connect one client with the mod (the test launcher already reads `GameMain.ConnectCommand`). Optionally connect a second client without it.
- Add a `-Multiplayer` switch to `Start-Barotrauma3DTest.ps1`: start the server, connect, and print the client's position corrections per minute from `barotrauma3d-workshop.log`.
- Pass criteria: walk, climb, swim, drop, interact, attach, lay a wire, use a turret, die and respawn, end the round, play the next round. All with no more rubber-banding than stock 2D, and the player without the mod unaffected.
