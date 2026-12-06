using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// The level's stock water particles (<c>GenerationParams.WaterParticles</c>) as volumetric layers in the open
/// water. Stock draws that texture over the 2D background in four parallax layers that drift with the level's
/// current. Each biome's texture is its atmosphere: rising orange light shafts and murk in the Hydrothermal
/// Wastes, streaked specks on the Europan Ridge, green murk on the Aphotic Plateau.
///
/// Here the four layers are vertical planes at increasing depth behind the submarine, anchored to the level,
/// tiled at stock's scale and faded by the water's fog. Like stock's light map, they are lit: each plane is a
/// grid whose vertices take the unlit water light plus every lamp's range falloff and cone, measured in the
/// simulation plane as stock does, so each layer shows a beam's full cone. Rock in front hides them; they add
/// light, never darken.
/// </summary>
internal sealed class WaterParticleLayers : IDisposable
{
    /// <summary>Depth of each layer behind the simulation plane, in metres. Matches stock's four layers.</summary>
    private static readonly float[] Depths = [5f, 12f, 21f, 33f];
    /// <summary>Half-size of each plane, in metres: enough to fill the view out to the fog.</summary>
    private const float Reach = 55f;
    /// <summary>Grid cells along each side of a plane; about 1.7 m each, fine enough to follow a lamp's cone.</summary>
    private const int Cells = 64;
    private const int Side = Cells + 1;
    /// <summary>How brightly a lamp lights the murk, before <see cref="RenderSettings.WaterLampScatter"/>.</summary>
    private const float LampStrength = 1.6f;
    /// <summary>A lamp reaches this much further into the murk than its stock range, like stock's soft cone texture.</summary>
    private const float ReachScale = 1.3f;
    private readonly VertexPositionColorTexture[] vertices = new VertexPositionColorTexture[Depths.Length * Side * Side];
    /// <summary>The haze lamps light up: the biome's full haze minus the dark unlit haze, where a beam reaches.</summary>
    private readonly VertexPositionColor[] haze = new VertexPositionColor[Depths.Length * Side * Side];
    private readonly BasicEffect hazeEffect;
    /// <summary>Each of the four layers adds this share of the lit haze, so together they restore it about fully.</summary>
    private const float HazeShare = 0.3f;
    private readonly short[] indices = BuildIndices();
    private readonly BasicEffect effect;
    private Vector2 drift;
    private float? lastTime;
    private float lastLit;

    internal bool Enabled { get; set; } = true;

    internal WaterParticleLayers(GraphicsDevice graphics)
    {
        effect = new BasicEffect(graphics)
        {
            TextureEnabled = true, VertexColorEnabled = true, LightingEnabled = false, World = Matrix.Identity,
        };
        hazeEffect = new BasicEffect(graphics)
        {
            TextureEnabled = false, VertexColorEnabled = true, LightingEnabled = false, World = Matrix.Identity,
        };
    }

    internal string Describe()
    {
        BiomeLook look = BiomeLook.Current;
        return look.Particles is { } texture
            ? FormattableString.Invariant($"Water particle layers {(Enabled ? "on" : "off")}: {texture.Width}x{texture.Height} texture, scale {look.ParticleScale:F2}, biome strength {look.ParticleStrength:F2}, drift ({drift.X:F1}, {drift.Y:F1}) m, brightest lamp-lit vertex {lastLit:F2}. ") + RenderSettings.DescribeWater()
            : "This level has no water particle texture.";
    }

