using System.Text;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.VR;

internal readonly record struct TrackedController(Matrix? Grip, Matrix? Aim, Vector2 Stick, float Trigger, float Squeeze,
    bool Primary, bool Secondary, bool StickClick);
internal readonly record struct TrackingInput(TrackedController Left, TrackedController Right);

internal sealed unsafe partial class OpenXrSession
{
    private nint actionSet;
    private readonly HandActions[] hands = [new(), new()];

    private void CreateActions()
    {
        Xr.ActionSetInfo info = new() { Type = 28 };
        "barotrauma_vr"u8.CopyTo(new Span<byte>(info.Name, 64));
        "Barotrauma 3D VR"u8.CopyTo(new Span<byte>(info.Label, 128));
        nint set = 0;
        Xr.Check(((delegate* unmanaged<nint, Xr.ActionSetInfo*, nint*, int>)Function("xrCreateActionSet"))(instance, &info, &set), "xrCreateActionSet");
        actionSet = set;

        var bindings = new List<Xr.Binding>();
        for (int i = 0; i < hands.Length; i++)
        {
            string side = i == 0 ? "left" : "right";
            HandActions hand = hands[i];
            hand.GripSpace = CreateActionSpace(Add("grip_pose", 4, "input/grip/pose"));
            hand.AimSpace = CreateActionSpace(Add("aim_pose", 4, "input/aim/pose"));
            hand.Stick = Add("stick", 3, "input/thumbstick");
            hand.Trigger = Add("trigger", 2, "input/trigger/value");
            hand.Squeeze = Add("squeeze", 2, "input/squeeze/value");
            hand.Primary = Add("primary", 1, i == 0 ? "input/x/click" : "input/a/click");
            hand.Secondary = Add("secondary", 1, i == 0 ? "input/y/click" : "input/b/click");
            hand.StickClick = Add("stick_click", 1, "input/thumbstick/click");
            hand.Haptic = Add("haptic", 100, "output/haptic");

            nint Add(string name, int type, string component)
            {
                nint action = CreateAction($"{side}_{name}", $"{side} {name.Replace('_', ' ')}", type);
                bindings.Add(new Xr.Binding { Action = action, Path = Path($"/user/hand/{side}/{component}") });
                return action;
            }
        }

        Xr.Binding[] bindingArray = bindings.ToArray();
        fixed (Xr.Binding* entries = bindingArray)
        {
            Xr.SuggestedBindings suggested = new()
            {
                Type = 51, Profile = Path("/interaction_profiles/oculus/touch_controller"), Count = (uint)bindingArray.Length, Bindings = entries
            };
            Xr.Check(((delegate* unmanaged<nint, Xr.SuggestedBindings*, int>)Function("xrSuggestInteractionProfileBindings"))(instance, &suggested), "xrSuggestInteractionProfileBindings");
        }
        Xr.Attach attach = new() { Type = 60, Count = 1, Sets = &set };
        Xr.Check(((delegate* unmanaged<nint, Xr.Attach*, int>)Function("xrAttachSessionActionSets"))(session, &attach), "xrAttachSessionActionSets");
    }

    private ulong Path(string value)
    {
        ulong path = 0;
        byte[] name = Encoding.UTF8.GetBytes(value + '\0');
        fixed (byte* text = name)
        {
            Xr.Check(((delegate* unmanaged<nint, byte*, ulong*, int>)Function("xrStringToPath"))(instance, text, &path), "xrStringToPath");
        }
        return path;
    }

    private nint CreateAction(string name, string label, int type)
    {
        Xr.ActionInfo info = new() { Type = 29, ActionType = type };
        Encoding.UTF8.GetBytes(name, new Span<byte>(info.Name, 64));
        Encoding.UTF8.GetBytes(label, new Span<byte>(info.Label, 128));
        nint action = 0;
        Xr.Check(((delegate* unmanaged<nint, Xr.ActionInfo*, nint*, int>)Function("xrCreateAction"))(actionSet, &info, &action), "xrCreateAction");
        return action;
    }

