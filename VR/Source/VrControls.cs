using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.VR;

internal sealed class VrControls(VrHost host, VrSettings settings, VrHud hud)
{
    [Flags]
    private enum Buttons { Focus = 1, Panel = 2, Select = 4, Use = 8, Aim = 16, Crouch = 32, DropLadder = 64 }

    private readonly Hand[] hands = [new(), new()];
    private Vector3? recenterPosition;
    private float recenterYaw, turn;
    private float crouchCompensation;
    private long updatedAt;
    private bool snapHeld, physicalCrouch, buttonCrouch, browseAxisHeld, browsingHotbar;
    private bool blockWorldUntilRelease;
    private bool aWasDown, bWasDown, xWasDown, yWasDown, recenterWasDown;
    private Vector3 stroke;
    private int climbingHand = -1;
    private Character? actor;

    internal void Recenter() => recenterPosition = null;

    internal void Clear()
    {
        host.SetInput(Vector2.Zero, null, null, null, null, 0, null);
        host.SetBelt(null, null, Vector2.Zero);
        host.SetBodyYaw(null);
        host.SetPanelPointer(null);
        foreach (Hand hand in hands) { hand.Reset(); }
        hud.Close();
        browsingHotbar = browseAxisHeld = false;
        blockWorldUntilRelease = true;
        stroke = Vector3.Zero;
        climbingHand = -1;
    }

