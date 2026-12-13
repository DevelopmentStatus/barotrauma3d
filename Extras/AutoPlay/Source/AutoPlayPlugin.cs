using Barotrauma;
using Barotrauma.Plugins;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace BarotraumaAutoPlay;

/// <summary>
/// Single-player Auto-Play: hands the crew to vanilla AI under an automatic captain and follows a crewmate.
/// Works with the stock 2D camera; with the Barotrauma 3D mod loaded it follows in 3D (see <see cref="ThreeDView"/>).
/// </summary>
public sealed class AutoPlayPlugin : IBarotraumaPlugin
{
    private static readonly Harmony Harmony = new("barotrauma.autoplay");
    private static bool autoPlayWasDown;
    private static GameSession? autoPlaySession;
    private static Level? autoPlayLevel;
    private static Character? originalCharacter, followedCharacter;
    private static string? autoPlayIconPath;
    private static GUIImage? autoPlayIcon;
    private static CaptainPlanner? captain;
    private static CampaignCaptain? campaignCaptain;
    private static readonly EventResponder events = new();
    // Hands-on: the player drives one crewmate (picked from the crew list) while the captain keeps running everyone else.
    private static bool handsOn, resumeHandsOn, moveWasDown;
    // The crewmate the player took over with a movement key (a crew-list pick of anyone else just switches the view).
    private static Character? takenOver;

    /// <summary>Called by the game's plugin loader (Barotrauma 1.15+) before the package's content loads.</summary>
    public void Init()
    {
        ContentPackage package = PluginServiceProvider.GetService<IContentPackageRetrievalService>().ContentPackage;
        autoPlayIconPath = Path.Combine(package.Dir, "Textures", "AutoPlayStatus.png");
        // Registered here; the game loads the saved value once the package's content has loaded.
        AutoPlayInput.Register(PluginServiceProvider.GetService<ISettingsService>());
    }

    public void OnContentLoaded()
    {
        var update = AccessTools.DeclaredMethod(typeof(GameMain), "Update", [typeof(GameTime)]);
        Harmony.Patch(update, postfix: new HarmonyMethod(typeof(AutoPlayPlugin), nameof(AfterUpdate)));
        var hud = AccessTools.DeclaredMethod(typeof(GameScreen), nameof(GameScreen.AddToGUIUpdateList));
        Harmony.Patch(hud, postfix: new HarmonyMethod(typeof(AutoPlayPlugin), nameof(AddAutoPlayStatusIcon)));
        var saveOrders = AccessTools.DeclaredMethod(typeof(CharacterInfo), nameof(CharacterInfo.SaveOrders));
        Harmony.Patch(saveOrders, prefix: new HarmonyMethod(typeof(AutoPlayPlugin), nameof(ExcludeCaptainOrdersFromSave)));
        // Outpost events only start for and talk to Character.Controlled. During Auto-Play the player's own
        // character still has to receive them, so events see it as controlled while they update.
        var eventUpdate = AccessTools.DeclaredMethod(typeof(EventManager), nameof(EventManager.Update), [typeof(float)]);
        Harmony.Patch(eventUpdate, prefix: new HarmonyMethod(typeof(AutoPlayPlugin), nameof(BeforeEvents)),
            finalizer: new HarmonyMethod(typeof(AutoPlayPlugin), nameof(AfterEvents)));
        // Riding along: the viewed crewmate is Character.Controlled (so their HUD and periscope view show) but keeps
        // their AI. The game skips AI for the controlled character and reads the player's keys and mouse into it.
        Harmony.Patch(AccessTools.DeclaredMethod(typeof(AICharacter), nameof(AICharacter.Update), [typeof(float), typeof(Camera)]),
            postfix: new HarmonyMethod(typeof(AutoPlayPlugin), nameof(RideAlongAi)));
        Harmony.Patch(AccessTools.DeclaredMethod(typeof(Character), nameof(Character.ControlLocalPlayer)),
            prefix: new HarmonyMethod(typeof(AutoPlayPlugin), nameof(SkipRideAlongInput)));
        // The stock next/previous crewmate keys (Z/X, the controller bumpers) step from the crewmate being watched
        // rather than from the top of the list while Auto-Play has nobody under control.
        Harmony.Patch(AccessTools.DeclaredMethod(typeof(CrewManager), "TryAdjustIndex"),
            prefix: new HarmonyMethod(typeof(AutoPlayPlugin), nameof(StepFromWatched)),
            finalizer: new HarmonyMethod(typeof(AutoPlayPlugin), nameof(AfterStep)));
        // Auto-Play's "keep running when unfocused" is a temporary, in-memory change: a settings save during
        // Auto-Play writes the player's own choice instead.
        Harmony.Patch(AccessTools.DeclaredMethod(typeof(GameSettings), nameof(GameSettings.SaveCurrentConfig)),
            prefix: new HarmonyMethod(typeof(AutoPlayPlugin), nameof(BeforeConfigSave)),
            finalizer: new HarmonyMethod(typeof(AutoPlayPlugin), nameof(AfterConfigSave)));
        Log.Write("The game loaded the Auto-Play plugin.");
    }

