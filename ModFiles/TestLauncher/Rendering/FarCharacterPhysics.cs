using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Keeps characters the 3D camera can see on full ragdoll physics.
/// Vanilla switches an AI character to "simple physics" once it is offscreen of the 2D camera by
/// <c>SimplePhysicsDistanceOffscreen</c> (5 m for humans; AICharacter.Update): only its collider moves and every limb body is
/// disabled. The 3D view sees far past the 2D camera's screen, and limbs with a disabled body have no pose to draw, so
/// crew and creatures vanished a little past the 2D screen edge (about 25 m down a corridor).
/// A prefix on <c>Ragdoll.SimplePhysicsEnabled</c>'s setter turns a switch to simple physics into a no-op for a character within
/// the character render distance of the 3D camera (creatures outside the hulls: at most <see cref="OutdoorCreatureRange"/>).
/// It applies only while the 3D view is drawing (<see cref="Note"/> each frame); in 2D vanilla's rule is untouched.
/// </summary>
internal static class FarCharacterPhysics
{
    /// <summary>Outside the hulls, swarms of creatures stay on vanilla's cheaper simple physics past this distance (metres).</summary>
    private const float OutdoorCreatureRange = 60f;
    /// <summary>The 3D view counts as off once it hasn't drawn for this long.</summary>
    private const long StaleMilliseconds = 500;

    private static FieldInfo? ragdollCharacter;
    private static PropertyInfo? worldPosition, isHuman;
    private static FieldInfo? currentHull, forceSimple;
    private static Vector2 viewer;
    private static float displayUnits = 100f;
    private static long notedAt = long.MinValue;
    private static int kept;

    internal static bool Enabled { get; set; } = true;

    internal static void Install(Assembly game, Harmony harmony)
    {
        Type ragdoll = game.GetType("Barotrauma.Ragdoll", throwOnError: true)!;
        Type character = game.GetType("Barotrauma.Character", throwOnError: true)!;
        ragdollCharacter = AccessTools.Field(ragdoll, "character") ?? throw new MissingFieldException(ragdoll.FullName, "character");
        forceSimple = AccessTools.Field(ragdoll, "ForceSimplePhysics");
        worldPosition = AccessTools.Property(character, "WorldPosition") ?? throw new MissingMemberException(character.FullName, "WorldPosition");
        isHuman = AccessTools.Property(character, "IsHuman");
        currentHull = AccessTools.Field(character, "CurrentHull");
        MethodInfo setter = AccessTools.PropertySetter(ragdoll, "SimplePhysicsEnabled")
            ?? throw new MissingMethodException(ragdoll.FullName, "set_SimplePhysicsEnabled");
        harmony.Patch(setter, prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(FarCharacterPhysics), nameof(BeforeSet))));
        TestLog.Write("Characters in view of the 3D camera keep full physics.");
    }

    /// <summary>Called each 3D frame with the camera's world position (display units).</summary>
    internal static void Note(Vector2 cameraWorld, float unitsPerMetre)
    {
        viewer = cameraWorld;
        displayUnits = unitsPerMetre;
        notedAt = Environment.TickCount64;
    }

    internal static string Describe() =>
        $"Full physics for characters in 3D view: {(Enabled ? "on" : "off")}; {kept} switches to simple physics skipped since the last report.";

    internal static void ResetCount() => kept = 0;

    private static void BeforeSet(object __instance, ref bool value)
    {
        if (!value || !Enabled || Environment.TickCount64 - notedAt > StaleMilliseconds) { return; }
        if (forceSimple?.GetValue(null) is true) { return; }
        object? owner = ragdollCharacter!.GetValue(__instance);
        if (owner is null || worldPosition!.GetValue(owner) is not Vector2 at) { return; }
        bool indoors = currentHull?.GetValue(owner) is not null;
        bool human = isHuman?.GetValue(owner) is true;
        float range = RenderSettings.CharacterRenderDistance;
        if (!indoors && !human) { range = MathF.Min(range, OutdoorCreatureRange); }
        float reach = range * displayUnits;
        if (Vector2.DistanceSquared(at, viewer) > reach * reach) { return; }
        value = false;
        kept++;
    }
}
