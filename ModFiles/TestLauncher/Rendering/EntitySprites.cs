using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using Barotrauma3D.VisualConstraints;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

internal sealed partial class EntitySprites : IDisposable
{
    private readonly Assembly gameAssembly;
    private readonly SpriteQuadBatch batch = new();
    private readonly SpriteQuadBatch oreBillboards = new();
    private readonly List<SpriteQuad> oreLayers = [];
    private readonly PropQuadBatch props = new();
    private readonly Action<object, SpriteBatch, bool> drawItem;
    private readonly Action<object, float> updateSpriteStates;
    private readonly Func<object?, IEnumerable?> visibleEntities;
    private readonly HashSet<object> visibleToVanilla = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<object> failedPrefabs = new(ReferenceEqualityComparer.Instance);
    private SpriteBatch? recorder;
    private PlantMesh? plants;
    private bool plantsFailed;
    private BallastFloraMesh? flora;
    private bool floraFailed;
    private bool dumpPending;
    private Vector2 dumpCentre;

    /// <summary>Debug: logs every recorded layer of items within 3 m of a point on the next frame.</summary>
    internal void QueueDump(Vector2 centre)
    {
        dumpCentre = centre;
        dumpPending = true;
    }
    private int recordedItems, recordedLayers, fallbackItems, animatedHere;
    private readonly List<ItemSurface> pickSurfaces = [];
    internal IReadOnlyList<ItemSurface> PickSurfaces => pickSurfaces;
    private readonly List<WireSurface> wireSurfaces = [];
    /// <summary>Wires drawn this frame, for picking them with the mouse while a connection panel is open.</summary>
    internal IReadOnlyList<WireSurface> WireSurfaces => wireSurfaces;
    private readonly List<CharacterSurface> characterSurfaces = [];
    private readonly List<RaySurface> characterLimbs = [];
    internal IReadOnlyList<CharacterSurface> CharacterSurfaces => characterSurfaces;
    private readonly Func<object?, object?> owner, parentInventory, itemSprite, itemBody, itemPrefab, controlled, controller,
        limbBody, limbSprite, limbParams, limbType, wearableSprite, wearableComponent, wearableItem, characterInfo, characterHead;
    private readonly Func<object?, IEnumerable> items, characters, limbs, worn, attachments, held;
    /// <summary>A limb's LimbType as its number, and each number's name: no boxed enum per limb per frame.</summary>
    private readonly Func<object?, int> limbTypeValue;
    private readonly Dictionary<int, string> limbTypeNames = [];

    private string LimbTypeName(object limb) => limbTypeNames.TryGetValue(limbTypeValue(limb), out string? name) ? name : "";
    private readonly Func<object?, Vector2> entityDraw, subDraw, subHidden, bodyDraw, spriteOrigin, headSheetIndex;
    private readonly Func<object?, float> itemScale, itemRotation, itemDepth, bodyRotation, bodyDir, limbScale, limbTextureScale,
        limbAlpha, limbSeveredTime, limbSeveredLimit, spriteDepth, wearableScale, wearableRotation, invisibleTime;
    private readonly Func<object?, bool> entityRemoved, itemHidden, itemVisible, bodyEnabled, charEnabled, limbHidden, limbRemoved,
        limbSevered, limbProsthesis, mirrorX, mirrorY, wearableHideLimb, wearableInheritScale, wearableInheritOrigin, wearableInheritSource;
    private readonly Func<object?, Texture2D?> spriteTexture;
    private readonly Func<object?, bool> itemNonInteractable;
    private readonly Func<object?, Rectangle> sourceRect, itemRect;
    private readonly Func<object?, SpriteEffects> itemEffects, spriteEffects;
    private readonly Func<object?, Color> itemColor, skinColor, hairColor, facialHairColor;
    /// <summary>
    /// A prefab's identifier, cached per prefab: the game's Identifier is a struct, so reading it as object boxed it
    /// for every item every frame (IsWire runs on all of them).
    /// </summary>
    private readonly Func<object?, string> prefabId;
    private readonly Func<object?, object> prefabIdentifier;
    private readonly Dictionary<object, string> prefabIds = new(ReferenceEqualityComparer.Instance);

    private string PrefabIdOf(object? prefab)
    {
        if (prefab is null) { return ""; }
        if (prefabIds.TryGetValue(prefab, out string? id)) { return id; }
        return prefabIds[prefab] = prefabIdentifier(prefab).ToString() ?? "";
    }
    private readonly Func<object?, int> itemBodyType, wearableType;
    private readonly Func<object?, Point?> wearableSheetIndex;
    private readonly int staticBodyType;
    private readonly int hairType, beardType, moustacheType;
    private readonly object headType;
    private readonly float displayUnits;
    private readonly Dictionary<object, bool> geometryItems = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, string?> propPieces = new(ReferenceEqualityComparer.Instance);
    private int modelledProps;

