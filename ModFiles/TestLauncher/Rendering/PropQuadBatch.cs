using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal readonly struct VertexPositionColorDualTexture(Vector3 position, Color color, Vector2 texture, Vector2 light) : IVertexType
{
    internal static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Color, VertexElementUsage.Color, 0),
        new VertexElement(16, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0),
        new VertexElement(24, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 1));

    public readonly Vector3 Position = position;
    public readonly Color Color = color;
    public readonly Vector2 Texture = texture;
    public readonly Vector2 Light = light;

    VertexDeclaration IVertexType.VertexDeclaration => Declaration;
}

/// <summary>
/// Wall-mounted props, lit per pixel from the ship lightmap. The game's lamp and screen glows live in
/// that map, so a per-vertex tint would lose them. <see cref="DualTextureEffect"/> has no alpha test,
/// so quads are alpha-blended and drawn from the wall outwards. Window quads retain their transparency
/// with or without lighting.
/// </summary>
internal sealed class PropQuadBatch : IDisposable
{
    private const int MaxQuadsPerUpload = 16384;

    private readonly List<(SpriteQuad Quad, bool Translucent)> quads = [];
    private VertexPositionColorDualTexture[] staging = [];
    private DynamicVertexBuffer? vertices;
    private IndexBuffer? indices;

    internal int Count => quads.Count;

    internal void Clear() => quads.Clear();

    internal void Add(in SpriteQuad quad, bool translucent = false)
    {
        if (quad.Sprite.Texture.IsDisposed || quad.Sprite.Source.Width <= 0 || quad.Sprite.Source.Height <= 0 || quad.Tint.A == 0)
        {
            return;
        }
        quads.Add((quad, translucent));
        TextureAudit.Scene(quad);
    }

