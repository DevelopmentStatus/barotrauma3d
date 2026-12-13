using System.Numerics;
using Barotrauma3D.VisualConstraints;

const float Limit = 0.6f;
const float FirstLength = 0.30f;
const float SecondLength = 0.18f;

Quaternion[] baseline = RunChain(1, out float peakFirst, out float peakSecond);
foreach (int ticksPerBatch in new[] { 2, 4, 8 })
{
    Require(baseline.SequenceEqual(RunChain(ticksPerBatch, out _, out _)),
        $"Chain differed when replayed in batches of {ticksPerBatch} simulation ticks.");
}
Require(peakFirst > 0.15f && peakSecond > 0.05f, "The turn should drive both bones.");
Require(MathF.Abs(Angle(baseline[^2])) < 0.0001f && MathF.Abs(Angle(baseline[^1])) < 0.0001f,
    "Both bones should settle at their primary pose.");
Console.WriteLine($"Chain peaks: first {peakFirst:F3} rad, second {peakSecond:F3} rad. Length and settling verified.");

BoneSpring active = CreateSpring();
BoneSpring idle = CreateSpring();
Require(active.Step(Vector3.Zero, 0) == Quaternion.Identity, "First tick must bind at the primary pose.");
idle.Step(Vector3.Zero, 0);
Require(Angle(active.Step(Vector3.Zero, 1.2f)) < -0.15f, "Turns should produce visible lag.");
Require(idle.Step(Vector3.Zero, 0) == Quaternion.Identity, "Spring state leaked between instances.");
Vector3 teleported = new(3, 0, 0);
Require(active.Step(teleported, -2) == Quaternion.Identity, "Teleport should clear displacement.");
Require(active.Step(teleported, -2) == Quaternion.Identity, "Teleport should clear angular velocity.");
active.Step(teleported, -1.6f);
active.Reset();
Require(active.Step(teleported, -1.6f) == Quaternion.Identity, "Rebinding should clear spring history.");
active.Step(teleported, -1.4f);
Require(active.Step(new Vector3(float.NaN), -1.4f) == Quaternion.Identity, "Invalid input must clear history.");
Require(active.Step(teleported, -1.4f) == Quaternion.Identity, "Valid input must rebind following an invalid sample.");
active.Reset();
active.Step(Vector3.Zero, MathF.PI - 0.02f);
float wrappedCorrection = Angle(active.Step(Vector3.Zero, -MathF.PI + 0.02f));
Require(wrappedCorrection is < -0.01f and > -0.04f, "Angle wrap should follow the short turn.");
Console.WriteLine("Fixed-tick replay, instance isolation, teleport, rebind, invalid samples and angle wrap verified.");

Vector3 localAxis = Vector3.Normalize(new Vector3(1, 2, 0));
BoneSpring tilted = new(localAxis * 2, 2.25f, 0.6f, Limit, 2);
Quaternion rest = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.8f);
tilted.Step(Vector3.Zero, 0);
Quaternion correction = tilted.Step(Vector3.Zero, 0.5f);
Require(correction != Quaternion.Identity && MathF.Abs(correction.Length() - 1) < 0.000001f,
    "A non-cardinal axis should produce a unit rotation.");
Require(Vector3.Distance(Vector3.Transform(localAxis, rest * correction),
        Vector3.Transform(localAxis, rest)) < 0.000001f,
    "The spring axis should remain fixed in the rotated bone's local frame.");
Console.WriteLine("Non-cardinal spring axis verified on a rotated bone.");

static Quaternion[] RunChain(int ticksPerBatch, out float peakFirst, out float peakSecond)
{
    const int tickCount = 240;
    BoneSpring first = CreateSpring();
    BoneSpring second = CreateSpring();
    Quaternion[] corrections = new Quaternion[tickCount * 2];
    peakFirst = peakSecond = 0;
    Vector3 root = new(2, -1, 3);
    for (int batch = 0; batch < tickCount; batch += ticksPerBatch)
    {
        for (int tick = batch; tick < batch + ticksPerBatch; tick++)
        {
            float primary = tick is >= 12 and < 48 ? 0.9f : 0;
            Quaternion firstCorrection = first.Step(root, primary);
            Quaternion firstWorldRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, primary) * firstCorrection;
            const float SecondRestAngle = 0.25f;
            float secondPrimary = primary + Angle(firstCorrection) + SecondRestAngle;
            Quaternion secondCorrection = second.Step(root, secondPrimary);
            Quaternion secondWorldRotation = firstWorldRotation
                * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, SecondRestAngle) * secondCorrection;
            corrections[2 * tick] = firstCorrection;
            corrections[2 * tick + 1] = secondCorrection;
            peakFirst = MathF.Max(peakFirst, MathF.Abs(Angle(firstCorrection)));
            peakSecond = MathF.Max(peakSecond, MathF.Abs(Angle(secondCorrection)));
            Require(peakFirst <= Limit + 0.000001f && peakSecond <= Limit + 0.000001f, "Angular limit exceeded.");

            Vector3 joint = root + Vector3.Transform(Vector3.UnitX * FirstLength, firstWorldRotation);
            Vector3 tip = joint + Vector3.Transform(Vector3.UnitX * SecondLength, secondWorldRotation);
            Require(MathF.Abs(Vector3.Distance(root, joint) - FirstLength) < 0.000001f, "First bone length changed.");
            Require(MathF.Abs(Vector3.Distance(joint, tip) - SecondLength) < 0.000001f, "Second bone length changed.");
            if (tick == 0)
            {
                Vector3 restTip = root + Vector3.UnitX * FirstLength
                    + new Vector3(MathF.Cos(SecondRestAngle), MathF.Sin(SecondRestAngle), 0) * SecondLength;
                Require(Vector3.Distance(tip, restTip) < 0.000001f, "Chain did not initialize at its authored rest transform.");
            }
        }
    }
    return corrections;
}

static BoneSpring CreateSpring() => new(Vector3.UnitZ, 2.25f, 0.6f, Limit, 2);
static float Angle(Quaternion rotation) => 2 * MathF.Atan2(rotation.Z, rotation.W);

static void Require(bool condition, string message)
{
    if (!condition) { throw new InvalidOperationException(message); }
}
