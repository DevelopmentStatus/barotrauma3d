using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Visual yaw of the local 3D body, in the camera's convention (radians, 0 = +X, π/2 = +Z). Barotrauma itself
/// only has a left/right facing, so this never feeds back into the game. Standing in first person, the view can
/// turn up to <see cref="LimitDegrees"/> from the body before the body is dragged along at the edge of that cone.
/// While moving in first person, the body eases back to the view. Third person uses the direction of travel.
/// </summary>
internal sealed class BodyYaw
{
    internal const float DefaultLimitDegrees = 60f;
    private const float TurnRate = 9f;

    private float target;
    private float shown;

    /// <summary>Half-width of the first-person standing cone in degrees. 0 locks the body to the view.</summary>
    internal float LimitDegrees { get; set; } = DefaultLimitDegrees;
    internal float Shown => shown;

    /// <summary>The target from before <see cref="UpdateFacing"/> took over, restored by <see cref="EndFacing"/>.</summary>
    private float? beforeFacing;

    internal void Reset(float yaw)
    {
        target = shown = WrapPi(yaw);
        beforeFacing = null;
    }

    /// <summary>Turns towards a fixed heading (a machine being operated), remembering the previous target.</summary>
    internal void UpdateFacing(float yaw, float elapsed)
    {
        beforeFacing ??= target;
        target = WrapPi(yaw);
        EaseToTarget(elapsed);
    }

    /// <summary>Hands the body back to the heading it had before <see cref="UpdateFacing"/>; it then eases there.</summary>
    internal void EndFacing()
    {
        if (beforeFacing is not float previous) { return; }
        target = previous;
        beforeFacing = null;
    }

    internal void UpdateFirstPerson(float viewYaw, bool moving, float limitDegrees, float elapsed)
    {
        viewYaw = WrapPi(viewYaw);
        if (limitDegrees <= 0f)
        {
            Reset(viewYaw);
            return;
        }
        if (moving) { target = viewYaw; }
        else
        {
            float limit = MathHelper.ToRadians(limitDegrees);
            float difference = WrapPi(viewYaw - target);
            if (MathF.Abs(difference) > limit) { target = WrapPi(viewYaw - MathF.Sign(difference) * limit); }
        }
        EaseToTarget(elapsed);
    }

    internal void UpdateThirdPerson(float? travelYaw, float elapsed)
    {
        if (travelYaw is float heading) { target = heading; }
        EaseToTarget(elapsed);
    }

    internal void LimitShown(float viewYaw, float limitDegrees)
    {
        float limit = MathHelper.ToRadians(limitDegrees);
        shown = WrapPi(viewYaw + Math.Clamp(WrapPi(shown - viewYaw), -limit, limit));
    }

    private void EaseToTarget(float elapsed)
    {
        float step = MathF.Min(1f, Math.Clamp(elapsed, 0f, 0.1f) * TurnRate);
        shown = WrapPi(shown + WrapPi(target - shown) * step);
    }

    internal static float WrapPi(float angle)
    {
        angle %= MathF.Tau;
        if (angle > MathF.PI) { angle -= MathF.Tau; }
        else if (angle <= -MathF.PI) { angle += MathF.Tau; }
        return angle;
    }
}
