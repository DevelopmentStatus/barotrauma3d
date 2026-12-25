using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Barotrauma3D.Gameplay;

namespace Barotrauma3D.Rendering;

internal sealed class SmokeRenderer
{
    private enum ViewMode { Vanilla, Cube, FirstPerson, EngineRoom, Ship }

    private static SmokeRenderer? active;
    private readonly Assembly assembly;
    private readonly Func<double> itemMotionTime;
    private readonly object gameScreen;
    private readonly Func<bool> hasConnection;
    private readonly PropertyInfo selectedScreen;
    private readonly PropertyInfo gameSession;
    private readonly PropertyInfo loadedLevel, startOutpost, mainSub, controlled, hullOwner, subInfo, isOutpost, subName, removed;
    private readonly FieldInfo currentHull;
    private readonly FieldInfo connectedDockingPorts;
    private readonly PropertyInfo dockingLocked, dockingTarget;
    private readonly PropertyInfo endOutpost, subWorldPosition, subBorders;
    private readonly Func<object?> loadedSubs;
    private readonly HashSet<object> failedInteriors = new(ReferenceEqualityComparer.Instance);
    private readonly float displayUnitsPerMetre;
    private object? roundLevel;
    private object? interior;
    private object? dockedOutpost, dockingPort, targetPort;
    private string interiorName = "";
    private readonly VertexPositionTexture[] vertices;
    private readonly short[] indices;
    private readonly FirstPersonCamera? camera;
    private GameplayAdapter? gameplay;
    private WorldMarkers? worldMarkers;
    private InteractionLabels3D? interactionLabels;
    private Matrix shipViewProjection;
    private readonly VertexPositionTexture[] sceneVertices;
    private readonly short[] sceneIndices;
    private readonly PropertyInfo vertexShader;
    private readonly PropertyInfo pixelShader;
    private readonly FieldInfo vertexBuffers;
    private readonly MethodInfo getVertexBindings;
    private GraphicsDevice? device;
    private RenderTarget2D? target;
    private BasicEffect? effect;
    private AlphaTestEffect? cutout;
    private DualTextureEffect? lit;
    private ShipLighting? lighting;
    private bool lightingEnabled = true;
    private bool itemLightsEnabled = true;
    private string? lightingFailure;
    private Texture2D? checkerboard;
    private SpriteBatch? compositor;
    private Texture2D? solidPixel;
    private MeshBuffers? cubeMesh;
    private MeshBuffers? sceneMesh;
    private EngineRoomAssets? roomAssets;
    private EngineRoom? room;
    private ShipInterior? ship;
    private readonly Dictionary<object, NearbyInterior> nearbyInteriors = new(ReferenceEqualityComparer.Instance);
    private readonly List<(object Submarine, NearbyInterior Scene, Vector3 Offset)> visibleInteriors = [];
    /// <summary>Debug (<c>:3d nearby on|off</c>): draw other subs, stations and wrecks near this one.</summary>
    private bool nearbyEnabled = true;
    private readonly List<(ShipInterior Ship, Vector3 Offset, IReadOnlyList<ItemSurface>? Items)> nearbyPicks = [];
    private ExteriorLevel? exteriorLevel;
    private ExteriorRenderer? exterior;
    private VolumetricBeams? volumetricBeams;
    private readonly List<ItemLights.Light> beamLights = [];
    private string? exteriorFailure;
    private MarineSnow? snow;
    private WaterParticleLayers? waterLayers;
    private bool waterLayersEnabled = true;
    private bool snowEnabled = true;
    private string? snowFailure;
    private AmbientCreatures? creatures;
    private object? creatureLevel;
    private bool creaturesEnabled = true;
    private string? creatureFailure;
    private EntitySprites? entitySprites;
    private bool spritesEnabled = true;
    private string? spriteFailure;
    private WaterRenderer3D? water;
    private ShipInterior? waterShip;
    private bool waterEnabled = true;
    private string? waterFailure;
    private float waterTime;
    private bool underwaterFrame;
    private ParticleRenderer3D? particles3d;
    private bool vfxEnabled = true;
    private string? vfxFailure;
    private ViewMode mode;
    private ViewMode lastMode;
    private bool toggle3DWasDown;
    /// <summary>The current round has had its <see cref="RenderSettings.StartIn3D"/> check; cleared on a new level or off the game screen.</summary>
    private bool roundEntered;
    private TextureAudit? textureAudit;
    private bool mapFrameReady;
    /// <summary><c>:3d viewer</c>: the model viewer, made on first use.</summary>
    private ModelViewer? viewer;
    private Matrix vrCameraView;
    private ViewMode? modeBeforeVr;

    internal static bool VrLadderAvailable => active?.gameplay?.LadderAvailable == true;
    internal static Vector3? FindVrRung(Vector3 hand) => active?.ship?.NearestVrRung(hand);
    internal static (string Label, Vector3 Position, bool Reachable)? VrPrompt => active?.gameplay?.VrPrompt;

    internal static (Vector3 Position, float Remaining)? FindVrRepairTarget(Matrix aim)
    {
        if (active?.ship is not { Layout.Damage: { } damage } interior) { return null; }
        const float reach = 2f;
        float distance = interior.Cast(aim.Translation, aim.Forward, reach);
        if (distance >= reach) { return null; }
        Vector3 point = aim.Translation + aim.Forward * distance;
        if (damage.Nearest(new Vector2(point.X, point.Y)) is not { Distance: <= 0.18f, Ratio: > 0.002f } section) { return null; }
        return (point, Math.Clamp(section.Ratio, 0f, 1f));
    }

    internal static Vector3 ClampVrReach(Vector3 origin, Vector3 target)
    {
        Vector3 displacement = target - origin;
        float distance = displacement.Length();
        if (active?.ship is not { } interior || distance < 0.001f) { return target; }
        Vector3 direction = displacement / distance;
        float reach = interior.Cast(origin, direction, distance);
        return reach < distance ? origin + direction * MathF.Max(0f, reach - 0.035f) : target;
    }
    private bool capturePending;
    /// <summary>Set when <see cref="ModelSources"/> reloads; the next 3D frame drops every loaded model.</summary>
    private volatile bool modelsChanged;
    private bool worldCapturePending;
    private double angle;
    private int frames;
    private string? failure;

    private SmokeRenderer(Assembly assembly, object gameScreen, Func<bool> hasConnection, PropertyInfo selectedScreen, PropertyInfo gameSession)
    {
        this.assembly = assembly;
        this.gameScreen = gameScreen;
        this.hasConnection = hasConnection;
        this.selectedScreen = selectedScreen;
        this.gameSession = gameSession;
        Type TypeOf(string name) => assembly.GetType($"Barotrauma.{name}", throwOnError: true)!;
        FieldInfo motionClock = AccessTools.Field(TypeOf("Timing"), "TotalTimeUnpaused");
        itemMotionTime = () => (double)motionClock.GetValue(null)!;
        Type level = TypeOf("Level"), sub = TypeOf("Submarine"), character = TypeOf("Character"), entity = TypeOf("Entity");
        loadedLevel = AccessTools.Property(level, "Loaded");
        startOutpost = AccessTools.Property(level, "StartOutpost");
        endOutpost = AccessTools.Property(level, "EndOutpost");
        mainSub = AccessTools.Property(sub, "MainSub");
        subWorldPosition = AccessTools.Property(sub, "WorldPosition");
        subBorders = AccessTools.Property(sub, "Borders");
        PropertyInfo? loadedProperty = AccessTools.Property(sub, "Loaded");
        FieldInfo? loadedField = loadedProperty is null ? AccessTools.Field(sub, "loaded") : null;
        loadedSubs = () => loadedProperty?.GetValue(null) ?? loadedField?.GetValue(null);
        displayUnitsPerMetre = (float)AccessTools.Field(TypeOf("Physics"), "DisplayToSimRation").GetRawConstantValue()!;
        controlled = AccessTools.Property(character, "Controlled");
        currentHull = AccessTools.Field(character, "CurrentHull");
        hullOwner = AccessTools.Property(entity, "Submarine");
        removed = AccessTools.Property(entity, "Removed");
        subInfo = AccessTools.Property(sub, "Info");
        isOutpost = AccessTools.Property(subInfo.PropertyType, "IsOutpost");
        subName = AccessTools.Property(subInfo.PropertyType, "Name");
        connectedDockingPorts = AccessTools.Field(sub, "ConnectedDockingPorts");
        Type port = TypeOf("Items.Components.DockingPort");
        dockingLocked = AccessTools.Property(port, "IsLocked");
        dockingTarget = AccessTools.Property(port, "DockingTarget");
        (vertices, indices) = CubeGeometry.Create();
        try { camera = new FirstPersonCamera(assembly); }
        catch (Exception error) { TestLog.Write($"First-person camera unavailable. {error}"); }
        (sceneVertices, sceneIndices) = camera is null ? ([], []) : CameraTestScene.Create(vertices, indices);
        lastMode = camera is null ? ViewMode.Cube : ViewMode.Ship;
        Type graphics = typeof(GraphicsDevice);
        vertexShader = AccessTools.Property(graphics, "VertexShader") ?? throw new MissingMemberException("GraphicsDevice.VertexShader");
        pixelShader = AccessTools.Property(graphics, "PixelShader") ?? throw new MissingMemberException("GraphicsDevice.PixelShader");
        vertexBuffers = AccessTools.Field(graphics, "_vertexBuffers") ?? throw new MissingMemberException("GraphicsDevice._vertexBuffers");
        getVertexBindings = AccessTools.Method(vertexBuffers.FieldType, "Get", Type.EmptyTypes)
            ?? throw new MissingMethodException(vertexBuffers.FieldType.FullName, "Get");
        ModelSources.Changed += OnModelsChanged;
    }

    private void OnModelsChanged() => modelsChanged = true;

    /// <summary>Drops the loaded character, item and prop models; they load again from <see cref="ModelSources"/>.</summary>
    private void ReloadModels()
    {
        entitySprites?.Dispose();
        entitySprites = null;
        ReleaseInteriorResources();
        TestLog.Write("3D models dropped after a model source reload; they load again as they are drawn.");
    }

    internal static SmokeRenderer? TryInstall(Assembly game, Func<bool> hasConnection)
    {
        try
        {
            Type main = game.GetType("Barotrauma.GameMain", throwOnError: true)!;
            Type screen = game.GetType("Barotrauma.Screen", throwOnError: true)!;
            FieldInfo gameScreen = AccessTools.Field(main, "GameScreen");
            var renderer = new SmokeRenderer(game, gameScreen.GetValue(null)!, hasConnection,
                AccessTools.Property(screen, "Selected"), AccessTools.Property(main, "GameSession"));
            MethodInfo map = AccessTools.DeclaredMethod(gameScreen.FieldType, "DrawMap", [typeof(GraphicsDevice), typeof(SpriteBatch), typeof(double)])
                ?? throw new MissingMethodException("GameScreen.DrawMap(GraphicsDevice, SpriteBatch, double)");
            MethodInfo draw = AccessTools.DeclaredMethod(main, "Draw", [typeof(GameTime)])
                ?? throw new MissingMethodException("GameMain.Draw(GameTime)");
            if (map.IsStatic || draw.IsStatic || map.ReturnType != typeof(void) || draw.ReturnType != typeof(void))
            {
                throw new InvalidOperationException("Unexpected client draw signatures.");
            }

            var harmony = new Harmony("barotrauma3d.render-smoke");
            harmony.Patch(map, prefix: Patch(nameof(BeforeMap)), postfix: Patch(nameof(AfterMap)),
                transpiler: Patch(nameof(InsertBeforeGrain)));
            harmony.Patch(draw, postfix: Patch(nameof(AfterFrame)));
            try { FrameProfile.Install(game, harmony); }
            catch (Exception error) { TestLog.Write($"Frame profiling unavailable (:3d profile). {error.GetBaseException().Message}"); }
            try { ItemUseObservation.Install(game, harmony); }
            catch (Exception error) { TestLog.Write($"Stock guitar keeps Classic use visuals. {error.GetBaseException().Message}"); }
            try { FarCharacterPhysics.Install(game, harmony); }
            catch (Exception error) { TestLog.Write($"Far characters keep vanilla's simple physics. {error.GetBaseException().Message}"); }
            try { HeadLook.Install(game, harmony); }
            catch (Exception error) { TestLog.Write($"Head follows look unavailable; heads keep vanilla's angle. {error.GetBaseException().Message}"); }
            try { TextureAudit.Install(game, harmony); }
            catch (Exception error) { TestLog.Write($"Could not hook stock texture draws for auditing. {error.GetBaseException().Message}"); }
            try { ItemParticleSource.Install(game, harmony); }
            catch (Exception error) { TestLog.Write($"Loose item particles keep the room spread. {error.GetBaseException().Message}"); }
            try { ModelViewer.Install(game, harmony, gameScreen.FieldType); }
            catch (Exception error) { TestLog.Write($"Model viewer could not pause the round (:3d viewer still draws). {error.GetBaseException().Message}"); }
            if (renderer.camera is { } camera)
            {
                renderer.gameplay = GameplayAdapter.Install(game, camera, () => renderer.IsPlaying);
                GamepadInput.Install(game, () => camera.PadBlocked);
                renderer.worldMarkers = WorldMarkers.TryInstall(game, harmony, renderer.displayUnitsPerMetre);
                if (renderer.worldMarkers is not null)
                {
                    renderer.interactionLabels = InteractionLabels3D.TryInstall(game, harmony,
                        () => renderer.worldMarkers, () => camera.MouseCaptured);
                }
                try { CaveWallVfx.Install(game, harmony, renderer.displayUnitsPerMetre, renderer.ProjectCaveImpact); }
                catch (Exception error) { TestLog.Write($"Cave wall impact effects unavailable. {error.GetBaseException().Message}"); }
            }
            active = renderer;
            TestLog.Write($"3D renderer ready. First-person camera available: {renderer.camera is not null}.");
            return renderer;
        }
        catch (Exception error)
        {
            TestLog.Write($"3D renderer hook unavailable. {error}");
            return null;
        }
    }

    internal void Shutdown()
    {
        active = null;
        TextureAudit.Drawing3D = null;
        TextureAudit.DrawingStock = null;
        SetMode(ViewMode.Vanilla);
        if (device is not null) { device.DeviceResetting -= OnDeviceResetting; }
        ModelSources.Changed -= OnModelsChanged;
        viewer?.Dispose();
        viewer = null;
        ReleaseResources();
    }

    /// <summary>
    /// Shows <paramref name="target"/> in 3D without controlling them (Character.Controlled stays as the caller
    /// leaves it). Used by other mods through <c>ViewApi</c>.
    /// </summary>
    internal void StartSpectating(object target)
    {
        SetMode(ViewMode.Ship);
        gameplay?.Suspend();
        camera!.StartSpectating(target);
    }

    internal void FollowSpectatorTarget(object target) => camera!.FollowSpectatorTarget(target);

    internal bool IsSpectating => camera?.Spectating == true;

    internal void StopSpectating(bool keepView = false) => camera?.StopSpectating(keepView);

