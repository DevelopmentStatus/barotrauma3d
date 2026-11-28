using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Polygon = Barotrauma3D.Rendering.ExteriorLevel.Polygon;
using Segment = Barotrauma3D.Rendering.ExteriorLevel.Segment;

namespace Barotrauma3D.Rendering;

internal sealed partial class ExteriorTerrain
{
    internal const int ChunkSize = 24;
    private const float Step = 0.5f;
    private const int XYSteps = (int)(ChunkSize / Step);
    private const int ZSteps = 96;
    private const float ZStep = 1f;
    private const float Reach = 26f;
    /// <summary>Upper bound of <see cref="Displacement"/>; it must stay below <see cref="Reach"/>.</summary>
    private const float MaxDisplacement = 15f;
    private const float ScenicRadius = 70f;
    private readonly Dictionary<Point, List<Polygon>> buckets = [];
    private readonly Dictionary<Point, List<Segment>> borders = [];
    private readonly int seed;
    private readonly float slab;
    private readonly Vector3 stone;
    private readonly BiomeLook look;
    /// <summary>Frosted rime and ice spires.</summary>
    private static readonly Vector3 IceAlbedo = new(0.72f, 0.82f, 0.88f);
    private readonly Vector2? entrance;
    private readonly Noise3D noise;
    private readonly ExteriorTerrain? caveHost;
    private readonly Vector2 plugOrigin;
    /// <summary>Plants grow only beyond this depth from the centre plane, clear of the submarine's rooms.</summary>
    private readonly float hullKeep;

    /// <param name="hullDepth">Half-depth of the submarine's rooms; plants stay outside it.</param>
    internal ExteriorTerrain(Polygon[] polygons, string seed, float slab, float hullDepth, BiomeLook look, Vector2? entrance,
        ExteriorLevel.Cave[]? caves = null, ExteriorTerrain? caveHost = null, Vector2 plugOrigin = default)
    {
        hullKeep = hullDepth + 1f;
        this.seed = Hash(seed);
        noise = new Noise3D(this.seed);
        this.slab = slab;
        this.entrance = entrance;
        this.caveHost = caveHost;
        this.plugOrigin = plugOrigin;
        this.look = look;
        stone = look.Stone;
        var counts = new Dictionary<Segment, int>();
        foreach (Polygon polygon in polygons)
        {
            Index(buckets, polygon, polygon.Min, polygon.Max);
            foreach (Segment edge in polygon.Edges)
            {
                var canonical = edge.A.X < edge.B.X || edge.A.X == edge.B.X && edge.A.Y < edge.B.Y ? edge : new Segment(edge.B, edge.A);
                counts[canonical] = counts.GetValueOrDefault(canonical) + 1;
            }
        }
        foreach ((Segment edge, int count) in counts)
        {
            if (count == 1) { Index(borders, edge, Vector2.Min(edge.A, edge.B) - new Vector2(Reach), Vector2.Max(edge.A, edge.B) + new Vector2(Reach)); }
        }
        if (caves is not null)
        {
            foreach (ExteriorLevel.Cave cave in caves)
            foreach (Polygon passage in cave.Passages)
            {
                Index(cavePassages, new CavePassage(passage, cave.Mouth), passage.Min - new Vector2(CaveFringe), passage.Max + new Vector2(CaveFringe));
            }
        }
    }

    internal static Point Key(Vector2 p) => new((int)MathF.Floor(p.X / ChunkSize), (int)MathF.Floor(p.Y / ChunkSize));
    internal static Vector2 Origin(Point key) => new(key.X * ChunkSize, key.Y * ChunkSize);

    private static void Index<T>(Dictionary<Point, List<T>> grid, T item, Vector2 min, Vector2 max)
    {
        Point start = Key(min);
        Point end = Key(max);
        for (int y = start.Y; y <= end.Y; y++)
        for (int x = start.X; x <= end.X; x++)
        {
            Point key = new(x, y);
            if (!grid.TryGetValue(key, out List<T>? bucket)) { grid.Add(key, bucket = []); }
            bucket.Add(item);
        }
    }

    private float Planar(Vector2 p)
    {
        Point key = Key(p);
        float distance = Reach * Reach;
        if (borders.TryGetValue(key, out List<Segment>? edges))
        {
            foreach (Segment edge in edges) { distance = MathF.Min(distance, edge.DistanceSquared(p)); }
        }
        bool solid = false;
        if (buckets.TryGetValue(key, out List<Polygon>? polygons))
        {
            foreach (Polygon polygon in polygons)
            {
                if (polygon.Contains(p)) { solid = true; break; }
            }
        }
        // An exact grid hit needs a consistent side, or marching can emit zero-area faces.
        return MathF.Max(MathF.Sqrt(distance), 0.0001f) * (solid ? -1f : 1f);
    }