    internal Matrix Update(Matrix desktopView, Matrix head, TrackingInput input, OpenXrSession session)
    {
        long now = Environment.TickCount64;
        float elapsed = Math.Clamp((now - updatedAt) * 0.001f, 0.001f, 0.05f);
        updatedAt = now;
        Character? player = Character.Controlled;
        if (!ReferenceEquals(actor, player))
        {
            Clear();
            actor = player;
            Recenter();
        }
        if (!session.HasFocus || player is null || player.IsDead || player.IsRagdolled || player.IsUnconscious)
        {
            Clear();
        }
        bool focused = session.HasFocus && player is { IsDead: false, IsRagdolled: false, IsUnconscious: false };
        if (focused && input.Right.StickClick && !recenterWasDown) { Recenter(); }
        recenterWasDown = input.Right.StickClick;
        if (recenterPosition is null)
        {
            recenterPosition = head.Translation;
            recenterYaw = MathF.Atan2(-head.Forward.X, -head.Forward.Z);
            turn = 0f;
        }

        Matrix desktop = Matrix.Invert(desktopView);
        Vector3 forward = Horizontal(desktop.Forward, Vector3.UnitX);
        Matrix anchor = Matrix.Invert(Matrix.CreateLookAt(desktop.Translation, desktop.Translation + forward, Vector3.Up));
        bool bothHandsOccupied = player?.Inventory is { } equipped &&
            equipped.GetItemInLimbSlot(InvSlotType.LeftHand) is not null &&
            equipped.GetItemInLimbSlot(InvSlotType.RightHand) is not null;
        bool stationOpen = player?.SelectedItem is not null || CharacterHealth.OpenHealthWindow is not null;
        browsingHotbar = focused && input.Right.Secondary && !stationOpen &&
            (browsingHotbar || bothHandsOccupied && !hud.HotbarHovered);
        if (focused && !stationOpen && !browsingHotbar)
        {
            float axis = input.Right.Stick.X;
            if (settings.SmoothTurn.Value) { turn -= axis * elapsed * 1.8f; }
            else if (MathF.Abs(axis) > 0.72f && !snapHeld) { turn -= MathF.Sign(axis) * MathHelper.Pi / 6f; }
            snapHeld = MathF.Abs(axis) > (snapHeld ? 0.35f : 0.72f);
        }
        Vector3 delta = head.Translation - recenterPosition.Value;
        if (player?.InWater != true)
        {
            physicalCrouch = settings.PhysicalCrouch.Value && delta.Y < (physicalCrouch ? -0.18f : -0.28f);
        }
        else { physicalCrouch = false; }

        Matrix tracking = Matrix.CreateTranslation(-recenterPosition.Value) * Matrix.CreateRotationY(turn - recenterYaw) * anchor;
        float compensation = physicalCrouch && player?.AnimController is HumanoidAnimController { Crouching: true } ? -delta.Y : 0f;
        crouchCompensation = MathHelper.Lerp(crouchCompensation, compensation, 1f - MathF.Exp(-elapsed * 16f));
        tracking.Translation += Vector3.Up * crouchCompensation;
        strokeBasis = tracking;
        Vector3 bodyForward = Vector3.TransformNormal(Vector3.Forward, Matrix.CreateRotationY(turn) * anchor);
        host.SetBodyYaw(MathF.Atan2(bodyForward.Z, bodyForward.X));
        Matrix sceneHead = head * tracking;
        Vector3 leanLimit = host.LimitHand(anchor.Translation, sceneHead.Translation);
        tracking.Translation += leanLimit - sceneHead.Translation;
        sceneHead.Translation = leanLimit;
        if (!focused || player is null) { return tracking; }

        if (input.Right.Secondary && !bWasDown && stationOpen && !hud.HotbarHovered)
        {
            player.SelectedItem = null;
            CharacterHealth.OpenHealthWindow = null;
        }
        bool leftModifier = settings.RightWrist.Value && hud.HotbarHovered;
        if (input.Left.Primary && !xWasDown && !leftModifier) { ToggleLamp(player); }
        if (input.Left.Secondary && !yWasDown && !leftModifier)
        {
            if (player.InWater && !player.IsClimbing) { settings.Swim.Value = (settings.Swim.Value + 1) % 3; }
            else { buttonCrouch = !buttonCrouch; }
        }
        if (browsingHotbar)
        {
            float axis = input.Right.Stick.X;
            int step = !browseAxisHeld && MathF.Abs(axis) > 0.65f ? MathF.Sign(axis) : 0;
            hud.BrowseHotbar(player, step, input.Right.Primary && !aWasDown);
            browseAxisHeld = MathF.Abs(axis) > (browseAxisHeld ? 0.30f : 0.65f);
        }
        else { browseAxisHeld = false; }
        aWasDown = input.Right.Primary;
        bWasDown = input.Right.Secondary;
        xWasDown = input.Left.Primary;
        yWasDown = input.Left.Secondary;

        Vector3 shoulderRight = host.Waist()?.Right ?? anchor.Right;
        Matrix? left = PlaceHand(input.Left.Grip, tracking, sceneHead.Translation - shoulderRight * 0.14f);
        Matrix? right = PlaceHand(input.Right.Grip, tracking, sceneHead.Translation + shoulderRight * 0.14f);
        Matrix? leftAim = PlaceAim(input.Left.Aim, tracking, left);
        Matrix? rightAim = PlaceAim(input.Right.Aim, tracking, right);
        bool anyTrigger = MathF.Max(input.Left.Trigger, input.Right.Trigger) > 0.15f;
        bool anyGrip = MathF.Max(input.Left.Squeeze, input.Right.Squeeze) > 0.4f;
        int activeHand = (anyTrigger ? input.Left.Trigger > input.Right.Trigger : input.Left.Squeeze > input.Right.Squeeze) ? 0 : 1;
        Matrix? aim = activeHand == 0 ? leftAim ?? rightAim : rightAim ?? leftAim;
        Item? leftItem = player.Inventory?.GetItemInLimbSlot(InvSlotType.LeftHand);
        Item? rightItem = player.Inventory?.GetItemInLimbSlot(InvSlotType.RightHand);
        Item? belt = player.Inventory?.GetItemInLimbSlot(InvSlotType.Bag);
        ItemInventory? beltInventory = belt?.Prefab.Identifier == "toolbelt" ? belt.OwnInventory : null;
        Vector2 beltOffset = new(settings.BeltForward.Value, settings.BeltHeight.Value);
        bool showPanel = player.SelectedItem is not null || CharacterHealth.OpenHealthWindow is not null;
        blockWorldUntilRelease = showPanel || blockWorldUntilRelease && (anyTrigger || anyGrip);
        bool leftConsumed = UpdateHand(0, player, beltInventory, beltOffset, leftItem, input.Left, ref left, blockWorldUntilRelease, session);
        bool rightConsumed = UpdateHand(1, player, beltInventory, beltOffset, rightItem, input.Right, ref right, blockWorldUntilRelease, session);
        host.SetBelt(BeltItem(beltInventory, 0), BeltItem(beltInventory, 1), beltOffset);

        Vector2 move = input.Left.Stick;
        forward = Horizontal(sceneHead.Forward, forward);
        Vector3 strafe = Vector3.Cross(forward, Vector3.Up);
        Vector3 wish = forward * move.Y + strafe * move.X;
        bool water = player.InWater && !player.IsClimbing;
        if (water)
        {
            // A turn gesture has priority over the vertical swim axis.
            float rise = browsingHotbar || MathF.Abs(input.Right.Stick.X) > MathF.Abs(input.Right.Stick.Y) ? 0f : input.Right.Stick.Y;
            wish += Vector3.Up * rise;
            bool usingStick = wish.LengthSquared() > 0.04f;
            Vector3 thrust = Stroke(0, input.Left, leftItem, leftConsumed, elapsed) +
                Stroke(1, input.Right, rightItem, rightConsumed, elapsed);
            stroke = Vector3.Lerp(stroke, Clamp(thrust), 1f - MathF.Exp(-elapsed * (thrust.LengthSquared() > 0.01f ? 14f : 4f)));
            var mode = (SwimMode)settings.Swim.Value;
            if (mode == SwimMode.Arms || mode == SwimMode.Hybrid && !usingStick) { wish = stroke; }
        }
        else { stroke = Vector3.Zero; }

        bool hadLadderGrip = climbingHand >= 0;
        int? climb = null;
        if (settings.ManualLadder.Value)
        {
            if (climbingHand < 0 || hands[climbingHand].Rung is null)
            {
                climbingHand = hands[1].Rung.HasValue ? 1 : hands[0].Rung.HasValue ? 0 : -1;
            }
            float pull = climbingHand >= 0 ? hands[climbingHand].VerticalPull : 0f;
            climb = MathF.Abs(pull) > 0.0035f ? MathF.Sign(pull) : 0;
            if (player.IsClimbing) { move = Vector2.Zero; }
        }
        else if (!showPanel && host.NearLadder() && (input.Left.Squeeze > 0.62f || input.Right.Squeeze > 0.62f) && !player.IsClimbing)
        {
            climb = move.Y < -0.2f ? -1 : 1;
        }
        if (player.IsClimbing && !settings.ManualLadder.Value) { climb = MathF.Abs(move.Y) > 0.2f ? MathF.Sign(move.Y) : 0; }
        if (settings.ManualLadder.Value && climbingHand >= 0) { wish = Vector3.Zero; }

        bool usingLeft = !leftConsumed && leftItem is not null && input.Left.Trigger > 0.55f;
        bool usingRight = !rightConsumed && rightItem is not null && input.Right.Trigger > 0.55f;
        bool select = !leftConsumed && leftItem is null && (input.Left.Trigger > 0.55f || !water && input.Left.Squeeze > 0.62f)
            || !rightConsumed && rightItem is null && (input.Right.Trigger > 0.55f || !water && input.Right.Squeeze > 0.62f);
        Buttons buttons = Buttons.Focus;
        if (showPanel) { buttons |= Buttons.Panel; }
        if (select) { buttons |= Buttons.Select; }
        if (usingLeft || usingRight) { buttons |= Buttons.Use | Buttons.Aim; }
        if (!water && (physicalCrouch || buttonCrouch)) { buttons |= Buttons.Crouch; }
        if (hadLadderGrip && climbingHand < 0) { buttons |= Buttons.DropLadder; }
        if (showPanel) { move = Vector2.Zero; aim = null; }

        (string Label, Vector3 Position, bool Reachable)? prompt = showPanel ? null : host.Prompt();
        Item? activeItem = activeHand == 0 ? leftItem : rightItem;
        if (!showPanel && aim is { } repairAim && activeItem?.GetComponent<RepairTool>() is not null &&
            host.RepairTarget(repairAim) is { } repair)
        {
            prompt = ($"Hull integrity {1f - repair.Remaining:P0}", repair.Position, true);
        }
        bool rightSleeve = settings.RightWrist.Value;
        var sleeves = host.Forearms();
        Matrix? sleeve = rightSleeve ? sleeves.Right : sleeves.Left;
        if (sleeve is null && (rightSleeve ? right : left) is { } grip)
        {
            grip.Translation -= grip.Forward * 0.13f;
            sleeve = grip;
        }
        TrackedController armPointer = rightSleeve ? input.Left : input.Right;
        bool armUi = hud.Update(player, sceneHead, sleeve, showPanel,
            activeHand == 0 ? leftAim ?? rightAim : rightAim ?? leftAim,
            input.Right.Trigger > 0.55f || input.Left.Trigger > 0.55f, input.Right.Stick.Y, prompt, host.StationFeed(),
            rightSleeve ? leftAim : rightAim, armPointer.Trigger > 0.55f, armPointer.Primary, armPointer.Secondary, browsingHotbar);
        blockWorldUntilRelease |= armUi && anyTrigger;
        if (armUi || blockWorldUntilRelease) { buttons &= ~(Buttons.Select | Buttons.Use | Buttons.Aim); }
        host.SetInput(move, showPanel ? null : Clamp(wish), aim, left, right, (int)buttons, climb);
        host.SetPanelPointer(showPanel ? hud.PanelPointer : null);
        if (hud.NewCriticalAlert && settings.HapticAlerts.Value)
        {
            session.Pulse(0);
            session.Pulse(1);
        }
        return tracking;
    }

