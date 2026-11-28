using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Builds camera-facing ribbons for wall wires and triangular tubes for loose wires in 3D.
/// Both follow a path with rounded bends.
/// </summary>
internal sealed class WireMesh : IDisposable
{
    /// <summary>Largest radius a bend is rounded to, in metres; shorter segments get proportionally less.</summary>
    private const float CornerRadius = 0.06f;
    /// <summary>Segments per rounded bend, with a vertex at the curve midpoint.</summary>
    private const int CornerSteps = 2;
    /// <summary>Points closer than this are merged, so zero-length sections leave no degenerate faces.</summary>
    private const float MergeDistance = 0.002f;
    private const int ChunkVertices = 30000;

    private static readonly Vector3 LightDirection = Vector3.Normalize(new Vector3(0.3f, 0.6f, 0.75f));
    /// <summary>Corner angles of the cross-section, measured from the side axis towards the up (room) axis.</summary>
    private static readonly float[] CornerAngles = [MathHelper.PiOver2, MathHelper.PiOver2 + MathHelper.TwoPi / 3f, MathHelper.PiOver2 + 2f * MathHelper.TwoPi / 3f];

    private readonly List<(List<VertexPositionColor> Vertices, List<short> Indices)> chunks = [([], [])];
    private readonly List<Vector3> path = [];
    private readonly List<Vector3> merged = [];
    private readonly List<Vector2> flat = [];
    private readonly List<WallWireVertex> ribbon = [];
    private BasicEffect? effect;
    private int chunk;

    internal int Wires { get; private set; }
    internal int Triangles { get; private set; }

    internal void Clear()
    {
        foreach (var (vertices, indices) in chunks)
        {
            vertices.Clear();
            indices.Clear();
        }
        chunk = 0;
        Wires = Triangles = 0;
    }

    /// <summary>
    /// Adds a cable through <paramref name="nodes"/> (scene metres, in order) lying on the wall plane z = <paramref name="wall"/>.
    /// <paramref name="light"/> gives the lighting at a point and normal, or null for unlit.
    /// </summary>
    internal void Add(IReadOnlyList<Vector2> nodes, float wall, float radius, Color color, Vector3 camera,
        Func<Vector3, Vector3, Vector3>? light)
    {
        ribbon.Clear();
        AddRibbon(nodes, wall, radius, color, ribbon);
        if (ribbon.Count == 0 || !Reserve(ribbon.Count)) { return; }
        var (vertices, indices) = chunks[chunk];
        Vector3 tint = color.ToVector3();
        for (int i = 0; i < ribbon.Count; i += 4)
        {
            AddQuad(indices, vertices.Count);
            for (int j = i; j < i + 4; j++)
            {
                Vector3 at = ribbon[j].FaceCamera(camera);
                Vector3 lit = tint * (light?.Invoke(at, Vector3.UnitZ) ?? Vector3.One);
                vertices.Add(new VertexPositionColor(at, new Color(Vector3.Clamp(lit, Vector3.Zero, Vector3.One))));
            }
        }
        Triangles += ribbon.Count / 2;
        Wires++;
    }

    internal void AddRibbon(IReadOnlyList<Vector2> nodes, float wall, float radius, Color color, List<WallWireVertex> destination)
    {
        merged.Clear();
        foreach (Vector2 node in nodes) { merged.Add(new Vector3(node, wall)); }
        if (!PreparePath()) { return; }
        Vector3 tangent = SliceTangent(0);
        for (int i = 0; i < path.Count - 1; i++)
        {
            Vector3 nextTangent = SliceTangent(i + 1);
            destination.Add(new WallWireVertex(path[i], tangent, radius, color));
            destination.Add(new WallWireVertex(path[i], tangent, -radius, color));
            destination.Add(new WallWireVertex(path[i + 1], nextTangent, -radius, color));
            destination.Add(new WallWireVertex(path[i + 1], nextTangent, radius, color));
            tangent = nextTangent;
        }
    }

    /// <summary>Adds a free cable through <paramref name="points"/> in 3D (scene metres), centred on the path.</summary>
    internal void AddFree(IReadOnlyList<Vector3> points, float radius, Color color, Func<Vector3, Vector3, Vector3>? light)
    {
        merged.Clear();
        merged.AddRange(points);
        Sweep(radius, color, light);
    }

    /// <summary>A small square ring around <paramref name="centre"/>, as a snap marker.</summary>
    internal void AddMarker(Vector2 centre, float wall, float half, float radius, Color color, Vector3 camera)
    {
        flat.Clear();
        flat.Add(centre + new Vector2(-half, -half));
        flat.Add(centre + new Vector2(half, -half));
        flat.Add(centre + new Vector2(half, half));
        flat.Add(centre + new Vector2(-half, half));
        flat.Add(centre + new Vector2(-half, -half));
        Add(flat, wall, radius, color, camera, null);
    }