    /// <summary>
    /// Rock relief off the swim lane, in metres, shaped by the biome (see <see cref="TerrainRelief"/>).
    /// Negative values add rock. Each recipe's amplitudes sum to less than <see cref="MaxDisplacement"/>.
    /// </summary>
    private float Displacement(Vector3 p) => look.Relief switch
    {
        TerrainRelief.Glacial => Glacial(p),
        TerrainRelief.Reef => Reef(p),
        TerrainRelief.Terraced => Terraced(p),
        TerrainRelief.Abyssal => Abyssal(p),
        TerrainRelief.Volcanic => Volcanic(p),
        TerrainRelief.Alien => Alien(p),
        _ => Classic(p),
    };

    /// <summary>A broad, domain-warped swell: the large form under every recipe.</summary>
    private float Swell(Vector3 p, float scale, float warp, float bend, float height)
    {
        Vector3 q = p * (1f / scale);
        return noise.Fbm(q + noise.Warp(q * warp) * bend, 3) * height;
    }

    // Buttresses and overhangs, ridged crags and fine roughness.
    private float Classic(Vector3 p) => Swell(p, 35f, 0.6f, 0.55f, 10f)
        - (noise.Ridged(p * (1f / 10f), 3) - 0.45f) * 5f + noise.Fbm(p * (1f / 2.5f), 2) * 0.7f;

    // Smooth ice: vertical flutes from noise stretched along Y, and scalloped cusps where the noise crosses zero.
    private float Glacial(Vector3 p)
    {
        float flutes = noise.Fbm(new Vector3(p.X / 2.2f, p.Y / 14f, p.Z / 2.2f), 2) * 1.8f;
        float scallops = (MathF.Abs(noise.Sample(p * (1f / 4.5f) + new Vector3(19f))) - 0.3f) * 1.6f;
        return Swell(p, 40f, 0.5f, 0.4f, 10f) + flutes + scallops;
    }

    // Rocky pack ice: sharp ridge crests, fractured flat-faced slabs from stepped noise, and lumpy growth on top.
    private float Reef(Vector3 p)
    {
        float crests = (noise.Ridged(p * (1f / 8f), 3) - 0.4f) * 7f;
        float mounds = MathF.Max(0f, noise.Fbm(p * (1f / 3.5f) + new Vector3(-7f), 2)) * 1.8f;
        return Swell(p, 30f, 0.6f, 0.5f, 6f) - crests - mounds - PackIce(p) * 3f;
    }

    /// <summary>Stepped noise, 0..1: flat slab faces separated by small cliffs.</summary>
    private float PackIce(Vector3 p)
    {
        float field = (noise.Fbm(new Vector3(p.X / 14f, p.Y / 9f, p.Z / 14f) + new Vector3(91f), 2) + 1f) * 2f;
        float step = MathF.Floor(field);
        float edge = MathHelper.SmoothStep(0f, 1f, Math.Clamp((field - step - 0.85f) / 0.15f, 0f, 1f));
        return Math.Clamp((step + edge) / 4f, 0f, 1f);
    }

    /// <summary>The Great Sea's ice spires, 0..1, as in <see cref="Abyssal"/>.</summary>
    private float Needles(Vector3 p)
    {
        float ridge = noise.Ridged(p * (1f / 6f) + new Vector3(5f), 2);
        return ridge * ridge * ridge * ridge;
    }

    // Shelves every 5 m: rock builds up through each band and drops away at its top, leaving a flat ledge.
    private float Terraced(Vector3 p)
    {
        float band = p.Y / 5f + noise.Fbm(p * (1f / 12f), 2) * 0.6f;
        float f = band - MathF.Floor(band);
        float shelf = f < 0.88f ? f / 0.88f : (1f - f) / 0.12f;
        return Swell(p, 45f, 0.5f, 0.4f, 9f) - shelf * 3.5f + noise.Fbm(p * (1f / 2.5f), 2) * 0.5f;
    }

    // Wide smooth swells with sparse, steep needles where ridged noise peaks.
    private float Abyssal(Vector3 p)
    {
        return Swell(p, 70f, 0.4f, 0.3f, 9f) - Needles(p) * 5.5f + noise.Sample(p * 0.5f) * 0.4f;
    }