    private Matrix? PlaceHand(Matrix? pose, Matrix transform, Vector3 approximateShoulder)
    {
        if (pose is not { } tracked) { return null; }
        Matrix hand = tracked * transform;
        Vector3 shoulder = approximateShoulder - Vector3.Up * 0.19f;
        Vector3 palm = hand.Translation + hand.Forward * 0.025f;
        Vector3 reach = palm - shoulder;
        hand.Translation = host.LimitHand(shoulder, shoulder + Clamp(reach / 0.72f) * 0.72f);
        if (reach.LengthSquared() > 0.10f)
        {
            Vector3 along = Vector3.Normalize(reach);
            float bend = Vector3.Dot(along, hand.Forward);
            const float minCosine = -0.34f; // Approximately 110 degrees.
            if (bend < minCosine)
            {
                Vector3 sideways = hand.Forward - along * bend;
                if (sideways.LengthSquared() < 0.001f) { sideways = Vector3.Cross(along, hand.Right); }
                Vector3 forward = along * minCosine + Vector3.Normalize(sideways) * MathF.Sqrt(1f - minCosine * minCosine);
                Vector3 up = hand.Up;
                if (MathF.Abs(Vector3.Dot(forward, up)) > 0.98f) { up = hand.Right; }
                hand = Matrix.Invert(Matrix.CreateLookAt(hand.Translation, hand.Translation + forward, up));
            }
        }
        return hand;
    }