    private static void RideAlongAi(AICharacter __instance, float deltaTime)
    {
        if (!ReferenceEquals(__instance, CaptainPlanner.RidingAlong) || !ReferenceEquals(Character.Controlled, __instance) ||
            GameMain.NetworkMember is not null || !__instance.Enabled || __instance.IsDead || __instance.IsUnconscious ||
            __instance.IsIncapacitated || __instance.CharacterHealth.Stun > 0f) { return; }
        if (__instance.AIController is { Enabled: true } ai) { ai.Update(deltaTime); }
    }

    private static void StepFromWatched(out bool __state)
    {
        __state = autoPlaySession is not null && Character.controlled is null && followedCharacter is { Removed: false };
        if (__state) { Character.controlled = followedCharacter; }
    }

    private static Exception? AfterStep(bool __state, Exception? __exception)
    {
        if (__state) { Character.controlled = null; }
        return __exception;
    }

    private static bool SkipRideAlongInput(Character __instance) => !ReferenceEquals(__instance, CaptainPlanner.RidingAlong);

    /// <summary>The character events treat as the player while Auto-Play drives the crew.</summary>
    internal static Character? AutoPlayPlayer =>
        autoPlaySession is null || CaptainPlanner.Driven is not null ? null :
        originalCharacter is { IsDead: false, Removed: false } own ? own :
        followedCharacter is { IsDead: false, Removed: false } followed ? followed : null;

    // Writes the backing field, not the property: the setter resets the camera and light view target.
    private static void BeforeEvents(out bool __state)
    {
        __state = AutoPlayPlayer is { } player && Character.controlled is null;
        if (__state) { Character.controlled = AutoPlayPlayer; }
    }

    private static Exception? AfterEvents(bool __state, Exception? __exception)
    {
        if (__state) { Character.controlled = null; }
        return __exception;
    }

    private static void ExcludeCaptainOrdersFromSave(ref Order[] __1)
    {
        if (captain is { } planner && __1.Any(planner.Owns))
        {
            __1 = __1.Where(order => !planner.Owns(order)).ToArray();
        }
    }

