using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

internal sealed partial class ExteriorRenderer : IDisposable
{
    private const float KeepDistance = 100f;
    private static readonly float[] BeamDistances = [0f, 0.04f, 0.23f, 0.52f, 0.77f, 1f];
    private static readonly float[] BeamOpacity = [0f, 0.22f, 0.15f, 0.08f, 0.026f, 0f];
    private static readonly float[] BeamAcross = [-1f, -0.55f, 0f, 0.55f, 1f];
    private static readonly short[] BeamIndices = BuildBeamIndices();
    private readonly ExteriorLevel reader;
    private readonly object level;
    private readonly ExteriorLevel.Landscape snapshot;
    private readonly Task<ExteriorTerrain> preparation;
    private readonly Dictionary<Point, Chunk> landscape = [];
    private readonly Dictionary<Point, List<SpriteQuad>> cards = [];
    private readonly ILookup<Point, ExteriorLevel.Hazard> hazards;
    private readonly Dictionary<Point, HazardChunk> hazardMeshes = [];
    private readonly string hazardCounts;
    private readonly List<Wall> walls = [];
    private readonly CancellationTokenSource stop = new();
    private readonly SpriteQuadBatch decoration = new();
    private readonly TerrainEffect? rock;
    /// <summary>Used only when the rock shader cannot be created on this device.</summary>
    private readonly BasicEffect? fallback;
    private readonly string? shaderFailure;
    private readonly AlphaTestEffect cutout;
    private readonly List<ItemLights.Light> lamps = [];
    private readonly VertexPositionColor[] beamVertices = new VertexPositionColor[BeamDistances.Length * BeamAcross.Length];
    private BasicEffect? beamEffect;
    private Task<ExteriorTerrain.ChunkGeometry>? work;
    private Job job;
    private Vector2 shipOrigin;
    private Vector2 eyeWorld;
    private bool outside;
    private float viewDistance;
    private int uploads;
    private int hatchPriorities;
    private bool hatchActive;
    private double lastBuildMilliseconds;

    internal ExteriorRenderer(GraphicsDevice graphics, ExteriorLevel reader, object level, float halfDepth)
    {
        this.reader = reader;
        this.level = level;
        HalfDepth = halfDepth;
        snapshot = reader.Read(level);
        BiomeLook.Current = snapshot.Look;
        hazards = snapshot.Hazards.ToLookup(hazard => ExteriorTerrain.Key(hazard.Position));
        hazardCounts = string.Join(", ", snapshot.Hazards.GroupBy(hazard => hazard.Identifier)
            .OrderBy(group => group.Key).Select(group => $"{group.Key}: {group.Count()}"));
        // Match the 2D terrain profile across the exterior swim range, plus a voxel of clearance.
        float slab = halfDepth + FirstPersonCamera.ExteriorDepthMargin + 1f;
        preparation = Task.Run(() => new ExteriorTerrain(snapshot.Terrain, snapshot.Seed, slab, halfDepth,
            snapshot.Look, snapshot.Start, snapshot.Caves), stop.Token);
        foreach (var moving in snapshot.Moving)
        {
            // Cave plugs and spires are slabs clipped against the backdrop rock, so they read as separate
            // pieces rather than more terrain. Other moving walls keep the full rock treatment.
            bool slabbed = moving.Cave is not null || moving.Spire;
            var wall = new Wall(moving, () => new ExteriorTerrain(moving.Outlines, snapshot.Seed, slab, halfDepth,
                snapshot.Look, null, caveHost: slabbed ? preparation.GetAwaiter().GetResult() : null,
                plugOrigin: moving.InitialPosition), slab);
            walls.Add(wall);
            if (moving.Cave is not null) { cavePlugs.Add(moving.Wall, wall); }
            if (slabbed) { breakables.Add(moving.Wall, wall); }
        }
        foreach (SpriteQuad card in snapshot.Cards)
        {
            Point key = ExteriorTerrain.Key(new Vector2(card.Pivot.X, card.Pivot.Y));
            if (!cards.TryGetValue(key, out List<SpriteQuad>? list)) { cards.Add(key, list = []); }
            list.Add(card);
        }

        try { rock = new TerrainEffect(graphics); }
        catch (Exception error)
        {
            shaderFailure = error.GetBaseException().Message;
            TestLog.Write($"Exterior rock shader unavailable; using flat lighting. {error}");
            fallback = new BasicEffect(graphics)
            {
                VertexColorEnabled = true, LightingEnabled = true, PreferPerPixelLighting = true,
                FogEnabled = true, FogColor = UnderwaterLook.Haze.ToVector3(),
                FogStart = UnderwaterLook.LinearFogStart, FogEnd = UnderwaterLook.LinearFogEnd,
                AmbientLightColor = UnderwaterLook.AmbientBottom * 3f,
            };
            fallback.DirectionalLight0.Direction = Vector3.Normalize(new Vector3(0.3f, -1f, -0.2f));
            fallback.DirectionalLight0.DiffuseColor = UnderwaterLook.AmbientTop;
            fallback.DirectionalLight0.SpecularColor = Vector3.Zero;
            fallback.DirectionalLight1.Enabled = fallback.DirectionalLight2.Enabled = false;
        }
        cutout = new AlphaTestEffect(graphics)
        {
            AlphaFunction = CompareFunction.Greater, ReferenceAlpha = 96,
            FogEnabled = true, FogColor = UnderwaterLook.Haze.ToVector3(),
            FogStart = UnderwaterLook.LinearFogStart, FogEnd = UnderwaterLook.LinearFogEnd,
        };
        TestLog.Write($"Exterior level {snapshot.Seed}, biome look {snapshot.Look}: {snapshot.Terrain.Length} solid polygons, {snapshot.Caves.Length} caves, {cavePlugs.Count} cave plugs, {breakables.Count - cavePlugs.Count} ice spires, {snapshot.Moving.Length} moving or destructible walls, {snapshot.Cards.Length} stock background cards. Entrance {snapshot.Start:F1} m.");
        TestLog.Write($"Exterior hazard models ({snapshot.Hazards.Length}): {(hazardCounts.Length == 0 ? "none in this level" : hazardCounts)}.");
    }

