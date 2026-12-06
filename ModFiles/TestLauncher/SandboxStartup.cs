using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Barotrauma3D.Rendering;

internal sealed class SandboxStartup
{
    private const string PatchId = "barotrauma3d.test-launch";
    private const float DefaultDifficulty = 50f;
    private const string DefaultSeed = "abcd";

    private static SandboxStartup? pending;
    private static bool forceBeacon;
    private static string? forcedSeed;
    private static object? forcedBiome;
    private static SandboxStartup? running;
    private static DebugCommandBridge? commands;
    private readonly FieldInfo waitForKeyHit;
    private readonly FieldInfo titleScreen;
    private readonly PropertyInfo hasLoaded;
    private readonly PropertyInfo loadingScreenOpen;
    private readonly PropertyInfo playingSplashScreen;
    private readonly FieldInfo loadState;
    private readonly PropertyInfo networkMember;
    private readonly FieldInfo connectCommand;
    private readonly MethodInfo connectCommandIsSome;
    private readonly PropertyInfo gameSession;
    private readonly FieldInfo mainMenu;
    private readonly FieldInfo gameScreen;
    private readonly PropertyInfo selectedScreen;
    private readonly PropertyInfo savedSubmarines;
    private readonly PropertyInfo submarineName;
    private readonly PropertyInfo submarinePath;
    private readonly MethodInfo quickStart;
    private readonly MethodInfo quitToMainMenu;
    private readonly object submarineIdentifier;
    private readonly string stockSubmarine;
    private readonly string build;
    private readonly bool openCampaignMenu;
    private readonly bool nearBeacon;
    private readonly string? biomeName;
    private readonly float? requestedDifficulty;
    private readonly string seed;
    private float difficulty = DefaultDifficulty;
    private bool reachedUpdate;
    private bool reachedContentReady;

    private SandboxStartup(Assembly game, Type gameMain, bool openCampaignMenu, string stockSubmarine, bool nearBeacon,
        string? biomeName, string? seed, float? requestedDifficulty)
    {
        this.biomeName = biomeName;
        this.seed = seed ?? DefaultSeed;
        this.requestedDifficulty = requestedDifficulty;
        this.openCampaignMenu = openCampaignMenu;
        this.nearBeacon = nearBeacon;
        this.stockSubmarine = stockSubmarine;
        Type loading = game.GetType("Barotrauma.LoadingScreen", throwOnError: true)!;
        Type screen = game.GetType("Barotrauma.Screen", throwOnError: true)!;
        Type menu = game.GetType("Barotrauma.MainMenuScreen", throwOnError: true)!;
        Type submarine = game.GetType("Barotrauma.SubmarineInfo", throwOnError: true)!;
        Type identifier = Type.GetType("Barotrauma.Identifier, BarotraumaCore", throwOnError: true)!;
        Type levelParameters = game.GetType("Barotrauma.LevelGenerationParams", throwOnError: true)!;

        waitForKeyHit = Field(gameMain, "waitForKeyHit");
        titleScreen = Field(gameMain, "TitleScreen");
        hasLoaded = Property(gameMain, "HasLoaded");
        loadingScreenOpen = Property(gameMain, "LoadingScreenOpen");
        playingSplashScreen = Property(loading, "PlayingSplashScreen");
        loadState = Field(loading, "LoadState");
        networkMember = Property(gameMain, "NetworkMember");
        connectCommand = Field(gameMain, "ConnectCommand");
        connectCommandIsSome = Method(connectCommand.FieldType, "IsSome");
        gameSession = Property(gameMain, "GameSession");
        mainMenu = Field(gameMain, "MainMenuScreen");
        gameScreen = Field(gameMain, "GameScreen");
        selectedScreen = Property(screen, "Selected");
        savedSubmarines = Property(submarine, "SavedSubmarines");
        submarineName = Property(submarine, "Name");
        submarinePath = Property(submarine, "FilePath");
        quickStart = Method(menu, "QuickStart", typeof(bool), identifier, typeof(float), levelParameters);
        quitToMainMenu = Method(gameMain, "QuitToMainMenu", typeof(bool));
        submarineIdentifier = Activator.CreateInstance(identifier, stockSubmarine)!;
        build = game.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? game.GetName().Version?.ToString() ?? "unknown";

        if (!waitForKeyHit.IsStatic || waitForKeyHit.FieldType != typeof(bool) || waitForKeyHit.IsInitOnly ||
            quickStart.IsStatic || quickStart.ReturnType != typeof(void) ||
            !quitToMainMenu.IsStatic || quitToMainMenu.ReturnType != typeof(void))
        {
            throw new InvalidOperationException("Unexpected sandbox startup API signatures.");
        }
    }