    // Rounded pillow-lava lobes creased where the noise crosses zero, and vertical chimney pillars.
    private float Volcanic(Vector3 p)
    {
        float pillows = MathF.Abs(noise.Fbm(p * (1f / 5f) + new Vector3(31f), 2)) * 3.5f;
        float chimneys = MathF.Max(0f, noise.Fbm(new Vector3(p.X / 3.5f, p.Y / 30f, p.Z / 3.5f), 2) - 0.15f) * 6f;
        return Swell(p, 30f, 0.5f, 0.5f, 6f) - pillows - chimneys;
    }

    // Heavily warped folds that loop back over themselves.
    private float Alien(Vector3 p)
    {
        Vector3 q = p * (1f / 25f);
        Vector3 bend = noise.Warp(q * 0.8f) * 1.4f;
        float folds = (noise.Ridged(q * 3f + bend, 2) - 0.4f) * 6f;
        return noise.Fbm(q + bend, 3) * 9f - folds;
    }

    private float Density(Vector3 p, TerrainColumn column, TerrainColumn hostColumn)
    {
        float planar = column.Planar;
        float z = MathF.Abs(p.Z);
        if (caveHost is not null)
        {
            float cap = z - slab;
            if (cap >= ZStep || planar > 1f) { return MathF.Max(cap, planar); }
            Vector3 world = p + new Vector3(plugOrigin, 0f);
            float rockContact = -caveHost.Density(world, hostColumn, default) - PlugOverlap;
            float ripples = z == 0f ? 0f : PlugRipples(world) * MathF.Min(z, 1f);
            return MathF.Max(MathF.Max(planar + ripples, rockContact), cap);
        }
        if (z == 0f) { return planar; }
        float offLane = MathF.Max(0f, MathF.Abs(p.Z) - slab);
        if (offLane == 0f && column.Enclosure == 0f) { return planar; }
        float blend = Math.Clamp(offLane / 9f, 0f, 1f);
        blend = blend * blend * (3f - 2f * blend) * (1f - column.Enclosure);
        // Far enough from the outline that neither this sample nor a neighbour one voxel away can change sign,
        // so the relief is skipped. The margin covers a voxel step and the blend ramp's slope.
        float rock = planar;
        if (column.Enclosure > 0f)
        {
            // Positive planar distance is water. It narrows quadratically away from the simulation plane,
            // so the sides curve into the collision-defined floor and ceiling.
            rock -= z * z * column.Curvature * (1f + MathF.Sign(p.Z) * column.Asymmetry);
        }
        if (blend > 0f && MathF.Abs(rock) <= MaxDisplacement * blend + 4f) { rock += Displacement(p) * blend; }
        if (offLane == 0f) { return rock; }
        // Close the outside of the rock mass beyond the useful fog range.
        rock = MathF.Max(rock, z - 46f);
        if (entrance is not Vector2 start) { return rock; }
        // The approach features below all sit well inside this radius. Outside it they are several metres
        // positive, so leaving them out cannot move a surface.
        if (Vector2.DistanceSquared(new Vector2(p.X, p.Y), start + new Vector2(15f, -35f)) > ScenicRadius * ScenicRadius) { return rock; }

        float scenic = MathF.Max(Formations(p, start, out float roughness), p.Z + slab + 2f);
        // A recess in the front of the approach shelf opens upward, toward the lower hatch. Every biome keeps it.
        Vector3 mouth = p - new Vector3(start.X + 6f, start.Y - 19.5f, -10f);
        float hollow = (new Vector3((mouth.X + mouth.Z * 0.22f) / 4.7f,
            (mouth.Y - mouth.Z * 0.38f) / 2.7f, mouth.Z / 10f).Length() - 1f) * 2.7f;
        scenic = MathF.Max(scenic, -hollow + roughness * 0.4f);
        return MathF.Min(rock, scenic);
    }

