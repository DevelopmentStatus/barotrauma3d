using System.Numerics;
using System.Xml.Linq;

namespace Barotrauma3D.VisualConstraints;

internal enum ItemMotionView { Placed, FirstPerson, FullBody }

/// <summary>Item-local visual placement. Authored vectors use Blender's X, Y, Z axes.</summary>
internal readonly record struct ItemMotionPose(Vector3 Position, Vector3 Rotation, float Size)
{
    internal Matrix4x4 Apply(Matrix4x4 world)
    {
        var x = new Vector3(world.M11, world.M12, world.M13);
        var y = new Vector3(world.M21, world.M22, world.M23);
        var z = new Vector3(world.M31, world.M32, world.M33);
        Vector3 position = world.Translation + ClassicPoseMath.Normal(x, Vector3.UnitX) * Position.X
            + ClassicPoseMath.Normal(y, Vector3.UnitY) * Position.Z - ClassicPoseMath.Normal(z, Vector3.UnitZ) * Position.Y;
        Matrix4x4 result = Matrix4x4.CreateScale(Size) * Matrix4x4.CreateRotationX(Rotation.X)
            * Matrix4x4.CreateRotationZ(-Rotation.Y) * Matrix4x4.CreateRotationY(Rotation.Z) * world;
        result.Translation = position;
        return result;
    }

    internal static ItemMotionPose Lerp(ItemMotionPose from, ItemMotionPose to, float amount) =>
        new(Vector3.Lerp(from.Position, to.Position, amount), Vector3.Lerp(from.Rotation, to.Rotation, amount),
            from.Size + (to.Size - from.Size) * amount);
}

internal sealed class ItemMotionProfile(ItemMotionProfile.Key[][] tracks)
{
    internal readonly record struct Key(float Time, ItemMotionPose Pose);

    internal ItemMotionPose? Sample(ItemMotionView view, double elapsed)
    {
        Key[] keys = tracks[(int)view];
        if (keys.Length == 0) { return null; }
        if (keys.Length == 1) { return keys[0].Pose; }
        float time = (float)(Math.Max(0, elapsed) % keys[^1].Time);
        int first = 0, last = keys.Length - 1;
        while (last - first > 1)
        {
            int mid = (first + last) / 2;
            if (keys[mid].Time <= time) { first = mid; }
            else { last = mid; }
        }
        Key a = keys[first], b = keys[last];
        return ItemMotionPose.Lerp(a.Pose, b.Pose, (time - a.Time) / (b.Time - a.Time));
    }

    internal static ItemMotionProfile Read(Stream stream)
    {
        XElement root = HeldGripProfile.ReadRoot(stream);
        HeldGripProfile.Check(root, "ItemMotion", "schemaVersion");
        if ((string?)root.Attribute("schemaVersion") != "1" || !root.HasElements)
        {
            throw new InvalidDataException("Expected ItemMotion schemaVersion 1 with at least one placement.");
        }
        Key[][] tracks = [[], [], []];
        foreach (XElement node in root.Elements())
        {
            HeldGripProfile.Check(node, "Placement", "view");
            ItemMotionView view = (string?)node.Attribute("view") switch
            {
                "placed" => ItemMotionView.Placed,
                "firstPerson" => ItemMotionView.FirstPerson,
                "fullBody" => ItemMotionView.FullBody,
                _ => throw new InvalidDataException("Unknown item motion placement."),
            };
            XElement[] keys = node.Elements().Take(602).ToArray();
            if (keys.Length is < 1 or > 601 || tracks[(int)view].Length != 0)
            {
                throw new InvalidDataException("Each placement needs one static pose or up to 601 unique keys.");
            }
            float previous = -1;
            tracks[(int)view] = keys.Select((key, index) =>
            {
                HeldGripProfile.Check(key, "Key", "time", "position", "rotation", "size");
                float time = HeldGripProfile.Number((string?)key.Attribute("time"), "time");
                float size = HeldGripProfile.Number((string?)key.Attribute("size"), "size");
                if (key.HasElements || index == 0 && time != 0 || !(time > previous && time <= 10)
                    || size is < 0.1f or > 4f)
                {
                    throw new InvalidDataException("Invalid item motion key time or size.");
                }
                previous = time;
                return new Key(time, new ItemMotionPose(ReadVector(key, "position", 4), ReadVector(key, "rotation", 8 * MathF.PI), size));
            }).ToArray();
            if (keys.Length > 1 && previous < 0.05f) { throw new InvalidDataException("The motion loop is too short."); }
        }
        return new ItemMotionProfile(tracks);
    }

    private static Vector3 ReadVector(XElement key, string name, float limit)
    {
        float[] values = HeldGripProfile.Components(key, name, 3);
        if (values.Any(value => MathF.Abs(value) > limit)) { throw new InvalidDataException($"Item motion {name} is outside its range."); }
        return new Vector3(values[0], values[1], values[2]);
    }
}
