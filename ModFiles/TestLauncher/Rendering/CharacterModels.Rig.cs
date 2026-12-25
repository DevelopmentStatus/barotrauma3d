using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>What drives one extra bone (<c>b3d_driver</c>); see docs/custom-rigs.md.</summary>
internal enum BoneDriver { Static, Spring, Look, Blink, Grip, Talk }

/// <summary>
/// Game states a rig may have a clip for (glTF animations named <c>b3d_&lt;state&gt;</c>). Several can be active; the
/// first in <see cref="CharacterModels.ClipPriority"/> that has a clip plays.
/// </summary>
[Flags]
internal enum RigStates
{
    None = 0, Idle = 1, Walk = 2, Run = 4, Swim = 8, Climb = 16, Hold = 32, Aim = 64, Use = 128, Ragdoll = 256, Dead = 512,
}

/// <summary>What a character is doing this frame, for the extra-bone drivers and clips.</summary>
/// <param name="Cycle">Walk or swim cycle, 0–1 per full stride (two steps), from the game's leg animation; null if unknown.</param>
internal readonly record struct RigInputs(Vector3? LookTarget, bool LeftHolding, bool RightHolding, bool Talking,
    RigStates States = RigStates.None, float? Cycle = null);

/// <summary>
/// Custom rigs (docs/custom-rigs.md): skin joints that no ragdoll limb drives, such as fingers, eyes, a jaw or a tail.
/// Each one hangs from its parent joint in the pose the file was exported in, so a chain follows its nearest driven
/// ancestor (a human limb bone or a creature <c>L&lt;id&gt;_</c> bone). A <c>b3d_driver</c> custom property moves it:
/// <c>grip</c>, <c>talk</c> and <c>blink</c> blend towards a named pose (a Blender action), <c>look</c> turns the bone
/// towards where the character looks, and <c>spring</c> lags and swings.
/// </summary>
internal sealed partial class CharacterModels
{
    /// <summary>Spring settings of one extra bone, from its <c>b3d_*</c> custom properties.</summary>
    private readonly record struct SpringBone(float Frequency, float Damping, float Gravity, float MaxAngle);

    /// <summary>A bone's local transform relative to its parent node, split for blending.</summary>
    private readonly record struct LocalPose(Vector3 Scale, Quaternion Rotation, Vector3 Translation)
    {
        internal static LocalPose Of(Matrix local)
        {
            local.Decompose(out Vector3 scale, out Quaternion rotation, out Vector3 translation);
            return new LocalPose(scale, rotation, translation);
        }

        internal Matrix Matrix => Matrix.CreateScale(Scale) * Matrix.CreateFromQuaternion(Rotation) * Matrix.CreateTranslation(Translation);

        internal static LocalPose Blend(in LocalPose a, in LocalPose b, float t) => new(
            Vector3.Lerp(a.Scale, b.Scale, t), Quaternion.Slerp(a.Rotation, b.Rotation, t), Vector3.Lerp(a.Translation, b.Translation, t));
    }

    /// <summary>One state clip: tracks on extra bones, by extra-bone index, with its start and length in seconds.</summary>
    private sealed class Clip
    {
        internal required RigStates State;
        internal required string Name;
        internal required (int Extra, GlbModel.Track Track)[] Tracks;
        internal required float Start, Duration;
        /// <summary>Dead and ragdoll play once and hold the last key; the rest loop.</summary>
        internal bool Loops => State is not (RigStates.Dead or RigStates.Ragdoll);
        /// <summary>Walk, run and swim follow the legs' stride rather than the clock.</summary>
        internal bool Cycled => State is RigStates.Walk or RigStates.Run or RigStates.Swim;
    }

    /// <summary>Which clip plays when several states hold: the first active one the rig has a clip for.</summary>
    internal static readonly RigStates[] ClipPriority =
    [
        RigStates.Dead, RigStates.Ragdoll, RigStates.Climb, RigStates.Swim, RigStates.Use, RigStates.Aim,
        RigStates.Run, RigStates.Walk, RigStates.Hold, RigStates.Idle,
    ];

    /// <summary>Seconds a change of clip blends over.</summary>
    private const float ClipFadeSeconds = 0.2f;

    private sealed class ExtraBones
    {
        internal static readonly ExtraBones None = new()
        {
            Joint = [], Driver = [], Parent = [], Offset = [], Head = [], Tail = [], Spring = [], Kind = [], Rest = [], Target = [],
            InverseBind = [], ParentBind = [], Hand = [], Cone = [], Interval = [], TargetMask = [],
        };

        /// <summary>Skin joint of each extra bone. Parents come before their children.</summary>
        internal required int[] Joint;
        /// <summary>Slot of each extra bone's nearest driven ancestor: a human bone index, or a creature joint.</summary>
        internal required int[] Driver;
        /// <summary>The extra bone each one hangs from (an index into these arrays), or -1 for its driver.</summary>
        internal required int[] Parent;
        /// <summary>Each extra bone's skinning matrix relative to its parent's in the exported pose: bone = Offset × parent.</summary>
        internal required Matrix[] Offset;
        /// <summary>Bind-pose head and tip of each bone, in model space (the tip is a child's head, or one segment on).</summary>
        internal required Vector3[] Head, Tail;
        internal required SpringBone?[] Spring;
        internal required BoneDriver[] Kind;
        /// <summary>Exported local pose, and the named pose a grip, talk or blink bone blends to.</summary>
        internal required LocalPose[] Rest, Target;
        /// <summary>The bone's inverse bind and its parent's bind, so a local pose becomes an offset: inverse × local × parent bind.</summary>
        internal required Matrix[] InverseBind, ParentBind;
        /// <summary>Grip bones: 0 left hand, 1 right hand, -1 none.</summary>
        internal required int[] Hand;
        /// <summary>Look bones: the largest turn from the exported pose, in radians.</summary>
        internal required float[] Cone;
        /// <summary>Blink bones: mean seconds between blinks.</summary>
        internal required float[] Interval;
        /// <summary>Which parts of each named pose were keyed: 1 translation, 2 rotation, 4 scale. The rest follow the clip.</summary>
        internal required int[] TargetMask;
        /// <summary>State clips by state.</summary>
        internal Dictionary<RigStates, Clip> Clips = new();