    /// <summary>
    /// The landmark rock in the level's approach, shaped by the biome: a shelf under the lower hatch, an arch,
    /// a root mound and a buttress in the classic set. All of it sits behind the swim lane (the caller clips it).
    /// </summary>
    private float Formations(Vector3 p, Vector2 start, out float roughness)
    {
        // Alien folds bend the whole classic set through a strong warp before shaping it.
        if (look.Relief == TerrainRelief.Alien) { p += noise.Warp(p * (1f / 12f)) * 4f; }
        // Ice is smooth; everything else keeps the original grain.
        float grain = look.Relief == TerrainRelief.Glacial ? 0.3f : look.Relief == TerrainRelief.Abyssal ? 0.6f : 1f;
        float strata = noise.Fbm(p * (1f / 9f), 2) * 1.4f * grain;
        roughness = noise.Fbm(p * (1f / 3f) + new Vector3(71f), 2) * 1.4f * grain;

        Vector3 d = p - new Vector3(start.X + 12f, start.Y - 21f, -14f);
        float shelf = (new Vector3(d.X / 19f, (d.Y + d.X * 0.10f) / 4f, d.Z / 8f).Length() - 1f) * 4f
            + strata * 0.85f + roughness * 0.6f;
        Vector3 shelfOffset = d;
        d = p - new Vector3(start.X + 18f, start.Y - 19f, -30f);
        float hoop = new Vector2((d.X + d.Y * 0.32f) * 0.72f, d.Y * 1.18f).Length() - 9.5f;
        float arch = new Vector2(hoop, (d.Z - d.X * 0.24f) * 0.60f).Length()
            - (2.6f + Math.Clamp(d.X * 0.095f, -0.8f, 1.2f)) + strata * 1.1f + roughness * 0.5f;
        float roots = (new Vector3(d.X / 23f, (d.Y + 25f) / 19f, d.Z / 10f).Length() - 1f) * 10f + roughness;
        float buttress = (new Vector3((d.X + 8f) / 11f, (d.Y + 19f) / 15f, (d.Z - 9f) / 11f).Length() - 1f) * 10f + strata;

        switch (look.Relief)
        {
            case TerrainRelief.Glacial:
            {
                // A smooth ice shelf fringed with icicles, a polished arch and a rounded ice mound.
                float flutes = noise.Fbm(new Vector3(p.X / 2f, p.Y / 12f, p.Z / 2f), 2) * 0.8f;
                return Min(shelf + flutes, Icicles(p, shelfOffset, start), arch, roots + flutes);
            }
            case TerrainRelief.Reef:
            {
                // Pack ice: the shelf and buttress break into flat slabs, the arch is crusted with growth, and a
                // floating iceberg drifts off the approach.
                float slabs = PackIce(p) * 2.5f;
                float crust = MathF.Max(0f, noise.Fbm(p * (1f / 2.5f) + new Vector3(13f), 2)) * 1.2f;
                return Min(shelf - slabs, buttress - slabs, arch - crust, roots - crust, Iceberg(p, start));
            }
            case TerrainRelief.Terraced:
            {
                // Two flat-topped mesas with stepped sides replace the shelf and arch.
                float low = Mesa(p, new Vector3(start.X + 12f, start.Y - 19f, -14f), new Vector2(19f, 8f), strata);
                float high = Mesa(p, new Vector3(start.X + 14f, start.Y - 9f, -30f), new Vector2(11f, 10f), strata);
                return Min(low, high, buttress);
            }
            case TerrainRelief.Abyssal:
            {
                // No floor: a floating rock island bristling with ice spires stands in for the shelf and roots,
                // under a vast smooth arch.
                Vector3 c = p - new Vector3(start.X + 14f, start.Y - 24f, -16f);
                // Flattened on top, drawn out deeper underneath like a hanging keel.
                float island = (new Vector3(c.X / 10f, c.Y / (c.Y > 0f ? 3.5f : 7f), c.Z / 7f).Length() - 1f) * 4f
                    + roughness * 0.5f;
                return Min(island - Needles(p) * 4f, arch, buttress);
            }
            case TerrainRelief.Volcanic:
            {
                // Pillow-lava shelf, a scorched arch and a volcanic cone with an open crater beside it.
                float pillows = MathF.Abs(noise.Fbm(p * (1f / 4f) + new Vector3(31f), 2)) * 1.6f;
                return Min(shelf - pillows, arch, roots - pillows, Volcano(p, start, roughness));
            }
            default:
                return Min(shelf, buttress, arch, roots);
        }
    }

    private static float Min(float a, float b, float c) => MathF.Min(a, MathF.Min(b, c));
    private static float Min(float a, float b, float c, float d) => MathF.Min(MathF.Min(a, b), MathF.Min(c, d));
    private static float Min(float a, float b, float c, float d, float e) => MathF.Min(Min(a, b, c, d), e);

