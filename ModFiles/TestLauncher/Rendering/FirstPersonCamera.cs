using System.Collections;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Barotrauma3D.Gameplay;

namespace Barotrauma3D.Rendering;

internal sealed class FirstPersonCamera
{
    internal enum CameraView { First, Third }
    internal readonly record struct BunkPlacement(Vector2 StockCentre, Vector2 MattressCentre, float Scale)
    {
        internal Vector2 Map(Vector2 point) => MattressCentre + (point - StockCentre) * Scale;
    }

    internal readonly record struct FurniturePose(object Item, float? Depth, float Yaw, bool Reclined, BunkPlacement? Bunk = null);
    private enum BodyPose { Active, Ragdolled, KnockedDown, Unconscious, Dead }

    internal const float NearClip = 0.08f;
    internal const float ExteriorDepthMargin = 4f;
    private const float DefaultDepth = 0.30f;
    /// <summary>How far the player can shift the view towards either wall; grows with the room depth.</summary>
    private static float MaxDepthOffset => MathF.Max(0.60f, ShipInterior.HalfDepth - 0.85f);
    private const float MaxPitchDegrees = 89f;
    private const float StrafeMetresPerSecond = 1.8f;
    /// <summary>How quickly swimming depth speed follows the stroke (per second); lower glides longer.</summary>
    private const float SwimDepthResponse = 3.5f;
    /// <summary>How quickly the view eases to a depth the ship narrows it to (per second).</summary>
    private const float DepthEase = 9f;
    /// <summary>Eye position relative to the head limb centre, in metres (forward along the view yaw, up).</summary>
    private const float EyeForward = 0.09f;
    private const float EyeUp = 0.03f;
    /// <summary>Extra forward offset when looking straight down, so the player sees their own body.</summary>
    private const float EyeOutLookingDown = 0.15f;
    /// <summary>Swimming: view bank at a full sideways stroke, and how fast the bank follows (per second).</summary>
    private const float MaxSwimBank = MathHelper.Pi / 22f;
    private const float SwimRollRate = 5f;
    /// <summary>Swimming: how fast the eye's offset from the torso follows the stock head (per second), and how fast leftover lag fades out of the water.</summary>
    private const float SwimEyeRate = 4f;
    private const float EyeLagFade = 8f;
    /// <summary>Swimming in first person: how far the body may turn from the view towards the stroke.</summary>
    private const float SwimTurnDegrees = 60f;
    /// <summary>Swimming: how fast the body pose eases into a stroke, out of it while gliding, and out after leaving the water (per second).</summary>
    private const float SwimPoseIn = 4f, SwimPoseOut = 1.8f, SwimPoseExit = 3f;
    private const float SwimElevationRate = 5f;
    private const float FovKickRate = 3f;
    /// <summary>How fast the view slides onto a ladder's centreline and back off it (per second).</summary>
    private const float LadderEase = 10f;
    /// <summary>Above this smoothed speed (scene metres per second, depth included) the body counts as moving.</summary>
    private const float StandingSpeed = 0.3f;
    /// <summary>Third person: pitch limit, pivot lift above the head centre, boom range and collision skin.</summary>
    private const float OrbitMaxPitchDegrees = 80f;
    private const float OrbitLift = 0.05f;
    private const float DefaultBoom = 2.0f;
    private const float MinBoom = 0.8f;
    private const float MaxBoom = 3.5f;
    private const float BoomStep = 0.25f;
    private const float DefaultShoulder = 0.30f;
    private const float MaxShoulder = 0.8f;
    private const float OrbitSkin = 0.15f;
    private const float OrbitProbe = 0.10f;
    private const float BoomRecoverRate = 6f;
    /// <summary>
    /// Periscope view: a side-on camera out in depth, looking straight at the simulation plane like the vanilla 2D
    /// view. Its field of view; and, only when the stock camera cannot be read, the fixed visible height (metres) and
    /// how far and how fast the frame leans towards the cursor.
    /// </summary>
    internal const float TurretFovDegrees = 40f;
    private const float DefaultTurretHeight = 22f;
    private const float TurretLean = 0.45f;
    private const float TurretLeanRate = 4f;
    /// <summary>
    /// Periscope view: how fast the camera's distance follows its target when rock in front of the hull pulls it in
    /// or lets it back out (per second), and the closest it comes to the hull's front face (metres).
    /// </summary>
    private const float TurretDistanceRate = 8f;
    private const float TurretHullMargin = 1f;

    private readonly Game game;
    private readonly PropertyInfo controlled;
    private readonly PropertyInfo characterName;
    private readonly PropertyInfo characterClimbing;
    private readonly PropertyInfo characterInWater;
    private readonly PropertyInfo characterDead, characterUnconscious, characterRemoved, characterCanMove;
    private readonly FieldInfo characterRagdolled;
    private readonly FieldInfo characterHull;
    private readonly FieldInfo animation;
    private readonly PropertyInfo direction;
    private readonly MethodInfo getLimb;
    private readonly object[] headArguments, torsoArguments;
    private readonly PropertyInfo limbWorldPosition;
    private readonly FieldInfo limbBody;
    private readonly PropertyInfo limbDrawPosition;
    private readonly PropertyInfo limbDrawRotation;
    private readonly PropertyInfo submarineWorldPosition;
    private readonly PropertyInfo submarineDrawPosition;
    private readonly PropertyInfo submarineHiddenPosition;
    private readonly PropertyInfo menuOpen;
    private readonly IList messageBoxes;
    private readonly PropertyInfo messageBoxType;
    private readonly object inGameMessageBoxType;
    private readonly PropertyInfo commandOpen;
    private readonly FieldInfo hideCursor;
    private readonly PropertyInfo selectedItem;
    private readonly PropertyInfo selectedSecondaryItem;
    private readonly PropertyInfo itemWorldRect;
    private readonly PropertyInfo selectedCharacter;
    private readonly PropertyInfo openHealthWindow;
    private readonly PropertyInfo tabMenuOpen;
    private readonly PropertyInfo keyboardDispatcher;
    private readonly PropertyInfo keyboardSubscriber;
    private readonly PropertyInfo? campaignInterfaceOpen;
    /// <summary>ConversationAction.IsDialogOpen: an event dialog with options is on screen.</summary>
    private readonly PropertyInfo? conversationDialogOpen;
    private readonly float displayUnitsPerMetre;
    private readonly RawMouseMotion rawMouse = new();