        internal int Count => Joint.Length;
        internal int Springs => Spring.Count(s => s.HasValue);
        internal int Driven => Kind.Count(k => k != BoneDriver.Static);
        /// <summary>Whether a character needs state kept across frames: drivers or clips.</summary>
        internal bool Animated => Clips.Count > 0 || Kind.Any(k => k != BoneDriver.Static);

        /// <summary>The offset for a local pose of extra bone <paramref name="e"/>.</summary>
        internal Matrix OffsetFor(int e, in LocalPose local) => InverseBind[e] * local.Matrix * ParentBind[e];
    }

    /// <summary>One character's driver state, kept across frames: spring tips, eased weights and the blink timer.</summary>
    private sealed class SpringState
    {
        internal ExtraBones? Rig;
        internal double Time = double.NaN;
        internal Vector3[] Tip = [], Velocity = [], Target = [];
        internal bool[] Live = [];
        internal float[] Weight = [];
        internal double BlinkStart = double.NegativeInfinity, NextBlink = double.NaN;
        internal int Blinks;
        internal readonly Random Random = new();
        /// <summary>The largest angle a spring bone swung from its pose while this character was last posed.</summary>
        internal float Swing;
        /// <summary>Last values per driver, for <c>:3d drivers</c>: largest look turn (radians) and the grip, talk and blink weights.</summary>
        internal float Look, Grip, Talk, Blink;
        /// <summary>The playing clip and the one fading out, with the times they started; the fade's start.</summary>
        internal Clip? Playing, Fading;
        internal double PlayingSince, FadingSince, FadeStart = double.NegativeInfinity;
        /// <summary>This frame's clip pose per bone, and whether a clip moved it.</summary>
        internal LocalPose[] Base = [], Faded = [];
        internal bool[] Clipped = [];
        /// <summary>For <c>:3d clips</c>: the clip time, fade weight and largest turn a clip gave a bone this frame.</summary>
        internal float ClipTime, ClipFade, ClipTurn;
        internal int ClipChanges;
    }

    private const float SpringStep = 1f / 60f;
    /// <summary>A target that jumps this far in one frame (a teleport, a flip of facing) snaps the spring.</summary>
    private const float SpringSnapMetres = 0.6f;
    /// <summary>A gap longer than this (a pause, a hidden character) restarts the springs at rest.</summary>
    private const double SpringMaxGap = 0.25;
    /// <summary>Seconds a blink takes, closing and opening.</summary>
    private const float BlinkSeconds = 0.16f;
    private readonly ConditionalWeakTable<object, SpringState> springStates = new();

    /// <summary>
    /// Seconds for the drivers, read once per frame in <see cref="Clear"/>. A steady wall clock: the sandbox's
    /// <c>Timing.TotalTimeUnpaused</c> stood still while the round ran. Gaps past <see cref="SpringMaxGap"/> restart springs.
    /// </summary>
    internal double SimulationSeconds { get; private set; }
    private static readonly System.Diagnostics.Stopwatch springClock = System.Diagnostics.Stopwatch.StartNew();

    internal static bool SpringsEnabled { get; set; } = true;
    /// <summary>The look, blink, grip and talk drivers (<c>:3d drivers on|off</c>).</summary>
    internal static bool DriversEnabled { get; set; } = true;
    /// <summary>State clips (<c>:3d clips on|off</c>).</summary>
    internal static bool ClipsEnabled { get; set; } = true;
    /// <summary>Test helper (<c>:3d clips force &lt;state&gt;|none</c>): every rig plays this state's clip.</summary>
    internal static RigStates? ForcedClip { get; set; }
    /// <summary>Test helper (<c>:3d drivers talk on|off</c>): the local player counts as talking.</summary>
    internal static bool TestTalk { get; set; }
    /// <summary>Preview (<c>:3d drivers hold grip|blink|talk|none</c>): every bone with this driver sits fully in its named pose.</summary>
    internal static BoneDriver? HeldDriver { get; set; }
    private int springRestarts;

    /// <summary>Reads the clock (<see cref="Clear"/>, which runs for every submarine drawn).</summary>
    private void EndSpringFrame() => SimulationSeconds = springClock.Elapsed.TotalSeconds;

    /// <summary>Characters whose springs stepped in the last half second, and the largest swing among them.</summary>
    internal string DescribeSprings()
    {
        int characters = 0;
        float swing = 0f;
        foreach (KeyValuePair<object, SpringState> pair in springStates)
        {
            if (SimulationSeconds - pair.Value.Time > 0.5 || pair.Value.Rig?.Springs is not > 0) { continue; }
            characters++;
            swing = MathF.Max(swing, pair.Value.Swing);
        }
        return (SpringsEnabled ? "Spring bones swing" : "Spring bones hold their exported pose") + FormattableString.Invariant(
            $"; {characters} characters with springs posed in the last 0.5 s, largest swing now {MathHelper.ToDegrees(swing):F1}°; {springRestarts} restarts since start.");
    }

