using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace BarotraumaAutoPlay;

internal sealed class CampaignCaptain(SinglePlayerCampaign campaign)
{
    private const int OperatingReserve = 1100;
    private const int MinimumReserve = 450;
    // Money kept back from optional spending (extra hires) so fuel, repairs and ammo stay affordable.
    private const int SpendingFloor = 3000;
    private const float StepTimeout = 120f;
    private const float Reach = 140f;
    private const int RemoteNavAfterFailures = 2;
    private readonly Dictionary<Location, int> departures = [];
    private float nextDecisionAt;

    // Every campaign service happens in person, like a player would do it: the runner walks to the
    // nav terminal, shopkeeper, upgrade desk or HR manager, acts there, and everyone boards before departure.
    private sealed record Errand(string Label, Func<Entity?> Place, Func<bool> StillNeeded, Action<Character> Act,
        bool ActWithoutPlace = false, Character? Runner = null);
    private readonly Queue<Errand> errands = new();
    private Errand? current;
    private Character? runner;
    private float stepStartedAt;
    private AIObjective? errandObjective;
    private Level? plannedLevel;
    private int navFailures;
    private float lastErrandTick;
    private HashSet<Character> searchedNow = [];
    // Crewmates standing still for an outpost security pat-down, with the wait objective holding them there.
    private readonly Dictionary<Character, AIObjective> patDowns = [];
    private readonly Dictionary<Character, float> patDownSince = [];
    // Searches that ran too long: never hold for these again, so a guard that stalls cannot freeze the crew.
    private readonly HashSet<AIObjective> ignoredSearches = [];
    private const float PatDownLimit = 15f;

    internal SinglePlayerCampaign Campaign { get; } = campaign;
    internal CharacterInfo? PreferredCharacter { get; init; }

    internal void ResetRound()
    {
        nextDecisionAt = 0;
        nextPatDownCheckAt = 0;
        ClearErrands();
        plannedLevel = null;
        leaveBehindSince = null;
        strandedSince.Clear();
    }

    internal void Stop() => ClearErrands();

    /// <summary>Crewmates on an errand or standing for a pat-down; the station planner leaves them be.</summary>
    internal IReadOnlyCollection<Character> Busy =>
        [.. patDowns.Keys, .. runner is not null && (current is not null || errands.Count > 0) ? [runner] : Array.Empty<Character>(),
            .. talker is not null ? [talker] : Array.Empty<Character>()];

    internal void Update(GameSession session, CrewManager roster)
    {
        Heartbeat(session);
        // Pat-downs are checked often and answered even while a dialog or anything else holds the captain back:
        // a guard who reaches a crewmate still walking off gives up and tries again later.
        if (session.RoundDuration >= nextPatDownCheckAt)
        {
            nextPatDownCheckAt = session.RoundDuration + 0.25f;
            searchedNow = Level.IsLoadedOutpost ? HoldForPatDowns(roster) : [];
            UpdateTalker(session.RoundDuration);
        }
        if (session.RoundDuration >= nextDecisionAt) { SpendTalentPoints(roster); }
        if (session.RoundDuration < nextDecisionAt || Level.Loaded is not { } level ||
            Submarine.MainSub is not { Removed: false } ship || Campaign.Map is not { } map || map.CurrentLocation is null ||
            CoroutineManager.IsCoroutineRunning("LevelTransition"))
        {
            return;
        }
        nextDecisionAt = session.RoundDuration + (current is null && patDowns.Count == 0 ? 3 : 1);
        if (GUIMessageBox.VisibleBox is { } box) { Blocked($"a message box is open ({box.UserData})"); return; }
        if (ConversationAction.IsDialogOpen) { Blocked("an event conversation is open"); return; }

        var living = roster.GetCharacters().Where(c => !c.IsDead && !c.Removed && c.TeamID == ship.TeamID).ToList();
        var anchor = living.FirstOrDefault(c => c.Submarine == ship) ??
            living.FirstOrDefault(c => c.Submarine is not null && ship.DockedTo.Contains(c.Submarine));
        var stray = living.FirstOrDefault(c => c.IsUnconscious || c.Submarine is null ||
            (c.Submarine != ship && !ship.DockedTo.Contains(c.Submarine)));
        if (anchor is null || stray is not null)
        {
            Blocked(stray is null ? "nobody is aboard" :
                $"{stray.DisplayName} is {(stray.IsUnconscious ? "unconscious" : "outside the sub and outpost")}");
            return;
        }
        Blocked(null);

        // EndMission advances the campaign after the actual boss encounter and collapse.
        if (session.Missions.Any(mission => mission is EndMission)) { return; }
        Location location = map.CurrentLocation;
        if (Level.IsLoadedOutpost)
        {
            if (!map.EndLocations.Contains(location))
            {
                if (plannedLevel != level)
                {
                    plannedLevel = level;
                    PlanOutpostVisit(location, ship, level, roster);
                }
                if (!RunErrands(session, roster, ship, living)) { return; }
                if (!RouteSelected(location))
                {
                    errands.Enqueue(NavErrand(ship, location, preserveSelection: false));
                    return;
                }
            }
            else if (map.EndLocations.IndexOf(location) != map.EndLocations.Count - 1 && !ship.AtEndExit)
            {
                return;
            }
        }
        else
        {
            if (!ship.AtEndExit) { return; }
            if (level.EndOutpost is { } end && !ship.DockedTo.Contains(end)) { return; }
            if (level.EndLocation is { Type.HasOutpost: false } empty)
            {
                if (plannedLevel != level)
                {
                    plannedLevel = level;
                    ClearErrands();
                    navFailures = 0;
                    errands.Enqueue(NavErrand(ship, empty, preserveSelection: false));
                }
                if (!RunErrands(session, roster, ship, living)) { return; }
                if (!RouteSelected(empty))
                {
                    errands.Enqueue(NavErrand(ship, empty, preserveSelection: false));
                    return;
                }
            }
        }

        WithControlled(anchor, () =>
        {
            var transition = Campaign.GetAvailableTransition(out var next, out var leavingShip);
            int leftBehind = CampaignMode.GetSubsToLeaveBehind(ship).Count;
            float roundTime = session.RoundDuration;
            if (leftBehind == 0) { leaveBehindSince = null; }
            else { leaveBehindSince ??= roundTime; }
            // A shuttle or drone that drifted off its dock would hold the sub forever: after two minutes, go without it.
            bool waitOnSubs = leftBehind > 0 && roundTime - leaveBehindSince < 120f;
            if (transition is CampaignMode.TransitionType.None or CampaignMode.TransitionType.ReturnToPreviousLocation or
                CampaignMode.TransitionType.ReturnToPreviousEmptyLocation || next is null || leavingShip != ship || waitOnSubs)
            {
                // Say why the sub isn't leaving instead of waiting silently.
                Waiting($"can't depart yet (transition {transition}, next {(next is null ? "none" : next.Type.ToString())}, " +
                    $"ship {(leavingShip == ship ? "ready" : "not at the exit")}, subs left behind {CampaignMode.GetSubsToLeaveBehind(ship).Count})");
                if (transition is CampaignMode.TransitionType.ReturnToPreviousLocation or CampaignMode.TransitionType.ReturnToPreviousEmptyLocation)
                {
                    // The selection points back the way we came: pick a fresh route at the nav terminal.
                    routeChosenAt = null;
                }
                return;
            }
            if (transition == CampaignMode.TransitionType.ProgressToNextEmptyLocation && level.EndLocation is { } end)
            {
                map.SetLocation(map.Locations.IndexOf(end));
            }
            if (leftBehind > 0) { Log.Write($"Auto-Play left {leftBehind} undocked sub(s) behind after waiting two minutes."); }
            leaveBehindSince = null;
            departures[location] = departures.GetValueOrDefault(location) + 1;
            Log.Write($"Auto-Play campaign transition {transition} from {location.DisplayName}.");
            Campaign.LoadNewLevel();
        });
    }