    private static void AddAutoPlayStatusIcon()
    {
        if (autoPlaySession is null || CaptainPlanner.Driven is not null && !handsOn || GUI.DisableHUD) { return; }
        if (autoPlayIcon is null && autoPlayIconPath is { } path)
        {
            autoPlayIconPath = null;
            try
            {
                var texture = TextureLoader.FromFile(path, compress: false);
                if (texture is null) { return; }
                var transform = new RectTransform(Point.Zero, GUI.Canvas, isFixedSize: true);
                autoPlayIcon = new GUIImage(transform, new Sprite(texture, null, null), scaleToFit: true)
                {
                    ToolTip = TextManager.Get("barotraumaautoplay.active")
                };
            }
            catch (IOException error)
            {
                Log.Write($"Could not load the Auto-Play status icon. {error.Message}");
            }
        }
        if (autoPlayIcon is not { } icon) { return; }

        Rectangle area = HUDLayoutSettings.HealthBarAfflictionArea;
        int size = Math.Min(area.Height, GUI.IntScale(44));
        icon.RectTransform.NonScaledSize = new Point(size, size);
        icon.RectTransform.ScreenSpaceOffset = new Point(area.Right - size, area.Y + (area.Height - size) / 2);
        icon.AddToGUIUpdateList();
    }

    private static void AfterUpdate(GameMain __instance)
    {
        if (GameMain.GameScreen is null) { return; }
        try { UpdateAutoPlay(__instance.Paused); }
        catch (Exception error)
        {
            StopAutoPlay(restoreControl: true);
            Log.Write($"Auto-Play stopped after an error. {error}");
        }
    }

