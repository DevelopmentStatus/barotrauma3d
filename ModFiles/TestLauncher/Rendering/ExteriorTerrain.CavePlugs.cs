using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

internal sealed partial class ExteriorTerrain
{
    // Let the removable mesh meet the backdrop inside the rock. This hides the join even
    // when the backdrop and plug use separate XY grids.
    private const float PlugOverlap = 0.45f;

    /// <summary>
    /// Surface texture on the exposed faces of a breakable cave plug, in metres, matched to the biome's rock.
    /// Kept under half a metre so the plug still meets the backdrop rock.
    /// </summary>
    private float PlugRipples(Vector3 w) => look.Relief switch
    {
        // Polished ice with shallow scalloped cusps.
        TerrainRelief.Glacial => (MathF.Abs(noise.Sample(w * 0.9f)) - 0.3f) * 0.35f,
        // Pack ice: stepped facets with a lumpy crust.
        TerrainRelief.Reef => MathF.Floor(noise.Sample(w * 0.8f) * 3f) / 3f * 0.35f
            - MathF.Max(0f, noise.Sample(w * 2.5f)) * 0.2f,
        // Horizontal bands, like the plateau's shelves in miniature.
        TerrainRelief.Terraced => (w.Y / 0.8f - MathF.Floor(w.Y / 0.8f)) * 0.3f + noise.Sample(w * 1.8f) * 0.08f,
        // Smooth, almost glassy.
        TerrainRelief.Abyssal => noise.Sample(w * 0.6f) * 0.2f,
        // Bulging pillow lava.
        TerrainRelief.Volcanic => 0.15f - MathF.Abs(noise.Sample(w * 1.2f)) * 0.4f,
        // Swirled folds.
        TerrainRelief.Alien => noise.Sample(w * 1.5f + new Vector3(noise.Sample(w * 0.5f) * 2f)) * 0.35f,
        _ => noise.Sample(w * 1.8f) * 0.27f,
    };

    private float PlugField(Vector3 p)
    {
        Vector2 xy = new(p.X, p.Y);
        Vector2 lower = new(MathF.Floor(xy.X / Step) * Step, MathF.Floor(xy.Y / Step) * Step);
        return GridAt(xy, lower).Sample(this, p.Z);
    }

    internal float CastPlug(Vector3 origin, Vector3 direction, float start, float max)
    {
        float previousDistance = start;
        float previous = PlugField(origin + direction * start);
        if (previous <= 0f) { return start; }
        for (float distance = start; distance < max;)
        {
            distance = MathF.Min(distance + CollisionStep, max);
            float sample = PlugField(origin + direction * distance);
            if (sample <= 0f)
            {
                return MathHelper.Lerp(previousDistance, distance, previous / (previous - sample));
            }
            previousDistance = distance;
            previous = sample;
        }
        return max;
    }

    internal Vector3 PlugNormal(Vector3 p, Vector3 fallback)
    {
        Vector3 x = Vector3.UnitX * CollisionStep;
        Vector3 y = Vector3.UnitY * CollisionStep;
        Vector3 z = Vector3.UnitZ * CollisionStep;
        Vector3 normal = new(PlugField(p + x) - PlugField(p - x),
            PlugField(p + y) - PlugField(p - y), PlugField(p + z) - PlugField(p - z));
        return normal.LengthSquared() > 1e-6f ? Vector3.Normalize(normal) : fallback;
    }
}