    private float nextPatDownCheckAt;
    private string? blockedReason;
    private float nextHeartbeatAt;

    // A periodic status line, so a stalled visit always says what it is waiting on.
    private void Heartbeat(GameSession session)
    {
        if (session.RoundDuration < nextHeartbeatAt) { return; }
        nextHeartbeatAt = session.RoundDuration + 15f;
        string errand = current is null ? $"{errands.Count} queued" : $"on {current.Label}";
        string who = runner is null ? "no runner" :
            $"{runner.DisplayName} in {runner.Submarine?.Info.Name ?? "open water"}" +
            (current?.Place() is { } place ? $", {Vector2.Distance(runner.WorldPosition, place.WorldPosition):0} px from it" : "") +
            $", doing {(runner.AIController as HumanAIController)?.ObjectiveManager.CurrentObjective?.GetType().Name ?? "nothing"}";
        Log.Write($"Auto-Play captain status at {session.RoundDuration:0}s: {blockedReason ?? "not blocked"}; {errand}; {who}; " +
            $"held for pat-down: {patDowns.Count}; box: {(GUIMessageBox.VisibleBox as GUIMessageBox)?.UserData ?? "none"}; {SubStatus()}.");
    }

    /// <summary>
    /// Spare fuel rods for the leg ahead: enough to refill the reactor once, plus more for a long or hard crossing.
    /// </summary>
    private int FuelRodsWanted(Submarine ship)
    {
        int slots = Item.ItemList.Where(i => i.Submarine == ship && i.GetComponent<Reactor>() is not null)
            .Select(i => i.GetComponent<ItemContainer>()?.Capacity ?? 1).DefaultIfEmpty(1).Max();
        float difficulty = Campaign.Map.SelectedConnection?.LevelData.Difficulty ?? 0f;
        return Math.Clamp(slots + 1 + (difficulty > 40f ? 2 : 0), 3, 10);
    }

    private static string SubStatus()
    {
        if (Submarine.MainSub is not { } ship || Level.Loaded is not { } level) { return "no sub"; }
        var reactor = Item.ItemList.FirstOrDefault(i => i.Submarine == ship && i.GetComponent<Reactor>() is not null)?.GetComponent<Reactor>();
        var helm = Item.ItemList.FirstOrDefault(i => i.Submarine == ship && i.GetComponent<Steering>() is not null)?.GetComponent<Steering>();
        var dock = level.EndOutpost is { } outpost ? DockingPort.List.Where(p => p.Item.Submarine == outpost)
            .Select(p => Vector2.Distance(p.Item.WorldPosition, ship.WorldPosition)).DefaultIfEmpty(-1).Min() : -1;
        return $"sub {Vector2.Distance(ship.WorldPosition, level.EndPosition):0} px from the level end, {dock:0} px from the outpost dock, at {ship.Velocity.Length():0.0} m/s, " +
            $"reactor {(reactor is null ? "none" : $"on={reactor.PowerOn} fission={reactor.FissionRate:0} fuel={reactor.AvailableFuel:0}")}, " +
            $"helm {(helm is null ? "none" : $"autopilot={helm.AutoPilot} maintain={helm.MaintainPos} pilot={Character.CharacterList.FirstOrDefault(c => c.SelectedItem == helm.Item)?.DisplayName ?? "nobody"}")}";
    }

    private string? waitingFor;

    /// <summary>Logs a departure hold-up once each time it changes (unlike Blocked, not reset every update).</summary>
    private void Waiting(string? reason)
    {
        if (reason == waitingFor) { return; }
        waitingFor = reason;
        if (reason is not null) { Log.Write($"Auto-Play captain: {reason}."); }
    }

    private void Blocked(string? reason)
    {
        if (reason == blockedReason) { return; }
        blockedReason = reason;
        if (reason is not null) { Log.Write($"Auto-Play captain is waiting: {reason}."); }
    }

    // ---- Errand planning ----

    private void PlanOutpostVisit(Location location, Submarine ship, Level level, CrewManager roster)
    {
        ClearErrands();
        navFailures = 0;
        boughtComfortThisVisit = false;
        talkedTo.Clear();
        // The map lives on the sub's nav terminal, so plan the route (and pick missions) there first.
        errands.Enqueue(NavErrand(ship, location, preserveSelection: true));
        if (location.IsFactionHostile) { return; }

        // Treatment comes before shopping: each injured crewmate walks to the clinic doctor and is treated there.
        foreach (var patient in roster.GetCharacters().Where(c => !c.IsDead && !c.Removed && c.TeamID == ship.TeamID).ToList())
        {
            errands.Enqueue(new("the medical clinic",
                () => FindOutpostNpc(level, c => c.CampaignInteractionType == CampaignMode.InteractionType.MedicalClinic),
                () => Treatment(location, patient) is { Cost: > 0 } t && t.Cost <= Campaign.GetBalance() - MinimumReserve,
                _ => Treat(location, patient),
                Runner: patient));
        }

        if (location.Stores is { } stores)
        {
            foreach (var store in stores.Values)
            {
                errands.Enqueue(new($"the {store.Identifier} store",
                    () => FindOutpostNpc(level, c => c.CampaignInteractionType == CampaignMode.InteractionType.Store &&
                        c.MerchantIdentifier == store.Identifier),
                    // Sell loot first, so the money is there for the shopping list.
                    () => SellLoot(location, store, ship, dryRun: true) > 0 || Shop(location, store, ship, dryRun: true) > 0,
                    _ => { SellLoot(location, store, ship, dryRun: false); Shop(location, store, ship, dryRun: false); }));
            }
        }
        errands.Enqueue(new("the upgrade desk",
            () => FindOutpostNpc(level, c => c.CampaignInteractionType == CampaignMode.InteractionType.Upgrade),
            () => WantsRepairs(location) || PlanUpgrade(location, ship, Campaign.Map.SelectedConnection?.LevelData, log: true) is not null,
            buyer =>
            {
                Repair(location);
                BuyUpgrade(location, ship, buyer, Campaign.Map.SelectedConnection?.LevelData);
            }));
        errands.Enqueue(new("the hire office",
            () => FindOutpostNpc(level, c => c.CampaignInteractionType == CampaignMode.InteractionType.Crew),
            () => NeedsHires(location, roster, ship),
            _ => StaffCrew(location, roster, ship)));
        QueueConversations(level);
    }

