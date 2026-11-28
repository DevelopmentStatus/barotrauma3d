using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

internal readonly record struct SpriteQuad(
    RoomSprite Sprite, Vector2 Origin, Vector2 Scale, Vector3 Pivot, Vector3 Right, float Rotation, SpriteEffects Flip, Color Tint,
    Vector3? BillboardUp = null)
{
    internal RaySurface Surface()
    {
        float cos = MathF.Cos(Rotation);
        float sin = MathF.Sin(Rotation);
        Vector3 up = BillboardUp ?? Vector3.Up;
        Vector3 axisX = Right * cos + up * sin;
        Vector3 axisY = -Right * sin + up * cos;
        Rectangle source = Sprite.Source;
        Vector3 start = Pivot - axisX * (Origin.X * Scale.X) + axisY * ((Origin.Y - source.Height) * Scale.Y);
        return new RaySurface(start, axisX * (source.Width * Scale.X), axisY * (source.Height * Scale.Y));
    }
}

internal sealed class SpriteQuadBatch : IDisposable
{
    private readonly Dictionary<Texture2D, List<VertexPositionColorTexture>> groups = [];
    private VertexPositionColorTexture[] staging = [];
    private DynamicVertexBuffer? vertices;
    private IndexBuffer? indices;

    internal void Clear()
    {
        foreach (var group in groups.Values) { group.Clear(); }
    }

    internal void Add(in SpriteQuad quad)
    {
        Texture2D texture = quad.Sprite.Texture;
        Rectangle source = quad.Sprite.Source;
        if (texture.IsDisposed || source.Width <= 0 || source.Height <= 0 || quad.Tint.A == 0) { return; }
        if (!groups.TryGetValue(texture, out List<VertexPositionColorTexture>? group))
        {
            group = [];
            groups.Add(texture, group);
        }
        TextureAudit.Scene(quad);

        float left = (source.Left + 0.5f) / texture.Width;
        float right = (source.Right - 0.5f) / texture.Width;
        float top = (source.Top + 0.5f) / texture.Height;
        float bottom = (source.Bottom - 0.5f) / texture.Height;
        if ((quad.Flip & SpriteEffects.FlipHorizontally) != 0) { (left, right) = (right, left); }
        if ((quad.Flip & SpriteEffects.FlipVertically) != 0) { (top, bottom) = (bottom, top); }

        RaySurface surface = quad.Surface();
        Vector3 a = surface.Start, b = a + surface.Across, c = b + surface.Up, d = a + surface.Up;
        group.Add(new(a, Lit(quad.Tint, a), new(left, bottom)));
        group.Add(new(b, Lit(quad.Tint, b), new(right, bottom)));
        group.Add(new(c, Lit(quad.Tint, c), new(right, top)));
        group.Add(new(d, Lit(quad.Tint, d), new(left, top)));
    }

    /// <summary>Adds a quad given by its four corners (in drawing order a, b, c, d) and their texture coordinates.</summary>
    internal void AddCorners(Texture2D texture, Color tint, (Vector3 Position, Vector2 Uv) a, (Vector3 Position, Vector2 Uv) b,
        (Vector3 Position, Vector2 Uv) c, (Vector3 Position, Vector2 Uv) d)
    {
        if (texture.IsDisposed || tint == Color.Transparent) { return; }
        if (!groups.TryGetValue(texture, out List<VertexPositionColorTexture>? group))
        {
            group = [];
            groups.Add(texture, group);
        }
        group.Add(new(a.Position, tint, a.Uv));
        group.Add(new(b.Position, tint, b.Uv));
        group.Add(new(c.Position, tint, c.Uv));
        group.Add(new(d.Position, tint, d.Uv));
    }

    /// <summary>Ship lightmap applied per corner. Draw doubles it to match vanilla's 2× modulate.</summary>
    internal ShipLighting? Lighting { get; set; }

    private bool LightingActive => Lighting?.Active == true;