    private static Matrix? PlaceAim(Matrix? pose, Matrix transform, Matrix? hand)
    {
        if (pose is not { } tracked || hand is not { } grip) { return null; }
        Matrix aim = tracked * transform;
        aim.Translation = grip.Translation;
        return aim;
    }

    private bool UpdateHand(int index, Character player, ItemInventory? belt, Vector2 beltOffset, Item? held,
        TrackedController input, ref Matrix? world, bool panel, OpenXrSession session)
    {
        Hand hand = hands[index];
        if (input.Grip is not { } tracked || world is not { } pose || panel)
        {
            hand.Reset();
            return panel;
        }

        bool down = input.Squeeze > (hand.WasDown ? 0.45f : 0.62f);
        bool pressed = down && !hand.WasDown;
        bool released = !down && hand.WasDown;
        hand.WasDown = down;
        hand.Motion = hand.Previous is { } previous ? tracked.Translation - previous : Vector3.Zero;
        hand.Previous = tracked.Translation;
        hand.VerticalPull = -hand.Motion.Y;

        if (settings.ManualLadder.Value && pressed && held is null && host.LadderRung(pose.Translation) is { } rung)
        {
            hand.Rung = rung;
            climbingHand = index;
            session.Pulse(index);
        }
        if (hand.Rung is { } anchor)
        {
            if (released || Vector3.DistanceSquared(anchor, pose.Translation) > 0.85f * 0.85f) { hand.Rung = null; }
            else
            {
                pose.Translation = anchor;
                world = pose;
                return true;
            }
        }

        int clip = panel || belt is null ? -1 : NearestClip(pose.Translation, beltOffset);
        if (clip != hand.DrawnClip) { hand.DrawnClip = -1; }
        Item? stowed = BeltItem(belt, clip);
        bool valid = clip >= 0 && belt is not null && (held is null ? stowed is not null
            : stowed is null && clip != hand.DrawnClip && clip < belt.Capacity && belt.CanBePutInSlot(held, clip));
        if (valid && hand.Hover != clip) { session.Pulse(index); }
        hand.Hover = valid ? clip : -1;
        if (valid && pressed && stowed is not null && held is null && player.Inventory is { } inventory)
        {
            InvSlotType slot = index == 0 ? InvSlotType.LeftHand : InvSlotType.RightHand;
            if (inventory.TryPutItem(stowed, player, [slot])) { hand.DrawnClip = clip; }
        }
        if (valid && released && held is not null && belt is not null)
        {
            _ = belt.TryPutItem(held, clip, allowSwapping: false, allowCombine: false, user: player);
        }
        return valid;
    }

