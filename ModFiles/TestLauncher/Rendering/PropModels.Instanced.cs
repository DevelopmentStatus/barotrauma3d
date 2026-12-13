using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Hardware instancing for lightmapped props (<c>:3d instancing on|off</c>), the stand-in for GPU-driven rendering on
/// this backend (D3D 9_3 has instancing but no indirect draws). Each mesh primitive is uploaded once, de-indexed so
/// every vertex carries its triangle's normal sum; each frame only one world matrix per visible prop is written, and
/// one draw covers every copy of a primitive. The shader (<see cref="PropInstancedEffect"/>) reproduces
/// <see cref="AddMapped"/> with DualTextureEffect. Anything else stays on the CPU path: damaged, clipped, glass and
/// emissive pieces, props whose lightmap placement differs from their pose, and every prop in a frame with carried
/// lights (their additive pass is not instanced). If the device cannot run the shader (feature level below 9_3) or a
/// draw fails, instancing switches off and the frame's queued props go through the CPU path.
/// </summary>
internal sealed partial class PropModels
{
    internal static bool InstancingEnabled { get; set; } = true;

    private sealed class GpuPrimitive
    {
        internal required GlbModel.Primitive Source { get; init; }
        internal required VertexBuffer Vertices { get; init; }
        internal required IndexBuffer Indices { get; init; }
        internal required int Triangles { get; init; }
        internal required Texture2D Texture { get; init; }
        internal required Vector4 Colour { get; init; }
        /// <summary>A glTF MASK material: drawn with the cut-out pass.</summary>
        internal required bool Cutout { get; init; }
        internal readonly List<Matrix> Worlds = [];
    }

    private readonly Dictionary<GlbModel.Primitive, GpuPrimitive> gpuPrimitives = new(ReferenceEqualityComparer.Instance);
    private readonly List<GpuPrimitive> queuedPrimitives = [];
    private PropInstancedEffect? instancedEffect;
    private string? instancingFailure;
    private DynamicVertexBuffer? instanceBuffer;
    private Matrix[] instanceStaging = [];
    private int frameInstancedDraws, frameInstancedCopies;
    internal int InstancedDraws { get; private set; }
    internal int InstancedCopies { get; private set; }

    private bool CanInstance => InstancingEnabled && instancingFailure is null;

    /// <summary>Queues one lightmapped primitive for the instanced pass.</summary>
    private void QueueInstanced(GlbModel.Primitive primitive, Matrix world)
    {
        if (!gpuPrimitives.TryGetValue(primitive, out GpuPrimitive? gpu))
        {
            gpu = Upload(primitive);
            gpuPrimitives.Add(primitive, gpu);
        }
        if (gpu.Worlds.Count == 0) { queuedPrimitives.Add(gpu); }
        gpu.Worlds.Add(world);
        frameTriangles += gpu.Triangles;
    }

    private GpuPrimitive Upload(GlbModel.Primitive primitive)
    {
        int[] index = primitive.Indices;
        int count = index.Length - index.Length % 3;
        var vertices = new VertexPositionNormalTexture[count];
        for (int t = 0; t < count; t += 3)
        {
            // AddMapped shades a triangle by the sum of its vertex normals.
            Vector3 n = primitive.Normals[index[t]] + primitive.Normals[index[t + 1]] + primitive.Normals[index[t + 2]];
            for (int k = 0; k < 3; k++)
            {
                int v = index[t + k];
                vertices[t + k] = new VertexPositionNormalTexture(primitive.Positions[v], n, primitive.Uvs[v]);
            }
        }
        var vertexBuffer = new VertexBuffer(graphics, VertexPositionNormalTexture.VertexDeclaration, Math.Max(count, 3), BufferUsage.WriteOnly);
        if (count > 0) { vertexBuffer.SetData(vertices); }
        IndexBuffer indexBuffer;
        if (count <= ushort.MaxValue)
        {
            var sequence = new ushort[Math.Max(count, 3)];
            for (int i = 0; i < sequence.Length; i++) { sequence[i] = (ushort)Math.Min(i, Math.Max(count - 1, 0)); }
            indexBuffer = new IndexBuffer(graphics, IndexElementSize.SixteenBits, sequence.Length, BufferUsage.WriteOnly);
            indexBuffer.SetData(sequence);
        }
        else
        {
            var sequence = new int[count];
            for (int i = 0; i < count; i++) { sequence[i] = i; }
            indexBuffer = new IndexBuffer(graphics, IndexElementSize.ThirtyTwoBits, count, BufferUsage.WriteOnly);
            indexBuffer.SetData(sequence);
        }
        return new GpuPrimitive
        {
            Source = primitive,
            Vertices = vertexBuffer,
            Indices = indexBuffer,
            Triangles = count / 3,
            Texture = primitive.Texture ?? white,
            Colour = primitive.BaseColor.ToVector4(),
            Cutout = primitive.Mode == GlbModel.AlphaMode.Mask,
        };
    }