    private object? actor;
    private Vector2? sceneAnchor;
    private Vector2 worldHead;
    private Vector3 position;
    private float yaw;
    private (float Yaw, float Pitch)? pendingLook;
    private float pitch;
    private float swimRoll;
    private float depthOffset;
    private float depthVelocity;
    private bool outside;
    private float? mouseSensitivityOverride;
    private float MouseSensitivity => mouseSensitivityOverride ?? ControlSettings.MouseSensitivity;
    private float visualDepth = DefaultDepth;
    private Vector2? previousSwimPosition;
    /// <summary>Swimming: how far the eye trails the stock head (scene metres), and last frame's head offset from the torso.</summary>
    private Vector2 eyeLag;
    private Vector2? lastEyeOffset;
    private float ladderShown;
    private float fovKick;
    private float swimElevation;
    private bool mouseCaptured;
    private bool lockRequested = true;
    private bool toggleWasDown;
    private int cursorX;
    private int cursorY;
    private int centerX;
    private int centerY;
    private Point cursorAfterWarp;
    private bool hasPose;
    private CameraView cameraView = CameraView.First;
    private bool viewToggleWasDown;
    private readonly BodyYaw bodyYaw = new();
    private Vector3? lastHead;
    private float speed;
    private float boomLength = DefaultBoom;
    private float actualBoom = DefaultBoom;
    private float shoulder = DefaultShoulder;
    private ControlSettings.ZoomInput orbitZoom;
    private readonly TurretLink? turrets;
    /// <summary>The stock game camera: <c>GameMain.GameScreen</c>, <c>Screen.Cam</c> and the camera members the periscope view reads.</summary>
    private readonly (FieldInfo Screen, PropertyInfo Cam, PropertyInfo Target, PropertyInfo Zoom, PropertyInfo Resolution, PropertyInfo Centre)? stockCamera;
    private object? turretItem;
    /// <summary>Periscope view: visible height (metres) of the simulation plane this frame.</summary>
    private float turretHeight = DefaultTurretHeight;
    /// <summary>Periscope view: the scene point the frame is centred on (metres, on the simulation plane).</summary>
    private Vector2 turretCentre;
    /// <summary>Scene metres to world display units: world = (scene + offset) × display units per metre.</summary>
    private Vector2 sceneToShip;
    /// <summary>The periscope's turret this frame, when the view looks through it.</summary>
    internal TurretLink.Mount? Turret { get; private set; }
    internal bool TurretView => Ready && Turret.HasValue;
    /// <summary>Periscope view: the camera's distance from the simulation plane, eased; NaN until the view first solves.</summary>
    private float turretDistance = float.NaN;
    /// <summary>Periscope view: the closest rock in front of the hull lets the camera come out this frame (metres), if it limits it.</summary>
    private float? turretTerrainLimit;
    /// <summary>Periscope view: the frame centre before rock pulls it back towards the gun (scene metres).</summary>
    private Vector2 turretFrame;
    /// <summary>Periscope view: how far rock has pulled the frame centre back towards the gun (scene metres), eased.</summary>
    private Vector2 turretPull;
    /// <summary>Periscope view: whether the ray from the gun hit rock before the frame centre this frame.</summary>
    private bool turretCentreHeld;
    private static float TurretTanHalfFov => MathF.Tan(MathHelper.ToRadians(TurretFovDegrees) / 2f);
    /// <summary>Periscope view: the distance that shows the stock frame's full height.</summary>
    private float TurretWantedDistance => turretHeight / 2f / TurretTanHalfFov;
    /// <summary>
    /// Periscope view: distance from the camera to the simulation plane (metres). The stock frame's distance, unless
    /// rock in front of the hull holds the camera closer.
    /// </summary>
    internal float TurretDistance => float.IsNaN(turretDistance) ? TurretWantedDistance : turretDistance;
    /// <summary>Periscope view: the height of the simulation plane actually on screen (metres); less than the stock frame while rock holds the camera in.</summary>
    private float TurretVisibleHeight => 2f * TurretDistance * TurretTanHalfFov;
    internal bool Ready { get; private set; }
    internal bool ThirdPerson => cameraView == CameraView.Third;
    /// <summary>Visual yaw of the local body (radians, camera convention). See <see cref="BodyYaw"/>.</summary>
    internal float BodyYawRadians => bodyYaw.Shown;
    /// <summary>Set by the renderer while the local player holds a posed item: the body then stays close to the view.</summary>
    internal bool HoldingItem { get; set; }
    /// <summary>Set by the renderer while the body operates a machine: the body turns to face it (radians, camera convention).</summary>
    internal float? MachineYaw { get; set; }
    /// <summary>Standing cone while holding an item, so the arms can reach a view model in front of the camera.</summary>
    private const float HoldingTurnDegrees = 15f;
    private float FirstPersonTurnLimit => RenderSettings.FirstPersonLookClamp
        ? (HoldingItem ? MathF.Min(bodyYaw.LimitDegrees, HoldingTurnDegrees) : bodyYaw.LimitDegrees)
        : 0f;
    private const float PoseLookYawDegrees = 60f;
    private FurniturePose? furniture;
    private BodyPose bodyPose;
    private float? fallenYaw;
    private float? FixedYaw => furniture?.Yaw ?? fallenYaw;
    internal bool FixedFurniture => furniture.HasValue;
    internal BunkPlacement? Bunk => furniture?.Bunk;
    internal bool FixedBodyPose => FixedYaw.HasValue;
    internal bool OnLadder { get; private set; }
    internal float LadderCenterOffset { get; private set; }
    /// <summary>Set by the gameplay adapter while a movement key is held.</summary>
    internal bool MoveHeld { get; set; }
    internal object? SpectatorTarget { get; private set; }
    internal bool Spectating => viewBeforeSpectating.HasValue;
    private CameraView? viewBeforeSpectating;
    internal Vector2 ShipWorldOrigin { get; private set; }
    internal Vector2 ShipDrawOrigin { get; private set; }
    /// <summary>Start of the interaction ray: the camera, or in third person the point on the view ray nearest the head.</summary>
    internal Vector3 PickOrigin => cameraView == CameraView.Third
        ? position + Forward * MathF.Max(0f, Vector3.Dot(Head - position, Forward))
        : position;
    internal bool MouseCaptured => mouseCaptured;
    internal bool InputAvailable => game.IsActive && !(bool)menuOpen.GetValue(null)! &&
        !(bool)commandOpen.GetValue(null)! && !HasBlockingMessageBox();

    private bool HasBlockingMessageBox()
    {
        // Mission notifications can share the message list with dialogs and round summaries.
        foreach (object? box in messageBoxes)
        {
            if (box is null) { continue; }
            if (!messageBoxType.DeclaringType!.IsInstanceOfType(box) ||
                !inGameMessageBoxType.Equals(messageBoxType.GetValue(box)))
            {
                return true;
            }
        }
        return false;
    }

    internal bool ShortcutsAvailable => InputAvailable && !Typing;
    /// <summary>A text field has keyboard focus, so game keys must be ignored.</summary>
    /// <summary>Game controller input is ignored while the window is unfocused or a text field has focus.</summary>
    internal bool PadBlocked => !game.IsActive || Typing;
    internal bool Typing => keyboardDispatcher.GetValue(null) is { } dispatcher && keyboardSubscriber.GetValue(dispatcher) is not null;
    /// <summary>A stock HUD that is operated with the pointer is open.</summary>
    internal bool HudNeedsPointer => Typing || openHealthWindow.GetValue(null) is not null ||
        (bool)tabMenuOpen.GetValue(null)! || campaignInterfaceOpen?.GetValue(null) is true ||
        // Event conversation prompts are in-game message boxes with clickable options.
        conversationDialogOpen?.GetValue(null) is true ||
        viewBeforeSpectating is null && actor is not null &&
        (selectedItem.GetValue(actor) is { } item && !ReferenceEquals(item, furniture?.Item) ||
            selectedCharacter.GetValue(actor) is not null);
    internal Vector3 Position => position;
    /// <summary>Head limb centre in scene metres, at the camera's visual depth.</summary>
    internal Vector3 Head { get; private set; }
    /// <summary>Interpolated head position shared by the camera and the rendered player pose.</summary>
    internal Vector3 RenderHead { get; private set; }
    internal float YawRadians => MathHelper.ToRadians(yaw);
    internal Vector3 Forward { get; private set; } = Vector3.UnitX;
    /// <summary>Right-hand direction of the view (scene metres; X along the ship, Z is depth).</summary>
    internal Vector3 Right { get; private set; } = Vector3.UnitZ;
    internal object? Actor => actor;
    /// <summary>Set by the gameplay adapter: this frame's free-swimming stroke (scene axes, length up to 1), zero otherwise.</summary>
    internal Vector3 SwimStroke { get; set; }
    /// <summary>Set by the gameplay adapter: how hard the diver is swimming, 0 to 1 (a full sprint stroke is 1).</summary>
    internal float SwimEffort { get; set; }
    /// <summary>Swimming: 0 to 1, how much the rendered body is turned to the stroke's elevation (<see cref="SwimElevation"/>).</summary>
    internal float SwimPoseBlend { get; private set; }
    /// <summary>Swimming: the stroke's angle above the body's horizontal heading (radians), eased.</summary>
    internal float SwimElevation => swimElevation;
    /// <summary>Vertical field of view (degrees) for the first- or third-person camera, widened while swimming fast.</summary>
    internal float FovDegrees => Math.Clamp((ThirdPerson ? RenderSettings.ThirdPersonFov : RenderSettings.FirstPersonFov) + fovKick, 30f, 120f);

