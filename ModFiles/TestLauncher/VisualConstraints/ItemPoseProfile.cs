using System.Numerics;
using System.Xml.Linq;

namespace Barotrauma3D.VisualConstraints;

/// <summary>
/// Authored hand grips for any held item: one or two palm targets bound to the stock arms, optional elbow poles,
/// an optional hold-placement offset and an optional looping clip that offsets one grip along the item's local up axis.
/// </summary>
internal sealed class ItemPoseProfile
{
    internal readonly record struct Key(float Time, float Up);

    internal struct Playback
    {
        internal float Phase, Weight;
    }

    private readonly Key[] keys;
    private readonly float blendIn, blendOut;
    private readonly Vector3 firstOffset, thirdOffset;
    private readonly Vector3?[] poles;
    private readonly string?[] poleIds;

    private ItemPoseProfile(HeldGripProfile grips, float? referenceScale, string? clipTarget, float blendIn, float blendOut,
        Key[] keys, string revision, Vector3 firstOffset, Vector3 thirdOffset, Vector3?[] poles, string?[] poleIds)
    {
        Left = grips.Left;
        Right = grips.Right;
        ReferenceScale = referenceScale;
        ClipTarget = clipTarget;
        this.blendIn = blendIn;
        this.blendOut = blendOut;
        this.keys = keys;
        Revision = revision;
        this.firstOffset = firstOffset;
        this.thirdOffset = thirdOffset;
        this.poles = poles;
        this.poleIds = poleIds;
    }

    internal GripAttachment? Left { get; }
    internal GripAttachment? Right { get; }
    /// <summary>The item scale the sprite-space grips were authored at; null keeps them unscaled.</summary>
    internal float? ReferenceScale { get; }
    /// <summary>The grip the looping clip moves, or null without a clip.</summary>
    internal string? ClipTarget { get; }
    internal bool HasClip => ClipTarget is not null;
    internal string Revision { get; }
    internal float Duration => keys.Length == 0 ? 0f : keys[^1].Time;
    internal bool TwoHanded => Left is not null && Right is not null;

    /// <summary>The grip bound to a stock arm: 0 is the left arm, 1 the right.</summary>
    internal GripAttachment? Grip(int hand) => hand == 0 ? Left : Right;
    internal Vector3 HoldOffset(bool firstPerson) => firstPerson ? firstOffset : thirdOffset;
    internal Vector3? ElbowPole(int hand) => poles[hand];
    internal string? PoleId(int hand) => poleIds[hand];
    internal bool Animates(GripAttachment grip) => ClipTarget is not null && grip.Id == ClipTarget;

    internal float Sample(float age)
    {
        if (keys.Length == 0) { return 0f; }
        float time = age % Duration;
        int next = Array.BinarySearch(keys, new Key(time, 0f), TimeOrder);
        if (next >= 0) { return keys[next].Up; }
        next = ~next;
        Key a = keys[next - 1], b = keys[next];
        return a.Up + (b.Up - a.Up) * ((time - a.Time) / (b.Time - a.Time));
    }

    private static readonly IComparer<Key> TimeOrder = Comparer<Key>.Create((a, b) => a.Time.CompareTo(b.Time));

    /// <summary>Hold phase during release so the sampled offset blends continuously to the resting target.</summary>
    internal float Advance(ref Playback state, bool playing, float elapsed)
    {
        if (keys.Length == 0)
        {
            state = default;
            return 0f;
        }
        if (playing)
        {
            if (state.Weight > 0f) { state.Phase = (state.Phase + elapsed) % Duration; }
            state.Weight = MathF.Min(1f, state.Weight + elapsed / blendIn);
        }
        else
        {
            state.Weight = MathF.Max(0f, state.Weight - elapsed / blendOut);
            if (state.Weight == 0f) { state.Phase = 0f; }
        }
        return Sample(state.Phase) * state.Weight;
    }