    // Outpost NPCs with an event conversation waiting ("Talk" prompt) are visited in person, like a player walking up.
    private readonly HashSet<Character> talkedTo = [];

    private void QueueConversations(Level level)
    {
        foreach (var speaker in Character.CharacterList.Where(c => !c.IsDead && !c.Removed && !talkedTo.Contains(c) &&
            c.Submarine is not null && c.Submarine == level.StartOutpost &&
            c.CampaignInteractionType == CampaignMode.InteractionType.Talk && c.ActiveConversation is not null).ToList())
        {
            talkedTo.Add(speaker);
            errands.Enqueue(new($"talk to {speaker.DisplayName}",
                () => speaker is { IsDead: false, Removed: false } ? speaker : null,
                () => speaker.CampaignInteractionType == CampaignMode.InteractionType.Talk && speaker.ActiveConversation is not null,
                who =>
                {
                    Log.Write($"Auto-Play {who.DisplayName} started talking to {speaker.DisplayName}.");
                    speaker.onCustomInteract?.Invoke(speaker, who);
                    StayForConversation(who);
                },
                Runner: PlayerCharacter()));
        }
    }

    // Vanilla ends a conversation once the two are 300 px apart, so the talker stands still until it is over.
    private Character? talker;
    private AIObjective? talkHold;
    private float talkSince;

    private void StayForConversation(Character who)
    {
        ReleaseTalker();
        if (who.AIController is not HumanAIController ai) { return; }
        talkHold = new AIObjectiveGoTo(who, who, ai.ObjectiveManager, repeat: true)
        {
            IsWaitOrder = true, SpeakIfFails = false, DebugLogWhenFails = false, CloseEnough = 100, ForceHighestPriority = true
        };
        ai.ObjectiveManager.AddObjective(talkHold);
        talker = who;
        talkSince = GameMain.GameSession?.RoundDuration ?? 0f;
    }

    private void UpdateTalker(float now)
    {
        if (talker is null) { return; }
        bool talking = ConversationAction.IsDialogOpen || GUIMessageBox.MessageBoxes.Any(b => b is GUIMessageBox
            { Closed: false, UserData: "ConversationAction" or Pair<string, ushort> { First: "ConversationAction" } });
        if (talker.IsDead || talker.Removed || now - talkSince > 90f || !talking && now - talkSince > 3f) { ReleaseTalker(); }
    }

    private void ReleaseTalker()
    {
        if (talkHold is not null) { talkHold.Abandon = true; }
        talkHold = null;
        talker = null;
    }

    private Character? PlayerCharacter() =>
        Character.CharacterList.FirstOrDefault(c => c.Info == PreferredCharacter && !c.IsDead && !c.Removed);

    private Errand NavErrand(Submarine ship, Location from, bool preserveSelection) =>
        new("the nav terminal",
            () => FindNavTerminal(ship),
            () => !(preserveSelection && RouteSelected(from)),
            _ =>
            {
                if (!SelectRoute(from, preserveSelection)) { navFailures++; }
            },
            // A sub without any nav terminal still has to leave; fall back to planning from where the runner stands.
            ActWithoutPlace: true);

    /// <summary>Returns true once every errand is finished and the whole crew is back aboard.</summary>
    private bool RunErrands(GameSession session, CrewManager roster, Submarine ship, List<Character> living)
    {
        float now = session.RoundDuration;
        var searched = searchedNow;
        // Time spent being searched does not count against the errand.
        if (runner is not null && searched.Contains(runner)) { stepStartedAt += now - lastErrandTick; }
        lastErrandTick = now;
        while (current is null && errands.TryDequeue(out var next))
        {
            if (!next.StillNeeded()) { continue; }
            current = next;
            stepStartedAt = now;
            runner = null;
        }

        if (current is { } errand)
        {
            // The crewmate the player is driving runs no errands; the captain hands the job to someone else.
            if (runner is not { IsDead: false, Removed: false, IsIncapacitated: false, AIController: HumanAIController { Enabled: true } } ||
                runner == CaptainPlanner.Driven)
            {
                if (runner is not null && runner == CaptainPlanner.Driven) { CancelObjective(); }
                if (errand.Runner is { } ownRunner && ownRunner == CaptainPlanner.Driven)
                {
                    // Their own errand (a clinic visit, a talk): served if the player walks them there.
                    if (ownRunner.Submarine is not null && errand.Place() is { } own && ownRunner.Submarine == own.Submarine &&
                        Vector2.Distance(ownRunner.WorldPosition, own.WorldPosition) < Reach)
                    {
                        Log.Write($"Auto-Play {ownRunner.DisplayName} reached {errand.Label} under the player's control.");
                        Finish(errand, ownRunner);
                    }
                    else if (now - stepStartedAt > 20f)
                    {
                        Log.Write($"Auto-Play left {errand.Label} to the player, who is controlling {ownRunner.DisplayName}.");
                        current = null;
                    }
                    return false;
                }
                if (errand.Runner is { } fixedRunner)
                {
                    // Patients go in person; one who cannot walk is left for the crew medic.
                    if (fixedRunner is not { IsDead: false, Removed: false, IsIncapacitated: false, AIController: HumanAIController { Enabled: true } })
                    {
                        Log.Write($"Auto-Play skipped {errand.Label}: {fixedRunner.DisplayName} cannot walk there.");
                        current = null;
                        return false;
                    }
                    runner = fixedRunner;
                }
                else
                {
                    runner = living.Where(c => c.AIController is HumanAIController { Enabled: true } && !c.IsIncapacitated &&
                            c != CaptainPlanner.Driven)
                        .OrderByDescending(c => c.Info == PreferredCharacter).FirstOrDefault();
                }
                if (runner is null) { return false; }
                Log.Write($"Auto-Play sent {runner.DisplayName} to {errand.Label}.");
            }
            var ai = (HumanAIController)runner.AIController;
            var place = errand.Place();
            bool navStuck = errand.ActWithoutPlace && navFailures >= RemoteNavAfterFailures;
            if (place is null || navStuck)
            {
                if (errand.ActWithoutPlace)
                {
                    Log.Write($"Auto-Play found no way to reach {errand.Label}; {runner.DisplayName} planned from where they stand.");
                    Finish(errand, runner);
                }
                else
                {
                    Log.Write($"Auto-Play skipped {errand.Label}: nobody is there to serve the crew.");
                    CancelObjective();
                    current = null;
                }
                return false;
            }
            if (now - stepStartedAt > StepTimeout)
            {
                Log.Write($"Auto-Play gave up on {errand.Label}: {runner.DisplayName} could not get there.");
                if (errand.ActWithoutPlace) { navFailures++; }
                CancelObjective();
                current = null;
                return false;
            }
            // Reached once close, once the runner can use the target (the game's own "arrived"), or once the walk
            // finished; a strict distance alone left runners hovering at terminals they could already use.
            bool reached = runner.Submarine == place.Submarine && Vector2.Distance(runner.WorldPosition, place.WorldPosition) < Reach ||
                place is Item device && runner.CanInteractWith(device, out _, checkLinked: false) ||
                place is Character npc && runner.CanInteractWith(npc) ||
                errandObjective is AIObjectiveGoTo { IsCompleted: true } && runner.Submarine == place.Submarine;
            if (reached)
            {
                Log.Write($"Auto-Play {runner.DisplayName} reached {errand.Label}.");
                Finish(errand, runner);
                return false;
            }
            if (searched.Contains(runner)) { return false; }
            KeepObjective(ai, () => new AIObjectiveGoTo(place, runner, ai.ObjectiveManager,
                getDivingGearIfNeeded: false, minimumCloseEnoughDistance: Reach * 0.6f) { SpeakIfFails = false });
            return false;
        }

        // Event conversations that appeared during the visit get a walk too, before everyone boards.
        if (Level.Loaded is { } here && Level.IsLoadedOutpost)
        {
            QueueConversations(here);
            if (errands.Count > 0) { return false; }
        }

        // Boarding: everyone, including fresh hires spawned in the outpost, walks back aboard.
        var stragglers = roster.GetCharacters().Where(c => !c.IsDead && !c.Removed && c.Submarine != ship &&
            c.AIController is HumanAIController { Enabled: true }).ToList();
        foreach (var straggler in stragglers.Where(c => !searched.Contains(c)))
        {
            var strayAi = (HumanAIController)straggler.AIController;
            if (!strayAi.ObjectiveManager.HasObjectiveOrOrder<AIObjectiveReturn>())
            {
                strayAi.ObjectiveManager.AddObjective(new AIObjectiveReturn(straggler, straggler, strayAi.ObjectiveManager)
                    { ForceHighestPriority = true });
            }
        }
        if (stragglers.Count == 1 && stragglers[0] == CaptainPlanner.Driven && !waitingForPlayer)
        {
            waitingForPlayer = true;
            GUI.AddMessage("Auto-Play • Ready to leave, waiting for you to board", Color.White, playSound: false);
            Log.Write($"Auto-Play is waiting for the player to bring {stragglers[0].DisplayName} aboard.");
        }
        foreach (var gone in strandedSince.Keys.Where(c => !stragglers.Contains(c)).ToList()) { strandedSince.Remove(gone); }
        foreach (var straggler in stragglers.Where(c => c != CaptainPlanner.Driven && !searched.Contains(c)))
        {
            float since = strandedSince.TryGetValue(straggler, out float t) ? t : strandedSince[straggler] = now;
            // Three minutes without finding a way back (blocked door, broken path): bring them aboard directly.
            if (now - since > 180f && WayPoint.GetRandom(SpawnType.Human, straggler.Info?.Job?.Prefab, ship) is { } berth)
            {
                straggler.TeleportTo(berth.WorldPosition);
                strandedSince.Remove(straggler);
                Log.Write($"Auto-Play brought {straggler.DisplayName} aboard: they could not find a way back for three minutes.");
            }
        }
        if (stragglers.Count == 0) { waitingForPlayer = false; }
        Waiting(stragglers.Count == 0 ? null : $"waiting for {string.Join(", ", stragglers.Select(c => c.DisplayName))} to board");
        return stragglers.Count == 0;
    }

