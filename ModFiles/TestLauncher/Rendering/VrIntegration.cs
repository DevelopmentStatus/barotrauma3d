using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>Versioned entry point for the separate Windows VR client.</summary>
public static class VrIntegration
{
    public const int Version = 1;

    internal static Action<GraphicsDevice, Matrix, Action<Matrix, Matrix, RenderTarget2D>>? Frame { get; private set; }
    internal static Action<GraphicsDevice, Matrix, Matrix>? Overlay { get; private set; }
    internal static Input State { get; private set; }
    internal static (object? Left, object? Right, Vector2 Offset) Belt { get; private set; }
    internal static float? BodyYaw { get; private set; }
    internal static Vector2? PanelPointer { get; private set; }
    public static Matrix? Waist { get; internal set; }
    public static Texture2D? StationFeed { get; internal set; }
    public static (Matrix? Left, Matrix? Right) Forearms { get; internal set; }
    internal static bool Active => Frame is not null;
    internal static bool ReadyToInteract => Active && State.Focused && !State.Panel;

    public static void Connect(Action<GraphicsDevice, Matrix, Action<Matrix, Matrix, RenderTarget2D>>? frame,
        Action<GraphicsDevice, Matrix, Matrix>? overlay)
    {
        Frame = frame;
        Overlay = frame is null ? null : overlay;
        State = default;
        Belt = default;
        BodyYaw = null;
        PanelPointer = null;
        Waist = null;
        StationFeed = null;
        Forearms = default;
    }

    public static void SetInput(Vector2 move, Vector3? swim, Matrix? aim, Matrix? leftHand, Matrix? rightHand, int buttons, int? climb)
        => State = new Input(move, swim, aim, leftHand, rightHand, (Buttons)buttons, climb);

    public static bool NearLadder => SmokeRenderer.VrLadderAvailable;
    public static Vector3? LadderRung(Vector3 hand) => SmokeRenderer.FindVrRung(hand);
    public static (string Label, Vector3 Position, bool Reachable)? Prompt => SmokeRenderer.VrPrompt;
    public static (Vector3 Position, float Remaining)? RepairTarget(Matrix aim) => SmokeRenderer.FindVrRepairTarget(aim);
    public static Vector3 LimitHand(Vector3 origin, Vector3 target) => SmokeRenderer.ClampVrReach(origin, target);
    public static void SetBelt(object? left, object? right, Vector2 offset) => Belt = (left, right, offset);
    public static void SetBodyYaw(float? yaw) => BodyYaw = yaw;
    public static void SetPanelPointer(Vector2? pointer) => PanelPointer = pointer;

    [Flags]
    internal enum Buttons { Focus = 1, Panel = 2, Select = 4, Use = 8, Aim = 16, Crouch = 32, DropLadder = 64 }

    internal readonly record struct Input(Vector2 Move, Vector3? Swim, Matrix? AimPose, Matrix? LeftHand,
        Matrix? RightHand, Buttons Flags, int? Climb)
    {
        internal bool Focused => Flags.HasFlag(Buttons.Focus);
        internal bool Panel => Flags.HasFlag(Buttons.Panel);
        internal bool Has(Buttons button) => (Flags & button) != 0;
    }
}