    /// <summary>Hanging ice cones under the shelf, about 2 m apart, each 1.5–5 m long.</summary>
    private float Icicles(Vector3 p, Vector3 shelfOffset, Vector2 start)
    {
        // Only under the shelf's footprint.
        if (MathF.Abs(shelfOffset.X) > 17f || MathF.Abs(shelfOffset.Z) > 7f) { return 8f; }
        const float spacing = 2.2f;
        float cellX = MathF.Round(p.X / spacing), cellZ = MathF.Round(p.Z / spacing);
        // A stable 0..1 hash per cell picks the length and nudges the position.
        float h = noise.Sample(cellX * 0.37f + 0.5f, cellZ * 0.53f + 0.5f, 3.3f) * 0.5f + 0.5f;
        Vector2 centre = new(cellX * spacing + (h - 0.5f) * 0.8f, cellZ * spacing + (0.5f - h) * 0.8f);
        // The shelf underside sags with its tilt; hang from just inside it.
        float root = start.Y - 23.5f + (p.X - start.X - 12f) * 0.10f;
        float length = 1.5f + h * 3.5f;
        float t = Math.Clamp((root - p.Y) / length, 0f, 1f);
        float radial = Vector2.Distance(new Vector2(p.X, p.Z), centre) - 0.55f * (1f - t);
        float vertical = MathF.Max(p.Y - root - 0.5f, root - length - p.Y);
        return MathF.Max(radial, vertical) * 0.8f;
    }

    /// <summary>A pack-ice iceberg floating beside the approach, its faces broken into slabs.</summary>
    private float Iceberg(Vector3 p, Vector2 start)
    {
        Vector3 c = p - new Vector3(start.X + 34f, start.Y - 6f, -26f);
        return (new Vector3(c.X / 8f, c.Y / 5f, c.Z / 6f).Length() - 1f) * 5f - PackIce(p) * 1.5f;
    }

    /// <summary>A flat-topped table with 2.5 m steps cut into its sides.</summary>
    private float Mesa(Vector3 p, Vector3 top, Vector2 radius, float strata)
    {
        Vector3 c = p - top;
        float steps = c.Y / 2.5f;
        float ledge = (steps - MathF.Floor(steps)) * 1.4f;
        // Wider toward the base: each step down adds a little radius.
        float flare = MathF.Max(0f, -c.Y) * 0.12f;
        float side = (new Vector2(c.X / (radius.X + flare), c.Z / (radius.Y + flare)).Length() - 1f) * radius.Y + ledge + strata * 0.5f;
        return MathF.Max(side, c.Y);
    }

    /// <summary>A volcanic cone with an open crater, rising from the rock beyond the arch.</summary>
    private float Volcano(Vector3 p, Vector2 start, float roughness)
    {
        Vector3 c = p - new Vector3(start.X + 6f, start.Y - 40f, -26f);
        const float height = 13f, baseRadius = 11f;
        float radial = new Vector2(c.X, c.Z).Length();
        float cone = (radial - baseRadius * (1f - Math.Clamp(c.Y / height, 0f, 1.1f))) * 0.75f;
        cone = MathF.Max(cone, c.Y - height);
        float crater = 3.2f - Vector3.Distance(c, new Vector3(0f, height + 1.5f, 0f));
        return MathF.Max(cone, crater) + roughness * 0.6f;
    }

    private TerrainColumn HostColumn(Vector2 p) => caveHost?.Column(p + plugOrigin) ?? default;

    private float Density(Vector3 p, TerrainColumn column) => Density(p, column, HostColumn(new Vector2(p.X, p.Y)));
    private float Density(Vector3 p) => Density(p, Column(new Vector2(p.X, p.Y)));

    /// <summary>Signed distance-like clearance in metres at a level point: positive in open water, negative inside rock.</summary>
    internal float Clearance(Vector3 p) => Density(p);

    /// <summary>Sphere sweep: step limits (metres), the step budget, and how fast the probe grows per metre travelled.</summary>
    private const float MinSweepStep = 0.25f, MaxSweepStep = 1f, SweepGrowth = 0.5f;
    private const int MaxSweepSteps = 256;

    /// <summary>
    /// Sweeps a sphere along a ray through the rock and returns how far it gets before rock comes within its radius,
    /// or <paramref name="max"/> when it stays clear. The sphere grows from a point at the origin (by
    /// <see cref="SweepGrowth"/> per metre) up to <paramref name="radius"/>, so rock beside the start does not stop it
    /// at once. A start inside rock returns <paramref name="max"/>. The field is only distance-like, so steps are
    /// capped rather than trusting it fully.
    /// </summary>
    internal float Sweep(Vector3 origin, Vector3 direction, float max, float radius)
    {
        float gap = Density(origin);
        if (gap <= 0f) { return max; }
        float travelled = 0f;
        for (int i = 0; i < MaxSweepSteps && travelled < max; i++)
        {
            float next = MathF.Min(travelled + Math.Clamp(gap * 0.5f, MinSweepStep, MaxSweepStep), max);
            float nextGap = Density(origin + direction * next) - MathF.Min(radius, next * SweepGrowth);
            if (nextGap <= 0f) { return MathHelper.Lerp(travelled, next, gap / (gap - nextGap)); }
            travelled = next;
            gap = nextGap;
        }
        return travelled;
    }

