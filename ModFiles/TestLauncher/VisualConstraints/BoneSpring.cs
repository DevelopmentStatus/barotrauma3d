using System.Numerics;

namespace Barotrauma3D.VisualConstraints;

/// <summary>
/// A visual angular spring about one authored bone-local axis. Own one instance per driven
/// bone per rig, and call Step once per simulation tick after resolving the primary pose.
/// </summary>
internal sealed class BoneSpring
{
    internal const double TickSeconds = 1.0 / 60.0;

    private readonly Vector3 axis;
    private readonly double stiffness;
    private readonly double velocityRetention;
    private readonly double maximumAngle;
    private readonly double teleportDistance;
    private bool initialized;
    private Vector3 previousRoot;
    private float previousPrimaryAngle;
    private double displacement;
    private double velocity;

    internal BoneSpring(Vector3 localAxis, float frequencyHz, float dampingRatio,
        float maxAngleRadians, float teleportMetres)
    {
        float axisLength = localAxis.Length();
        if (!float.IsFinite(axisLength) || axisLength <= 0.000001f)
        {
            throw new ArgumentOutOfRangeException(nameof(localAxis));
        }
        if (!(frequencyHz is > 0 and <= 5)) { throw new ArgumentOutOfRangeException(nameof(frequencyHz)); }
        if (!(dampingRatio is > 0 and <= 2)) { throw new ArgumentOutOfRangeException(nameof(dampingRatio)); }
        if (!(maxAngleRadians is > 0 and <= MathF.PI))
        {
            throw new ArgumentOutOfRangeException(nameof(maxAngleRadians));
        }
        if (!float.IsFinite(teleportMetres) || teleportMetres <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(teleportMetres));
        }

        axis = localAxis / axisLength;
        double angularFrequency = 2 * Math.PI * frequencyHz;
        stiffness = angularFrequency * angularFrequency;
        velocityRetention = Math.Exp(-2 * dampingRatio * angularFrequency * TickSeconds);
        maximumAngle = maxAngleRadians;
        teleportDistance = teleportMetres;
    }

    /// <param name="rootMetres">Rig root position in a consistent simulation frame.</param>
    /// <param name="primaryAngle">Resolved heading around the spring axis in that frame, in radians.</param>
    /// <returns>Bone-local correction. Compose as primary local rotation times correction.</returns>
    internal Quaternion Step(Vector3 rootMetres, float primaryAngle)
    {
        if (!float.IsFinite(rootMetres.X) || !float.IsFinite(rootMetres.Y)
            || !float.IsFinite(rootMetres.Z) || !float.IsFinite(primaryAngle))
        {
            Reset();
            return Quaternion.Identity;
        }
        if (!initialized || Vector3.Distance(previousRoot, rootMetres) > teleportDistance)
        {
            Reset();
            initialized = true;
            previousRoot = rootMetres;
            previousPrimaryAngle = primaryAngle;
            return Quaternion.Identity;
        }

        // Keep the previous heading when the primary pose turns, then spring toward the new pose.
        double turn = Math.IEEERemainder((double)primaryAngle - previousPrimaryAngle, 2 * Math.PI);
        previousRoot = rootMetres;
        previousPrimaryAngle = primaryAngle;
        displacement = Math.Clamp(displacement - turn, -maximumAngle, maximumAngle);
        velocity = velocityRetention * velocity - stiffness * displacement * TickSeconds;
        double next = displacement + velocity * TickSeconds;
        displacement = Math.Clamp(next, -maximumAngle, maximumAngle);
        if (next != displacement) { velocity = 0; }
        return Quaternion.CreateFromAxisAngle(axis, (float)displacement);
    }

    internal void Reset()
    {
        initialized = false;
        displacement = 0;
        velocity = 0;
    }
}
