using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

internal static class CaveWallVfx
{
    private static readonly ConditionalWeakTable<object, ParticleAnchor> anchors = new();
    private static Func<object, Vector2?, ExteriorRenderer.WallImpact?>? project;
    private static float units;
    [ThreadStatic] private static Emission? emitting;

    internal static void Install(Assembly game, Harmony harmony, float displayUnitsPerMetre,
        Func<object, Vector2?, ExteriorRenderer.WallImpact?> projectImpact)
    {
        Type wall = game.GetType("Barotrauma.DestructibleLevelWall", throwOnError: true)!;
        Type manager = game.GetType("Barotrauma.Particles.ParticleManager", throwOnError: true)!;
        Type prefab = game.GetType("Barotrauma.Particles.ParticlePrefab", throwOnError: true)!;
        MethodInfo hit = AccessTools.DeclaredMethod(wall, "AddDamageProjSpecific", [typeof(float), typeof(Vector2)])
            ?? throw new MissingMethodException(wall.FullName, "AddDamageProjSpecific");
        MethodInfo shatter = AccessTools.DeclaredMethod(wall, "CreateFragments", Type.EmptyTypes)
            ?? throw new MissingMethodException(wall.FullName, "CreateFragments");
        MethodInfo create = AccessTools.GetDeclaredMethods(manager).Single(method => method.Name == "CreateParticle" &&
            method.GetParameters() is var parameters && parameters.Length == 9 && parameters[0].ParameterType == prefab);

        harmony.Patch(create, postfix: Patch(nameof(AnchorParticle)));
        harmony.Patch(hit, prefix: Patch(nameof(BeginHit)), finalizer: Patch(nameof(EndEmission)));
        harmony.Patch(shatter, prefix: Patch(nameof(BeginBreak)), finalizer: Patch(nameof(EndEmission)));
        units = displayUnitsPerMetre;
        project = projectImpact;

        static HarmonyMethod Patch(string name) => new(AccessTools.DeclaredMethod(typeof(CaveWallVfx), name));
    }

    internal static ParticleAnchor? Anchor(object particle) => anchors.TryGetValue(particle, out ParticleAnchor? anchor) ? anchor : null;

    private static void BeginHit(object __instance, float __0, Vector2 __1, out Emission? __state)
    {
        __state = emitting;
        emitting = null;
        if (__0 > 0f) { BeginEmission(__instance, __1); }
    }

    private static void BeginBreak(object __instance, out Emission? __state)
    {
        __state = emitting;
        emitting = null;
        BeginEmission(__instance, null);
    }

    private static void BeginEmission(object wall, Vector2? worldHit)
    {
        try
        {
            if (project?.Invoke(wall, worldHit) is { } impact) { emitting = new Emission(impact, worldHit is null); }
        }
        catch (Exception error)
        {
            TestLog.Write($"Cave wall impact placement failed. {error.GetBaseException().Message}");
        }
    }

    private static void EndEmission(Emission? __state) => emitting = __state;

    private static void AnchorParticle(object? __result, Vector2 __1)
    {
        if (__result is null) { return; }
        // The stock manager recycles particles, including later emissions that have no cave anchor.
        anchors.Remove(__result);
        if (emitting is not { } emission) { return; }
        ExteriorRenderer.WallImpact impact = emission.Impact;
        Random random = Random.Shared;
        Vector3 start = impact.Point + impact.Normal * (emission.Breaking ? 0.33f : 0.18f);
        Vector2 original = __1 / units;
        Vector2 offset = new Vector2(start.X, start.Y) - original;
        if (emission.Breaking) { offset *= 0.78f; }
        float jitter = emission.Breaking ? 0.42f : 0.12f;
        offset += new Vector2(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * jitter;
        float drift = impact.Normal.Z * (emission.Breaking ? 1.7f : 1.1f) + (random.NextSingle() - 0.5f) * 0.7f;
        anchors.Add(__result, new ParticleAnchor(offset, start.Z + (random.NextSingle() - 0.5f) * jitter, drift, impact.Dust));
    }

    private readonly record struct Emission(ExteriorRenderer.WallImpact Impact, bool Breaking);

    internal sealed record ParticleAnchor(Vector2 Offset, float Depth, float Drift, Vector3 Tint);
}