    internal ChunkGeometry Build(Point key, bool debris, CancellationToken cancel)
    {
        Vector2 origin = Origin(key);
        int zSteps = caveHost is null ? ZSteps : 2 * (int)MathF.Ceiling((slab + ZStep) / ZStep);
        float nearDepth = zSteps * ZStep / 2f;
        int row = XYSteps + 1;
        int plane = row * row;
        var values = new float[plane * (zSteps + 1)];
        bool outside = false, inside = false;
        for (int y = 0; y <= XYSteps; y++)
        {
            cancel.ThrowIfCancellationRequested();
            for (int x = 0; x <= XYSteps; x++)
            {
                Vector2 xy = origin + new Vector2(x * Step, y * Step);
                TerrainColumn column = Column(xy);
                TerrainColumn hostColumn = HostColumn(xy);
                for (int z = 0; z <= zSteps; z++)
                {
                    float sample = Density(new Vector3(xy, z * ZStep - nearDepth), column, hostColumn);
                    values[x + y * row + z * plane] = sample;
                    outside |= sample >= 0f;
                    inside |= sample < 0f;
                }
            }
        }

        var vertices = new List<VertexPositionNormalColor>();
        // Marching emits each shared corner once per triangle; shade it once.
        var shaded = new Dictionary<Vector3, VertexPositionNormalColor>();
        if (inside && outside)
        {
            var cubes = new MarchingCubes(vertices, (local, face) =>
            {
                if (shaded.TryGetValue(local, out VertexPositionNormalColor known)) { return known; }
                Vector3 normal = SmoothNormal(local, face);
                return shaded[local] = new VertexPositionNormalColor(local, normal, Shade(local, normal));
            });
            Span<float> corners = stackalloc float[8];
            for (int z = 0; z < zSteps; z++)
            {
                cancel.ThrowIfCancellationRequested();
                for (int y = 0; y < XYSteps; y++)
                for (int x = 0; x < XYSteps; x++)
                {
                    int i = x + y * row + z * plane;
                    corners[0] = values[i]; corners[1] = values[i + 1];
                    corners[2] = values[i + row + 1]; corners[3] = values[i + row];
                    i += plane;
                    corners[4] = values[i]; corners[5] = values[i + 1];
                    corners[6] = values[i + row + 1]; corners[7] = values[i + row];
                    cubes.Append(corners, new Vector3(x * Step, y * Step, z * ZStep - nearDepth),
                        new Vector3(Step, Step, ZStep));
                }
            }
        }

        int rockVertices = vertices.Count;
        int clusters = debris ? AddDebris(key, origin, vertices) : 0;
        int plants = debris ? AddFlora(key, origin, shaded.Values, vertices, cancel) : 0;
        return new ChunkGeometry(vertices.ToArray(), rockVertices, clusters, plants);

        // Use the same interpolated samples across chunk boundaries where cave rock wraps around the passage.
        float Field(Vector3 local)
        {
            float gx = local.X / Step, gy = local.Y / Step, gz = (local.Z + nearDepth) / ZStep;
            if (gx < 0f || gy < 0f || gz < 0f || gx > XYSteps || gy > XYSteps || gz > zSteps)
            {
                Vector3 world = local + new Vector3(origin, 0f);
                if (caveHost is not null) { return PlugField(world); }
                return TryGetCaveGrid(new Vector2(world.X, world.Y), out CaveGrid grid)
                    ? grid.Sample(this, world.Z) : Density(world);
            }
            int ix = Math.Min((int)gx, XYSteps - 1), iy = Math.Min((int)gy, XYSteps - 1), iz = Math.Min((int)gz, zSteps - 1);
            float fx = gx - ix, fy = gy - iy, fz = gz - iz;
            int i = ix + iy * row + iz * plane;
            return MathHelper.Lerp(Bilinear(i), Bilinear(i + plane), fz);

            float Bilinear(int at) => MathHelper.Lerp(
                MathHelper.Lerp(values[at], values[at + 1], fx),
                MathHelper.Lerp(values[at + row], values[at + row + 1], fx), fy);
        }

        // Central differences one voxel each side, so neighbouring triangles share a smooth normal.
        Vector3 SmoothNormal(Vector3 local, Vector3 face)
        {
            Vector3 gradient = new(
                (Field(local + new Vector3(Step, 0f, 0f)) - Field(local - new Vector3(Step, 0f, 0f))) / Step,
                (Field(local + new Vector3(0f, Step, 0f)) - Field(local - new Vector3(0f, Step, 0f))) / Step,
                (Field(local + new Vector3(0f, 0f, ZStep)) - Field(local - new Vector3(0f, 0f, ZStep))) / ZStep);
            return gradient.LengthSquared() > 1e-8f ? Vector3.Normalize(gradient) : face;
        }

        // Albedo only: the exterior shader adds the water's light, lamps and fog.
        Color Shade(Vector3 local, Vector3 normal)
        {
            Vector3 world = local + new Vector3(origin, 0f);
            float patches = noise.Fbm(world * 0.25f, 2);
            float speck = noise.Sample(world * 1.7f);
            float silt = MathHelper.SmoothStep(0f, 1f, Math.Clamp((normal.Y - 0.35f) / 0.5f, 0f, 1f));
            silt *= Math.Clamp(0.65f + patches * 0.8f, 0f, 1f);
            // A point 1.5 m out from the surface that is still close to rock marks a crevice or an inner corner.
            float open = Math.Clamp(Field(local + normal * 1.5f) / 1.5f, 0f, 1f);
            Vector3 rock = stone * (0.84f + patches * 0.22f + speck * 0.05f);
            Vector3 sand = look.Sediment * (0.92f + speck * 0.08f);
            Vector3 albedo = Vector3.Lerp(rock, sand, silt) * (0.5f + 0.5f * open);
            float ice = 0f;
            if (look.Frost > 0f)
            {
                // Rime in noise patches on exposed rock, heaviest on upward faces.
                float rime = MathHelper.SmoothStep(0f, 1f, Math.Clamp((patches + 0.1f + normal.Y * 0.25f) / 0.35f, 0f, 1f));
                ice = rime * look.Frost * open;
            }
            if (look.Relief == TerrainRelief.Abyssal)
            {
                // Spires jutting from the walls are pale ice, not rock.
                ice = MathF.Max(ice, MathHelper.SmoothStep(0f, 1f, Math.Clamp(Needles(world) * 3f, 0f, 1f)));
            }
            if (ice > 0f) { albedo = Vector3.Lerp(albedo, IceAlbedo * (0.92f + speck * 0.08f), ice); }
            if (look.Veins <= 0f)
            {
                // Alpha 0: rock neither sways nor glows (see ExteriorTerrain.Flora.cs).
                return Packed(albedo, 0f, 0f);
            }
            // Glowing veins along the zero crossings of a warped noise field, on bare rock only.
            float ridge = 1f - MathF.Abs(noise.Fbm(world * 0.3f + new Vector3(0f, 0f, 57f), 2) + patches * 0.1f);
            float vein = MathHelper.SmoothStep(0f, 1f, Math.Clamp((ridge - 0.955f) / 0.035f, 0f, 1f)) * (1f - silt) * look.Veins;
            return Packed(Vector3.Lerp(albedo, look.VeinColour, vein), 0f, MathF.Round(vein * 7f));
        }
    }