    internal string Command(string command)
    {
        switch (command)
        {
            case "on": SetMode(lastMode); break;
            case "off": SetMode(ViewMode.Vanilla); break;
            case "toggle": Toggle(); break;
            case "cube": SetMode(ViewMode.Cube); break;
            case "camera":
                if (camera is null) { return "The first-person camera is unavailable on this build."; }
                SetMode(ViewMode.FirstPerson);
                break;
            case "room":
                if (camera is null) { return "The first-person camera is unavailable on this build."; }
                SetMode(ViewMode.EngineRoom);
                break;
            case "roominfo": return room?.Describe() ?? "Select :3d room first to load the engine-room geometry.";
            case "ship":
                if (camera is null) { return "The first-person camera is unavailable on this build."; }
                SetMode(ViewMode.Ship);
                break;
            case "shipinfo": return ship?.Describe(interiorName) ?? "Select :3d ship first to load the interior geometry.";
            case "glass surfaces": return ship?.DescribeGlassSurfaces() ?? "Select :3d ship first to load the interior geometry.";
            case "exterior": return exterior?.Describe() ?? exteriorFailure ?? "Select :3d ship to stream the exterior.";
            case "exterior hazards": return exterior?.DescribeHazards() ?? exteriorFailure ?? "Select :3d ship to stream the exterior.";
            case "exterior snow":
                return snowFailure is not null ? $"Marine snow disabled after an error: {snowFailure}"
                    : snow?.Describe() ?? (snowEnabled ? "Marine snow on; it appears outside the hull." : "Marine snow off.");
            case "exterior snow on":
            case "exterior snow off":
                snowEnabled = command == "exterior snow on";
                if (snowEnabled) { snowFailure = null; }
                if (snow is not null) { snow.Enabled = snowEnabled; }
                return snowEnabled ? "Marine snow on." : "Marine snow off.";
            case "water":
                return RenderSettings.DescribeWater() + FormattableString.Invariant(
                    $" Exterior lamps last frame: {exteriorLamps.Count(l => l.Label == "searchlight")} searchlights, {exteriorLamps.Count} in all.");
            case "exterior layers":
                return waterLayers?.Describe() ?? (waterLayersEnabled ? "Water particle layers on; they appear outside the hull." : "Water particle layers off.");
            case "exterior layers on":
            case "exterior layers off":
                waterLayersEnabled = command == "exterior layers on";
                if (waterLayers is not null) { waterLayers.Enabled = waterLayersEnabled; }
                return waterLayersEnabled ? "Water particle layers on." : "Water particle layers off.";
            case "exterior fish":
                return creatureFailure is not null ? $"Ambient creatures disabled after an error: {creatureFailure}"
                    : creatures?.Describe() ?? (creaturesEnabled ? "Ambient creatures on; they appear in the open water outside." : "Ambient creatures off.");
            case "exterior fish on":
            case "exterior fish off":
                creaturesEnabled = command == "exterior fish on";
                if (creaturesEnabled) { creatureFailure = null; }
                else { ReleaseCreatures(); }
                return creaturesEnabled ? "Ambient creatures on." : "Ambient creatures off.";
            case "exterior reload":
                exterior?.Dispose();
                exterior = null;
                exteriorFailure = null;
                return "Exterior cache cleared. Nearby chunks will stream on the next ship frame.";
            case "sprites": return spriteFailure is not null
                ? $"Sprite layer disabled after an error: {spriteFailure}"
                : !spritesEnabled ? "Sprite layer is off." : entitySprites?.Describe() ?? "Select :3d ship first.";
            case "sprites off": spritesEnabled = false; return "Sprite layer off.";
            case "sprites on": spritesEnabled = true; spriteFailure = null; return "Sprite layer on.";
            case "sprites dump":
                if (entitySprites is null || camera is null) { return "Select :3d ship first."; }
                entitySprites.QueueDump(new Vector2(camera.Position.X, camera.Position.Y));
                return "Logging recorded layers of items within 3 m on the next frame.";
            case "models": return entitySprites?.DescribeModels() ?? "Select :3d ship first.";
            case "extensions": return ModelSources.Describe();
            case "textures": return ModelSources.DescribeTextures(null);
            case var textures when textures.StartsWith("textures ", StringComparison.Ordinal):
                return ModelSources.DescribeTextures(textures["textures ".Length..].Trim());
            case "extensions list":
                {
                    int count = 0;
                    foreach (string line in ModelSources.DescribeEntries()) { TestLog.Write(line); count++; }
                    foreach (ModelSources.Source source in ModelSources.Sources) { TestLog.Write($"source {source.Name}: {source.Models}"); }
                    return $"Wrote {count} mod entries and {ModelSources.Sources.Count} model sources to the log. " + ModelSources.Describe();
                }
            case "extensions problems":
                return ModelSources.Problems is { Count: > 0 } problems ? string.Join(" | ", problems) : "No problems reading the mods' 3D files.";
            case "reload":
            case "models reload":
            case "extensions reload":
                ModelSources.Reload();
                return "Model sources reloaded; models load again on the next 3D frame. " + ModelSources.Describe();
            case "characters": return FarCharacterPhysics.Describe() + " " + (entitySprites?.DescribeCharacters() ?? "Select :3d ship first.");
            case "nearby on":
            case "nearby off":
                nearbyEnabled = command == "nearby on";
                return $"Nearby subs, stations and wrecks {(nearbyEnabled ? "drawn" : "hidden")}.";
            case "nearby":
                return $"Nearby subs, stations and wrecks {(nearbyEnabled ? "drawn" : "hidden")}; {visibleInteriors.Count} drawn last frame" +
                    (visibleInteriors.Count > 0 ? $": {string.Join(", ", visibleInteriors.Select(v => subName.GetValue(subInfo.GetValue(v.Submarine))))}." : ".");
            case "characters physics on":
            case "characters physics off":
                FarCharacterPhysics.Enabled = command == "characters physics on";
                return FarCharacterPhysics.Describe();
            case "models on":
            case "models off":
                if (entitySprites is null) { return "Select :3d ship first."; }
                entitySprites.ModelsEnabled = command == "models on";
                return entitySprites.DescribeModels();
            case "lod": return entitySprites?.DescribeModels() ?? "Select :3d ship first.";
            case "lod on":
            case "lod off":
                CharacterModels.LodEnabled = command == "lod on";
                return CharacterModels.LodEnabled ? "Creature levels of detail on." : "Creature levels of detail off; every creature uses its full model.";
            case "rooms dump":
                if (ship is null) { return "Select :3d ship first."; }
                foreach (string line in ship.Rooms.Dump()) { TestLog.Write(line); }
                return "Wrote every room and portal to the test log.";
            case "rooms": return ship is null || camera is null ? "Select :3d ship first." : ship.Rooms.Describe(camera.Position);
            case "instancing on":
            case "instancing off":
                PropModels.InstancingEnabled = command == "instancing on";
                return PropModels.InstancingEnabled ? "Instanced props on." : "Instanced props off; props are transformed on the CPU.";
            case "recordcache on":
            case "recordcache off":
                EntitySprites.RecordCacheEnabled = command == "recordcache on";
                return EntitySprites.RecordCacheEnabled ? "Static item draw cache on." : "Static item draw cache off; every item is recorded every frame.";
            case "solidcache on":
            case "solidcache off":
                CharacterModels.SolidCacheEnabled = command == "solidcache on";
                return CharacterModels.SolidCacheEnabled ? "Rack contents reuse their shaded models." : "Rack contents are transformed and shaded every frame.";
            case "occlusion on":
            case "occlusion off":
                OcclusionCull.Enabled = command == "occlusion on";
                if (!OcclusionCull.Enabled) { OcclusionCull.Clear(); }
                return OcclusionCull.Enabled ? "Occlusion queries on." : "Occlusion queries off.";
            case "portals on":
            case "portals off":
                ViewCull.PortalsEnabled = command == "portals on";
                return ViewCull.PortalsEnabled ? "Portal culling on." : "Portal culling off; frustum culling only.";
            case "cull": return ViewCull.Describe();
            case "cull on":
            case "cull off":
                ViewCull.Enabled = command == "cull on";
                return ViewCull.Enabled ? "Frustum culling on." : "Frustum culling off; everything in range is drawn.";
            case "skinning": return CharacterModels.GpuSkinning ? "Character and creature models skin on the GPU (when the effect builds)." : "Character and creature models skin on the CPU.";
            case "skinning gpu":
            case "skinning cpu":
                CharacterModels.GpuSkinning = command == "skinning gpu";
                return CharacterModels.GpuSkinning ? "GPU skinning on." : "CPU skinning on.";
            case "springs": return entitySprites?.Models?.DescribeSprings() ?? (CharacterModels.SpringsEnabled ? "Spring bones swing." : "Spring bones hold their exported pose.");
            case "springs on":
            case "springs off":
                CharacterModels.SpringsEnabled = command == "springs on";
                return CharacterModels.SpringsEnabled ? "Spring bones on." : "Spring bones off: they hold their exported pose.";
            case "console close":
            {
                // The console opens itself on startup errors, and an open console pauses a single-player round.
                Type? console = assembly.GetType("Barotrauma.DebugConsole");
                if (console is null || HarmonyLib.AccessTools.Property(console, "IsOpen")?.GetValue(null) is not bool open) { return "DebugConsole.IsOpen not found."; }
                if (open) { HarmonyLib.AccessTools.Method(console, "Toggle")?.Invoke(null, null); }
                return open ? "Debug console closed; the round runs (commands still arrive through the command file)." : "The debug console was already closed.";
            }
            case "clips": return entitySprites?.Models?.DescribeClips() ?? "Select :3d ship first.";
            case "clips on":
            case "clips off":
                CharacterModels.ClipsEnabled = command == "clips on";
                return CharacterModels.ClipsEnabled ? "State clips on." : "State clips off: extra bones hold their exported pose.";
            case var forceClip when forceClip.StartsWith("clips force ", StringComparison.Ordinal):
                string forcedName = forceClip["clips force ".Length..];
                if (forcedName == "none") { CharacterModels.ForcedClip = null; return "Clips follow each character's state again."; }
                if (!Enum.TryParse(forcedName, ignoreCase: true, out RigStates forcedState) || forcedState == RigStates.None ||
                    System.Numerics.BitOperations.PopCount((uint)forcedState) != 1)
                {
                    return $"Unknown state {forcedName}; use one of {string.Join(", ", CharacterModels.ClipPriority.Select(s => s.ToString().ToLowerInvariant()))} or none.";
                }
                CharacterModels.ForcedClip = forcedState;
                return $"Every rig plays its {forcedState.ToString().ToLowerInvariant()} clip (or the one it falls back to).";
            case "drivers": return entitySprites?.Models?.DescribeDrivers() ?? "Select :3d ship first.";
            case "drivers on":
            case "drivers off":
                CharacterModels.DriversEnabled = command == "drivers on";
                return CharacterModels.DriversEnabled ? "Look, blink, grip and talk drivers on." : "Look, blink, grip and talk drivers off: those bones hold their exported pose.";
            case "drivers talk on":
            case "drivers talk off":
                CharacterModels.TestTalk = command == "drivers talk on";
                return CharacterModels.TestTalk ? "Test: the local player counts as talking." : "Test talking off.";
            case "drivers hold grip":
            case "drivers hold blink":
            case "drivers hold talk":
            case "drivers hold none":
                CharacterModels.HeldDriver = Enum.TryParse(command["drivers hold ".Length..], ignoreCase: true, out BoneDriver held) ? held : null;
                return CharacterModels.HeldDriver is { } kind ? $"Every {kind.ToString().ToLowerInvariant()} bone sits in its named pose." : "Drivers move freely again.";
            case "creatures":
                if (entitySprites is null) { return "Select :3d ship first."; }
                return (entitySprites.CreatureModelsEnabled ? "Creatures with a 3D model use it. " : "Creature models off. ") +
                    (entitySprites.SolidCreatures ? "Other creatures are extruded solid limbs." : "Other creatures are camera-facing billboard sprites.") +
                    " " + entitySprites.DescribeModels();
            case "creatures models":
            case "creatures sprites":
                if (entitySprites is null) { return "Select :3d ship first."; }
                entitySprites.CreatureModelsEnabled = command == "creatures models";
                return entitySprites.CreatureModelsEnabled ? "Creatures with a 3D model use it. " + entitySprites.DescribeModels() : "Creature models off; creatures use sprites.";
            case "creatures solid":
            case "creatures billboard":
                if (entitySprites is null) { return "Select :3d ship first."; }
                entitySprites.SolidCreatures = command == "creatures solid";
                return entitySprites.SolidCreatures ? "Creatures are extruded solid limbs." : "Creatures are camera-facing billboard sprites.";
            case "props": return ship?.Props?.Describe() ??
                (PropModels.Enabled ? "No 3D props loaded (select :3d ship, or check ModFiles/Models/Props)." : "3D props off; doors, hatches, ladders and wall items use sprites.");
            case "roomdepth":
                return FormattableString.Invariant($"Rooms are {2 * ShipInterior.HalfDepth:F2} m deep. Use :3d roomdepth <metres> (2-8).");
            case "props on":
            case "props off":
                PropModels.Enabled = command == "props on";
                // The wall and deck cuts depend on the frames, so the ship geometry is rebuilt.
                ReleaseInteriorResources();
                return PropModels.Enabled ? "3D props on; the ship rebuilds on the next frame." : "3D props off; the ship rebuilds with sprites on the next frame.";
            case var walk when walk.StartsWith("walk ", StringComparison.Ordinal):
            case "target":
            case "aim":
            case "controls on":
            case "controls off":
                return gameplay?.Command(command) ?? "The 3D gameplay hooks are unavailable.";
            case "labels":
            case "labels hold":
            case "labels release":
                return interactionLabels?.Command(command) ?? "The 3D interaction labels are unavailable (see the test log).";
            case var wiring when wiring.StartsWith("wiring", StringComparison.Ordinal):
                string report = gameplay?.Command(command) ?? "The 3D gameplay hooks are unavailable.";
                return command == "wiring" && entitySprites is not null ? $"{report} {entitySprites.DescribeWireDebug()}" : report;
            case "capture":
                capturePending = true;
                return "Queued a capture of the next complete frame.";
            case "capture world":
                if (mode != ViewMode.Ship) { return "Select :3d ship first."; }
                worldCapturePending = true;
                return "Queued a capture of the next 3D ship frame without the HUD.";
            case "audit":
                if (!IsPlaying) { return "Start an offline round to capture a texture audit."; }
                textureAudit = new TextureAudit(assembly) { View = $"View: {mode}" };
                SpriteRecorder.Install();
                return "Queued a texture audit of the next complete frame.";
            case "profile": return FrameProfile.Describe();
            case "profile reset":
                FrameProfile.Reset();
                return "Frame profile reset; :3d profile reports the averages from here.";
            case "memory":
                if (device is null) { return "No graphics device yet."; }
                return MemoryReport.Describe(device, entitySprites?.DescribeCaches());
            case "memory gc":
                if (device is null) { return "No graphics device yet."; }
                return MemoryReport.Describe(device, entitySprites?.DescribeCaches(), collect: true);
            case "status": break;
            default:
                string[] words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.FirstOrDefault() == "viewer")
                {
                    // It pauses the round (GameScreen.Update), which a client on a server must not do.
                    if (hasConnection()) { return "The model viewer is single-player only: it pauses the round while open."; }
                    if (!IsPlaying) { return "Start a round first; the model viewer opens over it."; }
                    viewer ??= new ModelViewer(assembly, displayUnitsPerMetre);
                    return viewer.Command(words[1..]);
                }
                if (words.FirstOrDefault() == "door") { return DoorCommand(words); }
                if (words.FirstOrDefault() == "lighting") { return LightingCommand(words); }
                if (words.FirstOrDefault() == "water") { return WaterCommand(words); }
                if (words.FirstOrDefault() == "vfx") { return VfxCommand(words); }
                if (words.FirstOrDefault() == "damage") { return DamageCommand(words); }
                if (words.FirstOrDefault() == "pad") { return GamepadInput.Command(words); }
                if (words is ["head"])
                {
                    // RenderSettings.HeadFollowsLook; in the test launcher turn it off with :3d lighting set HeadFollowsLook 0.
                    string local = entitySprites?.PlayerView is { } view
                        ? FormattableString.Invariant($" View: head turn {MathHelper.ToDegrees(view.HeadYaw):F1}°, pitch {(view.HeadPitch is float p ? MathHelper.ToDegrees(p).ToString("F1", CultureInfo.InvariantCulture) + "°" : "not followed")}.")
                        : " No 3D player view.";
                    return HeadLook.Describe(entitySprites?.PlayerView?.Actor) + local;
                }
                if (words is ["garden"])
                {
                    return entitySprites?.GardenCommand() ?? "Select :3d ship first.";
                }
                if (words is ["flora"])
                {
                    return entitySprites?.FloraCommand() ?? "Select :3d ship first.";
                }
                if (words is ["prosthetic"])
                {
                    return entitySprites?.ProstheticCommand() ?? "Select :3d ship first.";
                }
                if (words.FirstOrDefault() == "hold")
                {
                    if (entitySprites is null) { return "Select :3d ship first."; }
                    string reply = entitySprites.HoldCommand(words);
                    if (!entitySprites.HeldEnabled && camera is not null) { camera.HoldingItem = false; }
                    return reply;
                }
                if (words is ["roomdepth", var depthText])
                {
                    if (!float.TryParse(depthText, NumberStyles.Float, CultureInfo.InvariantCulture, out float metres) ||
                        !float.IsFinite(metres) || metres < 2f || metres > 8f)
                    {
                        return "Use :3d roomdepth <metres>, from 2 to 8.";
                    }
                    ShipInterior.HalfDepth = metres / 2;
                    ReleaseInteriorResources();
                    return FormattableString.Invariant($"Rooms are now {metres:F2} m deep; the ship rebuilds on the next frame.");
                }
                if (words.FirstOrDefault() == "portal")
                {
                    return ship?.DescribePortal(words) ?? "Select :3d ship first to load the ship geometry.";
                }
                if (words.FirstOrDefault() is "pose" or "look" or "depth" or "move" or "mouse" or "view" or "boom" or "shoulder" or "bodyturn" or "turret")
                {
                    return IsCameraMode(mode) && camera is not null
                        ? camera.Command(words)
                        : "Enable :3d ship, :3d room, or :3d camera first.";
                }
                return "Use :3d viewer [model], ship, shipinfo, exterior (hazards, reload, snow on/off, fish on/off), portal, sprites, models, hold, props, roomdepth, lighting, water, target, aim, controls on/off, pad, garden, room, camera, cube, off, toggle, status, capture, audit, pose, look, depth, mouse, view, boom, shoulder, bodyturn, turret, or vfx.";
        }

