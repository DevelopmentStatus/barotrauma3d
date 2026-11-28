using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace BarotraumaAutoPlay;

internal sealed class CaptainPlanner
{
    private const float PlanningInterval = 2f;
    private const float RetryDelay = 20f;
    private readonly Dictionary<Character, Order> issued = [];
    private readonly Dictionary<(Character Crew, string Duty, Entity? Target), float> retryAfter = [];
    private float nextPlanAt;
    private const float BattleRange = 4000f;
    private bool atBattleStations, unmannedHelm;
    // Who was last sent for diving gear or a weapon, so the handout is not repeated every planning pass.
    private readonly Dictionary<Character, float> geared = [];
    internal bool AtBattleStations => atBattleStations;
    private Steering? managedHelm;

    private readonly record struct Station(string Duty, Entity? Target = null, string? Option = null);
    private readonly record struct Gun(Item Item, Controller Controller, int Threats, float Distance);

    /// <param name="busy">Crewmates the campaign captain has sent on an errand or is holding for a pat-down.</param>
    internal void Update(GameSession session, CrewManager roster, IReadOnlyCollection<Character>? busy = null)
    {
        if (session.RoundDuration < nextPlanAt ||
            Submarine.MainSub is not { Removed: false } ship || Level.Loaded is not { } level) { return; }
        nextPlanAt = session.RoundDuration + PlanningInterval;
        foreach (var entry in retryAfter.Where(entry => entry.Value <= session.RoundDuration).ToArray())
        {
            retryAfter.Remove(entry.Key);
        }
        foreach (var (character, order) in issued.ToArray())
        {
            if (character.CurrentOrders?.Contains(order) == true) { continue; }
            // Adding another order re-ranks a character's orders as new copies; keep tracking the copy of ours.
            if (character.CurrentOrders?.FirstOrDefault(o => Same(o, order)) is { } copy)
            {
                issued[character] = copy;
                continue;
            }
            issued.Remove(character);
            retryAfter[(character, order.Identifier.Value, order.TargetEntity)] = session.RoundDuration + RetryDelay;
            // A Load Items job that ends almost at once found nothing it could load (no power to the shelf, wrong
            // tank type): rest that job for five minutes instead of reissuing it every 20 s.
            if (order.Identifier == "loaditems" && issuedAt.TryGetValue(character, out float since) && session.RoundDuration - since < 10f)
            {
                loadCooldown[order.Option.Value] = session.RoundDuration + 300f;
            }
        }

        var crew = roster.GetCharacters()
            .Where(c => !c.Removed && !c.IsDead && c.TeamID == ship.TeamID)
            .ToList();
        Character? driven = Driven;
        var workers = crew.Where(c => c != driven && busy?.Contains(c) != true && c is
            {
                Enabled: true, IsIncapacitated: false, IsUnconscious: false, IsHandcuffed: false,
                AIController: HumanAIController { Enabled: true }
            }).ToList();
        var manualOrders = crew.SelectMany(c => c.CurrentOrders ?? [])
            .Where(order => !Owns(order)).ToList();
        // At an outpost the game spawns the crew in the outpost's airlock, so crew in the docked outpost count too:
        // they walk aboard to start the reactor, man the pumps and so on.
        bool InReach(Character c) => c.Submarine == ship ||
            Level.IsLoadedOutpost && c.Submarine is { } there && there == level.StartOutpost && ship.DockedTo.Contains(there);
        var available = workers.Where(c => InReach(c) && !HasManualOrders(c)).ToList();
        var plan = new Dictionary<Character, Station>();

        var fires = Hull.HullList.Where(h => h.Submarine == ship && h.FireCount > 0)
            .OrderByDescending(h => h.FireCount).ToList();
        var leak = Gap.GapList.Where(g => g.Submarine == ship && !g.IsRoomToRoom &&
                g.ConnectedWall is not null && g.Open > 0 && g.FlowTargetHull is not null)
            .MaxBy(g => g.Open);
        var casualty = crew.Where(c => c.Submarine == ship && (c.IsUnconscious || c.Vitality < c.MaxVitality * 0.55f))
            .MinBy(c => c.Vitality / Math.Max(1f, c.MaxVitality));
        bool crewAway = crew.Any(c => !IsAboard(c, ship));
        bool inTransit = !Level.IsLoadedOutpost && (level.EndOutpost is null || !ship.DockedTo.Contains(level.EndOutpost));
        var intruders = crew.Count == 0 ? [] : Character.CharacterList.Where(c => !c.IsDead && !c.Removed && c.Enabled &&
            c.Submarine == ship && !c.IsIncapacitated && !HumanAIController.IsFriendly(crew[0], c)).ToList();
        // Ballast tanks and wet rooms hold water on purpose.
        var ballast = Item.ItemList.Where(i => i.Submarine == ship && i.HasTag(Tags.Ballast)).Select(i => i.CurrentHull).ToHashSet();
        var flooded = Hull.HullList.Where(h => h.Submarine == ship && h.WaterPercentage > 15f && !h.IsWetRoom && !ballast.Contains(h))
            .OrderByDescending(h => h.WaterPercentage).FirstOrDefault();
        bool dangerAboard = fires.Count > 0 || leak is not null || casualty is not null || intruders.Count > 0;

        if (inTransit && OrderPrefab.Prefabs.ContainsKey("return".ToIdentifier()))
        {
            foreach (Character worker in workers.Where(c => !IsAboard(c, ship) && !HasManualOrders(c) &&
                !retryAfter.ContainsKey((c, "return", null))))
            {
                available.Remove(worker);
                plan.Add(worker, new("return"));
            }
        }

        var helm = MatchStations("steer", ship).OrderBy(i => i.ID).FirstOrDefault();
        var reactor = MatchStations("operatereactor", ship).OrderBy(i => i.ID).FirstOrDefault();
        // Which crew jobs have their own work right now. Crewmates go to their own job's station first; others only
        // fill in where that job's crew are missing or busy.
        neededNow.Clear();
        if (inTransit && helm is not null) { neededNow.Add("steer"); }
        if (reactor is not null && NeedsPower(ship, reactor)) { neededNow.Add("operatereactor"); }
        if (inTransit && MatchStations("operateweapons", ship).Any()) { neededNow.Add("operateweapons"); }
        if (leak is not null) { neededNow.Add("fixleaks"); }
        if (intruders.Count > 0) { neededNow.Add("fightintruders"); }
        if (crew.Any(c => c.Submarine == ship && !c.IsDead && (c.Vitality < c.MaxVitality * 0.75f || c.Bleeding > 2f))) { neededNow.Add("rescue"); }
        if (Item.ItemList.Any(i => i.Submarine == ship && i.ConditionPercentage < 60f && i.Repairables.Any()))
        {
            neededNow.Add("repairmechanical");
            neededNow.Add("repairelectrical");
        }
        // Intruders first: up to two crewmates, guards and the best fighters first.
        foreach (var intruder in intruders.Take(2)) { Assign(new("fightintruders"), intruder.WorldPosition); }
        if (fires.FirstOrDefault() is { } fire) { Assign(new("extinguishfires"), fire.WorldPosition); }
        if (leak is not null) { Assign(new("fixleaks", leak.FlowTargetHull), leak.WorldPosition, canWork: c => AIObjectiveFixLeaks.IsValidTarget(leak, c)); }
        if (casualty is not null) { Assign(new("rescue"), casualty.WorldPosition, canWork: c => c != casualty); }
        // Lesser injuries (bleeding, burns and the like) get the ship's doctor before they turn serious; a doctor treats
        // patients ahead of minding the reactor or the pumps.
        var injured = casualty is null ? crew.Where(c => c.Submarine == ship && c != driven && !c.IsDead &&
                (c.Vitality < c.MaxVitality * 0.75f || c.Bleeding > 2f))
            .MinBy(c => c.Vitality / Math.Max(1f, c.MaxVitality)) : null;
        Character? medic = injured is null ? null : Assign(new("rescue"), injured.WorldPosition,
            canWork: c => c != injured && c.Info?.Job?.Prefab.Identifier == "medicaldoctor");
        Character? pilot = inTransit && helm is not null ? Assign(new("steer", helm, "maintainposition"), helm.WorldPosition) : null;
        // Power keeps the oxygen generator, pumps and tank shelves running, docked or not. A reactor that is on, on
        // automatic control and fuelled runs itself, so the operator only goes there to start it, set it or refuel it.
        WatchFuel(ship, reactor, inTransit);
        if (reactor is not null && NeedsPower(ship, reactor))
        {
            Assign(new("operatereactor", reactor, "powerup"), reactor.WorldPosition);
        }
        if (flooded is not null) { Assign(new("pumpwater", null, "pumpout"), flooded.WorldPosition); }

        var threats = crew.Count == 0 ? [] : Character.CharacterList.Where(c => c.Enabled && !c.IsDead && !c.Removed &&
            c.Submarine != ship && !HumanAIController.IsFriendly(crew[0], c)).ToList();
        var guns = GetGuns(ship, threats);
        var occupiedPeriscopes = manualOrders.Where(order => order.Identifier == "operateweapons")
            .Select(order => order.ConnectedController).ToHashSet();
        // Battle stations: a hostile close to the hull mans every gun, keeps the loaders busy and stops housekeeping.
        var attackers = threats.Where(c => !c.IsIncapacitated && !c.IsUnconscious &&
            Vector2.Distance(c.WorldPosition, ship.WorldPosition) < BattleRange).ToList();
        bool battle = inTransit && attackers.Count > 0;
        if (battle != atBattleStations)
        {
            atBattleStations = battle;
            string message = battle
                ? $"Battle stations! {attackers.Count} hostile{(attackers.Count == 1 ? "" : "s")} closing in ({string.Join(", ", attackers.Select(a => a.SpeciesName.Value).Distinct())})"
                : "Standing down from battle stations";
            Log.Write($"Auto-Play captain: {message}.");
            GUI.AddMessage($"Auto-Play • {message}", battle ? Color.OrangeRed : Color.White, playSound: false);
        }
        if (inTransit)
        {
            // Keep scarce repair expertise available when equipment is already damaged.
            bool needsRepairs = Item.ItemList.Any(i => i.Submarine == ship && i.ConditionPercentage < 60f && i.Repairables.Any());
            bool gunCovered = occupiedPeriscopes.Count > 0;
            // Peacetime lookout on a gun only with a security officer free or four or more crew; a small crew keeps
            // its engineer and mechanic on their own work until something actually shows up.
            bool lookout = workers.Count >= 4 || available.Any(c => c.Info?.Job?.Prefab.Identifier == "securityofficer");
            foreach (Gun gun in guns)
            {
                if (occupiedPeriscopes.Contains(gun.Controller) || (!battle && gun.Threats == 0 && (gunCovered || dangerAboard || !lookout))) { continue; }
                if (Assign(new("operateweapons", gun.Item), gun.Controller.Item.WorldPosition,
                    c => gun.Controller.Item.IsInteractable(c),
                    needsRepairs ? c => RepairOpportunityCost(c, available) : null) is not null)
                {
                    occupiedPeriscopes.Add(gun.Controller);
                    gunCovered = true;
                }
            }
        }

        // No doctor free: whoever knows the most medicine treats the lesser injury (the order scores by medical skill).
        if (injured is not null && medic is null && !battle)
        {
            Assign(new("rescue"), injured.WorldPosition, canWork: c => c != injured);
        }
        // In a fight the loaders come first: an empty gun is no use.
        if (battle && NeedsLoading(ship, "turretammo") is { } hotLoader) { Assign(new("loaditems", null, "turretammo"), hotLoader.WorldPosition); }
        // Supply chores come after the guns: oxygen tanks go back on the refilling shelves,
        // since the crew complains when nothing is left to breathe.
        if (!Cooling("oxygentanks") && NeedsLoading(ship, "oxygentanks") is { } shelf) { Assign(new("loaditems", null, "oxygentanks"), shelf.WorldPosition); }
        if (!Cooling("batterycells") && NeedsLoading(ship, "batterycells") is { } charger) { Assign(new("loaditems", null, "batterycells"), charger.WorldPosition); }
        if (inTransit && !battle && !Cooling("turretammo") && NeedsLoading(ship, "turretammo") is { } loader) { Assign(new("loaditems", null, "turretammo"), loader.WorldPosition); }
        if (!battle && LowBattery(ship) is { } battery) { Assign(new("chargebatteries", null, "charge"), battery.WorldPosition); }
        Assign(new("repairmechanical"), ship.WorldPosition);
        Assign(new("repairelectrical"), ship.WorldPosition);
        // Whoever is still free tidies loose items into their cabinets.
        if (!dangerAboard && !battle && LooseItem(ship) is { } loose) { Assign(new("cleanupitems"), loose.WorldPosition); }
        ApplyOrders(plan);
        HandOutGear(session.RoundDuration, ship, level, workers, flooded is not null, intruders.Count > 0);

        bool hold = dangerAboard || crewAway || ship.AtEndExit;
        bool playerAtHelm = driven is not null && helm is not null && driven.SelectedItem == helm;
        if (helm?.GetComponent<Steering>() is { } steering && !playerAtHelm &&
            !manualOrders.Any(o => o.TargetEntity == helm && o.Identifier == "steer") &&
            (pilot is not null && pilot.SelectedItem == helm || inTransit && (pilot is null || driven is not null)))
        {
            // The autopilot also flies the sub with nobody at the helm (slower, without a pilot's skill), so taking
            // control of the pilot, or running short of hands, does not stop the ship.
            if (pilot is null && !unmannedHelm)
            {
                unmannedHelm = true;
                Log.Write("Auto-Play captain is flying the sub on autopilot with nobody at the helm.");
            }
            else if (pilot is not null) { unmannedHelm = false; }
            var closest = attackers.MinBy(a => Vector2.DistanceSquared(a.WorldPosition, ship.WorldPosition));
            if (battle && closest is not null && !crewAway && Dodge(ship, steering, closest)) { }
            else { Navigate(ship, level, steering, hold, crewAway || dangerAboard); }
        }
        else if (managedHelm is { Item.Removed: false } prior && !manualOrders.Any(o => o.TargetEntity == prior.Item && o.Identifier == "steer"))
        {
            HoldPosition(ship, prior);
        }

        bool Cooling(string option) => loadCooldown.TryGetValue(option, out float until) && until > session.RoundDuration;

        bool HasManualOrders(Character c) => c.CurrentOrders?.Any(order => !Owns(order)) == true;

        Character? Assign(Station station, Vector2 position, Func<Character, bool>? canWork = null,
            Func<Character, float>? opportunityCost = null)
        {
            if (!OrderPrefab.Prefabs.TryGet(station.Duty.ToIdentifier(), out var prefab) ||
                manualOrders.Any(o => o.Identifier == prefab.Identifier && (station.Target is not Item || o.TargetEntity == station.Target)))
            {
                return null;
            }
            var best = available.Where(c => !retryAfter.ContainsKey((c, station.Duty, station.Target)) &&
                    (station.Target is not Item item || item.IsInteractable(c)) && (canWork?.Invoke(c) ?? true))
                .OrderByDescending(c => Score(c, prefab, station, position) - (opportunityCost?.Invoke(c) ?? 0))
                .ThenBy(c => c.ID)
                .FirstOrDefault();
            if (best is not null)
            {
                available.Remove(best);
                plan.Add(best, station);
            }
            return best;
        }
    }