    private static void UpdateAutoPlay(bool paused)
    {
        KeyboardState keys = Keyboard.GetState();
        bool toggleDown = AutoPlayInput.ToggleDown(keys);
        bool togglePressed = toggleDown && !autoPlayWasDown;
        bool moveDown = AutoPlayInput.MoveDown();
        bool movePressed = moveDown && !moveWasDown;
        moveWasDown = moveDown;
        autoPlayWasDown = toggleDown;

        GameSession? session = GameMain.GameSession;
        if (campaignCaptain is { } campaign && (!ReferenceEquals(session?.Campaign, campaign.Campaign) ||
            GameMain.IsMultiplayer || ReferenceEquals(Screen.Selected, GameMain.CampaignEndScreen)))
        {
            StopAutoPlay(restoreControl: false);
        }
        if (autoPlaySession is not null && (!ReferenceEquals(autoPlaySession, session) ||
            !ReferenceEquals(autoPlayLevel, Level.Loaded) || !autoPlaySession.IsRunning || GameMain.IsMultiplayer))
        {
            StopAutoPlay(restoreControl: false, keepCampaign: campaignCaptain is not null);
        }
        if (session is not { IsRunning: true, CrewManager: { } crew } ||
            !ReferenceEquals(Screen.Selected, GameMain.GameScreen) || GameMain.IsMultiplayer) { return; }

        // Open event conversations no longer block the toggle: events keep treating the Auto-Play
        // character as the player, so the dialog survives the hand-over and Auto-Play answers it.
        bool shortcutsAvailable = AutoPlayInput.ShortcutsAvailable;
        if (CaptainPlanner.RidingAlong is { } leftRide && !ReferenceEquals(Character.Controlled, leftRide))
        {
            // Switching to someone else in the crew list makes the stock game park the previous crewmate for a few
            // seconds; one the player was only riding along with goes straight back to work.
            CaptainPlanner.RidingAlong = null;
            if (leftRide.AIController is HumanAIController leftAi) { leftAi.ObjectiveManager.WaitTimer = 0f; }
        }
        if (autoPlaySession is null)
        {
            bool resumingCampaign = campaignCaptain is not null;
            if (!resumingCampaign && (!togglePressed || !shortcutsAvailable)) { return; }
            if (resumingCampaign && CoroutineManager.IsCoroutineRunning("LevelTransition")) { return; }
            // After a level change, a player who was driving a crewmate keeps driving one.
            bool stayHandsOn = resumingCampaign && resumeHandsOn && Character.Controlled is { } driving && IsAutoPlayCrew(driving);
            Character? player = (campaignCaptain?.PreferredCharacter is { } preferred
                    ? crew.GetCharacters().FirstOrDefault(c => c.Info == preferred && IsAutoPlayCrew(c)) : null) ??
                Character.Controlled ?? (resumingCampaign ? crew.GetCharacters().FirstOrDefault(IsAutoPlayCrew) : null);
            if (player is null || !IsAutoPlayCrew(player) || !crew.GetCharacters().Contains(player))
            {
                if (!resumingCampaign)
                {
                    GUI.AddMessage("Auto-Play requires control of a living AI-capable crewmate.", Color.White, playSound: false);
                }
                return;
            }

            if (session.Campaign is SinglePlayerCampaign singlePlayer)
            {
                campaignCaptain ??= new(singlePlayer) { PreferredCharacter = player.Info };
            }
            autoPlaySession = session;
            autoPlayLevel = Level.Loaded;
            captain = new CaptainPlanner();
            KeepRunningInBackground(true);
            // Captain orders from an earlier level or session would otherwise look like the player's own orders.
            if (session.Campaign is not null) { CaptainPlanner.ClearStaleOrders(crew.GetCharacters()); }
            originalCharacter = followedCharacter = player;
            resumeHandsOn = false;
            if (stayHandsOn)
            {
                handsOn = true;
                takenOver = followedCharacter = Character.Controlled;
                NotifyHandsOn(Character.Controlled!);
                events.CloseRoundSummary();
                return;
            }
            crew.DisableCommandUI();
            player.ClearInputs();
            player.SelectedItem = null;
            player.ReleaseSecondaryItem();
            player.DeselectCharacter();
            Character.Controlled = null;
            ThreeDView.StartSpectating(player);
            NotifyFollowing(player);
        }
        else if (CaptainPlanner.RidingAlong is { } rider && ReferenceEquals(Character.Controlled, rider))
        {
            if (rider.IsDead || rider.Removed)
            {
                EndRide(crew);
            }
            else if (movePressed && shortcutsAvailable && !rider.IsIncapacitated)
            {
                // A movement key takes the wheel: from now on the player steers them and the captain covers their job.
                CaptainPlanner.RidingAlong = null;
                rider.ClearInputs();
                takenOver = followedCharacter = rider;
                handsOn = true;
                ThreeDView.StopSpectating(keepView: true);
                captain?.Replan();
                NotifyHandsOn(rider);
                return;
            }
            else if (togglePressed && shortcutsAvailable)
            {
                // F6 leaves their HUD and goes back to plain watching; pressing it again turns Auto-Play off.
                EndRide(crew);
                NotifyFollowing(rider);
                return;
            }
        }
        else if (Character.Controlled is { } picked && !ReferenceEquals(picked, takenOver))
        {
            // Picking a crewmate in the stock crew list rides along with them: their HUD, their view (the periscope
            // when they're on a gun), while their AI keeps doing their job. A movement key then takes control.
            if (handsOn)
            {
                // The crewmate the player was driving goes back under the captain.
                takenOver?.ClearInputs();
                handsOn = false;
                takenOver = null;
                captain?.Replan();
            }
            RideAlong(picked);
        }
        else if (Character.Controlled is { } driven)
        {
            // The player took the followed crewmate with a movement key. Auto-Play and the captain keep running
            // the rest of the crew and the campaign.
            if (togglePressed && shortcutsAvailable)
            {
                // F6 hands the crewmate back to the captain; pressing it again turns Auto-Play off.
                handsOn = false;
                takenOver = null;
                driven.ClearInputs();
                driven.SelectedItem = null;
                driven.ReleaseSecondaryItem();
                driven.DeselectCharacter();
                Character.Controlled = null;
                crew.DisableCommandUI();
                ThreeDView.StartSpectating(driven);
                GUI.AddMessage($"Auto-Play • {driven.Name} is back under the captain", Color.White, playSound: false);
                return;
            }
        }
        else if (handsOn)
        {
            // The driven crewmate died or the game released control: go back to watching.
            handsOn = false;
            takenOver = null;
            var watch = followedCharacter is { IsDead: false, Removed: false } alive ? alive :
                crew.GetCharacters().FirstOrDefault(c => !c.IsDead && !c.Removed);
            if (watch is null) { StopAutoPlay(restoreControl: false); return; }
            followedCharacter = watch;
            ThreeDView.StartSpectating(watch);
            NotifyFollowing(watch);
        }
        else if (movePressed && shortcutsAvailable && followedCharacter is { IsDead: false, Removed: false, IsIncapacitated: false } mover &&
            crew.GetCharacters().Contains(mover))
        {
            // A movement key while watching also takes control of the crewmate being followed.
            takenOver = mover;
            handsOn = true;
            ThreeDView.StopSpectating(keepView: true);
            Character.Controlled = mover;
            captain?.Replan();
            NotifyHandsOn(mover);
            return;
        }
        else if (togglePressed && shortcutsAvailable)
        {
            StopAutoPlay(restoreControl: true);
            return;
        }
        else if (followedCharacter is not { IsDead: false, Removed: false })
        {
            var living = crew.GetCharacters().Where(c => !c.IsDead && !c.Removed).ToList();
            if (living.Count == 0)
            {
                StopAutoPlay(restoreControl: false);
                return;
            }
            Character next = living[(living.IndexOf(followedCharacter!) + 1) % living.Count];
            if (!ReferenceEquals(next, followedCharacter))
            {
                followedCharacter = next;
                ThreeDView.FollowSpectatorTarget(next);
                NotifyFollowing(next);
            }
        }

        // The stock camera follows the watched crewmate in 2D and also anchors simulation distance in 3D.
        if (!handsOn && followedCharacter is { } target) { GameMain.GameScreen.Cam.TargetPos = target.WorldPosition; }
        // Hands-on, the player answers their own event conversations.
        if (!handsOn && !CoroutineManager.IsCoroutineRunning("LevelTransition")) { events.Update(AutoPlayPlayer); }
        if (!CoroutineManager.IsCoroutineRunning("LevelTransition")) { events.CloseRoundSummary(); }
        if (!paused && !CoroutineManager.IsCoroutineRunning("LevelTransition") &&
            !CoroutineManager.IsCoroutineRunning("SubmarineTransition"))
        {
            captain?.Update(session, crew, campaignCaptain?.Busy);
            campaignCaptain?.Update(session, crew);
        }
    }