    internal FirstPersonCamera(Assembly assembly)
    {
        Type character = assembly.GetType("Barotrauma.Character", throwOnError: true)!;
        Type limb = assembly.GetType("Barotrauma.Limb", throwOnError: true)!;
        Type limbType = assembly.GetType("Barotrauma.LimbType", throwOnError: true)!;
        Type submarine = assembly.GetType("Barotrauma.Submarine", throwOnError: true)!;
        Type main = assembly.GetType("Barotrauma.GameMain", throwOnError: true)!;
        Type gui = assembly.GetType("Barotrauma.GUI", throwOnError: true)!;
        Type box = assembly.GetType("Barotrauma.GUIMessageBox", throwOnError: true)!;
        Type physics = assembly.GetType("Barotrauma.Physics", throwOnError: true)!;

        game = (Game)AccessTools.Property(main, "Instance").GetValue(null)!;
        game.Deactivated += (_, _) => ReleaseMouse(restorePosition: false);
        game.Exiting += (_, _) => ReleaseMouse(restorePosition: false);
        controlled = AccessTools.Property(character, "Controlled");
        characterName = AccessTools.Property(character, "Name");
        characterClimbing = AccessTools.Property(character, "IsClimbing");
        characterInWater = AccessTools.Property(character, "InWater");
        characterDead = AccessTools.Property(character, "IsDead");
        characterUnconscious = AccessTools.Property(character, "IsUnconscious");
        characterRemoved = AccessTools.Property(character, "Removed");
        characterCanMove = AccessTools.Property(character, "CanMove");
        characterRagdolled = AccessTools.Field(character, "IsRagdolled");
        characterHull = AccessTools.Field(character, "CurrentHull");
        animation = AccessTools.Field(character, "AnimController");
        direction = AccessTools.Property(animation.FieldType, "Dir");
        getLimb = AccessTools.Method(animation.FieldType, "GetLimb", [limbType, typeof(bool), typeof(bool), typeof(bool)]);
        headArguments = [Enum.Parse(limbType, "Head"), true, false, false];
        torsoArguments = [Enum.Parse(limbType, "Torso"), true, false, false];
        limbWorldPosition = AccessTools.Property(limb, "WorldPosition");
        limbBody = AccessTools.Field(limb, "body");
        limbDrawPosition = AccessTools.Property(limbBody.FieldType, "DrawPosition");
        limbDrawRotation = AccessTools.Property(limbBody.FieldType, "DrawRotation");
        submarineWorldPosition = AccessTools.Property(submarine, "WorldPosition");
        submarineDrawPosition = AccessTools.Property(submarine, "DrawPosition");
        submarineHiddenPosition = AccessTools.Property(submarine, "HiddenSubPosition");
        menuOpen = AccessTools.Property(gui, "InputBlockingMenuOpen");
        messageBoxes = (IList)AccessTools.Field(box, "MessageBoxes").GetValue(null)!;
        messageBoxType = AccessTools.Property(box, "MessageBoxType");
        inGameMessageBoxType = Enum.Parse(messageBoxType.PropertyType, "InGame");
        commandOpen = AccessTools.Property(assembly.GetType("Barotrauma.CrewManager", throwOnError: true)!, "IsCommandInterfaceOpen");
        hideCursor = AccessTools.Field(gui, "HideCursor");
        // Primary selections are devices, cabinets and other item interfaces. Ladders and chairs are secondary.
        selectedItem = AccessTools.Property(character, "SelectedItem");
        selectedSecondaryItem = AccessTools.Property(character, "SelectedSecondaryItem");
        itemWorldRect = AccessTools.Property(selectedSecondaryItem.PropertyType, "WorldRect");
        selectedCharacter = AccessTools.Property(character, "SelectedCharacter");
        openHealthWindow = AccessTools.Property(assembly.GetType("Barotrauma.CharacterHealth", throwOnError: true)!, "OpenHealthWindow");
        tabMenuOpen = AccessTools.Property(assembly.GetType("Barotrauma.GameSession", throwOnError: true)!, "IsTabMenuOpen");
        keyboardDispatcher = AccessTools.Property(gui, "KeyboardDispatcher");
        keyboardSubscriber = AccessTools.Property(keyboardDispatcher.PropertyType, "Subscriber");
        campaignInterfaceOpen = assembly.GetType("Barotrauma.CharacterHUD") is { } hud
            ? AccessTools.Property(hud, "IsCampaignInterfaceOpen") : null;
        conversationDialogOpen = assembly.GetType("Barotrauma.ConversationAction") is { } conversation
            ? AccessTools.Property(conversation, "IsDialogOpen") : null;
        displayUnitsPerMetre = (float)AccessTools.Field(physics, "DisplayToSimRation").GetRawConstantValue()!;
        // Optional: the periscope view then frames itself instead of following the stock camera.
        if (AccessTools.Field(main, "GameScreen") is { } gameScreen && assembly.GetType("Barotrauma.Camera") is { } stockCam &&
            AccessTools.Property(assembly.GetType("Barotrauma.Screen"), "Cam") is { } screenCam &&
            AccessTools.Property(stockCam, "TargetPos") is { } targetPos && AccessTools.Property(stockCam, "Zoom") is { } zoom &&
            AccessTools.Property(stockCam, "Resolution") is { } resolution && AccessTools.Property(stockCam, "WorldViewCenter") is { } centre)
        {
            stockCamera = (gameScreen, screenCam, targetPos, zoom, resolution, centre);
        }
        else { TestLog.Write("Stock camera not found: the periscope view uses its own framing."); }
        try { turrets = new TurretLink(assembly); }
        catch (Exception error)
        {
            // Optional: periscopes then keep the head camera.
            TestLog.Write($"Turret cam unavailable. {error.GetBaseException().Message}");
        }
    }