    private static bool NeedsPower(Submarine ship, Item reactor)
    {
        if (reactor.GetComponent<Reactor>() is not { } core || reactor.Condition <= 0) { return false; }
        bool spareFuel = Item.ItemList.Any(i => i.Submarine == ship && i.HasTag(Tags.ReactorFuel) && i.Condition > 0 &&
            i.ParentInventory?.Owner != reactor);
        if (core.AvailableFuel <= 0 && !spareFuel) { return false; }
        return !core.PowerOn || !core.AutoTemp || core.AvailableFuel < 15f && spareFuel;
    }

    /// <summary>A container the vanilla Load Items order would fill, when it has room and there is something to put in it.</summary>
    private static Item? NeedsLoading(Submarine ship, string option)
    {
        if (!OrderPrefab.Prefabs.TryGet("loaditems".ToIdentifier(), out var prefab)) { return null; }
        var tags = prefab.GetTargetItems(option.ToIdentifier());
        var targets = Item.ItemList.Where(i => i.Submarine == ship && !i.Removed && OrderPrefab.TargetItemsMatchItem(tags, i) &&
            i.GetComponent<ItemContainer>()?.Inventory is not null).ToList();
        if (targets.Count == 0) { return null; }
        if (option == "turretammo")
        {
            // Loaders with an empty slot or a spent box.
            return targets.FirstOrDefault(i => i.GetComponent<ItemContainer>()!.Inventory is var inv &&
                (!inv.IsFull() || inv.AllItems.Any(a => a.Condition <= 0.1f)));
        }
        Identifier itemTag = option == "oxygentanks" ? Tags.OxygenSource : "mobilebattery".ToIdentifier();
        bool spare = Item.ItemList.Any(i => i.Submarine == ship && !i.Removed && i.HasTag(itemTag) &&
            !targets.Contains(i.Container!) && i.GetRootInventoryOwner() is not Character &&
            !(i.Container?.GetComponent<Wearable>() is not null) &&
            // Vanilla's Load Items only moves full tanks and charged cells; counting empty ones made the order finish
            // at once and get handed out again and again.
            i.IsFullCondition);
        return spare ? targets.FirstOrDefault(i => !i.GetComponent<ItemContainer>()!.Inventory.IsFull()) : null;
    }

