using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma3D.VisualConstraints;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>Local player in a camera view, passed to <see cref="EntitySprites"/> each frame.</summary>
/// <param name="Head">Head limb centre at the camera's visual depth.</param>
/// <param name="Yaw">Visual body yaw (see <see cref="BodyYaw"/>).</param>
/// <param name="HideHead">The local player's head is hidden in first person.</param>
/// <param name="Eye">Camera position.</param>
/// <param name="Forward">View direction.</param>
/// <param name="Right">Level right-hand direction of the view.</param>
/// <param name="HeadYaw">Head turn from the body towards the view (radians, camera convention), within the look clamp.</param>
/// <param name="HeadPitch">View elevation the head follows (radians); null keeps vanilla's head (see <see cref="HeadLook"/>).</param>
internal readonly record struct PlayerViewState(object Actor, Vector3 Head, float Yaw, bool HideHead, Vector3 Eye,
    Vector3 Forward, Vector3 Right, bool FixedFurniture, bool FixedBodyPose, float LadderCenterOffset,
    FirstPersonCamera.BunkPlacement? Bunk, float SwimElevation = 0f, float SwimBlend = 0f,
    float SwimPitchAdjustment = 0f, Vector3 SwimBodyOffset = default, float HeadYaw = 0f, float? HeadPitch = null);

/// <summary>
/// Held items of modelled humans: each becomes a solid <see cref="ItemMesh"/>, posed by a hold profile, and the
/// hands reach for its handles with arm IK (<see cref="CharacterModels"/>). The game still aims and fires in 2D.
/// <list type="bullet">
/// <item>Other characters: the item keeps the game's own 2D placement (hold and aim positions, angles, melee
/// swings), lifted into 3D on the holding hand's side.</item>
/// <item>The local player with First-Person IK enabled: a view model in front of the camera (in third person, in
/// front of the head), with sway, walking bob, recoil, aiming down the sights, melee swings, strumming and
/// bringing consumables to the mouth.</item>
/// <item>The local player with First-Person IK disabled: the arms keep the live ragdoll pose and the item follows
/// the game's placement.</item>
/// </list>
/// </summary>
internal sealed partial class EntitySprites
{
    internal enum HoldKind { Generic, Pistol, Rifle, Tool, Flashlight, Melee, Scooter, Instrument, Consumable, Crate }

    /// <summary>
    /// Crate carry handles as fractions of the mesh bounds: the grip bar on each short end
    /// (<c>ModFiles/Models/Items/crates/build_crates.py</c> reports 0.97-0.99 across and 0.53 up for every crate).
    /// </summary>
    private const float CrateGripAcross = 0.975f, CrateGripUp = 0.53f;
    /// <summary>Gap between the chest and the near face of a carried crate.</summary>
    private const float CrateChestGap = 0.05f;

    private sealed class HoldInfo
    {
        internal HoldKind Kind;
        internal bool TwoHanded;
        /// <summary>Muzzle or nozzle, unscaled pixels from the origin, +Y up.</summary>
        internal Vector2? Barrel;
        /// <summary>The game scales <see cref="Barrel"/> by the item's scale (ranged weapons), or not (repair tools).</summary>
        internal bool BarrelScaled;
        internal object? Holdable, Ranged, Melee;
        internal string Id = "";
    }

    private sealed class HoldState
    {
        internal float ReloadTimer, Recoil, Aim, Use, Strum, Swing = 1f;
        internal bool WasHitting;
        internal long Seen;
        internal ItemPoseProfile.Playback Clip;
        internal ItemMotionProfile? Motion;
        internal object? Holder;
        internal double MotionAge;
    }

    /// <summary>A view-model placement: grip offset from the eye (right, up, forward) and a pitch in degrees.</summary>
    private readonly record struct Hold(Vector3 Offset, float Pitch);

    private const float CompactToolScale = 0.5f;
    /// <summary>Third person: the view model sits in front of the head instead of the eye, a little further out.</summary>
    private const float ThirdPersonReach = ClassicPoseMath.ThirdPersonReach;

    private HeldBindings? heldBindings;
    private string? heldFailure;
    private readonly ConditionalWeakTable<object, HoldInfo> holdInfo = new();
    private readonly Dictionary<object, HoldState> holdStates = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, (Vector3 Lens, Vector3 Forward)> posedLights = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, MuzzleFrame> posedMuzzles = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<object> posedItems = new(ReferenceEqualityComparer.Instance);
    /// <summary>Where the (first) hand grips each posed held item this frame, in scene metres; a laid wire hangs from it.</summary>
    private readonly Dictionary<object, Vector3> posedGrips = new(ReferenceEqualityComparer.Instance);
    private readonly List<string> heldReport = [];
    private long holdFrame;
    private Vector3 swayForward = Vector3.UnitX;
    private Vector3? lastViewHead;
    private object? lastViewActor;
    private long lastViewFrame;
    private float viewSpeed, bobPhase;

    /// <summary>Held items as posed 3D meshes with arm IK (<c>:3d hold on|off</c>); camera-facing sprites otherwise.</summary>
    internal bool HeldEnabled { get; set; } = true;

    /// <summary>Test helpers (<c>:3d hold aim|use on|off</c>, <c>hold fire</c>, <c>hold swing</c>): pose as if aiming or using, or kick once.</summary>
    private bool testAim, testUse, testFire, testSwing, testGamePose;

    internal string HoldCommand(string[] words)
    {
        switch (words)
        {
            case ["hold"]: break;
            case ["hold", "on" or "off"]:
                HeldEnabled = words[1] == "on";
                break;
            case ["hold", "aim", "on" or "off"]:
                testAim = words[2] == "on";
                break;
            case ["hold", "use", "on" or "off"]:
                testUse = words[2] == "on";
                break;
            case ["hold", "game", "on" or "off"]:
                testGamePose = words[2] == "on";
                break;
            case ["hold", "fire"]:
                testFire = true;
                break;
            case ["hold", "swing"]:
                testSwing = true;
                break;
            default:
                return "Use :3d hold, hold on|off, or the test helpers hold aim on|off, hold use on|off, hold game on|off (pose the player like other characters), hold fire, hold swing.";
        }
        return DescribeHeld() + (testAim || testUse || testGamePose
            ? $" Test: aim {(testAim ? "on" : "off")}, use {(testUse ? "on" : "off")}, game pose {(testGamePose ? "on" : "off")}." : "");
    }