    internal bool Sample(object submarine, out Matrix view, Vector2? viewOrigin = null, Func<Vector2, bool>? contains = null,
        double elapsed = 0d, Func<Vector2, (float Min, float Max)?>? depthRange = null, Func<Vector3, Vector3, float, float>? cast = null,
        bool turretView = false, Func<object, FurniturePose?>? furniturePose = null,
        Func<Vector2, Vector2, float, (float Min, float Max)?>? caveDepthRange = null, Func<Vector3, Vector3, float, float>? caveCast = null,
        Func<Vector3, Vector3, float, float, float>? terrainSweep = null)
    {
        view = Matrix.Identity;
        Ready = false;
        Turret = null;
        OnLadder = false;
        LadderCenterOffset = 0f;
        bool spectating = viewBeforeSpectating.HasValue;
        object? character = spectating ? SpectatorTarget : controlled.GetValue(null);
        // Keep the death view on the last player if the game releases control of the corpse.
        if (!spectating && character is null && actor is not null &&
            characterDead.GetValue(actor) is true && characterRemoved.GetValue(actor) is false)
        {
            character = actor;
        }
        bodyPose = ReadBodyPose(character);
        object? controller = character is null ? null : animation.GetValue(character);
        object? head = controller is null ? null : getLimb.Invoke(controller, headArguments);
        if (head is null && controller is not null && bodyPose != BodyPose.Active)
        {
            head = getLimb.Invoke(controller, torsoArguments);
        }
        if (head is null)
        {
            hasPose = false;
            previousSwimPosition = null;
            furniture = null;
            fallenYaw = null;
            ReleaseMouse();
            return false;
        }

        KeyboardState keyboard = Keyboard.GetState();
        bool toggleDown = ControlSettings.Down(Control.ToggleMouse, keyboard) ||
            ControlSettings.Down(Control.ToggleMouseAlternate, keyboard);
        if (ShortcutsAvailable && toggleDown && !toggleWasDown) { lockRequested = !lockRequested; }
        toggleWasDown = toggleDown;
        bool viewDown = ControlSettings.Down(Control.ToggleView, keyboard) || GamepadInput.Down(Buttons.RightStick);
        // F7 switches first and third person, also while spectating a crewmate.
        if (ShortcutsAvailable && viewDown && !viewToggleWasDown)
        {
            SetView(cameraView == CameraView.First ? CameraView.Third : CameraView.First);
        }
        viewToggleWasDown = viewDown;
        if (!ReferenceEquals(character, actor))
        {
            actor = character;
            furniture = null;
            fallenYaw = null;
            yaw = (float)direction.GetValue(controller)! < 0f ? 180f : 0f;
            pitch = 0f;
            swimRoll = 0f;
            depthOffset = 0f;
            depthVelocity = 0f;
            visualDepth = DefaultDepth;
            previousSwimPosition = null;
            eyeLag = Vector2.Zero;
            lastEyeOffset = null;
            ladderShown = 0f;
            fovKick = 0f;
            SwimPoseBlend = 0f;
            bodyYaw.Reset(MathHelper.ToRadians(yaw));
            lastHead = null;
            speed = 0f;
            ReleaseMouse();
        }
        if (pendingLook is { } look)
        {
            pendingLook = null;
            SetLook(look.Yaw, look.Pitch);
        }

        worldHead = (Vector2)limbWorldPosition.GetValue(head)!;
        Vector2 origin = (Vector2)submarineWorldPosition.GetValue(submarine)!;
        ShipWorldOrigin = origin / displayUnitsPerMetre;
        ShipDrawOrigin = (Vector2)submarineDrawPosition.GetValue(submarine)! +
            (Vector2)submarineHiddenPosition.GetValue(submarine)!;
        Vector2 local = (worldHead - origin) / displayUnitsPerMetre;
        sceneAnchor ??= local;
        Vector2 coordinates = local - (viewOrigin ?? sceneAnchor.Value);
        float step = (float)Math.Clamp(elapsed, 0d, 0.1d);
        bool climbing = bodyPose == BodyPose.Active && (bool)characterClimbing.GetValue(character)!;
        bool freeSwimming = bodyPose == BodyPose.Active && !climbing && (bool)characterInWater.GetValue(character)!;
        float ladderTarget = 0f;
        if (climbing && selectedSecondaryItem.GetValue(character) is { } ladder)
        {
            var bounds = (Rectangle)itemWorldRect.GetValue(ladder)!;
            // The stock head sits to either side of the rung in 2D. Anchor the 3D view on the rung centerline.
            ladderTarget = (bounds.X + bounds.Width / 2f - worldHead.X) / displayUnitsPerMetre;
            OnLadder = true;
        }
        // Slide onto the centreline (and back off it) instead of jumping there, e.g. when grabbing a ladder mid-swim.
        ladderShown = MathHelper.Lerp(ladderShown, ladderTarget, 1f - MathF.Exp(-LadderEase * step));
        if (MathF.Abs(ladderShown - ladderTarget) < 0.001f) { ladderShown = ladderTarget; }
        LadderCenterOffset = ladderShown;
        coordinates.X += ladderShown;
        float kick = freeSwimming ? (RenderSettings.SwimmingFov - RenderSettings.FirstPersonFov) * Math.Clamp(SwimEffort, 0f, 1f) : 0f;
        fovKick = MathHelper.Lerp(fovKick, kick, 1f - MathF.Exp(-FovKickRate * step));
        outside = characterHull.GetValue(character) is null;
        if (bodyPose == BodyPose.Active)
        {
            object? previousItem = furniture?.Item;
            furniture = furniturePose?.Invoke(character!);
            if (!ThirdPerson && furniture is { Bunk: not null } bunk && !ReferenceEquals(previousItem, bunk.Item))
            {
                SetLook(bunk.Yaw, 0f);
            }
            fallenYaw = null;
        }
        else
        {
            furniture = null;
            fallenYaw ??= MathHelper.ToDegrees(bodyYaw.Shown);
        }
        if (FixedYaw.HasValue) { SetLook(yaw, pitch); }
        Vector2 drawCoordinates = coordinates;
        if (limbBody.GetValue(head) is { } headBody)
        {
            // Match the interpolated limb positions and ship origin used by EntitySprites.
            Vector2 Draw(object body) => ((Vector2)limbDrawPosition.GetValue(body)! - ShipDrawOrigin) / displayUnitsPerMetre
                - (viewOrigin ?? sceneAnchor.Value);
            drawCoordinates = Draw(headBody);
            drawCoordinates.X += LadderCenterOffset;
            // Swimming: the stock head kicks and swings with every stroke. Keep the eye on the torso's path and let
            // its offset to the head follow slowly; out of the water the leftover lag fades and the eye is the head again.
            if (getLimb.Invoke(controller!, torsoArguments) is { } torso && !ReferenceEquals(torso, head) &&
                limbBody.GetValue(torso) is { } torsoBody)
            {
                Vector2 offset = (Vector2)limbDrawPosition.GetValue(headBody)! - (Vector2)limbDrawPosition.GetValue(torsoBody)!;
                offset /= displayUnitsPerMetre;
                if (freeSwimming && lastEyeOffset is { } previous)
                {
                    Vector2 smoothed = Vector2.Lerp(previous + eyeLag, offset, 1f - MathF.Exp(-SwimEyeRate * step));
                    eyeLag = smoothed - offset;
                }
                else { eyeLag *= MathF.Exp(-EyeLagFade * step); }
                // A teleport or a ragdoll snap must not leave the eye behind.
                if (eyeLag.LengthSquared() > 0.25f) { eyeLag = Vector2.Zero; }
                lastEyeOffset = offset;
                drawCoordinates += eyeLag;
            }
        }
        (float Min, float Max)? swimRange = null;
        if (outside && caveDepthRange is not null)
        {
            Vector2 levelPosition = drawCoordinates + ShipWorldOrigin + (viewOrigin ?? sceneAnchor.Value);
            swimRange = caveDepthRange(previousSwimPosition ?? levelPosition, levelPosition, ShipInterior.HalfDepth + ExteriorDepthMargin);
            previousSwimPosition = levelPosition;
        }
        else { previousSwimPosition = null; }

        // Reapply the depth range if the configured room depth changed.
        SetDepth(depthOffset);
        float requestedDepth = DefaultDepth + depthOffset;
        if (furniture?.Depth is float furnitureDepth)
        {
            visualDepth = furnitureDepth;
            depthVelocity = 0f;
        }
        else if (depthRange is not null || swimRange.HasValue)
        {
            // The ship can narrow the depth here (a funnel into door and hatch frames, the front of a centred
            // machine). The narrowed depth becomes the player's own, so nothing springs back after passing.
            float target = requestedDepth;
            if (climbing) { target = 0f; }
            else if (depthRange?.Invoke(coordinates) is { } range)
            {
                target = Math.Clamp(requestedDepth, range.Min, MathF.Max(range.Min, range.Max));
            }
            if (swimRange is { } water)
            {
                target = Math.Clamp(target, water.Min, water.Max);
                // A narrowing swept passage must take effect before smoothing the next stroke.
                visualDepth = Math.Clamp(visualDepth, water.Min, water.Max);
            }
            if (!outside)
            {
                // Start the easing inside the room when entering from the wider exterior range.
                visualDepth = Math.Clamp(visualDepth, DefaultDepth - MaxDepthOffset, DefaultDepth + MaxDepthOffset);
            }
            visualDepth = MathHelper.Lerp(visualDepth, target, 1f - MathF.Exp(-DepthEase * (float)Math.Clamp(elapsed, 0d, 0.10d)));
            if (target != requestedDepth)
            {
                // Follow the eased view, so leaving the ladder or frame starts from where the camera is.
                depthOffset = (climbing ? visualDepth : target) - DefaultDepth;
                depthVelocity = 0f;
            }
        }
        else { visualDepth = requestedDepth; }
        Head = new Vector3(coordinates.X, coordinates.Y, visualDepth);
        RenderHead = new Vector3(drawCoordinates, visualDepth);
        if (Bunk is { } placement)
        {
            Vector2 sceneOrigin = viewOrigin ?? sceneAnchor.Value;
            var drawHead = new Vector2(RenderHead.X, RenderHead.Y);
            RenderHead = new Vector3(placement.Map(drawHead + sceneOrigin) - sceneOrigin, visualDepth);
        }
        position = RenderHead;
        hasPose = true;
        Vector2 travelVelocity = TrackSpeed(step);

        if (contains is not null && !contains(coordinates))
        {
            ReleaseMouse();
            return false;
        }

        Ready = true;
        // Watching a crewmate on a gun shows their periscope view too.
        TurretLink.Mount? mount = turretView && bodyPose == BodyPose.Active ? ResolveTurret(character!) : null;
        if (mount is null && turretItem is not null)
        {
            turretItem = null;
            TestLog.Write("Periscope view off.");
        }
        else if (mount is { } entered && !ReferenceEquals(entered.Item, turretItem))
        {
            turretItem = entered.Item;
            turretCentre = turretFrame = PivotScene(entered, viewOrigin ?? sceneAnchor.Value);
            turretPull = Vector2.Zero;
            turretDistance = float.NaN;
            TestLog.Write(FormattableString.Invariant($"Periscope view on {entered.Name}: stock arc {MathHelper.ToDegrees(entered.MinRotation):F0}° to {MathHelper.ToDegrees(entered.MaxRotation):F0}°."));
        }
        Turret = mount;
        UpdateMouseLook(step);
        float yawRadians = MathHelper.ToRadians(yaw);
        float pitchRadians = MathHelper.ToRadians(pitch);
        float horizontal = MathF.Cos(pitchRadians);
        Forward = new Vector3(horizontal * MathF.Cos(yawRadians), MathF.Sin(pitchRadians),
            horizontal * MathF.Sin(yawRadians));
        Right = new Vector3(-MathF.Sin(yawRadians), 0f, MathF.Cos(yawRadians));
        if (MachineYaw is null || FixedYaw.HasValue || OnLadder) { bodyYaw.EndFacing(); }
        if (FixedYaw is float fixedYaw) { bodyYaw.Reset(MathHelper.ToRadians(fixedYaw)); }
        // Ease round to the rungs rather than snapping, e.g. when grabbing a ladder from a swim stroke.
        else if (OnLadder) { bodyYaw.UpdateThirdPerson(ShipInterior.LadderYaw, step); }
        else if (MachineYaw is float machineYaw) { bodyYaw.UpdateFacing(machineYaw, step); }
        else if (ThirdPerson || spectating)
        {
            float? travelYaw = (spectating || MoveHeld) && travelVelocity.LengthSquared() > StandingSpeed * StandingSpeed
                ? MathF.Atan2(travelVelocity.Y, travelVelocity.X) : null;
            bodyYaw.UpdateThirdPerson(travelYaw, step);
        }
        else
        {
            float turnLimit = FirstPersonTurnLimit;
            if (freeSwimming && SwimHeading(yawRadians, turnLimit) is float heading) { bodyYaw.UpdateThirdPerson(heading, step); }
            else { bodyYaw.UpdateFirstPerson(yawRadians, MoveHeld || speed > StandingSpeed, turnLimit, step); }
        }
        UpdateSwimPose(freeSwimming && !FixedYaw.HasValue && !spectating && MachineYaw is null, step);
        // First and third person are separate solvers so first-person-only offsets never leak into the orbit.
        if (ThirdPerson)
        {
            swimRoll = 0f;
            view = SolveOrbit(yawRadians, cast, outside ? caveCast : null, step);
        }
        else if (FixedYaw is float poseYaw)
        {
            swimRoll = 0f;
            view = SolvePoseView(MathHelper.ToRadians(poseYaw), head, controller!);
        }
        else if (spectating)
        {
            // First person behind a spectated crewmate's eyes: the bot, not the mouse, aims the head. Look along the
            // body's heading and carry the head's tilt into the view, with its up vector, like the ragdoll view.
            swimRoll = 0f;
            float heading = OnLadder ? ShipInterior.LadderYaw : bodyYaw.Shown;
            yaw = MathHelper.ToDegrees(heading);
            pitch = 0f;
            Forward = new Vector3(MathF.Cos(heading), 0f, MathF.Sin(heading));
            Right = new Vector3(-MathF.Sin(heading), 0f, MathF.Cos(heading));
            view = SolvePoseView(heading, head, controller!);
        }
        else
        {
            Vector3 levelUp = Vector3.Cross(Right, Forward);
            // A gentle bank into a sideways stroke.
            float target = freeSwimming ? Math.Clamp(Vector3.Dot(SwimStroke, Right), -1f, 1f) * MaxSwimBank : 0f;
            swimRoll = MathHelper.Lerp(swimRoll, target, 1f - MathF.Exp(-SwimRollRate * step));
            Vector3 up = levelUp * MathF.Cos(swimRoll) + Right * MathF.Sin(swimRoll);
            view = SolveFirstPerson(OnLadder ? ShipInterior.LadderYaw : yawRadians, pitchRadians, up, outside ? caveCast : null);
        }
        if (mount is { } turret) { view = SolveTurret(turret, viewOrigin ?? sceneAnchor.Value, step, terrainSweep); }
        return true;
    }