    private static Item? LowBattery(Submarine ship) =>
        Item.ItemList.FirstOrDefault(i => i.Submarine == ship && !i.Removed && i.ParentInventory is null &&
            i.GetComponent<PowerContainer>() is { Capacity: > 0 } battery &&
            battery.Charge < battery.Capacity * 0.3f && battery.RechargeRatio < 0.5f);

    private static Item? LooseItem(Submarine ship) =>
        Item.ItemList.FirstOrDefault(i => i.Submarine == ship && !i.Removed && i.ParentInventory is null &&
            i.body is { Enabled: true } && i.HasTag(Tags.AllowCleanup));

    /// <summary>
    /// Diving suits before trouble: a breach, flooding, or diving close to the hull's crush depth sends everyone without
    /// one to the suit lockers. Intruders send the security crew for a weapon.
    /// </summary>
    private void HandOutGear(float now, Submarine ship, Level level, List<Character> workers, bool breach, bool boarded)
    {
        foreach (var stale in geared.Where(g => g.Value <= now).Select(g => g.Key).ToList()) { geared.Remove(stale); }
        float depth = level.GetRealWorldDepth(ship.WorldPosition.Y);
        bool deep = ship.RealWorldCrushDepth > 0 && depth > ship.RealWorldCrushDepth * 0.85f;
        if (breach || deep)
        {
            var needSuits = workers.Where(c => !geared.ContainsKey(c) && !HumanAIController.HasDivingSuit(c, conditionPercentage: 10f) &&
                c.AIController is HumanAIController).ToList();
            foreach (var crewmate in needSuits)
            {
                var ai = (HumanAIController)crewmate.AIController;
                if (ai.ObjectiveManager.HasObjectiveOrOrder<AIObjectiveFindDivingGear>()) { continue; }
                ai.ObjectiveManager.AddObjective(new AIObjectiveFindDivingGear(crewmate, needsDivingSuit: true, ai.ObjectiveManager));
                geared[crewmate] = now + 60f;
            }
            if (needSuits.Count > 0)
            {
                Log.Write($"Auto-Play captain handed out diving suits ({(deep ? "near crush depth" : "flooding")}): " +
                    string.Join(", ", needSuits.Select(c => c.Name)) + ".");
            }
        }
        if (boarded && OrderPrefab.Prefabs.TryGet("findweapon".ToIdentifier(), out var findWeapon))
        {
            foreach (var guard in workers.Where(c => !geared.ContainsKey(c) && c.GetSkillLevel("weapons".ToIdentifier()) >= 40 &&
                c.AIController is HumanAIController && !HumanAIController.HasItem(c, Tags.Weapon, out _, recursive: true)).Take(2).ToList())
            {
                var ai = (HumanAIController)guard.AIController;
                if (ai.ObjectiveManager.CreateObjective(new Order(findWeapon, Identifier.Empty, null, null)) is { } fetch)
                {
                    ai.ObjectiveManager.AddObjective(fetch);
                    geared[guard] = now + 60f;
                    Log.Write($"Auto-Play captain sent {guard.Name} to arm up against intruders.");
                }
            }
        }
    }

