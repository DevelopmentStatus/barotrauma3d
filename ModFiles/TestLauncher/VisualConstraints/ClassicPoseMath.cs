using System.Numerics;

namespace Barotrauma3D.VisualConstraints;

/// <summary>Classic's standing hold placement and untracked two-bone arm solve, shared with Studio.</summary>
internal static class ClassicPoseMath
{
    internal const float ArmSpread = 0.03f;
    internal const float EyeForward = 0.09f, EyeUp = 0.03f, EyeOutLookingDown = 0.15f;

    internal readonly record struct Arm(Vector3 Shoulder, Vector3 Forearm, Vector3 Wrist, Vector3 Palm);
    internal readonly record struct ArmPose(Matrix4x4 Upper, Matrix4x4 Lower, Matrix4x4 Hand, Vector3 Palm);

    internal static Matrix4x4 Instrument(Vector3 centre, Vector3 eye, Vector3 forward, Vector3 right, bool firstPerson, float scale,
        Vector3 holdOffset = default)
    {
        Vector3 level = Normal(new Vector3(forward.X, 0f, forward.Z), forward);
        Vector3 up = Normal(-right * 0.8f + Vector3.UnitY * 0.55f + level * 0.15f, Vector3.UnitY);
        Vector3 side = Normal(-level - up * Vector3.Dot(-level, up), -level);
        Vector3 along = Vector3.Cross(up, side);
        var pose = new Matrix4x4(along.X, along.Y, along.Z, 0f, up.X, up.Y, up.Z, 0f,
            side.X, side.Y, side.Z, 0f, 0f, 0f, 0f, 1f);
        pose = Matrix4x4.CreateScale(scale) * pose;
        Vector3 target = eye + Vector3.UnitY * ((firstPerson ? -0.46f : -0.40f) + holdOffset.Y) +
            level * ((firstPerson ? 0.30f : 0.26f) + holdOffset.Z) + right * (0.03f + holdOffset.X);
        pose.Translation = target - Vector3.TransformNormal(centre, pose);
        return pose;
    }

    /// <summary>How much farther from the eye a held item sits in third person.</summary>
    internal const float ThirdPersonReach = 0.10f;

    /// <summary>
    /// The resting (not aiming) view-model offset from the eye (right, up, forward) and pitch in degrees for a hold kind
    /// named as Classic's HoldKind: Pistol, Rifle, Tool, Flashlight, Melee, Scooter, Consumable or anything else.
    /// </summary>
    internal static (Vector3 Offset, float Pitch) HipHold(string kind, bool bothHands) => kind switch
    {
        "Pistol" => (new Vector3(0.15f, -0.19f, 0.36f), 0f),
        "Rifle" => (new Vector3(0.16f, -0.23f, 0.36f), 0f),
        "Tool" => (new Vector3(bothHands ? 0.10f : 0.15f, -0.23f, 0.32f), -4f),
        "Flashlight" => (new Vector3(0.17f, -0.19f, 0.34f), 0f),
        "Melee" => (new Vector3(0.19f, -0.20f, 0.34f), 40f),
        "Scooter" => (new Vector3(0f, -0.12f, 0.44f), 0f),
        "Consumable" => (new Vector3(0.16f, -0.18f, 0.32f), -10f),
        _ => (bothHands ? new Vector3(0f, -0.24f, 0.40f) : new Vector3(0.17f, -0.19f, 0.34f), -10f),
    };

    /// <summary>
    /// A resting view-model placement: <paramref name="anchor"/> (item space) put at the hip-hold offset from the eye.
    /// <paramref name="side"/> is -1 for a one-handed item in the left hand, which mirrors the offset to the left.
    /// </summary>
    internal static Matrix4x4 HipViewModel(string kind, Vector3 anchor, Vector3 eye, Vector3 forward, Vector3 right, Vector3 up,
        float side, bool firstPerson, bool bothHands, Vector3 holdOffset = default)
    {
        (Vector3 offset, float pitch) = HipHold(kind, bothHands);
        offset += holdOffset;
        offset.Z += firstPerson ? 0f : ThirdPersonReach;
        offset.X *= side;
        float radians = pitch * (MathF.PI / 180f);
        Vector3 itemForward = forward * MathF.Cos(radians) + up * MathF.Sin(radians);
        Vector3 itemUp = up * MathF.Cos(radians) - forward * MathF.Sin(radians);
        Vector3 itemRight = Vector3.Cross(itemForward, itemUp);
        var pose = new Matrix4x4(itemForward.X, itemForward.Y, itemForward.Z, 0f, itemUp.X, itemUp.Y, itemUp.Z, 0f,
            itemRight.X, itemRight.Y, itemRight.Z, 0f, 0f, 0f, 0f, 1f);
        Vector3 target = eye + right * offset.X + up * offset.Y + forward * offset.Z;
        pose.Translation = target - Vector3.TransformNormal(anchor, pose);
        return pose;
    }