    internal static void Install(Assembly game, bool openCampaignMenu, string stockSubmarine, bool nearBeacon = false,
        string? biome = null, string? seed = null, float? difficulty = null)
    {
        Type gameMain = game.GetType("Barotrauma.GameMain", throwOnError: true)!;
        Type gameTime = Type.GetType("Microsoft.Xna.Framework.GameTime, MonoGame.Framework.Windows.NetStandard", throwOnError: true)!;
        MethodInfo update = Method(gameMain, "Update", gameTime);
        if (update.DeclaringType != gameMain || update.IsStatic || update.ReturnType != typeof(void))
        {
            throw new InvalidOperationException("Unexpected GameMain.Update(GameTime) signature.");
        }

        SandboxStartup startup = new(game, gameMain, openCampaignMenu, stockSubmarine, nearBeacon, biome, seed, difficulty);
        var harmony = new Harmony(PatchId);
        var stateType = typeof(UpdateState);
        var prefix = new HarmonyMethod(Method(typeof(SandboxStartup), nameof(BeforeUpdate), typeof(object), stateType.MakeByRefType()))
            { priority = Priority.Last };
        var finalizer = new HarmonyMethod(Method(typeof(SandboxStartup), nameof(AfterUpdate), typeof(object), stateType, typeof(Exception)))
            { priority = Priority.First };
        harmony.Patch(update, prefix: prefix, finalizer: finalizer);
        if (nearBeacon && !openCampaignMenu)
        {
            forceBeacon = true;
            Type levelData = game.GetType("Barotrauma.LevelData", throwOnError: true)!;
            MethodInfo createRandom = AccessTools.DeclaredMethod(levelData, "CreateRandom")
                ?? throw new MissingMethodException(levelData.FullName, "CreateRandom");
            harmony.Patch(createRandom, postfix: new HarmonyMethod(Method(typeof(SandboxStartup), nameof(ForceBeacon), typeof(object))));
        }
        if (!openCampaignMenu && (biome is not null || seed is not null))
        {
            Type levelData = game.GetType("Barotrauma.LevelData", throwOnError: true)!;
            MethodInfo createRandom = AccessTools.DeclaredMethod(levelData, "CreateRandom")
                ?? throw new MissingMethodException(levelData.FullName, "CreateRandom");
            ParameterInfo[] parameters = createRandom.GetParameters();
            if (parameters.Length < 4 || parameters[0].Name != "seed" || parameters[3].Name != "biomeId")
            {
                throw new InvalidOperationException("Unexpected LevelData.CreateRandom signature.");
            }
            if (seed is not null) { forcedSeed = seed; }
            if (biome is not null) { forcedBiome = Activator.CreateInstance(parameters[3].ParameterType, biome); }
            harmony.Patch(createRandom, prefix: new HarmonyMethod(Method(typeof(SandboxStartup), nameof(ForceLevel), typeof(object[]))));
        }
        pending = startup;
        TestLog.Write($"Test launch armed for game build {startup.build}.");
    }

    // QuickStart only offers the fixed seed "abcd" and a random biome; the inspection launch overrides both.
    private static void ForceLevel(object[] __args)
    {
        if (forcedSeed is not null) { __args[0] = forcedSeed; }
        if (forcedBiome is not null) { __args[3] = forcedBiome; }
    }

    // Looks the biome up once content has loaded and, unless a difficulty was given, aims at the middle of its range.
    private bool ResolveBiome(Assembly game)
    {
        difficulty = requestedDifficulty ?? DefaultDifficulty;
        if (biomeName is null) { return true; }

        Type biomeType = game.GetType("Barotrauma.Biome", throwOnError: true)!;
        var biomes = ((IEnumerable)AccessTools.Field(biomeType, "Prefabs").GetValue(null)!).Cast<object>().ToList();
        FieldInfo identifier = AccessTools.Field(biomeType, "Identifier");
        object? biome = biomes.FirstOrDefault(b =>
            string.Equals(identifier.GetValue(b)?.ToString(), biomeName, StringComparison.OrdinalIgnoreCase));
        if (biome is null)
        {
            Cancel($"biome '{biomeName}' is not loaded. Available: {string.Join(", ", biomes.Select(b => identifier.GetValue(b)))}");
            return false;
        }

        if (requestedDifficulty is null)
        {
            float min = (float)AccessTools.Field(biomeType, "MinDifficulty").GetValue(biome)!;
            float max = (float)AccessTools.Property(biomeType, "ActualMaxDifficulty").GetValue(biome)!;
            difficulty = (min + max) / 2f;
        }
        return true;
    }