    private static bool IsAboard(Character character, Submarine ship) =>
        character.Submarine == ship || character.Submarine is { Info.IsOutpost: false } other &&
        other.TeamID == ship.TeamID && ship.DockedTo.Contains(other);

    private static float RepairOpportunityCost(Character candidate, List<Character> available)
    {
        float GapFor(Identifier skill) => candidate.GetSkillLevel(skill) - available.Where(c => c != candidate)
            .Select(c => c.GetSkillLevel(skill)).DefaultIfEmpty(candidate.GetSkillLevel(skill)).Max();

        return Math.Clamp(Math.Max(GapFor("mechanical".ToIdentifier()), GapFor("electrical".ToIdentifier())) * 0.4f, 0, 20);
    }

    private readonly HashSet<string> neededNow = [];
    private readonly Dictionary<Character, float> issuedAt = [];
    private readonly Dictionary<string, float> loadCooldown = [];

    /// <summary>The stations each job owns: the captain flies, the engineer runs power, and so on. Assistants fill in.</summary>
    private static readonly Dictionary<string, string[]> HomeDuties = new()
    {
        ["captain"] = ["steer"],
        ["engineer"] = ["operatereactor", "repairelectrical"],
        ["mechanic"] = ["repairmechanical", "fixleaks", "pumpwater"],
        ["securityofficer"] = ["operateweapons", "fightintruders"],
        ["medicaldoctor"] = ["rescue"],
    };