    private BodyPose ReadBodyPose(object? character)
    {
        if (character is null) { return BodyPose.Active; }
        if (characterDead.GetValue(character) is true) { return BodyPose.Dead; }
        if (characterUnconscious.GetValue(character) is true) { return BodyPose.Unconscious; }
        if (characterRagdolled.GetValue(character) is true) { return BodyPose.Ragdolled; }
        // The stock humanoid animation uses CanMove to enter its falling and ragdoll branch.
        return characterCanMove.GetValue(character) is false ? BodyPose.KnockedDown : BodyPose.Active;
    }

    private TurretLink.Mount? ResolveTurret(object character)
    {
        if (turrets is null) { return null; }
        try { return turrets.Resolve(character); }
        catch (Exception error)
        {
            TestLog.Write($"Periscope view disabled after an error. {error}");
            return null;
        }
    }

    private Vector2 PivotScene(TurretLink.Mount turret, Vector2 origin) =>
        turret.PivotWorld / displayUnitsPerMetre - ShipWorldOrigin - origin;

    /// <summary>
    /// Periscope view: the vanilla 2D periscope framing, drawn in 3D. The camera sits out in depth on the viewer's side
    /// and looks straight at the simulation plane (screen right is +X, up is +Y), centred on the turret and leaning
    /// towards the cursor. The frame is the stock 2D camera's: its view centre and visible height, so the offset towards
    /// the cursor and the zoom-out with the cursor's distance from the screen centre are vanilla's, and the mouse wheel
    /// does nothing. Without the stock camera, a fixed-height frame leans towards the cursor instead.
    /// Rock keeps the camera in open water: a ray from the gun stops the frame centre short of rock it leans into
    /// (see <see cref="TurretReachableCentre"/>), and rock between the gun and the camera holds the camera closer
    /// (see <see cref="TurretTerrainLimit"/>), which zooms the view in rather than letting it pass into the rock.
    /// </summary>
    private Matrix SolveTurret(TurretLink.Mount turret, Vector2 origin, float elapsed,
        Func<Vector3, Vector3, float, float, float>? terrainSweep)
    {
        sceneToShip = ShipWorldOrigin + origin;
        Vector2 pivot = PivotScene(turret, origin);
        TurretPivot = new Vector3(pivot, 0f);
        if (StockTurretFrame() is { } stock)
        {
            turretFrame = stock.Centre / displayUnitsPerMetre - sceneToShip;
            turretHeight = stock.Height / displayUnitsPerMetre;
        }
        else
        {
            turretHeight = DefaultTurretHeight;
            Vector2 target = pivot;
            if (game.IsActive && TurretCursorScene() is { } cursor)
            {
                Vector2 lean = (cursor - pivot) * TurretLean;
                float reach = turretHeight * 0.6f;
                target = pivot + (lean.LengthSquared() > reach * reach ? Vector2.Normalize(lean) * reach : lean);
            }
            turretFrame = Vector2.Lerp(turretFrame, target, 1f - MathF.Exp(-TurretLeanRate * elapsed));
        }
        float wanted = TurretWantedDistance;
        float ease = 1f - MathF.Exp(-TurretDistanceRate * elapsed);
        bool snap = float.IsNaN(turretDistance);
        Vector2 reachable = turretFrame;
        turretCentreHeld = false;
        if (terrainSweep is not null)
        {
            reachable = TurretReachableCentre(pivot, turretFrame, wanted, terrainSweep);
            turretCentreHeld = reachable != turretFrame;
        }
        turretPull = snap ? reachable - turretFrame : Vector2.Lerp(turretPull, reachable - turretFrame, ease);
        turretCentre = turretFrame + turretPull;
        turretTerrainLimit = terrainSweep is null ? null : TurretTerrainLimit(pivot, turretCentre, wanted, terrainSweep);
        float held = MathF.Min(wanted, turretTerrainLimit ?? wanted);
        turretDistance = snap ? held : MathHelper.Lerp(turretDistance, held, ease);
        position = new Vector3(turretCentre, turretDistance);
        Forward = -Vector3.UnitZ;
        Right = Vector3.UnitX;
        return Matrix.CreateLookAt(position, new Vector3(turretCentre, 0f), Vector3.Up);
    }

    /// <summary>
    /// Periscope view: the frame centre, pulled back towards the gun where a sphere swept from the gun across the
    /// hull's front face hits rock before reaching it. The camera sits straight out from the centre, so this keeps it
    /// from hanging over solid wall, where it would be inside rock at any distance.
    /// </summary>
    private Vector2 TurretReachableCentre(Vector2 pivot, Vector2 frame, float wanted,
        Func<Vector3, Vector3, float, float, float> sweep)
    {
        Vector2 span = frame - pivot;
        float length = span.Length();
        if (length < 1e-3f) { return frame; }
        var from = new Vector3(pivot + sceneToShip, ShipInterior.HalfDepth);
        float reach = sweep(from, new Vector3(span / length, 0f), length, wanted * RenderSettings.PeriscopeTerrainGap);
        return reach < length ? pivot + span * (reach / length) : frame;
    }

    /// <summary>
    /// Periscope view: how far out the camera may sit before rock comes within the gap
    /// (<see cref="RenderSettings.PeriscopeTerrainGap"/> of the wanted distance), or null when nothing is in the way.
    /// A sphere is swept from the gun on the hull's front face to the camera; when it hits, the camera comes in and the
    /// sweep is repeated to that new position, since pulling in also changes the line from the gun. Never closer than
    /// <see cref="TurretHullMargin"/> in front of the hull.
    /// </summary>
    private float? TurretTerrainLimit(Vector2 pivot, Vector2 centre, float wanted,
        Func<Vector3, Vector3, float, float, float> sweep)
    {
        const int Passes = 4;
        float front = ShipInterior.HalfDepth;
        float floor = front + TurretHullMargin;
        if (wanted <= floor) { return null; }
        float radius = wanted * RenderSettings.PeriscopeTerrainGap;
        var from = new Vector3(pivot, front);
        var level = new Vector3(sceneToShip, 0f);
        float z = wanted;
        for (int pass = 0; pass < Passes && z > floor; pass++)
        {
            Vector3 span = new Vector3(centre, z) - from;
            float length = span.Length();
            if (length < 1e-3f) { break; }
            float reach = sweep(from + level, span / length, length, radius);
            if (reach >= length) { break; }
            z = MathF.Max(floor, front + (z - front) * reach / length);
        }
        return z < wanted ? z : null;
    }

    /// <summary>
    /// Periscope view: the stock game camera's frame in world display units (Y up), while it follows the selected
    /// periscope's turret. The stock <c>Controller</c> sets the camera's <c>TargetPos</c> and <c>OffsetAmount</c> every
    /// frame, and <c>Camera.MoveCamera</c> then offsets and zooms it out by the cursor's distance from the screen centre.
    /// <c>WorldViewCenter</c> is the interpolated centre; the visible height is the camera's resolution height / zoom.
    /// </summary>
    private (Vector2 Centre, float Height)? StockTurretFrame()
    {
        if (stockCamera is null) { return null; }
        try
        {
            object? camera = stockCamera.Value.Cam.GetValue(stockCamera.Value.Screen.GetValue(null));
            if (camera is null || (Vector2)stockCamera.Value.Target.GetValue(camera)! == Vector2.Zero) { return null; }
            float zoom = (float)stockCamera.Value.Zoom.GetValue(camera)!;
            var resolution = (Point)stockCamera.Value.Resolution.GetValue(camera)!;
            if (zoom <= 0f || resolution.Y <= 0) { return null; }
            return ((Vector2)stockCamera.Value.Centre.GetValue(camera)!, resolution.Y / zoom);
        }
        catch (TargetInvocationException) { return null; }
    }

    /// <summary>Periscope view: the barrel pivot in scene metres.</summary>
    internal Vector3 TurretPivot { get; private set; }