        return $"View: {mode}. 3D frames: {frames}." +
            (failure is null ? "" : $" Last error: {failure}");
    }

    private long playerViewAt = long.MinValue;

    /// <summary>
    /// The local player's view as the renderer posed the body in its latest frame, or null when the 3D camera view
    /// hasn't drawn in the last quarter second (3D off, 2D map, menus). The optional server relay sends this.
    /// </summary>
    internal PlayerViewState? LivePlayerView =>
        entitySprites?.PlayerView is { } view && Environment.TickCount64 - playerViewAt < 250 ? view : null;

    private bool IsPlaying =>ReferenceEquals(selectedScreen.GetValue(null), gameScreen) &&
        gameSession.GetValue(null) is not null && (!hasConnection() || RenderSettings.AllowMultiplayer);

    private bool periscopeIn2D;

    /// <summary>
    /// <see cref="RenderSettings.Periscopes2D"/>: the viewer is on a periscope, so this frame stays stock 2D (as with the
    /// 3D toggle key) and the 3D view resumes when they leave it. The ship stays built in the meantime.
    /// </summary>
    private bool PeriscopeIn2D()
    {
        bool now = RenderSettings.Periscopes2D && IsCameraMode(mode) && camera?.ViewerUsesTurret() == true;
        if (now != periscopeIn2D)
        {
            periscopeIn2D = now;
            TestLog.Write(now ? "Periscope in 2D: switched to the stock view." : "Periscope in 2D: back to 3D.");
        }
        return now;
    }

    private void TrackLevel(object? level)
    {
        if (ReferenceEquals(roundLevel, level)) { return; }
        roundLevel = level;
        roundEntered = false;
        ChangeInterior(null);
        room?.Dispose();
        room = null;
        roomAssets = null;
        exterior?.Dispose();
        exterior = null;
        exteriorFailure = null;
    }

    private object? SelectInterior()
    {
        object? main = mainSub.GetValue(null);
        if (mode == ViewMode.EngineRoom) { return main; }
        if ((camera?.SpectatorTarget ?? controlled.GetValue(null)) is { } player && currentHull.GetValue(player) is { } hull)
        {
            object? owner = hullOwner.GetValue(hull);
            // Any submarine the player is inside becomes the scene: own sub, outposts, wrecks, stations, enemy ships.
            if (owner is not null && removed.GetValue(owner) is not true)
            {
                return owner;
            }
        }
        else if (interior is not null && removed.GetValue(interior) is false)
        {
            // Keep the last interior as the reference frame while swimming outside.
            return interior;
        }
        return main ?? (roundLevel is null ? null : startOutpost.GetValue(roundLevel));
    }

    private bool IsOutpost(object submarine) => isOutpost.GetValue(subInfo.GetValue(submarine)) is true;

    private void SelectShipInterior(object? next)
    {
        if (next is not null && mainSub.GetValue(null) is { } main &&
            connectedDockingPorts.GetValue(main) is IDictionary ports)
        {
            foreach (DictionaryEntry entry in ports)
            {
                if ((!ReferenceEquals(main, next) && !ReferenceEquals(entry.Key, next)) ||
                    !IsOutpost(entry.Key) || dockingLocked.GetValue(entry.Value) is not true ||
                    dockingTarget.GetValue(entry.Value) is not { } target)
                {
                    continue;
                }
                ChangeInterior(main, entry.Key, entry.Value, target);
                return;
            }
        }
        ChangeInterior(next);
    }

    private void ChangeInterior(object? next, object? outpost = null, object? port = null, object? target = null)
    {
        if (ReferenceEquals(interior, next) && ReferenceEquals(dockedOutpost, outpost) &&
            ReferenceEquals(dockingPort, port) && ReferenceEquals(targetPort, target)) { return; }
        bool originChanged = !ReferenceEquals(interior, next);
        object? previous = interior, previousOutpost = dockedOutpost;
        interior = next;
        dockedOutpost = outpost;
        dockingPort = port;
        targetPort = target;
        interiorName = next is null ? "" : (string)subName.GetValue(subInfo.GetValue(next))!;
        if (outpost is not null) { interiorName += $" + {subName.GetValue(subInfo.GetValue(outpost))}"; }
        if (originChanged) { camera?.ChangeInterior(); }
        gameplay?.Suspend();
        SwapInteriors(previous, previousOutpost, next, outpost);
        entitySprites?.ResetInterior();
        particles3d?.Dispose();
        particles3d = null;
    }

    private static HarmonyMethod Patch(string name) => new(AccessTools.DeclaredMethod(typeof(SmokeRenderer), name));

    private static void BeforeMap(object __instance, GraphicsDevice __0, double __2)
    {
        if (active is not { } renderer) { return; }
        renderer.mapFrameReady = false;
        if (!ReferenceEquals(__instance, renderer.gameScreen)) { return; }
        renderer.worldMarkers?.ClearFrame();
        if (!renderer.IsPlaying) { return; }
        try
        {
            renderer.TrackLevel(renderer.loadedLevel.GetValue(null));
            if (!renderer.roundEntered)
            {
                renderer.roundEntered = true;
                if (RenderSettings.StartIn3D && renderer.mode == ViewMode.Vanilla)
                {
                    TestLog.Write("Start in 3D: opening the round in the 3D view.");
                    renderer.SetMode(renderer.lastMode);
                }
            }
            KeyboardState keys = Keyboard.GetState();
            bool shortcutsAvailable = renderer.camera?.ShortcutsAvailable ?? true;
            bool toggle3D = ControlSettings.Down(Control.Toggle3D, keys);
            if (shortcutsAvailable && toggle3D && !renderer.toggle3DWasDown) { renderer.Toggle(); }
            renderer.toggle3DWasDown = toggle3D;
            if (VrIntegration.Active && renderer.modeBeforeVr is null)
            {
                renderer.modeBeforeVr = renderer.mode;
                renderer.SetMode(ViewMode.Ship);
                renderer.camera?.UseVrFirstPerson();
            }
            else if (!VrIntegration.Active && renderer.modeBeforeVr is { } previous)
            {
                renderer.modeBeforeVr = null;
                renderer.SetMode(previous);
            }
            else if (VrIntegration.Active && renderer.mode != ViewMode.Ship)
            {
                renderer.SetMode(ViewMode.Ship);
            }
            if (renderer.mode != ViewMode.Vanilla && !ModelViewer.IsOpen && (VrIntegration.Active || !renderer.PeriscopeIn2D()))
            {
                TextureAudit.Drawing3D = renderer.textureAudit;
                try { renderer.mapFrameReady = renderer.Draw3D(__0, __2); }
                finally { TextureAudit.Drawing3D = null; }
            }
            if (renderer.mapFrameReady && renderer.mode == ViewMode.Ship && VrIntegration.Frame is { } xrFrame)
            {
                Matrix desktopProjection = renderer.shipViewProjection;
                using var timing = FrameProfile.Time("VR: OpenXR frame (wait and both eyes)");
                try
                {
                    xrFrame(__0, renderer.vrCameraView, (view, projection, target) =>
                    {
                        using var eyeTiming = FrameProfile.Time("VR: draw each eye");
                        renderer.Draw3DFrame(__0, 0d, view, projection, target);
                    });
                }
                finally { renderer.shipViewProjection = desktopProjection; }
            }
            if (!renderer.mapFrameReady)
            {
                renderer.camera?.Suspend();
                renderer.gameplay?.Suspend();
            }
        }
        catch (Exception error)
        {
            renderer.DisableAfterFailure(error);
        }
        TextureAudit.DrawingStock = renderer.textureAudit is { EntireLayout: false } audit ? audit : null;
    }

    private static IEnumerable<CodeInstruction> InsertBeforeGrain(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        Type? character = original.DeclaringType?.Assembly.GetType("Barotrauma.Character");
        MethodInfo? grain = character is null ? null : AccessTools.PropertyGetter(character, "GrainStrength");
        MethodInfo? player = character is null ? null : AccessTools.PropertyGetter(character, "Controlled");
        var code = instructions.ToList();
        int grainIndex = grain is null ? -1 : code.FindIndex(instruction => instruction.Calls(grain));
        // Start before the grain block's controlled-character check, where the world target is still bound.
        int insertAt = grainIndex < 0 || player is null ? -1 :
            code.FindLastIndex(grainIndex, Math.Min(grainIndex + 1, 12), instruction => instruction.Calls(player));
        if (insertAt < 0 || code.FindIndex(grainIndex + 1, instruction => instruction.Calls(grain!)) >= 0)
        {
            TestLog.Write("3D health post-processing unavailable. Using the back-buffer composite.");
            return code;
        }

        var loadGraphics = new CodeInstruction(OpCodes.Ldarg_1);
        loadGraphics.labels.AddRange(code[insertAt].labels);
        code[insertAt].labels.Clear();
        code.InsertRange(insertAt, [
            loadGraphics,
            new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(SmokeRenderer), nameof(BeforeGrain))),
        ]);
        return code;
    }

    private static void BeforeGrain(GraphicsDevice graphics)
    {
        if (active is { mapFrameReady: true } renderer && IsCameraMode(renderer.mode))
        {
            renderer.PresentMapFrame(graphics);
        }
    }

    private static void AfterMap(GraphicsDevice __0)
    {
        TextureAudit.DrawingStock = null;
        if (active is { mapFrameReady: true } renderer) { renderer.PresentMapFrame(__0); }
    }

    private void PresentMapFrame(GraphicsDevice graphics)
    {
        mapFrameReady = false;
        try { Composite(graphics); }
        catch (Exception error) { DisableAfterFailure(error); }
        if (!worldCapturePending || mode != ViewMode.Ship || target is null) { return; }
        worldCapturePending = false;
        try
        {
            string name = interiorName == "R-29" ? "r29-ship-world.png" : "ship-world.png";
            SaveCapture(target, name);
        }
        catch (Exception error)
        {
            TestLog.Write($"3D world capture failed. {error}");
        }
    }

    private static void AfterFrame(Game __instance)
    {
        TextureAudit.DrawingStock = null;
        if (active is not { } renderer) { return; }
        if (!renderer.IsPlaying)
        {
            renderer.TrackLevel(null);
            renderer.roundEntered = false;
            renderer.camera?.Suspend();
            renderer.gameplay?.Suspend();
            renderer.viewer?.Close();
            return;
        }
        if (renderer.viewer is { } viewer && ModelViewer.IsOpen)
        {
            try { viewer.Draw(__instance); }
            catch (Exception error)
            {
                TestLog.Write($"Model viewer failed and closed. {error}");
                viewer.Close();
            }
        }
        else { renderer.DrawGameplayHud(__instance.GraphicsDevice); }
        if (renderer.textureAudit is { } audit)
        {
            renderer.textureAudit = null;
            renderer.SaveTextureAudit(audit);
        }
        if (!renderer.capturePending) { return; }
        renderer.capturePending = false;
        try
        {
            GraphicsDevice graphics = __instance.GraphicsDevice;
            PresentationParameters presentation = graphics.PresentationParameters;
            int width = presentation.BackBufferWidth;
            int height = presentation.BackBufferHeight;
            var pixels = new byte[checked(width * height * 4)];
            graphics.GetBackBufferData(pixels);
            using var image = new Texture2D(graphics, width, height);
            image.SetData(pixels);
            string name = ModelViewer.IsOpen ? "model-viewer.png" : renderer.mode switch
            {
                ViewMode.Cube => "smoke-3d.png",
                ViewMode.FirstPerson => "camera-first-person.png",
                ViewMode.EngineRoom => "humpback-engine-room.png",
                ViewMode.Ship when renderer.interior is { } scene && renderer.IsOutpost(scene) => "outpost-3d.png",
                ViewMode.Ship when renderer.interiorName == "R-29" => "r29-ship.png",
                ViewMode.Ship => "humpback-ship.png",
                _ => "smoke-vanilla.png",
            };
            SaveCapture(image, name);
        }
        catch (Exception error)
        {
            TestLog.Write($"3D smoke capture failed. {error}");
        }
    }

    private static void SaveCapture(Texture2D image, string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, name);
        using (var file = File.Create(path)) { image.SaveAsPng(file, image.Width, image.Height); }
        TestLog.Write($"Captured {image.Width}x{image.Height} frame to {path}.");
    }

    private void SaveTextureAudit(TextureAudit audit)
    {
        string message;
        try { message = $"Texture audit saved to {audit.Save()}"; }
        catch (Exception error) { message = $"Texture audit could not be saved. {error.GetBaseException().Message}"; }
        TestLog.Write(message);
        try
        {
            Type? console = assembly.GetType("Barotrauma.DebugConsole");
            if (console is not null)
            {
                AccessTools.Method(console, "NewMessage", [typeof(string), typeof(Color?), typeof(bool)])
                    ?.Invoke(null, [message, null, false]);
            }
        }
        catch (Exception error) { TestLog.Write($"Could not show the audit path in the console. {error.GetBaseException().Message}"); }
    }

    /// <summary>Timing logs (<c>Build timing:</c>): a step slower than this is a visible hitch.</summary>
    private const double SpikeMs = 30;
    private static double Elapsed(long since) => System.Diagnostics.Stopwatch.GetElapsedTime(since).TotalMilliseconds;

    private bool Draw3D(GraphicsDevice graphics, double delta)
    {
        long frameTimer = System.Diagnostics.Stopwatch.GetTimestamp();
        try { return Draw3DFrame(graphics, delta); }
        finally
        {
            double total = Elapsed(frameTimer);
            FrameProfile.Add("3D frame (all of it)", total);
            if (total is var frameMs and > 100)
            {
                TestLog.Write(FormattableString.Invariant($"Build timing: slow 3D frame {frameMs:F0} ms ({(camera?.TurretView == true ? "gun view" : mode.ToString())})."));
            }
        }
    }

    private bool Draw3DFrame(GraphicsDevice graphics, double delta, Matrix? eyeView = null,
        Matrix? eyeProjection = null, RenderTarget2D? eyeTarget = null)
    {
        if (graphics.GetRenderTargets().Length != 0) { return false; }
        if (modelsChanged)
        {
            modelsChanged = false;
            ReloadModels();
        }
        Viewport viewport = graphics.Viewport;
        bool engineRoom = mode == ViewMode.EngineRoom;
        bool fullShip = mode == ViewMode.Ship;
        bool firstPerson = IsCameraMode(mode);
        if (firstPerson)
        {
            if (fullShip) { SelectShipInterior(SelectInterior()); }
            else { ChangeInterior(SelectInterior()); }
            if (interior is null) { return false; }
        }
        int size = Math.Min(viewport.Width, viewport.Height) / 2;
        int width = firstPerson ? viewport.Width : size;
        int height = firstPerson ? viewport.Height : size;
        if (width < 32 || height < 32) { return false; }

        var state = new GraphicsState(this, graphics);
        bool boundTarget = false;
        try
        {
            EnsureResources(graphics, width, height);
            if (eyeTarget is not null)
            {
                width = eyeTarget.Width;
                height = eyeTarget.Height;
            }
            if (engineRoom && room is null)
            {
                roomAssets ??= EngineRoomAssets.Read(assembly);
                room = new EngineRoom(graphics, roomAssets);
                TestLog.Write(room.Describe());
            }
            PresentationParameters screen = graphics.PresentationParameters;
            if (fullShip && ship is not null && !ship.Grid.Matches(screen.BackBufferWidth, screen.BackBufferHeight))
            {
                // Lightmap coordinates are baked for the screen size the light camera frames.
                ReleaseInteriorResources();
            }
            if (fullShip && ship is null)
            {
                long timer = System.Diagnostics.Stopwatch.GetTimestamp();
                ShipLayout read = ShipLayout.Read(assembly, interior!, dockedOutpost);
                double readMs = Elapsed(timer);
                timer = System.Diagnostics.Stopwatch.GetTimestamp();
                ship = new ShipInterior(graphics, read, screen.BackBufferWidth, screen.BackBufferHeight, itemMotionTime);
                TestLog.Write(FormattableString.Invariant($"Build timing, {interiorName}: layout read {readMs:F0} ms, interior {Elapsed(timer):F0} ms."));
                TestLog.Write(ship.Describe(interiorName));
            }
            if (fullShip) { PrepareEntitySprites(); }
            if (fullShip) { PrepareExterior(graphics); }
            Matrix view = Matrix.CreateLookAt(new Vector3(0f, 0.7f, 5f), Vector3.Zero, Vector3.Up);
            if (eyeView is { } stereoView) { view = stereoView; }
            else if (firstPerson && !SampleCamera(out view, delta))
            {
                gameplay?.Suspend();
                return false;
            }
            bool station = fullShip && (camera!.TurretView || camera.SurveillanceView);
            if (eyeTarget is null)
            {
                vrCameraView = view;
                if (VrIntegration.Active)
                {
                    VrIntegration.StationFeed = station ? target : null;
                    if (station)
                    {
                        Vector3 forward = new(MathF.Cos(camera!.YawRadians), 0f, MathF.Sin(camera.YawRadians));
                        Vector3 origin = camera.RenderHead + Vector3.Up * 0.04f;
                        vrCameraView = Matrix.CreateLookAt(origin, origin + forward, Vector3.Up);
                    }
                }
            }
            Vector3 eye = Matrix.Invert(view).Translation;
            var hatch = fullShip ? ship!.ExteriorHatch(eye) : null;
            // Outside the hull rooms, or swum clear of the ship's depth in front of or behind it.
            // Watching a camera on the outside of the hull counts too.
            bool eva = fullShip && (!ship!.Contains(new Vector2(camera!.Head.X, camera.Head.Y)) ||
                MathF.Abs(camera.Head.Z) > ShipInterior.HalfDepth ||
                eyeTarget is null && camera.SurveillanceView && !ship.Contains(new Vector2(eye.X, eye.Y)));
            // The turret cam looks out from the hull, so the exterior is drawn and the fog reaches further.
            bool turretView = fullShip && eyeTarget is null && camera!.TurretView;
            // The periscope lamp (the manned gun's own searchlight) is found once the ship's lights are collected.
            if (eyeTarget is null) { beamLamp = null; }
            periscopeView = turretView;
            eva |= turretView;
            if (fullShip) { UpdateExterior(graphics, eye, eva, hatch, turretView); }
            // Run the stock light passes before binding the 3D scene target.
            visibleInteriors.Clear();
            nearbyPicks.Clear();
            float farClip = turretView ? 250f : 100f;
            // The periscope view frames the plane like the vanilla 2D view; its cursor mapping assumes this field of view.
            float fov = turretView ? FirstPersonCamera.TurretFovDegrees
                : fullShip && camera!.SurveillanceView ? RenderSettings.SurveillanceFov
                : firstPerson ? camera!.FovDegrees : 45f;
            Matrix projection = eyeProjection ?? Matrix.CreatePerspectiveFieldOfView(MathHelper.ToRadians(fov),
                (float)width / height, FirstPersonCamera.NearClip, firstPerson ? farClip : 25f);
            // Portal traversal from the eye's room (EVA and the periscope look at the hull from outside). Made once
            // here: it decides whether any glazing is in view, and culls the interior below.
            PortalView? portals = fullShip && !eva && ViewCull.Enabled && ViewCull.PortalsEnabled
                ? PortalView.From(ship!.Rooms, eye, view, projection) : null;
            // Inside, the sea is drawn only while some window is actually on screen; with culling off, any pane in range.
            bool drawExterior = eva || hatch.HasValue || (fullShip && (ViewCull.Enabled
                ? ship!.SeesWindow(new BoundingFrustum(view * projection), portals)
                : ship!.HasNearbyWindow(eye, farClip)));
            if ((eva || hatch.HasValue) && nearbyEnabled)
            {
                using var _ = FrameProfile.Time("3D: nearby interiors (prepare)");
                PrepareNearbyInteriors(graphics, eye, screen, farClip);
            }
            ShipLighting? shipLights;
            using (FrameProfile.Time("3D: lighting (lightmap, carried lights, shadows)"))
            {
                // The desktop pass prepared scene-space lights and shadows for this frame. Each eye still sets
                // its own view when drawing the surfaces and beams.
                shipLights = !fullShip || !lightingEnabled ? null : eyeTarget is not null ? lighting
                    : UpdateLighting(graphics, ship!, interior!, ref lighting, retainMap: VrIntegration.Active);
            }
            ItemLights.Light? turretLamp = beamLamp;
            waterTime += (float)Math.Clamp(delta, 0d, 0.1d);
            underwaterFrame = (fullShip && UpdateWater(eye)) || eva;
            var fog = (On: false, Colour: Vector3.Zero, Start: 0f, End: 1f);
            if (underwaterFrame)
            {
                var (start, end) = turretView
                    ? UnderwaterLook.FogRange(0f, UnderwaterLook.PeriscopeViewDistance, camera!.TurretDistance)
                    : eva ? UnderwaterLook.FogRange(UnderwaterLook.LinearFogStart, UnderwaterLook.LinearFogEnd)
                    : UnderwaterLook.FogRange(0.3f, 7f);
                fog = (true, eva ? UnderwaterLook.Haze.ToVector3() : WaterRenderer3D.FogColour(shipLights, eye), start, end);
            }
            // Under water inside a flooded hull, everything outside it is seen through this room's water.
            UnderwaterLook.Veil = fullShip && underwaterFrame && !eva ? fog.Colour : null;

            // Volumetric beams render at half resolution before the scene target is bound, and are added after the water.
            bool beamsReady;
            using (FrameProfile.Time("3D: volumetric beams"))
            {
                beamsReady = fullShip && !engineRoom && shipLights is { Active: true } &&
                    RenderBeams(graphics, shipLights, view, projection, eye, width, height, firstPerson ? farClip : 25f,
                        (fog.On, fog.Start, fog.End), turretLamp);
            }

            graphics.SetRenderTarget(eyeTarget ?? target);
            boundTarget = true;
            var clear = fullShip && (eva || !underwaterFrame) ? UnderwaterLook.Haze
                : underwaterFrame ? new Color(fog.Colour) : firstPerson ? new Color(12, 19, 29) : Color.Transparent;
            graphics.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, clear, 1f, 0);
            graphics.BlendState = BlendState.Opaque;
            graphics.DepthStencilState = DepthStencilState.Default;
            graphics.RasterizerState = RasterizerState.CullNone;
            graphics.SamplerStates[0] = SamplerState.PointClamp;

            effect!.View = view;
            effect.Projection = projection;
            ApplyFog(effect, fog);
            if (engineRoom)
            {
                room!.Draw(graphics, effect, camera!.Position);
                return true;
            }
            if (fullShip)
            {
                cutout ??= new AlphaTestEffect(graphics)
                {
                    AlphaFunction = CompareFunction.Greater,
                    ReferenceAlpha = 96,
                };
                lit ??= new DualTextureEffect(graphics);
                ApplyFog(cutout, fog);
                ApplyFog(lit, fog);
                ViewCull.BeginFrame();
                ViewCull.SetCamera(turretView ? ViewCull.CameraMode.Cutaway : eva ? ViewCull.CameraMode.Exterior : ViewCull.CameraMode.Interior, view);
                ViewCull.FogEnd = fog.On && fog.End > fog.Start ? fog.End : null;
                // Queries test against the depth of this view; through a hatch the nearby interior's depth is mixed in.
                OcclusionCull.BeginFrame(view, effect.Projection, eyeTarget is null && ViewCull.Enabled && !hatch.HasValue);
                ViewCull.SetPortals(view, effect.Projection, portals);
                if (drawExterior)
                {
                    using (FrameProfile.Time("3D: exterior (rock, level)")) { DrawExterior(graphics, view, effect.Projection, hatch, shipLights, turretLamp); }
                    // Seen only through closed glazing, the creatures belong to the backdrop drawn before the depth clear.
                    if (!eva && !hatch.HasValue)
                    {
                        using var _ = FrameProfile.Time("3D: ambient creatures");
                        DrawCreatures(graphics, view, effect.Projection, shipLights, turretView, fog.Start, fog.End);
                    }
                    // Through closed glazing, terrain is a backdrop. The cave mesh extends through
                    // the outpost's 2D footprint and must not write depth in front of its wall art.
                    if (!eva && !hatch.HasValue)
                    {
                        graphics.Clear(ClearOptions.DepthBuffer, Color.Transparent, 1f, 0);
                    }
                }
                // Out through an open hatch from flooded water, they are in open water too, not in this room's short fog.
                using (FrameProfile.Time("3D: nearby interiors (draw)"))
                {
                    if (!eva && hatch.HasValue && UnderwaterLook.Veil.HasValue) { DrawNearbyInteriorsInHaze(graphics, view, eye, (float)delta, farClip, fog, pickable: true); }
                    else if (eva || hatch.HasValue) { DrawNearbyInteriors(graphics, view, eye, (float)delta, farClip); }
                }
                using (FrameProfile.Time("3D: ship (walls, decks, props, doors)")) { ship!.Draw(graphics, effect, cutout, lit, shipLights); }
                if (entitySprites is not null) { entitySprites.DeferGlass = true; }
                using (FrameProfile.Time("3D: items and characters")) { DrawEntitySprites(graphics, shipLights, (float)delta, eyeTarget is null ? null : eye); }
                using (FrameProfile.Time("3D: windows and glass"))
                {
                    ship.DrawEndWindows(graphics, view, cutout, lit, shipLights);
                    DrawCharacterGlass(view, effect.Projection);
                }
                // Outside, the hull is depth-tested against them, so they draw after it.
                if (drawExterior && (eva || hatch.HasValue))
                {
                    using var _ = FrameProfile.Time("3D: ambient creatures");
                    DrawCreatures(graphics, view, effect.Projection, shipLights, turretView, fog.Start, fog.End);
                }
                try { TextureAudit.Drawing3D?.Describe(ship, interiorName, eye); }
                catch (Exception error) { TestLog.Write($"Could not describe the 3D audit geometry. {error.GetBaseException().Message}"); }
                // Everything opaque has written depth; translucent passes below never hide anything.
                using (FrameProfile.Time("3D: occlusion queries")) { OcclusionCull.Issue(graphics, view, effect.Projection); }
                using (FrameProfile.Time("3D: water")) { DrawWater(graphics, view, effect.Projection, shipLights, fog); }
                if (beamsReady) { volumetricBeams!.Composite(graphics, compositor!); }
                foreach (ItemLights.Light beam in ExteriorLamps(shipLights))
                {
                    // The older billboard beam stands in only when the volumetric beams didn't draw.
                    if (beam.Spot && !beamsReady) { exterior?.DrawBeam(graphics, view, effect.Projection, beam); }
                }
                if (drawExterior && (eva || turretView || hatch.HasValue)) { DrawWaterLayers(graphics, view, effect.Projection, fog); }
                if (eva && !turretView) { DrawSnow(graphics, view, effect.Projection, shipLights); }
                using (FrameProfile.Time("3D: particles")) { DrawParticles(graphics, view, effect.Projection, shipLights, fog); }
                if (eyeTarget is null) { DrawAimMarker(graphics, view, effect.Projection, eye, turretView, (float)delta); }
                DrawForeground(graphics, view, effect.Projection);
                if (eyeTarget is not null) { VrIntegration.Overlay?.Invoke(graphics, view, projection); }
                ship!.Props?.EndFrame();
                shipViewProjection = view * effect.Projection;
                if (eyeTarget is null && camera!.SpectatorTarget is null)
                {
                    using var _ = FrameProfile.Time("3D: gameplay picking");
                    gameplay?.Sample(ship, spritesEnabled ? entitySprites?.PickSurfaces : null,
                        spritesEnabled ? entitySprites?.CharacterSurfaces : null, shipViewProjection, nearbyPicks,
                        spritesEnabled ? entitySprites?.WireSurfaces : null);
                }
                ViewCull.EndFrame();
                return true;
            }
            effect.Texture = checkerboard;
            effect.DiffuseColor = Vector3.One;
            if (firstPerson)
            {
                effect.World = Matrix.Identity;
            }
            else
            {
                angle = (angle + Math.Clamp(delta, 0d, 0.1d) * 0.8d) % Math.Tau;
                effect.World = Matrix.CreateRotationX(-0.37f) * Matrix.CreateRotationY((float)angle + 0.5f);
            }
            // The game's immediate-mode draws reuse shared dynamic buffers. Keep our geometry
            // in private buffers so loading a larger mesh cannot invalidate a vanilla binding.
            MeshBuffers mesh = firstPerson
                ? sceneMesh ??= new MeshBuffers(graphics, sceneVertices, sceneIndices)
                : cubeMesh ??= new MeshBuffers(graphics, vertices, indices);
            mesh.Draw(graphics, effect);
            return true;
        }
        finally
        {
            // Restoring the back buffer before DrawMap lets the normal world draw own its contents.
            if (boundTarget) { graphics.SetRenderTarget(null); }
            state.Restore(graphics);
        }
    }

    private void DrawGameplayHud(GraphicsDevice graphics)
    {
        if (mode != ViewMode.Ship || gameplay is null || compositor is null) { return; }
        try
        {
            if (!gameplay.ShowHud || graphics.GetRenderTargets().Length != 0) { return; }
            var state = new GraphicsState(this, graphics);
            try
            {
                AimOverlay.Draw(compositor, SolidPixel(graphics), graphics.Viewport, gameplay);
            }
            finally
            {
                state.Restore(graphics);
            }
        }
        catch (Exception error)
        {
            gameplay.Command("controls off");
            TestLog.Write($"3D HUD disabled after an error. {error}");
        }
    }

    private void PrepareNearbyInteriors(GraphicsDevice graphics, Vector3 eye, PresentationParameters screen, float farClip)
    {
        // Every submarine in the round: outposts, wrecks, beacon stations, ruins, and other crews' ships.
        if (loadedSubs() is IEnumerable loaded)
        {
            foreach (object submarine in loaded.Cast<object>().ToArray()) { Prepare(submarine); }
        }
        else
        {
            Prepare(mainSub.GetValue(null));
            if (roundLevel is null) { return; }
            object? start = startOutpost.GetValue(roundLevel);
            Prepare(start);
            object? end = endOutpost.GetValue(roundLevel);
            if (!ReferenceEquals(end, start)) { Prepare(end); }
        }

        void Prepare(object? submarine)
        {
            if (submarine is null || ship!.Layout.Origins.ContainsKey(submarine) || removed.GetValue(submarine) is true ||
                failedInteriors.Contains(submarine)) { return; }
            Vector2 offset = (Vector2)subWorldPosition.GetValue(submarine)! / displayUnitsPerMetre - camera!.ShipWorldOrigin;
            var borders = (Rectangle)subBorders.GetValue(submarine)!;
            Vector2 localEye = new Vector2(eye.X, eye.Y) - offset;
            Vector2 nearest = Vector2.Clamp(localEye,
                new Vector2(borders.Left, borders.Y - borders.Height) / displayUnitsPerMetre,
                new Vector2(borders.Right, borders.Y) / displayUnitsPerMetre);
            if (Vector2.DistanceSquared(localEye, nearest) > farClip * farClip) { return; }

            if (!nearbyInteriors.TryGetValue(submarine, out NearbyInterior? nearby))
            {
                try
                {
                    long timer = System.Diagnostics.Stopwatch.GetTimestamp();
                    ShipLayout read = ShipLayout.Read(assembly, submarine, dockedOutpost: null);
                    double readMs = Elapsed(timer);
                    timer = System.Diagnostics.Stopwatch.GetTimestamp();
                    nearby = new NearbyInterior(new ShipInterior(graphics, read, screen.BackBufferWidth, screen.BackBufferHeight, itemMotionTime));
                    TestLog.Write(FormattableString.Invariant(
                        $"Build timing, nearby {subName.GetValue(subInfo.GetValue(submarine))}: layout read {readMs:F0} ms, interior {Elapsed(timer):F0} ms."));
                }
                catch (Exception error)
                {
                    // One unreadable wreck or station shouldn't take the rest of the 3D view down with it.
                    failedInteriors.Add(submarine);
                    TestLog.Write($"Skipped nearby submarine {subName.GetValue(subInfo.GetValue(submarine))}: {error}");
                    return;
                }
                nearbyInteriors.Add(submarine, nearby);
            }
            var translation = new Vector3(offset, 0f);
            UpdateLighting(graphics, nearby.Ship, submarine, ref nearby.Lighting, translation);
            visibleInteriors.Add((submarine, nearby, translation));
        }
    }

    /// <summary>
    /// Nearby interiors seen from inside this hull (through glass or an open hatch): fogged at the open-water range,
    /// in this room's water colour when it is flooded (see <see cref="UnderwaterLook.Veil"/>), and culled at that range
    /// rather than the room's.
    /// </summary>
    private void DrawNearbyInteriorsInHaze(GraphicsDevice graphics, Matrix view, Vector3 eye, float delta, float farClip,
        (bool On, Vector3 Colour, float Start, float End) fog, bool pickable)
    {
        var (hazeStart, hazeEnd) = UnderwaterLook.FogRange(UnderwaterLook.LinearFogStart, UnderwaterLook.LinearFogEnd);
        var haze = (true, UnderwaterLook.Veil ?? UnderwaterLook.Haze.ToVector3(), hazeStart, hazeEnd);
        float? fogEnd = ViewCull.FogEnd;
        ApplyFog(effect!, haze);
        ApplyFog(cutout!, haze);
        ApplyFog(lit!, haze);
        ViewCull.FogEnd = hazeEnd;
        try { DrawNearbyInteriors(graphics, view, eye, delta, farClip, pickable); }
        finally
        {
            ViewCull.FogEnd = fogEnd;
            ApplyFog(effect!, fog);
            ApplyFog(cutout!, fog);
            ApplyFog(lit!, fog);
        }
    }

    private void DrawNearbyInteriors(GraphicsDevice graphics, Matrix view, Vector3 eye, float delta, float farClip, bool pickable = true)
    {
        foreach (var (submarine, nearby, offset) in visibleInteriors)
        {
            // Meshes stay local to their own hulls. The view follows their current position in the level.
            effect!.View = Matrix.CreateTranslation(offset) * view;
            IReadOnlyList<ItemSurface>? items = null;
            ShipLighting? nearbyLights = lightingEnabled ? nearby.Lighting : null;
            try
            {
                nearby.Ship.Draw(graphics, effect, cutout!, lit!, nearbyLights);
                if (spritesEnabled)
                {
                    nearby.Sprites ??= new EntitySprites(assembly) { Ship = nearby.Ship };
                    nearby.Sprites.Lighting = nearbyLights;
                    // The crew and creatures aboard are drawn here too, so players in another sub stay visible.
                    nearby.Sprites.BorrowModels(entitySprites);
                    long timer = System.Diagnostics.Stopwatch.GetTimestamp();
                    nearby.Sprites.Draw(graphics, cutout!, lit!, submarine, eye - offset, delta,
                        new Vector2(farClip), fixturesOnly: true, nearbyCharacters: true);
                    if (Elapsed(timer) is var spritesMs and > SpikeMs) { TestLog.Write(FormattableString.Invariant($"Build timing: nearby items and characters pass {spritesMs:F0} ms.")); }
                    items = nearby.Sprites.PickSurfaces;
                }
                nearby.Ship.DrawEndWindows(graphics, effect.View, cutout!, lit!, nearbyLights);
            }
            finally
            {
                nearby.Ship.Props?.EndFrame();
                effect.View = view;
            }
            // Only interiors within interaction range can win a pick.
            if (pickable) { nearbyPicks.Add((nearby.Ship, offset, items)); }
        }
    }

    /// <summary>Spot beams in the water or air for this frame (see <see cref="VolumetricBeams"/>).</summary>
    private ItemLights.Light? beamLamp;
    private bool periscopeView;

    /// <summary>
    /// The manned gun's searchlight in the turret cam: the turret item's own light (its colour, range and on/off state,
    /// see <see cref="ItemLights.Searchlight"/>), shone from the 3D barrel pivot along the barrel. Null when the gun has
    /// no searchlight or it is switched off, so turning the light off removes the beam as it does in 2D.
    /// </summary>
    private ItemLights.Light? PeriscopeLamp(ShipLighting shipLights)
    {
        if (!periscopeView || camera?.Turret is not { } turret || shipLights.Items.Searchlight(turret.Item) is not { } light)
        {
            return null;
        }
        Vector3 direction = new(turret.Barrel, 0f);
        return light with { Position = camera.TurretPivot + direction * 0.4f, Direction = direction, Label = "periscope" };
    }

    private bool RenderBeams(GraphicsDevice graphics, ShipLighting shipLights, Matrix view, Matrix projection, Vector3 eye,
        int width, int height, float range, (bool On, float Start, float End) fog, ItemLights.Light? turretLamp)
    {
        if (!RenderSettings.VolumetricBeams || ship is null) { return false; }
        beamLights.Clear();
        beamLights.AddRange(shipLights.Items.Active);
        // The manned gun's searchlight is drawn as the periscope lamp instead, so it isn't doubled.
        shipLights.Items.AddExteriorExcept(turretLamp.HasValue ? camera?.Turret?.Item : null, beamLights);
        AddNearbySearchlights(beamLights);
        if (turretLamp is { } lamp) { beamLights.Add(lamp); }
        // Turret searchlights are left out of Lamps (they're in Exterior); every lamp here is confined to its room.
        beamLights.AddRange(shipLights.Items.Lamps);
        volumetricBeams ??= new VolumetricBeams();
        return volumetricBeams.Render(graphics, ship, shipLights, beamLights, view, projection, eye, width, height, range, InWater, fog);
    }

    /// <summary>
    /// Whether a submarine-local point is in water: outside the hull rooms (or in front of or behind them), or below the
    /// surface of a flooded room.
    /// </summary>
    private bool InWater(Vector3 point)
    {
        var flat = new Vector2(point.X, point.Y);
        if (ship is null || MathF.Abs(point.Z) > ShipInterior.HalfDepth || !ship.Contains(flat)) { return true; }
        return waterEnabled && water?.Water.RoomAt(flat) is { } room && point.Y < room.SurfaceAt(point.X);
    }

    private ShipLighting? UpdateLighting(GraphicsDevice graphics, ShipInterior scene, object submarine,
        ref ShipLighting? sceneLighting, Vector3? offset = null, bool retainMap = false)
    {
        if (!lightingEnabled) { return null; }
        try
        {
            if (sceneLighting is null)
            {
                long timer = System.Diagnostics.Stopwatch.GetTimestamp();
                sceneLighting = new ShipLighting(assembly, scene.Grid, submarine, scene.Layout);
                TestLog.Write(FormattableString.Invariant($"Build timing: lighting setup {Elapsed(timer):F0} ms."));
            }
            sceneLighting.Items.Enabled = itemLightsEnabled;
            sceneLighting.Items.Viewer = camera is { Ready: true } ? (camera.Head - (offset ?? Vector3.Zero), camera.Forward) : null;
            sceneLighting.Items.Posed = !offset.HasValue && entitySprites is { } sprites && spritesEnabled ? sprites.PosedLight : null;
            sceneLighting.Items.Bodies = !offset.HasValue && entitySprites is { } bodies && spritesEnabled ? bodies.PosedBody : null;
            sceneLighting.Items.HeadTurns = !offset.HasValue && entitySprites is { } heads && spritesEnabled ? heads.HeadTurn : null;
            // The glow of a weld flame or muzzle flash from the last frame's particles, lit in 3D at the muzzle.
            sceneLighting.Items.Flash = !offset.HasValue && vfxEnabled ? particles3d?.Flash : null;
            using (FrameProfile.Time("  lighting: lightmap and item lights")) { sceneLighting.Update(graphics, compositor!, retainMap: retainMap || offset.HasValue); }
            if (!offset.HasValue) { beamLamp = PeriscopeLamp(sceneLighting); }
            // Rock casts into the beam depth view and the beam lights' shadow maps (beams stop at it, rock cuts shafts).
            sceneLighting.Rock = !offset.HasValue ? exterior : null;
            sceneLighting.BeamLamp = !offset.HasValue ? beamLamp : null;
            // Characters cast only in the interior they walk in, from the last frame's pose.
            using (FrameProfile.Time("  lighting: shadow maps")) { sceneLighting.PrepareShadows(graphics, scene, !offset.HasValue && spritesEnabled ? entitySprites?.Models : null); }
            return sceneLighting;
        }
        catch (Exception error)
        {
            // Lighting is optional: the ship and sprites keep drawing with their flat tint.
            lightingEnabled = false;
            lightingFailure = error.GetBaseException().Message;
            sceneLighting?.Dispose();
            sceneLighting = null;
            TestLog.Write($"Ship lighting disabled after an error. {error}");
            return null;
        }
    }

    private string LightingCommand(string[] words)
    {
        switch (words)
        {
            case ["lighting"]:
                if (lightingFailure is not null) { return $"Lighting disabled after an error: {lightingFailure}"; }
                if (!lightingEnabled) { return "Lighting off. The ship view uses flat tints."; }
                return lighting?.Describe() ?? "Select :3d ship first to build the ship lightmap.";
            case ["lighting", "scene"]:
                // The first- and third-person view's own lighting (posed bodies, held items), not the ship overview's.
                // Ship lighting only updates while the interior is drawn (mode Ship); in other modes it is stale.
                return lighting is null
                    ? "No ship lighting yet."
                    : $"Mode {mode}. " + lighting.Items.Describe() + (camera is { Ready: true }
                        ? FormattableString.Invariant($" Camera head ({camera.Head.X:F2}, {camera.Head.Y:F2}, {camera.Head.Z:F2}) forward ({camera.Forward.X:F2}, {camera.Forward.Y:F2}, {camera.Forward.Z:F2}).")
                        : "");
            case ["lighting", "on"]:
                lightingEnabled = true;
                lightingFailure = null;
                TestLog.Write("Ship lighting on.");
                return "Lighting on.";
            case ["lighting", "off"]:
                lightingEnabled = false;
                TestLog.Write("Ship lighting off.");
                return "Lighting off.";
            case ["lighting", "items", "on" or "off"]:
                itemLightsEnabled = words[2] == "on";
                TestLog.Write($"3D item lights {words[2]}.");
                return itemLightsEnabled
                    ? "Flashlights, diving suits and other carried lights shine in 3D from their source."
                    : "Carried lights go back into the flat 2D lightmap.";
            case ["lighting", "glows", "3d" or "layer"]:
                RenderSettings.Overrides[RenderSettings.Real3DLightsName] = words[2] == "3d" ? 1f : 0f;
                TestLog.Write($"Screen and lamp glows: {words[2]}.");
                return RenderSettings.Describe();
            case ["lighting", "settings"]:
                return RenderSettings.Describe() + " " + RenderSettings.DescribeDistances();
            case ["lighting", "sources"]:
                return lightingEnabled && lighting is not null
                    ? lighting.DescribeSources()
                    : "Lighting is off or the ship view has not been opened.";
            case ["lighting", "beams"]:
                return RenderSettings.DescribeBeams() + " " + (volumetricBeams?.Describe() ?? "No beams rendered yet.");
            case ["lighting", "beams", "shadows", "on" or "off"]:
                RenderSettings.Overrides[RenderSettings.VolumetricShadowsName] = words[3] == "on" ? 1f : 0f;
                TestLog.Write($"Volumetric beam shadows {words[3]}.");
                return RenderSettings.DescribeBeams();
            case ["lighting", "beams", "on" or "off"]:
                RenderSettings.Overrides[RenderSettings.VolumetricBeamsName] = words[2] == "on" ? 1f : 0f;
                TestLog.Write($"Volumetric beams {words[2]}.");
                return RenderSettings.DescribeBeams();
            case ["lighting", "set", var name, var text]:
                // The Workshop settings by name (Real3DLightBrightness 0.5, CarriedLights3D 0, ...).
                if (!float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float value))
                {
                    return $"Not a number: {text}.";
                }
                RenderSettings.Overrides[name] = value;
                TestLog.Write($"Lighting setting {name} = {value}.");
                return RenderSettings.Describe() + " " + RenderSettings.DescribeDistances();
            case ["lighting", "equip", var identifier, var slot]:
                return Equip(identifier, slot);
            case ["lighting", "drop", var identifier, var offset]:
                return float.TryParse(offset, NumberStyles.Float, CultureInfo.InvariantCulture, out float metres)
                    ? Drop(identifier, metres) : $"Not a number: {offset}.";
            case ["lighting", "compare"]:
                return lightingEnabled && lighting is not null && camera is not null
                    ? lighting.CompareWithVanilla(assembly, new Vector2(camera.Position.X, camera.Position.Y))
                    : "Lighting is off or the ship view has not been opened.";
            case ["lighting", "at", ..]:
                return lightingEnabled && lighting is not null
                    ? lighting.DescribePoint(words)
                    : "Lighting is off or the ship view has not been opened.";
            default:
                return "Use :3d lighting, lighting on, lighting off, lighting items on/off, lighting compare, or lighting at <X> <Y>.";
        }
    }

    /// <summary>Test helper: moves an item from the controlled character's inventory into a hand or clothing slot.</summary>
    private string Equip(string identifier, string slot)
    {
        Type TypeOf(string name) => assembly.GetType($"Barotrauma.{name}", throwOnError: true)!;
        object? character = HarmonyLib.AccessTools.Property(TypeOf("Character"), "Controlled").GetValue(null);
        if (character is null) { return "No controlled character."; }
        object inventory = HarmonyLib.AccessTools.Property(TypeOf("Character"), "Inventory").GetValue(character)!;
        Type slotType = TypeOf("InvSlotType");
        bool isSlot = Enum.TryParse(slotType, slot, ignoreCase: true, out object? slotValue);
        var items = ((System.Collections.IEnumerable)HarmonyLib.AccessTools.Property(inventory.GetType(), "AllItems").GetValue(inventory)!)
            .Cast<object>().Select(candidate => (Item: candidate, Name: Traverse.Create(candidate).Property("Prefab").Field("Identifier").GetValue()?.ToString()))
            .ToList();
        object? item = items.FirstOrDefault(entry => string.Equals(entry.Name, identifier, StringComparison.OrdinalIgnoreCase)).Item;
        if (item is null) { return $"No {identifier} in the inventory ({string.Join(", ", items.Select(entry => entry.Name))})."; }
        if (!isSlot)
        {
            // Not a slot: put the item into another carried item, such as a battery into a flashlight.
            object? holder = items.FirstOrDefault(entry => string.Equals(entry.Name, slot, StringComparison.OrdinalIgnoreCase)).Item;
            if (holder is null) { return $"Unknown slot {slot}, and no item {slot} to put {identifier} in."; }
            if (HarmonyLib.AccessTools.Property(holder.GetType(), "OwnInventory")?.GetValue(holder) is not { } contents) { return $"{slot} holds no items."; }
            MethodInfo insert = contents.GetType().GetMethods().Where(method => method.Name == "TryPutItem" &&
                method.GetParameters() is { Length: >= 6 } parameters && parameters[1].ParameterType == TypeOf("Character"))
                .OrderBy(method => method.GetParameters().Length).First();
            bool inserted = (bool)ReflectionCompat.Invoke(insert, contents, item, character, null, true, false, true)!;
            return inserted ? $"Put {identifier} in {slot}." : $"Could not put {identifier} in {slot}.";
        }
        Array slots = Array.CreateInstance(slotType, 1);
        slots.SetValue(slotValue, 0);
        MethodInfo put = inventory.GetType().GetMethods().Where(method => method.Name == "TryPutItem" &&
            method.GetParameters() is { Length: >= 6 } parameters && parameters[1].ParameterType == TypeOf("Character"))
            .OrderBy(method => method.GetParameters().Length).First();
        bool done = (bool)ReflectionCompat.Invoke(put, inventory, item, character, slots, true, false, true)!;
        return done ? $"Put {identifier} in {slot}." : $"Could not put {identifier} in {slot}.";
    }

    /// <summary>
    /// Test helper: <c>:3d lighting drop &lt;item&gt; &lt;metres&gt;</c> drops an item from the controlled character's
    /// inventory, moved that far along the submarine's X from the character and a little above the floor.
    /// </summary>
    private string Drop(string identifier, float metres)
    {
        Type TypeOf(string name) => assembly.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type characterType = TypeOf("Character"), itemType = TypeOf("Item");
        object? character = HarmonyLib.AccessTools.Property(characterType, "Controlled").GetValue(null);
        if (character is null) { return "No controlled character."; }
        object inventory = HarmonyLib.AccessTools.Property(characterType, "Inventory").GetValue(character)!;
        object? item = ((System.Collections.IEnumerable)HarmonyLib.AccessTools.Property(inventory.GetType(), "AllItems").GetValue(inventory)!)
            .Cast<object>().FirstOrDefault(candidate => string.Equals(
                Traverse.Create(candidate).Property("Prefab").Field("Identifier").GetValue()?.ToString(), identifier, StringComparison.OrdinalIgnoreCase));
        if (item is null) { return $"No {identifier} in the inventory."; }
        ReflectionCompat.Invoke(ReflectionCompat.Method(itemType, "Drop", characterType, typeof(bool), typeof(bool))!, item, character, true, true);
        var at = (Vector2)HarmonyLib.AccessTools.Property(characterType, "SimPosition").GetValue(character)!;
        // Barotrauma's simulation units are metres.
        MethodInfo move = itemType.GetMethods().First(method => method.Name == "SetTransform" &&
            method.GetParameters() is [{ ParameterType: var first }, { ParameterType: var second }, ..] &&
            first == typeof(Vector2) && second == typeof(float));
        object?[] arguments = move.GetParameters().Select(parameter => parameter.HasDefaultValue ? parameter.DefaultValue : null).ToArray();
        arguments[0] = at + new Vector2(metres, 0.3f);
        arguments[1] = 0f;
        move.Invoke(item, arguments);
        return FormattableString.Invariant($"Dropped {identifier} {metres:F1} m along X.");
    }

    /// <summary>
    /// Test helper: <c>:3d door open|close [#id]</c> sets the stock door's ShouldBeOpen, so it animates like a
    /// player using it. Without an id, the nearest door or hatch in front of the camera.
    /// </summary>
    private string DoorCommand(string[] words)
    {
        if (ship is null || camera is null) { return "Select :3d ship first."; }
        if (words.Length < 2 || words[1] is not ("open" or "close")) { return "Use :3d door open|close [#id] (ids from :3d damage doors)."; }
        ShipPortal? chosen = words.Length == 3 && words[2].StartsWith('#') &&
            ushort.TryParse(words[2].AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort id)
            ? ship.DoorById(id)
            : ship.NearestDoor(new Vector2(camera.Head.X, camera.Head.Y), new Vector2(camera.Forward.X, camera.Forward.Y));
        if (chosen?.Door is not { } door) { return "No such door or hatch (see :3d damage doors)."; }
        AccessTools.Property(door.GetType(), "ShouldBeOpen").SetValue(door, words[1] == "open");
        return $"{chosen.Kind ?? "Door"} {chosen.Id}: {(words[1] == "open" ? "opening" : "closing")}.";
    }

    private static void ApplyFog(IEffectFog target, (bool On, Vector3 Colour, float Start, float End) fog)
    {
        target.FogEnabled = fog.On;
        target.FogColor = fog.Colour;
        target.FogStart = fog.Start;
        target.FogEnd = fog.End;
    }

    /// <summary>Reads this frame's hull water and reports whether the eye is submerged.</summary>
    private bool UpdateWater(Vector3 eye)
    {
        if (!waterEnabled || ship is null) { return false; }
        try
        {
            if (!ReferenceEquals(waterShip, ship))
            {
                water?.Dispose();
                water = new WaterRenderer3D(assembly, ship.Layout);
                waterShip = ship;
            }
            water!.Update(eye);
            return water.Underwater;
        }
        catch (Exception error)
        {
            DisableWater(error);
            return false;
        }
    }

    private void DrawWater(GraphicsDevice graphics, Matrix view, Matrix projection, ShipLighting? shipLights,
        (bool On, Vector3 Colour, float Start, float End) fog)
    {
        if (!waterEnabled || water is null) { return; }
        try { water.Draw(graphics, view, projection, shipLights, waterTime, fog); }
        catch (Exception error) { DisableWater(error); }
    }

    /// <summary>The stock particles (fire, smoke, sparks, muzzle flashes, explosions) as billboards, after the water.</summary>
    private void DrawParticles(GraphicsDevice graphics, Matrix view, Matrix projection, ShipLighting? shipLights,
        (bool On, Vector3 Colour, float Start, float End) fog)
    {
        if (!vfxEnabled || vfxFailure is not null) { return; }
        try
        {
            particles3d ??= new ParticleRenderer3D(assembly);
            particles3d.Draw(graphics, view, projection, shipLights, interior!, ship!.Layout, fog, spritesEnabled ? entitySprites?.PlayerView : null,
                spritesEnabled ? entitySprites?.Muzzles : null);
        }
        catch (Exception error)
        {
            // Optional: the ship keeps drawing without particles.
            vfxFailure = error.GetBaseException().Message;
            particles3d?.Dispose();
            particles3d = null;
            TestLog.Write($"3D particles disabled after an error. {error}");
        }
    }

    /// <summary>
    /// <c>:3d damage</c> reports the hull damage. The rest are test helpers that change the stock simulation, as if the ship
    /// had been hit or repaired: <c>wall</c> sets the wall section the camera looks at (or nearest a sub-local point),
    /// <c>room</c> every section around the camera's hull, <c>door</c> the nearest door's condition, <c>weld</c> how stuck
    /// it is, and <c>repair</c> clears every wall section.
    /// </summary>
    private string DamageCommand(string[] words)
    {
        const string usage = "Use :3d damage, damage on|off, damage wall <percent> [x y], damage room <percent>, " +
            "damage doors, damage door <percent> [x y | #id], damage weld <percent> [x y | #id], damage item <percent>, damage repair, or damage dump.";
        static bool Percent(string text, out float ratio)
        {
            bool ok = float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) &&
                float.IsFinite(value) && value >= 0f && value <= 100f;
            ratio = ok ? value / 100f : 0f;
            return ok;
        }
        if (words is ["damage", "on" or "off"])
        {
            HullDamage.Enabled = words[1] == "on";
            TestLog.Write($"3D hull damage {words[1]}.");
            return HullDamage.Enabled ? "Hull damage is drawn on walls, doors and props." : "Hull damage is not drawn.";
        }
        if (ship is null || camera is null) { return "Select :3d ship first."; }
        if (words is ["damage"]) { return ship.DescribeDamage(); }
        if (ship.Layout.Damage is not { } damage) { return "Hull damage is unavailable (see the test log)."; }
        try
        {
            switch (words)
            {
                case ["damage", "doors"]:
                    return ship.ListDoors(new Vector2(camera.Head.X, camera.Head.Y));
                case ["damage", "item", var text] when Percent(text, out float ratio):
                    return DamageItem(ratio);
                case ["damage", "dump"]:
                    if (device is null) { return "No graphics device yet."; }
                    return damage.Dump(device, ship.Grid, ship.Layout.Cells.Select(cell => cell.Bounds),
                        Path.Combine(Environment.CurrentDirectory, "hull-damage-map.png"));
                case ["damage", "repair"]:
                {
                    int count = damage.SetDamage(new RoomRect(-1e4f, 1e4f, 2e4f, 2e4f), 0f, 0f);
                    return $"Repaired {count} wall sections.";
                }
                case ["damage", "room", var text] when Percent(text, out float ratio):
                {
                    if (ship.CurrentCell is not { } cell) { return "The camera is not in a hull."; }
                    int count = damage.SetDamage(cell.Bounds, 0.6f, ratio);
                    return FormattableString.Invariant($"Set {count} wall sections around {cell.Name} to {ratio:P0} damage.");
                }
                case ["damage", "wall", var text, ..] when Percent(text, out float ratio):
                {
                    Vector2 point;
                    if (words.Length == 5 &&
                        float.TryParse(words[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                        float.TryParse(words[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float y))
                    {
                        point = new Vector2(x, y);
                    }
                    else if (words.Length == 3) { point = LookedAtWall(); }
                    else { return usage; }
                    if (damage.Nearest(point) is not { } section) { return "No wall sections on this submarine."; }
                    damage.SetDamage(section.Bounds, -0.01f, ratio);
                    RoomRect r = section.Bounds;
                    return FormattableString.Invariant(
                        $"Set the {(section.Horizontal ? "floor/ceiling" : "wall")} section at ({r.MidX:F2}, {r.Top - r.Height / 2:F2}) m, {r.Width:F2} x {r.Height:F2} m, from {section.Ratio:P0} to {ratio:P0} damage.");
                }
                case ["damage", "door" or "weld", var text, ..] when Percent(text, out float ratio):
                {
                    // The door nearest a given sub-local point, or the nearest one in front of the camera.
                    Vector2 head = new(camera.Head.X, camera.Head.Y);
                    Vector2? facing = new Vector2(camera.Forward.X, camera.Forward.Y);
                    if (words.Length == 5 &&
                        float.TryParse(words[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float doorX) &&
                        float.TryParse(words[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float doorY))
                    {
                        head = new Vector2(doorX, doorY);
                        facing = null;
                    }
                    ShipPortal? chosen;
                    if (words.Length == 4 && words[3].StartsWith('#') &&
                        ushort.TryParse(words[3].AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort id))
                    {
                        chosen = ship.DoorById(id);
                    }
                    else if (words.Length is 3 or 5) { chosen = ship.NearestDoor(head, facing); }
                    else { return usage; }
                    if (chosen is not { Item: { } item } portal) { return "No such door or hatch (see :3d damage doors)."; }
                    if (words[1] == "door")
                    {
                        PropertyInfo condition = AccessTools.Property(item.GetType(), "Condition");
                        float max = (float)AccessTools.Property(item.GetType(), "MaxCondition").GetValue(item)!;
                        condition.SetValue(item, (1f - ratio) * max);
                    }
                    else if (portal.Door is { } door)
                    {
                        AccessTools.Property(door.GetType(), "Stuck").SetValue(door, ratio * 100f);
                    }
                    return FormattableString.Invariant(
                        $"{portal.Kind ?? "Door"} {portal.Id}: {portal.Damage?.Invoke() ?? 0f:P0} damaged, {portal.Weld?.Invoke() ?? 0f:P0} welded{(words[1] == "weld" && portal.OpenFraction?.Invoke() > 0.01f ? " (vanilla only welds a closed door)" : "")}.");
                }
                default:
                    return usage;
            }
        }
        catch (Exception error)
        {
            return $"Damage helper failed: {error.GetBaseException().Message}";
        }

        // Sets the condition of the fixed item nearest a point 1 m in front of the head (not doors, not carried items).
        string DamageItem(float ratio)
        {
            Type TypeOf(string name) => assembly.GetType($"Barotrauma.{name}", throwOnError: true)!;
            Type itemType = TypeOf("Item"), map = TypeOf("MapEntity"), submarineType = TypeOf("Submarine");
            if (interior is null) { return "No active interior."; }
            Vector2 hidden = (Vector2)AccessTools.Property(submarineType, "HiddenSubPosition").GetValue(interior)!;
            PropertyInfo owner = AccessTools.Property(map, "Submarine"), rect = AccessTools.Property(map, "Rect");
            PropertyInfo parent = AccessTools.Property(itemType, "ParentInventory"), maxCondition = AccessTools.Property(itemType, "MaxCondition");
            PropertyInfo condition = AccessTools.Property(itemType, "Condition");
            HashSet<object> doors = ship!.Layout.Portals.Select(portal => portal.Item).OfType<object>().ToHashSet(ReferenceEqualityComparer.Instance);
            Vector2 target = new Vector2(camera!.Head.X, camera.Head.Y) + new Vector2(camera.Forward.X, camera.Forward.Y);
            object? best = null;
            float bestDistance = 3f;
            foreach (object item in (IEnumerable)AccessTools.Field(itemType, "ItemList").GetValue(null)!)
            {
                if (!ReferenceEquals(owner.GetValue(item), interior) || parent.GetValue(item) is not null || doors.Contains(item) ||
                    (float)maxCondition.GetValue(item)! <= 0f)
                {
                    continue;
                }
                Rectangle r = (Rectangle)rect.GetValue(item)!;
                Vector2 centre = new((r.X + r.Width / 2f - hidden.X) / 100f, (r.Y - r.Height / 2f - hidden.Y) / 100f);
                float distance = Vector2.Distance(centre, target);
                if (distance >= bestDistance) { continue; }
                best = item;
                bestDistance = distance;
            }
            if (best is null) { return "No fixed item within 3 m of the point in front of the camera."; }
            condition.SetValue(best, (1f - ratio) * (float)maxCondition.GetValue(best)!);
            return FormattableString.Invariant($"Set {best} to {ratio:P0} damage ({bestDistance:F2} m from the point in front of the camera).");
        }

        // Where the camera's view meets its hull's outline, in sub-local metres (or the head, looking along the depth).
        Vector2 LookedAtWall()
        {
            Vector2 origin = new(camera!.Head.X, camera.Head.Y);
            Vector2 direction = new(camera.Forward.X, camera.Forward.Y);
            if (ship!.CurrentCell is not { } cell || direction.LengthSquared() < 0.04f) { return origin; }
            direction.Normalize();
            float t = float.MaxValue;
            RoomRect b = cell.Bounds;
            if (direction.X > 1e-4f) { t = MathF.Min(t, (b.Right - origin.X) / direction.X); }
            if (direction.X < -1e-4f) { t = MathF.Min(t, (b.Left - origin.X) / direction.X); }
            if (direction.Y > 1e-4f) { t = MathF.Min(t, (b.Top - origin.Y) / direction.Y); }
            if (direction.Y < -1e-4f) { t = MathF.Min(t, (b.Bottom - origin.Y) / direction.Y); }
            return origin + direction * MathF.Max(0f, t);
        }
    }

    private string VfxCommand(string[] words)
    {
        switch (words)
        {
            case ["vfx", "on"]:
                vfxEnabled = true;
                vfxFailure = null;
                break;
            case ["vfx", "off"]:
                vfxEnabled = false;
                break;
            case ["vfx", "list"]:
                return particles3d?.List() ?? "No particles drawn yet.";
            case ["vfx"]:
                break;
            default:
                return "Use :3d vfx, vfx list, vfx on, or vfx off.";
        }
        if (vfxFailure is not null) { return $"3D particles disabled after an error: {vfxFailure}"; }
        if (!vfxEnabled) { return "3D particles off."; }
        return particles3d?.Describe() ?? "3D particles on; none drawn yet (select :3d ship).";
    }

    private void DisableWater(Exception error)
    {
        // Water is optional: the ship keeps drawing dry.
        waterEnabled = false;
        underwaterFrame = false;
        waterFailure = error.GetBaseException().Message;
        TestLog.Write($"3D water disabled after an error. {error}");
    }

    private string WaterCommand(string[] words)
    {
        switch (words)
        {
            case ["water"]:
                if (waterFailure is not null) { return $"Water disabled after an error: {waterFailure}"; }
                if (!waterEnabled) { return "Water off. Flooded hulls look dry in the 3D view."; }
                return water?.Describe() ?? "Select :3d ship first.";
            case ["water", "on"]:
                waterEnabled = true;
                waterFailure = null;
                return "Water on.";
            case ["water", "off"]:
                waterEnabled = false;
                underwaterFrame = false;
                return "Water off.";
            case ["water", "particles", "on"]:
            case ["water", "particles", "off"]:
                if (water is null) { return "Select :3d ship first."; }
                water.ParticlesEnabled = words[2] == "on";
                return water.Describe();
            case ["water", "post", "on"]:
            case ["water", "post", "off"]:
                if (water is null) { return "Select :3d ship first."; }
                water.PostEnabled = words[2] == "on";
                return water.Describe();
            case ["water", "fill", var percent]:
                return water is not null && camera is not null
                    ? water.Fill(new Vector2(camera.Position.X, camera.Position.Y), percent)
                    : "Select :3d ship first.";
            case ["water", "at", ..]:
                return water?.DescribePoint(words) ?? "Select :3d ship first.";
            default:
                return "Use :3d water, water on, water off, water particles on/off, water post on/off, water fill <percent>, or water at <X> <Y>.";
        }
    }

    private void PrepareEntitySprites()
    {
        if (!spritesEnabled) { return; }
        try
        {
            entitySprites ??= new EntitySprites(assembly);
            entitySprites.Ship = ship;
        }
        catch (Exception error)
        {
            spritesEnabled = false;
            spriteFailure = error.GetBaseException().Message;
            TestLog.Write($"Entity sprites disabled after an error. {error}");
        }
    }

    /// <summary>
    /// <see cref="RenderSettings.HeadFollowsLook"/> for the local body: the head's turn from the body towards the view
    /// (within the look clamp) and the view's elevation. None while the camera isn't the character's own eyes (periscope,
    /// surveillance, spectating, VR), while the body lies or sits in a fixed pose, or in third person unless
    /// <see cref="RenderSettings.HeadFollowsLookThirdPerson"/> is on.
    /// </summary>
    private (float Yaw, float? Pitch) LocalHeadLook(float bodyYaw, bool vr)
    {
        if (!RenderSettings.HeadFollowsLook || camera is null || vr || VrIntegration.Active || camera.FixedBodyPose ||
            camera.TurretView || camera.SurveillanceView || camera.Spectating ||
            camera.ThirdPerson && !RenderSettings.HeadFollowsLookThirdPerson)
        {
            return (0f, null);
        }
        Vector3 forward = camera.Forward;
        float pitch = MathF.Asin(Math.Clamp(forward.Y, -1f, 1f));
        float yaw = forward.X * forward.X + forward.Z * forward.Z > 1e-6f
            ? BodyYaw.WrapPi(MathF.Atan2(forward.Z, forward.X) - bodyYaw) : 0f;
        float limit = MathHelper.ToRadians(camera.HeadYawLimitDegrees);
        return (Math.Clamp(yaw, -limit, limit), pitch);
    }

    private void DrawEntitySprites(GraphicsDevice graphics, ShipLighting? shipLights, float delta, Vector3? vrEye = null)
    {
        if (!spritesEnabled || entitySprites is null)
        {
            if (camera is not null) { camera.MachineYaw = null; }
            return;
        }
        try
        {
            entitySprites.Lighting = shipLights;
            if (IsCameraMode(mode) && camera!.Ready)
            {
                float bodyYaw = !camera.FixedBodyPose && !camera.OnLadder ? VrIntegration.BodyYaw ?? camera.BodyYawRadians : camera.BodyYawRadians;
                (float headYaw, float? headPitch) = LocalHeadLook(bodyYaw, vrEye.HasValue);
                entitySprites.PlayerView = new PlayerViewState(camera.Actor!, camera.RenderHead, bodyYaw,
                    !camera.ThirdPerson && (vrEye.HasValue || !camera.TurretView && !camera.SurveillanceView),
                    vrEye ?? camera.Position, camera.Forward, camera.Right, camera.FixedFurniture, camera.FixedBodyPose,
                    camera.LadderCenterOffset, camera.Bunk, camera.SwimElevation, camera.SwimPoseBlend,
                    camera.SwimPitchAdjustment, camera.SwimBodyOffset, headYaw, headPitch);
            }
            else { entitySprites.PlayerView = null; }
            if (entitySprites.PlayerView is not null) { playerViewAt = Environment.TickCount64; }
            Vector2? viewHalfSize = null;
            if (!vrEye.HasValue && camera!.TurretView)
            {
                Matrix projection = effect!.Projection;
                // Cull against the far hull face, with room for parts whose pivots are just offscreen.
                float depth = camera.TurretDistance + ShipInterior.HalfDepth;
                viewHalfSize = new Vector2(depth / projection.M11, depth / projection.M22) + new Vector2(3f);
            }
            long timer = System.Diagnostics.Stopwatch.GetTimestamp();
            entitySprites.Draw(graphics, cutout!, lit!, interior!, vrEye ?? camera!.Position, delta, viewHalfSize);
            if (Elapsed(timer) is var spritesMs and > SpikeMs) { TestLog.Write(FormattableString.Invariant($"Build timing: items and characters pass {spritesMs:F0} ms.")); }
            if (!vrEye.HasValue)
            {
                camera!.HoldingItem = entitySprites.LocalHolding;
                camera.MachineYaw = entitySprites.LocalMachineYaw;
            }
        }
        catch (Exception error)
        {
            spritesEnabled = false;
            spriteFailure = error.GetBaseException().Message;
            TestLog.Write($"Entity sprites disabled after an error. {error}");
        }
    }

    /// <summary>The characters' glass, after every opaque prop and window has written depth.</summary>
    private void DrawCharacterGlass(Matrix view, Matrix projection)
    {
        if (entitySprites is null || cutout is null) { return; }
        try
        {
            if (spritesEnabled)
            {
                cutout.View = view;
                cutout.Projection = projection;
                cutout.World = Matrix.Identity;
                entitySprites.DrawGlass(cutout);
            }
        }
        catch (Exception error)
        {
            spritesEnabled = false;
            spriteFailure = error.GetBaseException().Message;
            TestLog.Write($"Entity sprites disabled after an error. {error}");
        }
        finally { entitySprites.DeferGlass = false; }
    }

    private AimMarker? aimMarker;
    private bool aimMarkerFailed;

    /// <summary>The optional aim-point marker at last frame's interaction hit (see <see cref="AimMarker"/>).</summary>
    private void DrawAimMarker(GraphicsDevice graphics, Matrix view, Matrix projection, Vector3 eye, bool turretView, float elapsed)
    {
        if (aimMarkerFailed || turretView || !RenderSettings.AimMarker || gameplay is not { ShowHud: true } play ||
            play.AimHitDistance is not float distance || camera is null)
        {
            aimMarker?.Hide();
            return;
        }
        try
        {
            aimMarker ??= new AimMarker(graphics);
            aimMarker.Draw(graphics, view, projection, camera.PickOrigin, camera.Forward, distance,
                (AimTarget)(int)play.AimTarget, eye, elapsed);
        }
        catch (Exception error)
        {
            aimMarkerFailed = true;
            aimMarker?.Dispose();
            aimMarker = null;
            TestLog.Write($"Aim marker disabled after an error. {error}");
        }
    }

    /// <summary>First person: the local arms and held items over the finished scene, water included.</summary>
    private void DrawForeground(GraphicsDevice graphics, Matrix view, Matrix projection)
    {
        if (!spritesEnabled || entitySprites is null || cutout is null) { return; }
        try
        {
            cutout.View = view;
            cutout.Projection = projection;
            cutout.World = Matrix.Identity;
            entitySprites.DrawForeground(cutout);
        }
        catch (Exception error)
        {
            spritesEnabled = false;
            spriteFailure = error.GetBaseException().Message;
            TestLog.Write($"Entity sprites disabled after an error in the foreground pass. {error}");
        }
    }

    private void PrepareExterior(GraphicsDevice graphics)
    {
        if (exteriorFailure is not null) { return; }
        try
        {
            exteriorLevel ??= new ExteriorLevel(assembly);
            if (exteriorLevel.Loaded is not { } level)
            {
                exterior?.Dispose();
                exterior = null;
                return;
            }
            if (exterior is null || !exterior.Matches(level, ShipInterior.HalfDepth))
            {
                exterior?.Dispose();
                exterior = null;
                exterior = new ExteriorRenderer(graphics, exteriorLevel, level, ShipInterior.HalfDepth);
            }
        }
        catch (Exception error) { DisableExterior(error); }
    }

    private void UpdateExterior(GraphicsDevice graphics, Vector3 eye, bool eva,
        (Vector2 Position, Vector2 Normal)? hatch, bool turretView)
    {
        try { exterior?.Update(graphics, camera!.ShipWorldOrigin, eye, eva, hatch, turretView); }
        catch (Exception error) { DisableExterior(error); }
    }

    private void DrawExterior(GraphicsDevice graphics, Matrix view, Matrix projection, (Vector2 Position, Vector2 Normal)? hatch,
        ShipLighting? shipLights, ItemLights.Light? turretLamp)
    {
        try { exterior?.Draw(graphics, view, projection, hatch, ExteriorLamps(shipLights), waterTime,
            turretLamp.HasValue ? camera!.TurretDistance : 0f, null); }
        catch (Exception error) { DisableExterior(error); }
    }

    private readonly List<ItemLights.Light> exteriorLamps = [];

    /// <summary>
    /// Lights for the open water this frame: every powered, switched-on turret searchlight, then carried lights
    /// (suit lamps, flashlights). A turret whose light is off adds nothing, as in the 2D view.
    /// </summary>
    private IReadOnlyList<ItemLights.Light> ExteriorLamps(ShipLighting? shipLights)
    {
        exteriorLamps.Clear();
        if (shipLights is not { Active: true }) { return exteriorLamps; }
        exteriorLamps.AddRange(shipLights.Items.Exterior);
        exteriorLamps.AddRange(shipLights.Items.Active);
        AddNearbySearchlights(exteriorLamps);
        return exteriorLamps;
    }

    /// <summary>
    /// The turret searchlights of the nearby interiors (your own ship while you're in a wreck), moved into this
    /// interior's frame. Each ship collects its own lights, so without this they'd only show from inside their ship.
    /// </summary>
    private void AddNearbySearchlights(List<ItemLights.Light> into)
    {
        if (!lightingEnabled) { return; }
        foreach (var (_, nearby, offset) in visibleInteriors)
        {
            if (nearby.Lighting is not { Active: true } nearbyLights) { continue; }
            foreach (ItemLights.Light light in nearbyLights.Items.Exterior)
            {
                into.Add(light with { Position = light.Position + offset });
            }
        }
    }

    /// <summary>The level's stock water particles as layers in the open water (see <see cref="WaterParticleLayers"/>).</summary>
    private void DrawWaterLayers(GraphicsDevice graphics, Matrix view, Matrix projection,
        (bool On, Vector3 Colour, float Start, float End) fog)
    {
        if (!waterLayersEnabled || camera is null || exteriorLevel?.Loaded is not { } level) { return; }
        try
        {
            waterLayers ??= new WaterParticleLayers(graphics);
            var (start, end) = fog.On ? (fog.Start, fog.End)
                : UnderwaterLook.FogRange(UnderwaterLook.LinearFogStart, UnderwaterLook.LinearFogEnd);
            IReadOnlyList<ItemLights.Light> lamps = exteriorLamps;
            waterLayers.Draw(graphics, view, projection, camera.ShipWorldOrigin, exteriorLevel.WaterCurrent(level),
                waterTime, start, end, lamps);
        }
        catch (Exception error)
        {
            // Optional atmosphere: the exterior keeps drawing without it.
            waterLayersEnabled = false;
            waterLayers?.Dispose();
            waterLayers = null;
            TestLog.Write($"Water particle layers disabled after an error. {error}");
        }
    }

    private void DrawSnow(GraphicsDevice graphics, Matrix view, Matrix projection, ShipLighting? shipLights)
    {
        if (!snowEnabled || snowFailure is not null || ship is null || camera is null) { return; }
        try
        {
            snow ??= new MarineSnow(graphics);
            Vector2 current = exteriorLevel?.Loaded is { } level ? exteriorLevel.WaterCurrent(level) : Vector2.Zero;
            snow.Current = new Vector3(current, 0f);
            IReadOnlyList<ItemLights.Light> lamps = shipLights is { Active: true } ? shipLights.Items.Active : [];
            ShipInterior hulls = ship;
            snow.Draw(graphics, view, projection, camera.ShipWorldOrigin, waterTime, lamps,
                local => MathF.Abs(local.Z) < ShipInterior.HalfDepth && hulls.Contains(new Vector2(local.X, local.Y)));
        }
        catch (Exception error)
        {
            // Optional: the exterior keeps drawing without it.
            snowFailure = error.GetBaseException().Message;
            snow?.Dispose();
            snow = null;
            TestLog.Write($"Marine snow disabled after an error. {error}");
        }
    }

    private void DrawCreatures(GraphicsDevice graphics, Matrix view, Matrix projection, ShipLighting? shipLights,
        bool turretView, float fogStart, float fogEnd)
    {
        if (!creaturesEnabled || creatureFailure is not null || camera is null || exterior is not { } terrain ||
            exteriorLevel?.Loaded is not { } level) { return; }
        try
        {
            if (creatures is null || !ReferenceEquals(creatureLevel, level))
            {
                ReleaseCreatures();
                creatures = new AmbientCreatures(graphics, AmbientCreatureCatalog.Read(assembly, level));
                creatureLevel = level;
                TestLog.Write(creatures.Describe());
            }
            IReadOnlyList<ItemLights.Light> lamps = shipLights is { Active: true } ? shipLights.Items.Active : [];
            if (!turretView)
            {
                (fogStart, fogEnd) = UnderwaterLook.FogRange(UnderwaterLook.LinearFogStart, UnderwaterLook.LinearFogEnd);
            }
            creatures.Draw(graphics, view, projection, camera.ShipWorldOrigin, waterTime, lamps, terrain.WaterClearance,
                exteriorLevel.WaterCurrent(level), fogStart, fogEnd);
        }
        catch (Exception error)
        {
            // Optional: the exterior keeps drawing without them.
            creatureFailure = error.GetBaseException().Message;
            ReleaseCreatures();
            TestLog.Write($"Ambient creatures disabled after an error. {error}");
        }
    }

    private void ReleaseCreatures()
    {
        creatures?.Dispose();
        creatures = null;
        creatureLevel = null;
    }

    private void DisableExterior(Exception error)
    {
        exterior?.Dispose();
        exterior = null;
        exteriorFailure = error.GetBaseException().Message;
        TestLog.Write($"Exterior disabled after an error. {error}");
    }

    private bool SampleCamera(out Matrix view, double elapsed) => mode switch
    {
        ViewMode.EngineRoom => camera!.Sample(interior!, out view, room!.Origin, room.Contains, elapsed),
        ViewMode.Ship => camera!.Sample(interior!, out view, Vector2.Zero, elapsed: elapsed, depthRange: ShipDepth, cast: ship!.Cast,
            turretView: true, furniturePose: PlayerFurniturePose, caveDepthRange: CaveDepth, caveCast: CastCave,
            terrainSweep: SweepTerrain, surveillance: SurveillanceEye),
        _ => camera!.Sample(interior!, out view, elapsed: elapsed),
    };

    /// <summary>Surveillance view: where to look from when the player watches this camera item (see <see cref="EntitySprites.SurveillanceEye"/>).</summary>
    private (Vector3 Eye, float Yaw, float Pitch, bool FacesUp)? SurveillanceEye(object item) =>
        entitySprites is not null && interior is not null ? entitySprites.SurveillanceEye(item, interior) : null;

    private (float Min, float Max)? CaveDepth(Vector2 from, Vector2 to, float maxDepth) =>
        exterior?.CaveDepthRange(from, to, maxDepth);

    /// <summary>Sphere sweep through the level's rock from a level point (metres), for the periscope camera.</summary>
    private float SweepTerrain(Vector3 level, Vector3 direction, float max, float radius) =>
        exterior?.SweepTerrain(level, direction, max, radius) ?? max;

    private float CastCave(Vector3 origin, Vector3 direction, float max) =>
        exterior?.CastCave(origin + new Vector3(camera!.ShipWorldOrigin, 0f), direction, max) ?? max;

    private ExteriorRenderer.WallImpact? ProjectCaveImpact(object wall, Vector2? stockHit)
    {
        if (mode != ViewMode.Ship || !vfxEnabled || camera is not { Ready: true } || exterior is null) { return null; }
        Vector2? hit = stockHit / displayUnitsPerMetre;
        return exterior.CaveImpact(wall, hit, camera.Position + new Vector3(camera.ShipWorldOrigin, 0f), camera.Forward, waterTime);
    }

    private FirstPersonCamera.FurniturePose? PlayerFurniturePose(object character) =>
        spritesEnabled ? entitySprites?.GetFurniturePose(character, interior!) : null;

    /// <summary>The depth range allowed here: a funnel into open door and hatch frames, in front of a centred machine.</summary>
    private (float Min, float Max)? ShipDepth(Vector2 local)
    {
        if (!ship!.Contains(local)) { return null; }
        (float Min, float Max)? range = ship.DepthRange(local);
        if (entitySprites?.MachineDepth(local) is float front)
        {
            range = (MathF.Max(range?.Min ?? front, front), range?.Max ?? float.PositiveInfinity);
        }
        return range;
    }

    private static bool IsCameraMode(ViewMode value) => value is ViewMode.FirstPerson or ViewMode.EngineRoom or ViewMode.Ship;

    private void Composite(GraphicsDevice graphics)
    {
        if (target is null || compositor is not { } batch) { return; }
        var state = new GraphicsState(this, graphics);
        try
        {
            Viewport viewport = graphics.Viewport;
            var area = new Rectangle((viewport.Width - target.Width) / 2,
                (viewport.Height - target.Height) / 2, target.Width, target.Height);
            bool drawn = underwaterFrame && mode == ViewMode.Ship && water is not null &&
                water.DrawUnderwater(batch, graphics, target, area, waterTime);
            if (!drawn)
            {
                // The ship frame has its own background and already contains all 3D transparency.
                // Cutout textures can leave fractional alpha in the target after writing their RGB.
                BlendState blend = mode == ViewMode.Ship ? BlendState.Opaque : BlendState.NonPremultiplied;
                batch.Begin(SpriteSortMode.Deferred, blend, SamplerState.PointClamp,
                    DepthStencilState.None, RasterizerState.CullNone);
                try { batch.Draw(target, area, Color.White); }
                finally { batch.End(); }
            }
            // UnderwaterBrightness dims only the unlit water, rock and background (UnderwaterLook); lamps, carried lights and
            // their beams keep their full strength, as in the 2D view.
            if (mode == ViewMode.Ship && camera is { } shipCamera)
            {
                worldMarkers?.SetFrame(shipViewProjection, area, shipCamera.ShipDrawOrigin, shipCamera.Head,
                    spritesEnabled ? entitySprites?.PickSurfaces : null);
            }
            frames++;
        }
        finally
        {
            state.Restore(graphics);
        }
    }

    private Texture2D SolidPixel(GraphicsDevice graphics)
    {
        if (solidPixel is null)
        {
            solidPixel = new Texture2D(graphics, 1, 1);
            solidPixel.SetData(new[] { Color.White });
        }
        return solidPixel;
    }

    private void EnsureResources(GraphicsDevice graphics, int width, int height)
    {
        if (!ReferenceEquals(device, graphics))
        {
            if (device is not null) { device.DeviceResetting -= OnDeviceResetting; }
            ReleaseResources();
            device = graphics;
            device.DeviceResetting += OnDeviceResetting;
        }

        compositor ??= new SpriteBatch(graphics);
        checkerboard ??= CubeGeometry.CreateTexture(graphics);
        effect ??= new BasicEffect(graphics)
        {
            TextureEnabled = true,
            Texture = checkerboard,
        };
        if (target is null || target.Width != width || target.Height != height)
        {
            target?.Dispose();
            target = new RenderTarget2D(graphics, width, height, false, SurfaceFormat.Color, DepthFormat.Depth24);
        }
    }

    private void OnDeviceResetting(object? sender, EventArgs args) => ReleaseResources();

    /// <summary>
    /// Changes which submarine is the interior without rebuilding what is already built: swimming from your ship into a
    /// wreck, the wreck's interior (built while it was a nearby interior) becomes the main one, and your ship's moves to
    /// the nearby interiors. Building a ShipInterior takes a second or more, so a rebuild of both made a lag spike at
    /// every hatch. Interiors with a docked outpost are merged layouts, so those are rebuilt as before.
    /// </summary>
    private void SwapInteriors(object? previous, object? previousOutpost, object? next, object? outpost)
    {
        NearbyInterior? reuse = null;
        if (next is not null && outpost is null && nearbyInteriors.Remove(next, out NearbyInterior? cached)) { reuse = cached; }
        ShipInterior? keep = previous is not null && previousOutpost is null && !ReferenceEquals(previous, next) ? ship : null;
        if (keep is not null) { ship = null; }
        lighting?.Dispose();
        lighting = null;
        water?.Dispose();
        water = null;
        waterShip = null;
        ship?.Dispose();
        ship = null;
        visibleInteriors.Clear();
        failedInteriors.Clear();
        nearbyPicks.Clear();
        if (reuse is not null)
        {
            // Its lighting and sprites were set up for the nearby pass (offset, fixtures only); the main pass makes its own.
            reuse.Sprites?.Dispose();
            reuse.Lighting?.Dispose();
            ship = reuse.Ship;
            TestLog.Write($"Interior {interiorName}: reused the nearby interior, no rebuild.");
        }
        if (keep is not null)
        {
            if (removed.GetValue(previous!) is true) { keep.Dispose(); }
            else { nearbyInteriors[previous!] = new NearbyInterior(keep); }
        }
        // Nearby interiors now outlive a switch; drop the ones whose submarine is gone (a new round, a removed wreck).
        foreach (object gone in nearbyInteriors.Keys.Where(sub => removed.GetValue(sub) is true).ToArray())
        {
            nearbyInteriors[gone].Dispose();
            nearbyInteriors.Remove(gone);
        }
    }

    private void ReleaseInteriorResources()
    {
        foreach (NearbyInterior nearby in nearbyInteriors.Values) { nearby.Dispose(); }
        nearbyInteriors.Clear();
        visibleInteriors.Clear();
        failedInteriors.Clear();
        nearbyPicks.Clear();
        lighting?.Dispose();
        lighting = null;
        water?.Dispose();
        water = null;
        waterShip = null;
        ship?.Dispose();
        ship = null;
    }

    private sealed class NearbyInterior(ShipInterior ship) : IDisposable
    {
        internal ShipInterior Ship { get; } = ship;
        internal ShipLighting? Lighting;
        internal EntitySprites? Sprites;

        public void Dispose()
        {
            Sprites?.Dispose();
            Lighting?.Dispose();
            Ship.Dispose();
        }
    }

    private void ReleaseResources()
    {
        target?.Dispose();
        effect?.Dispose();
        cutout?.Dispose();
        lit?.Dispose();
        ReleaseInteriorResources();
        checkerboard?.Dispose();
        compositor?.Dispose();
        solidPixel?.Dispose();
        cubeMesh?.Dispose();
        sceneMesh?.Dispose();
        room?.Dispose();
        exterior?.Dispose();
        exterior = null;
        volumetricBeams?.Dispose();
        volumetricBeams = null;
        entitySprites?.Dispose();
        particles3d?.Dispose();
        particles3d = null;
        snow?.Dispose();
        snow = null;
        aimMarker?.Dispose();
        aimMarker = null;
        waterLayers?.Dispose();
        waterLayers = null;
        ReleaseCreatures();
        target = null;
        effect = null;
        cutout = null;
        lit = null;
        checkerboard = null;
        compositor = null;
        solidPixel = null;
        cubeMesh = null;
        sceneMesh = null;
        room = null;
        entitySprites = null;
        roomAssets = null;
    }

    private void Toggle() => SetMode(mode == ViewMode.Vanilla ? lastMode : ViewMode.Vanilla);

    private void SetMode(ViewMode value)
    {
        if (mode == value) { return; }
        if (IsCameraMode(mode)) { camera?.Suspend(); }
        if (mode == ViewMode.Ship) { gameplay?.Suspend(); }
        worldCapturePending = false;
        mode = value;
        if (value != ViewMode.Vanilla)
        {
            lastMode = value;
            failure = null;
            angle = 0;
        }
        TestLog.Write($"Render view set to {mode}.");
    }

    private void DisableAfterFailure(Exception error)
    {
        SetMode(ViewMode.Vanilla);
        failure = error.GetBaseException().Message;
        TestLog.Write($"3D smoke pass disabled after an error. {error}");
    }

    private sealed class GraphicsState(SmokeRenderer renderer, GraphicsDevice graphics)
    {
        private readonly Viewport viewport = graphics.Viewport;
        private readonly Rectangle scissor = graphics.ScissorRectangle;
        private readonly BlendState blend = graphics.BlendState;
        private readonly DepthStencilState depth = graphics.DepthStencilState;
        private readonly RasterizerState rasterizer = graphics.RasterizerState;
        private readonly SamplerState sampler = graphics.SamplerStates[0];
        private readonly Texture texture = graphics.Textures[0];
        private readonly SamplerState lightSampler = graphics.SamplerStates[1];
        private readonly Texture lightTexture = graphics.Textures[1];
        // The hull-damage shader also binds slots 2 (damage map) and 3 (stencil).
        private readonly SamplerState damageSampler = graphics.SamplerStates[2];
        private readonly Texture damageTexture = graphics.Textures[2];
        private readonly SamplerState stencilSampler = graphics.SamplerStates[3];
        private readonly Texture stencilTexture = graphics.Textures[3];
        private readonly IndexBuffer index = graphics.Indices;
        private readonly VertexBufferBinding[] vertices = (VertexBufferBinding[])renderer.getVertexBindings
            .Invoke(renderer.vertexBuffers.GetValue(graphics), null)!;
        private readonly object? vertexShader = renderer.vertexShader.GetValue(graphics);
        private readonly object? pixelShader = renderer.pixelShader.GetValue(graphics);

        internal void Restore(GraphicsDevice device)
        {
            device.Viewport = viewport;
            device.ScissorRectangle = scissor;
            device.BlendState = blend;
            device.DepthStencilState = depth;
            device.RasterizerState = rasterizer;
            device.SamplerStates[0] = sampler;
            device.Textures[0] = texture;
            device.SamplerStates[1] = lightSampler;
            device.Textures[1] = lightTexture;
            device.SamplerStates[2] = damageSampler;
            device.Textures[2] = damageTexture;
            device.SamplerStates[3] = stencilSampler;
            device.Textures[3] = stencilTexture;
            // A buffer disposed during the 3D frame (the device's user-primitive buffer is reallocated when a draw
            // outgrows it) must not be put back: the next stock draw would apply it and crash.
            device.Indices = index is { IsDisposed: false } ? index : null;
            if (Array.Exists(vertices, binding => binding.VertexBuffer is { IsDisposed: true })) { device.SetVertexBuffer(null); }
            else { device.SetVertexBuffers(vertices); }
            renderer.vertexShader.SetValue(device, vertexShader);
            renderer.pixelShader.SetValue(device, pixelShader);
        }
    }
}