    private float Score(Character character, OrderPrefab prefab, Station station, Vector2 position)
    {
        // Everyone does their own job first: the job counts for far more than skill. Skill and walking distance
        // pick among fill-ins, and a crewmate whose own station needs them now is kept for it.
        float skill = character.GetSkillLevel(prefab.AppropriateSkill);
        float job = prefab.HasAppropriateJob(character) ? 35f : prefab.HasPreferredJob(character) ? 12f : 0f;
        float reserved = character.Info?.Job?.Prefab.Identifier.Value is { } jobId && HomeDuties.TryGetValue(jobId, out var home) &&
            !home.Contains(station.Duty) && home.Any(neededNow.Contains) ? 25f : 0f;
        float distance = Math.Min(Vector2.Distance(character.WorldPosition, position) / 220f, 10f);
        float continuity = issued.TryGetValue(character, out var order) && Matches(order, station) ? 8f : 0f;
        return skill + job + continuity - reserved - distance;
    }

    private static IEnumerable<Item> MatchStations(string duty, Submarine ship) =>
        OrderPrefab.Prefabs.TryGet(duty.ToIdentifier(), out var prefab)
            ? prefab.GetMatchingItems(ship, mustBelongToPlayerSubOrOutpost: true, requiredTeam: ship.TeamID)
                .Where(i => i.Submarine == ship && !i.Removed)
            : [];