    internal (float Min, float Max)? CaveDepthRange(Vector2 from, Vector2 to, float maxDepth) =>
        preparation.IsCompletedSuccessfully ? preparation.Result.CaveDepthRange(from, to, maxDepth) : null;

    /// <summary>Open-water clearance at a level point in metres, or null while the terrain is still being prepared.</summary>
    internal float? WaterClearance(Vector3 level) =>
        preparation.IsCompletedSuccessfully ? preparation.Result.Clearance(level) : null;

    /// <summary>
    /// How far a sphere of <paramref name="radius"/> can sweep from a level point before rock comes within its radius
    /// (see <see cref="ExteriorTerrain.Sweep"/>). Intact cave plugs are meshes, so they get a thin ray held off by the
    /// same radius instead.
    /// </summary>
    internal float SweepTerrain(Vector3 origin, Vector3 direction, float max, float radius)
    {
        if (!preparation.IsCompletedSuccessfully) { return max; }
        float reach = preparation.Result.Sweep(origin, direction, max, radius);
        foreach (Wall wall in cavePlugs.Values)
        {
            if (reader.Destroyed(wall.Source.Wall)) { continue; }
            float probe = reach + radius;
            float hit = wall.Cast(origin, direction, probe);
            if (hit < probe) { reach = MathF.Min(reach, MathF.Max(0f, hit - radius)); }
        }
        return reach;
    }

    internal float CastCave(Vector3 origin, Vector3 direction, float max)
    {
        if (!preparation.IsCompletedSuccessfully) { return max; }
        float reach = preparation.Result.CastCave(origin, direction, max);
        foreach (Wall wall in cavePlugs.Values)
        {
            if (!reader.Destroyed(wall.Source.Wall)) { reach = wall.Cast(origin, direction, reach); }
        }
        return reach;
    }

    /// <summary>A soft, view-facing slice through the beam's suspended light, depth-tested against the scene.</summary>
    /// <summary>The lamps lighting the exterior this frame: the turret beam, carried lights and the hatch.</summary>
    internal IReadOnlyList<ItemLights.Light> Lamps => lamps;