    /// <summary>Draws every queued copy, one instanced draw per primitive, and clears the queue.</summary>
    private void DrawInstanced(AlphaTestEffect view, DualTextureEffect lit, ShipLighting lighting)
    {
        if (queuedPrimitives.Count == 0) { return; }
        try
        {
            instancedEffect ??= new PropInstancedEffect(graphics);
            int total = queuedPrimitives.Sum(gpu => gpu.Worlds.Count);
            if (instanceBuffer is null || instanceStaging.Length < total)
            {
                int capacity = 256;
                while (capacity < total) { capacity *= 2; }
                instanceBuffer?.Dispose();
                instanceStaging = new Matrix[capacity];
                instanceBuffer = new DynamicVertexBuffer(graphics, PropInstancedEffect.InstanceDeclaration, capacity, BufferUsage.WriteOnly);
            }
            int at = 0;
            foreach (GpuPrimitive gpu in queuedPrimitives)
            {
                gpu.Worlds.CopyTo(instanceStaging, at);
                at += gpu.Worlds.Count;
            }
            instanceBuffer.SetData(instanceStaging, 0, total, SetDataOptions.Discard);

            instancedEffect.SetFrame(lit, view.View, view.Projection, lighting);
            graphics.BlendState = BlendState.Opaque;
            graphics.DepthStencilState = DepthStencilState.Default;
            graphics.SamplerStates[0] = SamplerState.LinearClamp;
            graphics.SamplerStates[1] = SamplerState.LinearClamp;
            graphics.SamplerStates[2] = SamplerState.LinearClamp;
            int offset = 0;
            foreach (GpuPrimitive gpu in queuedPrimitives)
            {
                int copies = gpu.Worlds.Count;
                if (gpu.Triangles > 0 && !gpu.Texture.IsDisposed)
                {
                    graphics.SetVertexBuffers(new VertexBufferBinding(gpu.Vertices), new VertexBufferBinding(instanceBuffer, offset, 1));
                    graphics.Indices = gpu.Indices;
                    instancedEffect.SetDraw(gpu.Texture, gpu.Colour);
                    instancedEffect.Apply(gpu.Cutout ? PropInstancedEffect.Pass.Mask : PropInstancedEffect.Pass.Main);
                    graphics.DrawInstancedPrimitives(PrimitiveType.TriangleList, 0, 0, gpu.Triangles, copies);
                    frameInstancedDraws++;
                    frameInstancedCopies += copies;
                }
                offset += copies;
            }
        }
        catch (Exception error)
        {
            instancingFailure = error.GetBaseException().Message;
            TestLog.Write($"Instanced props disabled; props go back to the CPU path. {error}");
            // This frame's copies are drawn the CPU way below.
            foreach (GpuPrimitive gpu in queuedPrimitives)
            {
                foreach (Matrix world in gpu.Worlds) { AddMapped(gpu.Source, world, lighting, 0f, world); }
            }
        }
        finally
        {
            foreach (GpuPrimitive gpu in queuedPrimitives) { gpu.Worlds.Clear(); }
            queuedPrimitives.Clear();
            graphics.SetVertexBuffer(null);
            graphics.Indices = null;
        }
    }

    private string DescribeInstancing() =>
        !InstancingEnabled ? " Instancing off."
        : instancingFailure is not null ? $" Instancing failed: {instancingFailure}"
        : $" Instanced: {InstancedCopies} copies in {InstancedDraws} draws ({gpuPrimitives.Count} primitives uploaded).";

    private void DisposeInstancing()
    {
        foreach (GpuPrimitive gpu in gpuPrimitives.Values)
        {
            gpu.Vertices.Dispose();
            gpu.Indices.Dispose();
        }
        gpuPrimitives.Clear();
        queuedPrimitives.Clear();
        instanceBuffer?.Dispose();
        instanceBuffer = null;
        instancedEffect?.Dispose();
        instancedEffect = null;
    }
}