    private static List<Gun> GetGuns(Submarine ship, List<Character> threats)
    {
        if (!OrderPrefab.Prefabs.TryGet("operateweapons".ToIdentifier(), out var prefab)) { return []; }
        var guns = new List<Gun>();
        foreach (Item item in MatchStations("operateweapons", ship))
        {
            if (item.Condition <= 0 || item.GetComponent<Turret>() is not { } turret ||
                !item.TryFindController(out var controller, tags: prefab.ControllerTags) ||
                controller.Item.Submarine != ship || controller.Item.Condition <= 0)
            {
                continue;
            }
            var distances = threats.Where(c => turret.IsWithinAimingRadius(c.WorldPosition))
                .Select(c => Vector2.Distance(item.WorldPosition, c.WorldPosition))
                .Where(distance => distance <= turret.AIRange * 1.25f)
                .ToList();
            guns.Add(new Gun(item, controller, distances.Count, distances.Count == 0 ? float.MaxValue : distances.Min()));
        }
        return guns.OrderByDescending(g => g.Threats).ThenBy(g => g.Distance).ThenBy(g => g.Item.ID).ToList();
    }

    private void ApplyOrders(Dictionary<Character, Station> plan)
    {
        foreach (var (character, order) in issued.ToArray())
        {
            if (!plan.TryGetValue(character, out var station) || !Matches(order, station)) { Dismiss(character, order); }
        }
        foreach (var (character, station) in plan)
        {
            if (issued.ContainsKey(character)) { continue; }
            var prefab = OrderPrefab.Prefabs[station.Duty.ToIdentifier()];
            var order = new Order(prefab, (station.Option ?? "").ToIdentifier(), station.Target,
                station.Target is Item item ? prefab.GetTargetItemComponent(item) : null)
                .WithManualPriority(CharacterInfo.HighestManualOrderPriority);
            issued.Add(character, order);
            issuedAt[character] = GameMain.GameSession?.RoundDuration ?? 0f;
            character.SetOrder(order, isNewOrder: false, speak: false);
            Log.Write($"Auto-Play captain assigned {character.Name} to {station.Duty}" +
                (station.Target is Item target ? $" at {target.Name}" : "") + ".");
        }
    }

    private static bool Same(Order a, Order b) =>
        a.Identifier == b.Identifier && a.TargetEntity == b.TargetEntity && a.Option == b.Option;

    private static bool Matches(Order order, Station station) =>
        order.Identifier.Value == station.Duty && order.TargetEntity == station.Target &&
        order.Option.Value == (station.Option ?? "");

    /// <summary>The crewmate the player is viewing through (their HUD on screen) while their AI keeps working.</summary>
    internal static Character? RidingAlong { get; set; }

    /// <summary>The crewmate the player is actually steering, if any; a ride-along doesn't count.</summary>
    internal static Character? Driven => Character.Controlled is { } c && !ReferenceEquals(c, RidingAlong) ? c : null;

    internal bool Owns(Order order) => issued.Values.Any(o => ReferenceEquals(o, order) || Same(o, order));

    private static readonly HashSet<string> CaptainDuties =
    [
        "steer", "operatereactor", "operateweapons", "loaditems", "pumpwater", "chargebatteries", "cleanupitems",
        "repairmechanical", "repairelectrical", "fixleaks", "rescue", "extinguishfires", "fightintruders", "return"
    ];

    /// <summary>
    /// Clears captain orders left on the crew by an earlier session or level (no order-giver, a station duty the
    /// captain hands out). Orders the player gives through the command menu name the player as the giver and stay.
    /// </summary>
    internal static void ClearStaleOrders(IEnumerable<Character> crew)
    {
        foreach (var member in crew)
        {
            if (member.Info?.CurrentOrders is not { } orders) { continue; }
            int removed = orders.RemoveAll(o => o.OrderGiver is null && CaptainDuties.Contains(o.Identifier.Value));
            if (removed > 0) { Log.Write($"Auto-Play captain cleared {removed} leftover order(s) from {member.Name}."); }
        }
    }

