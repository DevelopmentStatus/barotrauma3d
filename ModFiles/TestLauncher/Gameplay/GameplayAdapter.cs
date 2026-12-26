using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Barotrauma3D.Rendering;

namespace Barotrauma3D.Gameplay;

internal sealed class GameplayAdapter
{
    internal enum TargetState { None, Wall, Denied, Ready }
    /// <summary>What the aim marker is on, for its colour: a plain surface, or what using it would do.</summary>
    internal enum AimKind { Surface, Item, Ladder, Character, Denied }
    private const float ProjectionLimit = 0.12f;
    private const float AimDistance = 1000f;
    /// <summary>Left-stick deflection that climbs a held ladder, so a slightly angled stick does not change deck.</summary>
    private const float VerticalStick = 0.3f;
    /// <summary>Sideways left-stick deflection that steps off a ladder.</summary>
    private const float DismountStick = 0.6f;
    /// <summary>Ladder auto-grab: how far down the camera looks (sin of about 30Â°) before W climbs down instead of up.</summary>
    private const float LookDownClimb = 0.5f;
    /// <summary>Stairs by look: how far up the camera looks (sin of about 12Â°) before W takes stairs.</summary>
    private const float LookUpStairs = 0.2f;
    /// <summary>Swim effort of a full stroke without sprinting (a sprint stroke is 1); scales the swimming field of view.</summary>
    private const float SwimCruiseEffort = 0.6f;
    /// <summary>sin 22.5Â°: on a unit stroke, a key is held when its axis is within 67.5Â° of the stroke (nearest octant).</summary>
    private const float OctantThreshold = 0.38268343f;
    private static GameplayAdapter? installed;

    private readonly PropertyInfo controlled, network, mouseOnUi, cursor, position, worldPosition, itemName, viewTarget,
        canMove, inWater, climbing, overrideMovement, canRun, speedMultiplier;
    private readonly MethodInfo canInteract, keyDown, setInput, currentSpeed, stopClimbing;
    private readonly FieldInfo focused, bindingKey, animation;
    private readonly FieldInfo itemBody;
    private readonly PropertyInfo itemRemoved, itemInventory, bodyEnabled, itemPrefab, requireCampaignInteract,
        campaignInteraction, draggingItemToWorld;
    private readonly object noCampaignInteraction;
    private readonly PropertyInfo? focusedCharacter;
    private CharacterHover? characterHover;
    private WirePick? wirePick;
    private WireLaying? wireLaying;
    private AttachPlacement? attachPlacement;
    private IReadOnlyList<WireSurface>? lastWires;
    private Matrix lastViewProjection;
    private readonly FirstPersonCamera camera;
    private readonly Func<bool> isPlaying;
    private readonly object left, right, up, down, crouch, ragdoll, run;
    private readonly object[] aimKey, runKey;
    private readonly object[] speedArgs = [false];
    private readonly object?[] interactArgs = [null, false];
    private readonly object[] movementArgs = [null!, false, false];
    private object? actor;
    private object? preview;
    private bool previewDirectFocus;
    /// <summary>What the last stock focus choice saw (see ChooseItem), for the "target" command.</summary>
    private string? lastChoice;
    private readonly List<object> lastNearby = [];
    private IReadOnlyList<ItemSurface>? lastItems;
    /// <summary>A ladder is close enough that holding Down would grab it (for <see cref="RenderSettings.StairsDownByLook"/> online).</summary>
    private bool ladderNearby;
    /// <summary>The crosshair is on a ladder in reach (for <see cref="RenderSettings.LadderAutoGrab"/>).</summary>
    private bool previewLadder;
    private bool enabled = true;
    private bool sampled;
    private bool aimApplied;
    private bool hasDirection;
    private bool holdingAim;
    private bool sprintWasDown;
    private bool suppressSinkUntilRelease;
    /// <summary>The character dropping through stairs and platforms this frame (Ctrl while walking).</summary>
    private object? dropActor;
    private object? crouchActor;
    private bool crouchToggled;
    private object vrSelect = null!, vrUse = null!, vrShoot = null!, vrAim = null!;
    private bool vrSelectDown, vrUseDown, vrAimDown;
    internal bool LadderAvailable => previewLadder;
    internal (string Label, Vector3 Position, bool Reachable)? VrPrompt { get; private set; }
    private bool crouchKeyWasDown;
    private int moveSign;
    private long bindingsClaimedUntil;
    private Vector2 planarAim;
    private Vector2 appliedAim;
    /// <summary>This frame's swim stroke: a 3D direction of length up to 1 (X along the ship, Y up, Z depth) and its speed.</summary>
    private object? swimActor;
    private Vector3 swimWish;
    private float swimSpeed;

    internal TargetState Target { get; private set; }
    /// <summary>
    /// How far along the interaction ray it last stopped on an item, character or wall (metres), for the aim marker.
    /// The marker rebuilds the point from the current camera ray, so it stays on the crosshair between samples.
    /// </summary>
    internal float? AimHitDistance { get; private set; }
    internal AimKind AimTarget { get; private set; }
    internal bool ShowHud => enabled && sampled && actor is not null && Allowed(actor);
    internal bool HoldingAim => holdingAim;
    internal bool AimApplied => aimApplied;
    internal Vector2 IndicatorDirection => aimApplied ? appliedAim : planarAim;

