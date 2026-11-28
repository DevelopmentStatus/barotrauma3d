using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

internal sealed class MeshBuffers : IDisposable
{
    private const int MaxQuads = 16384;
    private readonly int quadCount;
    private VertexBuffer Vertices { get; }
    private IndexBuffer Indices { get; }

    internal MeshBuffers(GraphicsDevice graphics, VertexPositionTexture[] vertices, short[] indices)
        : this(graphics, typeof(VertexPositionTexture), vertices.Length, indices, buffer => buffer.SetData(vertices))
    {
    }

    internal MeshBuffers(GraphicsDevice graphics, VertexPositionDualTexture[] vertices)
        : this(graphics, typeof(VertexPositionDualTexture), vertices.Length,
            QuadIndices(Math.Min(vertices.Length / 4, MaxQuads)), buffer => buffer.SetData(vertices))
    {
        quadCount = vertices.Length / 4;
    }

    internal MeshBuffers(GraphicsDevice graphics, VertexPositionDualTexture[] vertices, short[] indices)
        : this(graphics, typeof(VertexPositionDualTexture), vertices.Length, indices, buffer => buffer.SetData(vertices))
    {
    }

    internal MeshBuffers(GraphicsDevice graphics, VertexPositionColor[] vertices, short[] indices)
        : this(graphics, typeof(VertexPositionColor), vertices.Length, indices, buffer => buffer.SetData(vertices))
    {
    }

    internal MeshBuffers(GraphicsDevice graphics, WallWireVertex[] vertices)
        : this(graphics, typeof(WallWireVertex), vertices.Length,
            QuadIndices(Math.Min(vertices.Length / 4, MaxQuads)), buffer => buffer.SetData(vertices))
    {
        quadCount = vertices.Length / 4;
    }

    private static short[] QuadIndices(int count)
    {
        var indices = new short[count * 6];
        for (int quad = 0; quad < count; quad++)
        {
            int vertex = quad * 4, index = quad * 6;
            // The GPU interprets the 16-bit indices as unsigned.
            indices[index] = unchecked((short)vertex);
            indices[index + 1] = unchecked((short)(vertex + 1));
            indices[index + 2] = unchecked((short)(vertex + 2));
            indices[index + 3] = indices[index];
            indices[index + 4] = indices[index + 2];
            indices[index + 5] = unchecked((short)(vertex + 3));
        }
        return indices;
    }

    private MeshBuffers(GraphicsDevice graphics, Type vertexType, int vertexCount, short[] indices, Action<VertexBuffer> fill)
    {
        Vertices = new VertexBuffer(graphics, vertexType, vertexCount, BufferUsage.WriteOnly);
        try
        {
            Indices = new IndexBuffer(graphics, IndexElementSize.SixteenBits, indices.Length, BufferUsage.WriteOnly);
            fill(Vertices);
            Indices.SetData(indices);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void Draw(GraphicsDevice graphics, Effect effect)
    {
        graphics.SetVertexBuffer(Vertices);
        graphics.Indices = Indices;
        foreach (EffectPass pass in effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            if (quadCount == 0)
            {
                graphics.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, Indices.IndexCount / 3);
                continue;
            }
            for (int first = 0; first < quadCount; first += MaxQuads)
            {
                // Reuse the same 16-bit indices at a new vertex offset on Reach.
                graphics.DrawIndexedPrimitives(PrimitiveType.TriangleList, first * 4, 0, Math.Min(quadCount - first, MaxQuads) * 2);
            }
        }
    }

    public void Dispose()
    {
        Vertices.Dispose();
        Indices?.Dispose();
    }
}