    /// <summary>Plan on the next update instead of waiting out the interval (the player just took a crewmate).</summary>
    internal void Replan() => nextPlanAt = 0;

    private void Dismiss(Character character, Order order)
    {
        if (!character.Removed && !character.IsDead && character.CurrentOrders?.Contains(order) == true)
        {
            character.SetOrder(order.GetDismissal(), isNewOrder: false, speak: false);
            // A player-controlled crewmate ignores the dismissal; drop the order directly so it doesn't linger.
            character.CurrentOrders?.RemoveAll(o => Same(o, order));
            if (character.CurrentOrders?.Contains(order) == true)
            {
                Log.Write($"Auto-Play captain could not clear {order.Identifier} from {character.Name}.");
            }
        }
        issued.Remove(character);
    }

    private void Navigate(Submarine ship, Level level, Steering helm, bool hold, bool emergency)
    {
        managedHelm = helm;
        if (emergency)
        {
            HoldPosition(ship, helm);
            return;
        }
        if (level.StartOutpost is { } start && ship.ConnectedDockingPorts.TryGetValue(start, out var port))
        {
            port.Undock();
        }
        if (level.EndOutpost is { } outpost && ApproachDock(ship, outpost, helm, ship.AtEndExit)) { return; }
        if (hold) { HoldPosition(ship, helm); }
        else { helm.SetDestinationLevelEnd(); }
    }

    private bool fuelWarned;

    /// <summary>Fuel management: the operator refuels below 15 (NeedsPower); this warns once when the spares run out.</summary>
    private void WatchFuel(Submarine ship, Item? reactor, bool inTransit)
    {
        if (reactor?.GetComponent<Reactor>() is not { } core) { return; }
        int spares = Item.ItemList.Count(i => i.Submarine == ship && i.HasTag(Tags.ReactorFuel) && i.Condition > 0 &&
            i.ParentInventory?.Owner != reactor);
        bool low = core.AvailableFuel < 30f && spares == 0;
        if (low && !fuelWarned)
        {
            string message = $"Reactor fuel low ({core.AvailableFuel:0}) and no spare rods aboard" + (inTransit ? "; buying more at the next outpost" : "");
            Log.Write($"Auto-Play captain: {message}.");
            GUI.AddMessage($"Auto-Play • {message}", Color.Orange, playSound: false);
        }
        fuelWarned = low;
    }

    private const float DodgeRange = 1800f;
    private float dodgeUntil, ignoreDodgeUntil;
    private float? latchedSince;
    private Character? lastDodged;
    private Vector2 dodgeTarget;

    /// <summary>
    /// Combat dodging: with a monster on top of the sub, swerve into clear water away from it for a few seconds,
    /// so the guns get angles and the hull takes fewer hits, then pick the route back up.
    /// </summary>
    private bool Dodge(Submarine ship, Steering helm, Character threat)
    {
        float now = GameMain.GameSession?.RoundDuration ?? 0f;
        float distance = Vector2.Distance(threat.WorldPosition, ship.WorldPosition);
        // Never swerve near an outpost: the sub could hit it, and docking needs a steady approach.
        if (Level.Loaded is { } dodgeLevel && new[] { dodgeLevel.StartOutpost, dodgeLevel.EndOutpost }.Any(o => o is not null &&
            Vector2.Distance(o.WorldPosition, ship.WorldPosition) < 5000f)) { return false; }
        // A monster latched onto the hull can't be out-swerved: after 15 s of it staying close, stop dodging it for
        // a minute and let the guns and repair crews deal with it while the sub carries on.
        float hugging = Math.Max(ship.Borders.Width, ship.Borders.Height) / 2f + 500f;
        if (distance < hugging) { latchedSince ??= now; } else { latchedSince = null; }
        if (latchedSince is float since && now - since > 15f)
        {
            if (now >= ignoreDodgeUntil)
            {
                ignoreDodgeUntil = now + 60f;
                Log.Write($"Auto-Play captain stopped dodging the {threat.SpeciesName}: it's latched on; carrying on.");
            }
            return false;
        }
        if (now < ignoreDodgeUntil) { return false; }
        if (now < dodgeUntil)
        {
            helm.AutoPilot = true;
            helm.PosToMaintain = dodgeTarget;
            return true;
        }
        if (distance > DodgeRange + ship.Borders.Width / 2f) { return false; }
        Vector2 away = ship.WorldPosition - threat.WorldPosition;
        away = away.LengthSquared() < 1f ? Vector2.UnitX : Vector2.Normalize(away);
        foreach (float degrees in new[] { 0f, 40f, -40f, 80f, -80f })
        {
            Vector2 direction = Vector2.Transform(away, Matrix.CreateRotationZ(MathHelper.ToRadians(degrees)));
            Vector2 target = ship.WorldPosition + direction * (1600f + ship.Borders.Width / 2f);
            // Only swerve where the way is clear of the level's walls.
            float clearance = Math.Max(ship.Borders.Width, ship.Borders.Height) / 2f;
            bool blocked = false;
            for (float t = 0.25f; t <= 1f && !blocked; t += 0.25f)
            {
                Vector2 point = Vector2.Lerp(ship.WorldPosition, target, t);
                blocked = Level.Loaded is { } here && (here.IsPositionInsideWall(point) || here.GetTooCloseCells(point, clearance).Count > 0);
            }
            if (blocked) { continue; }
            dodgeTarget = target;
            dodgeUntil = now + 5f;
            helm.AutoPilot = true;
            helm.PosToMaintain = target;
            if (!ReferenceEquals(threat, lastDodged))
            {
                lastDodged = threat;
                Log.Write($"Auto-Play captain is dodging the {threat.SpeciesName} ({distance:0} px off), swerving {degrees:+0;-0;0}° from straight away.");
            }
            return true;
        }
        return false;
    }