    /// <summary>The look, grip, talk and blink drivers of characters posed in the last half second.</summary>
    internal string DescribeDrivers()
    {
        var parts = new List<string>();
        foreach (KeyValuePair<object, SpringState> pair in springStates)
        {
            SpringState state = pair.Value;
            if (SimulationSeconds - state.Time > 0.5 || state.Rig is not { } rig || rig.Driven == rig.Springs) { continue; }
            parts.Add(FormattableString.Invariant(
                $"look {MathHelper.ToDegrees(state.Look):F1}°, grip {state.Grip:F2}, talk {state.Talk:F2}, blink {state.Blink:F2} ({state.Blinks} blinks)"));
        }
        return (DriversEnabled ? "Look, blink, grip and talk drivers on" : "Look, blink, grip and talk drivers off") +
            (TestTalk ? " (test: local player talking)" : "") +
            (HeldDriver is { } held ? $" (holding every {held.ToString().ToLowerInvariant()} bone in its pose)" : "") +
            (parts.Count == 0 ? "; no character with such bones posed in the last 0.5 s." : $"; {parts.Count} characters: {string.Join("; ", parts)}.");
    }

    /// <summary>The clip each character posed in the last half second plays.</summary>
    internal string DescribeClips()
    {
        var parts = new List<string>();
        foreach (KeyValuePair<object, SpringState> pair in springStates)
        {
            SpringState state = pair.Value;
            if (SimulationSeconds - state.Time > 0.5 || state.Rig is not { Clips.Count: > 0 } rig) { continue; }
            string clips = string.Join("/", rig.Clips.Keys.Select(k => k.ToString().ToLowerInvariant()));
            parts.Add(state.Playing is { } playing
                ? FormattableString.Invariant($"{playing.Name} at {state.ClipTime:F2} of {playing.Duration:F2} s{(state.Fading is { } f ? $", fading from {f.Name} ({state.ClipFade:F2})" : "")}, bones turned up to {MathHelper.ToDegrees(state.ClipTurn):F1}°, {state.ClipChanges} changes (has {clips})")
                : $"no clip for its state (has {clips})");
        }
        return (ClipsEnabled ? "State clips on" : "State clips off") +
            (ForcedClip is { } forced ? $" (forcing {forced.ToString().ToLowerInvariant()})" : "") +
            (parts.Count == 0 ? "; no character with clips posed in the last 0.5 s." : $"; {parts.Count} characters: {string.Join("; ", parts)}.");
    }

