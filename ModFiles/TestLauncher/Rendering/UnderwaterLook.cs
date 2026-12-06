using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>Open-water colours and fog shared by the exterior rock, the ship seen from outside, and the clear colour.</summary>
internal static class UnderwaterLook
{
    /// <summary>
    /// Deep water: the clear colour and what everything fades into. Follows the level's biome, scaled by
    /// <see cref="RenderSettings.UnlitWaterLight"/>: like stock's light map, water no lamp reaches is dark.
    /// </summary>
    internal static Color Haze => new(BiomeLook.Current.Haze.ToVector3() * RenderSettings.UnlitWaterLight * RenderSettings.UnderwaterBrightness);

    /// <summary>
    /// Set while the eye is under water inside a flooded hull: that water's fog colour. Everything outside the hull
    /// (rock, creatures, other subs) fades to this colour instead of the open-water haze, so it matches the clear
    /// colour and the lit room water around the opening. It keeps the open-water fog range, though: the room's own
    /// short range would hide everything a few metres past the hatch or window.
    /// </summary>
    internal static Vector3? Veil { get; set; }

    /// <summary>Exponential-squared fog density (1/m) for the rock shader: about 10% at 10 m, 38% at 20 m, 95% at 50 m.</summary>
    internal const float FogDensity = 0.034f;
    internal const float PeriscopeFogDensity = 0.019f;

    /// <summary>How much faster red fades than green (0 = all channels alike).</summary>
    internal static float RedAbsorption => BiomeLook.Current.RedAbsorption;

    /// <summary>Linear fog for stock effects (ship, cards, particles), fitted to the curve above.</summary>
    internal const float LinearFogStart = 3f, LinearFogEnd = 50f;

    internal static (float Start, float End) FogRange(float start, float end, float offset = 0f)
    {
        float density = RenderSettings.WaterFogDensity;
        return (offset + start / density, offset + end / density);
    }

    /// <summary>Terrain is streamed and drawn out to here; beyond it the fog is opaque.</summary>
    internal const float ViewDistance = 55f;
    internal const float PeriscopeViewDistance = 80f;

    /// <summary>Light reaching up-facing and down-facing surfaces from the far-off surface.</summary>
    // Light on surfaces, scaled by the unlit-surface setting so rock beyond the lamps stays dark against the water.
    internal static Vector3 AmbientTop => BiomeLook.Current.AmbientTop * RenderSettings.UnlitSurfaceLight * RenderSettings.UnderwaterBrightness;
    internal static Vector3 AmbientBottom => BiomeLook.Current.AmbientBottom * RenderSettings.UnlitSurfaceLight * RenderSettings.UnderwaterBrightness;

    /// <summary>Strength of the caustic web on up-facing rock, relative to <see cref="AmbientTop"/>.</summary>
    internal static float Caustics => BiomeLook.Current.Caustics;

    /// <summary>Brightness of unlit background cards: scenery, so dark like the rock.</summary>
    internal static float CardLight => RenderSettings.UnlitSurfaceLight * RenderSettings.UnderwaterBrightness;
}
