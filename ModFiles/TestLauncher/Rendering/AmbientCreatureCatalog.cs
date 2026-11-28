using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// The game's own background creatures (<c>BackgroundCreaturePrefab</c>, Content/BackgroundCreatures) read on the game
/// thread for the loaded level: textures, glow sprites, speeds, school sizes, depth bands and the biome-weighted
/// commonness. Stock units (display pixels, parallax depth 0–10000) are converted to metres here.
/// </summary>
internal static class AmbientCreatureCatalog
{
    /// <summary>Stock parallax depth that maps to the far end of the band.</summary>
    private const float StockMaxDepth = 10000f;
    /// <summary>Open water beside the swim lane where the creatures live, as distance from the centre plane.</summary>
    internal const float NearBand = 4f, BandSpan = 30f;

    internal enum Motion { Swim, Pulse, Drift }

    internal sealed record Species(
        string Name, RoomSprite Body, Vector2 BodyOrigin, RoomSprite? Glow, Vector2 GlowOrigin, Motion Motion,
        float Speed, float Wander, float WanderZ, int SwarmMin, int SwarmMax, float SwarmRadius, float Cohesion,
        float MinOffset, float MaxOffset, bool Rotate, bool Flip, float MetresPerPixel, int MaxCount,
        float FlashInterval, float FlashDuration, float Commonness)
    {
        internal float Width => Body.Source.Width * MetresPerPixel;
    }

    internal sealed record Catalog(Species[] Species, int Schools, string Note);

    internal static Catalog Read(Assembly game, object level)
    {
        Type? prefab = game.GetType("Barotrauma.BackgroundCreaturePrefab");
        if (prefab is null) { return new([], 0, "this build has no BackgroundCreaturePrefab"); }
        Type physics = game.GetType("Barotrauma.Physics", throwOnError: true)!;
        float units = (float)AccessTools.Field(physics, "DisplayToSimRation").GetRawConstantValue()!;
        object? levelData = Member(level, "LevelData");
        object? parameters = Member(level, "GenerationParams");
        int amount = parameters is null ? 80 : Convert.ToInt32(Member(parameters, "BackgroundCreatureAmount") ?? 80);
        MethodInfo? commonness = AccessTools.Method(prefab, "GetCommonness");
        object? collection = AccessTools.Field(prefab, "Prefabs")?.GetValue(null) ?? AccessTools.Property(prefab, "Prefabs")?.GetValue(null);

        var result = new List<Species>();
        var skipped = new List<string>();
        foreach (object entry in collection is IEnumerable list ? list.Cast<object>() : [])
        {
            string name = Member(entry, "Identifier")?.ToString() ?? Member(entry, "Name")?.ToString() ?? "?";
            try
            {
                float weight = commonness is null ? Float(entry, "Commonness", 1f)
                    : Convert.ToSingle(commonness.Invoke(entry, [levelData]));
                if (weight <= 0f) { continue; }
                object? deformable = Member(entry, "DeformableSprite");
                object? sprite = Member(entry, "Sprite") ?? (deformable is null ? null : Member(deformable, "Sprite"));
                if (!TryReadSprite(sprite, out RoomSprite body, out Vector2 bodyOrigin)) { skipped.Add(name); continue; }
                object? lightDeformable = Member(entry, "DeformableLightSprite");
                object? light = Member(entry, "LightSprite") ?? (lightDeformable is null ? null : Member(lightDeformable, "Sprite"));
                RoomSprite? glow = TryReadSprite(light, out RoomSprite g, out Vector2 glowOrigin) ? g : null;

                bool rotate = !Bool(entry, "DisableRotation");
                float flashInterval = Float(entry, "FlashInterval", 0f);
                float metresPerPixel = Float(entry, "Scale", 1f) / units;
                float width = body.Source.Width * metresPerPixel;
                // Small creatures read too small at 10–35 m once parallax becomes real perspective.
                if (width < 4f) { metresPerPixel *= 2f; }
                Motion motion = flashInterval > 0f || width > 12f ? Motion.Drift
                    : rotate ? Motion.Swim : Motion.Pulse;
                float minDepth = Float(entry, "MinDepth", 10f), maxDepth = Float(entry, "MaxDepth", 1000f);
                result.Add(new Species(name, body, bodyOrigin, glow, glow is null ? default : glowOrigin, motion,
                    Speed: Float(entry, "Speed", 1f) / units,
                    Wander: Float(entry, "WanderAmount", 0f),
                    WanderZ: Float(entry, "WanderZAmount", 0f),
                    SwarmMin: Math.Max(1, Int(entry, "SwarmMin", 1)),
                    SwarmMax: Math.Max(1, Int(entry, "SwarmMax", 1)),
                    SwarmRadius: Float(entry, "SwarmRadius", 200f) / units,
                    Cohesion: Float(entry, "SwarmCohesion", 0.2f),
                    MinOffset: Offset(minDepth), MaxOffset: Math.Max(Offset(maxDepth), Offset(minDepth) + 0.5f),
                    Rotate: rotate, Flip: !Bool(entry, "DisableFlipping"), MetresPerPixel: metresPerPixel,
                    MaxCount: Int(entry, "MaxCount", 1000),
                    FlashInterval: flashInterval, FlashDuration: Math.Max(Float(entry, "FlashDuration", 0f), 0.05f),
                    Commonness: weight));
            }
            catch (Exception error) { skipped.Add($"{name} ({error.GetBaseException().Message})"); }
        }
        // Vanilla scatters BackgroundCreatureAmount swarms over the whole level; locally a fraction of that is visible.
        int schools = Math.Clamp((int)MathF.Round(amount * 0.15f), 0, 16);
        string note = skipped.Count == 0 ? "" : $"; skipped {string.Join(", ", skipped)}";
        return new(result.ToArray(), schools, $"{result.Count} species for this level, {schools} schools (stock amount {amount}){note}");
    }

    /// <summary>Stock parallax depth to distance from the centre plane.</summary>
    private static float Offset(float stockDepth) =>
        ShipInterior.HalfDepth + NearBand + Math.Clamp(stockDepth / StockMaxDepth, 0f, 1f) * BandSpan;

    private static bool TryReadSprite(object? sprite, out RoomSprite result, out Vector2 origin)
    {
        result = default;
        origin = default;
        // Reading Texture loads the lazily loaded atlas.
        if (sprite is null || Member(sprite, "Texture") is not Texture2D { IsDisposed: false } texture) { return false; }
        if (Member(sprite, "SourceRect") is not Rectangle source || source.Width <= 0 || source.Height <= 0) { return false; }
        origin = Member(sprite, "Origin") is Vector2 o ? o : new Vector2(source.Width, source.Height) / 2f;
        result = new RoomSprite(texture, source);
        return true;
    }

    private static object? Member(object target, string name)
    {
        Type type = target.GetType();
        if (AccessTools.Property(type, name) is { } property && property.GetIndexParameters().Length == 0) { return property.GetValue(target); }
        return AccessTools.Field(type, name)?.GetValue(target);
    }

    private static float Float(object target, string name, float fallback) =>
        Member(target, name) is { } value ? Convert.ToSingle(value) : fallback;
    private static int Int(object target, string name, int fallback) =>
        Member(target, name) is { } value ? Convert.ToInt32(value) : fallback;
    private static bool Bool(object target, string name) => Member(target, name) is true;
}