    private bool PreparePath()
    {
        // Drop repeated points in place.
        int kept = 0;
        for (int i = 0; i < merged.Count; i++)
        {
            if (kept == 0 || Vector3.DistanceSquared(merged[kept - 1], merged[i]) > MergeDistance * MergeDistance) { merged[kept++] = merged[i]; }
        }
        merged.RemoveRange(kept, merged.Count - kept);
        if (merged.Count < 2) { return false; }
        Smooth(merged, path);
        return true;
    }

    private bool Reserve(int needed)
    {
        if (needed > ChunkVertices) { return false; }
        if (chunks[chunk].Vertices.Count + needed > ChunkVertices)
        {
            if (++chunk == chunks.Count) { chunks.Add(([], [])); }
        }
        return true;
    }

    private void Sweep(float radius, Color color, Func<Vector3, Vector3, Vector3>? light)
    {
        if (!PreparePath() || !Reserve((path.Count - 1) * 12)) { return; }
        var (vertices, indices) = chunks[chunk];
        Vector3 baseColor = color.ToVector3();
        for (int j = 0; j < path.Count - 1; j++)
        {
            (Vector3 side, Vector3 up) = Frame(path[j + 1] - path[j]);
            (Vector3 sideA, Vector3 upA) = Frame(SliceTangent(j));
            (Vector3 sideB, Vector3 upB) = Frame(SliceTangent(j + 1));
            for (int k = 0; k < 3; k++)
            {
                float from = CornerAngles[k], to = CornerAngles[(k + 1) % 3];
                float middle = (from + (k == 2 ? to + MathHelper.TwoPi : to)) / 2f;
                Vector3 normal = MathF.Cos(middle) * side + MathF.Sin(middle) * up;
                float shade = 0.45f + 0.55f * MathF.Max(0f, Vector3.Dot(normal, LightDirection));
                Color Shade(Vector3 at)
                {
                    Vector3 lit = baseColor * shade * (light?.Invoke(at, normal) ?? Vector3.One);
                    return new Color(Vector3.Clamp(lit, Vector3.Zero, Vector3.One));
                }
                AddQuad(indices, vertices.Count);
                Vector3 a = Corner(path[j], sideA, upA, from), b = Corner(path[j], sideA, upA, to);
                Vector3 c = Corner(path[j + 1], sideB, upB, to), d = Corner(path[j + 1], sideB, upB, from);
                vertices.Add(new VertexPositionColor(a, Shade(a)));
                vertices.Add(new VertexPositionColor(b, Shade(b)));
                vertices.Add(new VertexPositionColor(c, Shade(c)));
                vertices.Add(new VertexPositionColor(d, Shade(d)));
                Triangles += 2;
            }
        }
        Wires++;

        Vector3 Corner(Vector3 centre, Vector3 side, Vector3 up, float angle) =>
            centre + radius * (MathF.Cos(angle) * side + MathF.Sin(angle) * up);
    }

    private static void AddQuad(List<short> indices, int start)
    {
        indices.Add((short)start);
        indices.Add((short)(start + 1));
        indices.Add((short)(start + 2));
        indices.Add((short)start);
        indices.Add((short)(start + 2));
        indices.Add((short)(start + 3));
    }

    /// <summary>Adjacent segments share the same tangent at each joint.</summary>
    private Vector3 SliceTangent(int index)
    {
        Vector3 before = index > 0 ? path[index] - path[index - 1] : path[index + 1] - path[index];
        Vector3 after = index < path.Count - 1 ? path[index + 1] - path[index] : before;
        Vector3 tangent = Vector3.Normalize(before) + Vector3.Normalize(after);
        return Vector3.Normalize(tangent.LengthSquared() > 1e-8f ? tangent : after);
    }

    /// <summary>
    /// Side and up axes across <paramref name="along"/>. A cable running straight out of the wall uses world up.
    /// </summary>
    private static (Vector3 Side, Vector3 Up) Frame(Vector3 along)
    {
        Vector3 tangent = Vector3.Normalize(along);
        Vector3 reference = MathF.Abs(tangent.Z) > 0.95f ? Vector3.UnitY : Vector3.UnitZ;
        Vector3 side = Vector3.Normalize(Vector3.Cross(reference, tangent));
        return (side, Vector3.Cross(tangent, side));
    }