    internal void Draw(GraphicsDevice graphics, AlphaTestEffect cutout, DualTextureEffect lit, ShipLighting? lighting)
    {
        if (quads.Count == 0) { return; }
        Texture2D? lightmap = lighting?.Texture;
        // Decor copied onto the front wall (panels, pipes, cables) faces the props, so like the front wall itself it
        // reads the blurred map; the sharp map would stamp the screens' glow shapes onto it.
        Texture2D? frontMap = lighting?.SoftTexture ?? lightmap;
        static bool OnFront(in SpriteQuad quad) => quad.Pivot.Z > 0f;
        // Back to front: the layers lie on the back and front walls, so farther from the camera in depth draws first.
        float eye = Matrix.Invert(cutout.View).Translation.Z;
        var ordered = quads.OrderByDescending(entry => MathF.Abs(entry.Quad.Pivot.Z - eye)).ToArray();

        int referenceAlpha = cutout.ReferenceAlpha;
        Effect effect;
        if (lightmap is not null)
        {
            lit.World = Matrix.Identity;
            lit.View = cutout.View;
            lit.Projection = cutout.Projection;
            lit.DiffuseColor = Vector3.One;
            lit.VertexColorEnabled = true;
            lit.Texture2 = lightmap;
            graphics.SamplerStates[1] = SamplerState.LinearClamp;
            effect = lit;
        }
        else
        {
            cutout.World = Matrix.Identity;
            cutout.DiffuseColor = Vector3.One;
            cutout.VertexColorEnabled = true;
            effect = cutout;
        }
        graphics.SamplerStates[0] = SamplerState.LinearClamp;
        ItemLightEffect? itemPass = lightmap is not null
            ? lighting!.PrepareItemPass(graphics, cutout.View, cutout.Projection, lit)
            : null;

        try
        {
            for (int first = 0; first < ordered.Length; first += MaxQuadsPerUpload)
            {
                int count = Math.Min(MaxQuadsPerUpload, ordered.Length - first);
                EnsureCapacity(graphics, count);
                for (int i = 0; i < count; i++) { Fill(ordered[first + i].Quad, i * 4, lighting); }
                vertices!.SetData(staging, 0, count * 4, SetDataOptions.Discard);
                graphics.SetVertexBuffer(vertices);
                graphics.Indices = indices;

                // Draw runs of the same texture in back-to-front order.
                for (int start = 0; start < count;)
                {
                    var (quad, translucent) = ordered[first + start];
                    Texture2D texture = quad.Sprite.Texture;
                    bool front = OnFront(quad);
                    int end = start + 1;
                    while (end < count && ordered[first + end].Translucent == translucent &&
                        ReferenceEquals(ordered[first + end].Quad.Sprite.Texture, texture) &&
                        OnFront(ordered[first + end].Quad) == front) { end++; }
                    graphics.BlendState = lightmap is not null || translucent ? BlendState.NonPremultiplied : BlendState.Opaque;
                    graphics.DepthStencilState = translucent ? DepthStencilState.DepthRead : DepthStencilState.Default;
                    if (effect is DualTextureEffect dual)
                    {
                        dual.Texture = texture;
                        dual.Texture2 = front ? frontMap : lightmap;
                    }
                    else
                    {
                        cutout.Texture = texture;
                        cutout.ReferenceAlpha = translucent ? 0 : referenceAlpha;
                    }
                    DrawRun(effect);
                    if (itemPass is not null && !translucent)
                    {
                        Vector3 min = staging[start * 4].Position, max = min;
                        for (int i = start * 4 + 1; i < end * 4; i++)
                        {
                            min = Vector3.Min(min, staging[i].Position);
                            max = Vector3.Max(max, staging[i].Position);
                        }
                        var bounds = new BoundingBox(min, max);
                        for (int index = 0; index < lighting!.ItemPassCount; index++)
                        {
                            if (!ItemLights.Reaches(lighting.ItemPassLights(index), bounds)) { continue; }
                            lighting.UseItemPass(itemPass, index);
                            ShipLighting.DrawItemPass(graphics, itemPass, texture, Vector3.One, DrawRun, quad: true);
                        }
                    }

                    void DrawRun(Effect shader)
                    {
                        foreach (EffectPass pass in shader.CurrentTechnique.Passes)
                        {
                            pass.Apply();
                            graphics.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, start * 6, (end - start) * 2);
                        }
                    }
                    start = end;
                }
            }
        }
        finally
        {
            lit.VertexColorEnabled = false;
            cutout.VertexColorEnabled = false;
            cutout.ReferenceAlpha = referenceAlpha;
            graphics.BlendState = BlendState.Opaque;
            graphics.DepthStencilState = DepthStencilState.Default;
        }
    }

    public void Dispose()
    {
        vertices?.Dispose();
        indices?.Dispose();
        vertices = null;
        indices = null;
        quads.Clear();
    }

    private void Fill(in SpriteQuad quad, int offset, ShipLighting? lighting)
    {
        Texture2D texture = quad.Sprite.Texture;
        Rectangle source = quad.Sprite.Source;
        float left = (source.Left + 0.5f) / texture.Width;
        float right = (source.Right - 0.5f) / texture.Width;
        float top = (source.Top + 0.5f) / texture.Height;
        float bottom = (source.Bottom - 0.5f) / texture.Height;
        if ((quad.Flip & SpriteEffects.FlipHorizontally) != 0) { (left, right) = (right, left); }
        if ((quad.Flip & SpriteEffects.FlipVertically) != 0) { (top, bottom) = (bottom, top); }

        RaySurface surface = quad.Surface();
        Vector3 a = surface.Start, b = a + surface.Across, c = b + surface.Up, d = a + surface.Up;
        staging[offset] = new(a, quad.Tint, new(left, bottom), LightUv(a));
        staging[offset + 1] = new(b, quad.Tint, new(right, bottom), LightUv(b));
        staging[offset + 2] = new(c, quad.Tint, new(right, top), LightUv(c));
        staging[offset + 3] = new(d, quad.Tint, new(left, top), LightUv(d));

        Vector2 LightUv(Vector3 point) => lighting?.Grid.Uv(new Vector2(point.X, point.Y)) ?? Vector2.Zero;
    }

    private void EnsureCapacity(GraphicsDevice graphics, int quadCount)
    {
        int needed = quadCount * 4;
        if (needed <= staging.Length && vertices is not null && indices is not null) { return; }
        int capacity = 256;
        while (capacity < quadCount) { capacity *= 2; }
        capacity = Math.Min(capacity, MaxQuadsPerUpload);
        vertices?.Dispose();
        indices?.Dispose();
        vertices = null;
        indices = null;
        staging = new VertexPositionColorDualTexture[capacity * 4];
        vertices = new DynamicVertexBuffer(graphics, typeof(VertexPositionColorDualTexture), capacity * 4, BufferUsage.WriteOnly);
        var data = new short[capacity * 6];
        for (int quad = 0, i = 0; quad < capacity; quad++, i += 6)
        {
            int v = quad * 4;
            data[i] = (short)v;
            data[i + 1] = (short)(v + 1);
            data[i + 2] = (short)(v + 2);
            data[i + 3] = (short)v;
            data[i + 4] = (short)(v + 2);
            data[i + 5] = (short)(v + 3);
        }
        indices = new IndexBuffer(graphics, IndexElementSize.SixteenBits, data.Length, BufferUsage.WriteOnly);
        indices.SetData(data);
    }
}