    internal void DrawBeam(GraphicsDevice graphics, Matrix view, Matrix projection, ItemLights.Light beam)
    {
        beamEffect ??= new BasicEffect(graphics) { VertexColorEnabled = true };
        beamEffect.View = view;
        beamEffect.Projection = projection;
        Vector3 across = Vector3.Cross(Vector3.UnitZ, beam.Direction);
        Vector3 tint = Vector3.Normalize(beam.Colour);
        int vertex = 0;
        for (int row = 0; row < BeamDistances.Length; row++)
        {
            float distance = beam.Range * BeamDistances[row];
            float halfWidth = 0.12f + distance * 0.32f;
            Vector3 centre = beam.Position + beam.Direction * distance;
            foreach (float side in BeamAcross)
            {
                float opacity = MathF.Min(1f, BeamOpacity[row] * (1f - MathF.Abs(side)) * RenderSettings.WaterLampScatter * 1.6f);
                beamVertices[vertex++] = new VertexPositionColor(centre + across * (side * halfWidth),
                    new Color(tint.X, tint.Y, tint.Z, opacity));
            }
        }

        BlendState blend = graphics.BlendState;
        DepthStencilState depth = graphics.DepthStencilState;
        graphics.BlendState = BlendState.Additive;
        graphics.DepthStencilState = DepthStencilState.DepthRead;
        try
        {
            beamEffect.CurrentTechnique.Passes[0].Apply();
            graphics.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, beamVertices, 0, beamVertices.Length,
                BeamIndices, 0, BeamIndices.Length / 3);
        }
        finally
        {
            graphics.BlendState = blend;
            graphics.DepthStencilState = depth;
        }
    }

    private static short[] BuildBeamIndices()
    {
        int columns = BeamAcross.Length;
        var indices = new short[(BeamDistances.Length - 1) * (columns - 1) * 6];
        int index = 0;
        for (int y = 0; y < BeamDistances.Length - 1; y++)
        for (int x = 0; x < columns - 1; x++)
        {
            short a = (short)(y * columns + x), b = (short)(a + 1);
            short c = (short)(a + columns), d = (short)(c + 1);
            indices[index++] = a;
            indices[index++] = b;
            indices[index++] = c;
            indices[index++] = b;
            indices[index++] = d;
            indices[index++] = c;
        }
        return indices;
    }

    internal float HalfDepth { get; }
    internal bool Matches(object other, float halfDepth) => ReferenceEquals(level, other) && HalfDepth == halfDepth;
    internal string Describe() =>
        FormattableString.Invariant($"Exterior {snapshot.Seed} | {(outside ? "EVA" : "inside")} | world eye ({eyeWorld.X:F1}, {eyeWorld.Y:F1}) m | {landscape.Count} chunks cached, {landscape.Values.Count(c => c.RockVertices > 0)} terrain meshes, {landscape.Values.Sum(c => c.Clusters)} wreck clusters, {landscape.Values.Sum(c => c.Plants)} plants, {snapshot.Cards.Length} stock cards | {uploads} builds, {hatchPriorities} hatch reveals, last build {lastBuildMilliseconds:F0} ms | {lamps.Count} lamps on the rock | {(shaderFailure is null ? "rock shader" : $"flat fallback ({shaderFailure})")}. Hazard models ({snapshot.Hazards.Length}, {hazardMeshes.Count} chunks cached): {(hazardCounts.Length == 0 ? "none" : hazardCounts)}.");

    internal string DescribeHazards() => snapshot.Hazards.Length == 0 ? "No modeled hazards in this level." :
        string.Join("\n", snapshot.Hazards.GroupBy(hazard => hazard.Identifier).OrderBy(group => group.Key).Select(group =>
        {
            var nearest = group.MinBy(hazard => Vector2.DistanceSquared(hazard.Position, eyeWorld))!;
            return FormattableString.Invariant(
                $"{group.Key}: {group.Count()} | nearest at ({nearest.Position.X:F2}, {nearest.Position.Y:F2}) m, {Vector2.Distance(nearest.Position, eyeWorld):F1} m away | {reader.HazardState(nearest)}");
        }));

    internal void Update(GraphicsDevice graphics, Vector2 origin, Vector3 eye, bool eva,
        (Vector2 Position, Vector2 Normal)? hatch, bool periscope)
    {
        shipOrigin = origin;
        eyeWorld = origin + new Vector2(eye.X, eye.Y);
        outside = eva;
        viewDistance = periscope ? UnderwaterLook.PeriscopeViewDistance : UnderwaterLook.ViewDistance;
        if (hatch.HasValue && !hatchActive) { hatchPriorities++; }
        hatchActive = hatch.HasValue;

        foreach (Point key in hazardMeshes.Keys.Where(key => DistanceSquared(key, eyeWorld) > KeepDistance * KeepDistance).ToArray())
        {
            hazardMeshes[key].Mesh.Dispose();
            hazardMeshes.Remove(key);
        }
        if (!preparation.IsCompleted) { return; }
        ExteriorTerrain terrain = preparation.GetAwaiter().GetResult();
        if (work is not null)
        {
            if (!work.IsCompleted) { return; }
            ExteriorTerrain.ChunkGeometry data = work.GetAwaiter().GetResult();
            work = null;
            if (job.Wall is null)
            {
                if (DistanceSquared(job.Key, eyeWorld) <= KeepDistance * KeepDistance)
                {
                    landscape.Add(job.Key, new Chunk(graphics, data));
                    uploads++;
                }
            }
            else if (!reader.Destroyed(job.Wall.Source.Wall))
            {
                job.Wall.Chunks.Add(job.Key, new Chunk(graphics, data));
                uploads++;
            }
        }

        if (landscape.Count > 0)
        {
            foreach (Point key in landscape.Keys.Where(key => DistanceSquared(key, eyeWorld) > KeepDistance * KeepDistance).ToArray())
            {
                landscape[key].Dispose();
                landscape.Remove(key);
            }
        }

        Vector2 priority = hatch is { } portal ? origin + portal.Position + portal.Normal * 12f : eyeWorld;
        Vector2 forward = hatch?.Normal ?? Vector2.Zero;
        Vector2 focus = hatch is { } open ? origin + open.Position : eyeWorld;
        Point centre = ExteriorTerrain.Key(eyeWorld);
        Job? best = null;
        float bestScore = float.PositiveInfinity;
        for (int y = centre.Y - 4; y <= centre.Y + 4; y++)
        for (int x = centre.X - 4; x <= centre.X + 4; x++)
        {
            Point key = new(x, y);
            if (landscape.ContainsKey(key) || DistanceSquared(key, eyeWorld) > viewDistance * viewDistance) { continue; }
            Vector2 target = ExteriorTerrain.Origin(key) + new Vector2(ExteriorTerrain.ChunkSize / 2f);
            float score = DistanceSquared(key, priority) + Vector2.DistanceSquared(target, priority) * 0.15f;
            if (Vector2.Dot(target - focus, forward) < -5f) { score += 550f; }
            Consider(new Job(terrain, key, null), score);
        }
        foreach (Wall wall in walls)
        {
            if (reader.Destroyed(wall.Source.Wall))
            {
                wall.Release();
                continue;
            }
            Vector2 offset = reader.Position(wall.Source.Cell);
            foreach (Point key in wall.Keys)
            {
                if (wall.Chunks.ContainsKey(key)) { continue; }
                float distance = DistanceSquared(key, priority - offset);
                if (distance <= viewDistance * viewDistance) { Consider(new Job(wall.Terrain, key, wall), distance * 0.65f + 160f); }
            }
        }
        if (best is not Job next) { return; }
        job = next;
        CancellationToken token = stop.Token;
        work = Task.Run(() =>
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            ExteriorTerrain.ChunkGeometry built = next.Terrain.Build(next.Key, next.Wall is null, token);
            lastBuildMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            return built;
        }, token);

        void Consider(Job candidate, float score)
        {
            if (score >= bestScore) { return; }
            best = candidate;
            bestScore = score;
        }
    }

    /// <param name="lights">Carried and body-attached lamps this frame, nearest first, in submarine-local metres.</param>
    internal void Draw(GraphicsDevice graphics, Matrix view, Matrix projection, (Vector2 Position, Vector2 Normal)? hatch,
        IReadOnlyList<ItemLights.Light> lights, float time, float periscopeDistance, ItemLights.Light? turretLamp)
    {
        graphics.BlendState = BlendState.Opaque;
        graphics.DepthStencilState = DepthStencilState.Default;
        cutout.View = view;
        cutout.Projection = projection;
        (cutout.FogStart, cutout.FogEnd) = UnderwaterLook.FogRange(UnderwaterLook.LinearFogStart,
            periscopeDistance > 0f ? viewDistance : UnderwaterLook.LinearFogEnd, periscopeDistance);
        // The haze follows the biome; the unlit cards follow the unlit-surface setting.
        cutout.FogColor = UnderwaterLook.Haze.ToVector3();
        if (UnderwaterLook.Veil is { } veil && periscopeDistance <= 0f) { cutout.FogColor = veil; }
        cutout.DiffuseColor = new Vector3(UnderwaterLook.CardLight);
        if (fallback is not null)
        {
            fallback.FogColor = cutout.FogColor;
            fallback.AmbientLightColor = UnderwaterLook.AmbientBottom * 3f;
            fallback.DirectionalLight0.DiffuseColor = UnderwaterLook.AmbientTop;
        }
        lamps.Clear();
        if (turretLamp is { } beam) { lamps.Add(beam); }
        // The open hatch spills warm airlock light onto the rock below it.
        int carried = hatch.HasValue ? TerrainEffect.MaxLights - 1 : TerrainEffect.MaxLights;
        for (int i = 0; i < lights.Count && lamps.Count < carried; i++) { lamps.Add(lights[i]); }
        if (hatch is { } lamp)
        {
            lamps.Add(new ItemLights.Light(new Vector3(lamp.Position + lamp.Normal * 1.2f, 0f), Vector3.Zero,
                new Vector3(0.95f, 0.55f, 0.18f) * 1.3f, 15f, false, "hatch"));
        }
        Vector3 eye = Matrix.Invert(view).Translation;
        // The rock shader has its own absorbing fog and a distance limit, so only the frustum applies here.
        BoundingFrustum? frustum = ViewCull.For(view, projection, fog: false);
        rock?.SetFrame(view, projection, eye, lamps, time, periscopeDistance);
        if (fallback is not null)
        {
            fallback.View = view;
            fallback.Projection = projection;
            fallback.FogStart = cutout.FogStart;
            fallback.FogEnd = cutout.FogEnd;
        }
        foreach ((Point key, Chunk chunk) in landscape)
        {
            if (DistanceSquared(key, eyeWorld) <= viewDistance * viewDistance) { DrawChunk(key, chunk, Vector2.Zero, RockMaterial); }
        }
        foreach (Wall wall in walls)
        {
            if (reader.Destroyed(wall.Source.Wall)) { continue; }
            Vector2 offset = reader.Position(wall.Source.Cell);
            Vector4 material = wall.Source.Cave is { } cave
                ? new Vector4(cave.Icy ? new Vector3(1.05f, 1.32f, 1.50f) : new Vector3(1.21f, 1.12f, 1.03f),
                    1f + reader.DamageRatio(wall.Source.Wall))
                : wall.Source.Spire ? new Vector4(SpireTint, 3f + reader.DamageRatio(wall.Source.Wall))
                : RockMaterial;
            foreach ((Point key, Chunk chunk) in wall.Chunks)
            {
                if (DistanceSquared(key, eyeWorld - offset) <= viewDistance * viewDistance) { DrawChunk(key, chunk, offset, material); }
            }
        }
        Point centre = ExteriorTerrain.Key(eyeWorld);
        DrawChips(graphics, time);
        decoration.Clear();
        for (int y = centre.Y - 4; y <= centre.Y + 4; y++)
        for (int x = centre.X - 4; x <= centre.X + 4; x++)
        {
            Point key = new(x, y);
            if (DistanceSquared(key, eyeWorld) > viewDistance * viewDistance) { continue; }
            if (hazards.Contains(key))
            {
                if (!hazardMeshes.TryGetValue(key, out HazardChunk? chunk))
                {
                    hazardMeshes.Add(key, chunk = new HazardChunk(graphics, key, hazards[key]));
                }
                DrawHazards(key, chunk);
            }
            if (!landscape.ContainsKey(key) || !cards.TryGetValue(key, out List<SpriteQuad>? group)) { continue; }
            foreach (SpriteQuad card in group)
            {
                decoration.Add(card with { Pivot = card.Pivot - new Vector3(shipOrigin, 0f) });
            }
        }
        decoration.Draw(graphics, cutout);

        void DrawHazards(Point key, HazardChunk chunk)
        {
            if (chunk.Mesh.Buffer is not { } buffer) { return; }
            Vector2 level = ExteriorTerrain.Origin(key);
            if (!Visible(chunk.Mesh, level)) { return; }
            DrawMesh(buffer, 0, chunk.FixedCount, level, RockMaterial);
            foreach (HazardRange range in chunk.Live)
            {
                HazardMesh.State state = reader.HazardState(range.Hazard);
                if (state == HazardMesh.State.Intact)
                {
                    DrawMesh(buffer, range.Start, range.IntactCount, level, RockMaterial);
                }
                else if (state == HazardMesh.State.Spent)
                {
                    DrawMesh(buffer, range.Start + range.IntactCount, range.SpentCount, level, RockMaterial);
                }
            }
        }

        void DrawChunk(Point key, Chunk chunk, Vector2 offset, Vector4 material)
        {
            Vector2 level = ExteriorTerrain.Origin(key) + offset;
            if (chunk.Buffer is { } buffer && Visible(chunk, level)) { DrawMesh(buffer, 0, chunk.VertexCount, level, material); }
        }

        bool Visible(Chunk chunk, Vector2 level)
        {
            var shift = new Vector3(level - shipOrigin, 0f);
            return ViewCull.Visible(frustum, new BoundingBox(chunk.Bounds.Min + shift, chunk.Bounds.Max + shift), ViewCull.Kind.Terrain);
        }

        void DrawMesh(VertexBuffer buffer, int start, int count, Vector2 level, Vector4 material)
        {
            if (count == 0) { return; }
            var local = new Vector3(level - shipOrigin, 0f);
            graphics.SetVertexBuffer(buffer);
            if (rock is not null)
            {
                rock.SetChunk(local, level, material);
                rock.Apply();
                graphics.DrawPrimitives(PrimitiveType.TriangleList, start, count / 3);
                return;
            }
            fallback!.World = Matrix.CreateTranslation(local);
            // W is 1 + damage for a cave plug and 3 + damage for a spire (see Terrain.hlsl).
            float damage = material.W > 2.5f ? material.W - 3f : MathF.Max(0f, material.W - 1f);
            fallback.DiffuseColor = new Vector3(material.X, material.Y, material.Z) * (1f - damage * 0.35f);
            foreach (EffectPass pass in fallback.CurrentTechnique.Passes)
            {
                pass.Apply();
                graphics.DrawPrimitives(PrimitiveType.TriangleList, start, count / 3);
            }
        }
    }

    private static float DistanceSquared(Point key, Vector2 p)
    {
        Vector2 min = ExteriorTerrain.Origin(key);
        return Vector2.DistanceSquared(p, Vector2.Clamp(p, min, min + new Vector2(ExteriorTerrain.ChunkSize)));
    }

    public void Dispose()
    {
        stop.Cancel();
        // Observe abandoned failures without blocking the game thread on generation.
        Observe(preparation);
        Observe(work);
        stop.Dispose();
        foreach (Chunk chunk in landscape.Values) { chunk.Dispose(); }
        foreach (HazardChunk chunk in hazardMeshes.Values) { chunk.Mesh.Dispose(); }
        foreach (Wall wall in walls) { wall.Release(); }
        decoration.Dispose();
        cutout.Dispose();
        rock?.Dispose();
        fallback?.Dispose();
        beamEffect?.Dispose();

        static void Observe(Task? task)
        {
            _ = task?.ContinueWith(faulted => _ = faulted.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private readonly record struct Job(ExteriorTerrain Terrain, Point Key, Wall? Wall);

    private readonly record struct HazardRange(ExteriorLevel.Hazard Hazard, int Start, int IntactCount, int SpentCount);

    private sealed class HazardChunk
    {
        internal Chunk Mesh { get; }
        internal int FixedCount { get; }
        internal List<HazardRange> Live { get; } = [];

        internal HazardChunk(GraphicsDevice graphics, Point key, IEnumerable<ExteriorLevel.Hazard> objects)
        {
            var vertices = new List<VertexPositionNormalColor>();
            Vector2 origin = ExteriorTerrain.Origin(key);
            foreach (var hazard in objects.Where(hazard => !hazard.HideWhenBroken))
            {
                HazardMesh.Append(vertices, hazard, origin, HazardMesh.State.Intact);
            }
            FixedCount = vertices.Count;
            foreach (var hazard in objects.Where(hazard => hazard.HideWhenBroken))
            {
                int start = vertices.Count;
                HazardMesh.Append(vertices, hazard, origin, HazardMesh.State.Intact);
                int intact = vertices.Count - start;
                if (hazard.Kind == HazardMesh.Kind.Bulb)
                {
                    HazardMesh.Append(vertices, hazard, origin, HazardMesh.State.Spent);
                }
                Live.Add(new HazardRange(hazard, start, intact, vertices.Count - start - intact));
            }
            Mesh = new Chunk(graphics, new ExteriorTerrain.ChunkGeometry(vertices.ToArray(), 0, 0, 0));
        }
    }

    private sealed class Chunk : IDisposable
    {
        internal VertexBuffer? Buffer { get; }
        internal int VertexCount { get; }
        internal int RockVertices { get; }
        internal int Clusters { get; }
        internal int Plants { get; }
        /// <summary>The box around the vertices, relative to the chunk origin.</summary>
        internal BoundingBox Bounds { get; }

        internal Chunk(GraphicsDevice graphics, ExteriorTerrain.ChunkGeometry data)
        {
            VertexCount = data.Vertices.Length;
            if (VertexCount > 0)
            {
                Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                foreach (VertexPositionNormalColor v in data.Vertices)
                {
                    min = Vector3.Min(min, v.Position);
                    max = Vector3.Max(max, v.Position);
                }
                Bounds = new BoundingBox(min, max);
            }
            RockVertices = data.RockVertices;
            Clusters = data.Clusters;
            Plants = data.Plants;
            if (VertexCount == 0) { return; }
            Buffer = new VertexBuffer(graphics, VertexPositionNormalColor.Declaration, VertexCount, BufferUsage.WriteOnly);
            try { Buffer.SetData(data.Vertices); }
            catch { Buffer.Dispose(); throw; }
        }

        public void Dispose() => Buffer?.Dispose();
    }

    private sealed class Wall(ExteriorLevel.MovingWall source, Func<ExteriorTerrain> build, float slab)
    {
        private readonly Lazy<ExteriorTerrain> terrain = new(build);
        private readonly BoundingBox bounds = GetBounds(source, slab);
        internal ExteriorLevel.MovingWall Source { get; } = source;
        internal ExteriorTerrain Terrain => terrain.Value;
        internal Dictionary<Point, Chunk> Chunks { get; } = [];
        internal Point[] Keys { get; } = GetKeys(source.Outlines);
        internal WallImpact? LastImpact { get; set; }
        internal float Radius => new Vector2(MathF.Max(-bounds.Min.X, bounds.Max.X),
            MathF.Max(-bounds.Min.Y, bounds.Max.Y)).Length();

        internal float Cast(Vector3 origin, Vector3 direction, float max)
        {
            if (max <= 0f) { return max; }
            Vector3 local = origin - new Vector3(Source.InitialPosition, 0f);
            float? start = new Ray(local, direction).Intersects(bounds);
            if (start is not float distance || distance >= max) { return max; }
            float end = MathF.Min(max, distance + Vector3.Distance(bounds.Min, bounds.Max));
            float hit = Terrain.CastPlug(local, direction, distance, end);
            return hit < end ? hit : max;
        }

        private static BoundingBox GetBounds(ExteriorLevel.MovingWall source, float slab)
        {
            Vector2 min = source.Outlines.Select(p => p.Min).Aggregate(Vector2.Min) - Vector2.One;
            Vector2 max = source.Outlines.Select(p => p.Max).Aggregate(Vector2.Max) + Vector2.One;
            return new BoundingBox(new Vector3(min, -slab - 1f), new Vector3(max, slab + 1f));
        }

        private static Point[] GetKeys(ExteriorLevel.Polygon[] outlines)
        {
            const float margins = 10f;
            Vector2 min = outlines.Select(p => p.Min).Aggregate(Vector2.Min) - new Vector2(margins);
            Vector2 max = outlines.Select(p => p.Max).Aggregate(Vector2.Max) + new Vector2(margins);
            Point first = ExteriorTerrain.Key(min), last = ExteriorTerrain.Key(max);
            var keys = new List<Point>();
            for (int y = first.Y; y <= last.Y; y++)
            for (int x = first.X; x <= last.X; x++) { keys.Add(new Point(x, y)); }
            return keys.ToArray();
        }

        internal void Release()
        {
            foreach (Chunk chunk in Chunks.Values) { chunk.Dispose(); }
            Chunks.Clear();
        }
    }
}