    private GameplayAdapter(Assembly assembly, FirstPersonCamera firstPerson, Func<bool> isPlaying)
    {
        camera = firstPerson;
        this.isPlaying = isPlaying;
        Type Get(string name) => assembly.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type character = Get("Character"), item = Get("Item"), main = Get("GameMain"),
            gameCamera = Get("Camera"), input = Get("InputType");
        controlled = AccessTools.Property(character, "Controlled");
        network = AccessTools.Property(main, "NetworkMember");
        mouseOnUi = AccessTools.Property(character, "IsMouseOnUI");
        cursor = AccessTools.Property(character, "CursorPosition");
        position = AccessTools.Property(character, "Position");
        worldPosition = AccessTools.Property(character, "WorldPosition");
        itemName = AccessTools.Property(item, "Name");
        itemRemoved = AccessTools.Property(item, "Removed");
        itemInventory = AccessTools.Property(item, "ParentInventory");
        itemBody = AccessTools.Field(item, "body");
        bodyEnabled = AccessTools.Property(itemBody.FieldType, "Enabled");
        itemPrefab = AccessTools.DeclaredProperty(item, "Prefab");
        requireCampaignInteract = AccessTools.Property(itemPrefab.PropertyType, "RequireCampaignInteract");
        campaignInteraction = AccessTools.Property(item, "CampaignInteractionType");
        noCampaignInteraction = Enum.Parse(campaignInteraction.PropertyType, "None");
        draggingItemToWorld = AccessTools.Property(Get("Inventory"), "DraggingItemToWorld");
        viewTarget = AccessTools.Property(character, "ViewTarget");
        canMove = AccessTools.Property(character, "CanMove");
        inWater = AccessTools.Property(character, "InWater");
        climbing = AccessTools.Property(character, "IsClimbing");
        overrideMovement = AccessTools.Property(character, "OverrideMovement");
        canRun = AccessTools.Property(character, "CanRun");
        stopClimbing = RequiredMethod(character, "StopClimbing");
        speedMultiplier = AccessTools.Property(character, "SpeedMultiplier");
        animation = AccessTools.Field(character, "AnimController");
        currentSpeed = AccessTools.Method(animation.FieldType, "GetCurrentSpeed", [typeof(bool)])
            ?? throw new MissingMethodException(animation.FieldType.FullName, "GetCurrentSpeed");
        focused = AccessTools.Field(character, "focusedItem");
        canInteract = RequiredMethod(character, "CanInteractWith", item, typeof(bool));
        keyDown = RequiredMethod(character, "IsKeyDown", input);
        setInput = RequiredMethod(character, "SetInput", input, typeof(bool), typeof(bool));
        aimKey = [Enum.Parse(input, "Aim")];
        run = Enum.Parse(input, "Run");
        runKey = [run];
        left = Enum.Parse(input, "Left");
        right = Enum.Parse(input, "Right");
        up = Enum.Parse(input, "Up");
        down = Enum.Parse(input, "Down");
        crouch = Enum.Parse(input, "Crouch");
        vrSelect = Enum.Parse(input, "Select");
        vrUse = Enum.Parse(input, "Use");
        vrShoot = Enum.Parse(input, "Shoot");
        vrAim = Enum.Parse(input, "Aim");
        ragdoll = Enum.Parse(input, "Ragdoll");
        Type binding = Get("KeyOrMouse");
        bindingKey = AccessTools.Field(binding, "Key");

        MethodInfo updateCursor = RequiredMethod(character, "UpdateLocalCursor", gameCamera);
        MethodInfo find = RequiredMethod(character, "FindClosestItem", typeof(List<>).MakeGenericType(item), typeof(Vector2), typeof(float));
        MethodInfo interact = RequiredMethod(character, "DoInteractionUpdate", typeof(float), typeof(Vector2));
        if (find.ReturnType != item || updateCursor.ReturnType != typeof(void) || interact.ReturnType != typeof(void))
        {
            throw new InvalidOperationException("Unexpected game interaction signatures.");
        }
        var harmony = new Harmony("barotrauma3d.gameplay");
        harmony.Patch(updateCursor, postfix: Patch(nameof(ApplyAim)));
        harmony.Patch(interact, prefix: Patch(nameof(BeforeInteraction)), postfix: Patch(nameof(AfterInteraction)));
        MethodInfo choose = AccessTools.DeclaredMethod(typeof(GameplayAdapter), nameof(ChooseItem)).MakeGenericMethod(item);
        harmony.Patch(find, postfix: new HarmonyMethod(choose));
        try
        {
            focusedCharacter = AccessTools.Property(character, "FocusedCharacter");
            MethodInfo findCharacter = RequiredMethod(character, "FindCharacterAtPosition", typeof(Vector2), typeof(float));
            MethodInfo drawHover = RequiredMethod(Get("CharacterHUD"), "DrawCharacterHoverTexts", typeof(SpriteBatch), gameCamera, character);
            var hover = new CharacterHover(assembly);
            MethodInfo chooseCharacter = AccessTools.DeclaredMethod(typeof(GameplayAdapter), nameof(ChooseCharacter)).MakeGenericMethod(character);
            harmony.Patch(findCharacter, prefix: new HarmonyMethod(chooseCharacter));
            harmony.Patch(drawHover, prefix: Patch(nameof(DrawStockCharacterHover)));
            characterHover = hover;
            TestLog.Write("3D character hover ready.");
        }
        catch (Exception error) { DisableCharacterHover(error); }
        try
        {
            wirePick = new WirePick(assembly);
            TestLog.Write("3D wire picking ready.");
        }
        catch (Exception error)
        {
            // Optional: without it a connection panel's loose wires are focused through the stock 2D cursor.
            TestLog.Write($"3D wire picking unavailable. {error.GetBaseException().Message}");
        }
        try
        {
            wireLaying = new WireLaying(assembly, harmony);
            TestLog.Write("3D wire laying ready.");
        }
        catch (Exception error)
        {
            // Optional: without it a wire being laid follows the stock 2D cursor.
            TestLog.Write($"3D wire laying unavailable. {error.GetBaseException().Message}");
        }
        try
        {
            attachPlacement = new AttachPlacement(assembly, harmony);
            TestLog.Write("3D attach placement ready.");
        }
        catch (Exception error)
        {
            // Optional: without it attaching follows the 10 m aim cursor.
            TestLog.Write($"3D attach placement unavailable. {error.GetBaseException().Message}");
        }
        // Stock actions bound to the 3D control keys (C crew orders, V voice) stay quiet while the 3D controls own them.
        harmony.Patch(RequiredMethod(binding, "IsDown"), prefix: Patch(nameof(SuppressBinding)));
        harmony.Patch(RequiredMethod(binding, "IsHit"), prefix: Patch(nameof(SuppressBinding)));
        // Free swimming takes its 2D stroke from the camera instead of the four stock direction keys.
        MethodInfo targetMovement = RequiredMethod(character, "GetTargetMovement");
        if (targetMovement.ReturnType != typeof(Vector2)) { throw new InvalidOperationException("Unexpected GetTargetMovement signature."); }
        harmony.Patch(targetMovement, postfix: Patch(nameof(TargetMovement)));
        try { InstallCrosshair(assembly, harmony); }
        catch (Exception error)
        {
            // Optional: without it the stock 2D crosshair still shows next to the 3D aim.
            TestLog.Write($"Hiding the 2D weapon crosshair unavailable. {error.GetBaseException().Message}");
        }
        try { InstallTurretCrosshair(assembly, harmony); }
        catch (Exception error)
        {
            // Optional: without it the stock turret crosshair is placed by the 2D camera in the periscope view.
            TestLog.Write($"Placing the turret crosshair in the 3D view unavailable. {error.GetBaseException().Message}");
        }
    }

    private FieldInfo? crosshairScale;
    private long crosshairsHidden;
    private FieldInfo? turretCrosshair;
    private long turretCrosshairsPlaced, turretAims;

    /// <summary>
    /// A turret draws a pointer sprite at the mouse and a crosshair along its barrel at the cursor's distance. The stock
    /// code places that crosshair with the 2D camera, so in the 3D periscope view it is moved, just before the HUD
    /// draws it, to the same point projected through the 3D view.
    /// </summary>
    private void InstallTurretCrosshair(Assembly assembly, Harmony harmony)
    {
        Type turret = assembly.GetType("Barotrauma.Items.Components.Turret", throwOnError: true)!;
        turretCrosshair = AccessTools.Field(turret, "crosshairPos") ?? throw new MissingMemberException(turret.FullName, "crosshairPos");
        MethodInfo draw = AccessTools.DeclaredMethod(turret, "DrawHUD") ?? throw new MissingMethodException(turret.FullName, "DrawHUD");
        harmony.Patch(draw, prefix: Patch(nameof(PlaceTurretCrosshair)));
    }