    // The sandbox level rolls its beacon station at random. The beacon test always gets one, powered.
    private static void ForceBeacon(object __result)
    {
        if (!forceBeacon || __result is null) { return; }
        AccessTools.Field(__result.GetType(), "HasBeaconStation").SetValue(__result, true);
        AccessTools.Field(__result.GetType(), "IsBeaconActive").SetValue(__result, true);
    }

    private readonly record struct UpdateState(FieldInfo? Field, bool PriorValue);

    private static void BeforeUpdate(object __instance, out UpdateState __state)
    {
        __state = default;
        if (pending is not { } startup) { return; }

        try
        {
            if (!startup.reachedUpdate)
            {
                startup.reachedUpdate = true;
                TestLog.Write("Reached the game update loop.");
            }

            if (startup.HasConflictingSession(__instance))
            {
                Cancel("a network connection or game session is present");
                return;
            }

            object? title = startup.titleScreen.GetValue(null);
            bool contentReady = (bool)startup.hasLoaded.GetValue(__instance)!;
            if (contentReady && !startup.reachedContentReady)
            {
                startup.reachedContentReady = true;
                TestLog.Write("Game content finished loading.");
            }

            if (contentReady && title is not null &&
                (bool)startup.loadingScreenOpen.GetValue(__instance)! &&
                (float)startup.loadState.GetValue(title)! >= 100f &&
                !(bool)startup.playingSplashScreen.GetValue(title)!)
            {
                __state = new UpdateState(startup.waitForKeyHit, (bool)startup.waitForKeyHit.GetValue(null)!);
                startup.waitForKeyHit.SetValue(null, false);
            }
        }
        catch (Exception error)
        {
            Cancel($"startup check failed. {error}");
        }
    }

    private static void AfterUpdate(object __instance, UpdateState __state, Exception? __exception)
    {
        try
        {
            __state.Field?.SetValue(null, __state.PriorValue);

            if (__exception is not null)
            {
                if (pending is not null) { Cancel("the game update threw an exception"); }
                return;
            }

            if (pending is { } startup)
            {
                startup.TryStartRound(__instance);
            }
            else if (running is { } sandbox && commands is { } bridge)
            {
                bridge.Poll(sandbox.HasConflictingConnection(__instance),
                    sandbox.gameSession.GetValue(null), sandbox.IsGameScreenSelected());
            }
        }
        catch (Exception error)
        {
            Cancel($"startup check failed. {error}");
        }
    }

    private bool HasConflictingConnection(object instance) =>
        networkMember.GetValue(null) is not null ||
        (bool)connectCommandIsSome.Invoke(connectCommand.GetValue(instance), null)!;

    private bool HasConflictingSession(object instance) =>
        HasConflictingConnection(instance) || gameSession.GetValue(null) is not null;

    private bool IsGameScreenSelected() =>
        ReferenceEquals(selectedScreen.GetValue(null), gameScreen.GetValue(null));

