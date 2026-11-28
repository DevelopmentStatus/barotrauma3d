using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Barotrauma3D.Rendering;

namespace Barotrauma3D.Gameplay;

/// <summary>What the 3D view aims at while an attachable item is held: shared by the gameplay adapter and the ghost renderer.</summary>
internal static class AttachState
{
    /// <summary>The held attachable item, while the 3D view steers its attach position (Aim held, mouse captured).</summary>
    internal static object? Item { get; set; }
    /// <summary>Its Holdable component, for the stock attach position and checks.</summary>
    internal static object? Holdable { get; set; }
    internal static object? Player { get; set; }
    /// <summary>The reticle is on the back wall, so the stock attach position follows it.</summary>
    internal static bool Valid { get; set; }
    internal static Vector3 Hit { get; set; }
    internal static long Blocked { get; set; }
    private static long sampledAt;

    internal static bool Fresh => Item is not null && Environment.TickCount64 - sampledAt < 250;
    internal static void Stamp() => sampledAt = Environment.TickCount64;

    internal static void Clear()
    {
        Item = Holdable = Player = null;
        Valid = false;
    }
}

/// <summary>
/// Attaching held items (signal components, buttons, lights and the like) from the 3D view. In 2D you hold Aim, the
/// stock <c>Holdable</c> draws a half-transparent copy of the item where it will go (its private GetAttachPosition: the
/// cursor, clamped to the reach, stopped at walls and snapped to the grid) and Use attaches it there. In the 3D view
/// the cursor otherwise points 10 m along the view, so while Aim is held with an attachable item, the reticle ray is
/// intersected with the back-wall layer the item will sit on and that hit becomes the stock cursor. Use is refused
/// while the reticle is off the back wall. The game still decides the snap, the reach and whether the spot is allowed.
/// </summary>
internal sealed class AttachPlacement
{
    private const float MinFacing = 0.08f;
    private const float WallSlack = 0.2f;

    private static AttachPlacement? installed;

    private readonly PropertyInfo heldItems, components, itemSprite, spriteDepth, attachable, attached, reattachable, currentHull, hullSubmarine, drawPosition;
    private readonly FieldInfo animController;
    private readonly Type holdableType;
    private readonly MethodInfo keyDown;
    private readonly object[] aimKey;

    internal long CursorSets { get; private set; }

    internal AttachPlacement(Assembly assembly, Harmony harmony)
    {
        Type Get(string name) => assembly.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type character = Get("Character"), item = Get("Item"), input = Get("InputType");
        holdableType = Get("Items.Components.Holdable");
        heldItems = Required(AccessTools.Property(character, "HeldItems"), character, "HeldItems");
        components = Required(AccessTools.Property(item, "Components"), item, "Components");
        itemSprite = Required(AccessTools.Property(item, "Sprite"), item, "Sprite");
        spriteDepth = Required(AccessTools.Property(itemSprite.PropertyType, "Depth"), itemSprite.PropertyType, "Depth");
        attachable = Required(AccessTools.Property(holdableType, "Attachable"), holdableType, "Attachable");
        attached = Required(AccessTools.Property(holdableType, "Attached"), holdableType, "Attached");
        reattachable = Required(AccessTools.Property(holdableType, "Reattachable"), holdableType, "Reattachable");
        animController = Required(AccessTools.Field(character, "AnimController"), character, "AnimController");
        currentHull = Required(AccessTools.Property(animController.FieldType, "CurrentHull"), animController.FieldType, "CurrentHull");
        hullSubmarine = Required(AccessTools.Property(Get("Hull"), "Submarine"), Get("Hull"), "Submarine");
        drawPosition = Required(AccessTools.Property(Get("Submarine"), "DrawPosition"), Get("Submarine"), "DrawPosition");
        keyDown = AccessTools.DeclaredMethod(character, "IsKeyDown", [input]) ?? throw new MissingMethodException(character.FullName, "IsKeyDown");
        aimKey = [Enum.Parse(input, "Aim")];
        MethodInfo use = AccessTools.DeclaredMethod(holdableType, "Use", [typeof(float), character])
            ?? throw new MissingMethodException(holdableType.FullName, "Use");
        harmony.Patch(use, prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(AttachPlacement), nameof(BeforeUse))));
        installed = this;
    }

    /// <summary>The attachable item the player holds while aiming, and its Holdable, if any.</summary>
    internal (object Item, object Holdable)? Aimed(object player)
    {
        if (keyDown.Invoke(player, aimKey) is not true) { return null; }
        foreach (object? held in (IEnumerable)heldItems.GetValue(player)!)
        {
            if (held is null) { continue; }
            foreach (object component in (IEnumerable)components.GetValue(held)!)
            {
                if (holdableType.IsInstanceOfType(component) && attachable.GetValue(component) is true &&
                    reattachable.GetValue(component) is true && attached.GetValue(component) is not true)
                {
                    return (held, component);
                }
            }
        }
        return null;
    }

    /// <summary>The back-wall layer an attached item's sprite sits on (the same rule as the other wall items).</summary>
    internal float Plane(object item) =>
        -(ShipInterior.HalfDepth - 0.12f) + (0.5f - (itemSprite.GetValue(item) is { } sprite ? (float)spriteDepth.GetValue(sprite)! : 0.5f)) * 0.12f;

    internal void Sample(object player, object item, object holdable, Vector3 origin, Vector3 direction, float blocked)
    {
        AttachState.Item = item;
        AttachState.Holdable = holdable;
        AttachState.Player = player;
        AttachState.Valid = false;
        AttachState.Stamp();
        if (!SceneFrame.Known || direction.Z > -MinFacing) { return; }
        float distance = (Plane(item) - origin.Z) / direction.Z;
        if (distance <= FirstPersonCamera.NearClip || distance > blocked + WallSlack) { return; }
        AttachState.Hit = origin + direction * distance;
        AttachState.Valid = true;
    }

    /// <summary>The stock cursor for a scene point: relative to the DrawPosition of the sub whose hull the player is in, or the world point outside.</summary>
    internal Vector2 Cursor(object player, Vector3 scene)
    {
        CursorSets++;
        Vector2 world = SceneFrame.ToWorld(scene);
        object? hull = animController.GetValue(player) is { } ragdoll ? currentHull.GetValue(ragdoll) : null;
        return hull is not null && hullSubmarine.GetValue(hull) is { } sub ? world - (Vector2)drawPosition.GetValue(sub)! : world;
    }

    private static bool BeforeUse(object __instance, ref bool __result)
    {
        if (installed is null || !AttachState.Fresh || AttachState.Valid || !ReferenceEquals(__instance, AttachState.Holdable)) { return true; }
        AttachState.Blocked++;
        __result = false;
        return false;
    }

    private static T Required<T>(T? member, Type type, string name) where T : MemberInfo =>
        member ?? throw new MissingMemberException(type.FullName, name);
}