    private static void PlaceTurretCrosshair(object __instance)
    {
        if (installed is not { } adapter || !adapter.camera.TurretView ||
            adapter.camera.Turret is not { } mount || !ReferenceEquals(mount.Turret, __instance) ||
            adapter.camera.TurretCursorWorld is not { } cursor) { return; }
        float reach = Vector2.Distance(cursor, mount.PivotWorld);
        adapter.turretCrosshair!.SetValue(__instance, adapter.camera.TurretScreen(mount.PivotWorld + mount.Barrel * reach));
        adapter.turretCrosshairsPlaced++;
    }

    /// <summary>
    /// A ranged weapon draws two HUD marks: a pointer ring at the cursor (the screen centre, where the 3D view aims)
    /// and a crosshair where the 2D barrel points on the 2D screen. In the 3D view that second spot is meaningless,
    /// so its scale is zeroed after each HUD update while the 3D aim is active.
    /// </summary>
    private void InstallCrosshair(Assembly assembly, Harmony harmony)
    {
        Type ranged = assembly.GetType("Barotrauma.Items.Components.RangedWeapon", throwOnError: true)!;
        crosshairScale = AccessTools.Field(ranged, "currentCrossHairScale") ?? throw new MissingMemberException(ranged.FullName, "currentCrossHairScale");
        MethodInfo update = AccessTools.DeclaredMethod(ranged, "UpdateHUDComponentSpecific")
            ?? throw new MissingMethodException(ranged.FullName, "UpdateHUDComponentSpecific");
        harmony.Patch(update, postfix: Patch(nameof(HideCrosshair)));
    }

    private static void HideCrosshair(object __instance, object __0)
    {
        if (installed is not { } adapter || adapter.crosshairScale is null || !adapter.ActiveFor(__0)) { return; }
        adapter.crosshairScale.SetValue(__instance, 0f);
        adapter.crosshairsHidden++;
    }

    internal static GameplayAdapter? Install(Assembly assembly, FirstPersonCamera camera, Func<bool> isPlaying)
    {
        try
        {
            var gameplay = new GameplayAdapter(assembly, camera, isPlaying);
            installed = gameplay;
            TestLog.Write("3D interaction, 2D aim, and first-person movement adapter ready.");
            return gameplay;
        }
        catch (Exception error)
        {
            TestLog.Write($"3D gameplay hooks unavailable. {error}");
            return null;
        }
    }

    internal void Sample(ShipInterior ship, IReadOnlyList<ItemSurface>? items,
        IReadOnlyList<CharacterSurface>? characters, Matrix viewProjection,
        IReadOnlyList<(ShipInterior Ship, Vector3 Offset, IReadOnlyList<ItemSurface>? Items)> nearby,
        IReadOnlyList<WireSurface>? wires = null)
    {
        wirePick?.Clear();
        lastWires = wires;
        lastItems = items;
        lastViewProjection = viewProjection;
        if (!enabled || camera.Actor is not { } player || !ReferenceEquals(player, controlled.GetValue(null)))
        {
            Suspend();
            return;
        }
        if (!ReferenceEquals(actor, player))
        {
            actor = player;
            hasDirection = false;
        }
        Matrix? vrAimPose = VrIntegration.ReadyToInteract ? VrIntegration.State.AimPose : null;
        Vector3 rayDirection = vrAimPose?.Forward ?? camera.Forward;
        Vector3 rayOrigin = vrAimPose?.Translation ?? camera.PickOrigin;
        VrPrompt = null;
        Vector2 projection = new(rayDirection.X, rayDirection.Y);
        holdingAim = projection.LengthSquared() < ProjectionLimit * ProjectionLimit;
        if (!holdingAim)
        {
            planarAim = Vector2.Normalize(projection);
            hasDirection = true;
        }
        else if (!hasDirection)
        {
            Vector2 original = (Vector2)cursor.GetValue(player)! - (Vector2)position.GetValue(player)!;
            planarAim = original.LengthSquared() > 0.01f ? Vector2.Normalize(original) : Vector2.UnitX;
            hasDirection = true;
        }

        sampled = true;
        if (camera.TurretView || camera.SurveillanceView)
        {
            // The periscope or surveillance center is already selected; these views pick nothing in the ship.
            preview = null;
            previewDirectFocus = false;
            previewLadder = false;
            ladderNearby = false;
            AimHitDistance = null;
            characterHover?.Clear();
            Target = TargetState.None;
            return;
        }
        ladderNearby = LadderNearby(ship, camera.Head);
        SampleWires(ship, wires, viewProjection, player);
        SampleLaying(ship, player);
        SampleAttach(ship, player);
        // An item the player can't use (a ship vent) doesn't hide a usable one stacked on it (the loose vent spawned there).
        Func<object, bool> usable = candidate => Validate(player, candidate);
        var hit = ship.Pick(rayOrigin, rayDirection, items, characterHover is null ? null : characters, usable);
        ShipInterior hitShip = ship;
        foreach (var scene in nearby)
        {
            var candidate = scene.Ship.Pick(rayOrigin - scene.Offset, rayDirection, scene.Items, null, usable);
            if (candidate.Distance < hit.Distance)
            {
                hit = candidate;
                hitShip = scene.Ship;
            }
        }
        var (item, character, wall, reach, directFocus) = hit;
        AimHitDistance = item is not null || character is not null || wall ? reach : null;
        preview = item;
        previewDirectFocus = directFocus;
        Target = item is null ? wall ? TargetState.Wall : TargetState.None
            : CanFocus(player, item) ? TargetState.Ready : TargetState.Denied;
        if (vrAimPose.HasValue && item is not null && reach < 3f && itemName.GetValue(item)?.ToString() is { Length: > 0 } label)
        {
            VrPrompt = (label, rayOrigin + rayDirection * reach, Target == TargetState.Ready);
        }
        previewLadder = Target == TargetState.Ready && item is not null && hitShip.IsLadder(item);
        if (InteractionLabels3D.Hovered is { } labelled && Validate(player, labelled)) { Target = TargetState.Ready; }
        AimTarget = item is null ? AimKind.Surface
            : previewLadder ? AimKind.Ladder
            : Target == TargetState.Ready ? AimKind.Item : AimKind.Denied;
        if (characterHover is not { } hover) { return; }
        try
        {
            hover.Sample(character, viewProjection, player);
            if (hover.HasAction) { Target = TargetState.Ready; }
            // A character with something to do (heal, grab, play) is a target; one out of reach is denied.
            if (character is not null) { AimTarget = hover.HasAction ? AimKind.Character : AimKind.Denied; }
        }
        catch (Exception error) { DisableCharacterHover(error); }
    }

