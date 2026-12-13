using System.Numerics;
using Barotrauma3D.VisualConstraints;
using Pose = Barotrauma3D.VisualConstraints.VisualBallSocket.Pose;

Vector3 axis = VisualBallSocket.JointAxis;
Vector3 offset = axis * 0.45f;
Vector3 anchor = new(2f, 1f, -1f);
Vector3 gravity = new(0f, -9.81f, 0f);
Quaternion frame = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1f, 0f, 2f)), 0.32f);
const float SwingLimit = 0.65f, MinTwist = -0.35f, MaxTwist = 0.55f;

Pose[] baseline = Replay(1);
Require(baseline.SequenceEqual(Replay(8)), "The same tick inputs must replay identically.");
Require(Vector3.Distance(baseline[0].Centre, baseline[25].Centre) > 0.05f, "Gravity should move the tilted body.");
Require(Vector3.Dot(Vector3.Normalize(baseline[^1].Centre - anchor), -Vector3.UnitY) > 0.9999f,
    "The hanging body should settle towards gravity.");
Require(baseline[^1].Sleeping, "The hanging body should sleep at equilibrium.");
Console.WriteLine("Gravity, fixed-tick replay, anchor coincidence and sleeping verified.");

var free = new VisualBallSocket(offset, 0.24f, 0, MathF.PI, -MathF.PI, MathF.PI, 2f);
free.Step(anchor, Quaternion.Identity, Vector3.Zero);
for (int t = 0; t < 10; t++)
{
    Pose freePose = free.Step(anchor, Quaternion.Identity, Vector3.Zero,
        angularImpulse: t == 0 ? new Vector3(5f, -3f, 5f) : default)!.Value;
    if (t == 9) { Require(Angles(freePose.Rotation).Swing > 1f, "Unlimited joint should swing freely."); }
}

foreach (int sign in new[] { -1, 1 })
{
    VisualBallSocket limited = Create();
    limited.Step(anchor, frame, Vector3.Zero);
    float peakSwing = 0, minTwist = 0, maxTwist = 0;
    for (int t = 0; t < 90; t++)
    {
        Vector3 kick = t < 12 ? new Vector3(0.8f, -0.75f * sign, -0.6f) : Vector3.Zero;
        Pose pose = limited.Step(anchor, frame, Vector3.Zero, angularImpulse: kick)!.Value;
        VerifyAnchor(pose, anchor);
        (float swing, float twist) = Angles(Quaternion.Conjugate(frame) * pose.Rotation);
        Require(swing <= SwingLimit + 0.00001f && twist >= MinTwist - 0.00001f && twist <= MaxTwist + 0.00001f,
            "The off-axis move exceeded its swing cone or twist interval.");
        peakSwing = MathF.Max(peakSwing, swing);
        minTwist = MathF.Min(minTwist, twist);
        maxTwist = MathF.Max(maxTwist, twist);
    }
    Require(peakSwing > SwingLimit - 0.001f, "The off-axis swing should reach its limit.");
    Require(sign < 0 ? minTwist < MinTwist + 0.001f : maxTwist > MaxTwist - 0.001f,
        "The impulse should reach the applicable twist endpoint.");
}
Console.WriteLine("Unrestricted swing, off-axis swing clamp and both signed twist endpoints verified.");

var nearWrap = new VisualBallSocket(offset, 0.24f, 0f, SwingLimit, -0.35f, 3.1f, 2f);
nearWrap.Step(anchor, Quaternion.Identity, Vector3.Zero);
for (int tick = 0; tick < 15; tick++)
{
    Pose wrapped = nearWrap.Step(anchor, Quaternion.Identity, Vector3.Zero,
        angularImpulse: tick == 0 ? axis * 24f : default)!.Value;
    float twist = Angles(wrapped.Rotation).Twist;
    Require(twist >= 0 && twist <= 3.10001f, "Crossing the signed-angle branch must stop at the approached limit.");
    if (tick == 14) { Require(twist > 3.099f, "The near-180° endpoint should be reached and held."); }
}
Console.WriteLine("Twist stays at the approached limit across the signed-angle boundary.");