    private bool waitingForPlayer;
    private float? leaveBehindSince;
    private readonly Dictionary<Character, float> strandedSince = [];

    /// <summary>
    /// Outpost security stops crewmates to check their pockets (AIObjectiveCheckStolenItems). Walking off makes the
    /// guard chase and restart, so a crewmate being searched stands still until the guard is done.
    /// </summary>
    private HashSet<Character> HoldForPatDowns(CrewManager roster)
    {
        var crew = roster.GetCharacters().Where(c => !c.IsDead && !c.Removed).ToHashSet();
        var searched = Character.CharacterList
            .Where(guard => !guard.IsDead && !guard.Removed && !crew.Contains(guard) &&
                guard.AIController is HumanAIController)
            // Only a guard actually carrying out the search counts, not one with a queued search it is not acting on.
            .Select(guard => (Guard: guard, Check: ((HumanAIController)guard.AIController).ObjectiveManager.CurrentObjective
                as AIObjectiveCheckStolenItems))
            .Where(entry => entry.Check is { IsCompleted: false, Abandon: false } check && crew.Contains(check.Target) &&
                !ignoredSearches.Contains(check) &&
                Vector2.Distance(entry.Guard.WorldPosition, check.Target.WorldPosition) < 260f)
            .GroupBy(entry => entry.Check!.Target).ToDictionary(g => g.Key, g => g.First());
        float now = GameMain.GameSession?.RoundDuration ?? 0f;
        foreach (var (target, entry) in searched.ToList())
        {
            if (patDownSince.TryGetValue(target, out float since) && now - since > PatDownLimit)
            {
                ignoredSearches.Add(entry.Check!);
                searched.Remove(target);
                Log.Write($"Auto-Play {target.DisplayName} stopped waiting: {entry.Guard.DisplayName} took too long to search.");
            }
        }

        foreach (var (target, (guard, _)) in searched)
        {
            // Guards call a search off on a ladder (they can't hold both), so a searched crewmate steps off it.
            if (target.IsClimbing) { target.StopClimbing(); }
            if (patDowns.ContainsKey(target) || target.AIController is not HumanAIController { Enabled: true } ai) { continue; }
            if (target == runner) { CancelObjective(); }
            foreach (var walk in ai.ObjectiveManager.Objectives.OfType<AIObjectiveReturn>()) { walk.Abandon = true; }
            var hold = new AIObjectiveGoTo(target, target, ai.ObjectiveManager, repeat: true)
            {
                IsWaitOrder = true, SpeakIfFails = false, DebugLogWhenFails = false, CloseEnough = 100,
                ForceHighestPriority = true
            };
            ai.ObjectiveManager.AddObjective(hold);
            patDowns[target] = hold;
            patDownSince[target] = now;
            Log.Write($"Auto-Play {target.DisplayName} stopped for a pat-down by {guard.DisplayName}.");
        }
        foreach (var (target, hold) in patDowns.Where(entry => !searched.ContainsKey(entry.Key)).ToList())
        {
            hold.Abandon = true;
            patDowns.Remove(target);
            patDownSince.Remove(target);
            Log.Write($"Auto-Play {target.DisplayName} was cleared after the pat-down.");
        }
        return [.. patDowns.Keys];
    }

    private void Finish(Errand errand, Character who)
    {
        CancelObjective();
        current = null;
        WithControlled(who, () => errand.Act(who));
    }

    private void KeepObjective(HumanAIController ai, Func<AIObjective> create)
    {
        if (errandObjective is { IsCompleted: false, Abandon: false } && ai.ObjectiveManager.Objectives.Contains(errandObjective))
        {
            return;
        }
        errandObjective = create();
        errandObjective.ForceHighestPriority = true;
        ai.ObjectiveManager.AddObjective(errandObjective);
    }

    private void CancelObjective()
    {
        if (errandObjective is not null) { errandObjective.Abandon = true; }
        errandObjective = null;
    }

    private void ClearErrands()
    {
        ReleaseTalker();
        CancelObjective();
        foreach (var hold in patDowns.Values) { hold.Abandon = true; }
        patDowns.Clear();
        patDownSince.Clear();
        ignoredSearches.Clear();
        errands.Clear();
        current = null;
        runner = null;
    }