    /// <summary>While a connection panel has freed the pointer, finds the wire under it in the 3D view.</summary>
    private void SampleWires(ShipInterior ship, IReadOnlyList<WireSurface>? wires, Matrix viewProjection, object player)
    {
        if (wirePick is not { } pick || wires is null || camera.MouseCaptured || !camera.InputAvailable) { return; }
        try
        {
            if (pick.OpenPanel(player) is null || !camera.PointerRay(viewProjection, out Vector3 origin, out Vector3 direction)) { return; }
            pick.Sample(wires, origin, direction, ship.Cast(origin, direction, 10f));
        }
        catch (Exception error)
        {
            wirePick = null;
            TestLog.Write($"3D wire picking disabled. {error}");
        }
    }

    /// <summary>While the player lays a wire with the mouse captured, finds where the reticle meets its back-wall plane.</summary>
    private void SampleLaying(ShipInterior ship, object player)
    {
        if (wireLaying is not { } laying) { return; }
        try
        {
            if (!Allowed(player) || laying.LaidWire(player) is not { } wire)
            {
                WireLayingState.Clear();
                return;
            }
            // The scene's own record of the wire carries its sub, that sub's origin in the scene and its wall plane.
            WireSurface? surface = null;
            if (lastWires is not null)
            {
                foreach (WireSurface candidate in lastWires)
                {
                    if (ReferenceEquals(candidate.Item, wire)) { surface = candidate; break; }
                }
            }
            laying.Sample(wire, surface, camera.PickOrigin, camera.Forward, ship.Cast(camera.PickOrigin, camera.Forward, 20f));
        }
        catch (Exception error)
        {
            wireLaying = null;
            WireLayingState.Clear();
            TestLog.Write($"3D wire laying disabled. {error}");
        }
    }

    /// <summary>While the player aims an attachable item with the mouse captured, finds where the reticle meets the back wall.</summary>
    private void SampleAttach(ShipInterior ship, object player)
    {
        if (attachPlacement is not { } placement) { return; }
        try
        {
            if (!Allowed(player) || placement.Aimed(player) is not var (item, holdable))
            {
                AttachState.Clear();
                return;
            }
            placement.Sample(player, item, holdable, camera.PickOrigin, camera.Forward, ship.Cast(camera.PickOrigin, camera.Forward, 20f));
        }
        catch (Exception error)
        {
            attachPlacement = null;
            AttachState.Clear();
            TestLog.Write($"3D attach placement disabled. {error}");
        }
    }

    internal void DrawCharacterHover(SpriteBatch batch, Viewport viewport)
    {
        try { characterHover?.Draw(batch, viewport); }
        catch (Exception error) { DisableCharacterHover(error); }
    }

    internal void Suspend()
    {
        sampled = false;
        aimApplied = false;
        moveSign = 0;
        bindingsClaimedUntil = 0;
        swimActor = null;
        dropActor = null;
        preview = null;
        previewDirectFocus = false;
        previewLadder = false;
        ladderNearby = false;
        AimHitDistance = null;
        characterHover?.Clear();
        wirePick?.Clear();
        WireLayingState.Clear();
        AttachState.Clear();
        Target = TargetState.None;
    }

    private static readonly System.Diagnostics.Stopwatch testWalkClock = System.Diagnostics.Stopwatch.StartNew();
    private double testWalkUntil;
    private float testWalkSign;

    internal string Command(string command)
    {
        if (command.Split(' ') is ["walk", var way and ("left" or "right" or "up"), var secondsText] &&
            double.TryParse(secondsText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double seconds))
        {
            testWalkSign = way switch { "left" => -1f, "right" => 1f, _ => 0f };
            testWalkUntil = testWalkClock.Elapsed.TotalSeconds + Math.Clamp(seconds, 0, 60);
            return $"Walking {way} for {Math.Clamp(seconds, 0, 60):0.#} s.";
        }
        switch (command)
        {
            case "wiring" or "wiring loose" or "wiring aim" or "wiring select" or "wiring kit" when wirePick is null:
                return "3D wire picking is unavailable (see the test log).";
            // These test helpers teleport, spawn or force interactions directly, which a server would reject or undo.
            case "wiring kit" or "wiring loose" when Multiplayer:
            case var offline when offline.StartsWith("wiring select", StringComparison.Ordinal) && Multiplayer:
                return "This wiring test command is for offline rounds only.";
            case "wiring kit":
                if (controlled.GetValue(null) is not { } recipient) { return "No controlled character."; }
                return wirePick!.GiveKitForTest(recipient);
            case "wiring":
                object? focus = controlled.GetValue(null) is { } owner ? focused.GetValue(owner) : null;
                string layingReport = wireLaying is null ? " Laying from the 3D view: unavailable."
                    : !WireLayingState.Fresh ? " Laying from the 3D view: not laying (hold a wire plugged in at one end, mouse captured)."
                    : WireLayingState.Valid
                        ? FormattableString.Invariant($" Laying {itemName.GetValue(WireLayingState.Wire!)}: reticle on the back wall at ({WireLayingState.Hit.X:F2}, {WireLayingState.Hit.Y:F2}) m; cursor set {wireLaying.CursorSets} times.")
                        : $" Laying {itemName.GetValue(WireLayingState.Wire!)}: reticle not on the back wall, Use refused {WireLayingState.Blocked} times.";
                string attachReport = attachPlacement is null ? " Attaching from the 3D view: unavailable."
                    : !AttachState.Fresh ? " Attaching: not aiming an attachable item."
                    : AttachState.Valid
                        ? FormattableString.Invariant($" Attaching {itemName.GetValue(AttachState.Item!)}: reticle on the back wall at ({AttachState.Hit.X:F2}, {AttachState.Hit.Y:F2}) m; cursor set {attachPlacement.CursorSets} times.")
                        : $" Attaching {itemName.GetValue(AttachState.Item!)}: reticle not on the back wall, Use refused {AttachState.Blocked} times.";
                return wirePick!.Describe(controlled.GetValue(null)) +
                    $" Stock focus: {(focus is null ? "nothing" : itemName.GetValue(focus))}." + layingReport + attachReport;
            case "wiring loose":
                return controlled.GetValue(null) is { } looser ? wirePick!.LooseForTest(looser) : "No controlled character.";
            case "wiring aim":
                if (wirePick!.TestWirePoint(lastWires) is not { } point) { return "No freed test wire in view (run :3d wiring loose)."; }
                if (camera.MouseCaptured) { return "The mouse is captured; open the panel first."; }
                if (camera.ScreenPoint(lastViewProjection, point) is not { } pixel) { return "The test wire is off screen."; }
                Mouse.SetPosition(pixel.X, pixel.Y);
                return FormattableString.Invariant($"Pointer moved to ({pixel.X}, {pixel.Y}) px, over the wire at ({point.X:F2}, {point.Y:F2}, {point.Z:F2}) m.");
            case var select when select.StartsWith("wiring select", StringComparison.Ordinal):
                string rest = select["wiring select".Length..].Trim();
                if (!int.TryParse(rest.Length == 0 ? "0" : rest, out int box) || box < 0) { return "Use :3d wiring select [index from 0]."; }
                return controlled.GetValue(null) is { } selector ? wirePick!.SelectForTest(selector, box) : "No controlled character.";
            case "controls on": enabled = true; return "3D gameplay controls on.";
            case "controls off": enabled = false; Suspend(); return "3D gameplay controls off.";
            case "target":
                string? name = characterHover?.Name ?? (preview is null ? null : itemName.GetValue(preview)?.ToString());
                string distance = AimHitDistance is { } reach ? FormattableString.Invariant($" Hit at {reach:F2} m.") : "";
                string what = preview is null ? "" : $" Item {preview} on its {ShipInterior.LastPickKind}.";
                string hits = "";
                if (controlled.GetValue(null) is { } viewer)
                {
                    hits = FormattableString.Invariant($" Ray: wall at {ShipInterior.LastPickWall:F3} m;") + string.Concat(
                        ShipInterior.LastPickHits.OrderBy(h => h.Distance).Select(h => FormattableString.Invariant(
                            $" {h.Item} {h.Kind} at {h.Distance:F3} m, usable {Validate(viewer, h.Item)};")));
                    // Everything usable nearby, so an item the ray never crosses still shows up.
                    hits += " Game's candidates:" + string.Concat(lastNearby.Select(n => $" {n}: {DescribeSurfaces(n)};"));
                }
                return (name is null ? $"3D target: {Target}." : $"3D target: {Target}. {name}.") + distance + what +
                    (lastChoice is null ? "" : " " + lastChoice) + hits;
            default:
                if (!sampled) { return "3D aim is inactive. Control a crew member in ship view."; }
                if (camera.TurretView)
                {
                    return FormattableString.Invariant($"Periscope aim ({appliedAim.X:F3}, {appliedAim.Y:F3}) from the barrel pivot. Cursor set from the 3D view in {turretAims} updates. Turret crosshair placed in the 3D view in {turretCrosshairsPlaced} HUD draws{(turretCrosshair is null ? " (unavailable)" : "")}.");
                }
                Vector2 direction = IndicatorDirection;
                return FormattableString.Invariant($"2D aim ({direction.X:F3}, {direction.Y:F3}). Source: {(holdingAim ? "last valid projection" : "camera projection")}. Applied to stock cursor: {aimApplied}. 2D weapon crosshair hidden in {crosshairsHidden} HUD updates{(crosshairScale is null ? " (unavailable)" : "")}.");
        }
    }