    private void TryStartRound(object instance)
    {
        if (HasConflictingSession(instance))
        {
            Cancel("a network connection or game session is present");
            return;
        }

        if (!(bool)hasLoaded.GetValue(instance)! || (bool)loadingScreenOpen.GetValue(instance)!) { return; }

        object? menu = mainMenu.GetValue(null);
        if (menu is null || !ReferenceEquals(selectedScreen.GetValue(null), menu))
        {
            Cancel($"the client left the main menu (selected screen: {selectedScreen.GetValue(null)?.GetType().FullName ?? "none"}, main menu {(menu is null ? "missing" : "present")})");
            return;
        }

        Assembly game = quickStart.DeclaringType!.Assembly;
        if (openCampaignMenu)
        {
            pending = null;
            StartRenderer(game, instance, sandboxSession: null);
            return;
        }

        // QuickStart chooses the first name match, then falls back to a random sub.
        // Check that its first match is the stock file before allowing it to choose.
        // Any stock file under Content (Submarines, or Map\Wrecks and Map\Outposts for testing those), not a mod's copy.
        string stockRoot = Path.GetFullPath("Content") + Path.DirectorySeparatorChar;
        object? firstMatch = ((IEnumerable)savedSubmarines.GetValue(null)!).Cast<object>()
            .FirstOrDefault(sub => string.Equals((string?)submarineName.GetValue(sub), stockSubmarine, StringComparison.OrdinalIgnoreCase));
        if (firstMatch is null || submarinePath.GetValue(firstMatch) is not string actualPath ||
            !Path.GetFullPath(actualPath).StartsWith(stockRoot, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileNameWithoutExtension(actualPath), stockSubmarine, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(actualPath))
        {
            Cancel($"stock {stockSubmarine} is unavailable or shadowed by another package");
            return;
        }

        if (!ResolveBiome(game)) { return; }

        pending = null;
        try
        {
            quickStart.Invoke(menu, [true, submarineIdentifier, difficulty, null]);
            if (gameSession.GetValue(null) is not object session || !IsGameScreenSelected())
            {
                throw new InvalidOperationException("QuickStart returned without entering the game screen.");
            }

            var presentation = new SandboxPresentation(game, session);
            presentation.Prepare(game);
            TestLog.Write($"Started sandbox on {stockSubmarine}, biome {LevelBiome(session) ?? "unknown"}, seed {seed}, " +
                $"difficulty {difficulty:0.#}, game build {build}. {presentation.Status()}");
            if (nearBeacon) { TestLog.Write(MoveNextToBeacon(game)); }
            StartRenderer(game, instance, session);
        }
        catch (Exception error)
        {
            TestLog.Write($"Sandbox failed to start. Returning to the main menu. {error}");
            try
            {
                quitToMainMenu.Invoke(null, [false]);
            }
            catch (Exception cleanupError)
            {
                TestLog.Write($"Game round cleanup failed. {cleanupError}");
            }
        }
    }

    /// <summary>Parks the player's sub in open water beside the level's beacon station.</summary>
    private static string? LevelBiome(object session)
    {
        object? level = AccessTools.Property(session.GetType(), "LevelData")?.GetValue(session);
        object? biome = level is null ? null : AccessTools.Field(level.GetType(), "Biome")?.GetValue(level);
        return biome is null ? null : AccessTools.Field(biome.GetType(), "Identifier")?.GetValue(biome)?.ToString();
    }

    private static string MoveNextToBeacon(Assembly game)
    {
        Type levelType = game.GetType("Barotrauma.Level", throwOnError: true)!;
        Type subType = game.GetType("Barotrauma.Submarine", throwOnError: true)!;
        object level = AccessTools.Property(levelType, "Loaded").GetValue(null)
            ?? throw new InvalidOperationException("No level is loaded.");
        object? beacon = AccessTools.Property(levelType, "BeaconStation").GetValue(level);
        object main = AccessTools.Property(subType, "MainSub").GetValue(null)
            ?? throw new InvalidOperationException("No main submarine.");
        if (beacon is null) { throw new InvalidOperationException("The level has no beacon station."); }

        PropertyInfo world = AccessTools.Property(subType, "WorldPosition"), borders = AccessTools.Property(subType, "Borders");
        MethodInfo insideWall = AccessTools.Method(levelType, "IsPositionInsideWall", [typeof(Vector2)]);
        var beaconAt = (Vector2)world.GetValue(beacon)!;
        var beaconBox = (Rectangle)borders.GetValue(beacon)!;
        var subBox = (Rectangle)borders.GetValue(main)!;
        string beaconName = AccessTools.Property(AccessTools.Property(subType, "Info").PropertyType, "Name")
            .GetValue(AccessTools.Property(subType, "Info").GetValue(beacon))?.ToString() ?? "beacon";

        // Try spots above, beside, then below the station, moving out until the whole hull sits in water.
        Vector2 half = new(subBox.Width / 2f, subBox.Height / 2f);
        Vector2 reach = new(beaconBox.Width / 2f + half.X, beaconBox.Height / 2f + half.Y);
        Vector2[] directions = [Vector2.UnitY, -Vector2.UnitX, Vector2.UnitX, new(-1f, 1f), new(1f, 1f), -Vector2.UnitY];
        for (float gap = 300f; gap <= 4000f; gap += 300f)
        {
            foreach (Vector2 direction in directions)
            {
                Vector2 spot = beaconAt + new Vector2(direction.X * (reach.X + gap), direction.Y * (reach.Y + gap));
                bool clear = true;
                for (int x = -2; x <= 2 && clear; x++)
                {
                    for (int y = -2; y <= 2 && clear; y++)
                    {
                        Vector2 probe = spot + new Vector2(half.X * x / 2f, half.Y * y / 2f) * 1.15f;
                        clear = insideWall.Invoke(level, [probe]) is false;
                    }
                }
                if (!clear) { continue; }
                AccessTools.Method(subType, "SetPosition").Invoke(main, [spot, null, true]);
                // The diver starts in the water halfway across the gap, suited up with a lit flashlight.
                Vector2 diver = beaconAt + new Vector2(direction.X * (beaconBox.Width / 2f + gap / 2f),
                    direction.Y * (beaconBox.Height / 2f + gap / 2f));
                string suited = SuitUp(game, diver);
                return FormattableString.Invariant(
                    $"Moved the sub beside beacon station {beaconName} at ({beaconAt.X:F0}, {beaconAt.Y:F0}): sub at ({spot.X:F0}, {spot.Y:F0}), diver at ({diver.X:F0}, {diver.Y:F0}). {suited}");
            }
        }
        throw new InvalidOperationException($"No open water found beside beacon station {beaconName}.");
    }

    private static string SuitUp(Assembly game, Vector2 at)
    {
        Type characterType = game.GetType("Barotrauma.Character", throwOnError: true)!;
        Type itemType = game.GetType("Barotrauma.Item", throwOnError: true)!;
        Type prefabType = game.GetType("Barotrauma.ItemPrefab", throwOnError: true)!;
        Type slotType = game.GetType("Barotrauma.InvSlotType", throwOnError: true)!;
        Type identifier = Type.GetType("Barotrauma.Identifier, BarotraumaCore", throwOnError: true)!;
        object player = AccessTools.Property(characterType, "Controlled").GetValue(null)
            ?? throw new InvalidOperationException("No controlled character to suit up.");
        AccessTools.Method(characterType, "TeleportTo", [typeof(Vector2)]).Invoke(player, [at]);

        MethodInfo find = AccessTools.Method(prefabType, "Find", [typeof(string), identifier]);
        ConstructorInfo create = itemType.GetConstructors().First(c => c.GetParameters().Length == 5);
        object Spawn(string id) => create.Invoke([
            find.Invoke(null, [null, Activator.CreateInstance(identifier, id)]) ?? throw new InvalidOperationException($"No item prefab {id}."),
            at, null, (ushort)0, true]);
        bool Put(object inventory, object item, params string[] slots)
        {
            MethodInfo put = inventory.GetType().GetMethods().First(m => m.Name == "TryPutItem" &&
                m.GetParameters() is { Length: >= 3 } p && p[0].ParameterType == itemType && p[1].ParameterType == characterType);
            object? allowed = null;
            if (slots.Length > 0)
            {
                var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(slotType))!;
                foreach (string slot in slots) { list.Add(Enum.Parse(slotType, slot)); }
                allowed = list;
            }
            object?[] arguments = put.GetParameters().Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray();
            arguments[0] = item;
            arguments[1] = player;
            arguments[2] = allowed;
            return put.Invoke(inventory, arguments) is true;
        }

        object inventory = AccessTools.Property(characterType, "Inventory").GetValue(player)!;
        PropertyInfo own = AccessTools.Property(itemType, "OwnInventory");
        object suit = Spawn("divingsuit");
        bool tank = Put(own.GetValue(suit)!, Spawn("oxygentank"));
        bool worn = Put(inventory, suit, "OuterClothes");
        object flashlight = Spawn("flashlight");
        bool battery = Put(own.GetValue(flashlight)!, Spawn("batterycell"));
        bool held = Put(inventory, flashlight, "RightHand", "LeftHand");
        return $"Diving suit worn: {worn} (tank {tank}). Flashlight held: {held} (battery {battery}).";
    }

    private void StartRenderer(Assembly game, object instance, object? sandboxSession)
    {
        SmokeRenderer? renderer = SmokeRenderer.TryInstall(game, () => HasConflictingConnection(instance));
        if (stockSubmarine == "R-29" && sandboxSession is not null && renderer is not null)
        {
            // QuickStart puts the captain at the bridge spawn. Aim up at the end-wall pane.
            renderer.Command("ship");
            renderer.Command("look 0 7");
        }
        DebugCommandBridge.TryOpen(game, sandboxSession, renderer, out commands);
        running = this;
    }

    private static void Cancel(string reason)
    {
        pending = null;
        TestLog.Write($"Test launch canceled: {reason}.");
    }

    private static FieldInfo Field(Type type, string name) =>
        AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);

    private static PropertyInfo Property(Type type, string name) =>
        AccessTools.Property(type, name) ?? throw new MissingMemberException(type.FullName, name);

    private static MethodInfo Method(Type type, string name, params Type[] parameters) =>
        AccessTools.DeclaredMethod(type, name, parameters) ?? throw new MissingMethodException(type.FullName, name);
}