    private static void RideAlong(Character crewmate)
    {
        CaptainPlanner.RidingAlong = followedCharacter = crewmate;
        Character.Controlled = crewmate;
        if (ThreeDView.IsSpectating) { ThreeDView.FollowSpectatorTarget(crewmate); }
        else { ThreeDView.StartSpectating(crewmate); }
        GUI.AddMessage($"Auto-Play • Riding along with {crewmate.Name}: they keep working (move to take control, F6 to just watch)",
            Color.White, playSound: false);
    }

    private static void EndRide(CrewManager crew)
    {
        if (CaptainPlanner.RidingAlong is { } rider && ReferenceEquals(Character.Controlled, rider)) { Character.Controlled = null; }
        CaptainPlanner.RidingAlong = null;
        crew.DisableCommandUI();
    }

    private static bool IsAutoPlayCrew(Character character) =>
        character is { IsDead: false, Removed: false, AIController: HumanAIController { Enabled: true } };

    private static void NotifyHandsOn(Character character) =>
        GUI.AddMessage($"Auto-Play • You're controlling {character.Name}; the captain runs the rest (F6 hands them back)",
            Color.White, playSound: false);

    private static void NotifyFollowing(Character character) =>
        GUI.AddMessage($"Auto-Play • Following {character.Name}", Color.White, playSound: false);

    private static bool? pauseOnFocusLostBefore;

    private static void BeforeConfigSave(out bool __state)
    {
        __state = false;
        if (pauseOnFocusLostBefore is null) { return; }
        var config = GameSettings.CurrentConfig;
        // Auto-Play holds the setting off. If it is on now, the player just turned it on in the settings menu.
        if (config.PauseOnFocusLost) { pauseOnFocusLostBefore = true; }
        if (pauseOnFocusLostBefore != true) { return; }
        __state = true;
        if (config.PauseOnFocusLost) { return; }
        config.PauseOnFocusLost = true;
        GameSettings.SetCurrentConfig(config);
    }