    private static Item? FindNavTerminal(Submarine ship) =>
        Item.ItemList.Where(i => i.Submarine == ship && !i.Removed).OrderBy(i => i.ID)
            .FirstOrDefault(i => i.HasTag("navterminal".ToIdentifier())) ??
        Item.ItemList.Where(i => i.Submarine == ship && !i.Removed && i.GetComponent<Steering>() is not null)
            .OrderBy(i => i.ID).FirstOrDefault();

    private static Character? FindOutpostNpc(Level level, Func<Character, bool> role) =>
        Character.CharacterList.FirstOrDefault(c => !c.IsDead && !c.Removed && c.Submarine is not null &&
            c.Submarine == level.StartOutpost && role(c) &&
            (Character.CharacterList.FirstOrDefault(p => p.TeamID == CharacterTeamType.Team1) is not { } crew ||
                HumanAIController.IsFriendly(crew, c)));

    // The route counts only once the captain has chosen it at this stop. The map keeps the previous trip's
    // selection on arrival, which points back where the sub came from; leaving by it is "return to the previous
    // location", which the captain won't do, so it used to wait at the dock forever.
    private Location? routeChosenAt;

    private bool RouteSelected(Location from) =>
        routeChosenAt == from &&
        Campaign.Map.SelectedConnection is { Locked: false } selected && selected.Locations.Contains(from) &&
        Campaign.Map.SelectedLocation != from;

    // ---- Services, performed on arrival ----

    private readonly record struct Care(List<Affliction> Afflictions, int Cost);

    /// <summary>What the clinic would treat on this crewmate, priced like the vanilla clinic. Minor scrapes are left alone.</summary>
    private static Care Treatment(Location location, Character patient)
    {
        if (patient.IsDead || patient.Removed || patient.CharacterHealth is not { } health) { return new([], 0); }
        var afflictions = health.GetAllAfflictions().Where(MedicalClinic.IsHealable).ToList();
        if (afflictions.Sum(a => a.Strength) < 10) { return new([], 0); }
        int cost = afflictions.Sum(a => location.GetAdjustedHealCost((int)(a.Prefab.BaseHealCost + a.Prefab.HealCostMultiplier * a.Strength)));
        return new(afflictions, Math.Max(cost, 1));
    }

    private void Treat(Location location, Character patient)
    {
        var care = Treatment(location, patient);
        if (care.Cost <= 0) { return; }
        if (Character.CharacterList.Any(c => c.TeamID == CharacterTeamType.FriendlyNPC && !c.IsInstigator &&
            c.AIController is HumanAIController { ObjectiveManager.CurrentObjective: AIObjectiveCombat }))
        {
            Log.Write($"Auto-Play skipped the medical clinic: the outpost is in combat.");
            return;
        }
        if (care.Cost > Campaign.GetBalance() - MinimumReserve || !Campaign.TryPurchase(null, care.Cost))
        {
            Log.Write($"Auto-Play skipped the medical clinic: {patient.DisplayName}'s treatment costs {care.Cost}.");
            return;
        }
        foreach (var prefab in care.Afflictions.Select(a => a.Prefab).Distinct())
        {
            patient.CharacterHealth.ReduceAfflictionOnAllLimbs(prefab.Identifier, prefab.MaxStrength);
        }
        Log.Write($"Auto-Play paid {care.Cost} for {patient.DisplayName}'s treatment at {location.DisplayName} " +
            $"({string.Join(", ", care.Afflictions.Select(a => a.Prefab.Identifier).Distinct())}).");
    }

    private readonly record struct UpgradePlan(UpgradePrefab Prefab, UpgradeCategory Category, int Level, int Price, bool Walls);

    // After the hull is deep enough, these are bought one per visit, only with plenty of money to spare.
    private static readonly (string Upgrade, string Category)[] ComfortUpgrades =
    [
        ("increaseenginemaxforce", "engines"), ("decreasefuelconsumption", "reactors"), ("increasemaxpumpflow", "pumps"),
        ("enablemineralscanner", "monitors"), ("increasereactoroutput", "reactors"), ("increasebatterycapacity", "batteries")
    ];
    private bool boughtComfortThisVisit;

    /// <summary>
    /// The upgrade worth buying now: walls when the chosen route is deeper than the hull is rated for,
    /// otherwise one comfort upgrade when money is plentiful. Null (with a logged reason for walls) when none.
    /// </summary>
    private UpgradePlan? PlanUpgrade(Location location, Submarine ship, LevelData? next, bool log)
    {
        void Skip(string reason)
        {
            if (log) { Log.Write($"Auto-Play skipped the hull upgrade at {location.DisplayName}: {reason}."); }
        }
        if (Campaign.UpgradeManager is not { } manager || !manager.CanUpgradeSub()) { Skip("this sub cannot take upgrades"); return null; }

        UpgradePlan? Option(string upgradeId, string categoryId, bool walls)
        {
            if (!UpgradePrefab.Prefabs.TryGet(upgradeId.ToIdentifier(), out var upgrade) ||
                !UpgradeCategory.Categories.TryGet(categoryId.ToIdentifier(), out var category)) { return null; }
            int level = manager.GetUpgradeLevel(upgrade, category);
            if (level >= upgrade.GetMaxLevelForCurrentSub()) { return null; }
            return new UpgradePlan(upgrade, category, level, upgrade.Price.GetBuyPrice(upgrade, level, location), walls);
        }

        if (next is null) { Skip("no route chosen yet"); }
        else if (ship.RealWorldCrushDepth > next.RealWorldCrushDepth + 350)
        {
            Skip($"hull rated to {ship.RealWorldCrushDepth:0} m, next level only reaches {next.RealWorldCrushDepth:0} m");
        }
        else if (Option("increasewallhealth", "walls", walls: true) is not { } wallPlan) { Skip("walls are fully upgraded"); }
        else if (wallPlan.Price > Campaign.GetBalance() - OperatingReserve * 2)
        {
            Skip($"costs {wallPlan.Price}, only {Campaign.GetBalance() - OperatingReserve * 2} spare");
        }
        else { return wallPlan; }

        if (boughtComfortThisVisit) { return null; }
        return ComfortUpgrades.Select(u => Option(u.Upgrade, u.Category, walls: false))
            .FirstOrDefault(p => p is { } plan && plan.Price <= Campaign.GetBalance() - OperatingReserve * 3);
    }

    /// <summary>Materials the upgrade desk will take that are not yet on the runner or aboard.</summary>
    private static List<(UpgradeResourceCost Cost, int Missing)> MissingMaterials(UpgradePlan plan, Character? carrier)
    {
        var owned = CargoManager.FindAllItemsOnPlayerAndAllowedSubs(carrier!);
        return plan.Prefab.ResourceCosts.Where(cost => cost.AppliesForLevel(plan.Level + 1))
            .Select(cost => (cost, cost.Amount - owned.Count(cost.MatchesItem)))
            .Where(entry => entry.Item2 > 0).ToList();
    }

