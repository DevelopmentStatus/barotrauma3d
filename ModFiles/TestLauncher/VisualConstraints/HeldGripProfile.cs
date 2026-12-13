using System.Globalization;
using System.Numerics;
using System.Xml;
using System.Xml.Linq;

namespace Barotrauma3D.VisualConstraints;

/// <summary>Item-local palm goals. Classic supplies the elbow poles.</summary>
internal sealed record HeldGripProfile(GripAttachment? Left, GripAttachment? Right)
{
    internal static bool SupportsCrate(string prefab) =>
        prefab.Equals("metalcrate", StringComparison.OrdinalIgnoreCase) ||
        prefab.Equals("securemetalcrate", StringComparison.OrdinalIgnoreCase);

    internal static HeldGripProfile Read(Stream stream) => Read(ReadRoot(stream));

    internal static XElement ReadRoot(Stream stream, int maxCharacters = 16 * 1024)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = maxCharacters
        });
        return XDocument.Load(reader).Root ?? throw new InvalidDataException("Missing profile.");
    }

    internal static HeldGripProfile Read(XElement root)
    {
        Check(root, "ItemPose", "schemaVersion");
        if ((string?)root.Attribute("schemaVersion") != "1")
        {
            throw new InvalidDataException("Expected ItemPose schemaVersion=\"1\".");
        }

        var attachments = new Dictionary<string, GripAttachment>(StringComparer.Ordinal);
        foreach (XElement node in root.Elements("VirtualAttachment"))
        {
            Check(node, "VirtualAttachment", "id", "parent", "position", "rotation");
            if (node.HasElements || (string?)node.Attribute("parent") != "ItemRoot" ||
                (string?)node.Attribute("id") is not { Length: > 0 and <= 64 } id ||
                !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            {
                throw new InvalidDataException("A palm attachment needs a unique ID and parent=\"ItemRoot\".");
            }
            float[] p = Components(node, "position", 3);
            Quaternion? rotation = null;
            if (node.Attribute("rotation") is not null)
            {
                float[] q = Components(node, "rotation", 4);
                var value = new Quaternion(q[0], q[1], q[2], q[3]);
                if (MathF.Abs(value.LengthSquared() - 1f) > 0.001f)
                {
                    throw new InvalidDataException($"Palm attachment {id} needs a unit x,y,z,w quaternion.");
                }
                rotation = Quaternion.Normalize(value);
            }
            if (!attachments.TryAdd(id, new GripAttachment(new Vector3(p[0], p[1], p[2]), rotation, id)))
            {
                throw new InvalidDataException($"Duplicate palm attachment {id}.");
            }
        }

        GripAttachment? left = null, right = null;
        foreach (XElement node in root.Elements().Where(node => node.Name != "VirtualAttachment"))
        {
            Check(node, "TwoBoneIKConstraint", "chain", "goal");
            string? goal = (string?)node.Attribute("goal");
            if (node.HasElements || goal is null || !goal.StartsWith("item:", StringComparison.Ordinal) ||
                !attachments.Remove(goal[5..], out GripAttachment attachment))
            {
                throw new InvalidDataException("Each arm needs its own item-scoped palm attachment.");
            }
            switch ((string?)node.Attribute("chain"))
            {
                case "character:arm_l" when left is null: left = attachment; break;
                case "character:arm_r" when right is null: right = attachment; break;
                default: throw new InvalidDataException("Expected one writer per stock left or right arm.");
            }
        }
        if ((left is null && right is null) || attachments.Count != 0)
        {
            throw new InvalidDataException("Expected one or two palm attachments, each bound to a stock arm.");
        }
        return new HeldGripProfile(left, right);
    }

    internal static void Check(XElement element, string name, params string[] attributes)
    {
        if (element.Name != name || element.Attributes().Any(a => a.Name.Namespace != XNamespace.None || !attributes.Contains(a.Name.LocalName)) ||
            element.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)))
        {
            throw new InvalidDataException($"Invalid {name} element or attributes.");
        }
    }

    internal static float[] Components(XElement element, string name, int count)
    {
        string[]? parts = ((string?)element.Attribute(name))?.Split(',');
        if (parts?.Length != count)
        {
            throw new InvalidDataException($"{name} needs {count} comma-separated coordinates.");
        }
        return Array.ConvertAll(parts, text => Number(text, name));
    }

    internal static float Number(string? text, string name) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value)
            ? value : throw new InvalidDataException($"{name} needs a finite number.");
}

internal readonly record struct GripAttachment(Vector3 Position, Quaternion? Rotation, string? Id = null)
{
    internal Vector3 Fit(Vector3 scale, Vector3 offset) => Position * scale + offset;
}
