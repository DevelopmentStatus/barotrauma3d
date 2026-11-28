using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Remembers which particles a loose item emitted (a lit flare on the floor, a burning item), so the 3D particle
/// draws place them at the item's own depth instead of spreading them across the room by pool slot. Loose items
/// draw on the character plane (Z = 0); see EntitySprites.
/// </summary>
internal static class ItemParticleSource
{
    /// <summary>Depth (metres) of loose items in the interior: the character plane.</summary>
    internal const float LooseDepth = 0f;

    private static readonly ConditionalWeakTable<object, object> loose = new();
    [ThreadStatic] private static object? emitting;
    private static Type? itemType;
    private static PropertyInfo? parentInventory;
    private static FieldInfo? body;
    private static PropertyInfo? bodyEnabled;

    internal static void Install(Assembly game, Harmony harmony)
    {
        Type effect = game.GetType("Barotrauma.StatusEffect", throwOnError: true)!;
        Type manager = game.GetType("Barotrauma.Particles.ParticleManager", throwOnError: true)!;
        Type prefab = game.GetType("Barotrauma.Particles.ParticlePrefab", throwOnError: true)!;
        itemType = game.GetType("Barotrauma.Item", throwOnError: true)!;
        parentInventory = AccessTools.Property(itemType, "ParentInventory") ?? throw new MissingMemberException(itemType.FullName, "ParentInventory");
        body = AccessTools.Field(itemType, "body") ?? throw new MissingMemberException(itemType.FullName, "body");
        bodyEnabled = AccessTools.Property(body.FieldType, "Enabled") ?? throw new MissingMemberException(body.FieldType.FullName, "Enabled");
        MethodInfo apply = AccessTools.DeclaredMethod(effect, "ApplyProjSpecific")
            ?? throw new MissingMethodException(effect.FullName, "ApplyProjSpecific");
        MethodInfo create = AccessTools.GetDeclaredMethods(manager).Single(method => method.Name == "CreateParticle" &&
            method.GetParameters() is var parameters && parameters.Length == 9 && parameters[0].ParameterType == prefab);
        harmony.Patch(apply, prefix: Patch(nameof(Begin)), finalizer: Patch(nameof(End)));
        harmony.Patch(create, postfix: Patch(nameof(Tag)));

        static HarmonyMethod Patch(string name) => new(AccessTools.DeclaredMethod(typeof(ItemParticleSource), name));
    }

    /// <summary>True when the particle was emitted by an item lying loose in the world (not held, not in an inventory).</summary>
    internal static bool FromLooseItem(object particle) => loose.TryGetValue(particle, out _);

    private static void Begin(object __1, out object? __state)
    {
        __state = emitting;
        emitting = null;
        try
        {
            if (__1 is not null && itemType!.IsInstanceOfType(__1) && parentInventory!.GetValue(__1) is null &&
                body!.GetValue(__1) is { } physics && (bool)bodyEnabled!.GetValue(physics)!)
            {
                emitting = __1;
            }
        }
        catch (Exception error)
        {
            TestLog.Write($"Item particle source check failed. {error.GetBaseException().Message}");
        }
    }

    private static void End(object? __state) => emitting = __state;

    private static void Tag(object? __result)
    {
        if (__result is null) { return; }
        // The stock manager recycles particles; a reused one belongs to whoever emits it next.
        loose.Remove(__result);
        if (emitting is { } item) { loose.Add(__result, item); }
    }
}