    /// <summary>
    /// Connected to a server (hosting from the menu joins a local dedicated server, so the host counts too). The server
    /// doesn't run this mod: it moves the character from the stock key flags, aim angle and interact target that
    /// <c>Character.UpdateNetInput</c> sends, so anything the client changes outside those must match what stock does.
    /// </summary>
    private bool Multiplayer => network.GetValue(null) is not null;

    /// <summary>
    /// Whether a ladder of the ship is within stock's grab reach of a head at <paramref name="head"/> (scene metres).
    /// Generous on purpose: it only stops looking down from holding Down online, where Down would grab the ladder.
    /// </summary>
    private static bool LadderNearby(ShipInterior ship, Vector3 head)
    {
        const float Reach = 1.2f;
        foreach (ShipTraversal marker in ship.Layout.Traversal)
        {
            if (!marker.Ladder) { continue; }
            RoomRect r = marker.Bounds;
            if (head.X >= r.Left - Reach && head.X <= r.Right + Reach &&
                head.Y >= r.Bottom - Reach && head.Y <= r.Top + 2.4f) { return true; }
        }
        return false;
    }

    private bool Allowed(object character) => isPlaying() &&
        (VrIntegration.Active ? VrIntegration.ReadyToInteract :
            camera.MouseCaptured && camera.InputAvailable && !(bool)mouseOnUi.GetValue(null)!) &&
        (viewTarget.GetValue(character) is not { } target || ReferenceEquals(target, character));

    private bool ActiveFor(object character) =>
        enabled && sampled && ReferenceEquals(actor, character) && ReferenceEquals(controlled.GetValue(null), character);

    private bool Validate(object player, object item)
    {
        interactArgs[0] = item;
        return (bool)canInteract.Invoke(player, interactArgs)!;
    }

    /// <summary>For "target": the pick surfaces the 3D view gave an item this frame, with their depth off the back wall.</summary>
    private string DescribeSurfaces(object item)
    {
        if (lastItems is null) { return "no 3D item list"; }
        var found = lastItems.Where(s => ReferenceEquals(s.Item, item)).Select(s => s.Hitbox is { } box
            ? FormattableString.Invariant($"3D box z {Vector3.Transform(box.Bounds.Min, Matrix.Invert(box.ModelFromScene)).Z:F3}..{Vector3.Transform(box.Bounds.Max, Matrix.Invert(box.ModelFromScene)).Z:F3}")
            : FormattableString.Invariant($"{(s.IsButton ? "button" : "flat plane")} z {s.Surface.Start.Z:F3}")).ToList();
        return found.Count == 0 ? "NO 3D pick surface" : string.Join(", ", found);
    }

    private bool CanFocus(object player, object item)
    {
        // Door controls and buttons can be hit outside the 2D camera's list. Apply the game's
        // eligibility checks here along with the normal reach and line-of-sight check.
        if (previewDirectFocus && (itemRemoved.GetValue(item) is true || itemInventory.GetValue(item) is not null ||
            (itemBody.GetValue(item) is { } body && bodyEnabled.GetValue(body) is false) ||
            (requireCampaignInteract.GetValue(itemPrefab.GetValue(item)) is true &&
                Equals(campaignInteraction.GetValue(item), noCampaignInteraction))))
        {
            return false;
        }
        return Validate(player, item);
    }