    private nint CreateActionSpace(nint action)
    {
        Xr.ActionSpace info = new() { Type = 38, Action = action, Pose = Xr.Pose.Identity };
        nint space = 0;
        Xr.Check(((delegate* unmanaged<nint, Xr.ActionSpace*, nint*, int>)Function("xrCreateActionSpace"))(session, &info, &space), "xrCreateActionSpace");
        return space;
    }

    private TrackingInput ReadActions(long time)
    {
        Xr.ActiveSet set = new() { Set = actionSet };
        Xr.Sync sync = new() { Type = 61, Count = 1, Sets = &set };
        int result = ((delegate* unmanaged<nint, Xr.Sync*, int>)Function("xrSyncActions"))(session, &sync);
        Xr.Check(result, "xrSyncActions");
        return result == 0 ? new TrackingInput(ReadHand(hands[0], time), ReadHand(hands[1], time)) : default;
    }

    private TrackedController ReadHand(HandActions hand, long time) => new(
        LocateSpace(hand.GripSpace, time), LocateSpace(hand.AimSpace, time), ReadAxis(hand.Stick),
        ReadFloat(hand.Trigger), ReadFloat(hand.Squeeze), ReadButton(hand.Primary), ReadButton(hand.Secondary), ReadButton(hand.StickClick));

    private Matrix? LocateSpace(nint space, long time)
    {
        Xr.Location location = new() { Type = 42 };
        int result = ((delegate* unmanaged<nint, nint, long, Xr.Location*, int>)Function("xrLocateSpace"))(space, local, time, &location);
        return result >= 0 && (location.Flags & Xr.ValidPose) == Xr.ValidPose ? location.Pose.Transform() : null;
    }

    private Vector2 ReadAxis(nint action)
    {
        Xr.ActionGet info = new() { Type = 58, Action = action };
        Xr.AxisState state = new() { Type = 25 };
        Xr.Check(((delegate* unmanaged<nint, Xr.ActionGet*, Xr.AxisState*, int>)Function("xrGetActionStateVector2f"))(session, &info, &state), "xrGetActionStateVector2f");
        return state.Active != 0 && state.Value.LengthSquared() >= 0.04f ? state.Value : Vector2.Zero;
    }

    private float ReadFloat(nint action)
    {
        Xr.ActionGet info = new() { Type = 58, Action = action };
        Xr.FloatState state = new() { Type = 24 };
        Xr.Check(((delegate* unmanaged<nint, Xr.ActionGet*, Xr.FloatState*, int>)Function("xrGetActionStateFloat"))(session, &info, &state), "xrGetActionStateFloat");
        return state.Active != 0 ? state.Value : 0f;
    }

    private bool ReadButton(nint action)
    {
        Xr.ActionGet info = new() { Type = 58, Action = action };
        Xr.ButtonState state = new() { Type = 23 };
        Xr.Check(((delegate* unmanaged<nint, Xr.ActionGet*, Xr.ButtonState*, int>)Function("xrGetActionStateBoolean"))(session, &info, &state), "xrGetActionStateBoolean");
        return state.Active != 0 && state.Value != 0;
    }

    internal void Pulse(int hand)
    {
        if (!HasFocus) { return; }
        Xr.HapticAction action = new() { Type = 59, Action = hands[hand].Haptic };
        Xr.Vibration vibration = new() { Type = 13, Duration = 25_000_000, Amplitude = 0.35f };
        _ = ((delegate* unmanaged<nint, Xr.HapticAction*, Xr.Vibration*, int>)Function("xrApplyHapticFeedback"))(session, &action, &vibration);
    }

    private void DestroyActionSpaces()
    {
        foreach (HandActions hand in hands)
        {
            Destroy("xrDestroySpace", hand.GripSpace);
            Destroy("xrDestroySpace", hand.AimSpace);
        }
    }

    private sealed class HandActions
    {
        internal nint GripSpace, AimSpace, Stick, Trigger, Squeeze, Primary, Secondary, StickClick, Haptic;
    }
}
