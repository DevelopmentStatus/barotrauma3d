using System.Runtime.CompilerServices;
using Barotrauma3D.VisualConstraints;
using Microsoft.Xna.Framework;
using Numerics = System.Numerics;

namespace Barotrauma3D.Rendering;

internal sealed partial class CharacterModels
{
    private const float SpringTeleportMetres = 2f;
    private const int SpringCatchupTicks = 8;
    internal static bool BoneSpringFixtureEnabled { get; } =
        Environment.GetEnvironmentVariable("BAROTRAUMA3D_BONE_SPRING_FIXTURE") == "1";
    private const string FixtureSpecies = "Mudraptor";
    private readonly ConditionalWeakTable<object, TailSpringState> tailSprings = new();

    private sealed class TailSpringState
    {
        internal readonly BoneSpring Solver = new(Numerics.Vector3.UnitZ, 2.25f, 0.6f, 0.35f, SpringTeleportMetres);
        internal long Tick = -1;
        internal Vector2 Root;
        internal object? Frame;
        internal float Heading;
        internal bool Mirrored;
        internal float Correction;
    }

    internal bool CreatureHasSpring(string species) => BoneSpringFixtureEnabled
        && species.Equals(FixtureSpecies, StringComparison.OrdinalIgnoreCase)
        && CreatureOf(species)?.SpringTail.HasValue == true;

    private (int Joint, int Tip)? FindSpringTail(string species, string path, GlbModel model)
    {
        if (!BoneSpringFixtureEnabled || !species.Equals(FixtureSpecies, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFullPath(path).Equals(Path.GetFullPath(Path.Combine(root,
                "Creatures", FixtureSpecies, FixtureSpecies + ".glb")), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        int joint = Array.IndexOf(model.JointNames, "L20_Tail3");
        int tip = Array.IndexOf(model.JointNames, "L29_TailEnd");
        if (joint < 0 || tip < 0) { return null; }
        TestLog.Write("BoneSpring fixture enabled for the stock Mudraptor distal tail.");
        return (joint, tip);
    }

    // Both skinning paths and all LODs consume these matrices. The source limb data stays read-only.
    private float ApplyCreatureSpring(Creature creature, CreatureRequest request)
    {
        if (creature.SpringTail is not { } binding || request.Key is not { } key
            || request.SpringSample is not { } sample) { return 0f; }

        int joint = binding.Joint, tip = binding.Tip;
        if (!creatureValid[joint] || !creatureValid[tip] || creatureSevered[joint] || creatureSevered[tip])
        {
            tailSprings.Remove(key);
            return 0f;
        }

        CreatureLimbPose pose = request.Limbs[creature.JointLimb[joint]];
        if (!float.IsFinite(sample.Root.X) || !float.IsFinite(sample.Root.Y) || !float.IsFinite(pose.SimulationRotation))
        {
            tailSprings.Remove(key);
            return 0f;
        }
        TailSpringState state = tailSprings.GetOrCreateValue(key);
        bool mirrored = pose.Dir < 0f;
        long elapsed = sample.Tick - state.Tick;
        bool reset = state.Tick < 0 || elapsed < 0 || elapsed > SpringCatchupTicks || state.Mirrored != mirrored
            || !ReferenceEquals(state.Frame, sample.Frame)
            || Vector2.DistanceSquared(state.Root, sample.Root) > SpringTeleportMetres * SpringTeleportMetres;
        if (reset)
        {
            state.Solver.Reset();
            state.Solver.Step(new Numerics.Vector3(sample.Root.X, sample.Root.Y, 0f), pose.SimulationRotation);
            state.Correction = 0f;
        }
        else if (elapsed > 0)
        {
            // At low render rates, estimate the missing headings between the two simulation samples.
            float turn = MathHelper.WrapAngle(pose.SimulationRotation - state.Heading);
            Numerics.Vector3 rootMetres = new(sample.Root.X, sample.Root.Y, 0f);
            for (int i = 1; i <= elapsed; i++)
            {
                float heading = i == elapsed ? pose.SimulationRotation : state.Heading + turn * i / elapsed;
                Numerics.Quaternion rotation = state.Solver.Step(rootMetres, heading);
                state.Correction = 2f * MathF.Atan2(rotation.Z, rotation.W);
            }
        }
        if (reset || elapsed > 0)
        {
            state.Tick = sample.Tick;
            state.Root = sample.Root;
            state.Frame = sample.Frame;
            state.Mirrored = mirrored;
            state.Heading = pose.SimulationRotation;
        }
        if (state.Correction == 0f) { return 0f; }

        // The creature palette was built in the render frame. Apply a planar rotation about the
        // posed GLB joint head, conjugated by the same view turn as the upstream ragdoll pose.
        Matrix unturn = Matrix.Invert(request.Turn);
        Vector3 pivot = Vector3.Transform(creature.Model.JointHeads[joint], creatureBones[joint] * unturn);
        Matrix correction = unturn * Matrix.CreateTranslation(-pivot) * Matrix.CreateRotationZ(state.Correction)
            * Matrix.CreateTranslation(pivot) * request.Turn;
        creatureBones[joint] *= correction;
        creatureBones[tip] *= correction;

        // Expand the visibility sphere by the largest centre shift. Each rotated mesh keeps its radius.
        return MathF.Max(CentreShift(pose.Position), CentreShift(request.Limbs[creature.JointLimb[tip]].Position));

        float CentreShift(Vector2 position)
        {
            Vector3 centre = Vector3.Transform(new Vector3(position, request.Depth), request.Turn);
            return Vector3.Distance(centre, Vector3.Transform(centre, correction));
        }
    }
}