    private void Move(object player, float elapsed)
    {
        if (!enabled || !camera.Ready || !ReferenceEquals(camera.Actor, player) ||
            !ReferenceEquals(controlled.GetValue(null), player) || !isPlaying() ||
            viewTarget.GetValue(player) is { } target && !ReferenceEquals(target, player))
        {
            moveSign = 0;
            bindingsClaimedUntil = 0;
            swimActor = null;
            dropActor = null;
            camera.MoveHeld = false;
            camera.SwimStroke = Vector3.Zero;
            camera.SwimEffort = 0f;
            return;
        }
        if (!ReferenceEquals(crouchActor, player))
        {
            crouchActor = player;
            crouchToggled = false;
        }

        bool vr = VrIntegration.Active;
        bool vrInput = VrIntegration.ReadyToInteract;
        var vrState = VrIntegration.State;
        bool controlsFree = !vr && camera.ShortcutsAvailable;
        KeyboardState keys = controlsFree ? Keyboard.GetState() : default;
        bool Down(Control control) => controlsFree && ControlSettings.Down(control, keys);
        bindingsClaimedUntil = controlsFree ? Environment.TickCount64 + 250 : 0;
        // The pad is already neutral while the window is unfocused or a text field has focus.
        bool padFree = !vr && camera.InputAvailable;
        Vector2 stick = vrInput ? vrState.Move : padFree ? GamepadInput.Move : Vector2.Zero;
        bool Pad(Buttons button) => padFree && GamepadInput.Down(button);
        float forward = Math.Clamp(Axis(Down(Control.Forward), Down(Control.Backward)) + stick.Y, -1f, 1f);
        // Test helper (:3d walk up <seconds>): holds forward, to climb a ladder in view with LadderAutoGrab on.
        if (testWalkSign == 0f && testWalkClock.Elapsed.TotalSeconds < testWalkUntil) { forward = 1f; }
        bool strafeLeft = Down(Control.StrafeLeft), strafeRight = Down(Control.StrafeRight);
        float strafe = Math.Clamp(Axis(strafeRight, strafeLeft) + stick.X, -1f, 1f);
        // Space climbs and swims up. Ctrl climbs and swims down, and drops through stairs and platforms.
        // Pad: A is Space, D-pad down is Ctrl, D-pad left is C and D-pad right is V.
        // 2D-style keys (RenderSettings.Classic2DControls) move the keyboard roles to vanilla's: the Ascend key (Space)
        // ragdolls, the Descend key (Ctrl) crouches, and the Crouch key (C) climbs down, swims down and drops through
        // stairs and platforms. Ladders are taken with W/S (auto-grab) and swimming goes where the camera looks. The pad
        // keeps its layout.
        bool classic = RenderSettings.Classic2DControls;
        bool rise = !classic && Down(Control.Ascend) || Pad(Buttons.A);
        bool sink = Down(classic ? Control.Crouch : Control.Descend) || Pad(Buttons.DPadDown);
        if (!sink) { suppressSinkUntilRelease = false; }
        bool sprint = Down(Control.Sprint);
        bool sprintPressed = sprint && !sprintWasDown;
        sprintWasDown = sprint;
        if (ControlSettings.HasSprintBinding) { SetHeld(player, run, sprint); }
        bool climbingNow = (bool)climbing.GetValue(player)!;
        if (climbingNow && vrInput && vrState.Has(VrIntegration.Buttons.DropLadder))
        {
            stopClimbing.Invoke(player, null);
            climbingNow = false;
        }
        if (vr)
        {
            bool selectDown = vrInput && vrState.Has(VrIntegration.Buttons.Select);
            bool useDown = vrInput && vrState.Has(VrIntegration.Buttons.Use);
            bool aimDown = vrInput && vrState.Has(VrIntegration.Buttons.Aim);
            ApplyVrKey(vrSelect, selectDown, vrSelectDown);
            ApplyVrKey(vrUse, useDown, vrUseDown);
            ApplyVrKey(vrShoot, useDown, vrUseDown);
            ApplyVrKey(vrAim, aimDown, vrAimDown);
            vrSelectDown = selectDown;
            vrUseDown = useDown;
            vrAimDown = aimDown;
        }
        else { vrSelectDown = vrUseDown = vrAimDown = false; }

        void ApplyVrKey(object key, bool held, bool wasHeld)
        {
            movementArgs[0] = key;
            movementArgs[1] = held && !wasHeld;
            movementArgs[2] = held;
            setInput.Invoke(player, movementArgs);
            movementArgs[1] = false;
        }
        bool swimming = !climbingNow && (bool)inWater.GetValue(player)!;
        camera.MoveHeld = forward != 0f || strafe != 0f || swimming && (rise || sink);
        bool free = (bool)canMove.GetValue(player)! && overrideMovement.GetValue(player) is null;
        dropActor = null;

        if (swimming)
        {
            if (vrInput && vrState.Climb is int ladderPull && ladderPull != 0)
            {
                swimActor = null;
                camera.SwimStroke = Vector3.Zero;
                camera.SwimEffort = 0f;
                camera.SwimDepth(0f, elapsed);
                SetHeld(player, left, false);
                SetHeld(player, right, false);
                SetHeld(player, up, ladderPull > 0);
                SetHeld(player, down, ladderPull < 0);
                return;
            }
            // Swim where the camera looks: W/S along the view (pitch included), A/D strafe, Space/Ctrl straight
            // up and down. The 2D part drives the stock swim; the depth part moves the diver through the 3D scene.
            Vector3 wish = vr ? (vrInput ? vrState.Swim.GetValueOrDefault() : Vector3.Zero)
                : camera.Forward * forward + camera.Right * strafe + camera.SwimUp * ((rise ? 1f : 0f) - (sink ? 1f : 0f));
            if (wish.LengthSquared() > 1f) { wish.Normalize(); }
            object controller = animation.GetValue(player)!;
            speedArgs[0] = (bool)keyDown.Invoke(player, runKey)! && (bool)canRun.GetValue(player)!;
            swimSpeed = (float)currentSpeed.Invoke(controller, speedArgs)! * (float)speedMultiplier.GetValue(player)!;
            swimWish = wish;
            // Online the server swims from the four key flags alone, so the analog stroke would disagree with it and
            // the client would be corrected back. There the keys drive the stock swim: the 2D part of the stroke
            // picks the nearest of the eight stock directions. The depth part stays local to the 3D view.
            bool online = Multiplayer;
            swimActor = free && !online ? player : null;
            camera.SwimStroke = free ? wish : Vector3.Zero;
            camera.SwimEffort = free ? wish.Length() * ((bool)speedArgs[0] ? 1f : SwimCruiseEffort) : 0f;
            // The stock keys still follow the stroke, for facing and anything else that reads them.
            Vector2 plane = new(wish.X, wish.Y);
            float threshold = 0.12f;
            if (online && plane.LengthSquared() > threshold * threshold)
            {
                plane.Normalize();
                threshold = OctantThreshold;
            }
            SetHeld(player, left, plane.X < -threshold);
            SetHeld(player, right, plane.X > threshold);
            SetHeld(player, up, plane.Y > threshold);
            SetHeld(player, down, plane.Y < -threshold);
            moveSign = MathF.Abs(wish.X) > 0.12f ? MathF.Sign(wish.X) : 0;
            camera.SwimDepth(free ? wish.Z * swimSpeed : 0f, elapsed);
        }
        else
        {
            swimActor = null;
            camera.SwimStroke = Vector3.Zero;
            camera.SwimEffort = 0f;
            bool sideways = strafeLeft || strafeRight || MathF.Abs(stick.X) > DismountStick;
            bool dismount = climbingNow && (sideways || sprintPressed);
            if (dismount)
            {
                stopClimbing.Invoke(player, null);
                climbingNow = false;
                suppressSinkUntilRelease |= sink;
            }
            bool descend = sink && !suppressSinkUntilRelease && (climbingNow || free);
            Vector3 vrDirection = vrInput ? vrState.Swim.GetValueOrDefault() : Vector3.Zero;
            Vector2 movement = climbingNow ? Vector2.Zero
                : vr ? new Vector2(vrDirection.X, vrDirection.Z)
                : camera.ProjectMovement(forward, strafe);
            // Test helper (:3d walk left|right <seconds>): holds a direction, for state clips and other walk checks.
            if (testWalkSign != 0f && testWalkClock.Elapsed.TotalSeconds < testWalkUntil && !climbingNow) { movement = new Vector2(testWalkSign, 0f); }
            // Space and Ctrl feed the stock ladder grab inputs. W/S only climb once attached, unless ladder auto-grab
            // is on: then W/S at a ladder under the crosshair (in reach) hold the stock grab key too, and on the
            // ladder W climbs the way the camera looks (down while looking down) and S always climbs down.
            bool autoGrab = RenderSettings.LadderAutoGrab || classic;
            float climb = vr ? vrState.Climb ?? forward
                : autoGrab && forward > 0f && camera.Forward.Y < -LookDownClimb ? -forward : forward;
            if (vr && !vrInput) { climb = 0f; }
            bool grab = !climbingNow && !dismount && free &&
                (vr && vrInput && vrState.Climb is not null and not 0 || autoGrab && previewLadder);
            // Stairs by look (RenderSettings.StairsByLook): W while looking up holds the stock up key, which is what
            // takes a staircase from its foot in vanilla; looking level or down, the player walks past underneath.
            bool stairs = RenderSettings.StairsByLook && !climbingNow && free && forward > VerticalStick &&
                camera.Forward.Y > LookUpStairs;
            // Stairs down by look (RenderSettings.StairsDownByLook): W while looking down drops through stairs and
            // platforms like the descend key, but never grabs a ladder: stock grabs any ladder in reach while Down is
            // held. Offline it uses only the drop stroke below, so Down is never pressed. Online the server needs
            // Down, so there it holds Down only while no ladder is in reach.
            bool online = Multiplayer;
            bool stairsDown = RenderSettings.StairsDownByLook && !descend && !climbingNow && !grab && free &&
                forward > VerticalStick && camera.Forward.Y < -LookUpStairs && !(online && ladderNearby);
            SetHeld(player, left, movement.X < -0.12f);
            SetHeld(player, right, movement.X > 0.12f);
            SetHeld(player, up, !dismount && !descend && !stairsDown &&
                (rise || stairs || (climbingNow || grab) && climb > VerticalStick));
            SetHeld(player, down, descend || stairsDown && online || (climbingNow || grab) && climb < -VerticalStick);
            // Offline the drop releases Down after the ladder check and points the stroke down instead. Online the
            // release would reach the server before the stroke does, so the server would stand on the platform the
            // client fell through. There Down stays held: stock then ignores platforms on both sides.
            dropActor = !climbingNow && (descend || stairsDown) && !online ? player : null;
            moveSign = Math.Abs(movement.X) > 0.12f ? Math.Sign(movement.X) : 0;
            if (!climbingNow && free) { camera.Strafe(movement.Y, elapsed); }
        }
        bool crouchKey = Down(classic ? Control.Descend : Control.Crouch) || Pad(Buttons.DPadLeft);
        if (crouchKey && !crouchKeyWasDown) { crouchToggled = !crouchToggled; }
        crouchKeyWasDown = crouchKey;
        // Hold to crouch (RenderSettings.CrouchHold) crouches only while the key is down, as in vanilla.
        bool holdCrouch = RenderSettings.CrouchHold;
        if (holdCrouch) { crouchToggled = false; }
        SetHeld(player, crouch, vr ? vrInput && vrState.Has(VrIntegration.Buttons.Crouch)
            : holdCrouch ? crouchKey : crouchToggled);
        SetHeld(player, ragdoll, Down(Control.Ragdoll) || classic && Down(Control.Ascend) || Pad(Buttons.DPadRight));
    }