    private Color Lit(Color tint, Vector3 corner)
    {
        if (!LightingActive) { return tint; }
        Vector3 light = Lighting!.Sample(new Vector2(corner.X, corner.Y));
        return new Color(tint.ToVector3() * light) { A = tint.A };
    }

    internal void Draw(GraphicsDevice graphics, AlphaTestEffect effect)
    {
        effect.World = Matrix.Identity;
        effect.DiffuseColor = LightingActive ? new Vector3(2f) : Vector3.One;
        effect.VertexColorEnabled = true;
        graphics.BlendState = BlendState.Opaque;
        graphics.DepthStencilState = DepthStencilState.Default;
        graphics.SamplerStates[0] = SamplerState.LinearClamp;
        try { Submit(graphics, effect); }
        finally { effect.VertexColorEnabled = false; }
    }

    /// <summary>
    /// Draws faint overlay quads with <paramref name="blend"/>: tested against the depth already drawn but not
    /// writing it, and with the alpha test opened up so nearly transparent glow is kept.
    /// </summary>
    internal void DrawGlow(GraphicsDevice graphics, AlphaTestEffect effect, BlendState blend)
    {
        CompareFunction function = effect.AlphaFunction;
        int reference = effect.ReferenceAlpha;
        effect.World = Matrix.Identity;
        effect.DiffuseColor = Vector3.One;
        effect.VertexColorEnabled = true;
        effect.AlphaFunction = CompareFunction.Greater;
        effect.ReferenceAlpha = 0;
        graphics.BlendState = blend;
        graphics.DepthStencilState = DepthStencilState.DepthRead;
        graphics.SamplerStates[0] = SamplerState.LinearClamp;
        RasterizerState rasterizer = graphics.RasterizerState;
        graphics.RasterizerState = RasterizerState.CullNone;
        try { Submit(graphics, effect); }
        finally
        {
            graphics.RasterizerState = rasterizer;
            effect.VertexColorEnabled = false;
            effect.AlphaFunction = function;
            effect.ReferenceAlpha = reference;
            graphics.BlendState = BlendState.Opaque;
            graphics.DepthStencilState = DepthStencilState.Default;
        }
    }

    private void Submit(GraphicsDevice graphics, AlphaTestEffect effect)
    {
        const int maxVerticesPerUpload = 16384;
        {
            foreach ((Texture2D texture, List<VertexPositionColorTexture> group) in groups)
            {
                if (group.Count == 0 || texture.IsDisposed) { continue; }
                effect.Texture = texture;
                for (int offset = 0; offset < group.Count;)
                {
                    int count = Math.Min(group.Count - offset, maxVerticesPerUpload);
                    EnsureCapacity(graphics, count);
                    group.CopyTo(offset, staging, 0, count);
                    vertices!.SetData(staging, 0, count, SetDataOptions.Discard);
                    graphics.SetVertexBuffer(vertices);
                    graphics.Indices = indices;
                    foreach (EffectPass pass in effect.CurrentTechnique.Passes)
                    {
                        pass.Apply();
                        graphics.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, count / 2);
                    }
                    offset += count;
                }
            }
        }
    }

    private void EnsureCapacity(GraphicsDevice graphics, int count)
    {
        if (count <= staging.Length && vertices is not null && indices is not null) { return; }
        int capacity = 256;
        while (capacity < count) { capacity *= 2; }
        vertices?.Dispose();
        indices?.Dispose();
        vertices = null;
        indices = null;
        staging = new VertexPositionColorTexture[capacity];
        vertices = new DynamicVertexBuffer(graphics, typeof(VertexPositionColorTexture), capacity, BufferUsage.WriteOnly);
        var data = new short[capacity / 4 * 6];
        for (int v = 0, i = 0; v < capacity; v += 4, i += 6)
        {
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

    public void Dispose()
    {
        vertices?.Dispose();
        indices?.Dispose();
        groups.Clear();
    }
}
