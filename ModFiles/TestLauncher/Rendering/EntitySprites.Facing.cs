using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Characters turn to face the machine they are operating (terminals, repairs, deconstructors, research benches,
/// cabinets) and turn back to their stock facing once they let go. Purely visual, like <see cref="BodyYaw"/>.
/// </summary>
internal sealed partial class EntitySprites
{
    /// <summary>Eased yaw per NPC while it faces a machine or is still turning back from one.</summary>
    private readonly ConditionalWeakTable<object, BodyYaw> machineFacing = new();

    /// <summary>
    /// Yaw (camera convention) for the local body while it operates a machine, set during <see cref="Draw"/>;
    /// null when it isn't using one.
    /// </summary>
    internal float? LocalMachineYaw { get; private set; }

    /// <summary>
    /// The yaw from a body standing at (<paramref name="x"/>, <paramref name="depth"/>) towards the centre of the
    /// item the character has selected, or null when it isn't operating one. Chairs, beds and ladders are secondary
    /// selections and keep their own poses; periscope users already stand inside the station.
    /// </summary>
    private float? UsedMachineYaw(object character, object submarine, float x, float depth)
    {
        if (selectedPrimaryItem(character) is not { } item || entityRemoved(item) || !InScene(owner(item), submarine))
        {
            return null;
        }
        Vector2 origin = subDraw(submarine) + subHidden(submarine);
        Vector2 Local(Vector2 world) => (world - origin) / displayUnits;
        Vector2 at = Local(entityDraw(item));
        float itemDepth;
        if (ResolveProp(item) is (string name, PropModels.Piece piece))
        {
            if (IsOperatedStation(name)) { return null; }
            Matrix world = PropWorld(item, piece, at, BackWallDepth(item, submarine, Local), front: false);
            Vector3 centre = Vector3.Transform((piece.Min + piece.Max) * 0.5f, world);
            at.X = centre.X;
            itemDepth = centre.Z;
        }
        // Loose items (crates on the floor) share the character's plane; fixtures hang on the back wall.
        else if (itemBody(item) is { } body && bodyEnabled(body)) { itemDepth = depth; }
        else { itemDepth = BackWallDepth(item, submarine, Local); }

        var toward = new Vector2(at.X - x, itemDepth - depth);
        return toward.LengthSquared() < 0.01f ? null : MathF.Atan2(toward.Y, toward.X);
    }

    /// <summary>
    /// The modelled NPC's turn this frame: towards its machine while operating it, then easing back to the stock
    /// left/right facing. Null when no turn applies.
    /// </summary>
    private Matrix? NpcMachineTurn(object character, object submarine, float pivotX, float depth, float direction, float step)
    {
        float stock = direction < 0f ? MathF.PI : 0f;
        float? machine = UsedMachineYaw(character, submarine, pivotX, depth);
        if (!machineFacing.TryGetValue(character, out BodyYaw? turn))
        {
            if (machine is null) { return null; }
            turn = new BodyYaw();
            turn.Reset(stock);
            machineFacing.Add(character, turn);
        }
        turn.UpdateThirdPerson(machine ?? stock, step);
        if (machine is null && MathF.Abs(BodyYaw.WrapPi(turn.Shown - stock)) < 0.01f)
        {
            machineFacing.Remove(character);
            return null;
        }
        return CharacterModels.TurnTo(pivotX, depth, direction, turn.Shown);
    }

    /// <summary>
    /// The local swimmer: turns the drawn ragdoll in its own 2D plane, about the head (so the first-person eye stays
    /// put), until the torso points along the stroke's 3D elevation (<see cref="PlayerViewState.SwimElevation"/>),
    /// weighted by <see cref="PlayerViewState.SwimBlend"/>. Applied before the yaw turn. Purely visual.
    /// </summary>
    private static Matrix SwimTilt(in PlayerViewState view, in LimbPose torso) =>
        RotateSwimmer(new Vector2(view.Head.X, view.Head.Y), SwimTiltAngle(view, torso));

    /// <summary>The local swimmer's in-plane turn (radians, counter-clockwise) that <see cref="SwimTilt(in PlayerViewState, in LimbPose)"/> applies.</summary>
    private static float SwimTiltAngle(in PlayerViewState view, in LimbPose torso)
    {
        float delta = SwimTiltAngle(view.SwimElevation, view.SwimBlend, torso.Rotation, torso.Dir);
        float facing = torso.Dir < 0f ? -1f : 1f;
        return delta + facing * view.SwimPitchAdjustment;
    }

    /// <summary>
    /// The same tilt for any swimmer, about <paramref name="pivot"/>: the local body pivots about its head, other 3D
    /// players (from the server relay) about their torso.
    /// </summary>
    private static Matrix SwimTilt(float elevation, float blend, Vector2 pivot, in LimbPose torso)
    {
        if (blend <= 0f || !torso.Valid) { return Matrix.Identity; }
        return RotateSwimmer(pivot, SwimTiltAngle(elevation, blend, torso.Rotation, torso.Dir));
    }

    internal static float SwimTiltAngle(float elevation, float blend, float rotation, float facing)
    {
        if (blend <= 0f) { return 0f; }
        float dir = facing < 0f ? -1f : 1f;
        // The torso's up axis (towards the head) is (-sin r, cos r); measure its elevation on the facing side.
        float actual = MathF.Atan2(MathF.Cos(rotation), -MathF.Sin(rotation) * dir);
        return dir * BodyYaw.WrapPi(elevation - actual) * blend;
    }

    private static Matrix RotateSwimmer(Vector2 pivot, float delta)
    {
        if (delta == 0f) { return Matrix.Identity; }
        return Matrix.CreateTranslation(-pivot.X, -pivot.Y, 0f) * Matrix.CreateRotationZ(delta) *
            Matrix.CreateTranslation(pivot.X, pivot.Y, 0f);
    }
}