    /// <summary>Copies the polyline, replacing each bend with a quadratic curve that starts and ends on its two segments.</summary>
    private static void Smooth(List<Vector3> points, List<Vector3> result)
    {
        result.Clear();
        result.Add(points[0]);
        for (int i = 1; i < points.Count - 1; i++)
        {
            Vector3 before = points[i] - points[i - 1], after = points[i + 1] - points[i];
            float lengthBefore = before.Length(), lengthAfter = after.Length();
            before /= lengthBefore;
            after /= lengthAfter;
            float radius = MathF.Min(CornerRadius, 0.45f * MathF.Min(lengthBefore, lengthAfter));
            if (Vector3.Dot(before, after) > 0.999f || radius < MergeDistance)
            {
                result.Add(points[i]);
                continue;
            }
            Vector3 enter = points[i] - before * radius, leave = points[i] + after * radius;
            for (int step = 0; step <= CornerSteps; step++)
            {
                float t = step / (float)CornerSteps;
                float u = 1f - t;
                result.Add(u * u * enter + 2f * u * t * points[i] + t * t * leave);
            }
        }
        result.Add(points[^1]);
    }

    /// <summary>
    /// Draws the cables with the scene's view, projection and fog. Uses its own buffers: the device's shared
    /// user-primitive buffers (DrawUserIndexedPrimitives) are reallocated when a draw outgrows them, which would
    /// dispose the buffer the stock renderer has bound and crash its next draw.
    /// </summary>
    internal void Draw(GraphicsDevice graphics, AlphaTestEffect scene)
    {
        if (Triangles == 0) { return; }
        effect ??= new BasicEffect(graphics) { VertexColorEnabled = true, TextureEnabled = false, LightingEnabled = false };
        effect.World = Matrix.Identity;
        effect.View = scene.View;
        effect.Projection = scene.Projection;
        effect.FogEnabled = scene.FogEnabled;
        effect.FogStart = scene.FogStart;
        effect.FogEnd = scene.FogEnd;
        effect.FogColor = scene.FogColor;
        graphics.BlendState = BlendState.Opaque;
        graphics.DepthStencilState = DepthStencilState.Default;
        RasterizerState rasterizer = graphics.RasterizerState;
        graphics.RasterizerState = RasterizerState.CullNone;
        try
        {
            for (int i = 0; i <= chunk; i++)
            {
                var (vertices, indices) = chunks[i];
                if (indices.Count == 0) { continue; }
                EnsureCapacity(graphics, vertices.Count, indices.Count);
                vertices.CopyTo(vertexStaging);
                indices.CopyTo(indexStaging);
                vertexBuffer!.SetData(vertexStaging, 0, vertices.Count, SetDataOptions.Discard);
                indexBuffer!.SetData(indexStaging, 0, indices.Count, SetDataOptions.Discard);
                graphics.SetVertexBuffer(vertexBuffer);
                graphics.Indices = indexBuffer;
                foreach (EffectPass pass in effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    graphics.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, indices.Count / 3);
                }
            }
        }
        finally
        {
            graphics.SetVertexBuffer(null);
            graphics.Indices = null;
            graphics.RasterizerState = rasterizer;
        }
    }

    private DynamicVertexBuffer? vertexBuffer;
    private DynamicIndexBuffer? indexBuffer;
    private VertexPositionColor[] vertexStaging = [];
    private short[] indexStaging = [];

    private void EnsureCapacity(GraphicsDevice graphics, int vertexCount, int indexCount)
    {
        if (vertexBuffer is null || vertexStaging.Length < vertexCount)
        {
            int capacity = Math.Max(1024, vertexStaging.Length);
            while (capacity < vertexCount) { capacity *= 2; }
            // Never dispose a buffer the device still has bound.
            graphics.SetVertexBuffer(null);
            vertexBuffer?.Dispose();
            vertexBuffer = new DynamicVertexBuffer(graphics, typeof(VertexPositionColor), capacity, BufferUsage.WriteOnly);
            vertexStaging = new VertexPositionColor[capacity];
        }
        if (indexBuffer is null || indexStaging.Length < indexCount)
        {
            int capacity = Math.Max(1536, indexStaging.Length);
            while (capacity < indexCount) { capacity *= 2; }
            graphics.Indices = null;
            indexBuffer?.Dispose();
            indexBuffer = new DynamicIndexBuffer(graphics, IndexElementSize.SixteenBits, capacity, BufferUsage.WriteOnly);
            indexStaging = new short[capacity];
        }
    }

    public void Dispose()
    {
        effect?.Dispose();
        vertexBuffer?.Dispose();
        indexBuffer?.Dispose();
    }
}
