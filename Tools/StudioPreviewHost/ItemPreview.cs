using System.Numerics;
using System.Text.Json;
using Barotrauma3D.VisualConstraints;

/// <summary>
/// Studio's character preview for any held item: Classic's resting placement for the item's hold kind, in one or
/// both hands, with each stock arm solved onto its authored grip (or the vanilla handle the game would use).
/// </summary>
internal static class ItemPreview
{
    internal static object Sample(int id, JsonElement request)
    {
        bool first = request.GetProperty("firstPerson").GetBoolean();
        float pitch = request.GetProperty("pitch").GetSingle();
        float scale = request.GetProperty("scale").GetSingle();
        if (!float.IsFinite(pitch) || pitch is < -80f or > 10f || !float.IsFinite(scale) || scale is < 0.1f or > 5f)
        {
            throw new InvalidDataException("Preview pitch or standing body scale is out of range.");
        }
        if (!first) { pitch = 0f; }
        float radians = pitch * (MathF.PI / 180f);
        Vector3 forward = new(MathF.Cos(radians), MathF.Sin(radians), 0f);
        Vector3 right = Vector3.UnitZ;
        Vector3 up = Vector3.Cross(right, forward);
        Vector3 head = Point(request.GetProperty("head")) * scale;
        Vector3 eye = first
            ? head + ClassicPoseMath.StandingEyeOffset(Vector3.UnitX, MathF.Max(0f, -forward.Y)) : head;
        Vector3 offset = request.TryGetProperty("holdOffset", out JsonElement authoredOffset) ? Point(authoredOffset) : Vector3.Zero;
        if (MathF.Abs(offset.X) > 2f || MathF.Abs(offset.Y) > 2f || MathF.Abs(offset.Z) > 2f)
        {
            throw new InvalidDataException("Hold offsets must be within two metres per axis.");
        }
        string kind = request.GetProperty("holdKind").GetString() ?? "";
        string hands = request.GetProperty("hands").GetString() ?? "";
        if (hands is not ("both" or "left" or "right"))
        {
            throw new InvalidDataException("Hands must be both, left or right.");
        }
        bool bothHands = hands == "both";
        // Index 0 is the left arm, 1 the right, as in Classic: the right hand takes handle 1, the left handle 2.
        JsonElement anchorList = request.GetProperty("anchors");
        if (anchorList.GetArrayLength() != 2) { throw new InvalidDataException("Expected the left and right vanilla handles."); }
        Vector3[] anchors = [Point(anchorList[0]), Point(anchorList[1])];
        float side = hands == "left" ? -1f : 1f;
        Matrix4x4 item = kind == "Instrument"
            ? ClassicPoseMath.Instrument(Point(request.GetProperty("centre")), eye, forward, right, first, 1f, offset)
            : ClassicPoseMath.HipViewModel(kind, side < 0f ? anchors[0] : anchors[1], eye, forward, right, up, side, first,
                bothHands, offset);
        if (request.TryGetProperty("itemMotion", out JsonElement motion) && motion.ValueKind != JsonValueKind.Null)
        {
            float size = motion.GetProperty("size").GetSingle();
            Vector3 rotation = Point(motion.GetProperty("rotation"), 8 * MathF.PI * MathF.Sqrt(3));
            Vector3 translation = Point(motion.GetProperty("position"));
            if (!(size is >= 0.1f and <= 4f) || MathF.Abs(translation.X) > 4 || MathF.Abs(translation.Y) > 4
                || MathF.Abs(translation.Z) > 4 || MathF.Abs(rotation.X) > 8 * MathF.PI
                || MathF.Abs(rotation.Y) > 8 * MathF.PI || MathF.Abs(rotation.Z) > 8 * MathF.PI)
            {
                throw new InvalidDataException("Item motion size, position or rotation is outside its range.");
            }
            item = new ItemMotionPose(translation, rotation, size).Apply(item);
        }
        Vector3 itemForward = ClassicPoseMath.Normal(new(item.M11, item.M12, item.M13), Vector3.UnitX);
        Vector3 itemUp = ClassicPoseMath.Normal(new(item.M21, item.M22, item.M23), Vector3.UnitY);
        Vector3 itemSide = ClassicPoseMath.Normal(new(item.M31, item.M32, item.M33), Vector3.UnitZ);
        Vector3 fingers = ClassicPoseMath.Normal(itemForward * 0.85f - itemUp * 0.25f, itemForward);
        JsonElement arms = request.GetProperty("arms"), targets = request.GetProperty("targets");
        if (arms.GetArrayLength() != 2 || targets.GetArrayLength() != 2)
        {
            throw new InvalidDataException("An item preview needs the stock left and right arms and one optional target per arm.");
        }
        Vector3? Authored(int arm) => targets[arm].ValueKind == JsonValueKind.Null ? null : Point(targets[arm]);
        bool hasRotations = request.TryGetProperty("targetRotations", out JsonElement rotations);
        if (hasRotations && rotations.GetArrayLength() != 2)
        {
            throw new InvalidDataException("Expected one optional grip orientation per hand.");
        }
        bool hasPoles = request.TryGetProperty("elbowPoles", out JsonElement poles);
        if (hasPoles && poles.GetArrayLength() != 2)
        {
            throw new InvalidDataException("Expected one optional elbow pole per arm.");
        }
        var solved = new object?[2];
        for (int i = 0; i < solved.Length; i++)
        {
            bool holding = bothHands || (i == 1) == (hands == "right");
            if (!holding)
            {
                solved[i] = null;
                continue;
            }
            // A one-handed item in the other hand uses the single authored grip; without one, the vanilla handle.
            int source = Authored(i) is not null ? i : !bothHands && Authored(1 - i) is not null ? 1 - i : -1;
            Vector3 local = source >= 0 ? Authored(source)!.Value : anchors[i];
            JsonElement bones = arms[i];
            if (bones.GetArrayLength() != 4) { throw new InvalidDataException("Expected shoulder, elbow, wrist and palm."); }
            var rest = new ClassicPoseMath.Arm(Point(bones[0]), Point(bones[1]), Point(bones[2]), Point(bones[3]));
            float outward = i == 0 ? -1f : 1f;
            Vector3 shoulder = (rest.Shoulder + Vector3.UnitZ * (ClassicPoseMath.ArmSpread * outward)) * scale;
            Vector3 target = Vector3.Transform(local, item);
            Vector3 palmForward = fingers, palmSide = itemSide;
            if (source >= 0 && hasRotations && rotations[source].ValueKind != JsonValueKind.Null)
            {
                Quaternion rotation = GripRotation(rotations[source]);
                palmForward = Vector3.TransformNormal(Vector3.Transform(Vector3.UnitX, rotation), item);
                palmSide = Vector3.TransformNormal(Vector3.Transform(Vector3.UnitZ, rotation), item);
            }
            Vector3? polePoint = source == i && hasPoles && poles[i].ValueKind != JsonValueKind.Null
                ? Vector3.Transform(Point(poles[i]), item) : null;
            if (!ClassicPoseMath.TrySolveArm(rest, scale, shoulder, target, palmForward, palmSide,
                ClassicPoseMath.ArmPole(up, right, forward, outward), out var pose, polePoint))
            {
                throw new InvalidDataException("The stock arm has a zero-length segment.");
            }
            solved[i] = new { bones = new[] { Matrix(pose.Upper), Matrix(pose.Lower), Matrix(pose.Hand) },
                reachError = Vector3.Distance(target, pose.Palm), authored = source >= 0 };
        }
        return new { id, type = "item", item = Matrix(item), eye = Coordinates(eye), look = Coordinates(forward), arms = solved };
    }