    private static Exception? AfterConfigSave(bool __state, Exception? __exception)
    {
        if (__state && pauseOnFocusLostBefore is not null)
        {
            var config = GameSettings.CurrentConfig;
            config.PauseOnFocusLost = false;
            GameSettings.SetCurrentConfig(config);
        }
        return __exception;
    }

    /// <summary>
    /// Auto-Play keeps the crew going while the game window is in the background (alt-tab); the player's own
    /// "pause when unfocused" choice comes back when Auto-Play stops. Changed in memory only, never saved.
    /// </summary>
    private static void KeepRunningInBackground(bool on)
    {
        var config = GameSettings.CurrentConfig;
        if (on)
        {
            pauseOnFocusLostBefore ??= config.PauseOnFocusLost;
            if (!config.PauseOnFocusLost) { return; }
            config.PauseOnFocusLost = false;
        }
        else
        {
            if (pauseOnFocusLostBefore is not bool before) { return; }
            pauseOnFocusLostBefore = null;
            if (config.PauseOnFocusLost == before) { return; }
            config.PauseOnFocusLost = before;
        }
        GameSettings.SetCurrentConfig(config);
    }

    private static void StopAutoPlay(bool restoreControl, bool keepCampaign = false)
    {
        if (!keepCampaign) { KeepRunningInBackground(false); }
        resumeHandsOn = keepCampaign && handsOn;
        if (CaptainPlanner.RidingAlong is { } rider)
        {
            // Leaving Auto-Play while riding along hands the player that crewmate, as if picked in the stock list.
            CaptainPlanner.RidingAlong = null;
            rider.ClearInputs();
        }
        handsOn = false;
        takenOver = null;
        if (keepCampaign) { campaignCaptain?.ResetRound(); }
        else { campaignCaptain?.Stop(); campaignCaptain = null; }
        if (autoPlaySession is null) { return; }
        Character? target = null;
        bool liveRound = ReferenceEquals(GameMain.GameSession, autoPlaySession) &&
            ReferenceEquals(autoPlayLevel, Level.Loaded) && autoPlaySession.IsRunning && !GameMain.IsMultiplayer;
        if (restoreControl && Character.Controlled is null && liveRound)
        {
            target = originalCharacter is { IsDead: false, Removed: false } ? originalCharacter :
                autoPlaySession.CrewManager?.GetCharacters().FirstOrDefault(c => !c.IsDead && !c.Removed);
        }

        autoPlaySession = null;
        autoPlayLevel = null;
        originalCharacter = followedCharacter = null;
        var planner = captain;
        captain = null;
        try { planner?.Stop(liveRound); }
        catch (Exception error) { Log.Write($"Could not clear captain orders. {error}"); }
        autoPlayIcon?.RemoveFromGUIUpdateList();
        try { ThreeDView.StopSpectating(); }
        catch (Exception error) { Log.Write($"Could not leave the 3D spectator view. {error}"); }
        if (target is not null)
        {
            target.ClearInputs();
            Character.Controlled = target;
            GUI.AddMessage($"Auto-Play off • Controlling {target.Name}", Color.White, playSound: false);
        }
        else if (Character.Controlled is null && GameMain.GameScreen?.Cam is { } camera)
        {
            camera.TargetPos = Vector2.Zero;
        }
    }

    public void Dispose()
    {
        StopAutoPlay(restoreControl: true);
        if (autoPlayIcon is { } icon)
        {
            icon.RectTransform.Parent = null;
            icon.Sprite.Remove();
            autoPlayIcon = null;
        }
        autoPlayIconPath = null;
        Harmony.UnpatchID(Harmony.Id);
        AutoPlayInput.Reset();
        ThreeDView.Reset();
        autoPlayWasDown = false;
        moveWasDown = false;
    }
}