    private bool BuyUpgrade(Location location, Submarine ship, Character? buyer, LevelData? next)
    {
        if (PlanUpgrade(location, ship, next, log: true) is not { } plan) { return false; }
        string name = plan.Walls ? "hull" : plan.Prefab.Identifier.Value;
        if (MissingMaterials(plan, buyer) is { Count: > 0 } missing)
        {
            Log.Write($"Auto-Play skipped the {name} upgrade at {location.DisplayName}: missing " +
                string.Join(", ", missing.Select(m => $"{m.Missing} {string.Join("/", ItemPrefab.Prefabs.Where(m.Cost.MatchesItem).Select(p => p.Identifier))}")) + ".");
            return false;
        }
        if (buyer is not null && Campaign.UpgradeManager.TryPurchaseUpgrade(plan.Prefab, plan.Category))
        {
            if (!plan.Walls) { boughtComfortThisVisit = true; }
            Log.Write($"Auto-Play bought {name} upgrade level {plan.Level + 1} at {location.DisplayName} for {plan.Price}.");
            return true;
        }
        Log.Write($"Auto-Play skipped the {name} upgrade at {location.DisplayName}: the upgrade desk refused the purchase.");
        return false;
    }

    // ---- Repairs, also sold at the upgrade desk and applied when the next round starts ----

    private (int Hull, int Items, int Shuttles) RepairCosts(Location location)
    {
        int hull = Campaign.PurchasedHullRepairs ? 0 : location.GetAdjustedMechanicalCost(CampaignMode.GetHullRepairCost());
        int items = Campaign.PurchasedItemRepairs ? 0 : location.GetAdjustedMechanicalCost(CampaignMode.GetItemRepairCost());
        bool shuttlesLost = GameMain.GameSession?.SubmarineInfo is { SubsLeftBehind: true, LeftBehindSubDockingPortOccupied: false };
        int shuttles = Campaign.PurchasedLostShuttles || !shuttlesLost ? 0 : location.GetAdjustedMechanicalCost(CampaignMode.ShuttleReplaceCost);
        return (hull, items, shuttles);
    }

    private bool WantsRepairs(Location location)
    {
        var (hull, items, shuttles) = RepairCosts(location);
        int spare = Campaign.GetBalance() - MinimumReserve;
        return (hull > 0 && hull <= spare) || (items > 0 && items <= spare) || (shuttles > 0 && shuttles <= spare);
    }

    private void Repair(Location location)
    {
        var (hull, items, shuttles) = RepairCosts(location);
        // Walls first (they keep the crew alive), then devices, then a lost shuttle.
        if (hull > 0 && hull <= Campaign.GetBalance() - MinimumReserve && Campaign.TryPurchase(null, hull))
        {
            Campaign.PurchasedHullRepairs = true;
            Log.Write($"Auto-Play paid {hull} for wall repairs at {location.DisplayName}.");
        }
        if (items > 0 && items <= Campaign.GetBalance() - MinimumReserve && Campaign.TryPurchase(null, items))
        {
            Campaign.PurchasedItemRepairs = true;
            Log.Write($"Auto-Play paid {items} for device repairs at {location.DisplayName}.");
        }
        if (shuttles > 0 && shuttles <= Campaign.GetBalance() - OperatingReserve && Campaign.TryPurchase(null, shuttles))
        {
            Campaign.PurchasedLostShuttles = true;
            Log.Write($"Auto-Play paid {shuttles} to replace lost shuttles at {location.DisplayName}.");
        }
    }

    // ---- Selling loot from the sub at the shop that pays for it ----

    private static bool IsLoot(ItemPrefab prefab) =>
        prefab.Tags.Contains("ore".ToIdentifier()) || prefab.Tags.Contains("alienartifact".ToIdentifier()) ||
        prefab.Tags.Contains("scrap".ToIdentifier());

    private int SellLoot(Location location, Location.StoreInfo store, Submarine ship, bool dryRun)
    {
        if (Campaign.CargoManager is not { } cargo) { return 0; }
        // Keep whatever a planned upgrade still needs (physicorium for late wall levels, for example).
        var keep = PlanUpgrade(location, ship, Campaign.Map.SelectedConnection?.LevelData, log: false) is { } plan
            ? plan.Prefab.ResourceCosts.Where(c => c.AppliesForLevel(plan.Level + 1)).ToList() : [];
        var loot = cargo.GetSellableItemsFromSub().Where(i => IsLoot(i.Prefab) && !keep.Any(c => c.MatchesItem(i)))
            .GroupBy(i => i.Prefab).ToList();
        if (loot.Count == 0) { return 0; }
        var values = cargo.GetSellValuesAtCurrentLocation(store.Identifier, loot.Select(g => g.Key));
        var order = loot.Where(g => values.GetValueOrDefault(g.Key) > 0)
            .Select(g => new PurchasedItem(g.Key, Math.Min(g.Count(), Math.Max(0, store.Balance / Math.Max(1, values[g.Key])))))
            .Where(p => p.Quantity > 0).ToList();
        int total = order.Sum(p => p.Quantity * values[p.ItemPrefab]);
        if (dryRun || total == 0) { return total; }
        int before = Campaign.GetBalance();
        cargo.SellItems(store.Identifier, order, Store.StoreTab.SellSub);
        Log.Write($"Auto-Play sold {string.Join(", ", order.Select(p => $"{p.Quantity} {p.ItemPrefab.Identifier}"))} " +
            $"at {location.DisplayName} for {Campaign.GetBalance() - before}.");
        return total;
    }

    // ---- Talents: picked from the job's tree whenever a crewmate has unspent points ----

    private void SpendTalentPoints(CrewManager roster)
    {
        foreach (var character in roster.GetCharacters().Where(c => !c.IsDead && !c.Removed && c.Info?.Job is not null))
        {
            if (!TalentTree.JobTalentTrees.TryGet(character.Info.Job.Prefab.Identifier, out var tree)) { continue; }
            while (character.Info.GetAvailableTalentPoints() > 0)
            {
                // Finish the primary tree first, then keep deepening whichever specialization is furthest along.
                var pick = tree.TalentSubTrees
                    .OrderBy(sub => sub.Type == TalentTreeType.Primary ? 0 : 1)
                    .ThenByDescending(sub => sub.AllTalentIdentifiers.Count(character.Info.UnlockedTalents.Contains))
                    .SelectMany(sub => sub.TalentOptionStages.SelectMany(stage => stage.TalentIdentifiers))
                    .FirstOrDefault(t => !character.Info.UnlockedTalents.Contains(t) && TalentTree.IsViableTalentForCharacter(character, t));
                if (pick.IsEmpty || !character.GiveTalent(pick)) { break; }
                Log.Write($"Auto-Play picked the {pick} talent for {character.DisplayName}.");
            }
        }
    }

    private bool NeedsHires(Location location, CrewManager roster, Submarine ship)
    {
        if (!location.Type.HasHireableCharacters)
        {
            Log.Write($"Auto-Play skipped hiring: {location.DisplayName} ({location.Type.Identifier}) has no hire office.");
            return false;
        }
        int crew = roster.GetCharacterInfos().Count();
        int target = Math.Clamp(Math.Max(5, ship.Info.RecommendedCrewSizeMin), 1, CrewManager.MaxCrewSize);
        int reserve = crew < 3 ? MinimumReserve : SpendingFloor;
        return crew < target && location.GetHireableCharacters()
            .Any(c => c.Job is not null && HireManager.GetSalaryFor(c) <= Campaign.GetBalance() - reserve);
    }

