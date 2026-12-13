using System.Numerics;

namespace Barotrauma3D.VisualConstraints;

/// <summary>One cosmetic rigid body suspended from a kinematic anchor with fixed 60 Hz ticks.</summary>
internal sealed class VisualBallSocket
{
    private const float TickSeconds = 1f / 60f;
    private const float MaxAngularSpeed = 24f;
    private const float SleepSpeed = 0.01f;
    private const int SleepTicks = 45;
    internal static readonly Vector3 JointAxis = -Vector3.UnitY;

    private readonly Vector3 pivotToCentre;
    private readonly float inverseInertiaPerMass;
    private readonly float velocityRetention;
    private readonly float swingLimit;
    private readonly float minimumTwist;
    private readonly float maximumTwist;
    private readonly float teleportDistance;
    private Vector3 previousAnchor;
    private Vector3 localGravity;
    private Quaternion orientation = Quaternion.Identity;
    private Vector3 velocity;
    private float previousTwist;
    private int quietTicks;
    private bool bound;

    internal readonly record struct Pose(Vector3 Centre, Quaternion Rotation, bool Sleeping);

    internal VisualBallSocket(Vector3 pivotToCentre, float inertiaPerMass, float damping,
        float swingRadians, float minimumTwistRadians, float maximumTwistRadians, float teleportMetres)
    {
        if (!Finite(pivotToCentre) || !float.IsFinite(pivotToCentre.LengthSquared()))
        {
            throw new ArgumentOutOfRangeException(nameof(pivotToCentre));
        }
        if (!float.IsFinite(inertiaPerMass) || inertiaPerMass < 0.001f)
        {
            throw new ArgumentOutOfRangeException(nameof(inertiaPerMass));
        }
        if (!float.IsFinite(damping) || damping < 0) { throw new ArgumentOutOfRangeException(nameof(damping)); }
        if (!(swingRadians is > 0 and <= MathF.PI)) { throw new ArgumentOutOfRangeException(nameof(swingRadians)); }
        if (!(minimumTwistRadians is >= -MathF.PI and <= 0 && maximumTwistRadians is >= 0 and <= MathF.PI)
            || (minimumTwistRadians == maximumTwistRadians))
        {
            throw new ArgumentOutOfRangeException(nameof(minimumTwistRadians), "The signed twist interval must include zero and have positive width.");
        }
        if (!float.IsFinite(teleportMetres) || teleportMetres <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(teleportMetres));
        }
        this.pivotToCentre = pivotToCentre;
        inverseInertiaPerMass = 1f / inertiaPerMass;
        velocityRetention = MathF.Exp(-damping * TickSeconds);
        swingLimit = swingRadians;
        minimumTwist = minimumTwistRadians;
        maximumTwist = maximumTwistRadians;
        teleportDistance = teleportMetres;
    }

    /// <summary>
    /// Advance one tick. Anchor and gravity share a simulation frame. Optional angular impulse is
    /// already divided by inertia and expressed in the anchor frame (radians per second).
    /// A hidden body publishes no pose. Its first visible tick binds at rest.
    /// </summary>
    internal Pose? Step(Vector3 anchor, Quaternion anchorRotation, Vector3 gravity,
        bool visible = true, Vector3 angularImpulse = default)
    {
        float anchorRotationLength = anchorRotation.LengthSquared();
        if (!visible || !Finite(anchor) || !Finite(gravity) || !Finite(angularImpulse)
            || !float.IsFinite(anchorRotationLength) || anchorRotationLength < 1e-8f)
        {
            Reset();
            return null;
        }

        anchorRotation = Quaternion.Normalize(anchorRotation);
        Vector3 nextGravity = Vector3.Transform(gravity, Quaternion.Conjugate(anchorRotation));
        if (!bound || Vector3.Distance(anchor, previousAnchor) > teleportDistance)
        {
            Reset();
            bound = true;
            previousAnchor = anchor;
            localGravity = nextGravity;
            return WorldPose(anchor, anchorRotation);
        }

        previousAnchor = anchor;
        if (angularImpulse != Vector3.Zero || Vector3.DistanceSquared(nextGravity, localGravity) > 1e-6f)
        {
            quietTicks = 0;
        }
        if (quietTicks >= SleepTicks) { return WorldPose(anchor, anchorRotation); }
        localGravity = nextGravity;

        Vector3 arm = Vector3.Transform(pivotToCentre, orientation);
        Vector3 acceleration = Vector3.Cross(arm, localGravity) * inverseInertiaPerMass;
        velocity = velocity * velocityRetention + acceleration * TickSeconds + angularImpulse;
        float speed = velocity.Length();
        if (!float.IsFinite(speed))
        {
            Reset();
            return null;
        }
        if (speed > 1e-6f)
        {
            Quaternion step = Quaternion.CreateFromAxisAngle(velocity / speed, MathF.Min(speed, MaxAngularSpeed) * TickSeconds);
            velocity *= MathF.Min(1f, MaxAngularSpeed / speed);
            orientation = Constrain(Quaternion.Normalize(step * orientation));
        }
        quietTicks = velocity.LengthSquared() < SleepSpeed * SleepSpeed ? quietTicks + 1 : 0;
        if (quietTicks >= SleepTicks) { velocity = Vector3.Zero; }
        return WorldPose(anchor, anchorRotation);
    }

    internal void Reset()
    {
        bound = false;
        orientation = Quaternion.Identity;
        velocity = Vector3.Zero;
        previousTwist = 0f;
        quietTicks = 0;
    }

    private Pose WorldPose(Vector3 anchor, Quaternion anchorRotation)
    {
        Quaternion rotation = Quaternion.Normalize(anchorRotation * orientation);
        return new Pose(anchor + Vector3.Transform(pivotToCentre, rotation), rotation, quietTicks >= SleepTicks);
    }

    private Quaternion Constrain(Quaternion rotation)
    {
        float axial = Vector3.Dot(new Vector3(rotation.X, rotation.Y, rotation.Z), JointAxis);
        float length = MathF.Sqrt(axial * axial + rotation.W * rotation.W);
        // At a 180° swing there is no unique twist. Use zero as the reference for the decomposition.
        Quaternion twist = length > 1e-6f ? new Quaternion(JointAxis * (axial / length), rotation.W / length) : Quaternion.Identity;
        Quaternion swing = rotation * Quaternion.Conjugate(twist);
        if (swing.W < 0f) { swing = Quaternion.Negate(swing); }
        Vector3 swingVector = new(swing.X, swing.Y, swing.Z);
        float swingAngle = 2f * MathF.Atan2(swingVector.Length(), swing.W);
        if (swingAngle > swingLimit)
        {
            Vector3 outward = Vector3.Normalize(swingVector);
            swing = Quaternion.CreateFromAxisAngle(outward, swingLimit);
            velocity -= outward * MathF.Max(0f, Vector3.Dot(velocity, outward));
        }

        float twistAngle = length > 1e-6f ? SignedTwist(rotation) : 0f;
        if (minimumTwist > -MathF.PI || maximumTwist < MathF.PI)
        {
            twistAngle = previousTwist + MathF.IEEERemainder(twistAngle - previousTwist, 2f * MathF.PI);
        }
        float limitedTwist = Math.Clamp(twistAngle, minimumTwist, maximumTwist);
        previousTwist = limitedTwist;
        if (limitedTwist != twistAngle)
        {
            // The twist rate follows the bisector of the reference and swung axes.
            Vector3 bisector = JointAxis + Vector3.Transform(JointAxis, swing);
            if (bisector.LengthSquared() > 1e-8f)
            {
                Vector3 outward = Vector3.Normalize(bisector) * MathF.Sign(twistAngle - limitedTwist);
                velocity -= outward * MathF.Max(0f, Vector3.Dot(velocity, outward));
            }
            twist = Quaternion.CreateFromAxisAngle(JointAxis, limitedTwist);
        }
        return Quaternion.Normalize(swing * twist);
    }

    private static float SignedTwist(Quaternion rotation) =>
        MathF.IEEERemainder(2f * MathF.Atan2(Vector3.Dot(new Vector3(rotation.X, rotation.Y, rotation.Z), JointAxis),
            rotation.W), 2f * MathF.PI);

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