    /// <param name="shipOrigin">The submarine's level position, in metres; the layers are anchored to the level.</param>
    /// <param name="current">The level's water current in metres per second (stock's <c>WaterParticleVelocity</c>).</param>
    /// <param name="lamps">Lamps in submarine-local metres, as the exterior rock uses them.</param>
    internal void Draw(GraphicsDevice graphics, Matrix view, Matrix projection, Vector2 shipOrigin, Vector2 current,
        float time, float fogStart, float fogEnd, IReadOnlyList<ItemLights.Light> lamps)
    {
        BiomeLook look = BiomeLook.Current;
        float strength = look.ParticleStrength * RenderSettings.WaterLayerBrightness;
        if (!Enabled) { return; }
        Texture2D? texture = look.Particles is { IsDisposed: false } particles && strength > 0f ? particles : null;
        // What the dark unlit haze is missing from the biome's full haze; lamps give it back.
        Vector3 hazeLift = look.Haze.ToVector3() * MathF.Max(0f, 1f - RenderSettings.UnlitWaterLight) * HazeShare;
        float step = lastTime is float previous ? Math.Clamp(time - previous, 0f, 0.1f) : 0f;
        lastTime = time;
        // Stock scrolls the texture with the current; one texel is one display unit, 100 per metre.
        Vector2 tile = texture is null ? new Vector2(10.24f) : new Vector2(texture.Width, texture.Height) * look.ParticleScale / 100f;
        drift += current * step;
        drift = new Vector2(drift.X % (tile.X * 4f), drift.Y % (tile.Y * 4f));

        Vector3 eye = Matrix.Invert(view).Translation;
        Vector3 tint = look.ParticleColor.ToVector3() * strength;
        float scatter = RenderSettings.WaterLampScatter * LampStrength;
        float fogSpan = MathF.Max(fogEnd - fogStart, 0.01f);
        Vector2 centre = new(eye.X, eye.Y);
        int v = 0;
        lastLit = 0f;
        for (int i = 0; i < Depths.Length; i++)
        {
            // Like stock, nearer layers are larger and offset so the four never line up.
            float scale = 1f - i * 0.2f;
            Vector2 size = tile * scale;
            float z = -Depths[i];
            Vector2 offset = new Vector2(2.56f * i) - drift * scale;
            for (int y = 0; y < Side; y++)
            for (int x = 0; x < Side; x++)
            {
                var local = new Vector3(centre.X - Reach + 2f * Reach * x / Cells, centre.Y - Reach + 2f * Reach * y / Cells, z);
                // Fade with the same linear fog as the rest of the exterior, and fade in near the camera.
                float distance = Vector3.Distance(local, eye);
                float fog = 1f - Math.Clamp((distance - fogStart) / fogSpan, 0f, 1f);
                float near = Math.Clamp((distance - 1.5f) / 3f, 0f, 1f);
                // The unlit water's brightness, plus whatever the lamps add. Deeper layers catch a little less.
                Vector3 lamp = scatter > 0f ? Lit(local, lamps) * (scatter / (1f + Depths[i] * 0.02f)) : Vector3.Zero;
                // Only the unlit base dims with UnderwaterBrightness; lamps light the murk at full strength.
                Vector3 light = new Vector3(RenderSettings.UnlitWaterLight * RenderSettings.UnderwaterBrightness) + lamp;
                float beam = MathF.Min(1f, MathF.Max(lamp.X, MathF.Max(lamp.Y, lamp.Z)));
                haze[v] = new VertexPositionColor(local, new Color(hazeLift * (beam * fog * near)));
                lastLit = MathF.Max(lastLit, MathF.Max(light.X, MathF.Max(light.Y, light.Z)));
                // Texture coordinates from level position, so the layers stay put as the submarine moves.
                Vector2 level = new Vector2(local.X, local.Y) + shipOrigin - offset;
                // Stock's texture runs downward on screen; level Y runs up.
                var uv = new Vector2(level.X / size.X, -level.Y / size.Y);
                vertices[v++] = new VertexPositionColorTexture(local, new Color(tint * light * (fog * near)), uv);
            }
        }

        BlendState blend = graphics.BlendState;
        DepthStencilState depth = graphics.DepthStencilState;
        RasterizerState raster = graphics.RasterizerState;
        SamplerState sampler = graphics.SamplerStates[0];
        graphics.BlendState = BlendState.Additive;
        graphics.DepthStencilState = DepthStencilState.DepthRead;
        graphics.RasterizerState = RasterizerState.CullNone;
        graphics.SamplerStates[0] = SamplerState.LinearWrap;
        effect.Texture = texture;
        effect.View = view;
        effect.Projection = projection;
        hazeEffect.View = view;
        hazeEffect.Projection = projection;
        try
        {
            foreach (EffectPass pass in hazeEffect.CurrentTechnique.Passes)
            {
                pass.Apply();
                graphics.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, haze, 0, v, indices, 0, indices.Length / 3);
            }
            if (texture is not null)
            {
                foreach (EffectPass pass in effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    graphics.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, vertices, 0, v, indices, 0, indices.Length / 3);
                }
            }
        }
        finally
        {
            graphics.BlendState = blend;
            graphics.DepthStencilState = depth;
            graphics.RasterizerState = raster;
            graphics.SamplerStates[0] = sampler;
        }
    }

    /// <summary>
    /// Light the lamps put into the water at a point: range falloff and spot cone, measured in the simulation plane
    /// (X and Y only) the way stock's light map lights its 2D layers, so every layer shows the beam's whole cone.
    /// </summary>
    private static Vector3 Lit(Vector3 point, IReadOnlyList<ItemLights.Light> lamps)
    {
        Vector3 sum = Vector3.Zero;
        foreach (ItemLights.Light lamp in lamps.Each())
        {
            Vector3 toLight = new(lamp.Position.X - point.X, lamp.Position.Y - point.Y, 0f);
            float d = toLight.Length();
            float falloff = ItemLights.Falloff(lamp, d / ReachScale);
            if (falloff <= 0f) { continue; }
            float cone = 1f;
            if (lamp.Spot)
            {
                Vector3 aim = new(lamp.Direction.X, lamp.Direction.Y, 0f);
                aim = aim.LengthSquared() > 1e-6f ? Vector3.Normalize(aim) : Vector3.UnitX;
                float facing = d > 1e-4f ? Vector3.Dot(-toLight / d, aim) : 1f;
                cone = ItemLights.Cone(lamp, facing);
            }
            sum += lamp.Colour * (falloff * cone);
        }
        return sum;
    }

    private static short[] BuildIndices()
    {
        var result = new short[Depths.Length * Cells * Cells * 6];
        int n = 0;
        for (int layer = 0; layer < Depths.Length; layer++)
        {
            int start = layer * Side * Side;
            for (int y = 0; y < Cells; y++)
            for (int x = 0; x < Cells; x++)
            {
                short a = (short)(start + y * Side + x), b = (short)(a + 1), c = (short)(a + Side), d = (short)(c + 1);
                result[n++] = a; result[n++] = b; result[n++] = d;
                result[n++] = a; result[n++] = d; result[n++] = c;
            }
        }
        return result;
    }

    public void Dispose()
    {
        effect.Dispose();
        hazeEffect.Dispose();
    }
}