    internal static Vector3 StandingEyeOffset(Vector3 heading, float lookDown) =>
        heading * (EyeForward + EyeOutLookingDown * lookDown) + Vector3.UnitY * EyeUp;

    internal static Vector3 ArmPole(Vector3 up, Vector3 right, Vector3 forward, float outward) =>
        -up + right * (0.55f * outward) - forward * 0.25f;

    internal static bool TrySolveArm(Arm arm, float scale, Vector3 shoulder, Vector3 grip, Vector3 fingers,
        Vector3 side, Vector3 pole, out ArmPose pose, Vector3? polePoint = null)
    {
        pose = default;
        float upper = Vector3.Distance(arm.Shoulder, arm.Forearm) * scale;
        float lower = Vector3.Distance(arm.Forearm, arm.Wrist) * scale;
        float palm = Vector3.Distance(arm.Wrist, arm.Palm) * scale;
        if (upper < 1e-4f || lower < 1e-4f) { return false; }
        fingers = Normal(fingers, Vector3.UnitX);
        Vector3 toWrist = grip - fingers * palm - shoulder;
        float distance = toWrist.Length();
        Vector3 along = distance > 1e-5f ? toWrist / distance : -Vector3.UnitY;
        float margin = MathF.Min(upper, lower) * 0.03f;
        distance = Math.Clamp(distance, MathF.Abs(upper - lower) + margin, upper + lower - margin);
        Vector3 wrist = shoulder + along * distance;
        float a = (upper * upper - lower * lower + distance * distance) / (2f * distance);
        float h = MathF.Sqrt(MathF.Max(0f, upper * upper - a * a));
        if (polePoint is { } point)
        {
            Vector3 offset = point - shoulder;
            Vector3 projected = offset - along * Vector3.Dot(offset, along);
            if (projected.LengthSquared() > 1e-8f) { pole = projected; }
        }
        pole = Normal(pole - along * Vector3.Dot(pole, along),
            Normal(Vector3.Cross(along, Vector3.UnitZ), Vector3.UnitY));
        Vector3 elbow = shoulder + along * a + pole * h;
        Vector3 bend = Vector3.Cross(pole, along);
        Matrix4x4 hand = Place(arm.Wrist, arm.Palm - arm.Wrist, scale, wrist, fingers, side);
        pose = new ArmPose(Place(arm.Shoulder, arm.Forearm - arm.Shoulder, scale, shoulder, elbow - shoulder, bend),
            Place(arm.Forearm, arm.Wrist - arm.Forearm, scale, elbow, wrist - elbow, bend),
            hand, Vector3.Transform(arm.Palm, hand));
        return true;
    }

    private static Matrix4x4 Place(Vector3 head, Vector3 modelAlong, float scale, Vector3 at, Vector3 along, Vector3 side) =>
        Matrix4x4.CreateTranslation(-head) * Matrix4x4.CreateScale(scale) *
        Matrix4x4.Transpose(Frame(modelAlong, Vector3.UnitZ)) * Frame(along, side) * Matrix4x4.CreateTranslation(at);

    private static Matrix4x4 Frame(Vector3 along, Vector3 side)
    {
        Vector3 x = Normal(along, Vector3.UnitX);
        Vector3 z = Normal(side - x * Vector3.Dot(side, x), Normal(Vector3.Cross(x, Vector3.UnitY), Vector3.UnitZ));
        Vector3 y = Vector3.Cross(z, x);
        return new Matrix4x4(x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, z.X, z.Y, z.Z, 0f, 0f, 0f, 0f, 1f);
    }

    internal static Vector3 Normal(Vector3 value, Vector3 fallback) =>
        value.LengthSquared() > 1e-10f ? Vector3.Normalize(value) : fallback;
}