    /// <summary>The local player held something posed in the last frame (the body then follows the view closely).</summary>
    internal bool LocalHolding { get; private set; }

    /// <summary>Lens (muzzle) and pointing direction of a held item in the last drawn frame, for its 3D light.</summary>
    internal (Vector3 Lens, Vector3 Forward)? PosedLight(object item) =>
        posedLights.TryGetValue(item, out var light) ? light : null;

    /// <summary>
    /// How a modelled character's 2D ragdoll was placed in 3D in the last drawn frame: the scene transform of its pose
    /// (body yaw, swim tilt, ladder or seat turn) and its depth. A point (x, y) of the character in submarine-local
    /// metres lands at Transform((x, y, Depth), Turn), as its limbs do.
    /// </summary>
    internal (Matrix Turn, float Depth)? PosedBody(object character) =>
        posedBodies.TryGetValue(character, out var body) ? body : null;

    private readonly Dictionary<object, (Matrix Turn, float Depth)> posedBodies = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The scene turn about the vertical through the head given to a head limb in the last drawn frame, when its player's
    /// head follows their look side to side (<see cref="RenderSettings.HeadFollowsLook"/>); null otherwise. Applied after
    /// the body's own turn (<see cref="PosedBody"/>).
    /// </summary>
    internal Matrix? HeadTurn(object limb) => headTurns.TryGetValue(limb, out Matrix turn) ? turn : null;

    private readonly Dictionary<object, Matrix> headTurns = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The game's 2D muzzle of each posed held item with a barrel (guns, welders, cutters) this frame, and how a
    /// point in the plane near it maps onto the posed 3D item: particles fired from it are placed with this.
    /// </summary>
    internal IReadOnlyDictionary<object, MuzzleFrame> Muzzles => posedMuzzles;

    internal string DescribeHeld() => heldFailure is not null ? $"Held items disabled after an error: {heldFailure}"
        : !HeldEnabled ? "Held items use camera-facing sprites (:3d hold on to pose them in 3D)."
        : heldReport.Count == 0 ? "No posed held items in range."
        : "Posed held items: " + string.Join("; ", heldReport);

    private sealed class HeldBindings
    {
        internal readonly Func<object?, IEnumerable> Components, AllowedSlots;
        internal readonly Func<object?, string> Tags;
        internal readonly Func<object?, object?> Inventory;
        internal readonly MethodInfo InLimbSlot, KeyDown;
        internal readonly object RightHand, LeftHand, AimKey, UseKey, ShootKey;
        internal readonly int RightFlag, LeftFlag;
        internal readonly Type Holdable, Ranged, Melee, Repair, Propulsion, Light;
        internal readonly Func<object?, Vector2> Handle1, Handle2;
        internal readonly FieldInfo? SecondHandle;
        internal readonly Func<object?, float> ReloadTimer;
        internal readonly Func<object?, string> RangedBarrel;
        internal readonly Func<object?, Vector2> RepairBarrel;
        internal readonly Func<object?, bool> Hitting, Aiming, AimingMelee;

        internal HeldBindings(Assembly game)
        {
            Type Get(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
            Type item = Get("Item"), character = Get("Character"), slot = Get("InvSlotType"), input = Get("InputType");
            Type inventory = Get("CharacterInventory");
            Type anim = AccessTools.Field(character, "AnimController").FieldType;
            Components = Bind<IEnumerable>(item, "Components");
            AllowedSlots = Bind<IEnumerable>(item, "AllowedSlots");
            Tags = Bind<string>(item, "Tags");
            Inventory = Bind<object?>(character, "Inventory");
            InLimbSlot = AccessTools.Method(inventory, "IsInLimbSlot", [item, slot]) ?? throw new MissingMethodException("CharacterInventory.IsInLimbSlot");
            KeyDown = AccessTools.Method(character, "IsKeyDown", [input]) ?? throw new MissingMethodException("Character.IsKeyDown");
            RightHand = Enum.Parse(slot, "RightHand");
            LeftHand = Enum.Parse(slot, "LeftHand");
            RightFlag = Convert.ToInt32(RightHand);
            LeftFlag = Convert.ToInt32(LeftHand);
            AimKey = Enum.Parse(input, "Aim");
            UseKey = Enum.Parse(input, "Use");
            ShootKey = Enum.Parse(input, "Shoot");
            Holdable = Get("Items.Components.Holdable");
            Ranged = Get("Items.Components.RangedWeapon");
            Melee = Get("Items.Components.MeleeWeapon");
            Repair = Get("Items.Components.RepairTool");
            Propulsion = Get("Items.Components.Propulsion");
            Light = Get("Items.Components.LightComponent");
            Handle1 = Bind<Vector2>(Holdable, "Handle1");
            Handle2 = Bind<Vector2>(Holdable, "Handle2");
            SecondHandle = AccessTools.Field(Holdable, "secondHandlePosDefined");
            ReloadTimer = Bind<float>(Ranged, "ReloadTimer");
            RangedBarrel = Bind<string>(Ranged, "BarrelPos");
            RepairBarrel = Bind<Vector2>(Repair, "BarrelPos");
            Hitting = Bind<bool>(Melee, "Hitting");
            Aiming = Bind<bool>(anim, "IsAiming");
            AimingMelee = Bind<bool>(anim, "IsAimingMelee");
        }

        internal bool InSlot(object character, object item, object slot) =>
            Inventory(character) is { } inventory && (bool)InLimbSlot.Invoke(inventory, [item, slot])!;

        internal bool Key(object character, object key) => (bool)KeyDown.Invoke(character, [key])!;
    }