    /// <summary>Item identifier -> 3D prop piece (ModFiles/Models/Props). Docking ports sit in the hull, the rest on the back wall.</summary>
    private static readonly Dictionary<string, string> PropPieceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["button"] = "Button", ["switch"] = "Switch", ["lever"] = "Lever", ["valve"] = "Valve",
        ["lamp"] = "Lamp", ["emergencylight"] = "EmergencyLight", ["alarmbuzzer"] = "AlarmBuzzer",
        ["extinguisherbracket"] = "ExtinguisherBracket", ["dockingport"] = "DockingPort", ["dockinghatch"] = "DockingHatch",
        ["steelcabinet"] = "SteelCabinet", ["mediumsteelcabinet"] = "MediumSteelCabinet",
        ["mediumwindowedsteelcabinet"] = "MediumWindowedSteelCabinet", ["securesteelcabinet"] = "SecureSteelCabinet",
        ["suppliescabinet"] = "SuppliesCabinet", ["medcabinet"] = "MedCabinet", ["toxcabinet"] = "ToxCabinet",
        ["divingsuitlocker"] = "DivingSuitLocker", ["oxygentankshelf2"] = "OxygenTankShelf", ["weaponholder"] = "WeaponHolder",
        ["crateshelf"] = "CrateShelf", ["loosepanel"] = "LoosePanel", ["loosepanel2"] = "LoosePanel2",
        ["railgunshellrack"] = "RailgunShellRack", ["coilgunammoshelf"] = "CoilgunAmmoShelf", ["unitloaddevice"] = "UnitLoadDevice",
        ["reactor1"] = "Reactor", ["engine"] = "Engine", ["largeengine"] = "LargeEngine", ["shuttleengine"] = "ShuttleEngine",
        ["ethanolpowergenerator"] = "EthanolPowerGenerator",
        ["battery"] = "Battery", ["shuttlebattery"] = "ShuttleBattery", ["supercapacitor"] = "Supercapacitor",
        ["chargingdock"] = "ChargingDock", ["junctionbox"] = "JunctionBox", ["powerdistributor"] = "PowerDistributor",
        ["navterminal"] = "NavTerminal", ["shuttlenavterminal"] = "ShuttleNavTerminal", ["sonarmonitor"] = "SonarMonitor",
        ["statusmonitor"] = "StatusMonitor", ["surveillancecenter"] = "SurveillanceCenter", ["camera"] = "SecurityCamera",
        ["surveillancecamera"] = "SecurityCamera",
        ["periscope"] = "Periscope", ["blankperiscope"] = "BlankPeriscope", ["sonartransducer"] = "SonarTransducer",
        ["pump"] = "Pump", ["smallpump"] = "SmallPump", ["oxygenerator"] = "OxygenGenerator",
        ["outpostoxygenerator"] = "OutpostOxygenGenerator",
        ["shuttleoxygenerator"] = "ShuttleOxygenGenerator", ["vent"] = "Vent", ["loosevent"] = "Vent",
        ["intakevent"] = "IntakeVent",
        ["fabricator"] = "Fabricator", ["deconstructor"] = "Deconstructor", ["medicalfabricator"] = "MedicalFabricator",
        ["railgunloadersmall"] = "RailgunLoader", ["coilgunloader"] = "CoilgunLoader", ["chaingunloader"] = "ChaingunLoader",
        ["flakcannonloader"] = "FlakCannonLoader", ["pulselaserloader"] = "PulseLaserLoader",
        ["depthchargeloader"] = "DepthChargeLoader", ["depthchargetube"] = "DepthChargeTube", ["blankloader"] = "BlankLoader",
        ["lightfluorescentl01"] = "FluorescentLightL1", ["lightfluorescentl02"] = "FluorescentLightL2",
        ["lightfluorescentm01"] = "FluorescentLightM1", ["lightfluorescentm02"] = "FluorescentLightM2",
        ["lightfluorescentm03"] = "FluorescentLightM3", ["lightfluorescentm04"] = "FluorescentLightM4",
        ["lighthalogenm04"] = "HalogenLightM4", ["lighthalogenmm01"] = "HalogenLightMM1", ["lighthalogenmm02"] = "HalogenLightMM2",
        ["lighthalogenmm03"] = "HalogenLightMM3", ["lightleds01"] = "LEDLight", ["growlight"] = "GrowLight",
        ["bunk"] = "BunkProjected", ["bunkwrecked"] = "BunkWrecked", ["opdeco_bunkbeds"] = "BunkMilitary",
        ["opdeco_hospitalbed"] = "HospitalBed", ["opdeco_bunks1"] = "OutpostBunks",
        ["op_cafeteriachair"] = "CafeteriaChair", ["op_metalchair"] = "MetalChairSet",
        ["opdeco_wheelchair2"] = "Wheelchair", ["opdeco_officechair"] = "ExecutiveChair",
        ["opdeco_chair1"] = "OfficeChairLeft", ["opdeco_chair2"] = "OfficeChairRight",
        ["op_vendingmachine1"] = "VendingMachineDrinks", ["op_vendingmachine2"] = "VendingMachineSnacks",
        ["opdeco_trashcan"] = "OutpostTrashCan",
        ["smallplanter"] = "Planter", ["op_gardenplanter"] = "GardenPlanterRound",
        ["op_gardenplanter2"] = "GardenPlanterTrough", ["op_gardenplanter3"] = "GardenPlanterHanging",
        ["largeplanter"] = "LargePlanter",
        ["railgun"] = "Railgun", ["coilgun"] = "Coilgun", ["doublecoilgun"] = "DoubleCoilgun", ["chaingun"] = "Chaingun",
        ["pulselaser"] = "PulseLaser", ["flakcannon"] = "FlakCannon", ["searchlight"] = "Searchlight",
        ["dischargecoil"] = "DischargeCoil", ["turrethardpoint"] = "TurretHardpoint", ["largeturrethardpoint"] = "LargeTurretHardpoint",
        ["emergencysiren"] = "EmergencySiren", ["terminal"] = "Terminal", ["circuitbox"] = "CircuitBox",
        ["oxygendetector"] = "OxygenDetector", ["waterdetector"] = "WaterDetector", ["smokedetector"] = "SmokeDetector",
        ["motiondetector"] = "MotionDetector", ["lightcomponent"] = "LightComponent", ["lightcomponent90"] = "LightComponent90",
        ["lightcomponentround"] = "LightComponentRound", ["textdisplay"] = "TextDisplay",
    };

    /// <summary>
    /// Hull-mounted parts (Turrets.glb) centred on the hull's centre line. Their models are built around their
    /// mid-depth (the <c>depth_m</c> extra); a turret's barrel is a separate <c>&lt;Name&gt;Barrel</c> piece.
    /// </summary>
    private static readonly HashSet<string> HullPieces = new(StringComparer.Ordinal)
    {
        "Railgun", "Coilgun", "DoubleCoilgun", "Chaingun", "PulseLaser", "FlakCannon", "Searchlight",
        "DischargeCoil", "TurretHardpoint", "LargeTurretHardpoint",
    };

    /// <summary>
    /// Free-standing machines centred in the room's depth instead of standing against the back wall.
    /// Empty for now: every machine, the reactor included, stands on the back wall.
    /// </summary>
    private static readonly HashSet<string> CentredPieces = new(StringComparer.Ordinal);

    /// <summary>
    /// Pieces hung from the ceiling of the room they are in, centred in its depth, wherever the 2D item sits on the
    /// wall: the surveillance camera's dome. See <see cref="CeilingSpot"/>.
    /// </summary>
    private static readonly HashSet<string> CeilingPieces = new(StringComparer.Ordinal) { "SecurityCamera" };

    private const string FurniturePrefix = "Furniture_";
    private const string WreckedSuffix = "wrecked";

    private static bool IsSittableChair(string name) => name is
        "CafeteriaChair" or "Wheelchair" or "ExecutiveChair" or "OfficeChairLeft" or "OfficeChairRight";

    private static bool IsFurniture(string name) => IsSittableChair(name) || name == "MetalChairSet" ||
        name.StartsWith(FurniturePrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Gap kept between a centred machine's front and the camera standing at it.</summary>
    private const float MachineClearance = 0.25f;
    private readonly List<(float X0, float X1, float Y0, float Y1, float Front)> centred = [], centredNext = [];

    /// <summary>
    /// The camera depth for a head at <paramref name="local"/>: just in front of a centred machine it stands at
    /// (from the last drawn frame), else null.
    /// </summary>
    internal float? MachineDepth(Vector2 local)
    {
        float? depth = null;
        foreach (var box in centred)
        {
            if (local.X > box.X0 - 0.3f && local.X < box.X1 + 0.3f && local.Y > box.Y0 - 0.2f && local.Y < box.Y1 + 2.2f)
            {
                depth = MathF.Max(depth ?? 0f, MathF.Min(box.Front + MachineClearance, ShipInterior.HalfDepth - 0.2f));
            }
        }
        return depth;
    }

    /// <summary>Open racks whose contents stay visible: the model replaces the rack, the recorded contents are kept.</summary>
    private static readonly HashSet<string> ShowsContents = new(StringComparer.Ordinal)
    {
        "OxygenTankShelf", "WeaponHolder", "CrateShelf", "RailgunShellRack", "CoilgunAmmoShelf", "ChargingDock",
        "RailgunLoader", "CoilgunLoader", "ChaingunLoader", "FlakCannonLoader", "PulseLaserLoader",
        "DepthChargeLoader", "DepthChargeTube",
        "OutpostOxygenGenerator",
    };

    /// <summary>
    /// Loaders, ammunition shelves and oxygen tank shelves: what they hold is drawn as solid extruded shapes, not flat sprites.
    /// </summary>
    private static readonly HashSet<string> SolidAmmoContents = new(StringComparer.Ordinal)
    {
        "OxygenTankShelf", "RailgunShellRack", "CoilgunAmmoShelf",
        "RailgunLoader", "CoilgunLoader", "ChaingunLoader", "FlakCannonLoader", "PulseLaserLoader",
        "DepthChargeLoader", "DepthChargeTube",
    };

    /// <summary>Deepest an ammunition box gets, measured back from the shelf's sprite plane.</summary>
    private const float MaxAmmoBoxDepth = 0.42f;

    /// <summary>The items in a container (<c>Item.ContainedItems</c>), or null when the game has no such property.</summary>
    private readonly Func<object?, IEnumerable?>? containedItems;
    private readonly HashSet<(Texture2D, Rectangle)> containedSprites = [];
    /// <summary>Contained sprites whose item has a GLB (crates on a crate shelf): drawn as that model in its slot.</summary>
    private readonly Dictionary<(Texture2D, Rectangle), string> containedModels = [];

    internal ShipInterior? Ship { get; set; }
    private PropModels? Props => Ship?.Props;
    private readonly Func<object?, IEnumerable?> itemConnections;
    private readonly Func<object?, IEnumerable> connectionRecipients;
    private readonly Func<object?, object> connectionItem;
    private readonly Func<object?, string> connectionName;
    private int fixedCount, movingCount, characterCount, limbCount, wornCount, heldCount;
    private int modelledLooseItems, solidCreatureLimbs, solidSprites;
    private int localLimbCount;
    private readonly Func<object?, bool> isHuman, isFemale, isClimbing;
    private readonly Func<object?, float> animationDir;
    private readonly Func<object?, float> limbParamsScale;
    private readonly Func<object?, bool> wearableIgnoreLimbScale, wearableIgnoreTextureScale, wearableIgnoreRagdollScale,
        wearableActive, wearableHidesOthers, wearableHideable;
    private readonly Func<object?, IEnumerable> wearableHiddenTypes;
    private readonly Func<object?, object?> limbHairWithHat;
    private readonly HashSet<int> hiddenWearableTypes = [];
    /// <summary>Set while a 2D character with depth is queued: how its sprites are extruded (see <see cref="AddCharacterSprite"/>).</summary>
    private (Vector3 Toward, float Thickness)? spriteSolid;
    private readonly Func<object?, bool> wearableInheritDepth;
    private readonly Func<object?, float> wearableRelativeDepth;
    private readonly Func<object?, int> wearableDepthLimb;
    private readonly Func<object?, ushort> entityId;
    private readonly MethodInfo characterDepthOffset;
    private readonly int noLimb;
    /// <summary>The flat character being queued: its sprites wait here with the game's draw depth until all are known.</summary>
    private readonly List<(SpriteQuad Quad, float Depth, int Order)> flatLayers = [];
    private bool layering;
    /// <summary>The first-person body being posed holds its items as flat sprites (<see cref="RenderSettings.FirstPerson3DItems"/> off).</summary>
    private bool flatHeldItems;
    /// <summary>What the game added to the held items' depth but not to the limbs' (climbing, operating a device).</summary>
    private float heldDepthOffset;
    private readonly Func<object?, object?> speciesName;
    private readonly Func<object?, int> limbId;
    private readonly CreatureRequest creatureRequest = new();
    private readonly Func<object?, double> simulationTime;
    /// <summary>Where a character's cursor (aim and look) is in the world; null on a game without it.</summary>
    private readonly Func<object?, Vector2>? cursorWorld;
    /// <summary>The live chat speech bubbles and their speaker field, for the talk driver (docs/custom-rigs.md).</summary>
    private readonly FieldInfo? speechBubbleList, bubbleSpeaker;
    private readonly HashSet<object> speakers = new(ReferenceEqualityComparer.Instance);
    /// <summary>Game state for the rig's state clips (docs/custom-rigs.md); each null on a game without it.</summary>
    private readonly Func<object?, bool>? inWater, isDead, isUnconscious, isRagdolled, movingFast;
    private readonly Func<object?, float>? walkPos;
    private readonly Func<object?, Vector2>? targetMovement;
    private readonly Func<object?, float>? simulationBodyRotation;
    private readonly Func<object?, float> itemCondition, itemMaxCondition;
    private readonly Dictionary<int, string> wearableTypeNames = [];
    private readonly CharacterRequest request = new();
    /// <summary>The limbs a character has lost (Barotrauma 1.15 severing), drawn as a second model where they fell.</summary>
    private readonly CharacterRequest severedRequest = new();
    /// <summary>
    /// The 3D depth each severed limb came off at. The character keeps moving in depth, but the lost limb stays where
    /// it fell, so it keeps this depth until it is reattached (a prosthetic) or removed.
    /// </summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, System.Runtime.CompilerServices.StrongBox<float>> severedDepths = new();
    private readonly Func<object?, object?>? spritePath;
    private readonly Func<object?, string?>? contentPathValue;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, System.Runtime.CompilerServices.StrongBox<bool>> vanillaArt = new();
    private readonly HashSet<string> reportedModdedArt = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a sprite's texture is one of the game's own files (under Content/). The baked character models carry
    /// the vanilla textures, so a body, head, hair or outfit whose art a mod replaced is drawn from its sprite instead.
    /// </summary>
    private bool VanillaArt(object? sprite)
    {
        if (sprite is null || spritePath is null || contentPathValue is null) { return true; }
        return vanillaArt.GetValue(sprite, art =>
        {
            string? path = null;
            try { path = spritePath(art) is { } content ? contentPathValue(content) : null; }
            catch (Exception) { }
            if (string.IsNullOrEmpty(path)) { return new System.Runtime.CompilerServices.StrongBox<bool>(true); }
            string clean = path.Replace('\\', '/');
            bool stock = clean.StartsWith("Content/", StringComparison.OrdinalIgnoreCase);
            if (!stock && reportedModdedArt.Add(clean)) { TestLog.Write($"Modded texture {clean}: drawn from its sprite instead of the 3D model."); }
            return new System.Runtime.CompilerServices.StrongBox<bool>(stock);
        }).Value;
    }

    /// <summary>Every limb's own art is the game's (see <see cref="VanillaArt"/>), so the baked body model matches it.</summary>
    private bool VanillaLimbs(object animation)
    {
        foreach (object limb in limbs(animation))
        {
            if (!VanillaArt(limbSprite(limb))) { return false; }
        }
        return true;
    }
    private CharacterModels? models;

    /// <summary>The skinned character and creature models, which also cast the 3D light shadows.</summary>
    internal CharacterModels? Models => models;
    private ItemModels? itemModels;
    private string? modelsMissing;
    /// <summary>The models belong to another instance (<see cref="BorrowModels"/>): use them, never dispose them.</summary>
    private bool borrowedModels;

    /// <summary>
    /// A nearby interior draws its people with the main view's character and item models, so no body or texture is
    /// loaded twice. Called every frame, because the main view can drop and reload them.
    /// Safe to share: each Draw clears, queues and draws its own characters before the next Draw starts.
    /// </summary>
    internal void BorrowModels(EntitySprites? owner)
    {
        models = owner?.models;
        itemModels = owner?.itemModels;
        borrowedModels = true;
        if (owner is null) { return; }
        // The same :3d model toggles as the main view.
        ModelsEnabled = owner.ModelsEnabled;
        CreatureModelsEnabled = owner.CreatureModelsEnabled;
        SolidCreatures = owner.SolidCreatures;
        HeldEnabled = owner.HeldEnabled;
    }

    /// <summary>Local player in a camera view; the local 3D body turns with the view around its head.</summary>
    internal PlayerViewState? PlayerView { get; set; }
    private readonly Func<object?, object?> selectedSecondaryItem, selectedPrimaryItem, furnitureUser;
    private readonly Func<object?, bool> furnitureUserInPosition;
    private readonly Func<object?, int> furnitureDirection;
    private readonly MethodInfo getFurnitureController, hasItemTag;
    private readonly object[] chairTag, oreTag;
    private readonly int facingLeft;

    /// <summary>Draw humans with the skinned 3D models (<c>:3d models on|off</c>); sprites otherwise.</summary>
    internal bool ModelsEnabled { get; set; } = true;

    /// <summary>
    /// Draw non-human creatures as extruded solid limbs (<c>:3d creatures solid</c>). Off by default, so creatures
    /// are camera-facing billboard sprites (<c>:3d creatures billboard</c>).
    /// </summary>
    internal bool SolidCreatures { get; set; }

    /// <summary>
    /// Draw creatures that have a model in <c>Characters/Creatures/&lt;Species&gt;</c> with it (<c>:3d creatures models</c>);
    /// <c>:3d creatures sprites</c> returns them to the sprite path. Needs <see cref="ModelsEnabled"/>.
    /// </summary>
    internal bool CreatureModelsEnabled { get; set; } = true;

    internal EntitySprites(Assembly game)
    {
        gameAssembly = game;
        Type Get(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type sub = Get("Submarine"), entity = Get("Entity"), map = Get("MapEntity"), item = Get("Item"),
            character = Get("Character"), limb = Get("Limb"), physics = Get("PhysicsBody"), sprite = Get("Sprite"),
            wearable = Get("WearableSprite"), itemComponent = Get("Items.Components.ItemComponent");
        Type anim = AccessTools.Field(character, "AnimController").FieldType;
        Type itemController = Get("Items.Components.Controller");
        Type connection = Get("Items.Components.Connection");
        itemConnections = Bind<IEnumerable?>(item, "Connections");
        connectionRecipients = Bind<IEnumerable>(connection, "Recipients");
        connectionItem = Bind<object>(connection, "Item");
        connectionName = Bind<string>(connection, "Name");
        selectedSecondaryItem = Bind<object?>(character, "SelectedSecondaryItem");
        selectedPrimaryItem = Bind<object?>(character, "SelectedItem");
        furnitureUser = Bind<object?>(itemController, "User");
        furnitureUserInPosition = Bind<bool>(itemController, "UserInCorrectPosition");
        furnitureDirection = Bind<int>(itemController, "Direction");
        facingLeft = Convert.ToInt32(Enum.Parse(Get("Direction"), "Left"));
        getFurnitureController = item.GetMethods().Single(method => method.Name == "GetComponent" &&
            method.IsGenericMethodDefinition && method.GetParameters().Length == 0).MakeGenericMethod(itemController);
        Type identifier = Type.GetType("Barotrauma.Identifier, BarotraumaCore", throwOnError: true)!;
        hasItemTag = AccessTools.Method(item, "HasTag", [identifier]);
        chairTag = [Activator.CreateInstance(identifier, "chair")!];
        oreTag = [Activator.CreateInstance(identifier, "ore")!];
        Type prefab = AccessTools.Field(map, "Prefab").FieldType;
        Type parameters = AccessTools.Field(limb, "Params").FieldType;
        Type infoType = AccessTools.Property(character, "Info").PropertyType;
        Type head = AccessTools.Property(infoType, "Head").PropertyType;
        simulationTime = Bind<double>(Get("Timing"), "TotalTimeUnpaused");
        try { cursorWorld = Bind<Vector2>(character, "CursorWorldPosition"); }
        catch (MissingMemberException) { TestLog.Write("Custom rigs: Character.CursorWorldPosition not found; look bones follow only the local player's view."); }
        // Barotrauma 1.15 keeps the bubbles in a static SpeechBubbleManager list; earlier versions on Character.
        Type bubbleOwner = game.GetType("Barotrauma.SpeechBubbleManager") ?? character;
        Type? bubble = game.GetType("Barotrauma.SpeechBubble") ?? AccessTools.Inner(character, "SpeechBubble");
        Func<object?, T>? Optional<T>(Type type, string name)
        {
            try { return Bind<T>(type, name); }
            catch (MissingMemberException) { TestLog.Write($"Custom rigs: {type.Name}.{name} not found; state clips can't use it."); return null; }
        }
        inWater = Optional<bool>(character, "InWater");
        isDead = Optional<bool>(character, "IsDead");
        isUnconscious = Optional<bool>(character, "IsUnconscious");
        isRagdolled = Optional<bool>(character, "IsRagdolled");
        movingFast = Optional<bool>(anim, "IsMovingFast");
        walkPos = Optional<float>(anim, "WalkPos");
        targetMovement = Optional<Vector2>(anim, "TargetMovement");
        speechBubbleList = AccessTools.Field(bubbleOwner, "speechBubbles");
        bubbleSpeaker = bubble is null ? null : AccessTools.Field(bubble, "Character") ?? AccessTools.Field(bubble, "Entity");
        if (speechBubbleList is not { IsStatic: true } || bubbleSpeaker is null)
        {
            speechBubbleList = null;
            TestLog.Write("Custom rigs: speech bubbles not found; talk bones stay still.");
        }
        if (CharacterModels.BoneSpringFixtureEnabled)
        {
            simulationBodyRotation = Bind<float>(physics, "Rotation");
        }

        owner = Bind<object?>(entity, "Submarine");
        entityRemoved = Bind<bool>(entity, "Removed");
        entityDraw = Bind<Vector2>(entity, "DrawPosition");
        subDraw = Bind<Vector2>(sub, "DrawPosition");
        subHidden = Bind<Vector2>(sub, "HiddenSubPosition");
        items = Bind<IEnumerable>(item, "ItemList");
        parentInventory = Bind<object?>(item, "ParentInventory");
        containedItems = AccessTools.Property(item, "ContainedItems") is not null ? Bind<IEnumerable?>(item, "ContainedItems") : null;
        itemHidden = Bind<bool>(item, "IsHidden");
        itemVisible = Bind<bool>(item, "Visible");
        itemSprite = Bind<object?>(item, "Sprite");
        itemRect = Bind<Rectangle>(map, "Rect");
        itemPrefab = Bind<object?>(map, "Prefab");
        prefabIdentifier = Bind<object>(prefab, "Identifier");
        prefabId = PrefabIdOf;
        itemBody = Bind<object?>(item, "body");
        PropertyInfo bodyType = AccessTools.Property(item, "BodyType");
        itemBodyType = Bind<int>(item, bodyType.Name);
        staticBodyType = Convert.ToInt32(Enum.Parse(bodyType.PropertyType, "Static"));
        itemScale = Bind<float>(item, "Scale");
        itemCondition = Bind<float>(item, "Condition");
        itemMaxCondition = Bind<float>(item, "MaxCondition");
        itemRotation = Bind<float>(map, "RotationRad");
        itemDepth = Bind<float>(map, "SpriteDepth");
        itemNonInteractable = Bind<bool>(item, "NonInteractable");
        itemEffects = Bind<SpriteEffects>(item, "SpriteEffects");
        itemColor = Bind<Color>(item, "SpriteColor");
        characters = Bind<IEnumerable>(character, "CharacterList");
        controlled = Bind<object?>(character, "Controlled");
        charEnabled = Bind<bool>(character, "Enabled");
        invisibleTime = Bind<float>(character, "InvisibleTimer");
        controller = Bind<object?>(character, "AnimController");
        isClimbing = Bind<bool>(anim, "IsClimbing");
        animationDir = Bind<float>(anim, "Dir");
        characterInfo = Bind<object?>(character, "Info");
        characterHead = Bind<object?>(infoType, "Head");
        skinColor = Bind<Color>(head, "SkinColor");
        hairColor = Bind<Color>(head, "HairColor");
        facialHairColor = Bind<Color>(head, "FacialHairColor");
        headSheetIndex = Bind<Vector2>(head, "SheetIndex");
        limbs = Bind<IEnumerable>(anim, "Limbs");
        limbBody = Bind<object?>(limb, "body");
        limbSprite = Bind<object?>(limb, "ActiveSprite");
        limbParams = Bind<object?>(limb, "Params");
        limbType = Bind<object?>(limb, "type");
        limbTypeValue = Bind<int>(limb, "type");
        Type limbTypeEnum = AccessTools.Field(limb, "type").FieldType;
        foreach (object value in Enum.GetValues(limbTypeEnum)) { limbTypeNames[Convert.ToInt32(value)] = value.ToString() ?? ""; }
        headType = Enum.Parse(AccessTools.Field(limb, "type").FieldType, "Head");
        mirrorX = Bind<bool>(parameters, "MirrorHorizontally");
        mirrorY = Bind<bool>(parameters, "MirrorVertically");
        limbHidden = Bind<bool>(limb, "Hidden");
        limbRemoved = Bind<bool>(limb, "Removed");
        limbSevered = Bind<bool>(limb, "IsSevered");
        // Barotrauma 1.15: a prosthetic hides the limbs it replaces and is drawn as a wearable on them.
        // 1.15.38 renamed HiddenByProsthesis to ReplacedByProsthesis; read whichever this game build has.
        string? prosthesisField = new[] { "ReplacedByProsthesis", "HiddenByProsthesis" }.FirstOrDefault(n => AccessTools.Field(limb, n) is not null);
        limbProsthesis = prosthesisField is not null ? Bind<bool>(limb, prosthesisField) : _ => false;
        limbSeveredTime = Bind<float>(limb, "severedFadeOutTimer");
        limbSeveredLimit = Bind<float>(limb, "SeveredFadeOutTime");
        limbScale = Bind<float>(limb, "Scale");
        limbTextureScale = Bind<float>(limb, "TextureScale");
        limbAlpha = Bind<float>(limb, "Alpha");
        bodyDraw = Bind<Vector2>(physics, "DrawPosition");
        bodyRotation = Bind<float>(physics, "DrawRotation");
        bodyDir = Bind<float>(physics, "Dir");
        bodyEnabled = Bind<bool>(physics, "Enabled");
        worn = Bind<IEnumerable>(limb, "WearingItems");
        attachments = Bind<IEnumerable>(limb, "OtherWearables");
        held = Bind<IEnumerable>(character, "HeldItems");
        wearableSprite = Bind<object?>(wearable, "Sprite");
        wearableComponent = Bind<object?>(wearable, "WearableComponent");
        wearableItem = Bind<object?>(itemComponent, "Item");
        wearableScale = Bind<float>(wearable, "Scale");
        wearableRotation = Bind<float>(wearable, "Rotation");
        wearableInheritScale = Bind<bool>(wearable, "InheritScale");
        wearableIgnoreLimbScale = Bind<bool>(wearable, "IgnoreLimbScale");
        wearableIgnoreTextureScale = Bind<bool>(wearable, "IgnoreTextureScale");
        wearableIgnoreRagdollScale = Bind<bool>(wearable, "IgnoreRagdollScale");
        wearableInheritDepth = Bind<bool>(wearable, "InheritLimbDepth");
        wearableRelativeDepth = Bind<float>(wearable, "RelativeDepth");
        wearableDepthLimb = Bind<int>(wearable, "DepthLimb");
        noLimb = Convert.ToInt32(Enum.Parse(AccessTools.Field(limb, "type").FieldType, "None"));
        entityId = Bind<ushort>(entity, "ID");
        characterDepthOffset = AccessTools.Method(gameAssembly.GetType("Barotrauma.Ragdoll", throwOnError: true)!, "GetDepthOffset");
        wearableActive = Bind<bool>(wearable, "IsActive");
        wearableHidesOthers = Bind<bool>(wearable, "HideOtherWearables");
        wearableHideable = Bind<bool>(wearable, "CanBeHiddenByOtherWearables");
        wearableHiddenTypes = Bind<IEnumerable>(wearable, "HideWearablesOfType");
        limbHairWithHat = Bind<object?>(limb, "HairWithHatSprite");
        wearableInheritOrigin = Bind<bool>(wearable, "InheritOrigin");
        wearableInheritSource = Bind<bool>(wearable, "InheritSourceRect");
        wearableSheetIndex = Bind<Point?>(wearable, "SheetIndex");
        Type kind = AccessTools.Property(wearable, "Type").PropertyType;
        wearableType = Bind<int>(wearable, "Type");
        hairType = Convert.ToInt32(Enum.Parse(kind, "Hair"));
        beardType = Convert.ToInt32(Enum.Parse(kind, "Beard"));
        moustacheType = Convert.ToInt32(Enum.Parse(kind, "Moustache"));
        foreach (object value in Enum.GetValues(kind)) { wearableTypeNames[Convert.ToInt32(value)] = value.ToString()!; }
        wearableHideLimb = Bind<bool>(wearable, "HideLimb");
        isHuman = Bind<bool>(character, "IsHuman");
        isFemale = Bind<bool>(character, "IsFemale");
        limbParamsScale = Bind<float>(parameters, "Scale");
        limbId = Bind<int>(parameters, "ID");
        speciesName = Bind<object?>(character, "SpeciesName");
        spriteTexture = Bind<Texture2D?>(sprite, "Texture");
        sourceRect = Bind<Rectangle>(sprite, "SourceRect");
        spriteOrigin = Bind<Vector2>(sprite, "Origin");
        spriteDepth = Bind<float>(sprite, "Depth");
        spriteEffects = Bind<SpriteEffects>(sprite, "effects");
        try
        {
            // Optional: without it every texture counts as the game's own and the baked models are always used.
            Type contentPath = AccessTools.Property(sprite, "FilePath").PropertyType;
            spritePath = Bind<object?>(sprite, "FilePath");
            contentPathValue = Bind<string?>(contentPath, "Value");
        }
        catch (Exception error) { TestLog.Write($"Sprite file paths unavailable; modded character textures use the 3D models. {error.GetBaseException().Message}"); }
        displayUnits = (float)AccessTools.Field(Get("Physics"), "DisplayToSimRation").GetRawConstantValue()!;

        // The stock item draw and sprite-state update, called directly so every layer and animation matches 2D.
        // Draw(SpriteBatch, editing, back, Color? overrideColor, float? depth, ...): game updates append optional
        // arguments (1.15 added another float?), so take the longest overload with that prefix and pass the rest
        // their defaults.
        MethodInfo draw = AccessTools.GetDeclaredMethods(item)
                .Where(method => method.Name == "Draw" && !method.IsStatic && method.GetParameters() is { Length: >= 3 } p &&
                    p[0].ParameterType == typeof(SpriteBatch) && p[1].ParameterType == typeof(bool) && p[2].ParameterType == typeof(bool))
                .OrderByDescending(method => method.GetParameters().Length)
                .FirstOrDefault()
            ?? throw new MissingMethodException(item.FullName, "Draw(SpriteBatch, bool, bool, ...)");
        var instance = Expression.Parameter(typeof(object), "item");
        var target = Expression.Parameter(typeof(SpriteBatch), "batch");
        var back = Expression.Parameter(typeof(bool), "back");
        var drawArguments = new List<Expression> { target, Expression.Constant(false), back };
        foreach (ParameterInfo extra in draw.GetParameters().Skip(3))
        {
            drawArguments.Add(Expression.Constant(extra.HasDefaultValue && extra.DefaultValue is not DBNull ? extra.DefaultValue
                : extra.ParameterType.IsValueType ? Activator.CreateInstance(extra.ParameterType) : null, extra.ParameterType));
        }
        drawItem = Expression.Lambda<Action<object, SpriteBatch, bool>>(
            Expression.Call(Expression.Convert(instance, item), draw, drawArguments), instance, target, back).Compile();
        MethodInfo update = AccessTools.DeclaredMethod(item, "UpdateSpriteStates", [typeof(float)])
            ?? throw new MissingMethodException(item.FullName, "UpdateSpriteStates(float)");
        var delta = Expression.Parameter(typeof(float), "deltaTime");
        updateSpriteStates = Expression.Lambda<Action<object, float>>(
            Expression.Call(Expression.Convert(instance, item), update, delta), instance, delta).Compile();
        visibleEntities = Bind<IEnumerable?>(sub, "VisibleEntities");
        SpriteRecorder.Install();
    }

    private bool InScene(object? sub, object submarine) =>
        sub is not null && (Layout?.Origins.ContainsKey(sub) ?? ReferenceEquals(sub, submarine));

    internal void Draw(GraphicsDevice graphics, AlphaTestEffect effect, DualTextureEffect lit, object submarine,
        Vector3 camera, float deltaTime, Vector2? viewHalfSize, bool fixturesOnly = false, bool nearbyCharacters = false)
    {
        long drawStartBytes = GC.GetAllocatedBytesForCurrentThread();
        batch.Clear();
        layering = false;
        spriteSolid = null;
        wallProps.Clear();
        oreBillboards.Clear();
        props.Clear();
        pickSurfaces.Clear();
        wireSurfaces.Clear();
        characterSurfaces.Clear();
        fixedCount = movingCount = characterCount = limbCount = localLimbCount = wornCount = heldCount = 0;
        modelledLooseItems = solidCreatureLimbs = solidSprites = 0;
        recordedItems = recordedLayers = fallbackItems = animatedHere = modelledProps = 0;
        centred.Clear();
        centred.AddRange(centredNext);
        centredNext.Clear();
        SpriteRecorder.Unsupported = 0;
        BeginRecordFrame();
        models?.Clear();
        CollectSpeakers();
        // The cut-out effect already carries this ship's view (offset for nearby interiors).
        BoundingFrustum? frustum = ViewCull.For(effect.View, effect.Projection);
        if (models is not null)
        {
            models.Frustum = frustum;
            models.Lighting = batch.Lighting;
            models.LodCamera = (effect.View, effect.Projection, graphics.Viewport.Height);
        }
        if (Props is not null) { Props.Frustum = frustum; }
        BeginHeldFrame();
        LocalMachineYaw = null;
        recorder ??= new SpriteBatch(graphics);
        if (plants is null && !plantsFailed)
        {
            // Reflection on the stock Planter/Growable; a game update that renames them leaves the flat stock plants.
            try { plants = new PlantMesh(graphics, gameAssembly); }
            catch (Exception exception) when (exception is MissingMemberException or TypeLoadException or ArgumentException or InvalidOperationException)
            {
                plantsFailed = true;
                TestLog.Write($"Plant meshes off: {exception.Message}");
            }
        }
        if (plants is not null && flora is null && !floraFailed)
        {
            // Reflection on the stock BallastFloraBehavior; a renamed member leaves ballast flora undrawn in 3D.
            try { flora = new BallastFloraMesh(plants, gameAssembly); }
            catch (Exception exception) when (exception is MissingMemberException or TypeLoadException or ArgumentException or InvalidOperationException)
            {
                floraFailed = true;
                TestLog.Write($"Ballast flora meshes off: {exception.Message}");
            }
        }
        if (!fixturesOnly && !borrowedModels && ModelsEnabled && models is null && modelsMissing is null)
        {
            if (CharacterModels.FindRoot() is { } root)
            {
                models = new CharacterModels(graphics, root);
                itemModels = new ItemModels(graphics);
                TestLog.Write($"Character models from {root}.");
            }
            else
            {
                modelsMissing = "ModFiles/Models/Characters not found; set BAROTRAUMA3D_MODELS.";
                TestLog.Write(modelsMissing);
            }
        }
        // Vanilla advances decorative-sprite animation only for entities its 2D camera can see.
        visibleToVanilla.Clear();
        IEnumerable? visible = visibleEntities(null);
        bool vanillaCulls = visible is not null;
        if (visible is not null) { foreach (object entry in visible) { visibleToVanilla.Add(entry); } }
        float step = Math.Clamp(deltaTime, 0f, 0.1f);
        Vector2 worldOrigin = subDraw(submarine) + subHidden(submarine);
        // A delegate made once per frame: as a local function, every call that passed it on (once per wire, prop and
        // recorded item) allocated a new delegate.
        Func<Vector2, Vector2> Local = world => (world - worldOrigin) / displayUnits;
        if (!fixturesOnly)
        {
            SceneFrame.WorldOrigin = worldOrigin;
            SceneFrame.DisplayUnits = displayUnits;
            SceneFrame.Known = true;
        }
        float itemRange = RenderSettings.ItemRenderDistance;
        Vector2 halfSize = viewHalfSize ?? new Vector2(itemRange, itemRange * 0.5f);
        bool Nearby(Vector2 loc) => MathF.Abs(loc.X - camera.X) <= halfSize.X && MathF.Abs(loc.Y - camera.Y) <= halfSize.Y;
        // Characters and creatures stay drawn out to the character render distance, not just the item box.
        // Dry rooms have no fog, so the old fog-based 55 m let crew pop out at the far end of long subs.
        float characterRange = viewHalfSize is null ? RenderSettings.CharacterRenderDistance
            : MathF.Max(RenderSettings.CharacterRenderDistance, UnderwaterLook.PeriscopeViewDistance);
        bool CharacterNearby(Vector2 loc) =>
            Nearby(loc) || Vector3.DistanceSquared(camera, new Vector3(loc, 0f)) <= characterRange * characterRange;
        void Animate(object item)
        {
            if (!vanillaCulls || visibleToVanilla.Contains(item)) { return; }
            updateSpriteStates(item, step);
            animatedHere++;
        }

        if (!ReferenceEquals(decorLayout, Layout)) { BuildDecor(Local, submarine); }
        TextureAudit? audit = TextureAudit.Drawing3D;
        bool fullAudit = audit is not null && !fixturesOnly && Layout is not null;
        void AuditItem(object item)
        {
            int unsupported = SpriteRecorder.Unsupported;
            if (Record(item, stockBothPasses: true) is { } stockDraws)
            {
                foreach (RecordedDraw draw in stockDraws) { audit!.Stock(item, draw); }
            }
            audit!.UnsupportedStockDraws += SpriteRecorder.Unsupported - unsupported;
        }
        if (fullAudit) { AuditStockStructures(audit!, submarine); }
        FrameProfile.Add("  sprites: frame setup", 0, GC.GetAllocatedBytesForCurrentThread() - drawStartBytes);
        long scanStart = System.Diagnostics.Stopwatch.GetTimestamp(), scanBytes = GC.GetAllocatedBytesForCurrentThread();
        long animateBytes = 0, propBytes = 0, spriteBytes = 0, contentsBytes = 0;
        int scannedItems = 0;
        // Profile split: ticks spent on items that pass every filter (their sprites, props and models).
        long workTicks = 0, workStart = 0, animateTicks = 0, propTicks = 0, spriteTicks = 0, contentsTicks = 0;
        int contentsCount = 0, workCount = 0;
        bool working = false;
        void EndWork()
        {
            if (working) { workTicks += System.Diagnostics.Stopwatch.GetTimestamp() - workStart; working = false; }
        }
        foreach (object item in items(null))
        {
            EndWork();
            scannedItems++;
            // The focused item's sprites and loose models pick up the hover glow (see ShipLighting.Focus).
            batch.Lighting?.Focus(item);
            // Before the filters below: a placed wire's body is disabled, and one being laid is in an inventory.
            if (IsWire(item)) { AddWireSurface(item, submarine, Local); }
            if (entityRemoved(item) || parentInventory(item) is not null || itemHidden(item) || !itemVisible(item))
            {
                continue;
            }
            object? itemSubmarine = owner(item);
            if (itemSubmarine is null)
            {
                if (fixturesOnly) { continue; }
                Vector2 location = Local(entityDraw(item));
                Vector3 orePivot = new(location, 0f);
                if (Vector3.DistanceSquared(camera, orePivot) > UnderwaterLook.ViewDistance * UnderwaterLook.ViewDistance) { continue; }
                if (hasItemTag.Invoke(item, oreTag) is not true)
                {
                    // Loose items dropped in open water (no submarine) sink and drift like any other loose item:
                    // draw them through the loose path below. Static level items stay with their own renderers.
                    if (itemBody(item) is { } looseBody && itemBodyType(item) != staticBodyType && bodyEnabled(looseBody))
                    {
                        goto OpenWaterLoose;
                    }
                    continue;
                }

                // Generated deposits and loose ore share the stock XY position and the cave's Z = 0 plane.
                // The stock draw supplies the attached deposit sprite until mining changes it to the loose sprite.
                if (fullAudit) { AuditItem(item); }
                Animate(item);
                if (audit is not null) { audit.Entity = item; }
                AddOreBillboard(item, location, orePivot, camera, Local);
                continue;
            }
            if (!InScene(itemSubmarine, submarine)) { continue; }
            OpenWaterLoose:
            if (fullAudit) { AuditItem(item); }
            if (IsGeometryItem(item) || Ship?.HasWallDoorModel(item) == true) { continue; }
            Vector2 loc = Local(entityDraw(item));
            bool nearby = Nearby(loc);
            if (!nearby && !fullAudit) { continue; }
            if (audit is not null) { audit.Entity = item; }

            object? body = itemBody(item);
            bool fixedPlane = body is null || itemBodyType(item) == staticBodyType;
            if (!fixedPlane && (fixturesOnly || !bodyEnabled(body))) { continue; }
            // Static items are rejected here, before their stock draws are recorded, when everything they can draw
            // is out of view or behind closed rooms. Skipping also skips their animation and picking, as vanilla
            // does for items off screen. Wires run far from their position and are always processed.
            if (fixedPlane && !fullAudit && frustum is not null && !IsWire(item) &&
                !ViewCull.Visible(frustum, StaticItemBounds(item, loc), ViewCull.Kind.Item, StaticCell(loc)))
            {
                continue;
            }
            workStart = System.Diagnostics.Stopwatch.GetTimestamp();
            working = true;
            workCount++;
            Vector3 pivot = new(loc.X, loc.Y, fixedPlane ? -(ShipInterior.HalfDepth - 0.12f) + (0.5f - itemDepth(item)) * 0.12f : 0f);
            (Vector3 right, Vector3 toward) = fixedPlane ? (Vector3.UnitX, Vector3.UnitZ) : FaceCamera(camera, pivot);
            float angle = fixedPlane ? -itemRotation(item) : bodyRotation(body);
            if (nearby)
            {
                long animateStart = System.Diagnostics.Stopwatch.GetTimestamp(), animateAlloc = GC.GetAllocatedBytesForCurrentThread();
                Animate(item);
                animateTicks += System.Diagnostics.Stopwatch.GetTimestamp() - animateStart;
                animateBytes += GC.GetAllocatedBytesForCurrentThread() - animateAlloc;
            }
            string? identifier = itemPrefab(item) is { } prefab ? prefabId(prefab).ToString() : null;
            bool invisibleMount = fixedPlane && itemColor(item).A == 0;
            if (fixedPlane && identifier == "op_statue" &&
                Layout?.Walls.FrontMount(owner(item), loc, ShipInterior.HalfDepth + pivot.Z) is float statuePlane)
            {
                // The bust shares the room-facing side of its pedestal with the benches.
                pivot.Z = statuePlane;
                if (AddFurnitureTopSprites(item, camera, Local, statue: true) ||
                    AddRecorded(item, loc, pivot, -Vector3.UnitX, -Vector3.UnitZ, Local, fixedPlane) ||
                    AddItem(item, pivot, -Vector3.UnitX, -angle, fixedPlane))
                {
                    fixedCount++;
                }
                continue;
            }
            if (itemNonInteractable(item) &&
                (identifier is "rum" or "beerbottle1" or "beerbottle2" || invisibleMount && identifier == "weaponholder") &&
                AddFurnitureTopSprites(item, camera, Local, statue: false))
            {
                fixedCount++;
                continue;
            }
            bool isButton = fixedPlane && string.Equals(identifier, "button", StringComparison.OrdinalIgnoreCase);
            // Wires lie flat on the wall like in 2D; they never take a pick from what they run across.
            bool isWire = identifier?.EndsWith("wire", StringComparison.OrdinalIgnoreCase) == true;
            bool backgroundFurniture = fixedPlane && IsBackgroundFurniture(item, loc);
            if (backgroundFurniture) { pivot.Z = -ShipInterior.HalfDepth + WallDecorLift(itemDepth(item)); }
            var doorMount = isButton ? WiredDoorButtonMount(item, loc) : null;
            if (doorMount is { } mount)
            {
                pivot = mount.Position;
                right = -mount.Side * Vector3.UnitZ;
                toward = mount.Side * Vector3.UnitX;
            }
            long propStart = System.Diagnostics.Stopwatch.GetTimestamp(), propAlloc = GC.GetAllocatedBytesForCurrentThread();
            bool contents = false, frontWall = false;
            float? contentsDepth = null;
            bool asProp = fixedPlane && !backgroundFurniture && !invisibleMount && !isWire && AddProp(item, loc, Local, submarine, doorMount,
                out contents, out frontWall, out contentsDepth);
            propTicks += System.Diagnostics.Stopwatch.GetTimestamp() - propStart;
            propBytes += GC.GetAllocatedBytesForCurrentThread() - propAlloc;
            if (asProp)
            {
                // The rack's own layers come from the first recorded texture; the shells, tanks and crates in it don't.
                // On the front wall the layout turns half a turn with the model, so the contents stay in its shelves.
                if (contents)
                {
                    long contentsStart = System.Diagnostics.Stopwatch.GetTimestamp(), contentsAlloc = GC.GetAllocatedBytesForCurrentThread();
                    pivot.Z = contentsDepth ?? (frontWall ? -pivot.Z : pivot.Z);
                    AddRecorded(item, loc, pivot, frontWall ? -right : right, frontWall ? -toward : toward,
                        Local, fixedPlane, skipOwnTexture: true,
                        solidAmmo: PieceName(item) is { } rack && SolidAmmoContents.Contains(rack));
                    contentsTicks += System.Diagnostics.Stopwatch.GetTimestamp() - contentsStart;
                    contentsBytes += GC.GetAllocatedBytesForCurrentThread() - contentsAlloc;
                    contentsCount++;
                }
                fixedCount++;
                continue;
            }
            int firstPick = pickSurfaces.Count;
            long spriteStart = System.Diagnostics.Stopwatch.GetTimestamp(), spriteAlloc = GC.GetAllocatedBytesForCurrentThread();
            // A hidden item the player can still use (the outpost's loose vent: spawned transparent, in front of the ship
            // vent it covers) is clicked through the prop under it, as in 2D. Its pick stands just in front of that prop.
            bool hiddenPick = invisibleMount && !isWire && !itemNonInteractable(item);
            if (hiddenPick) { WallLift(item, submarine, Local); } // builds the back-wall prop list LiftOver reads
            bool added = (!fixedPlane && AddLooseModel(item, body!, pivot, right, angle)) ||
                AddRecorded(item, loc, pivot, right, toward, Local, fixedPlane,
                    pickable: !backgroundFurniture && (!invisibleMount || hiddenPick) && !isWire,
                    wallDecor: backgroundFurniture, hiddenPick: hiddenPick) ||
                AddItem(item, pivot, right, angle, fixedPlane, pickable: !backgroundFurniture, hiddenPick: hiddenPick);
            spriteTicks += System.Diagnostics.Stopwatch.GetTimestamp() - spriteStart;
            spriteBytes += GC.GetAllocatedBytesForCurrentThread() - spriteAlloc;
            if (added)
            {
                if (isButton && pickSurfaces.Count > firstPick)
                {
                    pickSurfaces[firstPick] = pickSurfaces[firstPick] with { IsButton = true };
                }
                if (fixedPlane) { fixedCount++; }
                else { movingCount++; }
            }
        }
        EndWork();
        ViewCull.NoteScene(System.Diagnostics.Stopwatch.GetTimestamp() - scanStart, scannedItems);
        double scanMs = System.Diagnostics.Stopwatch.GetElapsedTime(scanStart).TotalMilliseconds;
        double workMs = workTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        long scanAllocated = GC.GetAllocatedBytesForCurrentThread() - scanBytes;
        FrameProfile.Add("  sprites: item scan and queue", scanMs, scanAllocated);
        FrameProfile.Add("    items: allocated outside the visible-item work", 0, scanAllocated - animateBytes - propBytes - spriteBytes - contentsBytes);
        FrameProfile.Add("    items: filtering all items", scanMs - workMs);
        FrameProfile.Add("    items: drawing the visible ones", workMs);
        double TicksMs(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        FrameProfile.Add("      visible: sprite animation", TicksMs(animateTicks), animateBytes);
        FrameProfile.Add("      visible: 3D props (AddProp)", TicksMs(propTicks), propBytes);
        FrameProfile.Add("      visible: sprites and loose models", TicksMs(spriteTicks), spriteBytes);
        FrameProfile.Add("      visible: rack and shelf contents", TicksMs(contentsTicks), contentsBytes);
        FrameProfile.Add("      count: visible items", workCount);
        FrameProfile.Add("      count: racks with contents", contentsCount);
        AddWireDebug(Local);
        batch.Lighting?.Focus(null);

        if (audit is not null) { audit.Entity = null; }
        using (FrameProfile.Time("  sprites: wall decor and flora"))
        {
            AddDecor(loc => fullAudit || Nearby(loc));
            // Ballast flora grows on the hull's back wall, like the wires.
            flora?.Add(sub => InScene(sub, submarine), Local, Nearby, WallPropWrap, displayUnits, quad => batch.Add(quad));
        }
        if (fullAudit) { audit!.CompleteStockInventory(); }

        if (fixturesOnly && !nearbyCharacters)
        {
            DrawBatches();
            return;
        }

        object? player = PlayerView?.Actor ?? controlled(null);
        // A nearby interior: only the people aboard it. The main view draws the player and everyone in open water,
        // and keeps the full-physics range centred on the real camera.
        bool aboardOnly = fixturesOnly;
        if (!aboardOnly) { FarCharacterPhysics.Note(worldOrigin + new Vector2(camera.X, camera.Y) * displayUnits, displayUnits); }
        // The per-character debug report (:3d characters) is rebuilt every 30th frame, not every frame: formatting it
        // was most of this pass's garbage.
        bool reportCharacters = ++characterReportFrame % 30 == 1;
        if (reportCharacters) { characterReport.Clear(); }
        // Loose items and fixtures share the model renderer; only gate the character model paths here.
        bool forceAllSprites = RenderSettings.Force2DCharacters;
        bool useCharacterModels = !forceAllSprites && ModelsEnabled && models is not null;
        bool gearFallback = useCharacterModels && RenderSettings.Fallback2DForUnsupportedGear;
        long characterStart = System.Diagnostics.Stopwatch.GetTimestamp(), characterBytes = GC.GetAllocatedBytesForCurrentThread();
        foreach (object character in characters(null))
        {
            bool isPlayer = ReferenceEquals(player, character);
            if (aboardOnly && (isPlayer || owner(character) is not { } aboard || !InScene(aboard, submarine))) { continue; }
            bool hidePlayerHead = isPlayer && (PlayerView?.HideHead ?? true);
            string reportName = reportCharacters ? speciesName(character)?.ToString() ?? "?" : "";
            if (entityRemoved(character) || !charEnabled(character) ||
                (!isPlayer && invisibleTime(character) > 0f) || controller(character) is not { } animation)
            {
                if (reportCharacters) characterReport.Add($"{reportName}: skipped ({(entityRemoved(character) ? "removed" : !charEnabled(character) ? "disabled by the game" : !isPlayer && invisibleTime(character) > 0f ? FormattableString.Invariant($"InvisibleTimer {invisibleTime(character):F2} s") : "no animation controller")})");
                continue;
            }
            bool human = isHuman(character);
            object? characterSub = owner(character);
            // Skip only characters aboard a sub this scene doesn't draw. Anyone out in the water (no sub) is drawn,
            // humans included, so other players swimming outside the hull stay visible.
            if (!isPlayer && characterSub is not null && !InScene(characterSub, submarine))
            {
                if (reportCharacters) characterReport.Add($"{reportName}: skipped (not in this scene's submarine)");
                continue;
            }
            PlayerViewState? playerView = isPlayer ? PlayerView : null;
            var seat = !isPlayer && human ? GetFurniturePose(character, submarine, modelledOnly: true) : null;
            var bunk = playerView?.Bunk ?? seat?.Bunk;
            float poseScale = bunk?.Scale ?? 1f;
            Vector2 ladderOffset = new(playerView?.LadderCenterOffset ?? 0f, 0f);
            Vector2 CharacterLocal(Vector2 world)
            {
                Vector2 point = Local(world) + ladderOffset;
                return bunk?.Map(point) ?? point;
            }
            Vector2 centre = CharacterLocal(entityDraw(character));
            float metres = Vector3.Distance(camera, new Vector3(centre, 0f));
            if (!CharacterNearby(centre))
            {
                if (reportCharacters) characterReport.Add(FormattableString.Invariant($"{reportName}{(isPlayer ? " (player)" : "")} at ({centre.X:F1}, {centre.Y:F1}), {metres:F1} m: skipped (past the character render distance)"));
                continue;
            }
            if (reportCharacters) characterReport.Add(FormattableString.Invariant($"{reportName}{(isPlayer ? " (player)" : "")} at ({centre.X:F1}, {centre.Y:F1}), {metres:F1} m: queued"));
            bool female = isFemale(character);
            // The first-person body can stay 3D while everyone, or this character, is drawn in 2D.
            bool own3D = isPlayer && PlayerView?.HideHead == true && RenderSettings.FirstPerson3DBody && ModelsEnabled && models is not null;
            bool modelled = (useCharacterModels || own3D) && human && models!.HasBody(female) && VanillaLimbs(animation);
            string? species = human ? null : speciesName(character)?.ToString();
            // Creatures with a 3D model: every limb the model has is skinned from its ragdoll body; the rest keep sprites.
            bool creatureModelled = useCharacterModels && CreatureModelsEnabled && species is not null &&
                models!.HasCreature(species);
            bool solidCreature = useCharacterModels && SolidCreatures && !human && !creatureModelled;
            object? head = characterInfo(character) is { } info ? characterHead(info) : null;
            own3D &= modelled;
            bool forceSprites = forceAllSprites && !own3D;
            flatHeldItems = own3D && forceAllSprites && !RenderSettings.FirstPerson3DItems;
            if (gearFallback && (modelled || creatureModelled || solidCreature) &&
                UnsupportedGear(character, animation, head, human, female, modelled, centre, CharacterLocal, poseScale) is { } unsupported)
            {
                if (own3D) { flatHeldItems = !RenderSettings.FirstPerson3DItems; }
                else
                {
                    forceSprites = true;
                    modelled = creatureModelled = solidCreature = false;
                }
                if (reportCharacters) { characterReport[^1] += $", sprite fallback for {unsupported}{(own3D ? " (3D in first person)" : "")}"; }
            }
            // Every limb is a flat sprite: they are layered together once all are known (see FlushFlatLayers).
            bool flat = !modelled && !creatureModelled && !solidCreature;
            float? ladderX = (modelled || forceSprites && human) && !isPlayer && isClimbing(animation) && selectedSecondaryItem(character) is { } ladder
                ? Layout?.Traversal.FirstOrDefault(marker => marker.Ladder && ReferenceEquals(marker.Item, ladder))?.Bounds.MidX
                : null;
            // The local body follows the first-person camera's sideways (depth) offset, so it stays under the view.
            bool fixedFurniture = playerView?.FixedFurniture == true || seat?.Depth is not null;
            if (isPlayer && playerView is { FixedFurniture: false } && !isClimbing(animation))
            {
                LocalMachineYaw = UsedMachineYaw(character, submarine, playerView.Value.Head.X, playerView.Value.Head.Z);
            }
            // Another 3D player, as the optional server relay reports them: their real depth and body turn. Without the
            // relay (or once their updates stop) this is null and they stand at the centre like any NPC.
            RemoteView? remote = !isPlayer && human
                ? RemoteViews.Sample(character, animationDir(animation) < 0f ? MathF.PI : 0f, step) : null;
            // A seated NPC borrows the furniture depth. Leaving the seat restores normal placement automatically.
            // Someone operating a periscope stands at its depth; deselecting it restores the normal depth.
            float depth = seat?.Depth ?? (human ? OperatedStationDepth(character, submarine) : null) ?? remote?.Depth ??
                ((isPlayer && (modelled || forceSprites && playerView.HasValue) || playerView?.FixedBodyPose == true)
                ? playerView?.Head.Z ?? camera.Z : 0f);
            // Flat characters passing each other would share one plane; each keeps a lane a few centimetres apart.
            if (flat && !isPlayer && depth == 0f && !fixedFurniture) { depth = (entityId(character) % 11 - 5) * 0.0413f; }
            Vector3 anchor = new(centre.X, centre.Y, depth);
            Matrix ladderTurn = Matrix.Identity;
            if (ladderX is float rungX)
            {
                // Vanilla reaches for the rungs at the ladder's X. Map that plane to the rungs' 3D depth.
                depth = ShipInterior.LadderDepth;
                ladderTurn = CharacterModels.TurnTo(rungX, depth, animationDir(animation), ShipInterior.LadderYaw);
                anchor = Vector3.Transform(new Vector3(centre, depth), ladderTurn);
            }
            (Vector3 right, Vector3 toward) = fixedFurniture
                ? (Vector3.UnitX, Vector3.UnitZ) : FaceCamera(camera, anchor);
            // A billboard seen from the back of the room is mirrored, so the character still faces the way it does in the world.
            if (!fixedFurniture && !modelled && !hidePlayerHead && SeenFromBehind(character, right.X)) { right = -right; }
            if (solidCreature)
            {
                // One shared angle for all limbs reveals the sides while keeping the sprite profile readable.
                const float angle = MathF.PI / 12f;
                float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
                (right, toward) = (right * cos + toward * sin, toward * cos - right * sin);
            }
            // A 2D character's own options. The first-person body keeps facing its camera, which is inside it.
            spriteSolid = null;
            if (forceSprites && !hidePlayerHead)
            {
                if (RenderSettings.Characters2DFaceTravel && !fixedFurniture)
                {
                    Matrix turn = isClimbing(animation)
                        ? CharacterModels.TurnTo(centre.X, depth, animationDir(animation), ShipInterior.LadderYaw) : Matrix.Identity;
                    right = Vector3.TransformNormal(Vector3.UnitX, turn);
                    toward = Vector3.TransformNormal(Vector3.UnitZ, turn);
                    // The layers stack towards whichever side the camera is on, so clothes and hair stay on top from behind.
                    if (Vector3.Dot(camera - anchor, toward) < 0f) { toward = -toward; }
                }
                // Past this distance the thickness is a pixel or two, not worth its vertices.
                if (RenderSettings.Characters2DSolid && models is not null && metres < 20f &&
                    (frustum is null || frustum.Intersects(new BoundingSphere(anchor, human ? 2.5f : 12f))))
                {
                    spriteSolid = (toward, RenderSettings.Characters2DThickness / 100f);
                }
            }
            Color skin = head is not null ? skinColor(head) : Color.White;
            int before = limbCount;
            characterLimbs.Clear();
            Vector3? headAnchor = null;
            float top = float.NegativeInfinity;
            if (modelled)
            {
                request.Reset();
                request.Key = character;
                slung.Clear();
                request.Female = female;
                request.Skin = skin;
                request.HeadTile = head is not null ? headSheetIndex(head).ToPoint() : Point.Zero;
                request.HideHead = hidePlayerHead;
                bool ownView = isPlayer && PlayerView?.HideHead == true;
                request.HideBody = ownView && RenderSettings.FirstPersonHideBody;
                request.HideArms = ownView && RenderSettings.FirstPersonHideArms;
                request.Depth = depth;
                request.MetresPerPixel = 0f;
                request.Turn = ladderTurn;
                severedRequest.Reset();
            }
            if (creatureModelled)
            {
                creatureRequest.Reset();
                creatureRequest.Key = character;
                creatureRequest.Species = species!;
                creatureRequest.Depth = depth;
                creatureRequest.Turn = ladderTurn;
                creatureRequest.LookTarget = CursorLook(character, CharacterLocal, centre, depth, ladderTurn);
                creatureRequest.Talking = speakers.Contains(character);
                (creatureRequest.States, creatureRequest.Cycle) = RigStateOf(character, animation, false, false, false);
                if (CharacterModels.BoneSpringFixtureEnabled && models!.CreatureHasSpring(species!))
                {
                    Vector2 root = entityDraw(character);
                    if (characterSub is not null) { root -= subDraw(characterSub); }
                    long tick = (long)Math.Round(simulationTime(null) / VisualConstraints.BoneSpring.TickSeconds);
                    creatureRequest.SpringSample = (tick, root / displayUnits, characterSub);
                }
            }

            Vector3 Project(Vector2 loc, float layer) => ladderX.HasValue && !forceSprites
                ? Vector3.Transform(new Vector3(loc, depth), ladderTurn) + toward * layer
                : anchor + right * (loc.X - centre.X) + Vector3.Up * (loc.Y - centre.Y) + toward * layer;

            // The head limb and its centre, kept even when the first-person head isn't drawn: its helmet lamp still
            // turns with the look (RenderSettings.HeadFollowsLook).
            object? headLimb = null;
            Vector2 headCentre = default;
            layering = flat;
            flatLayers.Clear();
            foreach (object limb in limbs(animation))
            {
                bool isHead = Equals(limbType(limb), headType);
                if (isHead && modelled && !limbRemoved(limb) && limbBody(limb) is { } headBody)
                {
                    headLimb = limb;
                    headCentre = CharacterLocal(bodyDraw(headBody));
                }
                // A limb replaced by a prosthetic stays posed (the prosthetic is worn on it) but its own sprite or skin is hidden.
                bool prosthesis = limbProsthesis(limb);
                bool severed = limbSevered(limb);
                if (limbRemoved(limb) || limbHidden(limb) && !prosthesis || (hidePlayerHead && isHead) ||
                    limbBody(limb) is not { } body || !bodyEnabled(body))
                {
                    continue;
                }
                float opacity = limbAlpha(limb);
                if (severed) { opacity *= Math.Clamp(limbSeveredLimit(limb) - limbSeveredTime(limb), 0f, 1f); }
                if (opacity <= 0.08f || limbSprite(limb) is not { } sprite) { continue; }
                Rectangle parentRect = sourceRect(sprite);
                Point? headTile = isHead && head is not null ? headSheetIndex(head).ToPoint() : null;
                if (headTile is Point tile) { parentRect = AtlasTile(parentRect, tile); }
                if (Sprite(sprite, parentRect, clipToTexture: !human) is not RoomSprite art) { continue; }

                object? parameters = limbParams(limb);
                float direction = bodyDir(body);
                SpriteEffects flip = direction < 0f ^ mirrorX(parameters) ? SpriteEffects.FlipHorizontally : SpriteEffects.None;
                if (mirrorY(parameters)) { flip |= SpriteEffects.FlipVertically; }
                Vector2 loc = CharacterLocal(bodyDraw(body));
                float scale = limbScale(limb) * limbTextureScale(limb);
                float rotation = bodyRotation(body);
                Vector2 pivot = spriteOrigin(sprite);
                float gameDepth = spriteDepth(sprite);
                int wornStep = 0;
                float layer = flat ? 0f : (0.5f - gameDepth) * 0.09f;
                var equipped = worn(limb);
                var cosmetic = attachments(limb);
                // Account for source rectangles clipped at the edge of the atlas.
                Vector2 clippedPivot = pivot - new Vector2(
                    (flip & SpriteEffects.FlipHorizontally) != 0 ? parentRect.Right - art.Source.Right : art.Source.Left - parentRect.Left,
                    (flip & SpriteEffects.FlipVertically) != 0 ? parentRect.Bottom - art.Source.Bottom : art.Source.Top - parentRect.Top);
                var quad = new SpriteQuad(art, clippedPivot, new Vector2(scale * poseScale / displayUnits),
                    Project(loc, layer), right, rotation, flip, new Color(skin.R, skin.G, skin.B, (int)Math.Clamp(opacity * 255f, 0f, 255f)));
                if (!isPlayer && !severed)
                {
                    RaySurface surface = quad.Surface();
                    float limbTop = surface.Start.Y + MathF.Max(surface.Across.Y, 0f) + MathF.Max(surface.Up.Y, 0f);
                    characterLimbs.Add(surface);
                    top = MathF.Max(top, limbTop);
                    if (isHead) { headAnchor = new Vector3(quad.Pivot.X, limbTop, quad.Pivot.Z); }
                }
                if (creatureModelled && models!.CreatureHasLimb(species!, limbId(parameters)))
                {
                    creatureRequest.Limbs[limbId(parameters)] = new CreatureLimbPose
                    {
                        Valid = true, Position = loc, Rotation = rotation, Dir = direction, Severed = severed,
                        SimulationRotation = creatureRequest.SpringSample.HasValue ? simulationBodyRotation!(body) : 0f,
                    };
                    if (creatureRequest.MetresPerPixel <= 0f)
                    {
                        creatureRequest.MetresPerPixel = scale * poseScale / Math.Max(limbParamsScale(parameters), 0.01f) / displayUnits;
                    }
                    limbCount++;
                    continue;
                }
                // A severed limb (arms and legs can come off alive since 1.15) leaves the skinned body: posing its bone
                // where it fell would stretch the mesh to it. It is drawn by a second model holding only the severed
                // bones (see the end of this loop), so it lies on the floor in 3D with its sleeve or boot.
                if (modelled && severed && CharacterModels.Bone(LimbTypeName(limb)) is var severedBone and >= 0)
                {
                    severedRequest.Limbs[severedBone] = new LimbPose { Valid = true, Position = loc, Rotation = rotation, Dir = direction };
                    if (severedRequest.MetresPerPixel <= 0f)
                    {
                        // All severed bones share one depth: that of the first one, fixed when it came off.
                        severedRequest.Depth = severedDepths.GetValue(limb, _ => new System.Runtime.CompilerServices.StrongBox<float>(depth)).Value;
                        severedRequest.MetresPerPixel = scale * poseScale / Math.Max(limbParamsScale(parameters), 0.01f) / displayUnits;
                    }
                    limbCount++;
                    continue;
                }
                if (modelled && !severed)
                {
                    severedDepths.Remove(limb);
                    int bone = CharacterModels.Bone(LimbTypeName(limb));
                    if (bone >= 0)
                    {
                        request.Limbs[bone] = new LimbPose { Valid = true, Position = loc, Rotation = rotation, Dir = direction };
                        request.HiddenLimbs[bone] = prosthesis || HidesLimb(equipped) || HidesLimb(cosmetic);
                        request.ReplacedLimbs[bone] = prosthesis;
                        if (request.MetresPerPixel <= 0f || bone == 0)
                        {
                            request.MetresPerPixel = scale * poseScale / Math.Max(limbParamsScale(parameters), 0.01f) / displayUnits;
                        }
                    }
                    bool hiddenPart = CharacterModels.IsArm(bone) ? request.HideArms : request.HideBody;
                    // Wearables without a model keep their sprite so nothing disappears.
                    layer += 0.001f;
                    foreach (object wearable in cosmetic)
                    {
                        string type = wearableTypeNames.GetValueOrDefault(wearableType(wearable), "");
                        if ((wearableSheetIndex(wearable) ?? headTile) is Point sheet && models!.HasCosmetic(type, female, sheet) &&
                            VanillaArt(wearableSprite(wearable)))
                        {
                            request.Cosmetics.Add((type, sheet, WearableColor(wearable)));
                        }
                        else if (!hiddenPart) { AddWearable(wearable); }
                    }
                    foreach (object wearable in equipped)
                    {
                        string? id = WearableItemId(wearable);
                        if (id is not null && HasWearableModel(wearable, id, female))
                        {
                            if (!request.Items.Exists(entry => entry.Item == id)) { request.Items.Add((id, WearableColor(wearable))); }
                        }
                        else if (hiddenPart) { }
                        // Guns and the riot shield in the Bag slot: their held mesh on the back.
                        else if (bone == 0 && TrySling(wearable, loc, rotation, direction, limb, poseScale, WearableColor(wearable))) { }
                        else { AddWearable(wearable); }
                    }
                    limbCount++;
                    if (isPlayer) { localLimbCount++; }
                    continue;
                }
                if (!prosthesis && !HidesLimb(equipped) && !HidesLimb(cosmetic))
                {
                    if (!solidCreature || !AddCreatureLimb(quad, toward, scale)) { AddCharacterSprite(quad, gameDepth); }
                }
                if (!flat) { layer += 0.001f; }
                // As in Limb.Draw: gear that hides the others or the limb drops the hair and beard, and hats hide or shorten the hair.
                object? only = null;
                hiddenWearableTypes.Clear();
                foreach (object wearable in equipped)
                {
                    if (!wearableActive(wearable)) { continue; }
                    if (only is null && wearableHidesOthers(wearable)) { only = wearable; }
                    foreach (object type in wearableHiddenTypes(wearable)) { hiddenWearableTypes.Add(Convert.ToInt32(type)); }
                }
                if (only is null && !HidesLimb(equipped))
                {
                    foreach (object wearable in cosmetic)
                    {
                        if (!hiddenWearableTypes.Contains(wearableType(wearable))) { AddWearable(wearable); }
                        else if (wearableType(wearable) == hairType && limbHairWithHat(limb) is { } shortHair) { AddWearable(shortHair); }
                    }
                }
                foreach (object wearable in equipped)
                {
                    if (!wearableActive(wearable) ||
                        only is not null && !ReferenceEquals(only, wearable) && wearableHideable(wearable)) { continue; }
                    AddWearable(wearable);
                }
                limbCount++;
                if (isPlayer) { localLimbCount++; }

                void AddWearable(object wearable)
                {
                    if (wearableSprite(wearable) is not { } extra) { return; }
                    if (WearableArt(wearable, extra, parentRect, headTile) is not RoomSprite wornArt) { return; }
                    float size = WearableSize(wearable, limb);
                    bool inherited = wearableInheritOrigin(wearable);
                    Vector2 origin = inherited ? pivot : spriteOrigin(extra);
                    if (!inherited && direction < 0f) { origin.X = wornArt.Source.Width - origin.X; }
                    Color color = WearableColor(wearable);
                    color.A = (byte)Math.Clamp(color.A * opacity, 0f, 255f);
                    if (!flat) { layer += 0.0015f; }
                    // As in Limb.CalculateDrawParameters: worn sprites step forward from their limb (or another they name).
                    float wornDepth = wearableInheritDepth(wearable)
                        ? DepthOfLimb(wearableDepthLimb(wearable), gameDepth) + wearableRelativeDepth(wearable) : spriteDepth(extra);
                    wornDepth -= ++wornStep * 0.000001f;
                    AddCharacterSprite(new SpriteQuad(wornArt, origin, new Vector2(size * poseScale / displayUnits),
                        Project(loc, layer), right, rotation + wearableRotation(wearable) * direction, flip, color), wornDepth);
                    wornCount++;
                }

                float DepthOfLimb(int type, float own)
                {
                    if (type == noLimb) { return own; }
                    foreach (object other in limbs(animation))
                    {
                        if (limbTypeValue(other) == type && limbSprite(other) is { } otherSprite) { return spriteDepth(otherSprite); }
                    }
                    return own;
                }
            }
            if (limbCount > before) { characterCount++; }
            int drawnBefore = models?.Characters ?? 0;
            if (modelled && request.MetresPerPixel > 0f)
            {
                // RenderSettings.HeadFollowsLook: the head's turn from the body towards the look, the look's elevation,
                // and the in-plane turn this pose gives the drawn ragdoll (undone by HeadLook in the 2D simulation).
                float lookYaw = 0f, lookTilt = 0f;
                float? lookPitch = null;
                if (playerView is { FixedFurniture: false } view && request.Limbs[0].Valid)
                {
                    lookTilt = SwimTiltAngle(view, request.Limbs[0]);
                    request.Turn = SwimTilt(view, request.Limbs[0]) *
                        CharacterModels.TurnTo(view.Head.X, request.Depth, request.Limbs[0].Dir, view.Yaw);
                    request.Turn.Translation += view.SwimBodyOffset;
                    (lookYaw, lookPitch) = (view.HeadYaw, view.HeadPitch);
                }
                else if (!isPlayer && seat is null && !ladderX.HasValue && request.Limbs[0].Valid &&
                    NpcMachineTurn(character, submarine, request.Limbs[0].Position.X, request.Depth, request.Limbs[0].Dir, step) is { } machineTurn)
                {
                    request.Turn = machineTurn;
                }
                else if (remote is { } other && seat is null && !ladderX.HasValue && request.Limbs[0].Valid)
                {
                    // Turned and tilted the way that player's own view turns their body (see the local branch above).
                    LimbPose torso = request.Limbs[0];
                    request.Turn = SwimTilt(other.SwimElevation, other.SwimBlend, torso.Position, torso) *
                        CharacterModels.TurnTo(torso.Position.X, request.Depth, torso.Dir, other.Yaw);
                    lookTilt = other.SwimBlend > 0f ? SwimTiltAngle(other.SwimElevation, other.SwimBlend, torso.Rotation, torso.Dir) : 0f;
                    (lookYaw, lookPitch) = (other.HeadYaw, other.HeadPitch);
                }
                if (headLimb is not null)
                {
                    if (lookPitch is float pitch) { HeadLook.Note(character, pitch, lookTilt); }
                    if (lookYaw != 0f)
                    {
                        // Side to side about the vertical through the head centre; the head bone, the hair and headgear
                        // skinned to it, and the helmet lamp (ItemLights.HeadTurns) all turn with it.
                        Vector3 pivot = Vector3.Transform(new Vector3(headCentre, request.Depth), request.Turn);
                        Matrix headTurn = Matrix.CreateTranslation(-pivot) * Matrix.CreateRotationY(-lookYaw) *
                            Matrix.CreateTranslation(pivot);
                        request.HeadTurn = headTurn;
                        headTurns[headLimb] = headTurn;
                    }
                }
                // Custom-rig drivers (docs/custom-rigs.md): the local player's eyes follow the view, others their cursor.
                request.LookTarget = playerView is { } lookView ? lookView.Eye + lookView.Forward * 8f
                    : CursorLook(character, CharacterLocal, centre, request.Depth, request.Turn);
                request.Talking = speakers.Contains(character) || isPlayer && CharacterModels.TestTalk;
                PoseHeld(character, isPlayer, centre, CharacterLocal, step);
                (request.States, request.Cycle) = RigStateOf(character, animation, request.HeldItems.Count > 0, request.Aiming, request.Using);
                if (isPlayer && VrIntegration.Active) { PoseVrHands(request); }
                PoseSlung();
                // The local player is never culled: its foreground arms and held item belong to the camera.
                request.Cullable = !isPlayer;
                bool added = models!.Add(request, batch.Lighting, camera);
                if (request.ReportPalms)
                {
                    static string Error(float? value) =>
                        value is float error ? FormattableString.Invariant($"{error * 1000f:F1} mm") : "no solve";
                    heldReport.Add($"local crate palm distance from target L {Error(request.PalmErrors[0])}, R {Error(request.PalmErrors[1])}");
                }
                if (reportCharacters) characterReport[^1] += FormattableString.Invariant(
                    $", model {(models.Characters > drawnBefore ? "drawn" : added ? "culled" : "failed")} ({limbCount - before} limbs)");
                // Lights on the body (a diving suit's helmet lamp) shine from the posed model, not the 2D ragdoll.
                posedBodies[character] = (request.Turn, request.Depth);
            }
            if (modelled && severedRequest.MetresPerPixel > 0f)
            {
                // Same body, clothes and skin as the character; only the severed bones are posed, so only their meshes draw.
                severedRequest.Female = request.Female;
                severedRequest.Skin = request.Skin;
                severedRequest.HeadTile = request.HeadTile;
                severedRequest.Turn = ladderTurn;
                severedRequest.Items.AddRange(request.Items);
                severedRequest.Cosmetics.AddRange(request.Cosmetics);
                models!.Add(severedRequest, batch.Lighting, camera);
            }
            if (human && !(modelled && request.MetresPerPixel > 0f))
            {
                if (reportCharacters) characterReport[^1] += FormattableString.Invariant($", no model (modelled {modelled}, {limbCount - before} limbs, scale {request.MetresPerPixel:F4})");
            }
            if (creatureModelled && creatureRequest.MetresPerPixel > 0f)
            {
                models!.AddCreature(creatureRequest, batch.Lighting);
            }
            if (characterLimbs.Count > 0)
            {
                Vector3 label = (headAnchor ?? new Vector3(anchor.X, top, anchor.Z)) + Vector3.Up * 0.1f;
                foreach (RaySurface surface in characterLimbs)
                {
                    characterSurfaces.Add(new CharacterSurface(character, surface, label));
                }
            }

            Color WearableColor(object wearable)
            {
                Color color = wearableComponent(wearable) is { } component && wearableItem(component) is { } gear
                    ? itemColor(gear) : Color.White;
                int type = wearableType(wearable);
                if (head is not null && type == hairType) { color = hairColor(head); }
                else if (head is not null && (type == beardType || type == moustacheType)) { color = facialHairColor(head); }
                return color;
            }

            heldDepthOffset = 0f;
            foreach (object item in held(character))
            {
                if (flat && heldDepthOffset == 0f) { heldDepthOffset = (float)characterDepthOffset.Invoke(animation, null)!; }
                if (posedItems.Contains(item) || VisibleHeldBody(item) is not { } body) { continue; }
                Vector2 loc = CharacterLocal(bodyDraw(body));
                if (Vector2.DistanceSquared(loc, centre) > 5f) { continue; }
                Animate(item);
                if (AddRecorded(item, loc, Project(loc, flat ? 0f : 0.045f), right, toward, CharacterLocal, fixedPlane: false) ||
                    AddItem(item, Project(loc, flat ? 0f : 0.045f), right, bodyRotation(body), fixedPlane: false))
                {
                    heldCount++;
                }
            }
            if (layering)
            {
                layering = false;
                FlushFlatLayers(toward, metres, hidePlayerHead ? 0.036f : 0f);
            }
            spriteSolid = null;
        }
        dumpPending = false;
        FrameProfile.Add("  sprites: characters (pose, skin, held items)", System.Diagnostics.Stopwatch.GetElapsedTime(characterStart).TotalMilliseconds,
            GC.GetAllocatedBytesForCurrentThread() - characterBytes);
        DrawBatches();

        void DrawBatches()
        {
            using var _ = FrameProfile.Time("  sprites: submit batches, models, props, wires");
            // After the characters, so a wire being laid can hang from this frame's hand.
            using (FrameProfile.Time("    submit: wire meshes, attach ghost, ore"))
            {
                AddWireMeshes(graphics, Local, camera);
                AddAttachGhost(Local);
                oreBillboards.Draw(graphics, effect);
            }
            using (FrameProfile.Time("    submit: sprite batch"))
            {
                batch.Draw(graphics, effect);
            }
            using (FrameProfile.Time("    submit: character and item models"))
            {
                models?.Draw(effect, batch.Lighting?.Active == true, includeGlass: !DeferGlass);
            }
            using (FrameProfile.Time("    submit: prop models"))
            {
                Props?.Draw(effect, batch.Lighting?.Active == true, lit, batch.Lighting);
            }
            using (FrameProfile.Time("    submit: blended props"))
            {
                // Alpha-blended props go last so they blend over the opaque geometry already in the depth buffer.
                props.Draw(graphics, effect, lit, batch.Lighting);
            }
            using (FrameProfile.Time("    submit: wires, attach ghost"))
            {
                DrawWires(graphics, effect, frustum, camera);
                DrawAttachGhost(graphics, effect);
            }
        }
    }

    private (Vector3 Position, int Side)? WiredDoorButtonMount(object item, Vector2 loc)
    {
        if (Ship is not { } ship ||
            itemConnections(item) is not { } connections) { return null; }

        // A door can share this button's output with other devices. Use the nearest adjacent door it operates.
        float radius = 0.19f * (itemScale(item) / 0.5f);
        (Vector3 Position, int Side)? mount = null;
        float closest = float.PositiveInfinity;
        bool controlsWallDoor = false;
        foreach (object output in connections)
        {
            if (connectionName(output) != "signal_out") { continue; }
            foreach (object input in connectionRecipients(output))
            {
                if (connectionName(input) is not ("toggle" or "set_state")) { continue; }
                object door = connectionItem(input);
                if (!ship.IsWallDoor(door)) { continue; }
                controlsWallDoor = true;
                if (ship.WiredDoorButtonMount(door, loc, radius) is not { } candidate) { continue; }
                float distance = MathF.Abs(candidate.Position.X - loc.X);
                if (distance >= closest) { continue; }
                closest = distance;
                mount = candidate;
            }
        }
        return mount ?? (controlsWallDoor ? ship.ExteriorDoorButtonMount(loc, radius, door => ReferenceEquals(owner(door), owner(item))) : null);
    }

    /// <summary>
    /// Records the stock <c>Item.Draw</c> for one item and places each captured layer on the item's plane:
    /// the wall for fixed props, or a camera-facing plane for loose and held items. Returns false when the
    /// item could not be recorded, so the caller can fall back to the base sprite.
    /// </summary>
    /// <summary>Runs the stock <c>Item.Draw</c> into the recorder; the captured draws, or null if none or it failed.</summary>
    /// <summary>Reuse static items' recorded stock draws between frames (<c>:3d recordcache on|off</c>).</summary>
    internal static bool RecordCacheEnabled { get; set; } = true;
    /// <summary>A static item whose draws stayed the same is recorded again every this many frames (staggered).</summary>
    private const int StableRefresh = 8;
    private sealed class RecordCache
    {
        internal RecordedDraw[] Draws = [];
        internal int Frame = -1, Stable;
    }
    private readonly Dictionary<object, RecordCache> recordCache = new(ReferenceEqualityComparer.Instance);

    /// <summary>For <c>:3d memory</c>: the mod's caches reachable from the sprite pass.</summary>
    internal string DescribeCaches()
    {
        var (meshes, meshBytes) = ItemMesh.CacheSize();
        string models3d = "";
        if (models is { } characterModels)
        {
            var (solids, solidBytes, primitives) = characterModels.CacheSize();
            models3d = FormattableString.Invariant($", rack solids {solids} ({solidBytes / 1048576.0:F1} MB), character GPU primitives {primitives}");
        }
        return FormattableString.Invariant(
            $"Mod caches: item meshes {meshes} ({meshBytes / 1048576.0:F1} MB), recorded stock draws {recordCache.Count} items ({recordCache.Values.Sum(c => c.Draws.Length)} layers){models3d}.");
    }
    private int recordFrame;
    private int recordedCount, reusedCount;
    private long recordTicks;

    /// <summary>Starts a frame of recording statistics and drops cache entries of items no longer drawn.</summary>
    private void BeginRecordFrame()
    {
        ViewCull.NoteRecords(recordedCount, reusedCount, recordTicks);
        recordedCount = reusedCount = 0;
        recordTicks = 0;
        recordFrame++;
        if (recordFrame % 600 == 0)
        {
            foreach (object key in recordCache.Where(p => recordFrame - p.Value.Frame > 600).Select(p => p.Key).ToList()) { recordCache.Remove(key); }
        }
        if (!RecordCacheEnabled && recordCache.Count > 0) { recordCache.Clear(); }
    }

    /// <summary>
    /// The item's stock draws this frame, in <see cref="SpriteRecorder.Draws"/>. A static item's draws are kept: once
    /// two recordings in a row match, it is recorded again only every <see cref="StableRefresh"/> frames (a state
    /// change such as a lamp switching shows within that many frames); an item whose draws change (animated sprites,
    /// flickering lights) is recorded every frame.
    /// </summary>
    private List<RecordedDraw>? Record(object item, bool stockBothPasses = false)
    {
        object? prefab = itemPrefab(item);
        if (recorder is null || (!stockBothPasses && prefab is not null && failedPrefabs.Contains(prefab))) { return null; }
        List<RecordedDraw> draws = SpriteRecorder.Draws;
        bool cacheable = RecordCacheEnabled && !stockBothPasses &&
            (itemBody(item) is null || itemBodyType(item) == staticBodyType);
        RecordCache? cached = null;
        if (cacheable && recordCache.TryGetValue(item, out cached))
        {
            bool due = cached.Stable < 2 ||
                (recordFrame + (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item) & 0x7fff)) % StableRefresh == 0;
            if (cached.Frame == recordFrame || !due)
            {
                draws.Clear();
                draws.AddRange(cached.Draws);
                cached.Frame = recordFrame;
                reusedCount++;
                return draws.Count == 0 ? null : draws;
            }
        }
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        draws.Clear();
        SpriteRecorder.Target = recorder;
        try
        {
            drawItem(item, recorder, true);
            if (stockBothPasses) { drawItem(item, recorder, false); }
            if (cacheable)
            {
                if (cached is null) { recordCache[item] = cached = new RecordCache(); }
                bool same = cached.Draws.Length == draws.Count;
                for (int i = 0; same && i < draws.Count; i++) { same = cached.Draws[i] == draws[i]; }
                cached.Stable = same ? Math.Min(cached.Stable + 1, 2) : 0;
                if (!same) { cached.Draws = draws.ToArray(); }
                cached.Frame = recordFrame;
            }
            recordedCount++;
        }
        catch (Exception error)
        {
            if (!stockBothPasses && prefab is not null && failedPrefabs.Add(prefab))
            {
                TestLog.Write($"Recording {prefabId(prefab)} failed; drawing its base sprite instead. {error.GetBaseException().Message}");
            }
            return null;
        }
        finally
        {
            SpriteRecorder.Target = null;
            recordTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
        }
        return draws.Count == 0 ? null : draws;
    }

    /// <summary>Extra reach around an ore's pick target, so deposits and mined ore are easy to aim at.</summary>
    private const float OrePickPadding = 0.25f;
    /// <summary>Smallest half-size of an ore's pick target.</summary>
    private const float OrePickMinHalf = 0.32f;
    /// <summary>The largest layer of the ore last recorded by <see cref="AddRecorded"/>, for its pick target.</summary>
    private RaySurface? lastOreSurface;
    /// <summary>Whether <see cref="AddRecorded"/> turns ore layers into solid rocks (<see cref="OreMesh"/>).</summary>
    private bool oreSolids;

    private void AddOreBillboard(object item, Vector2 location, Vector3 pivot, Vector3 camera, Func<Vector2, Vector2> local)
    {
        (Vector3 right, Vector3 toward) = FaceCamera(camera, pivot);
        Vector3 toCamera = camera - pivot;
        if (toCamera.LengthSquared() > 0.0001f) { toward = Vector3.Normalize(toCamera); }
        Vector3 up = Vector3.Normalize(Vector3.Cross(toward, right));
        // Solid rocks keep the level's own orientation; billboards turn to the camera.
        oreSolids = ModelsEnabled && models is not null;
        (Vector3 layerRight, Vector3 layerToward, Vector3 layerUp) = oreSolids ? (Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY) : (right, toward, up);
        bool pickable = !itemNonInteractable(item);
        lastOreSurface = null;
        if (AddRecorded(item, location, pivot, layerRight, layerToward, local, fixedPlane: false, oreUp: layerUp))
        {
            if (pickable && lastOreSurface is { } recorded) { AddOrePick(item, recorded, camera, right, up); }
            return;
        }

        object? body = itemBody(item);
        bool attached = body is null || !bodyEnabled(body) || itemBodyType(item) == staticBodyType;
        float angle = attached ? -itemRotation(item) : bodyRotation(body);
        if (ItemQuad(item, pivot, layerRight, angle, attached) is not { } quad) { return; }
        quad = quad with { BillboardUp = layerUp };
        quad = quad with { Pivot = quad.Pivot + OreDepthOffset(quad.Surface(), pivot.Z) };
        if (!(oreSolids && AddOreSolid(quad, 0))) { oreBillboards.Add(quad); }
        fallbackItems++;
        if (pickable) { AddOrePick(item, quad.Surface(), camera, right, up); }
    }

    /// <summary>
    /// A camera-facing pick target around the ore, larger than the ore itself by <see cref="OrePickPadding"/>, so it
    /// is hit from any side of the solid rock and doesn't need a precise aim.
    /// </summary>
    private void AddOrePick(object item, RaySurface surface, Vector3 camera, Vector3 right, Vector3 up)
    {
        Vector3 centre = surface.Start + (surface.Across + surface.Up) * 0.5f;
        float half = MathF.Max(MathF.Max(surface.Across.Length(), surface.Up.Length()) * 0.5f + OrePickPadding, OrePickMinHalf);
        // Bring the target out to the near side of the rock so the hull and other items behind don't win.
        Vector3 toCamera = camera - centre;
        if (toCamera.LengthSquared() > 0.0001f) { centre += Vector3.Normalize(toCamera) * MathF.Min(half * 0.5f, toCamera.Length() * 0.5f); }
        pickSurfaces.Add(new ItemSurface(item, new RaySurface(centre - (right + up) * half, right * (2f * half), up * (2f * half))));
    }

    /// <summary>One ore sprite layer as a solid rock in place of its flat sprite, textured with the same artwork.</summary>
    private bool AddOreSolid(in SpriteQuad quad, int layer)
    {
        if (models is null) { return false; }
        bool flipX = (quad.Flip & SpriteEffects.FlipHorizontally) != 0;
        bool flipY = (quad.Flip & SpriteEffects.FlipVertically) != 0;
        Vector2 origin = new(flipX ? quad.Sprite.Source.Width - quad.Origin.X : quad.Origin.X,
            flipY ? quad.Sprite.Source.Height - quad.Origin.Y : quad.Origin.Y);
        if (OreMesh.Get(quad.Sprite.Texture, quad.Sprite.Source, origin, 1f / displayUnits) is not { } mesh) { return false; }

        Vector2 scale = quad.Scale * displayUnits;
        if (!(scale.X > 0f && scale.Y > 0f && float.IsFinite(scale.X) && float.IsFinite(scale.Y))) { return false; }
        Vector3 up = quad.BillboardUp ?? Vector3.Up;
        float cos = MathF.Cos(quad.Rotation), sin = MathF.Sin(quad.Rotation);
        Vector3 x = (quad.Right * cos + up * sin) * (flipX ? -scale.X : scale.X);
        Vector3 y = (-quad.Right * sin + up * cos) * (flipY ? -scale.Y : scale.Y);
        // Overlay layers (glints, crystals) bulge slightly further so they sit on the rock instead of z-fighting.
        Vector3 z = Vector3.Normalize(Vector3.Cross(quad.Right, up)) * (MathF.Min(scale.X, scale.Y) * (1f + 0.06f * layer));
        models.AddSolid(mesh, Pose(x, y, z, quad.Pivot), quad.Tint, Vector3.One);
        return true;
    }

    private static Vector3 OreDepthOffset(RaySurface surface, float depth) =>
        new(0f, 0f, depth - (surface.Start.Z + (surface.Across.Z + surface.Up.Z) * 0.5f));

    private bool AddRecorded(object item, Vector2 anchor, Vector3 pivot, Vector3 right, Vector3 toward,
        Func<Vector2, Vector2> local, bool fixedPlane, bool pickable = false, bool skipOwnTexture = false,
        bool wallDecor = false, Vector3? oreUp = null, bool solidAmmo = false, bool hiddenPick = false)
    {
        object? prefab = itemPrefab(item);
        if (Record(item) is not { } draws) { return false; }
        Matrix? motion = !skipOwnTexture && !oreUp.HasValue ? SpriteItemMotion(item, pivot, right) : null;

        containedSprites.Clear();
        containedModels.Clear();
        if (skipOwnTexture && containedItems?.Invoke(item) is { } contents)
        {
            foreach (object contained in contents)
            {
                if (itemSprite(contained) is { } sprite && spriteTexture(sprite) is { } texture)
                {
                    containedSprites.Add((texture, sourceRect(sprite)));
                    if (itemModels is not null && itemPrefab(contained) is { } containedPrefab &&
                        prefabId(containedPrefab).ToString() is { Length: > 0 } id && itemModels.Has(id))
                    {
                        containedModels[(texture, sourceRect(sprite))] = id;
                    }
                }
            }
        }

        float baseDepth = itemDepth(item);
        RaySurface? pick = null;
        float pickArea = 0f;
        if (oreUp.HasValue) { oreLayers.Clear(); }
        for (int index = 0; index < draws.Count; index++)
        {
            RecordedDraw draw = draws[index];
            // A rack and what it holds can share a sheet (the coilgun ammo shelf and its boxes): keep contained sprites.
            if (skipOwnTexture && ReferenceEquals(draw.Texture, draws[0].Texture) &&
                !containedSprites.Contains((draw.Texture, draw.Source))) { continue; }
            Vector2 loc = local(new Vector2(draw.Position.X, -draw.Position.Y));
            // Vanilla sorts back to front by layer depth: a lower depth draws in front. Keep that order as a
            // small offset towards the camera, plus the submission order for layers at the same depth.
            float layer = Math.Clamp(baseDepth - draw.Depth, -0.03f, 0.03f) + index * 0.0004f;
            Vector3 position = pivot + right * (loc.X - anchor.X) + (oreUp ?? Vector3.Up) * (loc.Y - anchor.Y) + toward * layer;
            if (wallDecor) { position.Z = -ShipInterior.HalfDepth + WallDecorLift(draw.Depth); }
            var quad = new SpriteQuad(new RoomSprite(draw.Texture, draw.Source), draw.Origin, draw.Scale / displayUnits,
                position, right, -draw.Rotation, draw.Effects, draw.Color, oreUp);
            if (motion is { } transform) { quad = ApplyItemMotion(quad, transform); }
            if (oreUp.HasValue) { oreLayers.Add(quad); }
            else if (containedModels.TryGetValue((draw.Texture, draw.Source), out string? modelId) &&
                AddAmmoBox(quad, toward, modelId)) { }
            else if (solidAmmo && AddAmmoBox(quad, toward)) { }
            else if (fixedPlane) { props.Add(quad); }
            else if (layering) { AddCharacterSprite(quad with { Pivot = quad.Pivot - toward * layer }, draw.Depth - heldDepthOffset); }
            else { batch.Add(quad); }
            float area = MathF.Abs(draw.Source.Width * draw.Scale.X * draw.Source.Height * draw.Scale.Y);
            if (area > pickArea)
            {
                pickArea = area;
                pick = quad.Surface();
            }
        }
        if (oreUp.HasValue && pick is { } deposit)
        {
            // Align the ore artwork's centre even when the stock sprite uses an off-centre origin.
            Vector3 offset = OreDepthOffset(deposit, pivot.Z);
            for (int index = 0; index < oreLayers.Count; index++)
            {
                SpriteQuad layer = oreLayers[index] with { Pivot = oreLayers[index].Pivot + offset };
                if (!(oreSolids && AddOreSolid(layer, index))) { oreBillboards.Add(layer); }
            }
            pick = deposit with { Start = deposit.Start + offset };
            lastOreSurface = pick;
        }
        if (pickable && pick is { } surface)
        {
            pickSurfaces.Add(new ItemSurface(item, hiddenPick ? HiddenPick(surface, baseDepth) : surface));
        }
        if (dumpPending && Vector2.Distance(anchor, dumpCentre) < 3f)
        {
            TestLog.Write($"Sprite dump {(prefab is null ? "?" : prefabId(prefab))} at {anchor.X:F2},{anchor.Y:F2}: " + string.Join("; ",
                draws.Select(d => $"{d.Texture.Name ?? "?"} {d.Source} colour {d.Color} depth {d.Depth:F4} scale {d.Scale.X:F2}")));
        }
        recordedItems++;
        recordedLayers += draws.Count;
        return true;
    }

    /// <summary>
    /// Draws a fixed item's 3D prop model and picks against its room-facing side.
    /// </summary>
    private bool AddProp(object item, Vector2 loc, Func<Vector2, Vector2> local, object submarine,
        (Vector3 Position, int Side)? doorMount, out bool showsContents, out bool frontWall, out float? contentsDepth)
    {
        showsContents = frontWall = false;
        contentsDepth = null;
        if (Props is not { } propModels || ResolveProp(item) is not (string name, PropModels.Piece piece)) { return false; }
        ModelSources.PropEntry? placement = PropConfig(item);
        ModelSources.PropMount mountMode = placement?.Mount ?? ModelSources.PropMount.Auto;
        float zOffset = placement?.ZOffset ?? 0f;
        bool automatic = mountMode == ModelSources.PropMount.Auto;
        if (mountMode == ModelSources.PropMount.FrontWall) { doorMount = null; }
        showsContents = ShowsContents.Contains(name);
        bool docking = automatic && name.StartsWith("Docking", StringComparison.Ordinal);
        float size = itemScale(item) / 0.5f;      // the models are built for the stock scale 0.5
        // Wall-plane models stick out along +Z by their depth (Max.Z); centred ones straddle z = 0.
        bool centre = mountMode == ModelSources.PropMount.Center || automatic && CentredPieces.Contains(name);
        bool hull = automatic && HullPieces.Contains(name);
        bool ceiling = mountMode == ModelSources.PropMount.Ceiling || automatic && CeilingPieces.Contains(name);
        bool ceilingFlip = false;
        if (ceiling) { (loc, _, ceilingFlip) = CeilingSpot(item, piece, loc); }
        bool furniture = automatic && IsFurniture(piece.Mesh.Name);
        float? frontMount = UsesFrontWall(name, mountMode) ? Layout?.Walls.FrontMount(owner(item), loc, 0.001f)
            : automatic && PlanterPieces.Contains(name) ? Layout?.Walls.FrontMount(owner(item), loc, 0.001f + PlanterClearance(item, piece, loc, size))
            : null;
        if (mountMode == ModelSources.PropMount.FrontWall && !frontMount.HasValue) { return false; }
        frontWall = frontMount.HasValue;
        float z = doorMount.HasValue || docking || furniture ? 0f : centre || ceiling ? CentredPropDepth(piece, size)
            : hull ? -Extra(piece, "depth_m", piece.Max.Z) * size / 2
            : frontMount ?? BackWallDepth(item, submarine, local);
        bool flip = (itemEffects(item) & SpriteEffects.FlipHorizontally) != 0;
        if (centre)
        {
            float left = flip ? -piece.Max.X : piece.Min.X, right = flip ? -piece.Min.X : piece.Max.X;
            centredNext.Add((loc.X + left * size, loc.X + right * size,
                loc.Y + piece.Min.Y * size, loc.Y + piece.Max.Y * size, z + zOffset + piece.Max.Z * size));
        }
        Matrix world = doorMount is { } mount ? PropWorld(item, piece, Vector2.Zero, 0f, front: false) *
            Matrix.CreateRotationY(mount.Side * MathHelper.PiOver2) * Matrix.CreateTranslation(mount.Position)
            : ceiling ? CeilingWorld(item, piece, loc, ceilingFlip)
            : PropWorld(item, piece, loc, z, frontWall);
        if (furniture)
        {
            // Cafeteria tables share the back wall with their chairs.
            bool chair = IsSittableChair(piece.Mesh.Name);
            frontWall = !chair &&
                !string.Equals(name, FurniturePrefix + "op_cafeteriatable", StringComparison.OrdinalIgnoreCase);
            world = chair ? PlaceChair(item, piece, world, size) : PlaceFurniture(piece, world, size, frontWall);
            if (centredChairs.Contains(item)) { TextureAudit.Drawing3D?.Mark(item, "chair centred in front of table"); }
        }
        world.Translation += new Vector3(0f, 0f, zOffset);
        ItemMotionPose? motion = PlacedItemMotion(item);
        if (motion is { } moved)
        {
            world = moved.Apply(world.Numerics()).Xna();
            TextureAudit.Drawing3D?.Mark(item, FormattableString.Invariant($"placed item motion size {moved.Size:F3}"));
        }
        z += zOffset;
        if (showsContents)
        {
            float depth = Extra(piece, "contents_depth_m", 0f);
            if (depth > 0f) { contentsDepth = Vector3.Transform(new Vector3(0f, 0f, depth), world).Z; }
        }
        bool lit = batch.Lighting?.Active == true;
        Vector3 light = lit ? batch.Lighting!.Sample(new Vector2(world.Translation.X, world.Translation.Y)) : Vector3.One;
        // Per-pixel lightmap, like the wall sprites: the game's light sprites (screens, indicators) light the front.
        // The stock broken sprites don't apply to the model, so a worn or broken item is scorched instead (see HullDamage).
        float max = itemMaxCondition(item);
        float wear = HullDamage.Enabled && max > 0f ? Math.Clamp(1f - itemCondition(item) / max, 0f, 1f) : 0f;
        // A door button turned into the jamb reads the lightmap (and its hover highlight) at its 2D spot.
        Matrix? lightWorld = doorMount.HasValue ? PropWorld(item, piece, loc, 0f, front: false) : null;
        var behavior = BehaviorPoses(item);
        Matrix display = BehaviorWorld(behavior, "item", world);
        bool authoredAssembly = piece.Mesh.Flag("b3d_behavior_assembly");
        var definition = behavior != null && itemPrefab(item) is { } behaviorPrefab
            ? ModelSources.Behavior(prefabId(behaviorPrefab).ToString() ?? "") : null;
        if (authoredAssembly || definition != null)
        {
            Matrix fromFile = Matrix.Invert(piece.Mesh.NodeRest) * display;
            foreach (var part in piece.Assembly)
            {
                string stableName = part.Mesh.Text("b3d_behavior_part");
                string target = "part:" + (stableName.Length == 0 ? part.Mesh.Name : stableName);
                if (!authoredAssembly && part != piece && definition != null && !definition.Targets.Contains(target) &&
                    !part.Mesh.Anchors.Any(anchor => definition.Targets.Contains(anchor.Target))) { continue; }
                Matrix at = BehaviorWorld(behavior,target,part.Mesh.NodeRest);
                foreach (var anchor in part.Mesh.Anchors)
                {
                    if (behavior != null && behavior.TryGetValue(anchor.Target,out var delta))
                        at = at * Matrix.Invert(anchor.Frame) * delta.Apply(anchor.Frame.Numerics()).Xna();
                }
                propModels.Add(part, at * fromFile, light, lit, Vector3.Zero, batch.Lighting, wear, lightWorld: lightWorld);
            }
            if (behavior != null)
                foreach (var (target, pose) in behavior)
                    TextureAudit.Drawing3D?.Mark(item, FormattableString.Invariant($"behavior {target} rotation {pose.Rotation.Z:F4}"));
        }
        else { propModels.Add(piece, display, light, lit, Vector3.Zero, batch.Lighting, wear, lightWorld: lightWorld); }
        if (!frontWall && !doorMount.HasValue && !furniture && !hull && !docking && !centre && !ceiling) { NoteWallProp(piece, world); }
        TextureAudit.Drawing3D?.Mark(item, $"model {piece.Mesh.Name} at {world.Translation}");
        if (doorMount.HasValue)
        {
            pickSurfaces.Add(piece.ButtonSurface(item, world));
            modelledProps++;
            return true;
        }
        if (hull && propModels.Get(name + "Barrel") is { } barrel) { AddBarrel(item, barrel, size, z, local, light, lit); }
        // A ceiling piece has moved off its 2D spot, so the stock layers no longer line up with it.
        else if (!showsContents && !ceiling) { AddOverlays(item, piece, world, local, frontWall); }
        if (name == "Button")
        {
            pickSurfaces.Add(piece.ButtonSurface(item, world));
        }
        else if (motion.HasValue || UsesProjectedPlacement(piece) || !automatic || zOffset != 0f)
        {
            Matrix pickWorld = world * Matrix.CreateTranslation(0f, 0f, frontWall ? -0.002f : 0.002f);
            pickSurfaces.Add(new ItemSurface(item, piece.FrontSurface(pickWorld), Hitbox: PropHitbox(piece, world)));
        }
        else
        {
            float x0 = flip ? -piece.Max.X : piece.Min.X, x1 = flip ? -piece.Min.X : piece.Max.X;
            if (frontWall) { (x0, x1) = (-x1, -x0); }
            float front = frontWall ? z - piece.Max.Z * size - 0.002f : z + piece.Max.Z * size + 0.002f;
            pickSurfaces.Add(new ItemSurface(item, new RaySurface(
                new Vector3(loc.X + x0 * size, loc.Y + piece.Min.Y * size, front),
                new Vector3((x1 - x0) * size, 0f, 0f), new Vector3(0f, (piece.Max.Y - piece.Min.Y) * size, 0f)),
                Hitbox: PropHitbox(piece, world)));
        }
        modelledProps++;
        return true;
    }

    /// <summary>
    /// The prop's whole model box as its click area: the front alone is a low strip on long props (beds, benches,
    /// tables), which a player standing close and looking down at the top, or along it from an end, can't hit.
    /// The front rectangle stays the item's surface for everything else that reads it.
    /// </summary>
    private static ButtonHitbox? PropHitbox(PropModels.Piece piece, Matrix world)
    {
        if (MathF.Abs(world.Determinant()) < 1e-9f) { return null; }
        return new ButtonHitbox(new BoundingBox(piece.Min, piece.Max), Matrix.Invert(world));
    }

    private ModelSources.PropEntry? PropConfig(object item) =>
        itemPrefab(item) is { } prefab && prefabId(prefab).ToString() is { } id
            ? ModelSources.Prop(id) ?? (id.EndsWith(WreckedSuffix, StringComparison.OrdinalIgnoreCase)
                ? ModelSources.Prop(id[..^WreckedSuffix.Length]) : null)
            : null;

    /// <summary>The identifier has a stock prop piece mapping (used by the missing-model report).</summary>
    internal static bool HasStockPropMapping(string id) => PropPieceNames.ContainsKey(id) ||
        id.EndsWith(WreckedSuffix, StringComparison.OrdinalIgnoreCase) && PropPieceNames.ContainsKey(id[..^WreckedSuffix.Length]);

    /// <summary>The item's prop piece name, or null when it has none (cached per prefab).</summary>
    private string? PieceName(object item)
    {
        if (Props is null || itemPrefab(item) is not { } prefab) { return null; }
        if (!propPieces.TryGetValue(prefab, out string? name))
        {
            string id = prefabId(prefab).ToString() ?? "";
            // The signal logic modules (Logic.glb) are named after their identifier: andcomponent -> LogicAndcomponent.
            string furniture = FurniturePrefix + id;
            // A mod's mapping (manifest, item XML or API) comes first, then the stock table and naming rules, then a
            // piece from another mod named after the identifier itself.
            name = ModelSources.PropPiece(id) ?? PropPieceNames.GetValueOrDefault(id) ?? (Props.Get(furniture) is not null ? furniture : null) ??
                (id.Length > 0 && Props.Get("Logic" + char.ToUpperInvariant(id[0]) + id[1..]) is not null
                    ? "Logic" + char.ToUpperInvariant(id[0]) + id[1..] : null) ??
                // Wreck variants (batterywrecked, supercapacitorwrecked, steelcabinetwrecked...) use the clean item's
                // model, a mod's replacement included; they spawn at condition 0, so the model draws scorched like
                // their rusted sprites. Behaviors stay per item: a wreck doesn't run the clean item's machinery.
                (id.EndsWith(WreckedSuffix, StringComparison.OrdinalIgnoreCase)
                    ? ModelSources.PropPiece(id[..^WreckedSuffix.Length]) ??
                      PropPieceNames.GetValueOrDefault(id[..^WreckedSuffix.Length]) : null) ??
                (Props.FromExtension(id) ? id : null);
            if (name is not null && Props.Get(name) is null && ModelSources.PropPiece(id) is not null)
            {
                TestLog.Write($"Item {id} is mapped to prop piece {name}, which no loaded Props GLB has; it keeps its sprite.");
            }
            propPieces.Add(prefab, name);
        }
        return name;
    }

    private (string Name, PropModels.Piece Piece)? ResolveProp(object item)
    {
        if (PieceName(item) is not { } name) { return null; }
        if (Props!.Get(name) is { } piece) { return (name, piece); }
        return name == "BunkProjected" && Props.Get("Bunk") is { } legacy ? ("Bunk", legacy) : null;
    }

    /// <summary>
    /// Stands in the room (furniture, bunks, machines on the deck) rather than on the back wall. A mod's piece opts in
    /// with the custom property <c>b3d_projected</c> = 1 on its Blender object.
    /// </summary>
    private static bool UsesProjectedPlacement(PropModels.Piece piece) => piece.Mesh.Flag("b3d_projected") || IsFurniture(piece.Mesh.Name) || piece.Mesh.Name is
        "BunkProjected" or "BunkWrecked" or "BunkMilitary" or "HospitalBed" or "OutpostBunks" or
        "VendingMachineDrinks" or "VendingMachineSnacks" or "OutpostTrashCan" or "OutpostOxygenGenerator";

    private static bool IsBunk(string? name) => name is
        "Bunk" or "BunkProjected" or "BunkWrecked" or "BunkMilitary" or "OutpostBunks";

    internal FirstPersonCamera.FurniturePose? GetFurniturePose(object character, object submarine, bool modelledOnly = false)
    {
        if ((selectedSecondaryItem(character) ?? selectedPrimaryItem(character)) is not { } item || entityRemoved(item) ||
            !InScene(owner(item), submarine))
        {
            return null;
        }

        var model = ResolveProp(item);
        bool bed = IsBunk(model?.Name) || model?.Name == "HospitalBed";
        if ((modelledOnly && !bed && (model is null || !IsSittableChair(model.Value.Name))) ||
            (!bed && hasItemTag.Invoke(item, chairTag) is not true) ||
            getFurnitureController.Invoke(item, null) is not { } controller ||
            !ReferenceEquals(furnitureUser(controller), character) || !furnitureUserInPosition(controller))
        {
            return null;
        }

        float yaw = furnitureDirection(controller) == facingLeft ? 180f : 0f;
        if (model is not { } prop) { return new(item, null, yaw, bed); }

        Vector2 origin = subDraw(submarine) + subHidden(submarine);
        Vector2 Local(Vector2 world) => (world - origin) / displayUnits;
        bool chair = IsSittableChair(prop.Name);
        float wall = chair ? 0f : BackWallDepth(item, submarine, Local);
        Vector2 at = Local(entityDraw(item));
        Matrix world = PropWorld(item, prop.Piece, at, wall, front: false);
        if (chair) { world = PlaceChair(item, prop.Piece, world, itemScale(item) / 0.5f); }
        if (prop.Name == "OutpostBunks")
        {
            // The stock head and feet span offsets 14 to 484. Fit that pose inside the lower
            // mattress (sprite columns 122 to 398, row 291), with space for the head and feet.
            const float fitScale = 0.48f;
            Rectangle rect = itemRect(item);
            float scale = itemScale(item);
            float centreX = 249f * scale - rect.Width / 2f;
            if ((itemEffects(item) & SpriteEffects.FlipHorizontally) != 0) { centreX = -centreX; }
            Vector2 stockCentre = at + new Vector2(centreX, rect.Height / 2f - 290f * scale) / displayUnits;
            Vector3 mattress = Vector3.Transform(new Vector3(0.1425f, -0.4875f, 0.4075f), world);
            var placement = new FirstPersonCamera.BunkPlacement(stockCentre, new Vector2(mattress.X, mattress.Y + 0.09f), fitScale);
            return new(item, mattress.Z, yaw, bed, placement);
        }
        float depth = Vector3.Transform((prop.Piece.Min + prop.Piece.Max) * 0.5f, world).Z;
        return new(item, depth, yaw, bed);
    }

    /// <summary>Stations whose user stands at the model's depth while operating it (periscopes driving ship guns).</summary>
    private static bool IsOperatedStation(string name) => name is "Periscope" or "BlankPeriscope";

    /// <summary>
    /// The depth of the periscope this character is operating, or null when they aren't using one.
    /// Read every frame from the current selection, so letting go restores the normal depth.
    /// </summary>
    private float? OperatedStationDepth(object character, object submarine)
    {
        if (selectedPrimaryItem(character) is not { } item || entityRemoved(item) || !InScene(owner(item), submarine) ||
            ResolveProp(item) is not (string name, PropModels.Piece piece) || !IsOperatedStation(name))
        {
            return null;
        }
        Vector2 origin = subDraw(submarine) + subHidden(submarine);
        Vector2 Local(Vector2 world) => (world - origin) / displayUnits;
        Matrix world = PropWorld(item, piece, Local(entityDraw(item)), BackWallDepth(item, submarine, Local), front: false);
        return Vector3.Transform((piece.Min + piece.Max) * 0.5f, world).Z;
    }

    /// <summary>How far above a room's top a ceiling piece may sit (in the deck slab) and still hang from that ceiling.</summary>
    private const float CeilingSlabReach = 0.45f;

    /// <summary>
    /// A ceiling piece's position (scene metres): moved up or down so the model's top touches the ceiling of the room
    /// it is in, or of the room just below it when the 2D item sits in the deck slab above. Outside the hull (the
    /// R-29's cameras sit on top of and under the hull) it keeps its 2D spot, and <c>FlipY</c> says the dome points up.
    /// </summary>
    private (Vector2 At, RoomRect? Room, bool FlipY) CeilingSpot(object item, PropModels.Piece piece, Vector2 loc)
    {
        bool flipY = (itemEffects(item) & SpriteEffects.FlipVertically) != 0;
        if (Layout is null || owner(item) is not { } sub) { return (loc, null, flipY); }
        RoomRect? best = null;
        float bestGap = float.MaxValue;
        foreach (RoomRect region in Layout.Walls.VisibleRegions(sub))
        {
            if (loc.X < region.Left || loc.X > region.Right || loc.Y < region.Bottom) { continue; }
            float gap = MathF.Max(0f, loc.Y - region.Top);
            // Inside a room split into several regions, the highest one has the ceiling.
            if (gap < bestGap - 0.001f || gap <= 0.001f && best is { } previous && region.Top > previous.Top)
            {
                bestGap = gap;
                best = region;
            }
        }
        if (best is not { } room || bestGap > CeilingSlabReach) { return (loc, null, flipY); }
        Matrix world = PropWorld(item, piece, loc, 0f, front: false);
        float top = float.MinValue;
        for (int corner = 0; corner < 8; corner++)
        {
            var point = new Vector3((corner & 1) == 0 ? piece.Min.X : piece.Max.X, (corner & 2) == 0 ? piece.Min.Y : piece.Max.Y,
                (corner & 4) == 0 ? piece.Min.Z : piece.Max.Z);
            top = MathF.Max(top, Vector3.Transform(point, world).Y);
        }
        return (new Vector2(loc.X, loc.Y + room.Top - top), room, false);
    }

    /// <summary>A ceiling piece's transform at its <see cref="CeilingSpot"/>, centred in depth.</summary>
    private Matrix CeilingWorld(object item, PropModels.Piece piece, Vector2 at, bool flipY)
    {
        Matrix world = PropWorld(item, piece, at, CentredPropDepth(piece, itemScale(item) / 0.5f), front: false);
        return flipY ? Matrix.CreateScale(1f, -1f, 1f) * world : world;
    }

    private object[]? cameraTag;

    /// <summary>
    /// Surveillance view: where to look from when <paramref name="item"/> is the camera a surveillance center shows
    /// (scene metres), and the heading to start with (degrees; 0 is +X): just under the ceiling dome's lens, looking
    /// along the room towards its far end. A camera without a model looks from its 2D spot at mid-depth. Null when
    /// the item is not a camera.
    /// </summary>
    internal (Vector3 Eye, float Yaw, float Pitch, bool FacesUp)? SurveillanceEye(object item, object submarine)
    {
        if (entityRemoved(item) || !InScene(owner(item), submarine)) { return null; }
        Vector2 origin = subDraw(submarine) + subHidden(submarine);
        Vector2 at = (entityDraw(item) - origin) / displayUnits;
        RoomRect? room = null;
        Vector3 eye;
        float pitch = SurveillancePitch;
        bool facesUp = false;
        if (ResolveProp(item) is (string name, PropModels.Piece piece) && CeilingPieces.Contains(name))
        {
            bool up;
            (at, room, up) = CeilingSpot(item, piece, at);
            Matrix world = CeilingWorld(item, piece, at, up);
            Vector3 centre = Vector3.Transform((piece.Min + piece.Max) * 0.5f, world);
            float bottom = float.MaxValue, top = float.MinValue;
            for (int corner = 0; corner < 8; corner++)
            {
                var point = new Vector3((corner & 1) == 0 ? piece.Min.X : piece.Max.X, (corner & 2) == 0 ? piece.Min.Y : piece.Max.Y,
                    (corner & 4) == 0 ? piece.Min.Z : piece.Max.Z);
                float y = Vector3.Transform(point, world).Y;
                bottom = MathF.Min(bottom, y);
                top = MathF.Max(top, y);
            }
            // A dome turned up (on top of the hull) looks out level from its top instead.
            eye = new Vector3(centre.X, up ? top + SurveillanceLensGap : bottom - SurveillanceLensGap, centre.Z);
            if (up) { pitch = 0f; }
            facesUp = up;
        }
        else
        {
            cameraTag ??= [Activator.CreateInstance(chairTag[0].GetType(), "camera")!];
            if (hasItemTag.Invoke(item, cameraTag) is not true) { return null; }
            room = Layout?.Walls.RegionAt(owner(item), at);
            eye = new Vector3(at, 0f);
        }
        bool flip = (itemEffects(item) & SpriteEffects.FlipHorizontally) != 0;
        float yaw = room is { } r && MathF.Abs(r.MidX - eye.X) > 0.5f ? (r.MidX > eye.X ? 0f : 180f) : flip ? 180f : 0f;
        return (eye, yaw, pitch, facesUp);
    }

    /// <summary>Surveillance view: how far under the dome's lowest point the view starts (metres).</summary>
    private const float SurveillanceLensGap = 0.04f;
    /// <summary>Surveillance view: the starting tilt (degrees), down into the room.</summary>
    private const float SurveillancePitch = -25f;

    private float BackWallDepth(object item, object submarine, Func<Vector2, Vector2> local) =>
        -ShipInterior.HalfDepth + WallLift(item, submarine, local);

    /// <summary>
    /// Places a turret's barrel model where the stock draw puts the barrel sprite (matched by its source size,
    /// the <c>source_px</c> extra): at that draw's position, turned by its rotation. Without a match it is left out.
    /// </summary>
    private void AddBarrel(object item, PropModels.Piece barrel, float size, float z, Func<Vector2, Vector2> local,
        Vector3 light, bool lit)
    {
        if (Record(item) is not { } draws || !barrel.Mesh.Extras.TryGetValue("source_px", out var source) ||
            source.GetArrayLength() < 2)
        {
            return;
        }
        int width = (int)MathF.Round(source[0].GetSingle()), height = (int)MathF.Round(source[1].GetSingle());
        foreach (RecordedDraw draw in draws)
        {
            if (draw.Source.Width != width || draw.Source.Height != height) { continue; }
            Vector2 at = local(new Vector2(draw.Position.X, -draw.Position.Y));
            bool flip = (draw.Effects & SpriteEffects.FlipHorizontally) != 0;
            Matrix world = Matrix.CreateScale(flip ? -size : size, size, size) * Matrix.CreateRotationZ(-draw.Rotation) *
                Matrix.CreateTranslation(at.X, at.Y, z);
            Props!.Add(barrel, world, light, lit, Vector3.Zero);
            return;
        }
    }

    /// <summary>
    /// The stock draw's layers above the base sprite (animated decorative sprites, lit lamp layers, label text)
    /// laid on the model's front: each layer sits just in front of the model surface under it. The base layer,
    /// and broken-sprite fade-ins of the same size from the same sheet, are what the model already shows; layers
    /// vanilla draws behind the base are hidden by the solid model and left out.
    /// </summary>
    private void AddOverlays(object item, PropModels.Piece piece, Matrix world, Func<Vector2, Vector2> local, bool frontWall)
    {
        // Planters (Garden.glb): a growing plant is built in 3D (PlantMesh) from the soil at the pot's centre depth.
        // Other plants vanilla draws behind the pot (decorative bushes, the hanging pot's wire) stand flat at that
        // depth, so the pot's front hides their lower part.
        float plantPlane = Extra(piece, "plant_plane_m", -1f);
        float? plantZ = plantPlane >= 0f ? Vector3.Transform(new Vector3(0f, 0f, plantPlane), world).Z : null;
        HashSet<Texture2D>? grown = null;
        if (plantPlane >= 0f && plants is not null)
        {
            Vector3 soil = Vector3.Transform(new Vector3(0f, Extra(piece, "soil_y_m", 0f), plantPlane), world);
            // The pot's back (model z = 0) is on its wall; the room lies the other way.
            float wall = Vector3.Transform(Vector3.Zero, world).Z;
            RoomRect? room = Layout?.Walls.RegionAt(owner(item), new Vector2(soil.X, soil.Y));
            grown = plants.Add(item, entityDraw(item), local, soil, wall, frontWall ? -1f : 1f, room, displayUnits, quad => batch.Add(quad));
        }
        if (Record(item) is not { } draws || draws.Count < 2) { return; }
        RecordedDraw first = draws[0];
        float baseDepth = itemDepth(item);
        Matrix inverse = Matrix.Invert(world);
        for (int index = 1; index < draws.Count; index++)
        {
            RecordedDraw draw = draws[index];
            if ((plantZ is null && draw.Depth > baseDepth + 0.0001f) ||
                (ReferenceEquals(draw.Texture, first.Texture) && draw.Source.Size == first.Source.Size) ||
                grown?.Contains(draw.Texture) == true)
            {
                continue;
            }
            Vector2 at = local(new Vector2(draw.Position.X, -draw.Position.Y));
            var quad = new SpriteQuad(new RoomSprite(draw.Texture, draw.Source), draw.Origin, draw.Scale / displayUnits,
                new Vector3(at, 0f), Vector3.UnitX, -draw.Rotation, draw.Effects, draw.Color);
            if (plantZ is float plant)
            {
                // Vanilla's order (a lower depth draws in front) as a small offset towards the camera.
                float order = Math.Clamp((baseDepth - draw.Depth) * 0.2f, -0.01f, 0.01f) + index * 0.0004f;
                props.Add(quad with { Pivot = new Vector3(at, plant + order) });
                recordedLayers++;
                continue;
            }
            // The model's front under the layer: the highest point under its centre and corners.
            RaySurface surface = quad.Surface();
            float? front = null;
            foreach (Vector3 corner in new[] { surface.Start + (surface.Across + surface.Up) / 2, surface.Start,
                surface.Start + surface.Across, surface.Start + surface.Up, surface.Start + surface.Across + surface.Up })
            {
                Vector3 model = Vector3.Transform(corner, inverse);
                if (Props!.FrontAt(piece, new Vector2(model.X, model.Y)) is float z)
                {
                    float worldZ = Vector3.Transform(new Vector3(model.X, model.Y, z), world).Z;
                    front = frontWall ? MathF.Min(front ?? worldZ, worldZ) : MathF.Max(front ?? worldZ, worldZ);
                }
            }
            front ??= Vector3.Transform(new Vector3(0f, 0f, piece.Max.Z), world).Z;
            float layer = 0.003f + Math.Clamp(baseDepth - draw.Depth, 0f, 0.01f) + index * 0.0004f;
            props.Add(quad with { Pivot = new Vector3(at, front.Value + (frontWall ? -layer : layer)) });
            recordedLayers++;
        }
    }

    private static float Extra(PropModels.Piece piece, string key, float fallback) =>
        piece.Mesh.Extras.TryGetValue(key, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.Number
            ? value.GetSingle() : fallback;

    /// <summary>First person: draws the local arms and held items over the finished scene.</summary>
    internal void DrawForeground(AlphaTestEffect effect) => models?.DrawForeground(effect, batch.Lighting?.Active == true);

    /// <summary>
    /// Leave the characters' glass (visors, see-through item panels) for <see cref="DrawGlass"/>, called once the
    /// props and windows are in the depth buffer. Glass writes no depth, so they would otherwise paint over it.
    /// </summary>
    internal bool DeferGlass { get; set; }

    internal void DrawGlass(AlphaTestEffect effect) => models?.DrawGlass(effect, batch.Lighting?.Active == true);

    internal string Describe() => $"Sprites in range: {fixedCount} fixed props ({modelledProps} as 3D models), {movingCount} loose items ({modelledLooseItems} as 3D models), " +
        $"{characterCount} characters / {limbCount} limbs ({localLimbCount} local, {solidCreatureLimbs} solid creature limbs, {solidSprites} solid 2D sprites), {wornCount} wearable layers, {heldCount} held items. " +
        $"Stock item draws: {recordedItems} items as {recordedLayers} layers ({props.Count} lit wall layers), " +
        $"{fallbackItems} base-sprite fallbacks, {SpriteRecorder.Unsupported} unsupported mesh draws, " +
        $"{animatedHere} animated here while outside the 2D view. Ballast flora: {flora?.Drawn ?? 0} tiles. " +
        $"Wall decor: {decorStructures} structures as {decor.Count} layers; {liftedProps} wall props stand in front of props behind them.";

    internal ShipLighting? Lighting
    {
        get => batch.Lighting;
        set => batch.Lighting = value;
    }

    internal void ResetInterior()
    {
        placedWires.Clear();
        geometryItems.Clear();
        propPieces.Clear();
        wallLift.Clear();
        holdInfo.Clear();
        holdStates.Clear();
        posedLights.Clear();
        posedBodies.Clear();
        headTurns.Clear();
        centred.Clear();
        centredNext.Clear();
    }

    public void Dispose()
    {
        batch.Dispose();
        oreBillboards.Dispose();
        wireGlow.Dispose();
        attachGhost.Dispose();
        wireMesh.Dispose();
        placedWires.Dispose();
        props.Dispose();
        if (!borrowedModels)
        {
            models?.Dispose();
            itemModels?.Dispose();
        }
        models = null;
        itemModels = null;
        ItemMesh.ClearCache();
        OreMesh.ClearCache();
        holdStates.Clear();
        posedLights.Clear();
        posedBodies.Clear();
        headTurns.Clear();
        recorder?.Dispose();
        recorder = null;
        plants?.Dispose();
        plants = null;
        flora = null;
    }

    private static Rectangle AtlasTile(Rectangle parent, Point index) =>
        new(index.X * parent.Width, index.Y * parent.Height, parent.Width, parent.Height);

    private RoomSprite? Sprite(object candidate, Rectangle? region = null, bool clipToTexture = false)
    {
        if (spriteTexture(candidate) is not { IsDisposed: false } texture) { return null; }
        Rectangle rect = region ?? sourceRect(candidate);
        if (clipToTexture) { rect = Rectangle.Intersect(rect, new Rectangle(0, 0, texture.Width, texture.Height)); }
        return rect.Width > 0 && rect.Height > 0 && rect.X >= 0 && rect.Y >= 0 &&
            rect.Right <= texture.Width && rect.Bottom <= texture.Height ? new RoomSprite(texture, rect) : null;
    }

    private bool AddCreatureLimb(in SpriteQuad quad, Vector3 toward, float scale)
    {
        if (!(scale > 0f && float.IsFinite(scale))) { return false; }
        bool flipX = (quad.Flip & SpriteEffects.FlipHorizontally) != 0;
        bool flipY = (quad.Flip & SpriteEffects.FlipVertically) != 0;
        Vector2 origin = new(flipX ? quad.Sprite.Source.Width - quad.Origin.X : quad.Origin.X,
            flipY ? quad.Sprite.Source.Height - quad.Origin.Y : quad.Origin.Y);
        // Cache per atlas region and pivot. Apply the current ragdoll scale when drawing.
        if (ItemMesh.Get(quad.Sprite.Texture, quad.Sprite.Source, origin, 1f / displayUnits)
            is not { Source: ItemMesh.MeshSource.Extruded } mesh) { return false; }

        Vector3 span = mesh.Max - mesh.Min;
        float depth = Math.Clamp(Math.Min(span.X, span.Y) * scale * 0.24f, 0.01f, 0.22f);
        float cos = MathF.Cos(quad.Rotation), sin = MathF.Sin(quad.Rotation);
        Vector3 x = (quad.Right * cos + Vector3.Up * sin) * (flipX ? -scale : scale);
        Vector3 y = (-quad.Right * sin + Vector3.Up * cos) * (flipY ? -scale : scale);
        Vector3 z = toward * (depth / span.Z);
        // Keep the front at the original sprite plane so limb ordering and wearable offsets still work.
        Matrix world = Pose(x, y, z, quad.Pivot - z * mesh.Max.Z);
        Vector3 light = batch.Lighting?.Active == true
            ? batch.Lighting.Sample(new Vector2(quad.Pivot.X, quad.Pivot.Y)) : Vector3.One;
        models!.AddSolid(mesh, world, quad.Tint, light);
        solidCreatureLimbs++;
        return true;
    }

    /// <summary>
    /// One sprite of a 2D character or what it holds: a flat quad, or extruded about its plane to
    /// <see cref="spriteSolid"/>'s thickness. All of a character's sprites share the thickness, so their fronts keep
    /// the flat sprites' order. A flat character's sprites are held back for <see cref="FlushFlatLayers"/>.
    /// </summary>
    /// <param name="depth">The depth the game draws it at; lower is in front.</param>
    private void AddCharacterSprite(in SpriteQuad quad, float depth)
    {
        if (layering) { flatLayers.Add((quad, depth, flatLayers.Count)); }
        else { SubmitCharacterSprite(quad); }
    }

    /// <summary>
    /// Stacks one flat character's sprites in the game's own order, evenly spaced. The game keeps limbs 0.00001 apart
    /// in sprite depth, far less than the depth buffer can tell apart as metres. The gap follows the buffer's
    /// resolution, which falls with the square of the distance.
    /// </summary>
    private void FlushFlatLayers(Vector3 toward, float metres, float centre)
    {
        flatLayers.Sort(static (a, b) => a.Depth != b.Depth ? b.Depth.CompareTo(a.Depth) : a.Order.CompareTo(b.Order));
        float gap = Math.Clamp(metres * metres * 0.0000025f, 0.002f, 0.006f);
        float start = centre - (flatLayers.Count - 1) * gap / 2;
        for (int i = 0; i < flatLayers.Count; i++)
        {
            SpriteQuad quad = flatLayers[i].Quad;
            SubmitCharacterSprite(quad with { Pivot = quad.Pivot + toward * (start + i * gap) });
        }
        flatLayers.Clear();
    }

    private void SubmitCharacterSprite(in SpriteQuad quad)
    {
        if (spriteSolid is not { } solid || quad.Tint.A < 250 || !AddSpriteSolid(quad, solid.Toward, solid.Thickness)) { batch.Add(quad); }
    }

    private bool AddSpriteSolid(in SpriteQuad quad, Vector3 toward, float thickness)
    {
        Vector2 scale = quad.Scale * displayUnits;
        if (!(scale.X > 0f && scale.Y > 0f && float.IsFinite(scale.X) && float.IsFinite(scale.Y))) { return false; }
        bool flipX = (quad.Flip & SpriteEffects.FlipHorizontally) != 0;
        bool flipY = (quad.Flip & SpriteEffects.FlipVertically) != 0;
        // Unflipping the pivot can leave float noise; round it so both facings share one cached mesh.
        Vector2 origin = new(MathF.Round(flipX ? quad.Sprite.Source.Width - quad.Origin.X : quad.Origin.X, 2),
            MathF.Round(flipY ? quad.Sprite.Source.Height - quad.Origin.Y : quad.Origin.Y, 2));
        if (ItemMesh.Get(quad.Sprite.Texture, quad.Sprite.Source, origin, 1f / displayUnits)
            is not { Source: ItemMesh.MeshSource.Extruded } mesh) { return false; }
        Vector3 up = quad.BillboardUp ?? Vector3.Up;
        float cos = MathF.Cos(quad.Rotation), sin = MathF.Sin(quad.Rotation);
        Vector3 x = (quad.Right * cos + up * sin) * (flipX ? -scale.X : scale.X);
        Vector3 y = (-quad.Right * sin + up * cos) * (flipY ? -scale.Y : scale.Y);
        Matrix world = Pose(x, y, toward * (thickness / (mesh.Max.Z - mesh.Min.Z)), quad.Pivot);
        Vector3 light = batch.Lighting?.Active == true
            ? batch.Lighting.Sample(new Vector2(quad.Pivot.X, quad.Pivot.Y)) : Vector3.One;
        models!.AddSolid(mesh, world, quad.Tint, light);
        solidSprites++;
        return true;
    }

    /// <summary>
    /// One loaded ammunition layer as a solid box: the sprite's silhouette extruded back from its plane towards the
    /// wall, about as deep as the box is wide, so the front face stays where the flat sprite was.
    /// </summary>
    /// <param name="modelId">An item with a GLB (a crate on a crate shelf): that model at its own depth instead.</param>
    private bool AddAmmoBox(in SpriteQuad quad, Vector3 toward, string? modelId = null)
    {
        if (models is null) { return false; }
        bool flipX = (quad.Flip & SpriteEffects.FlipHorizontally) != 0;
        bool flipY = (quad.Flip & SpriteEffects.FlipVertically) != 0;
        Vector2 origin = new(flipX ? quad.Sprite.Source.Width - quad.Origin.X : quad.Origin.X,
            flipY ? quad.Sprite.Source.Height - quad.Origin.Y : quad.Origin.Y);
        ItemMesh? mesh = modelId is not null
            ? itemModels?.Get(modelId, quad.Sprite.Texture, quad.Sprite.Source, origin, 1f / displayUnits)
            : ItemMesh.Get(quad.Sprite.Texture, quad.Sprite.Source, origin, 1f / displayUnits) is { Source: ItemMesh.MeshSource.Extruded } extruded
                ? extruded : null;
        if (mesh is null) { return false; }

        Vector2 scale = quad.Scale * displayUnits;
        if (!(scale.X > 0f && scale.Y > 0f && float.IsFinite(scale.X) && float.IsFinite(scale.Y))) { return false; }
        Vector3 span = mesh.Max - mesh.Min;
        // Behind the sprite plane there is only the shelf back and the hull wall.
        float depth = modelId is not null
            ? span.Z * Math.Min(scale.X, scale.Y)
            : Math.Clamp(Math.Min(span.X * scale.X, span.Y * scale.Y) * 1.3f, 0.04f, MaxAmmoBoxDepth);
        // Reach back as far as the wall allows; whatever doesn't fit (up to half the box) stands out into the room.
        float room = MathF.Max(ShipInterior.HalfDepth - MathF.Abs(quad.Pivot.Z) - 0.01f, 0f);
        float front = Math.Clamp(depth - room, 0f, depth * 0.5f);
        depth = MathF.Min(depth, room + front);
        float cos = MathF.Cos(quad.Rotation), sin = MathF.Sin(quad.Rotation);
        Vector3 x = (quad.Right * cos + Vector3.Up * sin) * (flipX ? -scale.X : scale.X);
        Vector3 y = (-quad.Right * sin + Vector3.Up * cos) * (flipY ? -scale.Y : scale.Y);
        Vector3 z = toward * (depth / span.Z);
        Matrix world = Pose(x, y, z, quad.Pivot + toward * front - z * mesh.Max.Z);
        Vector3 light = batch.Lighting?.Active == true
            ? batch.Lighting.Sample(new Vector2(quad.Pivot.X, quad.Pivot.Y)) : Vector3.One;
        // Rack and shelf contents stand still: reuse their shaded vertices while nothing about them changes.
        models.AddSolid(mesh, world, quad.Tint, light, cacheStatic: true);
        return true;
    }

    private bool AddLooseModel(object item, object body, Vector3 pivot, Vector3 right, float angle)
    {
        if (!ModelsEnabled || models is null || itemPrefab(item) is not { } prefab ||
            ItemQuad(item, pivot, right, angle, fixedPlane: false) is not { } quad) { return false; }

        string id = prefabId(prefab).ToString() ?? "";
        bool spriteTool = ItemModels.UsesToolSprite(id);
        bool flipX = spriteTool ? (quad.Flip & SpriteEffects.FlipHorizontally) != 0 : bodyDir(body) < 0f;
        bool flipY = spriteTool && (quad.Flip & SpriteEffects.FlipVertically) != 0;
        RoomSprite art = quad.Sprite;
        Vector2 origin = quad.Origin;
        if (spriteTool && flipX) { origin.X = art.Source.Width - origin.X; }
        if (flipY) { origin.Y = art.Source.Height - origin.Y; }
        ItemMesh? mesh = spriteTool
            ? ItemMesh.Get(art.Texture, art.Source, origin, quad.Scale.X)
            : itemModels?.Get(id, art.Texture, art.Source, origin, quad.Scale.X);
        if (mesh is null) { return false; }

        Vector3 across = spriteTool ? right : Vector3.UnitX;
        float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
        Vector3 forward = (across * cos + Vector3.Up * sin) * (flipX ? -1f : 1f);
        Vector3 up = (-across * sin + Vector3.Up * cos) * (flipY ? -1f : 1f);
        Matrix world = Pose(forward, up, Vector3.Cross(forward, up), pivot);
        if (PlacedItemMotion(item) is { } motion) { world = motion.Apply(world.Numerics()).Xna(); }
        world = BehaviorWorld(BehaviorPoses(item), "item", world);
        Vector3 light = batch.Lighting?.Active == true ? batch.Lighting.Sample(new Vector2(pivot.X, pivot.Y)) : Vector3.One;
        models.AddSolid(mesh, world, quad.Tint, light, lighting: batch.Lighting);
        // Pick against the model's box, not the sprite's centre plane: a deep model like a crate is often seen
        // end-on, where that plane is edge-on and the crosshair would never focus (and highlight) it.
        var hitbox = new ButtonHitbox(new BoundingBox(mesh.Min, mesh.Max), Matrix.Invert(world));
        pickSurfaces.Add(new ItemSurface(item, quad.Surface(), Hitbox: hitbox));
        modelledLooseItems++;
        return true;
    }

    private bool AddItem(object item, Vector3 pivot, Vector3 right, float angle, bool fixedPlane, bool pickable = false,
        bool hiddenPick = false)
    {
        if (ItemQuad(item, pivot, right, angle, fixedPlane) is not { } quad) { return false; }
        if (SpriteItemMotion(item, pivot, right) is { } motion) { quad = ApplyItemMotion(quad, motion); }
        fallbackItems++;
        AddCharacterSprite(quad, float.NegativeInfinity);
        if (pickable)
        {
            RaySurface surface = quad.Surface();
            pickSurfaces.Add(new ItemSurface(item, hiddenPick ? HiddenPick(surface, itemDepth(item)) : surface));
        }
        return true;
    }

    /// <summary>
    /// A hidden item's flat pick moved 1 cm in front of the back-wall props it covers that vanilla draws behind it
    /// (vents included), so the model under it doesn't hide it. Unchanged when it covers none.
    /// </summary>
    private RaySurface HiddenPick(RaySurface surface, float depth)
    {
        Vector3 a = surface.Start, b = a + surface.Across, c = a + surface.Up, d = b + surface.Up;
        var min = new Vector2(MathF.Min(MathF.Min(a.X, b.X), MathF.Min(c.X, d.X)), MathF.Min(MathF.Min(a.Y, b.Y), MathF.Min(c.Y, d.Y)));
        var max = new Vector2(MathF.Max(MathF.Max(a.X, b.X), MathF.Max(c.X, d.X)), MathF.Max(MathF.Max(a.Y, b.Y), MathF.Max(c.Y, d.Y)));
        float lift = LiftOver(min, max, depth, anyProp: true);
        if (lift <= 0f) { return surface; }
        float z = -ShipInterior.HalfDepth + lift;
        return surface with { Start = new Vector3(a.X, a.Y, MathF.Max(a.Z, z)) };
    }

    private ItemMotionPose? PlacedItemMotion(object item) => itemPrefab(item) is { } prefab
        && prefabId(prefab).ToString() is { Length: > 0 } id
        ? ModelSources.ItemMotion(id)?.Sample(ItemMotionView.Placed, simulationTime(null)) : null;

    private IReadOnlyDictionary<string,ItemMotionPose>? BehaviorPoses(object item) =>
        itemPrefab(item) is { } p && ModelSources.Behavior(prefabId(p).ToString() ?? "") is { } profile
        ? profile.Evaluate(item, simulationTime(null), ModelSources.ReportProblem) : null;

    private static Matrix BehaviorWorld(IReadOnlyDictionary<string,ItemMotionPose>? poses, string target, Matrix world) =>
        poses != null && poses.TryGetValue(target,out var pose) ? pose.Apply(world.Numerics()).Xna() : world;

    private Matrix? SpriteItemMotion(object item, Vector3 pivot, Vector3 right)
    {
        var motion = PlacedItemMotion(item);
        var behavior = BehaviorPoses(item);
        if (motion == null && behavior?.ContainsKey("item") != true) { return null; }
        Matrix basis = Pose(right, Vector3.Up, Vector3.Cross(right, Vector3.Up), pivot);
        return Matrix.Invert(basis) * BehaviorWorld(behavior, "item", motion?.Apply(basis.Numerics()).Xna() ?? basis);
    }

    private static SpriteQuad ApplyItemMotion(SpriteQuad quad, Matrix transform)
    {
        Vector3 right = Vector3.TransformNormal(quad.Right, transform);
        Vector3 up = Vector3.TransformNormal(quad.BillboardUp ?? Vector3.Up, transform);
        return quad with { Pivot = Vector3.Transform(quad.Pivot, transform), Scale = quad.Scale * right.Length(),
            Right = Vector3.Normalize(right), BillboardUp = Vector3.Normalize(up) };
    }

    private SpriteQuad? ItemQuad(object item, Vector3 pivot, Vector3 right, float angle, bool fixedPlane)
    {
        if (itemSprite(item) is not { } sprite || Sprite(sprite) is not RoomSprite art) { return null; }
        Color tint = itemColor(item);
        if (tint.A == 0) { return null; }
        Vector2 origin = spriteOrigin(sprite);
        SpriteEffects flip = spriteEffects(sprite) ^ itemEffects(item);
        if (fixedPlane)
        {
            if ((flip & SpriteEffects.FlipHorizontally) != 0) { origin.X = art.Source.Width - origin.X; }
            if ((flip & SpriteEffects.FlipVertically) != 0) { origin.Y = art.Source.Height - origin.Y; }
        }
        else if (itemBody(item) is { } body && bodyDir(body) < 0f)
        {
            flip ^= SpriteEffects.FlipHorizontally;
        }
        return new SpriteQuad(art, origin, new Vector2(itemScale(item) / displayUnits), pivot, right, angle, flip, tint);
    }

    private bool IsGeometryItem(object item)
    {
        if (itemPrefab(item) is not { } prefab) { return false; }
        if (geometryItems.TryGetValue(prefab, out bool skip)) { return skip; }
        string id = prefabId(prefab).ToString() ?? "";
        skip = id.StartsWith("door", StringComparison.OrdinalIgnoreCase) ||
            id.StartsWith("hatch", StringComparison.OrdinalIgnoreCase) ||
            id.StartsWith("ductblock", StringComparison.OrdinalIgnoreCase) ||
            id == "ladder";
        geometryItems.Add(prefab, skip);
        return skip;
    }

    private string? WearableItemId(object wearable) =>
        wearableComponent(wearable) is { } component && wearableItem(component) is { } item && itemPrefab(item) is { } prefab
            ? prefabId(prefab).ToString()?.ToLowerInvariant() : null;

    private bool HasWearableModel(object wearable, string id, bool female) =>
        VanillaArt(wearableSprite(wearable)) && models!.HasItem(id, female);

    private RoomSprite? WearableArt(object wearable, object sprite, Rectangle parentRect, Point? headTile)
    {
        if (!wearableInheritSource(wearable)) { return Sprite(sprite); }
        // Vanilla resolves inherited atlas tiles during its own draw, which may be culled.
        Point? sheet = wearableSheetIndex(wearable) ?? headTile;
        return Sprite(sprite, sheet is Point index ? AtlasTile(parentRect, index) : parentRect);
    }

    /// <summary>Finds gear that needs the sprite path before any part of this character is queued.</summary>
    private string? UnsupportedGear(object character, object animation, object? head, bool human, bool female, bool modelled,
        Vector2 centre, Func<Vector2, Vector2> local, float poseScale)
    {
        foreach (object limb in limbs(animation))
        {
            if (limbRemoved(limb) || limbSevered(limb) || limbHidden(limb) && !limbProsthesis(limb) ||
                limbBody(limb) is not { } body || !bodyEnabled(body) || limbAlpha(limb) <= 0.08f ||
                limbSprite(limb) is not { } sprite) { continue; }

            foreach (object wearable in worn(limb))
            {
                if (WearableItemId(wearable) is not { } id || wearableSprite(wearable) is not { } extra) { continue; }
                if (modelled && (HasWearableModel(wearable, id, female) || LimbTypeName(limb) == "Torso" &&
                    SlungMesh(wearable, limb, poseScale) is not null)) { continue; }

                Rectangle parentRect = sourceRect(sprite);
                Point? headTile = head is not null && Equals(limbType(limb), headType) ? headSheetIndex(head).ToPoint() : null;
                if (headTile is Point tile) { parentRect = AtlasTile(parentRect, tile); }
                if (Sprite(sprite, parentRect, clipToTexture: !human) is not null &&
                    WearableArt(wearable, extra, parentRect, headTile) is not null) { return id; }
            }
        }

        foreach (object item in held(character))
        {
            if (VisibleHeldBody(item) is not { } body || Vector2.DistanceSquared(local(bodyDraw(body)), centre) > 5f) { continue; }
            string? id = itemPrefab(item) is { } prefab ? prefabId(prefab).ToString() : null;
            if (modelled && HeldEnabled && heldFailure is null && id is not null && HeldMesh(item, id) is not null) { continue; }
            if ((itemSprite(item) is { } sprite && itemColor(item).A != 0 && Sprite(sprite) is not null) || Record(item) is not null)
            {
                return string.IsNullOrEmpty(id) ? "held gear" : id;
            }
        }
        return null;
    }

    private readonly List<string> characterReport = [];
    private int characterReportFrame;

    /// <summary><c>:3d characters</c>: every character the last frame looked at, and why it was queued or skipped.</summary>
    internal string DescribeCharacters() => characterReport.Count == 0 ? "No characters scanned last frame."
        : $"{characterReport.Count} characters: " + string.Join("; ", characterReport);

    internal string DescribeModels() => RenderSettings.Force2DCharacters ? "Crew, creatures and equipped gear use 2D sprites."
        : !ModelsEnabled ? "3D character models off; humans use limb sprites."
        : models?.Describe() ?? modelsMissing ?? "3D character models load with the first ship frame.";

    /// <summary>A worn sprite's scale as the game works it out: some gear, hats above all, skips the limb's own scale.</summary>
    private float WearableSize(object wearable, object limb)
    {
        float size = wearableScale(wearable);
        if (!wearableInheritScale(wearable)) { return size; }
        if (!wearableIgnoreTextureScale(wearable)) { size *= limbTextureScale(limb); }
        // Limb.Scale is the limb's own scale times the ragdoll's.
        float own = limbParamsScale(limbParams(limb));
        if (!wearableIgnoreLimbScale(wearable)) { size *= own; }
        if (!wearableIgnoreRagdollScale(wearable)) { size *= limbScale(limb) / Math.Max(own, 0.0001f); }
        return size;
    }

    private bool HidesLimb(IEnumerable list)
    {
        foreach (object wearable in list)
        {
            if (wearableHideLimb(wearable)) { return true; }
        }
        return false;
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, System.Runtime.CompilerServices.StrongBox<bool>> seenFromBehind = new();

    /// <summary>
    /// Whether the camera's right is the world's left at this character. Looking along the submarine it is neither,
    /// so the last side is kept there instead of flickering.
    /// </summary>
    private bool SeenFromBehind(object character, float cameraRightX)
    {
        var behind = seenFromBehind.GetValue(character, _ => new System.Runtime.CompilerServices.StrongBox<bool>(cameraRightX < 0f));
        if (MathF.Abs(cameraRightX) > 0.1f) { behind.Value = cameraRightX < 0f; }
        return behind.Value;
    }

    private static (Vector3 Right, Vector3 Toward) FaceCamera(Vector3 camera, Vector3 pivot)
    {
        Vector3 toward = new(camera.X - pivot.X, 0f, camera.Z - pivot.Z);
        if (toward.LengthSquared() < 0.0001f) { toward = Vector3.UnitZ; }
        toward.Normalize();
        return (new Vector3(toward.Z, 0f, -toward.X), toward);
    }

    /// <summary>
    /// What a character is doing, for state clips: dead, ragdoll, climbing, swimming, moving (running), holding,
    /// aiming and using; and its stride from the game's leg cycle (<c>WalkPos</c>, 2π a stride), turned so it runs
    /// forward whichever way the character faces.
    /// </summary>
    private (RigStates States, float? Cycle) RigStateOf(object character, object animation, bool holding, bool aiming, bool using_)
    {
        RigStates states = RigStates.Idle;
        if (isDead?.Invoke(character) == true) { states |= RigStates.Dead; }
        if (isUnconscious?.Invoke(character) == true || isRagdolled?.Invoke(character) == true) { states |= RigStates.Ragdoll; }
        if (isClimbing(animation)) { states |= RigStates.Climb; }
        bool swimming = inWater?.Invoke(character) == true;
        if (swimming) { states |= RigStates.Swim; }
        if (targetMovement?.Invoke(animation) is { } movement && movement.LengthSquared() > 0.01f)
        {
            states |= RigStates.Walk;
            if (movingFast?.Invoke(animation) == true) { states |= RigStates.Run; }
        }
        if (holding) { states |= RigStates.Hold; }
        if (holding && aiming) { states |= RigStates.Aim; }
        if (holding && using_) { states |= RigStates.Use; }
        float? cycle = null;
        if (walkPos?.Invoke(animation) is { } pos && float.IsFinite(pos))
        {
            float stride = -pos * (animationDir(animation) < 0f ? -1f : 1f) / MathHelper.TwoPi;
            cycle = stride - MathF.Floor(stride);
        }
        return (states, cycle);
    }

    /// <summary>The characters with a chat speech bubble showing this frame.</summary>
    private void CollectSpeakers()
    {
        speakers.Clear();
        if (speechBubbleList?.GetValue(null) is not IEnumerable bubbles) { return; }
        foreach (object bubble in bubbles)
        {
            if (bubbleSpeaker!.GetValue(bubble) is { } speaker) { speakers.Add(speaker); }
        }
    }

    /// <summary>
    /// A character's cursor as a scene point at its depth, turned with its body like the limbs: what NPCs aim at and
    /// look towards. Null when it is not set or not near the character.
    /// </summary>
    private Vector3? CursorLook(object character, Func<Vector2, Vector2> toLocal, Vector2 centre, float depth, in Matrix turn)
    {
        if (cursorWorld is null) { return null; }
        Vector2 local = toLocal(cursorWorld(character));
        float distance = Vector2.Distance(local, centre);
        if (!float.IsFinite(distance) || distance < 0.3f || distance > 20f) { return null; }
        return Vector3.Transform(new Vector3(local, depth), turn);
    }

    private static Func<object?, T> Bind<T>(Type type, string name)
    {
        var instance = Expression.Parameter(typeof(object), "instance");
        Expression member;
        if (AccessTools.Property(type, name) is { GetMethod: { } getter } property)
        {
            member = Expression.Property(getter.IsStatic ? null : Expression.Convert(instance, property.DeclaringType!), property);
        }
        else if (AccessTools.Field(type, name) is { } field)
        {
            member = Expression.Field(field.IsStatic ? null : Expression.Convert(instance, field.DeclaringType!), field);
        }
        else
        {
            throw new MissingMemberException(type.FullName, name);
        }
        return Expression.Lambda<Func<object?, T>>(Expression.Convert(member, typeof(T)), instance).Compile();
    }
}