    private void StaffCrew(Location location, CrewManager roster, Submarine ship)
    {
        if (!location.Type.HasHireableCharacters) { return; }
        var crew = roster.GetCharacterInfos().ToList();
        int target = Math.Clamp(Math.Max(5, ship.Info.RecommendedCrewSizeMin), 1, CrewManager.MaxCrewSize);
        if (crew.Count >= target) { return; }

        // Take one snapshot of the actual pool, so buying the last applicant never refreshes it mid-visit.
        var applicants = location.GetHireableCharacters().Where(c => c.Job is not null).ToList();
        Log.Write($"Auto-Play hiring at {location.DisplayName}: crew {crew.Count}/{target}, balance {Campaign.GetBalance()}, " +
            $"applicants [{string.Join(", ", applicants.Select(c => $"{c.Job.Prefab.Identifier} {HireManager.GetSalaryFor(c)}"))}].");
        while (crew.Count < target && applicants.Count > 0)
        {
            int reserve = crew.Count < 3 ? MinimumReserve : SpendingFloor;
            var hire = applicants.Where(c => HireManager.GetSalaryFor(c) <= Campaign.GetBalance() - reserve)
                .OrderByDescending(c => HireScore(c, crew)).ThenBy(HireManager.GetSalaryFor).FirstOrDefault();
            if (hire is null) { break; }
            applicants.Remove(hire);
            if (!Campaign.TryHireCharacter(location, hire))
            {
                Log.Write($"Auto-Play could not hire {hire.DisplayName} (reputation or funds).");
                continue;
            }
            crew.Add(hire);
            Log.Write($"Auto-Play hired {hire.DisplayName} ({hire.Job.Prefab.Identifier}).");
        }
    }

    private static float HireScore(CharacterInfo candidate, List<CharacterInfo> crew)
    {
        float ScoreSkill(string skillName, float weight)
        {
            Identifier skill = skillName.ToIdentifier();
            float current = crew.Select(c => c.Job?.GetSkillLevel(skill) ?? 0f).DefaultIfEmpty(0f).Max();
            float trained = candidate.Job.GetSkillLevel(skill);
            return Math.Max(0, trained - current) * weight + trained * weight * 0.15f;
        }

        bool newJob = crew.All(c => c.Job?.Prefab != candidate.Job.Prefab);
        return ScoreSkill("helm", 1.25f) + ScoreSkill("electrical", 1.15f) + ScoreSkill("mechanical", 1.1f) +
            ScoreSkill("medical", 1f) + ScoreSkill("weapons", 0.9f) + (newJob ? 8 : 0) - HireManager.GetSalaryFor(candidate) / 250f;
    }

    private List<(ItemPrefab Prefab, string Identifier, int Needed, int Reserve, bool Carry)> ShoppingList(Submarine ship, CargoManager cargo)
    {
        var onboard = Item.ItemList.Where(i => i.Submarine == ship && !i.Removed && i.ConditionPercentage >= 25)
            .GroupBy(i => i.Prefab).ToDictionary(g => g.Key, g => g.Count());
        var supplies = new List<(string Item, int Stock)>
        {
            ("fuelrod", FuelRodsWanted(ship)), ("weldingfueltank", 4),
            // Two spare tanks a head, so nobody runs out of air in a diving suit.
            ("oxygentank", Math.Max(8, 2 * Character.CharacterList.Count(c => c.TeamID == ship.TeamID && !c.IsDead))),
            ("batterycell", 4), ("bandage", 6), ("bloodpack", 3), ("saline", 3)
        };
        var weaponStock = new (string Gun, string Ammo, int Stock)[]
        {
            ("coilgun", "coilgunammobox", 2), ("doublecoilgun", "coilgunammobox", 2),
            ("railgun", "railgunshell", 8), ("chaingun", "chaingunammobox", 2),
            ("pulselaser", "pulselaserammobox", 2), ("flakcannon", "flakcannonammobox", 2)
        };
        var installedWeapons = Item.ItemList.Where(i => i.Submarine == ship && !i.Removed && i.HasTag(Tags.Turret))
            .Select(i => i.Prefab.Identifier.Value).ToHashSet();
        supplies.AddRange(weaponStock.Where(w => installedWeapons.Contains(w.Gun))
            .GroupBy(w => w.Ammo).Select(g => (g.Key, g.Max(w => w.Stock))));

        var list = new List<(ItemPrefab, string, int, int, bool)>();
        // Upgrade materials (steel and so on) are carried to the upgrade desk, so plan them with the supplies.
        if (Campaign.Map.CurrentLocation is { } here &&
            PlanUpgrade(here, ship, Campaign.Map.SelectedConnection?.LevelData, log: false) is { } plan)
        {
            foreach (var (cost, missing) in MissingMaterials(plan, runner))
            {
                if (ItemPrefab.Prefabs.Where(cost.MatchesItem).OrderBy(p => p.DefaultPrice?.Price ?? int.MaxValue)
                    .FirstOrDefault() is { } material)
                {
                    list.Add((material, material.Identifier.Value, missing, OperatingReserve + plan.Price, true));
                }
            }
        }
        foreach (var (identifier, target) in supplies)
        {
            if (!ItemPrefab.Prefabs.TryGet(identifier.ToIdentifier(), out var prefab)) { continue; }
            int pending = cargo.PurchasedItems.Values.SelectMany(x => x).Where(i => i.ItemPrefab == prefab && !i.Delivered).Sum(i => i.Quantity);
            int needed = target - onboard.GetValueOrDefault(prefab) - pending;
            int reserve = identifier == "fuelrod" ? MinimumReserve : OperatingReserve;
            if (needed > 0) { list.Add((prefab, identifier, needed, reserve, false)); }
        }
        return list;
    }

    /// <summary>Buys what the sub is short of from one store. With dryRun, only counts what it would buy.</summary>
    private int Shop(Location location, Location.StoreInfo store, Submarine ship, bool dryRun)
    {
        if (Campaign.CargoManager is not { } cargo) { return 0; }
        int bought = 0;
        foreach (var (prefab, identifier, needed, reserve, carry) in ShoppingList(ship, cargo))
        {
            if (Campaign.GetBalance() <= reserve) { continue; }
            int stock = store.Stock.Where(i => i.ItemPrefab == prefab).Sum(i => i.Quantity) - cargo.GetPurchasedItemCount(store, prefab);
            if (stock <= 0 || !cargo.GetBuyValuesAtCurrentLocation(store.Identifier, [prefab]).TryGetValue(prefab, out int price)) { continue; }
            int count = Math.Min(Math.Min(needed, stock), (Campaign.GetBalance() - reserve) / Math.Max(price, 1));
            if (count <= 0) { continue; }
            if (dryRun) { bought += count; continue; }
            // Upgrade materials go straight into the runner's hands to carry to the upgrade desk.
            var order = new List<PurchasedItem> { new(prefab, count) { DeliverImmediately = carry } };
            cargo.PurchaseItems(store.Identifier, order, removeFromCrate: false);
            if (order.Count > 0)
            {
                bought += count;
                Log.Write($"Auto-Play bought {count} {identifier} at {location.DisplayName}.");
            }
        }
        return bought;
    }

