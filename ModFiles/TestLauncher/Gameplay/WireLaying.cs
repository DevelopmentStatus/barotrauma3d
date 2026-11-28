using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Barotrauma3D.Rendering;

namespace Barotrauma3D.Gameplay;

/// <summary>What the 3D view placed while a wire is laid: shared by the gameplay adapter and the cable renderer.</summary>
internal static class WireLayingState
{
    /// <summary>The wire item the local player is laying, while the 3D view steers its cursor.</summary>
    internal static object? Wire { get; set; }
    /// <summary>The reticle is on the back wall, so <see cref="Hit"/> is where a node would go (before the stock snap).</summary>
    internal static bool Valid { get; set; }
    /// <summary>Reticle hit on the wire's back-wall plane, in scene metres.</summary>
    internal static Vector3 Hit { get; set; }
    /// <summary>The laid wire as the 3D scene placed it: its sub, that sub's origin in the scene, and its wall plane.</summary>
    internal static WireSurface Surface { get; set; }
    internal static long Blocked { get; set; }
    private static long sampledAt;

    /// <summary>Sampled in a recent 3D frame; once the 3D view stops sampling (F8), the game's own 2D laying applies.</summary>
    internal static bool Fresh => Wire is not null && Environment.TickCount64 - sampledAt < 250;

    internal static void Stamp() => sampledAt = Environment.TickCount64;

    internal static void Clear()
    {
        Wire = null;
        Valid = false;
    }
}

/// <summary>
/// Laying wire from the 3D view. In 2D, a wire being laid puts its next node at the cursor, clamped to the reach and
/// snapped to the grid by the stock <c>Wire.Update</c>, and Use places it. All wires lie on the back wall, so while
/// the local player lays a wire with the mouse captured, the reticle ray is intersected with that wire's back-wall
/// plane and the hit becomes the stock cursor. When the reticle is not on the back wall (looking away from it, or at
/// a nearer wall or closed door), Use is refused instead of dropping a node somewhere unseen. Removing the last node
/// (secondary use), connecting at a panel and the length limit are left to the game.
/// </summary>
internal sealed class WireLaying
{
    /// <summary>Rays more nearly parallel to the back wall than this never hit it usefully.</summary>
    private const float MinFacing = 0.08f;
    /// <summary>The wire plane is in front of the hull's back face; hits up to this far behind the first hull hit count.</summary>
    private const float WallSlack = 0.2f;

    private static WireLaying? installed;

    private readonly PropertyInfo heldItems, components, currentHull, hullSubmarine, hiddenPosition, drawPosition, wireActive;
    private readonly FieldInfo animController;
    private readonly Type wireType;
    private readonly float displayUnits;

    internal long CursorSets { get; private set; }

    internal WireLaying(Assembly assembly, Harmony harmony)
    {
        Type Get(string name) => assembly.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type character = Get("Character"), item = Get("Item"), submarine = Get("Submarine");
        wireType = Get("Items.Components.Wire");
        heldItems = Required(AccessTools.Property(character, "HeldItems"), character, "HeldItems");
        components = Required(AccessTools.Property(item, "Components"), item, "Components");

        animController = Required(AccessTools.Field(character, "AnimController"), character, "AnimController");
        currentHull = Required(AccessTools.Property(animController.FieldType, "CurrentHull"), animController.FieldType, "CurrentHull");
        hullSubmarine = Required(AccessTools.Property(Get("Hull"), "Submarine"), Get("Hull"), "Submarine");
        hiddenPosition = Required(AccessTools.Property(submarine, "HiddenSubPosition"), submarine, "HiddenSubPosition");
        drawPosition = Required(AccessTools.Property(submarine, "DrawPosition"), submarine, "DrawPosition");
        wireActive = Required(AccessTools.Property(wireType, "IsActive"), wireType, "IsActive");
        displayUnits = (float)AccessTools.Field(Get("Physics"), "DisplayToSimRation").GetRawConstantValue()!;
        MethodInfo use = AccessTools.DeclaredMethod(wireType, "Use", [typeof(float), character])
            ?? throw new MissingMethodException(wireType.FullName, "Use");
        harmony.Patch(use, prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(WireLaying), nameof(BeforeUse))));
        installed = this;
    }

    /// <summary>The wire the player holds and is laying (one end connected, nodes being added), if any.</summary>
    internal object? LaidWire(object player)
    {
        foreach (object? held in (IEnumerable)heldItems.GetValue(player)!)
        {
            if (held is null) { continue; }
            foreach (object component in (IEnumerable)components.GetValue(held)!)
            {
                if (wireType.IsInstanceOfType(component) && wireActive.GetValue(component) is true) { return held; }
            }
        }
        return null;
    }

    /// <summary>
    /// Casts the reticle against the laid wire's back-wall plane, as the scene placed it (<paramref name="surface"/>,
    /// or null when the wire is not in the 3D scene, which refuses Use). <paramref name="blocked"/> is the distance
    /// to the first hull surface or closed panel along the ray.
    /// </summary>
    internal void Sample(object wire, WireSurface? surface, Vector3 origin, Vector3 direction, float blocked)
    {
        WireLayingState.Wire = wire;
        WireLayingState.Valid = false;
        WireLayingState.Stamp();
        if (surface is not { } placed || direction.Z > -MinFacing) { return; }
        float distance = (placed.Z - origin.Z) / direction.Z;
        if (distance <= FirstPersonCamera.NearClip || distance > blocked + WallSlack) { return; }
        WireLayingState.Surface = placed;
        WireLayingState.Hit = origin + direction * distance;
        WireLayingState.Valid = true;
    }

    /// <summary>
    /// The stock cursor for a scene point on the laid wire's wall. The scene can hold more than one sub (a docked
    /// outpost shares its sub's scene), so the point is taken back to the world through the wire's own sub:
    /// scene metres are display units from that sub's DrawPosition + HiddenSubPosition, offset by its origin in the
    /// scene. Like the stock UpdateLocalCursor, the cursor is then relative to the DrawPosition of the sub whose hull
    /// the player is in, or the world position itself outside every hull.
    /// </summary>
    internal Vector2 Cursor(object player, Vector3 scene, WireSurface surface)
    {
        CursorSets++;
        Vector2 world = (new Vector2(scene.X, scene.Y) - surface.Origin) * displayUnits +
            (Vector2)drawPosition.GetValue(surface.Sub)! + (Vector2)hiddenPosition.GetValue(surface.Sub)!;
        object? hull = animController.GetValue(player) is { } ragdoll ? currentHull.GetValue(ragdoll) : null;
        return hull is not null && hullSubmarine.GetValue(hull) is { } hullSub ? world - (Vector2)drawPosition.GetValue(hullSub)! : world;
    }

    private static bool BeforeUse(object __instance, ref bool __result)
    {
        if (installed is null || !WireLayingState.Fresh || WireLayingState.Wire is not { } wire || WireLayingState.Valid) { return true; }
        // Only the wire the 3D view is steering, used by the player steering it.
        foreach (object component in (IEnumerable)installed.components.GetValue(wire)!)
        {
            if (!ReferenceEquals(component, __instance)) { continue; }
            WireLayingState.Blocked++;
            __result = false;
            return false;
        }
        return true;
    }

    private static T Required<T>(T? member, Type type, string name) where T : MemberInfo =>
        member ?? throw new MissingMemberException(type.FullName, name);
}
