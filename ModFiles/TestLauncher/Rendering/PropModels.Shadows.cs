using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Props as occluders for the 3D light shadows. Every piece queued in a frame (before view culling, so a prop behind
/// the camera still throws its shadow into view) is remembered with its pose; the next frame's shadow atlas draws them
/// with one instanced draw per mesh primitive per cube face, reusing the primitives uploaded for instancing.
/// Alpha-masked primitives keep their holes. A piece whose box holds the light (a lamp's own fixture) is skipped for
/// that light, so it doesn't black out its own room.
/// </summary>
internal sealed partial class PropModels : IShadowCaster
{
    private readonly record struct ShadowCaster(GpuPrimitive Gpu, Matrix World, BoundingBox Bounds, float Alpha);
    private readonly record struct ShadowGroup(GpuPrimitive Gpu, int Start, int Count, BoundingBox Bounds, float Alpha);

    /// <summary>Remember queued pieces for the next frame's shadow atlas (set by ShipLighting while shadows are on).</summary>
    internal bool RecordShadowCasters { get; set; }

    private List<ShadowCaster> recordingCasters = [], shadowCasters = [];
    private Dictionary<(GlbModel.Primitive, BoundingBox), GpuPrimitive> recordingClipped = [], shadowClipped = [];
    private readonly List<ShadowCaster> lightCasters = [];
    private readonly List<ShadowGroup> shadowGroups = [];
    private Matrix[] shadowStaging = [];
    private DynamicVertexBuffer? shadowInstances;
    private string? shadowFailure;
    private int shadowDraws, frameShadowDraws, shadowCopies, frameShadowCopies;

    /// <summary>How far past a piece's box the light may sit and still count as inside its own fixture.</summary>
    private const float FixtureMargin = 0.06f;

    private void RecordCaster(Piece piece, Matrix world)
    {
        if (!RecordShadowCasters || shadowFailure is not null) { return; }
        BoundingBox bounds = ViewCull.Transform(piece.Min, piece.Max, world);
        foreach (GlbModel.Primitive primitive in piece.Mesh.Primitives)
        {
            if (primitive.Mode == GlbModel.AlphaMode.Blend || primitive.Indices.Length < 3) { continue; }
            if (!gpuPrimitives.TryGetValue(primitive, out GpuPrimitive? gpu))
            {
                gpu = Upload(primitive);
                gpuPrimitives.Add(primitive, gpu);
            }
            recordingCasters.Add(new ShadowCaster(gpu, world, bounds, primitive.Mode == GlbModel.AlphaMode.Mask ? 0.5f : 0f));
        }
    }

    private void RecordClippedCaster(Piece piece, GlbModel.Primitive source, GlbModel.Primitive clipped,
        Matrix world, BoundingBox clip)
    {
        if (!RecordShadowCasters || shadowFailure is not null || clipped.Mode == GlbModel.AlphaMode.Blend) { return; }
        GpuPrimitive gpu;
        if (ReferenceEquals(source, clipped))
        {
            if (!gpuPrimitives.TryGetValue(source, out GpuPrimitive? original))
            {
                original = Upload(source);
                gpuPrimitives.Add(source, original);
            }
            gpu = original;
        }
        else
        {
            var key = (source, clip);
            if (!recordingClipped.TryGetValue(key, out GpuPrimitive? staged))
            {
                staged = shadowClipped.GetValueOrDefault(key) ?? Upload(clipped);
                recordingClipped.Add(key, staged);
            }
            gpu = staged;
        }
        Vector3 minimum = Vector3.Max(piece.Min, clip.Min);
        var bounds = new BoundingBox(minimum, Vector3.Max(minimum, Vector3.Min(piece.Max, clip.Max)));
        recordingCasters.Add(new ShadowCaster(gpu, world, ViewCull.Transform(bounds.Min, bounds.Max, world),
            clipped.Mode == GlbModel.AlphaMode.Mask ? 0.5f : 0f));
    }

    /// <summary>Called from <see cref="EndFrame"/>: this frame's pieces become the next shadow pass's casters.</summary>
    private void SwapShadowCasters()
    {
        (shadowCasters, recordingCasters) = (recordingCasters, shadowCasters);
        recordingCasters.Clear();
        foreach (var (key, gpu) in shadowClipped)
        {
            if (!recordingClipped.ContainsKey(key)) { DisposeClipped(gpu); }
        }
        (shadowClipped, recordingClipped) = (recordingClipped, shadowClipped);
        recordingClipped.Clear();
        if (!RecordShadowCasters) { shadowCasters.Clear(); }
        shadowDraws = frameShadowDraws;
        shadowCopies = frameShadowCopies;
        frameShadowDraws = frameShadowCopies = 0;
    }

    public bool BeginShadowLight(GraphicsDevice graphics, in ItemLights.Light light)
    {
        shadowGroups.Clear();
        if (shadowCasters.Count == 0 || shadowFailure is not null) { return false; }
        lightCasters.Clear();
        Vector3 margin = new(FixtureMargin);
        foreach (ShadowCaster caster in shadowCasters)
        {
            if (!ItemLights.Reaches(light, caster.Bounds, light.Range)) { continue; }
            var fixture = new BoundingBox(caster.Bounds.Min - margin, caster.Bounds.Max + margin);
            if (fixture.Contains(light.Position) != ContainmentType.Disjoint) { continue; }
            lightCasters.Add(caster);
        }
        if (lightCasters.Count == 0) { return false; }
        // Copies of one primitive sit next to each other in the instance stream: one draw per primitive per face.
        lightCasters.Sort((a, b) => a.Gpu.GetHashCode().CompareTo(b.Gpu.GetHashCode()));
        if (shadowStaging.Length < lightCasters.Count)
        {
            int capacity = 256;
            while (capacity < lightCasters.Count) { capacity *= 2; }
            shadowStaging = new Matrix[capacity];
            shadowInstances?.Dispose();
            shadowInstances = new DynamicVertexBuffer(graphics, PropInstancedEffect.InstanceDeclaration, capacity, BufferUsage.WriteOnly);
        }
        for (int i = 0; i < lightCasters.Count; i++)
        {
            ShadowCaster caster = lightCasters[i];
            shadowStaging[i] = caster.World;
            if (shadowGroups.Count > 0 && ReferenceEquals(shadowGroups[^1].Gpu, caster.Gpu))
            {
                ShadowGroup last = shadowGroups[^1];
                shadowGroups[^1] = last with { Count = last.Count + 1, Bounds = BoundingBox.CreateMerged(last.Bounds, caster.Bounds) };
            }
            else { shadowGroups.Add(new ShadowGroup(caster.Gpu, i, 1, caster.Bounds, caster.Alpha)); }
        }
        shadowInstances!.SetData(shadowStaging, 0, lightCasters.Count, SetDataOptions.Discard);
        return true;
    }

    public void DrawShadowFace(GraphicsDevice graphics, ShadowCasterEffect effect, BoundingFrustum frustum)
    {
        if (shadowFailure is not null || shadowInstances is null) { return; }
        try
        {
            effect.UseInstanced();
            foreach (ShadowGroup group in shadowGroups)
            {
                if (group.Gpu.Triangles == 0 || group.Gpu.Texture.IsDisposed || !frustum.Intersects(group.Bounds)) { continue; }
                graphics.SetVertexBuffers(new VertexBufferBinding(group.Gpu.Vertices), new VertexBufferBinding(shadowInstances, group.Start, 1));
                graphics.Indices = group.Gpu.Indices;
                effect.SetDraw(group.Gpu.Texture, group.Alpha);
                effect.Apply();
                graphics.DrawInstancedPrimitives(PrimitiveType.TriangleList, 0, 0, group.Gpu.Triangles, group.Count);
                frameShadowDraws++;
                frameShadowCopies += group.Count;
            }
        }
        catch (Exception error)
        {
            // The hull and characters keep casting; props stop.
            shadowFailure = error.GetBaseException().Message;
            shadowCasters.Clear();
            TestLog.Write($"Prop shadows disabled. {error}");
        }
    }

    public string ShadowSummary => shadowFailure is not null
        ? $"props failed ({shadowFailure})"
        : $"{shadowCasters.Count} prop primitives ({shadowCopies} copies in {shadowDraws} draws last frame), " +
          $"{shadowClipped.Count} clipped prop meshes";

    private void DisposeShadows()
    {
        shadowInstances?.Dispose();
        shadowInstances = null;
        shadowCasters.Clear();
        recordingCasters.Clear();
        foreach (GpuPrimitive gpu in shadowClipped.Values.Concat(recordingClipped.Values).Distinct()) { DisposeClipped(gpu); }
        shadowClipped.Clear();
        recordingClipped.Clear();
    }

    private static void DisposeClipped(GpuPrimitive gpu)
    {
        gpu.Vertices.Dispose();
        gpu.Indices.Dispose();
    }
}