    private HoldInfo InfoOf(object item, object prefab)
    {
        if (holdInfo.TryGetValue(item, out HoldInfo? info)) { return info; }
        HeldBindings b = heldBindings!;
        info = new HoldInfo { Id = prefabId(prefab).ToString() ?? "" };
        bool ranged = false, melee = false, repair = false, propulsion = false, light = false;
        foreach (object component in b.Components(item))
        {
            Type type = component.GetType();
            if (b.Holdable.IsAssignableFrom(type) && info.Holdable is null)
            {
                info.Holdable = component;
            }
            if (b.Ranged.IsAssignableFrom(type))
            {
                ranged = true;
                info.Ranged = component;
                if (info.Barrel is null && ParseVector(b.RangedBarrel(component)) is Vector2 barrel)
                {
                    info.Barrel = barrel;
                    info.BarrelScaled = true;
                }
            }
            if (b.Melee.IsAssignableFrom(type))
            {
                melee = true;
                info.Melee = component;
            }
            if (b.Repair.IsAssignableFrom(type))
            {
                repair = true;
                info.Barrel ??= b.RepairBarrel(component);
            }
            propulsion |= b.Propulsion.IsAssignableFrom(type);
            light |= b.Light.IsAssignableFrom(type);
        }
        foreach (object slot in b.AllowedSlots(item))
        {
            int flags = Convert.ToInt32(slot);
            if ((flags & b.RightFlag) != 0 && (flags & b.LeftFlag) != 0) { info.TwoHanded = true; }
        }
        string tags = (b.Tags(item) ?? "").ToLowerInvariant();
        info.Kind = propulsion ? HoldKind.Scooter
            // Two-handed crates (tag "crate") are carried by the handles on their short ends.
            : info.TwoHanded && tags.Split(',').Any(tag => tag.Trim() == "crate") ? HoldKind.Crate
            : tags.Contains("instrument") ? HoldKind.Instrument
            : ranged ? info.TwoHanded ? HoldKind.Rifle : HoldKind.Pistol
            // Medical items have a melee component (hitting someone treats them), so tags come before it.
            : tags.Contains("medical") || tags.Contains("chem") || tags.Contains("food") || tags.Contains("drink") ||
              tags.Contains("syringe") || tags.Contains("pill") ? HoldKind.Consumable
            : repair ? HoldKind.Tool
            : melee ? HoldKind.Melee
            : light ? HoldKind.Flashlight
            : HoldKind.Generic;
        holdInfo.Add(item, info);
        return info;
    }