    /// <summary>
    /// Swimming: replaces the stock four-key swim vector with the camera stroke's 2D part, at the stock swim speed.
    /// Walking with Ctrl: points the stroke down so the stock code ignores stairs and platforms.
    /// </summary>
    private static void TargetMovement(object __instance, ref Vector2 __result)
    {
        if (installed is not { } adapter) { return; }
        if (ReferenceEquals(adapter.swimActor, __instance))
        {
            __result = new Vector2(adapter.swimWish.X, adapter.swimWish.Y) * adapter.swimSpeed;
        }
        else if (ReferenceEquals(adapter.dropActor, __instance))
        {
            __result.Y = MathF.Min(__result.Y, -0.5f);
        }
    }

    private void SetHeld(object player, object key, bool held)
    {
        movementArgs[0] = key;
        movementArgs[2] = held;
        setInput.Invoke(player, movementArgs);
    }

    private static float Axis(bool positive, bool negative) => (positive ? 1f : 0f) - (negative ? 1f : 0f);

    private static void ApplyAim(object __instance)
    {
        if (installed is not { } adapter || !adapter.ActiveFor(__instance)) { return; }
        adapter.aimApplied = false;
        try
        {
            if (adapter.camera.TurretView)
            {
                // The periscope aims its turret at the cursor, measured from the barrel pivot. The stock cursor came
                // from the 2D camera; replace it with where the mouse lands on the simulation plane in the 3D
                // periscope view. CursorPosition is sub-relative, like Position.
                // In multiplayer only the angle from AimRefPosition (the barrel when a turret is the view target) is sent.
                if (!adapter.isPlaying() || adapter.camera.TurretCursorWorld is not { } target) { return; }
                Vector2 frame = (Vector2)adapter.worldPosition.GetValue(__instance)! - (Vector2)adapter.position.GetValue(__instance)!;
                adapter.cursor.SetValue(__instance, target - frame);
                Vector2 offset = target - adapter.camera.Turret!.Value.PivotWorld;
                if (offset.LengthSquared() > 0.01f) { adapter.appliedAim = Vector2.Normalize(offset); }
                adapter.aimApplied = true;
                adapter.turretAims++;
                return;
            }
            // Watching a surveillance camera: the stock cursor stays where the stock camera puts it.
            if (adapter.camera.SurveillanceView || !adapter.Allowed(__instance)) { return; }
            // Laying a wire: the next node goes where the reticle meets the back wall. The stock Wire.Update clamps
            // it to the reach and snaps it to the grid; facing follows it, as it follows the cursor in 2D.
            if (WireLayingState.Fresh && WireLayingState.Valid && adapter.wireLaying is { } laying)
            {
                adapter.cursor.SetValue(__instance, laying.Cursor(__instance, WireLayingState.Hit, WireLayingState.Surface));
                return;
            }
            // Aiming an attachable item: the stock attach position (and its half-transparent preview) follows the
            // reticle on the back wall.
            if (AttachState.Fresh && AttachState.Valid && ReferenceEquals(AttachState.Player, __instance) && adapter.attachPlacement is { } placement)
            {
                adapter.cursor.SetValue(__instance, placement.Cursor(__instance, AttachState.Hit));
                return;
            }
            bool aiming = (bool)adapter.keyDown.Invoke(__instance, adapter.aimKey)!;
            // Stock facing follows the cursor. Keep it on the camera heading, and turn towards the walking
            // direction when not aiming, so the stock run check never sees backwards movement.
            Vector2 direction = adapter.planarAim;
            if (!aiming && adapter.moveSign != 0 && MathF.Sign(direction.X) != adapter.moveSign)
            {
                direction = Vector2.Normalize(new Vector2(adapter.moveSign * MathF.Max(MathF.Abs(direction.X), 0.5f), direction.Y));
            }
            Vector2 anchor = (Vector2)adapter.position.GetValue(__instance)!;
            adapter.cursor.SetValue(__instance, anchor + direction * AimDistance);
            if (!aiming) { return; }
            Vector2 actual = (Vector2)adapter.cursor.GetValue(__instance)! - anchor;
            if (actual.LengthSquared() < 0.01f) { return; }
            adapter.appliedAim = Vector2.Normalize(actual);
            adapter.aimApplied = true;
        }
        catch (Exception error) { adapter.Fail(error); }
    }