    private static Quaternion GripRotation(JsonElement element)
    {
        if (element.GetArrayLength() != 4) { throw new InvalidDataException("Expected a grip quaternion in x,y,z,w order."); }
        Quaternion value = new(element[0].GetSingle(), element[1].GetSingle(), element[2].GetSingle(), element[3].GetSingle());
        float lengthSquared = value.LengthSquared();
        if (!float.IsFinite(lengthSquared) || MathF.Abs(lengthSquared - 1f) > 0.001f)
        {
            throw new InvalidDataException("The grip orientation needs a unit quaternion.");
        }
        return Quaternion.Normalize(value);
    }

    private static Vector3 Point(JsonElement element, float bound = 10f)
    {
        if (element.GetArrayLength() != 3) { throw new InvalidDataException("Expected three coordinates."); }
        var point = new Vector3(element[0].GetSingle(), element[1].GetSingle(), element[2].GetSingle());
        if (!float.IsFinite(point.LengthSquared()) || point.LengthSquared() > bound * bound)
        {
            throw new InvalidDataException("Preview coordinates are out of range.");
        }
        return point;
    }

    private static float[] Coordinates(Vector3 point) => [point.X, point.Y, point.Z];
    private static float[] Matrix(Matrix4x4 m) =>
        [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
         m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];
}