    private int AddDebris(Point key, Vector2 origin, List<VertexPositionNormalColor> vertices)
    {
        var random = new Random(unchecked(seed ^ key.X * 73856093 ^ key.Y * 19349663));
        int clusters = 0;
        // Include a wreck on the approach shelf, then let slopes and a sparse seed distribution pick the rest.
        if (entrance is Vector2 start)
        {
            Vector2 shelf = start + new Vector2(14f, -21f);
            if (Key(shelf) == key && Place(shelf.X, -14f, shelf.Y + 7f, shelf.Y - 4f)) { clusters++; }
        }
        if (random.Next(3) != 0) { return clusters; }
        float x = origin.X + 4f + random.NextSingle() * (ChunkSize - 8f);
        float z = (slab + 5f + random.NextSingle() * 26f) * (random.Next(2) == 0 ? -1f : 1f);
        if (Place(x, z, origin.Y + ChunkSize, origin.Y)) { clusters++; }
        return clusters;

        bool Place(float x, float z, float top, float bottom)
        {
            float air = Density(new Vector3(x, top, z));
            for (float y = top - 1f; y >= bottom; y--)
            {
                Vector3 p = new(x, y, z);
                float ground = Density(p);
                if (air > 0f && ground <= 0f)
                {
                    p.Y += -ground / (air - ground);
                    const float h = 0.2f;
                    Vector3 normal = new(
                        Density(p + Vector3.UnitX * h) - Density(p - Vector3.UnitX * h),
                        Density(p + Vector3.UnitY * h) - Density(p - Vector3.UnitY * h),
                        Density(p + Vector3.UnitZ * h) - Density(p - Vector3.UnitZ * h));
                    if (normal.LengthSquared() < 0.001f || Vector3.Normalize(normal).Y < 0.48f) { return false; }
                    AddWreck(vertices, p - new Vector3(origin, 0f), Vector3.Normalize(normal), random);
                    return true;
                }
                air = ground;
            }
            return false;
        }
    }