    private static Vector2? ParseVector(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) { return null; }
        string[] parts = text.Split(',');
        return parts.Length == 2 &&
            float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
            float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)
            ? new Vector2(x, y) : null;
    }

    private void BeginHeldFrame()
    {
        posedLights.Clear();
        posedBodies.Clear();
        headTurns.Clear();
        posedMuzzles.Clear();
        posedItems.Clear();
        posedGrips.Clear();
        heldReport.Clear();
        LocalHolding = false;
        holdFrame++;
        if (holdStates.Count > 64)
        {
            foreach (object stale in holdStates.Where(pair => holdFrame - pair.Value.Seen > 300).Select(pair => pair.Key).ToList())
            {
                holdStates.Remove(stale);
            }
        }
    }

    private object? VisibleHeldBody(object item) =>
        !entityRemoved(item) && itemVisible(item) && itemBody(item) is { } body && bodyEnabled(body) ? body : null;

    private ItemMesh? HeldMesh(object item, string id)
    {
        if (itemSprite(item) is not { } sprite || Sprite(sprite) is not RoomSprite art) { return null; }
        return GearMesh(id, art, spriteOrigin(sprite), itemScale(item) / displayUnits);
    }

    /// <summary>Applies <see cref="RenderSettings.HeldItemThickness"/> to an item extruded about its sprite's plane.</summary>
    private static Matrix Thicken(ItemMesh mesh, Matrix world) => mesh.Source == ItemMesh.MeshSource.Glb
        ? world : Matrix.CreateScale(1f, 1f, RenderSettings.HeldItemThickness) * world;

    private ItemMesh? GearMesh(string id, RoomSprite art, Vector2 origin, float metresPerPixel) =>
        itemModels?.Get(id, art.Texture, art.Source, origin, metresPerPixel)
        ?? ItemMesh.Get(art.Texture, art.Source, origin, metresPerPixel);

    /// <summary>
    /// Poses the held items of one modelled human into <see cref="request"/> (hand targets and item meshes).
    /// Items that could not be meshed are left for the sprite path; posed ones are added to <see cref="posedItems"/>.
    /// </summary>
    private void PoseHeld(object character, bool isPlayer, Vector2 centre, Func<Vector2, Vector2> local, float step)
    {
        if (!HeldEnabled || heldFailure is not null || models is null) { return; }
        try
        {
            heldBindings ??= new HeldBindings(gameAssembly);
            PoseHeldItems(character, isPlayer, centre, local, step);
        }
        catch (Exception error)
        {
            heldFailure = error.GetBaseException().Message;
            Array.Clear(request.Hands);
            request.HeldItems.Clear();
            request.ForegroundArms = false;
            posedItems.Clear();
            TestLog.Write($"Posed held items disabled after an error; held items fall back to sprites. {error}");
        }
    }

    private void PoseHeldItems(object character, bool isPlayer, Vector2 centre, Func<Vector2, Vector2> local, float step)
    {
        HeldBindings b = heldBindings!;
        object? animation = controller(character);
        bool climbing = animation is not null && isClimbing(animation);
        bool aiming = animation is not null && (b.Aiming(animation) || b.AimingMelee(animation));
        bool aimKey = b.Key(character, b.AimKey) || isPlayer && testAim;
        bool using_ = b.Key(character, b.UseKey) || b.Key(character, b.ShootKey) || isPlayer && testUse;
        request.Aiming = aiming || aimKey;
        request.Using = using_;
        PlayerViewState? view = isPlayer ? PlayerView : null;
        bool usePhysicsPose = isPlayer && !RenderSettings.FirstPersonIk;
        bool procedural = view is { FixedBodyPose: false } && !climbing && !testGamePose && !usePhysicsPose;
        bool firstPerson = procedural && view!.Value.HideHead;
        float k = models!.ScaleOf(request);
        Matrix turn = request.Turn;
        float facing = request.Limbs[0].Valid && request.Limbs[0].Dir < 0f ? -1f : 1f;
        Vector3 bodyForward = CharacterModels.SafeNormal(Vector3.TransformNormal(new Vector3(facing, 0f, 0f), turn), Vector3.UnitX);
        Vector3 bodyRight = CharacterModels.SafeNormal(Vector3.TransformNormal(new Vector3(0f, 0f, facing), turn), Vector3.UnitZ);

        // View-model frame: the eye (or the head in third person), a lagging view direction, and walking bob.
        Vector3 eye = Vector3.Zero, forward = bodyForward, right = bodyRight, up = Vector3.Up, bob = Vector3.Zero;
        if (procedural)
        {
            PlayerViewState v = view!.Value;
            eye = v.HideHead ? v.Eye : v.Head;
            if (lastViewFrame == holdFrame - 1 && ReferenceEquals(lastViewActor, character) &&
                lastViewHead is { } previous && step > 0f)
            {
                float planar = new Vector2(v.Head.X - previous.X, v.Head.Z - previous.Z).Length() / step;
                viewSpeed += (MathF.Min(planar, 6f) - viewSpeed) * MathF.Min(1f, step * 8f);
            }
            else
            {
                viewSpeed = 0f;
                bobPhase = 0f;
                swayForward = v.Forward;
            }
            lastViewHead = v.Head;
            lastViewActor = character;
            lastViewFrame = holdFrame;
            swayForward = CharacterModels.SafeNormal(Vector3.Lerp(swayForward, v.Forward, 1f - MathF.Exp(-22f * step)), v.Forward);
            if (Vector3.Dot(swayForward, v.Forward) < 0.8f) { swayForward = v.Forward; }
            // In third person, idle gear stays with the body. Active aim and use follow the view ray.
            if (firstPerson || aiming || aimKey || using_)
            {
                forward = firstPerson ? swayForward : v.Forward;
                right = CharacterModels.SafeNormal(v.Right - forward * Vector3.Dot(v.Right, forward), v.Right);
            }
            up = Vector3.Cross(right, forward);
            if (v.HideHead)
            {
                request.ForegroundShoulders = (v.Head, v.Right);
                float stride = Math.Clamp(viewSpeed / 1.8f, 0f, 1f);
                bobPhase = (bobPhase + step * (4f + 3f * stride) * MathF.Min(viewSpeed, 3f) * 0.8f) % MathF.Tau;
                bob = right * (MathF.Sin(bobPhase) * 0.004f * stride) + up * (MathF.Sin(2 * bobPhase) * 0.0025f * stride);
            }
        }

        bool[] handUsed = new bool[2];
        var heldList = new List<object>();
        foreach (object item in held(character)) { heldList.Add(item); }
        foreach (object item in heldList)
        {
            if (VisibleHeldBody(item) is not { } body || itemPrefab(item) is not { } prefab) { continue; }
            Vector2 loc = local(bodyDraw(body));
            if (Vector2.DistanceSquared(loc, centre) > 5f) { continue; }
            if (HeldMesh(item, prefabId(prefab).ToString() ?? "") is not { } mesh) { continue; }
            HoldInfo info = InfoOf(item, prefab);
            float metresPerPixel = itemScale(item) / displayUnits;
            float visualScale = info.Id is "plasmacutter" or "weldingtool" ? CompactToolScale : 1f;
            if (!holdStates.TryGetValue(item, out HoldState? state)) { holdStates[item] = state = new HoldState(); }
            ItemMotionProfile? motion = ModelSources.ItemMotion(info.Id);
            if (state.Seen < holdFrame - 1 || !ReferenceEquals(state.Holder, character))
            {
                state.Clip = default;
                state.MotionAge = 0;
            }
            else if (!ReferenceEquals(state.Motion, motion)) { state.MotionAge = 0; }
            else if (state.Seen != holdFrame && motion is not null) { state.MotionAge += step; }
            state.Motion = motion;
            state.Holder = character;
            state.Seen = holdFrame;

            bool inRight = b.InSlot(character, item, b.RightHand), inLeft = b.InSlot(character, item, b.LeftHand);
            if (!inRight && !inLeft) { inRight = true; }
            bool bothHands = inRight && inLeft;
            // One-handed in the left hand only: mirror the view model to the left.
            float side = !inRight && inLeft ? -1f : 1f;
            float dir = bodyDir(body) < 0f ? -1f : 1f;
            Vector2 handle1 = Vector2.Zero, handle2 = Vector2.Zero;
            if (info.Holdable is { } holdable)
            {
                handle1 = b.Handle1(holdable);
                handle2 = b.SecondHandle?.GetValue(holdable) is true ? b.Handle2(holdable) : handle1;
                // The game mirrors the live handles with body.Dir. Mesh coordinates always face +X.
                handle1.X *= dir;
                handle2.X *= dir;
            }
            Vector3 grip1 = new(handle1 * metresPerPixel, 0f), grip2 = new(handle2 * metresPerPixel, 0f);
            bool crate = !usePhysicsPose && info.Kind == HoldKind.Crate && bothHands;
            if (crate)
            {
                // The game's handles sit on the 2D sprite's face; the model's are on its short ends.
                // The right hand takes the +X end, which the pose turns to the carrier's right.
                float gripY = MathHelper.Lerp(mesh.Min.Y, mesh.Max.Y, CrateGripUp), gripZ = (mesh.Min.Z + mesh.Max.Z) / 2;
                grip1 = new Vector3(MathHelper.Lerp(mesh.Min.X, mesh.Max.X, CrateGripAcross), gripY, gripZ);
                grip2 = new Vector3(MathHelper.Lerp(mesh.Max.X, mesh.Min.X, CrateGripAcross), gripY, gripZ);
            }

            // Recoil from a reload timer that just restarted, melee swing from the hit flag.
            if (info.Ranged is { } ranged)
            {
                float timer = b.ReloadTimer(ranged);
                if (timer > state.ReloadTimer + 0.01f) { state.Recoil = 1f; }
                state.ReloadTimer = timer;
            }
            if (isPlayer && testFire) { state.Recoil = 1f; }
            if (isPlayer && testSwing) { state.Swing = 0f; }
            state.Recoil *= MathF.Exp(-11f * step);
            if (info.Melee is { } melee)
            {
                bool hitting = b.Hitting(melee);
                if (hitting && !state.WasHitting) { state.Swing = 0f; }
                state.WasHitting = hitting;
            }
            state.Swing = MathF.Min(1f, state.Swing + step / 0.38f);
            state.Aim += ((aiming || aimKey ? 1f : 0f) - state.Aim) * MathF.Min(1f, step * 14f);
            bool usingThis = using_ && info.Kind is HoldKind.Consumable or HoldKind.Instrument;
            state.Use += ((usingThis ? 1f : 0f) - state.Use) * MathF.Min(1f, step * 8f);
            if (usingThis) { state.Strum += step; }

            Matrix world;
            Vector3 itemForward, itemUp, itemRight;
            string mode;
            Matrix? tracked = isPlayer && VrIntegration.Active ? (inRight ? VrIntegration.State.RightHand : VrIntegration.State.LeftHand) : null;
            // Authored item pose: palm targets in sprite space (scaled from the authoring scale) or, for GLB models,
            // in model space fitted the same way as the mesh.
            ItemPoseProfile? pose = !crate && tracked is null && !climbing && !usePhysicsPose ? ModelSources.ItemPose(info.Id) : null;
            Vector3 poseScale = Vector3.One, poseShift = Vector3.Zero;
            if (pose is not null)
            {
                if (mesh.Source == ItemMesh.MeshSource.Glb)
                {
                    poseScale = mesh.FitScale;
                    poseShift = mesh.FitOffset;
                }
                else
                {
                    float size = pose.ReferenceScale is { } reference ? itemScale(item) / reference : 1f;
                    if (float.IsFinite(size) && size > 0f && size <= 100f) { poseScale = new Vector3(size); }
                    else { pose = null; }
                }
            }
            float clipOffset = 0f;
            bool acceptedUse = false, instrumentPlaying = false;
            if (pose?.HasClip == true)
            {
                if (ItemUseObservation.Available)
                {
                    var observed = ItemUseObservation.Read(item, character);
                    acceptedUse = observed.Accepted;
                    instrumentPlaying = observed.Sustained && (!isPlayer || b.Key(character, b.AimKey) && b.Key(character, b.ShootKey));
                }
                clipOffset = pose.Advance(ref state.Clip, instrumentPlaying || isPlayer && testUse, step) * poseScale.Y;
            }
            else { state.Clip = default; }
            if (tracked is { } gripPose && !usePhysicsPose)
            {
                itemForward = gripPose.Forward;
                itemUp = gripPose.Up;
                itemRight = gripPose.Right;
                world = Matrix.CreateScale(visualScale) * Pose(itemForward, itemUp, itemRight, gripPose.Translation);
                world.Translation -= Vector3.TransformNormal(inRight ? grip1 : grip2, world);
                mode = "VR grip";
            }
            else if (crate && !procedural)
            {
                // Carried in front of the chest at the game's height, long side across the body.
                Vector3 chest = Vector3.Transform(new Vector3(centre, request.Depth), turn);
                Vector3 held2D = Vector3.Transform(new Vector3(loc, request.Depth), turn);
                (world, itemForward, itemUp, itemRight) = CratePose(mesh, chest + Vector3.Up * (held2D.Y - chest.Y), bodyForward, bodyRight);
                mode = climbing ? "carried (climbing)" : "carried";
            }
            else if (procedural)
            {
                // Something else in the other hand (dual-wielded revolvers): aiming must not pull both onto one sight line.
                bool paired = !bothHands && HoldsOther(heldList, item, character, inRight ? 0 : 1);
                (world, itemForward, itemUp, itemRight) = ViewModel(info, state, mesh, grip1, grip2, eye + bob, forward, right, up,
                    side, firstPerson, bothHands, paired, visualScale, pose?.HoldOffset(firstPerson) ?? default);
                mode = (firstPerson ? "view model" : "third person") + (paired ? " (paired)" : "");
            }
            else
            {
                // The game's own placement, on the holding hand's side.
                float rotation = bodyRotation(body);
                itemForward = CharacterModels.SafeNormal(Vector3.TransformNormal(new Vector3(dir * MathF.Cos(rotation), dir * MathF.Sin(rotation), 0f), turn), bodyForward);
                itemUp = CharacterModels.SafeNormal(Vector3.TransformNormal(new Vector3(-MathF.Sin(rotation), MathF.Cos(rotation), 0f), turn), Vector3.Up);
                itemRight = Vector3.Cross(itemForward, itemUp);
                float offset = (bothHands ? 0.07f : inLeft && !inRight ? -0.17f : 0.17f) * k;
                Vector3 origin = Vector3.Transform(new Vector3(loc, request.Depth), turn) + bodyRight * offset;
                Vector3 primary = inRight ? grip1 : grip2;
                origin += (itemForward * primary.X + itemUp * primary.Y) * (1f - visualScale);
                world = Matrix.CreateScale(visualScale) * Pose(itemForward, itemUp, itemRight, origin);
                mode = climbing ? "2D (climbing)" : "2D";
            }

            ItemMotionPose? editedPlacement = tracked is null
                ? motion?.Sample(firstPerson ? ItemMotionView.FirstPerson : ItemMotionView.FullBody, state.MotionAge) : null;
            var behavior = tracked is null ? BehaviorPoses(item) : null;
            if (editedPlacement.HasValue || behavior?.ContainsKey("item") == true)
            {
                if (editedPlacement is { } authoredPlacement) { world = authoredPlacement.Apply(world.Numerics()).Xna(); }
                world = BehaviorWorld(behavior, "item", world);
                itemForward = CharacterModels.SafeNormal(new Vector3(world.M11, world.M12, world.M13), itemForward);
                itemUp = CharacterModels.SafeNormal(new Vector3(world.M21, world.M22, world.M23), itemUp);
                itemRight = CharacterModels.SafeNormal(new Vector3(world.M31, world.M32, world.M33), itemRight);
            }

            // Hands onto the handles: the right (main) hand on handle 1, the left on handle 2.
            ItemMesh.FittedGrip? authoredLeft = null, authoredRight = null;
            if (tracked is null && !climbing && !usePhysicsPose)
            {
                request.ReportPalms |= isPlayer && crate;
                Vector3 fingers = CharacterModels.SafeNormal(itemForward * 0.85f - itemUp * 0.25f, itemForward);
                void Grip(int hand, Vector3 point, bool authored = true)
                {
                    void ApplyGoal(string? id, ref Vector3 at, ref Vector3 fingersLocal, ref Vector3 palmLocal)
                    {
                        if (behavior == null) { return; }
                        Matrix frame = BehaviorWorld(behavior, "attachment:" + id, Matrix.CreateTranslation(at));
                        frame = BehaviorWorld(behavior, hand == 0 ? "constraint:arm_l" : "constraint:arm_r", frame);
                        at = frame.Translation;
                        fingersLocal = Vector3.TransformNormal(fingersLocal, frame);
                        palmLocal = Vector3.TransformNormal(palmLocal, frame);
                    }
                    float outward = hand == 1 ? 1f : -1f;
                    Vector3 pole = ClassicPoseMath.ArmPole(up.Numerics(), right.Numerics(), forward.Numerics(), outward).Xna();
                    if (crate)
                    {
                        // Over the top of the end handle, fingers curling down and in around the bar, which runs
                        // along the crate's depth; the elbows hang down and out.
                        Vector3 inward = -itemForward * outward;
                        Vector3 curl = CharacterModels.SafeNormal(inward * 0.55f - itemUp * 0.8f, -itemUp);
                        Vector3 side = CharacterModels.SafeNormal(Vector3.Cross(curl, itemRight) * outward, itemUp);
                        Vector3 elbow = -itemUp + itemForward * (0.6f * outward) + itemRight * 0.3f;
                        if ((hand == 1 ? mesh.RightGrip : mesh.LeftGrip) is { } grip)
                        {
                            if (hand == 1) { authoredRight = grip; }
                            else { authoredLeft = grip; }
                            point = grip.Position;
                            if (grip.Rotation is { } rotation)
                            {
                                curl = Vector3.TransformNormal(Vector3.Transform(Vector3.UnitX, rotation), world);
                                side = Vector3.TransformNormal(Vector3.Transform(Vector3.UnitZ, rotation), world);
                            }
                        }
                        if (behavior != null)
                        {
                            var inv = Matrix.Invert(world);
                            curl = Vector3.TransformNormal(curl,inv); side = Vector3.TransformNormal(side,inv);
                            ApplyGoal((hand == 1 ? mesh.RightGrip : mesh.LeftGrip)?.Id, ref point, ref curl, ref side);
                            curl = Vector3.TransformNormal(curl,world); side = Vector3.TransformNormal(side,world);
                        }
                        request.Hands[hand] = new HandTarget(Vector3.Transform(point, world), curl, side, elbow);
                        handUsed[hand] = true;
                        return;
                    }
                    Vector3 handFingers = fingers, palmSide = itemRight;
                    // A one-handed item held in the other hand falls back to the single authored grip.
                    bool ownGrip = pose?.Grip(hand) is not null;
                    GripAttachment? poseGrip = authored ? pose?.Grip(hand) ?? pose?.Grip(1 - hand) : null;
                    if (poseGrip is { } authoredGrip)
                    {
                        point = authoredGrip.Position.Xna() * poseScale + poseShift;
                        if (pose!.Animates(authoredGrip)) { point.Y += clipOffset; }
                        if (authoredGrip.Rotation is { } q)
                        {
                            var rotation = new Quaternion(q.X, q.Y, q.Z, q.W);
                            handFingers = Vector3.TransformNormal(Vector3.Transform(Vector3.UnitX, rotation), world);
                            palmSide = Vector3.TransformNormal(Vector3.Transform(Vector3.UnitZ, rotation), world);
                        }
                    }
                    if (behavior != null)
                    {
                        var inv = Matrix.Invert(world);
                        handFingers = Vector3.TransformNormal(handFingers,inv); palmSide = Vector3.TransformNormal(palmSide,inv);
                        ApplyGoal(poseGrip?.Id, ref point, ref handFingers, ref palmSide);
                        handFingers = Vector3.TransformNormal(handFingers,world); palmSide = Vector3.TransformNormal(palmSide,world);
                    }
                    Vector3? polePoint = poseGrip is not null && ownGrip && pose!.ElbowPole(hand) is { } localPole
                        ? Vector3.Transform(BehaviorWorld(behavior, "attachment:" + pose.PoleId(hand), Matrix.CreateTranslation(localPole.Xna() * poseScale + poseShift)).Translation, world) : null;
                    request.Hands[hand] = new HandTarget(Vector3.Transform(point, world), handFingers, palmSide, pole, polePoint);
                    handUsed[hand] = true;
                }
                if (bothHands)
                {
                    // Strumming: the right hand runs up and down the body while the instrument is played.
                    Vector3 strum = pose?.HasClip != true && info.Kind == HoldKind.Instrument ? new Vector3(0f, 0.035f * MathF.Sin(state.Strum * 18f) * state.Use, 0f) : Vector3.Zero;
                    Grip(1, grip1 + strum);
                    Grip(0, grip2);
                }
                else
                {
                    int hand = inRight ? 1 : 0;
                    Grip(hand, hand == 1 ? grip1 : grip2);
                    // Aiming a pistol with the other hand free: it cups the gripping hand.
                    int other = 1 - hand;
                    if (procedural && info.Kind == HoldKind.Pistol && state.Aim > 0.5f && !handUsed[other] && !HoldsOther(heldList, item, character, other))
                    {
                        Vector3 primary = hand == 1 ? grip1 : grip2;
                        Grip(other, primary + new Vector3(-0.015f, -0.035f, -0.04f * side), authored: false);
                    }
                }
            }

            Vector3 light = batch.Lighting?.Active == true ? batch.Lighting.Sample(new Vector2(world.Translation.X, world.Translation.Y)) : Vector3.One;
            if (flatHeldItems && itemSprite(item) is { } flatSprite && Sprite(flatSprite) is RoomSprite flatArt &&
                ItemMesh.Get(flatArt.Texture, flatArt.Source, spriteOrigin(flatSprite), metresPerPixel) is { } card)
            {
                // The same pose and item space, with the sprite's own cut-out pressed flat.
                mesh = card;
                world = Matrix.CreateScale(1f, 1f, 0.02f) * world;
            }
            else { world = Thicken(mesh, world); }
            request.HeldItems.Add(new HeldItemDraw(mesh, world, itemColor(item), light, firstPerson && !VrIntegration.Active));
            Vector3 lens = info.Barrel is Vector2 barrel
                ? new Vector3(barrel * metresPerPixel, 0f)
                : new Vector3(mesh.Max.X, Math.Clamp(0f, mesh.Min.Y, mesh.Max.Y), 0f);
            Vector3 lensAt = Vector3.Transform(lens, world);
            posedLights[item] = (lensAt, itemForward);
            if (info.Barrel is Vector2 muzzle)
            {
                // As the game's TransformedBarrelPos: mirrored by the body's direction, turned by its rotation.
                float rotation2D = bodyRotation(body);
                var along = new Vector2(dir * MathF.Cos(rotation2D), dir * MathF.Sin(rotation2D));
                var across = new Vector2(-MathF.Sin(rotation2D), MathF.Cos(rotation2D));
                float pixel = (info.BarrelScaled ? itemScale(item) : 1f) / displayUnits;
                Vector2 barrelAt = loc + along * (muzzle.X * pixel) + across * (muzzle.Y * pixel);
                posedMuzzles[item] = MuzzleFrame.Create(barrelAt, along, across, lensAt, itemForward, itemUp);
            }
            posedGrips[item] = Vector3.Transform(authoredRight?.Position ?? grip1, world);
            posedItems.Add(item);
            if (isPlayer && procedural) { LocalHolding = true; }
            string meshSource = mesh.Source switch
            {
                ItemMesh.MeshSource.Glb => "GLB",
                ItemMesh.MeshSource.Extruded => "extruded",
                _ => "sliced",
            };
            string gripSource = !crate ? "" :
                $", grips L {DescribeGrip(authoredLeft)}, R {DescribeGrip(authoredRight)}";
            if (pose is not null)
            {
                gripSource = FormattableString.Invariant(
                    $", item pose {pose.Revision[..8]}, grips {(pose.Left is null ? "" : "L")}{(pose.Right is null ? "" : "R")}");
                if (pose.HasClip)
                {
                    gripSource += FormattableString.Invariant(
                        $", clip on {pose.ClipTarget}, accepted use {acceptedUse}, sustained {instrumentPlaying}, phase {state.Clip.Phase:F3} s, blend {state.Clip.Weight:F2}, offset {clipOffset:F4} m");
                }
                if (pose.ElbowPole(0).HasValue || pose.ElbowPole(1).HasValue)
                {
                    gripSource += $", elbow poles {(pose.ElbowPole(0).HasValue ? "L" : "")}{(pose.ElbowPole(1).HasValue ? "R" : "")}";
                }
            }
            if (editedPlacement is { } edited)
            {
                gripSource += FormattableString.Invariant($", item motion size {edited.Size:F3}");
            }
            heldReport.Add(FormattableString.Invariant(
                $"{info.Id} ({info.Kind}{(info.TwoHanded ? ", two-handed" : "")}) {mode}, hands {(inLeft ? "L" : "")}{(inRight ? "R" : "")}, aim {state.Aim:F2}, recoil {state.Recoil:F2}, {meshSource} {mesh.Triangles.Length / 3} tris{gripSource}"));
        }
        request.ForegroundArms = firstPerson && LocalHolding && !VrIntegration.Active;
        if (isPlayer)
        {
            testFire = false;
            testSwing = false;
        }
    }

    private static string DescribeGrip(ItemMesh.FittedGrip? grip) => grip is { Position: var p }
        ? FormattableString.Invariant($"authored ({p.X:F4},{p.Y:F4},{p.Z:F4} m fitted)") : "Classic";

    private bool HoldsOther(List<object> heldList, object item, object character, int hand)
    {
        HeldBindings b = heldBindings!;
        foreach (object other in heldList)
        {
            if (!ReferenceEquals(other, item) && b.InSlot(character, other, hand == 1 ? b.RightHand : b.LeftHand)) { return true; }
        }
        return false;
    }

    /// <summary>
    /// The local player's view model: the profile's grip point placed relative to the eye along the view, with
    /// aiming down the sights, recoil, melee swing, strumming and the move to the mouth for consumables.
    /// </summary>
    private static (Matrix World, Vector3 Forward, Vector3 Up, Vector3 Right) ViewModel(HoldInfo info, HoldState state, ItemMesh mesh,
        Vector3 grip1, Vector3 grip2, Vector3 eye, Vector3 forward, Vector3 right, Vector3 up, float side, bool firstPerson, bool bothHands,
        bool paired, float visualScale, System.Numerics.Vector3 holdOffset)
    {
        float reach = firstPerson ? 0f : ThirdPersonReach;
        Vector3 anchor = side < 0f ? grip2 : grip1;
        // Sight line: the item's top just below the eye.
        float sightDrop = -(mesh.Max.Y - anchor.Y) * visualScale - 0.035f;
        var classicHip = ClassicPoseMath.HipHold(info.Kind.ToString(), bothHands);
        Hold hip = new(classicHip.Offset.Xna(), classicHip.Pitch), aim;
        switch (info.Kind)
        {
            case HoldKind.Pistol:
                // Dual-wielded: each gun stays on its own side, a little below the eye, instead of both on the sight line.
                aim = new(paired ? new Vector3(0.10f, sightDrop - 0.03f, 0.32f) : new Vector3(0f, sightDrop, 0.30f), 0f);
                break;
            case HoldKind.Rifle:
                aim = new(paired ? new Vector3(0.12f, sightDrop - 0.04f, 0.26f) : new Vector3(0f, sightDrop, 0.22f), 0f);
                break;
            case HoldKind.Tool:
                aim = new(new Vector3(0.09f, -0.18f, 0.34f), 0f);
                break;
            case HoldKind.Flashlight:
                aim = new(new Vector3(0.11f, -0.15f, 0.37f), 0f);
                break;
            case HoldKind.Melee:
                aim = hip;
                break;
            case HoldKind.Scooter:
                anchor = (grip1 + grip2) / 2;
                aim = hip;
                break;
            case HoldKind.Instrument:
                return Instrument(mesh, eye, forward, right, firstPerson, visualScale, holdOffset);
            case HoldKind.Crate when bothHands:
            {
                // Level in front of the chest, below the view: in first person only the far part of the lid shows.
                Vector3 level = CharacterModels.SafeNormal(new Vector3(forward.X, 0f, forward.Z), forward);
                Vector3 across = CharacterModels.SafeNormal(Vector3.Cross(level, Vector3.Up), right);
                Vector3 chest = eye + Vector3.Up * (firstPerson ? -0.50f : -0.56f);
                return CratePose(mesh, chest, level, across);
            }
            case HoldKind.Consumable:
                aim = hip;
                break;
            default:
                if (bothHands) { anchor = (grip1 + grip2) / 2; }
                aim = hip;
                break;
        }
        float a = state.Aim;
        // An authored hold offset (right, up, forward) moves every view-model hold, mirrored with the hand.
        Vector3 offset = Vector3.Lerp(hip.Offset, aim.Offset, a) + holdOffset.Xna();
        float pitch = MathHelper.Lerp(hip.Pitch, aim.Pitch, a);
        if (info.Kind == HoldKind.Consumable)
        {
            offset = Vector3.Lerp(offset, new Vector3(0.04f, -0.12f, 0.18f), state.Use);
            pitch = MathHelper.Lerp(pitch, 35f, state.Use);
        }
        Vector3 push = Vector3.Zero;
        if (info.Kind == HoldKind.Melee && state.Swing < 1f)
        {
            // Wind-up, chop down past level, recover.
            float t = state.Swing;
            pitch += t < 0.25f ? 25f * (t / 0.25f) : -130f * MathF.Sin(MathF.PI * Math.Clamp((t - 0.25f) / 0.75f, 0f, 1f));
            push = forward * (0.14f * MathF.Sin(MathF.PI * t));
        }
        pitch += 7f * state.Recoil;
        offset.Z += reach - 0.06f * state.Recoil;
        offset.Y += 0.01f * state.Recoil;
        offset.X *= side;

        float radians = MathHelper.ToRadians(pitch);
        Vector3 itemForward = forward * MathF.Cos(radians) + up * MathF.Sin(radians);
        Vector3 itemUp = up * MathF.Cos(radians) - forward * MathF.Sin(radians);
        // A slight inward cant towards the sight line from the hip.
        Vector3 target = eye + right * offset.X + up * offset.Y + forward * offset.Z + push;
        Vector3 itemRight = Vector3.Cross(itemForward, itemUp);
        Matrix world = Matrix.CreateScale(visualScale) * Pose(itemForward, itemUp, itemRight, Vector3.Zero);
        world.Translation = target - Vector3.TransformNormal(anchor, world);
        return (world, itemForward, itemUp, itemRight);
    }

    /// <summary>An instrument across the chest, neck up to the left, face away from the player; strummed while used.</summary>
    private static (Matrix World, Vector3 Forward, Vector3 Up, Vector3 Right) Instrument(ItemMesh mesh,
        Vector3 eye, Vector3 forward, Vector3 right, bool firstPerson, float visualScale, System.Numerics.Vector3 holdOffset)
    {
        var placement = ClassicPoseMath.Instrument(((mesh.Min + mesh.Max) / 2).Numerics(),
            eye.Numerics(), forward.Numerics(), right.Numerics(), firstPerson, visualScale, holdOffset);
        Matrix world = placement.Xna();
        return (world, new Vector3(placement.M11, placement.M12, placement.M13) / visualScale,
            new Vector3(placement.M21, placement.M22, placement.M23) / visualScale,
            new Vector3(placement.M31, placement.M32, placement.M33) / visualScale);
    }

    /// <summary>
    /// A crate carried level in front of <paramref name="chest"/>: its long side (+X) across the body to the right,
    /// its front face towards the carrier, and its near face <see cref="CrateChestGap"/> in front of the torso.
    /// </summary>
    private static (Matrix World, Vector3 Forward, Vector3 Up, Vector3 Right) CratePose(ItemMesh mesh,
        Vector3 chest, Vector3 level, Vector3 across)
    {
        Vector3 itemForward = across, itemUp = Vector3.Up;
        Vector3 itemRight = Vector3.Cross(itemForward, itemUp);
        Vector3 middle = (mesh.Min + mesh.Max) / 2;
        float halfDepth = (mesh.Max.Z - mesh.Min.Z) / 2;
        Vector3 target = chest + level * (0.10f + CrateChestGap + halfDepth);
        Matrix world = Pose(itemForward, itemUp, itemRight, Vector3.Zero);
        world.Translation = target - Vector3.TransformNormal(middle, world);
        return (world, itemForward, itemUp, itemRight);
    }

    /// <summary>Item space to scene: +X along <paramref name="forward"/>, +Y along <paramref name="up"/>, +Z along <paramref name="right"/>.</summary>
    private static Matrix Pose(Vector3 forward, Vector3 up, Vector3 right, Vector3 origin) =>
        new(forward.X, forward.Y, forward.Z, 0f, up.X, up.Y, up.Z, 0f, right.X, right.Y, right.Z, 0f, origin.X, origin.Y, origin.Z, 1f);
}

/// <summary>
/// A held item's muzzle in the game's plane and on its posed 3D model. <see cref="Map"/> takes a sub-local plane point
/// (metres, Z = 0) to the scene: the muzzle onto the 3D lens, the 2D aim onto the item's 3D forward, the 2D "up" of
/// the sprite onto its 3D up. A flame or spark fired along the 2D aim lands along the 3D barrel at the same distance.
/// </summary>
internal readonly record struct MuzzleFrame(Vector2 Barrel, Vector2 Along, Vector2 Across, Vector3 Lens, Matrix Map)
{
    internal static MuzzleFrame Create(Vector2 barrel, Vector2 along, Vector2 across, Vector3 lens, Vector3 forward, Vector3 up)
    {
        Vector3 x = forward * along.X + up * across.X, y = forward * along.Y + up * across.Y, z = Vector3.Cross(forward, up);
        Vector3 t = lens - (forward * Vector2.Dot(barrel, along) + up * Vector2.Dot(barrel, across));
        var map = new Matrix(x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, z.X, z.Y, z.Z, 0f, t.X, t.Y, t.Z, 1f);
        return new MuzzleFrame(barrel, along, across, lens, map);
    }
}
