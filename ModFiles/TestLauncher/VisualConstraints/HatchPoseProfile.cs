using System.Globalization;
using System.Numerics;
using System.Xml;
using System.Xml.Linq;

namespace Barotrauma3D.VisualConstraints;

/// <summary>A rigid leaf pose evaluated in the fitted hatch frame's GLB basis and metres.</summary>
internal readonly record struct HatchPose(Vector3 LeafA, Vector3 LeafB, ClipBox? Clip, Vector3? Button);

/// <summary>Axis-aligned in the stationary hatch frame, so it follows the entire assembly.</summary>
internal readonly record struct ClipBox(Vector3 Center, Vector3 HalfExtents)
{
    internal (Vector3 Min, Vector3 Max) AtLeaf(Vector3 localOffset) =>
        (Center - HalfExtents - localOffset, Center + HalfExtents - localOffset);
}

/// <summary>Phase 1 profile: two independent Slider writers driven by the same visual open state.</summary>
internal sealed class HatchPoseProfile
{
    internal const string Frame = "Hatch_Frame";
    internal const string LeafA = "Hatch_Leaf_A";
    internal const string LeafB = "Hatch_Leaf_B";
    internal const string Button = "DoorButton";
    internal const string OpenFraction = "Door.OpenFraction";

    private readonly record struct Slider(Vector3 Rest, Vector3 Axis, float Min, float Max)
    {
        internal Vector3 At(float fraction) => Rest + Axis * (Min * (1f - fraction) + Max * fraction);
    }

    private readonly Slider a;
    private readonly Slider b;
    private readonly ClipBox? clip;
    private readonly Vector3? button;

    private HatchPoseProfile(Slider a, Slider b, ClipBox? clip, Vector3? button)
    {
        this.a = a;
        this.b = b;
        this.clip = clip;
        this.button = button;
    }

    internal bool TryEvaluate(float? open, out HatchPose pose)
    {
        pose = default;
        if (open is not { } value || !float.IsFinite(value)) { return false; }
        float fraction = Math.Clamp(value, 0f, 1f);
        pose = new HatchPose(a.At(fraction), b.At(fraction), clip, button);
        return IsFinite(pose.LeafA) && IsFinite(pose.LeafB);
    }