    private bool SelectRoute(Location from, bool preserveSelection)
    {
        var map = Campaign.Map;
        if (preserveSelection && RouteSelected(from)) { return true; }
        var goal = map.EndLocations.FirstOrDefault();
        if (goal is null) { return false; }

        // Work back from the ending. Locked gates carry a high cost so an open route wins.
        // Keeping locked edges in the estimate lets the captain approach a gate while it earns access.
        var distances = new Dictionary<Location, float> { [goal] = 0f };
        var queue = new PriorityQueue<Location, float>();
        queue.Enqueue(goal, 0);
        while (queue.TryDequeue(out var location, out float cost))
        {
            if (cost > distances[location]) { continue; }
            foreach (var edge in location.Connections)
            {
                var next = edge.OtherLocation(location);
                float distance = cost + (edge.Locked ? 18f : 1f) + edge.Difficulty / 200f;
                if (distance >= distances.GetValueOrDefault(next, float.PositiveInfinity)) { continue; }
                distances[next] = distance;
                queue.Enqueue(next, distance);
            }
        }

        var destination = from.Connections.Where(c => !c.Locked)
            .Select(c => (Connection: c, Location: c.OtherLocation(from)))
            .OrderBy(candidate => RouteCost(from, candidate.Location, candidate.Connection, distances))
            .Select(candidate => candidate.Location).FirstOrDefault();
        if (destination is null) { return false; }

        map.SelectLocation(map.Locations.IndexOf(destination));
        if (map.SelectedConnection is not { Locked: false } connection || !connection.Locations.Contains(from)) { return false; }
        if (from == map.CurrentLocation) { PickMissions(from, destination); }
        routeChosenAt = from;
        Log.Write($"Auto-Play chose {destination.DisplayName} from {from.DisplayName}.");
        return true;
    }

    /// <summary>
    /// Takes the best-paying missions toward the chosen destination that this crew and sub can handle:
    /// fights need guns, boarding needs bodies, and harder jobs need a crew and sub to match.
    /// </summary>
    private void PickMissions(Location from, Location destination)
    {
        var map = Campaign.Map;
        var ship = Submarine.MainSub;
        var missions = from.AvailableMissions.ToList();
        int guns = ship is null ? 0 : Item.ItemList.Count(i => i.Submarine == ship && !i.Removed && i.GetComponent<Turret>() is not null &&
            i.Condition > 0 && i.HasTag(Tags.Turret));
        int crew = Character.CharacterList.Count(c => c.TeamID == CharacterTeamType.Team1 && !c.IsDead && c.Info is not null);
        int fighters = Character.CharacterList.Count(c => c.TeamID == CharacterTeamType.Team1 && !c.IsDead &&
            c.GetSkillLevel("weapons".ToIdentifier()) >= 40);
        // What the crew can take on, 1 (easy) to 4 (hard): grows with guns, crew and fighters.
        int capability = Math.Clamp(1 + Math.Min(guns, 2) / 2 + (crew >= 4 ? 1 : 0) + (fighters >= 2 ? 1 : 0), 1, 4);
        var scored = new List<(Mission Mission, float Score, string Why)>();
        foreach (var mission in missions.Where(m => m.Locations.Contains(destination)))
        {
            string? refuse = mission switch
            {
                EndMission => "the final mission is not a side job",
                MonsterMission or NestMission when guns == 0 => "no working guns for a monster hunt",
                SubmarineEncounterMission when guns == 0 || crew < 4 => "submarine encounters need guns and at least four crew",
                AbandonedOutpostMission or EliminateTargetsMission when crew < 3 || fighters == 0 => "boarding needs three crew and a fighter",
                EscortMission when guns == 0 => "escorts need guns",
                _ when (mission.Difficulty ?? 1) > capability => $"difficulty {mission.Difficulty} is above what the crew can take ({capability})",
                _ => null
            };
            float risk = mission is MonsterMission or NestMission or SubmarineEncounterMission or AbandonedOutpostMission or EliminateTargetsMission ? 0.2f : 0f;
            float score = mission.Reward * (1.1f - 0.1f * (mission.Difficulty ?? 1) - risk);
            scored.Add((mission, refuse is null ? score : float.NegativeInfinity, refuse ?? $"score {score:0}"));
        }
        var chosen = scored.Where(m => !float.IsNegativeInfinity(m.Score)).OrderByDescending(m => m.Score)
            .Take(Math.Max(0, Campaign.Settings.TotalMaxMissionCount)).Select(m => m.Mission).ToList();
        map.SelectMission(chosen.Select(m => missions.IndexOf(m)).ToArray());
        if (scored.Count == 0)
        {
            Log.Write($"Auto-Play found no missions toward {destination.DisplayName}.");
            return;
        }
        Log.Write($"Auto-Play weighed missions toward {destination.DisplayName} (crew {crew}, guns {guns}, can take difficulty {capability}): " +
            string.Join("; ", scored.Select(m => $"{m.Mission.Name.Value} ({m.Mission.Reward}, difficulty {m.Mission.Difficulty ?? 1}): {m.Why}")) + ".");
        foreach (var mission in chosen) { Log.Write($"Auto-Play took the mission {mission.Name.Value} for {mission.Reward}."); }
    }

    private float RouteCost(Location from, Location to, LocationConnection connection, Dictionary<Location, float> distances)
    {
        float reward = from.AvailableMissions.Where(m => m is not EndMission && m.Locations.Contains(to))
            .Select(m => (float)m.Reward).DefaultIfEmpty(0f).Max();
        bool needsCash = Campaign.GetBalance() < OperatingReserve * 3;
        bool needsCrew = Campaign.CrewManager.GetCharacterInfos().Count() < 5;
        float services = !to.IsFactionHostile && (needsCash || needsCrew) && to.Type.HasHireableCharacters ? 0.45f : 0f;
        float depthPenalty = Submarine.MainSub is { } ship && connection.LevelData is { } level
            ? Math.Clamp((level.RealWorldCrushDepth - ship.RealWorldCrushDepth) / 600f, 0, 2)
            : 0;
        return distances.GetValueOrDefault(to, 1000) + connection.Difficulty / 150f +
            Math.Min(departures.GetValueOrDefault(to), 6) * 0.45f + depthPenalty -
            Math.Min(reward / 3500f, 1.25f) * (needsCash ? 1 : 0.45f) - services;
    }

    private static void WithControlled(Character anchor, Action action)
    {
        // Campaign APIs read the local character to identify the departing submarine and buyer.
        // No simulation updates run with the temporary control assignment.
        Character? prior = Character.Controlled;
        Character.Controlled = anchor;
        try { action(); }
        finally
        {
            if (Character.Controlled == anchor) { Character.Controlled = prior; }
        }
    }
}