    /// <summary>Wreck metal after time in this biome: frosted in the cold, scorched in the volcanic wastes.</summary>
    private Color Weathered(Vector3 colour) => new(look.Relief switch
    {
        TerrainRelief.Glacial or TerrainRelief.Reef => Vector3.Lerp(colour, IceAlbedo, look.Frost * 0.45f),
        TerrainRelief.Volcanic => colour * new Vector3(0.55f, 0.45f, 0.40f),
        TerrainRelief.Terraced => Vector3.Lerp(colour, look.Sediment, 0.3f),
        TerrainRelief.Alien => Vector3.Lerp(colour, look.Stone, 0.35f),
        _ => colour,
    });

    private void AddWreck(List<VertexPositionNormalColor> vertices, Vector3 p, Vector3 up, Random random)
    {
        Vector3 aim = new(MathF.Cos(random.NextSingle() * 2f), 0f, MathF.Sin(random.NextSingle() * 2f));
        Vector3 forward = Vector3.Normalize(aim - up * Vector3.Dot(aim, up));
        Vector3 across = Vector3.Cross(forward, up);
        Color rust = Weathered(new Vector3(104, 65, 47) / 255f);
        Color metal = Weathered(new Vector3(79, 92, 84) / 255f);
        float size = 0.85f + random.NextSingle() * 0.55f;
        // Two bent structural ribs, a snapped pipe and loose plating.
        for (int rib = 0; rib < 2; rib++)
        {
            Vector3 basePoint = p + forward * rib * 1.45f * size;
            Vector3 a = basePoint - across * 1.55f * size;
            Vector3 b = basePoint - across * 0.95f * size + up * 1.45f * size;
            Vector3 c = basePoint + across * 0.25f * size + up * (2.25f - rib * 0.55f) * size;
            Vector3 d = basePoint + across * 1.25f * size + up * 1.65f * size;
            Beam(a, b, 0.2f, rust); Beam(b, c, 0.2f, rust); Beam(c, d, 0.2f, metal);
        }
        Beam(p - across * 2.1f + up * 0.12f, p + forward * 2.7f - across * 1.6f + up * 0.6f, 0.16f, metal);
        Beam(p + across * 0.8f + up * 0.10f, p + across * 2.25f - forward * 0.52f + up * 0.24f, 0.08f, rust, 0.64f);

        void Beam(Vector3 a, Vector3 b, float width, Color colour, float plate = 0f)
        {
            Vector3 axis = Vector3.Normalize(b - a);
            Vector3 side = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(Vector3.Dot(axis, up)) > 0.95f ? across : up));
            Vector3 thick = Vector3.Cross(axis, side) * width;
            side *= plate > 0f ? plate : width;
            Span<Vector3> ring = stackalloc Vector3[] { side + thick, side - thick, -side - thick, -side + thick };
            for (int i = 0; i < 4; i++)
            {
                Vector3 e = ring[i], f = ring[(i + 1) % 4];
                Color tint = Color.Lerp(colour, Color.Black, i * 0.05f);
                Triangle(a + e, b + e, b + f, tint);
                Triangle(a + e, b + f, a + f, tint);
            }
            Triangle(a + ring[0], a + ring[2], a + ring[1], rust);
            Triangle(a + ring[0], a + ring[3], a + ring[2], rust);
            Triangle(b + ring[0], b + ring[1], b + ring[2], rust);
            Triangle(b + ring[0], b + ring[2], b + ring[3], rust);
        }

        void Triangle(Vector3 a, Vector3 b, Vector3 c, Color colour)
        {
            // Flat faces; the shader turns the normal toward the viewer.
            Vector3 normal = Vector3.Cross(b - a, c - a);
            normal = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : up;
            Color solid = Packed(colour.ToVector3(), 0f, 0f);
            vertices.Add(new(a, normal, solid));
            vertices.Add(new(b, normal, solid));
            vertices.Add(new(c, normal, solid));
        }
    }

    private static int Hash(string value)
    {
        uint hash = 2166136261;
        foreach (char c in value) { hash = unchecked((hash ^ c) * 16777619); }
        return unchecked((int)hash);
    }

    internal sealed record ChunkGeometry(VertexPositionNormalColor[] Vertices, int RockVertices, int Clusters, int Plants);
}
