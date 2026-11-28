using Microsoft.Xna.Framework;
using Polygon = Barotrauma3D.Rendering.ExteriorLevel.Polygon;
using Segment = Barotrauma3D.Rendering.ExteriorLevel.Segment;

namespace Barotrauma3D.Rendering;

internal sealed partial class ExteriorTerrain
{
    private const float CaveFringe = 5f;
    private const float SwimClearance = 0.30f;
    private const float CollisionStep = Step / 2f;
    private readonly Dictionary<Point, List<CavePassage>> cavePassages = [];

    private TerrainColumn Column(Vector2 p)
    {
        float planar = Planar(p);
        if (!cavePassages.TryGetValue(Key(p), out List<CavePassage>? passages)) { return new(planar, 0f, 0f, 0f); }
        float enclosure = 0f;
        foreach (CavePassage cave in passages)
        {
            Polygon passage = cave.Footprint;
            Vector2 nearest = Vector2.Clamp(p, passage.Min, passage.Max);
            if (Vector2.DistanceSquared(p, nearest) >= CaveFringe * CaveFringe) { continue; }
            float mouthBlend = Smooth((Vector2.Distance(p, cave.Mouth) - 2f) / 8f);
            if (mouthBlend <= enclosure) { continue; }
            float distanceSquared = 0f;
            if (!passage.Contains(p))
            {
                distanceSquared = CaveFringe * CaveFringe;
                foreach (Segment edge in passage.Edges)
                {
                    distanceSquared = MathF.Min(distanceSquared, edge.DistanceSquared(p));
                }
            }
            // Take the union of passage influences so two branches do not build a wall across their junction.
            enclosure = MathF.Max(enclosure, mouthBlend * Smooth(1f - MathF.Sqrt(distanceSquared) / CaveFringe));
        }
        if (enclosure == 0f) { return new(planar, 0f, 0f, 0f); }

        var q = new Vector3(p, 19f);
        float radiusVariation = noise.Fbm(q / 12f, 3) * 0.17f + noise.Sample(q / 2.5f) * 0.045f;
        float curvature = enclosure * Math.Clamp(0.30f + radiusVariation, 0.17f, 0.46f);
        float asymmetry = noise.Fbm(q / 7f + new Vector3(37f), 2) * 0.35f;
        return new(planar, enclosure, curvature, asymmetry);

        static float Smooth(float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return t * t * (3f - 2f * t);
        }
    }

    internal (float Min, float Max)? CaveDepthRange(Vector2 from, Vector2 to, float maxDepth)
    {
        float travel = Vector2.Distance(from, to);
        // A long discontinuity is a teleport. Resolve only its destination.
        int steps = travel > ChunkSize ? 0 : (int)MathF.Ceiling(travel / CollisionStep);
        float min = -maxDepth, max = maxDepth;
        for (int i = 0; i <= steps; i++)
        {
            Vector2 xy = steps == 0 ? to : Vector2.Lerp(from, to, (float)i / steps);
            if (!TryGetCaveGrid(xy, out CaveGrid grid)) { continue; }
            float center = grid.Sample(this, 0f);
            if (center <= 0f) { return (0f, 0f); }
            min = MathF.Max(min, -DepthLimit(grid, center, -1f, -min));
            max = MathF.Min(max, DepthLimit(grid, center, 1f, max));
        }
        return min > -maxDepth || max < maxDepth ? (min, max) : null;
    }

    private float DepthLimit(CaveGrid grid, float center, float direction, float limit)
    {
        float previous = center;
        float end = limit + SwimClearance;
        for (float start = 0f; start < end; start += ZStep)
        {
            float depth = MathF.Min(start + ZStep, end);
            float sample = grid.Sample(this, depth * direction);
            if (sample <= 0f)
            {
                float boundary = MathHelper.Lerp(start, depth, previous / (previous - sample));
                return MathF.Max(0f, boundary - SwimClearance);
            }
            previous = sample;
        }
        return limit;
    }

    internal float CastCave(Vector3 origin, Vector3 direction, float max)
    {
        int steps = Math.Max(1, (int)MathF.Ceiling(max / CollisionStep));
        float previousDistance = 0f;
        float? previous = null;
        for (int i = 0; i <= steps; i++)
        {
            float distance = max * i / steps;
            Vector3 p = origin + direction * distance;
            if (TryGetCaveGrid(new Vector2(p.X, p.Y), out CaveGrid grid))
            {
                float sample = grid.Sample(this, p.Z);
                if (sample <= 0f)
                {
                    return previous is float open
                        ? MathHelper.Lerp(previousDistance, distance, open / (open - sample))
                        : previousDistance;
                }
                previous = sample;
            }
            else { previous = null; }
            previousDistance = distance;
        }
        return max;
    }

    private bool TryGetCaveGrid(Vector2 p, out CaveGrid grid)
    {
        grid = default;
        Vector2 lower = new(MathF.Floor(p.X / Step) * Step, MathF.Floor(p.Y / Step) * Step);
        Vector2 upper = lower + new Vector2(Step);
        if (!cavePassages.ContainsKey(Key(lower)) && !cavePassages.ContainsKey(Key(upper)) &&
            !cavePassages.ContainsKey(Key(new Vector2(lower.X, upper.Y))) &&
            !cavePassages.ContainsKey(Key(new Vector2(upper.X, lower.Y)))) { return false; }

        grid = GridAt(p, lower);
        return grid.A.Enclosure > 0f || grid.B.Enclosure > 0f || grid.C.Enclosure > 0f || grid.D.Enclosure > 0f;
    }

    private CaveGrid GridAt(Vector2 p, Vector2 lower)
    {
        Vector2 upper = lower + new Vector2(Step);
        return new CaveGrid(lower, (p - lower) / Step, Column(lower), Column(new Vector2(upper.X, lower.Y)),
            Column(new Vector2(lower.X, upper.Y)), Column(upper));
    }

    private readonly record struct CaveGrid(Vector2 Lower, Vector2 Fraction,
        TerrainColumn A, TerrainColumn B, TerrainColumn C, TerrainColumn D)
    {
        // Use the same voxel corners as the marching-cubes mesh, including at chunk boundaries.
        internal float Sample(ExteriorTerrain terrain, float z)
        {
            float low = MathF.Floor(z / ZStep) * ZStep;
            float first = Slice(terrain, low);
            return z == low ? first : MathHelper.Lerp(first, Slice(terrain, low + ZStep), (z - low) / ZStep);
        }

        private float Slice(ExteriorTerrain terrain, float z)
        {
            float a = terrain.Density(new Vector3(Lower, z), A);
            float b = terrain.Density(new Vector3(Lower.X + Step, Lower.Y, z), B);
            float c = terrain.Density(new Vector3(Lower.X, Lower.Y + Step, z), C);
            float d = terrain.Density(new Vector3(Lower + new Vector2(Step), z), D);
            return MathHelper.Lerp(MathHelper.Lerp(a, b, Fraction.X), MathHelper.Lerp(c, d, Fraction.X), Fraction.Y);
        }
    }

    private readonly record struct CavePassage(Polygon Footprint, Vector2 Mouth);
    private readonly record struct TerrainColumn(float Planar, float Enclosure, float Curvature, float Asymmetry);
}