    internal static ItemPoseProfile Read(Stream stream, Func<string, string?> resolve)
    {
        XElement root = HeldGripProfile.ReadRoot(stream);
        HeldGripProfile.Check(root, "ItemPose", "schemaVersion", "referenceScale", "holdFirstOffset", "holdThirdOffset");
        float? scale = root.Attribute("referenceScale") is null ? null : Bounded(root, "referenceScale", 0.01f, 10f);
        XElement[] layers = root.Elements("AnimationClipConstraint").ToArray();
        if (layers.Length > 1)
        {
            throw new InvalidDataException("An item pose supports at most one AnimationClipConstraint.");
        }
        XElement? layer = layers.FirstOrDefault();

        var gripRoot = new XElement("ItemPose", root.Attribute("schemaVersion"), root.Elements().Where(node => node != layer));
        string?[] ids = new[] { "character:arm_l", "character:arm_r" }.Select(chain => gripRoot.Elements("TwoBoneIKConstraint")
            .FirstOrDefault(n => (string?)n.Attribute("chain") == chain)?.Attribute("pole")?.Value?[5..]).ToArray();
        Vector3?[] poles = [ReadPole(gripRoot, "character:arm_l"), ReadPole(gripRoot, "character:arm_r")];
        HeldGripProfile grips = HeldGripProfile.Read(gripRoot);
        if (grips.Left is { } left && !BoundedPalm(left) || grips.Right is { } right && !BoundedPalm(right))
        {
            throw new InvalidDataException("Palm targets must be within four metres of the item origin.");
        }

        string? target = null;
        float inTime = 0f, outTime = 0f;
        Key[] keys = [];
        XElement? clip = null;
        if (layer is not null)
        {
            HeldGripProfile.Check(layer, "AnimationClipConstraint", "target", "file", "activation", "blendInSeconds", "blendOutSeconds");
            target = (string?)layer.Attribute("target");
            if (layer.HasElements || target is null || (target != grips.Left?.Id && target != grips.Right?.Id) ||
                (string?)layer.Attribute("activation") != "Item.InstrumentPlaying" ||
                (string?)layer.Attribute("file") is not { } file || resolve(file) is not { } path)
            {
                throw new InvalidDataException("A clip needs a bound grip target, Item.InstrumentPlaying and a package-local clip file.");
            }
            inTime = Bounded(layer, "blendInSeconds", 0.01f, 2f);
            outTime = Bounded(layer, "blendOutSeconds", 0.01f, 2f);
            using FileStream clipFile = File.OpenRead(path);
            clip = HeldGripProfile.ReadRoot(clipFile);
            HeldGripProfile.Check(clip, "AnimationClip", "schemaVersion", "target", "channel", "loop");
            if ((string?)clip.Attribute("schemaVersion") != "1" || (string?)clip.Attribute("target") != target ||
                (string?)clip.Attribute("channel") != "Translation.Y" || (string?)clip.Attribute("loop") != "true")
            {
                throw new InvalidDataException($"The clip must loop local Translation.Y on {target}.");
            }
            keys = clip.Elements().Select(node =>
            {
                HeldGripProfile.Check(node, "Key", "time", "offset");
                if (node.HasElements) { throw new InvalidDataException("A clip key cannot contain child elements."); }
                return new Key(Bounded(node, "time", 0f, 5f), Bounded(node, "offset", -0.25f, 0.25f));
            }).ToArray();
            if (keys.Length is < 2 or > 301 || keys[0] != new Key(0f, 0f) || keys[^1].Up != 0f ||
                keys[^1].Time < 0.05f || keys.Zip(keys.Skip(1)).Any(pair => pair.First.Time >= pair.Second.Time))
            {
                throw new InvalidDataException("Clip keys must have increasing times, a 0.05–5 s duration and zero offset at both ends.");
            }
        }
        string revision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting) + clip?.ToString(SaveOptions.DisableFormatting))));
        return new ItemPoseProfile(grips, scale, target, inTime, outTime, keys, revision,
            ReadOffset(root, "holdFirstOffset"), ReadOffset(root, "holdThirdOffset"), poles, ids);
    }

    private static Vector3? ReadPole(XElement gripRoot, string chain)
    {
        XElement? binding = gripRoot.Elements("TwoBoneIKConstraint")
            .FirstOrDefault(node => (string?)node.Attribute("chain") == chain && node.Attribute("pole") is not null);
        if (binding?.Attribute("pole") is not { } pole) { return null; }
        string reference = pole.Value;
        if (!reference.StartsWith("item:", StringComparison.Ordinal) || reference[5..] is not { Length: > 0 and <= 64 } id
            || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')
            || gripRoot.Elements("TwoBoneIKConstraint").Any(node => (string?)node.Attribute("goal") == reference))
        {
            throw new InvalidDataException("An elbow pole needs its own item attachment.");
        }
        if (gripRoot.Elements("VirtualAttachment").Where(node => (string?)node.Attribute("id") == id).ToArray() is not [var attachment]
            || attachment.HasElements || (string?)attachment.Attribute("parent") != "ItemRoot")
        {
            throw new InvalidDataException("Expected one elbow pole attachment under ItemRoot.");
        }
        HeldGripProfile.Check(attachment, "VirtualAttachment", "id", "parent", "position");
        float[] position = HeldGripProfile.Components(attachment, "position", 3);
        Vector3 point = new(position[0], position[1], position[2]);
        if (point.LengthSquared() > 16f) { throw new InvalidDataException("An elbow pole must be within four metres of the item origin."); }
        attachment.Remove();
        pole.Remove();
        return point;
    }

    private static Vector3 ReadOffset(XElement root, string field)
    {
        if (root.Attribute(field) is null) { return Vector3.Zero; }
        float[] values = HeldGripProfile.Components(root, field, 3);
        if (values.Any(value => MathF.Abs(value) > 2f))
        {
            throw new InvalidDataException($"{field} components must be within two metres.");
        }
        return new Vector3(values[0], values[1], values[2]);
    }

    private static bool BoundedPalm(GripAttachment grip) => grip.Position.LengthSquared() <= 16f;

    private static float Bounded(XElement node, string name, float min, float max)
    {
        float value = HeldGripProfile.Number((string?)node.Attribute(name), name);
        return value >= min && value <= max ? value : throw new InvalidDataException($"{name} is outside its allowed range.");
    }
}