    /// <summary>Periscope view: where the mouse pointer lands on the simulation plane (scene metres).</summary>
    private Vector2? TurretCursorScene()
    {
        Rectangle bounds = game.Window.ClientBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) { return null; }
        Point mouse = Mouse.GetState().Position;
        float half = TurretVisibleHeight / 2f, pixels = bounds.Height / 2f;
        return turretCentre + new Vector2((mouse.X - bounds.Width / 2f) / pixels * half, -(mouse.Y - pixels) / pixels * half);
    }

    /// <summary>Periscope view: the mouse pointer on the simulation plane, in world display units (Y up).</summary>
    internal Vector2? TurretCursorWorld => TurretView && TurretCursorScene() is { } scene ? (scene + sceneToShip) * displayUnitsPerMetre : null;

    /// <summary>
    /// The ray under the mouse pointer through a full-window 3D view, in that view's scene metres. Used while a stock
    /// HUD has freed the pointer (a connection panel), where the reticle no longer says what the player points at.
    /// </summary>
    internal bool PointerRay(Matrix viewProjection, out Vector3 origin, out Vector3 direction)
    {
        origin = direction = Vector3.Zero;
        Rectangle bounds = game.Window.ClientBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) { return false; }
        Point mouse = Mouse.GetState().Position;
        float x = mouse.X / (float)bounds.Width * 2f - 1f, y = 1f - mouse.Y / (float)bounds.Height * 2f;
        Matrix inverse = Matrix.Invert(viewProjection);
        Vector4 near = Vector4.Transform(new Vector4(x, y, 0f, 1f), inverse);
        Vector4 far = Vector4.Transform(new Vector4(x, y, 1f, 1f), inverse);
        if (MathF.Abs(near.W) < 1e-6f || MathF.Abs(far.W) < 1e-6f) { return false; }
        origin = new Vector3(near.X, near.Y, near.Z) / near.W;
        Vector3 span = new Vector3(far.X, far.Y, far.Z) / far.W - origin;
        if (span.LengthSquared() < 1e-8f) { return false; }
        direction = Vector3.Normalize(span);
        return true;
    }

    /// <summary>The window pixel of a scene point in a full-window 3D view, or null when it is behind the camera or off screen.</summary>
    internal Point? ScreenPoint(Matrix viewProjection, Vector3 scene)
    {
        Rectangle bounds = game.Window.ClientBounds;
        Vector4 clip = Vector4.Transform(new Vector4(scene, 1f), viewProjection);
        if (clip.W <= 1e-6f) { return null; }
        float x = clip.X / clip.W, y = clip.Y / clip.W;
        if (MathF.Abs(x) > 1f || MathF.Abs(y) > 1f) { return null; }
        return new Point((int)MathF.Round((x + 1f) / 2f * bounds.Width), (int)MathF.Round((1f - y) / 2f * bounds.Height));
    }

    /// <summary>Periscope view: the screen position (pixels) of a world point on the simulation plane.</summary>
    internal Vector2 TurretScreen(Vector2 world)
    {
        Rectangle bounds = game.Window.ClientBounds;
        Vector2 scene = world / displayUnitsPerMetre - sceneToShip;
        float half = TurretVisibleHeight / 2f, pixels = bounds.Height / 2f;
        return new Vector2(bounds.Width / 2f + (scene.X - turretCentre.X) / half * pixels,
            pixels - (scene.Y - turretCentre.Y) / half * pixels);
    }

    /// <summary>
    /// First-person swimming: the body heading towards the stroke's horizontal direction, kept within
    /// <see cref="SwimTurnDegrees"/> of the view. A backwards stroke keeps the body facing the view half.
    /// Null when the stroke has no real horizontal part.
    /// </summary>
    private float? SwimHeading(float viewYaw, float limitDegrees)
    {
        var flat = new Vector2(SwimStroke.X, SwimStroke.Z);
        if (flat.LengthSquared() < 0.09f) { return null; }
        float difference = BodyYaw.WrapPi(MathF.Atan2(flat.Y, flat.X) - viewYaw);
        if (MathF.Abs(difference) > MathHelper.PiOver2) { difference = BodyYaw.WrapPi(difference - MathF.PI); }
        float limit = MathHelper.ToRadians(MathF.Min(limitDegrees, SwimTurnDegrees));
        return viewYaw + Math.Clamp(difference, -limit, limit);
    }

    /// <summary>
    /// The stock 2D swim tilts the body only from the X/Y part of the stroke, so a stroke into depth leaves it
    /// upright and a gentle climb along depth points it straight up. This tracks the stroke's real 3D elevation
    /// above the body's heading; the renderer turns the drawn body to it (see <c>EntitySprites.SwimTilt</c>).
    /// </summary>
    private void UpdateSwimPose(bool swimming, float step)
    {
        bool stroking = swimming && SwimStroke.LengthSquared() > 0.01f;
        if (stroking)
        {
            var heading = new Vector2(MathF.Cos(bodyYaw.Shown), MathF.Sin(bodyYaw.Shown));
            float along = MathF.Max(MathF.Abs(Vector2.Dot(new Vector2(SwimStroke.X, SwimStroke.Z), heading)), 0.25f);
            float target = MathF.Atan2(SwimStroke.Y, along);
            swimElevation = SwimPoseBlend < 0.01f ? target
                : MathHelper.Lerp(swimElevation, target, 1f - MathF.Exp(-SwimElevationRate * step));
        }
        float rate = stroking ? SwimPoseIn : swimming ? SwimPoseOut : SwimPoseExit;
        SwimPoseBlend = MathHelper.Lerp(SwimPoseBlend, stroking ? 1f : 0f, 1f - MathF.Exp(-rate * step));
        if (SwimPoseBlend < 0.002f) { SwimPoseBlend = 0f; }
    }

    private Matrix SolveFirstPerson(float yawRadians, float pitchRadians, Vector3 up, Func<Vector3, Vector3, float, float>? caveCast)
    {
        // Eyes sit at the front of the head. On a ladder that offset follows the ladder-facing pose.
        // Looking down pushes them further out so the body below comes into view.
        float lookDown = Math.Clamp(-MathF.Sin(pitchRadians), 0f, 1f);
        var heading = new Vector3(MathF.Cos(yawRadians), 0f, MathF.Sin(yawRadians));
        Vector3 eyeOffset = heading * (EyeForward + EyeOutLookingDown * lookDown) + Vector3.Up * EyeUp;
        if (caveCast is not null)
        {
            float length = eyeOffset.Length();
            Vector3 direction = eyeOffset / length;
            float reach = caveCast(position, direction, length + OrbitSkin);
            eyeOffset = direction * Math.Clamp(reach - OrbitSkin, 0f, length);
        }
        position += eyeOffset;
        return Matrix.CreateLookAt(position, position + Forward, up);
    }

    private Matrix SolvePoseView(float poseYaw, object head, object controller)
    {
        var facing = new Vector3(MathF.Cos(poseYaw), 0f, MathF.Sin(poseYaw));
        var poseRight = new Vector3(-facing.Z, 0f, facing.X);
        // The stock head rotates in the 2D plane. Map that rotation onto the rendered body's side axis.
        float stockFacing = (float)direction.GetValue(controller)! < 0f ? -1f : 1f;
        float tilt = furniture is { Reclined: true } ? MathHelper.PiOver2
            : (float)limbDrawRotation.GetValue(limbBody.GetValue(head))! * stockFacing;
        Matrix rotation = Matrix.CreateFromAxisAngle(poseRight, tilt);
        if (Bunk.HasValue)
        {
            // This bunk opens toward +Z for either horizontal item flip.
            rotation *= Matrix.CreateRotationX(MathHelper.PiOver2);
        }
        Forward = Vector3.TransformNormal(Forward, rotation);
        Right = Vector3.TransformNormal(Right, rotation);
        if (Bunk is { } bunk)
        {
            // Keep the eye above the reclined head and shoulders.
            position += (Vector3.Up * 0.32f - facing * EyeUp) * bunk.Scale;
        }
        else
        {
            position += Vector3.TransformNormal(facing * EyeForward + Vector3.Up * EyeUp, rotation);
        }
        return Matrix.CreateLookAt(position, position + Forward, Vector3.Cross(Right, Forward));
    }

    /// <summary>
    /// Pivot just above the head, offset to the shoulder; the boom is one scalar length straight back along the
    /// view. A collision cast shrinks that length (instantly) and it recovers outward smoothly.
    /// </summary>
    private Matrix SolveOrbit(float yawRadians, Func<Vector3, Vector3, float, float>? cast,
        Func<Vector3, Vector3, float, float>? caveCast, float elapsed)
    {
        var right = new Vector3(-MathF.Sin(yawRadians), 0f, MathF.Cos(yawRadians));
        float lift = caveCast is null ? OrbitLift : Math.Clamp(
            caveCast(RenderHead, Vector3.Up, OrbitLift + OrbitSkin) - OrbitSkin, 0f, OrbitLift);
        Vector3 anchor = RenderHead + Vector3.Up * lift;
        float side = OnLadder ? 0f : shoulder;
        if ((cast is not null || caveCast is not null) && MathF.Abs(side) > 0.001f)
        {
            float reach = Cast(anchor, right * MathF.Sign(side), MathF.Abs(side) + OrbitSkin);
            side = MathF.Sign(side) * Math.Clamp(reach - OrbitSkin, 0f, MathF.Abs(side));
        }
        Vector3 pivot = anchor + right * side;
        Vector3 back = -Forward;
        float allowed = boomLength;
        if (cast is not null || caveCast is not null)
        {
            Vector3 up = Vector3.Cross(right, Forward);
            float nearest = boomLength + OrbitSkin;
            foreach (Vector3 offset in new[] { Vector3.Zero, right * OrbitProbe, -right * OrbitProbe, up * OrbitProbe, -up * OrbitProbe })
            {
                nearest = MathF.Min(nearest, Cast(pivot + offset, back, boomLength + OrbitSkin));
            }
            allowed = Math.Clamp(nearest - OrbitSkin, 0f, boomLength);
        }
        actualBoom = allowed < actualBoom ? allowed : actualBoom + (allowed - actualBoom) * MathF.Min(1f, elapsed * BoomRecoverRate);
        position = pivot + back * actualBoom;
        return Matrix.CreateLookAt(position, position + Forward, Vector3.Up);

        float Cast(Vector3 origin, Vector3 direction, float max)
        {
            float shipReach = cast?.Invoke(origin, direction, max) ?? max;
            return caveCast?.Invoke(origin, direction, shipReach) ?? shipReach;
        }
    }

    private Vector2 TrackSpeed(float elapsed)
    {
        Vector2 velocity = Vector2.Zero;
        if (lastHead is { } previous && elapsed > 0f)
        {
            velocity = new Vector2(Head.X - previous.X, Head.Z - previous.Z) / elapsed;
            speed += (velocity.Length() - speed) * MathF.Min(1f, elapsed * 10f);
        }
        lastHead = Head;
        return velocity;
    }

    private void SetView(CameraView value)
    {
        if (cameraView == value) { return; }
        cameraView = value;
        if (ThirdPerson) { bodyYaw.Reset(bodyYaw.Shown); }
        actualBoom = boomLength;
        // Re-applies the pitch limit of the new view.
        if (value == CameraView.First && furniture is { Bunk: not null } bunk) { SetLook(bunk.Yaw, 0f); }
        else { SetLook(yaw, pitch); }
        TestLog.Write($"Camera view set to {(value == CameraView.Third ? "third" : "first")} person.");
    }

    internal void StartSpectating(object target)
    {
        viewBeforeSpectating = cameraView;
        MoveHeld = false;
        FollowSpectatorTarget(target);
        SetView(CameraView.Third);
    }

    internal void FollowSpectatorTarget(object? target)
    {
        if (ReferenceEquals(SpectatorTarget, target)) { return; }
        SpectatorTarget = target;
        Suspend();
    }

    /// <param name="keepView">Keep the current first/third-person view instead of going back to the one used before spectating.</param>
    internal void StopSpectating(bool keepView = false)
    {
        if (viewBeforeSpectating is not { } previousView) { return; }
        viewBeforeSpectating = null;
        SpectatorTarget = null;
        viewToggleWasDown = true;
        Suspend();
        if (!keepView) { SetView(previousView); }
    }

    internal string Command(string[] words)
    {
        if (words is ["mouse"] or ["mouse", "lock"] or ["mouse", "free"])
        {
            if (words.Length == 2)
            {
                lockRequested = words[1] == "lock";
                if (!lockRequested) { ReleaseMouse(); }
            }
            return FormattableString.Invariant($"First-person mouse: {(mouseCaptured ? rawMouse.Active ? "captured (raw input)" : "captured (cursor fallback)" : "released")}. Capture requested: {lockRequested}. Sensitivity: {MouseSensitivity:0.###}. HUD needs pointer: {hasPose && HudNeedsPointer}. Typing: {Typing}.");
        }
        if (words is ["mouse", "sensitivity", var sensitivity])
        {
            if (!TryNumber(sensitivity, out float value) || value is < 0.001f or > 1f)
            {
                return "Use :3d mouse sensitivity <0.001 to 1 degrees per count>.";
            }
            mouseSensitivityOverride = value;
            return FormattableString.Invariant($"First-person mouse sensitivity: {MouseSensitivity:0.###}.");
        }
        if (words is ["pose"])
        {
            if (FixedYaw is not float fixedYaw) { return Describe(); }
            string pose = furniture is { } seated ? seated.Reclined ? "Lying down" : "Sitting" : bodyPose.ToString();
            Vector3 up = Vector3.Cross(Right, Forward);
            string lookLimit = ThirdPerson ? "" : FormattableString.Invariant($", look limited to ±{PoseLookYawDegrees:F0}°");
            return Describe() + FormattableString.Invariant(
                $" {pose} at Z {Head.Z:F2} m. Pose yaw {fixedYaw:F0}°{lookLimit}. Camera up ({up.X:F2}, {up.Y:F2}, {up.Z:F2}).");
        }
        if (words is ["turret", ..]) { return TurretCommand(words); }
        if (words is ["view"] or ["view", "first"] or ["view", "third"])
        {
            if (words.Length == 2) { SetView(words[1] == "third" ? CameraView.Third : CameraView.First); }
            return $"Camera view: {(ThirdPerson ? "third" : "first")} person. Toggle with F7.";
        }
        if (words is ["boom", var boomText])
        {
            if (!TryNumber(boomText, out float length)) { return FormattableString.Invariant($"Use :3d boom <{MinBoom} to {MaxBoom} metres>."); }
            boomLength = Math.Clamp(length, MinBoom, MaxBoom);
            return Describe();
        }
        if (words is ["shoulder", var shoulderText])
        {
            if (!TryNumber(shoulderText, out float side)) { return FormattableString.Invariant($"Use :3d shoulder <-{MaxShoulder} to {MaxShoulder} metres>; negative is the left shoulder."); }
            shoulder = Math.Clamp(side, -MaxShoulder, MaxShoulder);
            return Describe();
        }
        if (words is ["bodyturn", var limitText])
        {
            if (!TryNumber(limitText, out float limit) || limit is < 0f or > 180f) { return "Use :3d bodyturn <0 to 180 degrees>. In first person, 0 locks the body to the view."; }
            bodyYaw.LimitDegrees = limit;
            return Describe();
        }
        if (words is ["look", var yawText, var pitchText] &&
            TryNumber(yawText, out float heading) && TryNumber(pitchText, out float elevation))
        {
            if (!hasPose)
            {
                pendingLook = (heading, elevation);
                return "Queued the camera heading for the first valid pose.";
            }
            SetLook(heading, elevation);
            return Describe();
        }
        if (!hasPose) { return "No camera pose yet. Enable :3d camera while controlling a crew member."; }
        if (words is ["move", var dxText, var dyText] && TryNumber(dxText, out float dx) && TryNumber(dyText, out float dy))
        {
            // Test helper: moves the controlled character by (dx, dy) metres in the 2D world.
            AccessTools.Method(actor!.GetType(), "TeleportTo", [typeof(Vector2)])!
                .Invoke(actor, [worldHead + new Vector2(dx, dy) * displayUnitsPerMetre]);
            return FormattableString.Invariant($"Moved {characterName.GetValue(actor)} by ({dx:F1}, {dy:F1}) m.");
        }
        if (words is ["depth", var depthText] && TryNumber(depthText, out float offset))
        {
            depthVelocity = 0f;
            SetDepth(offset);
            return Describe();
        }
        return "Use :3d pose, look <yaw degrees> <pitch degrees>, depth <offset in metres>, move <dx> <dy metres>, view first|third, boom <metres>, shoulder <metres>, or bodyturn <degrees>.";
    }

    private string TurretCommand(string[] words)
    {
        switch (words)
        {
            case ["turret", "select"]:
            case ["turret", "select", _]:
                return SelectPeriscope(words.Length == 3 ? words[2] : "0");
            case ["turret"]:
                break;
            default:
                return "Use :3d turret or turret select [index].";
        }
        string source = StockTurretFrame() is not null ? "stock camera frame" : stockCamera is null ? "own frame, stock camera not found" : "own frame, stock camera not following a turret";
        string terrain = (turretTerrainLimit is float limit ? FormattableString.Invariant($"rock in front holds it to {limit:F1} m") : "no rock in the way") +
            (turretCentreHeld ? FormattableString.Invariant($", frame centre pulled {turretPull.Length():F1} m back towards the gun from ({turretFrame.X:F2}, {turretFrame.Y:F2})") : "");
        string settings = FormattableString.Invariant($"Stock height {turretHeight:F1} m, on screen {TurretVisibleHeight:F1} m (camera {TurretDistance:F1} m out of {TurretWantedDistance:F1} m; {terrain}; gap {RenderSettings.PeriscopeTerrainGap:P0}; {source}).");
        if (Turret is not { } turret)
        {
            string stock = actor is null || turrets is null ? "" :
                $" Selected: {selectedItem.GetValue(actor)?.ToString() ?? "nothing"}; {turrets.Describe(actor)}.";
            return $"Periscope view: off (select a periscope in ship view).{stock} {settings}";
        }
        Vector2 barrel = turret.Barrel;
        string cursor = TurretCursorWorld is { } world ? FormattableString.Invariant($"({world.X:F0}, {world.Y:F0}) DU") : "unavailable";
        return FormattableString.Invariant($"Periscope view: {turret.Name}. Pivot ({TurretPivot.X:F2}, {TurretPivot.Y:F2}) m; frame centre ({turretCentre.X:F2}, {turretCentre.Y:F2}) m. Cursor on the plane {cursor}. Barrel {MathHelper.ToDegrees(MathF.Atan2(barrel.Y, barrel.X)):F1}°. Stock arc {MathHelper.ToDegrees(turret.MinRotation):F0}° to {MathHelper.ToDegrees(turret.MaxRotation):F0}° clockwise. Ready: {turret.Ready}. {settings}");
    }

    /// <summary>
    /// Test helper: moves the controlled character to the periscope at this index (ordered along the ship) and selects it
    /// through the stock interaction, as the Select key would.
    /// </summary>
    private string SelectPeriscope(string indexText)
    {
        if (actor is null) { return "No controlled character."; }
        if (!int.TryParse(indexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) || index < 0)
        {
            return "Use :3d turret select [index from 0].";
        }
        Assembly assembly = actor.GetType().Assembly;
        Type item = assembly.GetType("Barotrauma.Item", throwOnError: true)!;
        var all = (System.Collections.IEnumerable)AccessTools.Field(item, "ItemList").GetValue(null)!;
        PropertyInfo prefab = AccessTools.Property(item, "Prefab"), world = AccessTools.Property(item, "WorldPosition");
        Type prefabType = prefab.PropertyType;
        PropertyInfo? identifierProperty = AccessTools.Property(prefabType, "Identifier");
        FieldInfo? identifierField = identifierProperty is null ? AccessTools.Field(prefabType, "Identifier") : null;
        var periscopes = new List<(object Item, Vector2 At, string Id)>();
        foreach (object entry in all)
        {
            object? itemPrefab = prefab.GetValue(entry);
            string id = itemPrefab is null ? "" :
                (identifierProperty?.GetValue(itemPrefab) ?? identifierField?.GetValue(itemPrefab))?.ToString() ?? "";
            // Wrecks carry their own periscopes; only the working kind can drive a turret.
            if (id.Equals("periscope", StringComparison.OrdinalIgnoreCase))
            {
                periscopes.Add((entry, (Vector2)world.GetValue(entry)!, id));
            }
        }
        if (periscopes.Count == 0) { return "No periscopes found."; }
        // A fixed order (along the ship), so an index names the same periscope every time.
        periscopes.Sort((a, b) => a.At.X != b.At.X ? a.At.X.CompareTo(b.At.X) : a.At.Y.CompareTo(b.At.Y));
        if (index >= periscopes.Count) { return $"Only {periscopes.Count} periscopes."; }
        var (target, at, name) = periscopes[index];
        Type character = assembly.GetType("Barotrauma.Character", throwOnError: true)!;
        AccessTools.Method(character, "TeleportTo", [typeof(Vector2)])!.Invoke(actor, [at]);
        bool selected = (bool)AccessTools.Method(item, "TryInteract", [character, typeof(bool), typeof(bool), typeof(bool)])!
            .Invoke(target, [actor, false, true, false])!;
        return FormattableString.Invariant($"Periscope {index} of {periscopes.Count} ({name}) at ({at.X:F0}, {at.Y:F0}) DU: {(selected ? "selected" : "not selected")}.");
    }

    internal Vector2 ProjectMovement(float forward, float strafe)
    {
        float heading = MathHelper.ToRadians(yaw);
        Vector2 movement = new(forward * MathF.Cos(heading) - strafe * MathF.Sin(heading),
            forward * MathF.Sin(heading) + strafe * MathF.Cos(heading));
        return movement.LengthSquared() > 1f ? Vector2.Normalize(movement) : movement;
    }

    internal void Strafe(float axis, float elapsed)
    {
        if (FixedBodyPose) { return; }
        depthVelocity = 0f;
        SetDepth(depthOffset + axis * StrafeMetresPerSecond * Math.Clamp(elapsed, 0f, 0.1f));
    }

    /// <summary>
    /// Swimming moves in depth at the stroke's depth speed (metres per second). The speed eases in and out, so the
    /// diver glides a little after letting go, like the stock 2D swim.
    /// </summary>
    internal void SwimDepth(float metresPerSecond, float elapsed)
    {
        if (FixedBodyPose) { return; }
        float step = Math.Clamp(elapsed, 0f, 0.1f);
        depthVelocity = MathHelper.Lerp(depthVelocity, metresPerSecond, 1f - MathF.Exp(-SwimDepthResponse * step));
        if (MathF.Abs(depthVelocity) < 0.005f && metresPerSecond == 0f) { depthVelocity = 0f; }
        SetDepth(depthOffset + depthVelocity * step);
    }

    /// <summary>Limits depth to the room inside a hull and the wider range in open water.</summary>
    private void SetDepth(float offset)
    {
        if (furniture?.Depth is not null) { return; }
        float exteriorHalfDepth = ShipInterior.HalfDepth + ExteriorDepthMargin;
        float clamped = outside
            ? Math.Clamp(offset, -exteriorHalfDepth - DefaultDepth, exteriorHalfDepth - DefaultDepth)
            : Math.Clamp(offset, -MaxDepthOffset, MaxDepthOffset);
        // Stopped by a limit: no glide carries into the wall.
        if (clamped != offset) { depthVelocity = 0f; }
        depthOffset = clamped;
    }

    internal void Suspend()
    {
        Ready = false;
        furniture = null;
        fallenYaw = null;
        ReleaseMouse();
    }

    internal void ChangeInterior()
    {
        Suspend();
        sceneAnchor = null;
        lastHead = null;
    }

    private void ReleaseMouse(bool restorePosition = true)
    {
        orbitZoom = default;
        if (!mouseCaptured) { return; }
        mouseCaptured = false;
        rawMouse.Stop();
        if (restorePosition && game.IsActive) { Mouse.SetPosition(cursorX, cursorY); }
    }

    private string Describe() => !hasPose
        ? "Camera has no valid controlled head."
        : FormattableString.Invariant($"Camera: {characterName.GetValue(actor)}; head world ({worldHead.X:F1}, {worldHead.Y:F1}) DU; scene ({position.X:F2}, {position.Y:F2}, {position.Z:F2}) m; yaw {yaw:F1}°; pitch {pitch:F1}°; swim roll {MathHelper.ToDegrees(swimRoll):F1}°; visual depth offset {depthOffset:F2} m ({(outside ? "outside" : "inside")}, depth speed {depthVelocity:F2} m/s); view {(ThirdPerson ? "third" : "first")} person; body yaw {(MathHelper.ToDegrees(bodyYaw.Shown) + 360f) % 360f:F1}° ({(ThirdPerson ? "" : FormattableString.Invariant($"cone ±{FirstPersonTurnLimit:F0}°, "))}{(MoveHeld || speed > StandingSpeed ? "moving" : "standing")}); boom {actualBoom:F2} of {boomLength:F2} m; shoulder {shoulder:F2} m.");

    private void UpdateMouseLook(float elapsed)
    {
        if (!InputAvailable || HudNeedsPointer)
        {
            // Leave the pointer at the center, where menus and device interfaces open.
            ReleaseMouse(restorePosition: false);
            return;
        }
        ApplyStickLook(elapsed);
        if (!lockRequested)
        {
            ReleaseMouse();
            return;
        }

        MouseState mouse = Mouse.GetState();
        Rectangle bounds = game.Window.ClientBounds;
        int x = bounds.Width / 2;
        int y = bounds.Height / 2;
        if (x <= 0 || y <= 0)
        {
            ReleaseMouse(restorePosition: false);
            return;
        }
        if (!mouseCaptured)
        {
            cursorX = Math.Clamp(mouse.X, 0, bounds.Width - 1);
            cursorY = Math.Clamp(mouse.Y, 0, bounds.Height - 1);
            mouseCaptured = true;
            // On the SDL platform, Handle is the SDL_Window pointer; Win32 subclassing needs the HWND.
            if (!rawMouse.Start(game.Window.Hwnd))
            {
                TestLog.Write("Raw mouse motion unavailable. Using the cursor fallback for first-person look.");
            }
        }
        else if (rawMouse.Active)
        {
            Vector2 movement = rawMouse.Consume();
            ApplyMouseMotion(movement.X, movement.Y);
        }
        else if (x == centerX && y == centerY)
        {
            ApplyMouseMotion(mouse.X - cursorAfterWarp.X, mouse.Y - cursorAfterWarp.Y);
        }
        float zoom = orbitZoom.Read(mouse.ScrollWheelValue);
        if (cameraView == CameraView.Third)
        {
            boomLength = Math.Clamp(boomLength - zoom * BoomStep, MinBoom, MaxBoom);
        }
        centerX = x;
        centerY = y;
        Mouse.SetPosition(x, y);
        if (!rawMouse.Active) { cursorAfterWarp = Mouse.GetState().Position; }
        // The stock GUI reads and resets this flag each frame.
        hideCursor.SetValue(null, true);
    }

    /// <summary>Right stick look. A squared response keeps small deflections precise; the Aim trigger halves the rate.</summary>
    private void ApplyStickLook(float elapsed)
    {
        Vector2 stick = GamepadInput.Look;
        if (stick == Vector2.Zero || elapsed <= 0f) { return; }
        float rate = GamepadInput.LookDegreesPerSecond * stick.Length() * elapsed *
            (GamepadInput.Down(Buttons.LeftTrigger) ? GamepadInput.AimLookScale : 1f);
        float vertical = GamepadInput.InvertY ? -stick.Y : stick.Y;
        Look(stick.X * rate, vertical * rate * GamepadInput.PitchScale);
    }

    private void ApplyMouseMotion(float horizontal, float vertical)
    {
        if (horizontal == 0f && vertical == 0f) { return; }
        float sensitivity = MouseSensitivity;
        Look(horizontal * sensitivity, -vertical * sensitivity);
    }

    private void Look(float rightDegrees, float upDegrees)
    {
        SetLook(yaw + rightDegrees, pitch + upDegrees);
    }

    private void SetLook(float heading, float elevation)
    {
        if (!ThirdPerson && FixedYaw is float fixedYaw)
        {
            float relative = (heading - fixedYaw) % 360f;
            if (relative > 180f) { relative -= 360f; }
            else if (relative < -180f) { relative += 360f; }
            heading = fixedYaw + Math.Clamp(relative, -PoseLookYawDegrees, PoseLookYawDegrees);
        }
        yaw = ((heading % 360f) + 360f) % 360f;
        float limit = cameraView == CameraView.Third ? OrbitMaxPitchDegrees : MaxPitchDegrees;
        pitch = Math.Clamp(elevation, -limit, limit);
    }

    private static bool TryNumber(string value, out float number) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && float.IsFinite(number);
}
