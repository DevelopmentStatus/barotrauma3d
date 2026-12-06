using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>Placed cables grouped by submarine and starting cell. Positions in the buffers are submarine-local.</summary>
internal sealed class PlacedWires : IDisposable
{
    private readonly record struct Cable(List<Vector2> Nodes, float Z, float Radius, Color Tint);
    private readonly record struct Snapshot(Vector2[] Nodes, float Z, float Radius, Color Tint)
    {
        internal bool Matches(Cable cable) => Z == cable.Z && Radius == cable.Radius && Tint == cable.Tint &&
            Nodes.AsSpan().SequenceEqual(CollectionsMarshal.AsSpan(cable.Nodes));
    }

    private sealed class Batch : IDisposable
    {
        internal readonly List<Cable> Cables = [];
        internal readonly List<Snapshot> Uploaded = [];
        internal MeshBuffers? Mesh;
        internal BoundingBox Bounds;
        internal Vector2 Origin;
        internal int Wires, Triangles;

        internal bool NeedsUpload()
        {
            if (Uploaded.Count != Cables.Count) { return true; }
            for (int i = 0; i < Cables.Count; i++)
            {
                if (!Uploaded[i].Matches(Cables[i])) { return true; }
            }
            return false;
        }

        public void Dispose()
        {
            Mesh?.Dispose();
            Mesh = null;
            Uploaded.Clear();
        }
    }

    private const float CellSize = 6f;
    private readonly Dictionary<(object Submarine, Point Cell), Batch> batches = [];
    private readonly List<Vector2> points = [];
    private readonly List<ItemLights.Light> lights = [];
    private readonly List<WallWireVertex> vertices = [];
    private readonly WireMesh builder = new();
    private WireLightingEffect? effect;
    private bool failed;
    internal int Wires { get; private set; }
    internal int Triangles { get; private set; }
    internal bool Active { get; private set; }

    internal void Begin(GraphicsDevice graphics, ShipLighting? lighting)
    {
        Wires = Triangles = 0;
        Active = false;
        foreach (Batch batch in batches.Values) { batch.Cables.Clear(); }
        if (failed || lighting?.RoomTexture is null) { return; }
        try
        {
            effect ??= new WireLightingEffect(graphics);
            Active = true;
        }
        catch (Exception error) { Disable(error); }
    }

    internal void Add(in WireSurface wire, List<Vector2> nodes, float units, float radius, Color tint)
    {
        Vector2 start = nodes[0] / units;
        var key = (wire.Sub, new Point((int)MathF.Floor(start.X / CellSize), (int)MathF.Floor(start.Y / CellSize)));
        if (!batches.TryGetValue(key, out Batch? batch)) { batches.Add(key, batch = new Batch()); }
        batch.Origin = wire.Origin;
        batch.Cables.Add(new Cable(nodes, wire.Z, radius, tint));
    }

    internal void Draw(GraphicsDevice graphics, AlphaTestEffect scene, ShipLighting? lighting, BoundingFrustum? frustum,
        float units, Vector3 camera)
    {
        if (!Active || effect is null || lighting?.RoomTexture is not { } map) { return; }
        var sampler = graphics.SamplerStates[0];
        var rasterizer = graphics.RasterizerState;
        var blend = graphics.BlendState;
        var depth = graphics.DepthStencilState;
        try
        {
            effect.SetFrame(scene, lighting.Grid, map, camera);
            graphics.RasterizerState = RasterizerState.CullNone;
            graphics.SamplerStates[0] = SamplerState.LinearClamp;
            foreach (var (key, batch) in batches)
            {
                if (batch.Cables.Count == 0)
                {
                    batch.Dispose();
                    batches.Remove(key);
                    continue;
                }
                if (batch.NeedsUpload()) { Upload(graphics, batch, units); }
                if (batch.Mesh is not { } mesh) { continue; }
                Vector3 offset = new(batch.Origin, 0f);
                var bounds = new BoundingBox(batch.Bounds.Min + offset, batch.Bounds.Max + offset);
                if (frustum is not null && frustum.Contains(bounds) == ContainmentType.Disjoint) { continue; }

                lights.Clear();
                Gather(lighting.Items.Active, bounds);
                Gather(lighting.Items.Surface, bounds);
                effect.SetOrigin(batch.Origin);
                for (int first = 0; first < Math.Max(1, lights.Count); first += WireLightingEffect.MaxLights)
                {
                    graphics.BlendState = first == 0 ? BlendState.Opaque : ItemLightEffect.Additive;
                    graphics.DepthStencilState = first == 0 ? DepthStencilState.Default : DepthStencilState.DepthRead;
                    effect.SetLights(lights, first);
                    mesh.Draw(graphics, effect.Effect);
                }
                Wires += batch.Wires;
                Triangles += batch.Triangles;
            }
        }
        catch (Exception error) { Disable(error); }
        finally
        {
            graphics.SetVertexBuffer(null);
            graphics.Indices = null;
            graphics.SamplerStates[0] = sampler;
            graphics.RasterizerState = rasterizer;
            graphics.BlendState = blend;
            graphics.DepthStencilState = depth;
        }
    }

    private void Gather(IReadOnlyList<ItemLights.Light> sources, BoundingBox bounds)
    {
        foreach (ItemLights.Light light in sources.Each())
        {
            if (ItemLights.Reaches(light, bounds, MathF.Max(light.Range, 0.01f))) { lights.Add(light); }
        }
    }

    private void Upload(GraphicsDevice graphics, Batch batch, float units)
    {
        graphics.SetVertexBuffer(null);
        graphics.Indices = null;
        batch.Dispose();
        vertices.Clear();
        batch.Wires = 0;
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (Cable cable in batch.Cables)
        {
            points.Clear();
            Vector3 padding = new(cable.Radius);
            foreach (Vector2 node in cable.Nodes)
            {
                Vector2 point = node / units;
                points.Add(point);
                Vector3 at = new(point, cable.Z);
                min = Vector3.Min(min, at - padding);
                max = Vector3.Max(max, at + padding);
            }
            int firstVertex = vertices.Count;
            builder.AddRibbon(points, cable.Z, cable.Radius, cable.Tint, vertices);
            if (vertices.Count > firstVertex) { batch.Wires++; }
            batch.Uploaded.Add(new Snapshot(cable.Nodes.ToArray(), cable.Z, cable.Radius, cable.Tint));
        }
        if (vertices.Count > 0) { batch.Mesh = new MeshBuffers(graphics, vertices.ToArray()); }
        batch.Bounds = new BoundingBox(min, max);
        batch.Triangles = vertices.Count / 2;
    }

    private void Disable(Exception error)
    {
        failed = true;
        Active = false;
        TestLog.Write($"GPU wire lighting unavailable. Using CPU wire lighting. {error.GetBaseException().Message}");
    }

    internal void Clear()
    {
        foreach (Batch batch in batches.Values) { batch.Dispose(); }
        batches.Clear();
        Wires = Triangles = 0;
    }

    public void Dispose()
    {
        Clear();
        builder.Dispose();
        effect?.Dispose();
    }
}