VisualBallSocket lifecycle = Create();
Pose rest = lifecycle.Step(anchor, frame, Vector3.Zero)!.Value;
Pose active = rest;
for (int tick = 0; tick < 60; tick++) { active = lifecycle.Step(anchor, frame, Vector3.Zero)!.Value; }
Require(active.Sleeping, "A resting body should sleep.");
active = lifecycle.Step(anchor, frame, Vector3.Zero, angularImpulse: Vector3.UnitX * 6f)!.Value;
Require(!active.Sleeping && Vector3.Distance(rest.Centre, active.Centre) > 0.02f, "An impulse should wake a sleeping body.");
Pose shifted = lifecycle.Step(anchor + Vector3.UnitX * 0.2f, frame, Vector3.Zero)!.Value;
VerifyAnchor(shifted, anchor + Vector3.UnitX * 0.2f);
Require(MathF.Abs(Quaternion.Dot(shifted.Rotation, frame)) < 0.999f, "Continuous anchor motion should preserve the swing.");
Vector3 movedAnchor = anchor + Vector3.UnitZ * 3f;
Pose teleported = lifecycle.Step(movedAnchor, frame, Vector3.Zero)!.Value;
VerifyRest(teleported, movedAnchor);
VerifyRest(lifecycle.Step(movedAnchor, frame, Vector3.Zero)!.Value, movedAnchor);
lifecycle.Step(movedAnchor, frame, Vector3.Zero, angularImpulse: Vector3.UnitZ * 8f);
Require(lifecycle.Step(movedAnchor, frame, gravity, visible: false) is null, "A culled body should publish no pose.");
Require(lifecycle.Step(anchor, frame, gravity, visible: false) is null, "A culled body should stay suspended.");
VerifyRest(lifecycle.Step(anchor, frame, gravity)!.Value, anchor);
Require(lifecycle.Step(anchor, default, gravity) is null, "Invalid anchor frame should suspend the joint.");
VerifyRest(lifecycle.Step(anchor, frame, gravity)!.Value, anchor);
for (int tick = 0; tick < 70; tick++) { active = lifecycle.Step(anchor, frame, Vector3.Zero)!.Value; }
Require(active.Sleeping && lifecycle.Step(anchor, frame, gravity) is { Sleeping: false }, "Changed local gravity should wake the body.");
Console.WriteLine("Impulse and gravity wake, cull/re-entry and teleport resets verified.");

Pose[] Replay(int ticksPerBatch)
{
    Pose[] poses = new Pose[480];
    VisualBallSocket joint = Create();
    for (int batch = 0; batch < poses.Length; batch += ticksPerBatch)
    {
        for (int tick = batch; tick < batch + ticksPerBatch; tick++)
        {
            poses[tick] = joint.Step(anchor, frame, gravity)!.Value;
            VerifyAnchor(poses[tick], anchor);
        }
    }
    return poses;
}

VisualBallSocket Create() => new(offset, 0.24f, 3f, SwingLimit, MinTwist, MaxTwist, 2f);

(float Swing, float Twist) Angles(Quaternion rotation)
{
    Vector3 direction = Vector3.Transform(axis, rotation);
    float swing = MathF.Atan2(Vector3.Cross(axis, direction).Length(), Vector3.Dot(axis, direction));
    float axial = Vector3.Dot(axis, new Vector3(rotation.X, rotation.Y, rotation.Z));
    float twist = MathF.IEEERemainder(2f * MathF.Atan2(axial, rotation.W), 2f * MathF.PI);
    return (swing, twist);
}

void VerifyAnchor(Pose pose, Vector3 expected)
{
    Vector3 movingPivot = pose.Centre - Vector3.Transform(offset, pose.Rotation);
    Require(Vector3.Distance(movingPivot, expected) < 0.000002f, "The body pivot separated from its anchor.");
}

void VerifyRest(Pose pose, Vector3 expected)
{
    VerifyAnchor(pose, expected);
    Require(MathF.Abs(Quaternion.Dot(frame, pose.Rotation)) > 0.999999f && !pose.Sleeping, "Body did not rebind at rest.");
}

static void Require(bool condition, string message)
{
    if (!condition) { throw new InvalidOperationException(message); }
}