    internal static HatchPoseProfile Read(Stream stream)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = 32 * 1024
        });
        XElement root = XDocument.Load(reader).Root ?? throw new InvalidDataException("Missing model definition.");
        Check(root, "Model", "schemaVersion", "anchor");
        if ((string?)root.Attribute("schemaVersion") != "1" || (string?)root.Attribute("anchor") != Frame)
        {
            throw new InvalidDataException($"Expected schemaVersion=\"1\" and anchor=\"{Frame}\".");
        }

        var anchors = new Dictionary<string, Vector3>(StringComparer.Ordinal) { [Frame] = Vector3.Zero };
        foreach (XElement element in root.Elements("VirtualAttachment"))
        {
            Check(element, "VirtualAttachment", "id", "parent", "position");
            string id = Required(element, "id");
            if (element.HasElements || Required(element, "parent") != Frame || id is LeafA or LeafB ||
                !anchors.TryAdd(id, Vector(element, "position")))
            {
                throw new InvalidDataException($"Virtual attachment \"{id}\" needs a unique ID and must be parented to {Frame}.");
            }
        }
        XElement[] groups = root.Elements("Constraints").ToArray();
        XElement[] modifiers = root.Elements("RenderModifiers").ToArray();
        if (groups.Length != 1 || modifiers.Length > 1 ||
            root.Elements().Any(element => element.Name != "Constraints" && element.Name != "VirtualAttachment" && element.Name != "RenderModifiers"))
        {
            throw new InvalidDataException("Expected one Constraints group, optional VirtualAttachments and at most one RenderModifiers group.");
        }
        Check(groups[0], "Constraints");

        var sliders = new Dictionary<string, Slider>(StringComparer.Ordinal);
        Vector3? button = null;
        foreach (XElement element in groups[0].Elements())
        {
            if (element.Name == "FollowConstraint")
            {
                Check(element, "FollowConstraint", "target", "source", "offset");
                if (button.HasValue || element.HasElements || Required(element, "target") != Button ||
                    !anchors.TryGetValue(Required(element, "source"), out Vector3 source))
                {
                    throw new InvalidDataException($"Follow needs one {Button} target and a fixed frame attachment.");
                }
                button = source + Vector(element, "offset");
                if (!IsFinite(button.Value)) { throw new InvalidDataException("Follow produced a nonfinite offset."); }
                continue;
            }
            Check(element, "SliderConstraint", "target", "rest", "axis", "min", "max");
            string target = Required(element, "target");
            if (target is not (LeafA or LeafB) || sliders.ContainsKey(target))
            {
                throw new InvalidDataException($"Unknown or duplicate hatch slider target \"{target}\".");
            }

            string anchor = (string?)element.Attribute("rest") ?? Frame;
            if (!anchors.TryGetValue(anchor, out Vector3 rest))
            {
                throw new InvalidDataException($"Slider target \"{target}\" has unknown rest attachment \"{anchor}\".");
            }
            Vector3 axis = Vector(element, "axis");
            float length = axis.Length();
            float min = Number(Required(element, "min"));
            float max = Number(Required(element, "max"));
            if (!float.IsFinite(length) || length < 1e-5f || min > max)
            {
                throw new InvalidDataException($"Slider target \"{target}\" needs a nonzero axis and ordered limits.");
            }

            XElement[] bindings = element.Elements().ToArray();
            if (bindings.Length != 1) { throw new InvalidDataException($"Slider \"{target}\" needs one Fraction binding."); }
            Check(bindings[0], "Binding", "property", "source");
            if (bindings[0].HasElements || (string?)bindings[0].Attribute("property") != "Fraction" ||
                (string?)bindings[0].Attribute("source") != OpenFraction)
            {
                throw new InvalidDataException($"Slider \"{target}\" needs Fraction bound to {OpenFraction}.");
            }
            var slider = new Slider(rest, axis / length, min, max);
            if (!IsFinite(slider.At(0f)) || !IsFinite(slider.At(1f)))
            {
                throw new InvalidDataException($"Slider \"{target}\" has a nonfinite endpoint.");
            }
            sliders.Add(target, slider);
        }
        if (!sliders.TryGetValue(LeafA, out Slider a) || !sliders.TryGetValue(LeafB, out Slider b))
        {
            throw new InvalidDataException("A hatch profile must drive both leaves.");
        }
        return new HatchPoseProfile(a, b, modifiers.Length == 1 ? ReadClip(modifiers[0], anchors) : null, button);
    }

    private static ClipBox ReadClip(XElement group, Dictionary<string, Vector3> anchors)
    {
        Check(group, "RenderModifiers");
        if (group.Elements().ToArray() is not [var box])
        {
            throw new InvalidDataException("RenderModifiers needs exactly one ClipBox.");
        }
        Check(box, "ClipBox", "name", "anchor", "targets", "center", "halfExtents");
        string[] targets = Required(box, "targets").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (box.HasElements || targets.Length != 2 || !targets.Contains(LeafA) || !targets.Contains(LeafB) ||
            !anchors.TryGetValue(Required(box, "anchor"), out Vector3 anchor))
        {
            throw new InvalidDataException("A hatch ClipBox needs both leaves and a fixed frame attachment.");
        }
        Vector3 center = anchor + Vector(box, "center");
        Vector3 half = Vector(box, "halfExtents");
        if (half.X <= 0 || half.Y <= 0 || half.Z <= 0 || !IsFinite(center - half) || !IsFinite(center + half))
        {
            throw new InvalidDataException("ClipBox needs finite bounds and three positive half-extents.");
        }
        return new ClipBox(center, half);
    }

    private static void Check(XElement element, string name, params string[] attributes)
    {
        if (element.Name != name || element.Attributes().Any(a => a.Name.Namespace != XNamespace.None || !attributes.Contains(a.Name.LocalName)) ||
            element.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)))
        {
            throw new InvalidDataException($"Invalid {name} element or attributes.");
        }
    }

    private static string Required(XElement element, string name) =>
        ((string?)element.Attribute(name))?.Trim() is { Length: > 0 } value
            ? value : throw new InvalidDataException($"{element.Name} requires {name}.");

    private static Vector3 Vector(XElement element, string name)
    {
        string[] parts = Required(element, name).Split(',');
        if (parts.Length != 3) { throw new InvalidDataException($"{name} must have three coordinates."); }
        return new Vector3(Number(parts[0]), Number(parts[1]), Number(parts[2]));
    }

    private static float Number(string text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value)
            ? value : throw new InvalidDataException($"Expected a finite number, got \"{text}\".");

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