    private static bool ApproachDock(Submarine ship, Submarine outpost, Steering helm, bool atExit)
    {
        // The autopilot's path ends at the level's exit point, which can sit several thousand pixels from the dock;
        // left there it just holds position. So the captain takes over near the outpost, and always once at the exit.
        float approachRange = atExit ? float.MaxValue : 9000f;
        var pair = (from source in DockingPort.List
                    where source.Item.Submarine == ship && !source.Docked && source.Item.Condition > 0
                    from target in DockingPort.List
                    where target.Item.Submarine == outpost && !target.Docked && target.Item.Condition > 0 &&
                          source.IsHorizontal == target.IsHorizontal
                    let distance = Vector2.DistanceSquared(source.Item.WorldPosition, target.Item.WorldPosition)
                    where (atExit || distance <= approachRange * approachRange) && source.GetDir(target) == -target.GetDir(source)
                    orderby distance
                    select (Source: source, Target: target)).FirstOrDefault();
        if (pair.Source is null) { return false; }

        var (port, destination) = pair;
        Vector2 delta = destination.Item.WorldPosition - port.Item.WorldPosition;
        Vector2 tolerance = port.DistanceTolerance;
        if (Math.Abs(delta.X) <= tolerance.X && Math.Abs(delta.Y) <= tolerance.Y &&
            Vector2.DistanceSquared(ship.Velocity, outpost.Velocity) <= 1)
        {
            port.Dock(destination);
            if (port.DockingTarget == destination && !port.IsLocked) { port.Lock(isNetworkMessage: false); }
            HoldPosition(ship, helm);
            return true;
        }

        Vector2 axis = port.IsHorizontal ? Vector2.UnitX : Vector2.UnitY;
        float approachSpacing = Math.Min(port.DockedDistance, port.IsHorizontal ? tolerance.X : tolerance.Y) * 0.8f;
        // From far off, line up at a staging point well clear of the port first, then close in.
        float sideways = port.IsHorizontal ? Math.Abs(delta.Y) : Math.Abs(delta.X);
        if (delta.Length() > 1200f || sideways > (port.IsHorizontal ? tolerance.Y : tolerance.X) * 2f) { approachSpacing = Math.Max(approachSpacing, 700f); }
        Vector2 correction = delta - axis * (port.GetDir(destination) * approachSpacing);
        helm.AutoPilot = true;
        helm.PosToMaintain = ship.WorldPosition + correction;
        return true;
    }

    private static void HoldPosition(Submarine ship, Steering helm)
    {
        helm.AutoPilot = true;
        helm.PosToMaintain ??= ship.WorldPosition;
    }

    internal void Stop(bool liveRound)
    {
        if (liveRound)
        {
            foreach (var (crew, order) in issued.ToArray()) { Dismiss(crew, order); }
            if (managedHelm is { Item.Removed: false, Item.Submarine: { } ship }) { HoldPosition(ship, managedHelm); }
        }
        else
        {
            // The round is over, but the crew's records (and their order lists) carry into the next level. Left there,
            // last round's orders look like the player's own next round and lock those crewmates out of the plan.
            foreach (var (crew, order) in issued) { crew.Info?.CurrentOrders?.RemoveAll(o => Same(o, order)); }
        }
        issued.Clear();
    }
}