    /// <summary>
    /// The extra bones of <paramref name="model"/>. <paramref name="drivenSlot"/> gives the slot of a driven joint, or -1
    /// for an extra one. Extra joints with no driven ancestor can't be posed; they are left out and logged, so their
    /// vertices keep following their mesh's limb as before.
    /// </summary>
    private static ExtraBones FindExtraBones(GlbModel model, Func<int, int> drivenSlot, string label)
    {
        int joints = model.JointNames.Length;
        if (model.JointParents.Length != joints) { return ExtraBones.None; }
        var depth = new int[joints];
        var driver = new int[joints];
        var drivenJoint = new int[joints];
        var orphans = new List<string>();
        var chosen = new List<int>();
        for (int j = 0; j < joints; j++)
        {
            if (drivenSlot(j) >= 0) { continue; }
            int ancestor = model.JointParents[j], steps = 1;
            while (ancestor >= 0 && drivenSlot(ancestor) < 0 && steps < joints) { ancestor = model.JointParents[ancestor]; steps++; }
            if (ancestor < 0 || drivenSlot(ancestor) < 0)
            {
                orphans.Add(model.JointNames[j]);
                continue;
            }
            depth[j] = steps;
            driver[j] = drivenSlot(ancestor);
            drivenJoint[j] = ancestor;
            chosen.Add(j);
        }
        if (orphans.Count > 0)
        {
            TestLog.Write($"Rig {label}: {orphans.Count} extra bones have no driven ancestor and follow their mesh's limb: {string.Join(", ", orphans)}.");
        }
        if (chosen.Count == 0) { return ExtraBones.None; }

        // Parents first, so each bone is posed after the bone it hangs from.
        int[] order = [.. chosen.OrderBy(j => depth[j]).ThenBy(j => j)];
        var indexOf = new Dictionary<int, int>();
        for (int e = 0; e < order.Length; e++) { indexOf[order[e]] = e; }
        int n = order.Length;
        var extras = new ExtraBones
        {
            Joint = order, Driver = new int[n], Parent = new int[n], Offset = new Matrix[n], Head = new Vector3[n], Tail = new Vector3[n],
            Spring = new SpringBone?[n], Kind = new BoneDriver[n], Rest = new LocalPose[n], Target = new LocalPose[n],
            InverseBind = new Matrix[n], ParentBind = new Matrix[n], Hand = new int[n], Cone = new float[n], Interval = new float[n],
            TargetMask = new int[n],
        };
        var problems = new List<string>();
        for (int e = 0; e < n; e++)
        {
            int j = order[e], parent = model.JointParents[j];
            string name = model.JointNames[j];
            extras.Driver[e] = driver[j];
            extras.Parent[e] = indexOf.TryGetValue(parent, out int p) ? p : -1;
            extras.Offset[e] = model.JointPoses[j] * Matrix.Invert(model.JointPoses[parent]);
            extras.Head[e] = model.JointHeads[j];
            int child = Array.FindIndex(model.JointParents, c => c == j);
            Vector3 segment = model.JointHeads[j] - model.JointHeads[parent];
            extras.Tail[e] = child >= 0 ? model.JointHeads[child] : model.JointHeads[j] + segment;
            bool hasLocals = model.JointLocals.Length == joints && model.JointInverseBinds.Length == joints;
            if (hasLocals)
            {
                extras.InverseBind[e] = model.JointInverseBinds[j];
                extras.ParentBind[e] = Matrix.Invert(model.JointInverseBinds[parent]);
                extras.Rest[e] = extras.Target[e] = LocalPose.Of(model.JointLocals[j]);
            }
            IReadOnlyDictionary<string, JsonElement>? boneExtras = model.JointExtras.Length > j ? model.JointExtras[j] : null;
            extras.Kind[e] = DriverOf(boneExtras, name, problems);
            float Number(string key, float fallback, float min, float max) => NumberOf(boneExtras, key, fallback, min, max, name, problems);
            switch (extras.Kind[e])
            {
                case BoneDriver.Spring:
                    extras.Spring[e] = new SpringBone(
                        Number("b3d_stiffness", 3f, 0.2f, 10f), Number("b3d_damping", 0.4f, 0.05f, 2f),
                        Number("b3d_gravity", 0f, -2f, 2f), MathHelper.ToRadians(Number("b3d_max_angle", 60f, 1f, 180f)));
                    break;
                case BoneDriver.Look:
                    extras.Cone[e] = MathHelper.ToRadians(Number("b3d_cone", 35f, 1f, 90f));
                    break;
                case BoneDriver.Grip or BoneDriver.Talk or BoneDriver.Blink:
                    string fallback = extras.Kind[e] switch { BoneDriver.Grip => "b3d_grip", BoneDriver.Talk => "b3d_talk", _ => "b3d_blink" };
                    string poseName = TextOf(boneExtras, "b3d_pose") ?? fallback;
                    if (!hasLocals || PoseOf(model, j, poseName, extras.Rest[e], out extras.TargetMask[e]) is not { } pose)
                    {
                        problems.Add($"bone {name} ({extras.Kind[e].ToString().ToLowerInvariant()}) has no key in an animation named \"{poseName}\"; it holds its exported pose.");
                        extras.Kind[e] = BoneDriver.Static;
                        break;
                    }
                    extras.Target[e] = pose;
                    if (extras.Kind[e] == BoneDriver.Grip)
                    {
                        string? hand = TextOf(boneExtras, "b3d_hand");
                        string ancestorName = model.JointNames[drivenJoint[j]];
                        extras.Hand[e] = hand?.ToLowerInvariant() switch
                        {
                            "left" => 0,
                            "right" => 1,
                            _ => ancestorName.StartsWith("Left", StringComparison.Ordinal) ? 0 : ancestorName.StartsWith("Right", StringComparison.Ordinal) ? 1 : -1,
                        };
                        if (extras.Hand[e] < 0) { problems.Add($"bone {name} (grip) is not under a hand; set b3d_hand to left or right."); }
                    }
                    if (extras.Kind[e] == BoneDriver.Blink) { extras.Interval[e] = Number("b3d_interval", 4f, 0.5f, 30f); }
                    break;
            }
            if (extras.Kind[e] != BoneDriver.Spring) { extras.Spring[e] = null; }
        }
        if (model.JointLocals.Length == joints && model.JointInverseBinds.Length == joints)
        {
            var poseNames = new HashSet<string>(StringComparer.Ordinal) { "b3d_grip", "b3d_blink", "b3d_talk" };
            for (int e = 0; e < n; e++)
            {
                IReadOnlyDictionary<string, JsonElement>? boneExtras = model.JointExtras.Length > order[e] ? model.JointExtras[order[e]] : null;
                if (TextOf(boneExtras, "b3d_pose") is { } named) { poseNames.Add(named); }
            }
            ReadClips(model, drivenSlot, indexOf, extras, poseNames, problems);
        }

        // The named poses blend local transforms; rebuilding the exported offsets from them shows the two agree.
        float worst = 0f, turn = 0f;
        for (int e = 0; e < n; e++)
        {
            if (extras.Kind[e] is not (BoneDriver.Grip or BoneDriver.Talk or BoneDriver.Blink)) { continue; }
            Matrix rebuilt = extras.OffsetFor(e, extras.Rest[e]);
            for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) { worst = MathF.Max(worst, MathF.Abs(rebuilt[r, c] - extras.Offset[e][r, c])); }
            float dot = MathF.Abs(Quaternion.Dot(extras.Rest[e].Rotation, extras.Target[e].Rotation));
            turn = MathF.Max(turn, 2f * MathF.Acos(Math.Clamp(dot, 0f, 1f)));
        }
        if (extras.Kind.Any(k => k is BoneDriver.Grip or BoneDriver.Talk or BoneDriver.Blink))
        {
            problems.Add(FormattableString.Invariant($"named poses turn bones up to {MathHelper.ToDegrees(turn):F1}°; rebuilt offsets differ by at most {worst:G3}."));
        }
        foreach (string problem in problems) { TestLog.Write($"Rig {label}: {problem}"); }
        TestLog.Write($"Rig {label}: {n} extra bones, {extras.Springs} springs, " +
            string.Join(", ", new[] { BoneDriver.Look, BoneDriver.Blink, BoneDriver.Grip, BoneDriver.Talk }
                .Select(k => $"{extras.Kind.Count(x => x == k)} {k.ToString().ToLowerInvariant()}")) +
            (extras.Clips.Count == 0 ? "; no state clips." : "; clips: " + string.Join(", ", extras.Clips.Values.Select(c =>
                FormattableString.Invariant($"{c.Name} ({c.Tracks.Select(t => t.Extra).Distinct().Count()} bones, {c.Duration:F2} s)")))) + ".");
        return extras;
    }

    private static BoneDriver DriverOf(IReadOnlyDictionary<string, JsonElement>? extras, string bone, List<string> problems)
    {
        if (TextOf(extras, "b3d_driver") is not { } driver) { return BoneDriver.Static; }
        // Any extra bone a state clip keys plays it; "clip" just says so.
        if (string.Equals(driver, "clip", StringComparison.OrdinalIgnoreCase)) { return BoneDriver.Static; }
        if (Enum.TryParse(driver, ignoreCase: true, out BoneDriver kind) && !int.TryParse(driver, out _)) { return kind; }
        problems.Add($"bone {bone} has b3d_driver \"{driver}\", which this version does not support; it holds its exported pose.");
        return BoneDriver.Static;
    }

    private static string? TextOf(IReadOnlyDictionary<string, JsonElement>? extras, string key) =>
        extras is not null && extras.TryGetValue(key, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static float NumberOf(IReadOnlyDictionary<string, JsonElement>? extras, string key, float fallback, float min, float max,
        string bone, List<string> problems)
    {
        if (extras is null || !extras.TryGetValue(key, out JsonElement value)) { return fallback; }
        if (value.ValueKind != JsonValueKind.Number || !float.IsFinite(value.GetSingle()))
        {
            problems.Add($"bone {bone}: {key} is not a number; using {fallback}.");
            return fallback;
        }
        float clamped = Math.Clamp(value.GetSingle(), min, max);
        if (clamped != value.GetSingle()) { problems.Add($"bone {bone}: {key} {value.GetSingle()} is outside {min}–{max}; using {clamped}."); }
        return clamped;
    }

    /// <summary>A joint's pose in a named animation: its first key on each animated property, the rest as exported.</summary>
    private static LocalPose? PoseOf(GlbModel model, int joint, string animation, LocalPose rest, out int mask)
    {
        mask = 0;
        if (!model.Animations.TryGetValue(animation, out IReadOnlyList<GlbModel.Track>? tracks)) { return null; }
        LocalPose pose = rest;
        foreach (GlbModel.Track track in tracks)
        {
            if (track.Joint != joint) { continue; }
            float[] v = track.Values;
            switch (track.Path)
            {
                case "translation" when track.Width == 3: pose = pose with { Translation = new Vector3(v[0], v[1], v[2]) }; mask |= 1; break;
                case "rotation" when track.Width == 4: pose = pose with { Rotation = Quaternion.Normalize(new Quaternion(v[0], v[1], v[2], v[3])) }; mask |= 2; break;
                case "scale" when track.Width == 3: pose = pose with { Scale = new Vector3(v[0], v[1], v[2]) }; mask |= 4; break;
            }
        }
        return mask != 0 ? pose : null;
    }

    /// <summary>
    /// Reads the <c>b3d_&lt;state&gt;</c> animations as state clips. Keys on driven bones are dropped (the ragdoll owns
    /// them). An export with forced sampling keys every bone; then a bone keyed only at its unposed rest was not really
    /// keyed, and is left to the exported pose.
    /// </summary>
    private static void ReadClips(GlbModel model, Func<int, int> drivenSlot, Dictionary<int, int> extraOf, ExtraBones extras,
        HashSet<string> poseNames, List<string> problems)
    {
        foreach ((string name, IReadOnlyList<GlbModel.Track> tracks) in model.Animations)
        {
            if (poseNames.Contains(name)) { continue; }
            if (!name.StartsWith("b3d_", StringComparison.Ordinal)) { continue; }
            if (!Enum.TryParse(name[4..], ignoreCase: true, out RigStates state) || state == RigStates.None || name[4..].Any(char.IsDigit) ||
                System.Numerics.BitOperations.PopCount((uint)state) != 1)
            {
                problems.Add($"animation {name} is neither a named pose nor a state clip (b3d_{string.Join("|b3d_", ClipPriority.Select(s => s.ToString().ToLowerInvariant()))}); ignored.");
                continue;
            }
            int onDriven = tracks.Where(t => drivenSlot(t.Joint) >= 0).Select(t => t.Joint).Distinct().Count();
            bool sampled = onDriven > 0;
            int unposed = 0;
            var kept = new List<(int, GlbModel.Track)>();
            foreach (GlbModel.Track track in tracks)
            {
                if (!extraOf.TryGetValue(track.Joint, out int e)) { continue; }
                if (sampled && AtBindRest(model, track)) { unposed++; continue; }
                kept.Add((e, track));
            }
            if (onDriven > 0)
            {
                problems.Add($"clip {name} keys {onDriven} limb bones; the ragdoll moves those, so their keys are ignored" +
                    (unposed > 0 ? $", and {unposed} tracks that only hold an extra bone's unposed rest are taken as unkeyed (export with \"Always Sample Animations\" off)." : "."));
            }
            if (kept.Count == 0)
            {
                problems.Add($"clip {name} keys no extra bones; ignored.");
                continue;
            }
            float start = kept.Min(t => t.Item2.Times[0]), end = kept.Max(t => t.Item2.Times[^1]);
            extras.Clips[state] = new Clip { State = state, Name = name, Tracks = [.. kept], Start = start, Duration = end - start };
        }
    }

    /// <summary>Whether a track holds one value, equal to its joint's unposed (bind) local transform.</summary>
    private static bool AtBindRest(GlbModel model, GlbModel.Track track)
    {
        int joint = track.Joint, parent = model.JointParents[joint];
        Matrix bindWorld = Matrix.Invert(model.JointInverseBinds[joint]);
        Matrix bindLocal = parent >= 0 ? bindWorld * model.JointInverseBinds[parent] : bindWorld;
        LocalPose rest = LocalPose.Of(bindLocal);
        int w = track.Width;
        for (int k = 0; k < track.Times.Length; k++)
        {
            float[] v = track.Values;
            int o = k * w;
            bool same = track.Path switch
            {
                "translation" => Vector3.Distance(new Vector3(v[o], v[o + 1], v[o + 2]), rest.Translation) < 1e-4f,
                "scale" => Vector3.Distance(new Vector3(v[o], v[o + 1], v[o + 2]), rest.Scale) < 1e-4f,
                _ => MathF.Abs(Quaternion.Dot(Quaternion.Normalize(new Quaternion(v[o], v[o + 1], v[o + 2], v[o + 3])), rest.Rotation)) > 0.99999f,
            };
            if (!same) { return false; }
        }
        return true;
    }

    /// <summary>The clip a character plays for <paramref name="states"/>: the first active state with a clip.</summary>
    private static Clip? ClipFor(ExtraBones extras, RigStates states)
    {
        if (ForcedClip is { } forced) { states = forced; }
        // A state without its own clip falls back to the one it implies.
        if (states.HasFlag(RigStates.Run)) { states |= RigStates.Walk; }
        if (states.HasFlag(RigStates.Dead)) { states |= RigStates.Ragdoll; }
        if ((states & (RigStates.Aim | RigStates.Use)) != 0) { states |= RigStates.Hold; }
        states |= RigStates.Idle;
        foreach (RigStates state in ClipPriority)
        {
            if (states.HasFlag(state) && extras.Clips.TryGetValue(state, out Clip? clip)) { return clip; }
        }
        return null;
    }

    /// <summary>Seconds into <paramref name="clip"/>: the stride for cycled clips, else since it started, looped or held.</summary>
    private float ClipTime(Clip clip, double since, float? cycle)
    {
        if (clip.Duration <= 0f) { return 0f; }
        if (clip.Cycled && cycle is { } phase) { return phase * clip.Duration; }
        float t = (float)(SimulationSeconds - since);
        return clip.Loops ? t % clip.Duration : MathF.Min(t, clip.Duration);
    }

    /// <summary>Writes <paramref name="clip"/> at <paramref name="time"/> into <paramref name="pose"/>, marking the bones it moves.</summary>
    private static void SampleClip(Clip clip, float time, LocalPose[] pose, bool[] moved)
    {
        float t = clip.Start + time;
        foreach ((int e, GlbModel.Track track) in clip.Tracks)
        {
            float[] times = track.Times, v = track.Values;
            int w = track.Width, last = times.Length - 1;
            int k = 0;
            while (k < last && times[k + 1] <= t) { k++; }
            int next = Math.Min(k + 1, last);
            float f = next == k || track.Step || times[next] <= times[k] ? 0f : Math.Clamp((t - times[k]) / (times[next] - times[k]), 0f, 1f);
            int a = k * w, b = next * w;
            LocalPose p = pose[e];
            switch (track.Path)
            {
                case "translation" when w == 3:
                    p = p with { Translation = Vector3.Lerp(new Vector3(v[a], v[a + 1], v[a + 2]), new Vector3(v[b], v[b + 1], v[b + 2]), f) };
                    break;
                case "scale" when w == 3:
                    p = p with { Scale = Vector3.Lerp(new Vector3(v[a], v[a + 1], v[a + 2]), new Vector3(v[b], v[b + 1], v[b + 2]), f) };
                    break;
                case "rotation" when w == 4:
                    p = p with { Rotation = Quaternion.Normalize(Quaternion.Slerp(
                        Quaternion.Normalize(new Quaternion(v[a], v[a + 1], v[a + 2], v[a + 3])),
                        Quaternion.Normalize(new Quaternion(v[b], v[b + 1], v[b + 2], v[b + 3])), f)) };
                    break;
                default:
                    continue;
            }
            pose[e] = p;
            moved[e] = true;
        }
    }

    /// <summary>
    /// This frame's clip pose for a character: picks the clip for its state, starts a cross-fade on a change, and
    /// samples the playing and fading clips into <see cref="SpringState.Base"/>.
    /// </summary>
    private void PoseClips(SpringState state, ExtraBones extras, in RigInputs inputs, bool restart)
    {
        Array.Copy(extras.Rest, state.Base, extras.Count);
        Array.Clear(state.Clipped);
        state.ClipTurn = state.ClipTime = state.ClipFade = 0f;
        Clip? wanted = ClipsEnabled ? ClipFor(extras, inputs.States) : null;
        if (restart)
        {
            state.Playing = wanted;
            state.Fading = null;
            state.PlayingSince = SimulationSeconds;
            state.FadeStart = double.NegativeInfinity;
        }
        else if (!ReferenceEquals(wanted, state.Playing))
        {
            (state.Fading, state.FadingSince) = (state.Playing, state.PlayingSince);
            state.Playing = wanted;
            state.PlayingSince = SimulationSeconds;
            state.FadeStart = SimulationSeconds;
            state.ClipChanges++;
        }
        float fade = Math.Clamp((float)((SimulationSeconds - state.FadeStart) / ClipFadeSeconds), 0f, 1f);
        if (fade >= 1f) { state.Fading = null; }
        if (state.Playing is { } playing)
        {
            state.ClipTime = ClipTime(playing, state.PlayingSince, inputs.Cycle);
            SampleClip(playing, state.ClipTime, state.Base, state.Clipped);
        }
        if (state.Fading is { } fading)
        {
            Array.Copy(extras.Rest, state.Faded, extras.Count);
            SampleClip(fading, ClipTime(fading, state.FadingSince, inputs.Cycle), state.Faded, state.Clipped);
            for (int e = 0; e < extras.Count; e++)
            {
                if (state.Clipped[e]) { state.Base[e] = LocalPose.Blend(state.Faded[e], state.Base[e], fade); }
            }
            state.ClipFade = fade;
        }
        for (int e = 0; e < extras.Count; e++)
        {
            if (!state.Clipped[e]) { continue; }
            float dot = MathF.Abs(Quaternion.Dot(state.Base[e].Rotation, extras.Rest[e].Rotation));
            state.ClipTurn = MathF.Max(state.ClipTurn, 2f * MathF.Acos(Math.Clamp(dot, 0f, 1f)));
        }
    }

    /// <summary>A named pose blended over the clip pose: only the parts the pose keyed move.</summary>
    private static LocalPose BlendMasked(in LocalPose from, in LocalPose to, int mask, float t) => new(
        (mask & 4) != 0 ? Vector3.Lerp(from.Scale, to.Scale, t) : from.Scale,
        (mask & 2) != 0 ? Quaternion.Slerp(from.Rotation, to.Rotation, t) : from.Rotation,
        (mask & 1) != 0 ? Vector3.Lerp(from.Translation, to.Translation, t) : from.Translation);

    /// <summary>
    /// Poses extra bones, parents first; <paramref name="slotOf"/> gives the slot an extra bone writes to. With a
    /// <paramref name="key"/> (the character), the drivers act; without one (a severed limb's copy) every bone holds its pose.
    /// </summary>
    private void PoseExtraBones(ExtraBones extras, Func<int, int> slotOf, Matrix[] bones, Vector3[] light, bool[] posed, bool[]? severed,
        object? key, in RigInputs inputs)
    {
        if (extras.Count == 0) { return; }
        SpringState? state = null;
        int steps = 0;
        float step = 0f, dt = 0f;
        bool restart = false;
        if (key is not null && extras.Animated)
        {
            state = springStates.GetOrCreateValue(key);
            if (!ReferenceEquals(state.Rig, extras))
            {
                state.Rig = extras;
                state.Tip = new Vector3[extras.Count];
                state.Velocity = new Vector3[extras.Count];
                state.Target = new Vector3[extras.Count];
                state.Live = new bool[extras.Count];
                state.Weight = new float[extras.Count];
                state.Base = new LocalPose[extras.Count];
                state.Faded = new LocalPose[extras.Count];
                state.Clipped = new bool[extras.Count];
                state.Playing = state.Fading = null;
                state.Time = double.NaN;
            }
            double gap = SimulationSeconds - state.Time;
            restart = double.IsNaN(gap) || gap < 0 || gap > SpringMaxGap;
            if (!restart && gap > 0)
            {
                steps = Math.Max(1, (int)Math.Ceiling(gap / SpringStep - 1e-6));
                step = (float)(gap / steps);
                dt = (float)gap;
            }
            if (restart) { springRestarts++; }
            state.Time = SimulationSeconds;
            state.Swing = state.Look = state.Grip = state.Talk = state.Blink = 0f;
            if (extras.Clips.Count > 0) { PoseClips(state, extras, inputs, restart); }
        }
        float blink = HeldDriver == BoneDriver.Blink ? 1f : state is not null ? BlinkWeight(state, extras) : 0f;
        float talk = HeldDriver == BoneDriver.Talk ? 1f : inputs.Talking && state is not null ? TalkWeight(SimulationSeconds, key!) : 0f;

        for (int e = 0; e < extras.Count; e++)
        {
            int slot = slotOf(e), driver = extras.Driver[e];
            int parentSlot = extras.Parent[e] >= 0 ? slotOf(extras.Parent[e]) : driver;
            posed[slot] = posed[driver];
            if (!posed[slot])
            {
                if (state is not null) { state.Live[e] = false; }
                continue;
            }
            Matrix offset = extras.Offset[e];
            BoneDriver kind = extras.Kind[e];
            bool clipped = state is { Clipped.Length: > 0 } && state.Clipped[e];
            LocalPose basePose = clipped ? state!.Base[e] : extras.Rest[e];
            if (clipped) { offset = extras.OffsetFor(e, basePose); }
            if (state is not null && DriversEnabled && kind is BoneDriver.Grip or BoneDriver.Talk or BoneDriver.Blink)
            {
                float goal = kind switch
                {
                    BoneDriver.Grip => HeldDriver == BoneDriver.Grip || extras.Hand[e] == 0 && inputs.LeftHolding || extras.Hand[e] == 1 && inputs.RightHolding ? 1f : 0f,
                    BoneDriver.Talk => talk,
                    _ => blink,
                };
                // Blinks are timed already; grips and the jaw ease in and out.
                float ease = kind == BoneDriver.Blink || restart ? 1f : Math.Clamp(dt / (kind == BoneDriver.Grip ? 0.12f : 0.06f), 0f, 1f);
                float weight = state.Weight[e] += (goal - state.Weight[e]) * ease;
                if (weight > 1e-3f) { offset = extras.OffsetFor(e, BlendMasked(basePose, extras.Target[e], extras.TargetMask[e], weight)); }
                switch (kind)
                {
                    case BoneDriver.Grip: state.Grip = MathF.Max(state.Grip, weight); break;
                    case BoneDriver.Talk: state.Talk = MathF.Max(state.Talk, weight); break;
                    default: state.Blink = MathF.Max(state.Blink, weight); break;
                }
            }
            Matrix bone = offset * bones[parentSlot];
            if (state is not null && DriversEnabled && kind == BoneDriver.Look && inputs.LookTarget is { } target)
            {
                bone *= Aim(bone, extras.Head[e], extras.Tail[e], target, extras.Cone[e], out float turned);
                state.Look = MathF.Max(state.Look, turned);
            }
            if (state is not null && SpringsEnabled && extras.Spring[e] is { } spring)
            {
                bone *= Swing(state, e, spring, bone, extras.Head[e], extras.Tail[e], restart, steps, step);
            }
            bones[slot] = bone;
            light[slot] = light[driver];
            if (severed is not null) { severed[slot] = severed[driver]; }
        }
    }

    /// <summary>All blink bones of a character close together, on one random timer.</summary>
    private float BlinkWeight(SpringState state, ExtraBones extras)
    {
        float interval = 0f;
        for (int e = 0; e < extras.Count; e++) { if (extras.Kind[e] == BoneDriver.Blink) { interval = interval == 0f ? extras.Interval[e] : MathF.Min(interval, extras.Interval[e]); } }
        if (interval <= 0f || !DriversEnabled) { return 0f; }
        double now = SimulationSeconds;
        if (double.IsNaN(state.NextBlink)) { state.NextBlink = now + state.Random.NextDouble() * interval; }
        if (now >= state.NextBlink)
        {
            state.BlinkStart = now;
            state.NextBlink = now + interval * (0.5 + state.Random.NextDouble());
            state.Blinks++;
        }
        float phase = (float)((now - state.BlinkStart) / BlinkSeconds);
        return phase is >= 0f and < 1f ? 1f - MathF.Abs(2f * phase - 1f) : 0f;
    }

    /// <summary>A jaw that opens and closes irregularly, three to six times a second, while the character talks.</summary>
    private static float TalkWeight(double now, object key)
    {
        double phase = (RuntimeHelpers.GetHashCode(key) & 1023) * 0.01;
        double t = now + phase;
        double open = Math.Abs(Math.Sin(t * Math.PI * 4.3)) * (0.65 + 0.35 * Math.Sin(t * 7.1 + 1.3));
        return (float)Math.Clamp(open, 0.0, 1.0);
    }

    /// <summary>The turn about a bone's head that points it at <paramref name="target"/>, at most <paramref name="cone"/> from its pose.</summary>
    private static Matrix Aim(in Matrix bone, Vector3 headModel, Vector3 tailModel, Vector3 target, float cone, out float turned)
    {
        turned = 0f;
        Vector3 head = Vector3.Transform(headModel, bone);
        Vector3 forward = Vector3.Transform(tailModel, bone) - head;
        Vector3 wanted = target - head;
        if (forward.LengthSquared() < 1e-12f || wanted.LengthSquared() < 1e-6f) { return Matrix.Identity; }
        forward.Normalize();
        wanted.Normalize();
        float angle = MathF.Acos(Math.Clamp(Vector3.Dot(forward, wanted), -1f, 1f));
        Vector3 axis = Vector3.Cross(forward, wanted);
        if (axis.LengthSquared() < 1e-12f) { return Matrix.Identity; }
        axis.Normalize();
        turned = MathF.Min(angle, cone);
        return Matrix.CreateTranslation(-head) * Matrix.CreateFromAxisAngle(axis, turned) * Matrix.CreateTranslation(head);
    }

    /// <summary>Steps one spring tip toward its posed target and returns the turn about the bone's head that points at it.</summary>
    private static Matrix Swing(SpringState state, int e, SpringBone spring, in Matrix bone, Vector3 headModel, Vector3 tailModel,
        bool restart, int steps, float step)
    {
        Vector3 head = Vector3.Transform(headModel, bone);
        Vector3 target = Vector3.Transform(tailModel, bone);
        Vector3 rest = target - head;
        float length = rest.Length();
        if (length < 1e-5f) { return Matrix.Identity; }
        if (restart || !state.Live[e] || Vector3.DistanceSquared(target, state.Target[e]) > SpringSnapMetres * SpringSnapMetres)
        {
            state.Tip[e] = target;
            state.Velocity[e] = Vector3.Zero;
            state.Live[e] = true;
        }
        state.Target[e] = target;
        Vector3 tip = state.Tip[e], velocity = state.Velocity[e];
        float omega = MathHelper.TwoPi * spring.Frequency;
        var gravity = new Vector3(0f, -9.81f * spring.Gravity, 0f);
        for (int i = 0; i < steps; i++)
        {
            Vector3 acceleration = omega * omega * (target - tip) - 2f * spring.Damping * omega * velocity + gravity;
            velocity += acceleration * step;
            tip += velocity * step;
            // Keep the bone's length: the tip slides on a sphere round the head.
            Vector3 arm = tip - head;
            float reach = arm.Length();
            tip = reach > 1e-6f ? head + arm * (length / reach) : target;
        }
        Vector3 direction = Vector3.Normalize(tip - head), restDirection = rest / length;
        float angle = MathF.Acos(Math.Clamp(Vector3.Dot(restDirection, direction), -1f, 1f));
        Vector3 axis = Vector3.Cross(restDirection, direction);
        if (axis.LengthSquared() < 1e-12f)
        {
            // Straight ahead needs no turn; straight back has no unique axis, so start again from rest.
            if (angle > 1f) { state.Tip[e] = target; state.Velocity[e] = Vector3.Zero; }
            else { state.Tip[e] = tip; state.Velocity[e] = velocity; }
            return Matrix.Identity;
        }
        axis.Normalize();
        if (angle > spring.MaxAngle)
        {
            angle = spring.MaxAngle;
            tip = head + Vector3.Transform(restDirection, Matrix.CreateFromAxisAngle(axis, angle)) * length;
            // Hitting the limit soaks up half the speed, so the bone does not stick there.
            velocity *= 0.5f;
        }
        state.Tip[e] = tip;
        state.Velocity[e] = velocity;
        state.Swing = MathF.Max(state.Swing, angle);
        return Matrix.CreateTranslation(-head) * Matrix.CreateFromAxisAngle(axis, angle) * Matrix.CreateTranslation(head);
    }

    private string DescribeRigs()
    {
        var parts = new List<string>();
        foreach ((bool female, Skeleton? skeleton) in skeletons)
        {
            if (skeleton is { Extras.Count: > 0 }) { parts.Add($"{Sex(female)} body +{skeleton.Extras.Count} ({skeleton.Extras.Springs} springs, {skeleton.Extras.Driven - skeleton.Extras.Springs} other drivers)"); }
        }
        foreach ((string species, Creature? creature) in creatures)
        {
            if (creature is { Extras.Count: > 0 }) { parts.Add($"{species} +{creature.Extras.Count} ({creature.Extras.Springs} springs, {creature.Extras.Driven - creature.Extras.Springs} other drivers)"); }
        }
        return parts.Count == 0 ? "" : $" Extra bones: {string.Join(", ", parts)}{(SpringsEnabled ? "" : "; springs off")}.";
    }
}