    private int NearestClip(Vector3 hand, Vector2 offset)
    {
        if (host.Waist() is not { } waist) { return -1; }
        Vector3 front = waist.Translation + waist.Forward * (0.12f + offset.X) + Vector3.Up * offset.Y;
        float left = Vector3.DistanceSquared(hand, front - waist.Right * 0.24f);
        float right = Vector3.DistanceSquared(hand, front + waist.Right * 0.24f);
        return MathF.Min(left, right) > 0.15f * 0.15f ? -1 : left < right ? 0 : 1;
    }

    private Vector3 Stroke(int index, TrackedController input, Item? held, bool consumed, float elapsed)
        => held is null && !consumed && input.Grip is not null && hands[index].WasDown && hands[index].Motion.LengthSquared() > 0.000009f
            ? Vector3.TransformNormal(-hands[index].Motion / elapsed * 0.42f, strokeBasis)
            : Vector3.Zero;

    private static void ToggleLamp(Character player)
    {
        Item? headgear = player.Inventory?.GetItemInLimbSlot(InvSlotType.Head);
        Item? suit = player.Inventory?.GetItemInLimbSlot(InvSlotType.OuterClothes);
        LightComponent? lamp = headgear?.GetComponent<LightComponent>() ?? suit?.GetComponent<LightComponent>();
        if (lamp is not null) { lamp.IsOn = !lamp.IsOn; }
    }

    private Matrix strokeBasis;
    private static Item? BeltItem(ItemInventory? belt, int index) => belt is not null && index >= 0 && index < belt.Capacity ? belt.GetItemAt(index) : null;
    private static Vector3 Clamp(Vector3 value) => value.LengthSquared() > 1f ? Vector3.Normalize(value) : value;
    private static Vector3 Horizontal(Vector3 value, Vector3 fallback)
    {
        Vector3 flat = new(value.X, 0f, value.Z);
        return flat.LengthSquared() > 0.001f ? Vector3.Normalize(flat) : fallback;
    }

    private sealed class Hand
    {
        internal bool WasDown;
        internal Vector3? Previous, Rung;
        internal Vector3 Motion;
        internal float VerticalPull;
        internal int Hover = -1, DrawnClip = -1;

        internal void Reset()
        {
            WasDown = false;
            Previous = Rung = null;
            Motion = Vector3.Zero;
            VerticalPull = 0;
            Hover = DrawnClip = -1;
        }
    }
}