    private static bool SuppressBinding(object __instance, ref bool __result)
    {
        if (installed is not { } adapter || Environment.TickCount64 > adapter.bindingsClaimedUntil) { return true; }
        if (!adapter.camera.ShortcutsAvailable ||
            !ControlSettings.ClaimsStockBinding(__instance, (Keys)adapter.bindingKey.GetValue(__instance)!)) { return true; }
        __result = false;
        return false;
    }

    private static void BeforeInteraction(object __instance, float __0)
    {
        if (installed is not { } adapter) { return; }
        try
        {
            adapter.Move(__instance, __0);
            if (!adapter.ActiveFor(__instance) || !adapter.Allowed(__instance)) { return; }
            // While the interaction labels show, the stock code focuses the item whose label is under the reticle.
            if (adapter.focused.GetValue(__instance) is { } old &&
                !(ReferenceEquals(old, InteractionLabels3D.Hovered) && adapter.Validate(__instance, old)) &&
                (!ReferenceEquals(old, adapter.preview) || !adapter.CanFocus(__instance, old)))
            {
                adapter.focused.SetValue(__instance, null);
            }
            adapter.ClearInvalidCharacterFocus(__instance);
        }
        catch (Exception error) { adapter.Fail(error); }
    }

    private static void AfterInteraction(object __instance)
    {
        if (installed is not { } adapter || !ReferenceEquals(adapter.dropActor, __instance)) { return; }
        try
        {
            // A successful grab keeps Down held for the climb. Otherwise use the platform drop stroke.
            if ((bool)adapter.climbing.GetValue(__instance)!) { adapter.dropActor = null; }
            else { adapter.SetHeld(__instance, adapter.down, false); }
        }
        catch (Exception error) { adapter.Fail(error); }
    }

    private void ClearInvalidCharacterFocus(object player)
    {
        if (characterHover is not { } hover || focusedCharacter?.GetValue(player) is not { } old) { return; }
        try
        {
            if (!ReferenceEquals(old, hover.Target) || !hover.CanFocus(player, old))
            {
                focusedCharacter.SetValue(player, null);
            }
        }
        catch (Exception error) { DisableCharacterHover(error); }
    }

    private static bool ChooseCharacter<T>(object __instance, ref T? __result) where T : class
    {
        if (installed is not { characterHover: { } hover } adapter ||
            !adapter.ActiveFor(__instance) || !adapter.Allowed(__instance)) { return true; }
        try
        {
            __result = hover.Target is T character && hover.CanFocus(__instance, character) ? character : null;
            return false;
        }
        catch (Exception error)
        {
            adapter.DisableCharacterHover(error);
            return true;
        }
    }

    private static bool DrawStockCharacterHover(object __2) =>
        installed is not { characterHover: not null } adapter || !adapter.ActiveFor(__2);

    private void DisableCharacterHover(Exception error)
    {
        characterHover = null;
        TestLog.Write($"3D character hover unavailable. {error}");
    }

    private static void ChooseItem<T>(object __instance, IList __0, ref T? __result) where T : class
    {
        if (installed is not { } adapter || !adapter.ActiveFor(__instance)) { return; }
        try
        {
            // A connection panel frees the pointer, and the stock cursor would map it through the hidden 2D camera.
            // Only the wire under the pointer in the 3D view may take focus; the stock list still decides eligibility.
            if (adapter.wirePick is { Active: true } wires && !adapter.camera.MouseCaptured)
            {
                __result = wires.Hit is T wire && __0.Contains(wire) && adapter.Validate(__instance, wire) ? wire : null;
                wires.Overrides++;
                return;
            }
            if (!adapter.Allowed(__instance)) { return; }
            if (adapter.previewDirectFocus && adapter.draggingItemToWorld.GetValue(null) is true) { return; }
            __result = adapter.preview is T item && (adapter.previewDirectFocus || __0.Contains(item)) &&
                adapter.CanFocus(__instance, item) ? item : null;
            adapter.lastNearby.Clear();
            foreach (object? candidate in __0) { if (candidate is not null) { adapter.lastNearby.Add(candidate); } }
            if (adapter.preview is T hit)
            {
                // For "target": whether the game's own focus candidates held the 3D hit, and whether it may be used.
                adapter.lastChoice = $"In the game's focus candidates ({__0.Count}): {__0.Contains(hit)}. " +
                    $"Direct focus: {adapter.previewDirectFocus}. Can interact: {adapter.Validate(__instance, hit)}. " +
                    $"Focused: {__result is not null}.";
            }
            else { adapter.lastChoice = $"No 3D hit; the game's focus candidates hold {__0.Count} items."; }
        }
        catch (Exception error) { adapter.Fail(error); }
    }

    private void Fail(Exception error)
    {
        enabled = false;
        Suspend();
        TestLog.Write($"3D gameplay adapter disabled. {error}");
    }

    private static HarmonyMethod Patch(string name) => new(AccessTools.DeclaredMethod(typeof(GameplayAdapter), name));

    private static MethodInfo RequiredMethod(Type type, string name, params Type[] args) =>
        AccessTools.DeclaredMethod(type, name, args) ?? throw new MissingMethodException(type.FullName, name);
}
