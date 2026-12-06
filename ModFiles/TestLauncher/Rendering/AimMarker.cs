using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// The optional aim-point marker (<see cref="RenderSettings.AimMarker"/>): a small sphere, or a soft glowing dot,
/// where the interaction ray last stopped (an item, a character or a wall), so the player sees what the crosshair is
/// really touching. Drawn only in the local player's own view; nothing about it reaches the game or other players.
/// </summary>
/// <summary>What the aim marker is on (mirrors the gameplay adapter's classification).</summary>
internal enum AimTarget { Surface, Item, Ladder, Character, Denied }

internal sealed class AimMarker : IDisposable
{
    /// <summary>How fast the eased distance closes on the sampled one (per second); about 0.1 s to settle.</summary>
    private const float Ease = 30f;
    /// <summary>How fast the colour blends to a new target kind (per second).</summary>
    private const float ColourEase = 18f;
    private float? shownDistance;
    private Vector3 shownColour;

    private const int Rings = 8, Segments = 14;
    private readonly BasicEffect solid, glow;
    private readonly Texture2D disc;
    private readonly VertexPositionColor[] sphere;
    private readonly short[] sphereIndices;
    private readonly VertexPositionColorTexture[] quad = new VertexPositionColorTexture[4];
    private static readonly short[] QuadIndices = [0, 1, 2, 0, 2, 3];

    internal AimMarker(GraphicsDevice graphics)
    {
        solid = new BasicEffect(graphics) { VertexColorEnabled = true, LightingEnabled = false, TextureEnabled = false };
        const int size = 64;
        var pixels = new Color[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = (x + 0.5f) / size * 2f - 1f, dy = (y + 0.5f) / size * 2f - 1f;
            float edge = Math.Clamp(1f - MathF.Sqrt(dx * dx + dy * dy), 0f, 1f);
            // A bright core fading out: reads as a small light rather than a flat disc.
            float alpha = edge * edge * (3f - 2f * edge);
            pixels[x + y * size] = new Color(alpha, alpha, alpha, alpha);
        }
        disc = new Texture2D(graphics, size, size);
        disc.SetData(pixels);
        glow = new BasicEffect(graphics) { VertexColorEnabled = true, TextureEnabled = true, Texture = disc, LightingEnabled = false };

        // Unit sphere; each vertex is shaded a little by height so the solid marker reads as round without lighting.
        sphere = new VertexPositionColor[(Rings + 1) * (Segments + 1)];
        for (int r = 0; r <= Rings; r++)
        {
            float phi = MathF.PI * r / Rings;
            for (int s = 0; s <= Segments; s++)
            {
                float theta = MathF.Tau * s / Segments;
                float shade = 0.6f + 0.4f * (MathF.Cos(phi) + 1f) / 2f;
                sphere[r * (Segments + 1) + s] = new VertexPositionColor(
                    new Vector3(MathF.Sin(phi) * MathF.Cos(theta), MathF.Cos(phi), MathF.Sin(phi) * MathF.Sin(theta)),
                    new Color(new Vector3(shade)));
            }
        }
        var indices = new List<short>();
        for (int r = 0; r < Rings; r++)
        {
            for (int s = 0; s < Segments; s++)
            {
                short a = (short)(r * (Segments + 1) + s), b = (short)(a + Segments + 1);
                indices.AddRange([a, b, (short)(a + 1), (short)(a + 1), b, (short)(b + 1)]);
            }
        }
        sphereIndices = indices.ToArray();
    }

    /// <summary>
    /// The marker's colour: per kind of target when <see cref="RenderSettings.AimMarkerTargetColours"/> is on (full
    /// saturation, so they stay distinct), otherwise and on plain surfaces the marker hue and saturation.
    /// </summary>
    private static Vector3 Colour(AimTarget target)
    {
        if (RenderSettings.AimMarkerTargetColours && target != AimTarget.Surface)
        {
            return Hue(target switch
            {
                AimTarget.Item => RenderSettings.AimMarkerItemHue,
                AimTarget.Ladder => RenderSettings.AimMarkerLadderHue,
                AimTarget.Character => RenderSettings.AimMarkerCharacterHue,
                _ => RenderSettings.AimMarkerDeniedHue,
            }, 1f);
        }
        return Hue(RenderSettings.AimMarkerHue, RenderSettings.AimMarkerSaturation);
    }

    private static Vector3 Hue(float hue, float saturation)
    {
        float h = hue / 60f % 6f, s = saturation;
        float c = s, x = c * (1f - MathF.Abs(h % 2f - 1f)), m = 1f - c;
        Vector3 rgb = h switch
        {
            < 1f => new(c, x, 0f), < 2f => new(x, c, 0f), < 3f => new(0f, c, x),
            < 4f => new(0f, x, c), < 5f => new(x, 0f, c), _ => new(c, 0f, x),
        };
        return rgb + new Vector3(m);
    }

    /// <summary>The marker is not shown this frame: the next one appears at its hit without easing in.</summary>
    internal void Hide() => shownDistance = null;

    /// <summary>
    /// Draws the marker on the current camera ray (<paramref name="origin"/>, <paramref name="direction"/>), at the
    /// last sampled hit distance eased over time, so it stays under the crosshair and glides instead of jumping.
    /// </summary>
    internal void Draw(GraphicsDevice graphics, Matrix view, Matrix projection, Vector3 origin, Vector3 direction,
        float distance, AimTarget target, Vector3 eye, float elapsed)
    {
        float radius = RenderSettings.AimMarkerSize / 200f;
        float opacity = RenderSettings.AimMarkerOpacity;
        if (radius <= 0f || opacity <= 0f) { return; }
        Vector3 wanted = Colour(target);
        float step = Math.Clamp(elapsed, 0f, 0.1f);
        if (shownDistance is not float shown)
        {
            shownDistance = distance;
            shownColour = wanted;
        }
        else
        {
            shownDistance = MathHelper.Lerp(shown, distance, 1f - MathF.Exp(-Ease * step));
            shownColour = Vector3.Lerp(shownColour, wanted, 1f - MathF.Exp(-ColourEase * step));
        }
        Vector3 point = origin + direction * shownDistance.Value;
        Vector3 colour = shownColour;
        BlendState blend = graphics.BlendState;
        DepthStencilState depth = graphics.DepthStencilState;
        RasterizerState raster = graphics.RasterizerState;
        try
        {
            graphics.RasterizerState = RasterizerState.CullNone;
            if (RenderSettings.AimMarkerGlow)
            {
                // A soft dot facing the eye, nudged toward it so the surface it sits on doesn't cut it in half.
                // Additive and always on top: a light only this player sees.
                Matrix inverse = Matrix.Invert(view);
                Vector3 right = inverse.Right, up = inverse.Up;
                Vector3 toEye = eye - point;
                Vector3 centre = toEye.LengthSquared() > 0.0001f ? point + Vector3.Normalize(toEye) * radius : point;
                float size = radius * 2.5f;
                var tint = new Color(colour * opacity);
                quad[0] = new VertexPositionColorTexture(centre + (-right - up) * size, tint, new Vector2(0f, 1f));
                quad[1] = new VertexPositionColorTexture(centre + (-right + up) * size, tint, new Vector2(0f, 0f));
                quad[2] = new VertexPositionColorTexture(centre + (right + up) * size, tint, new Vector2(1f, 0f));
                quad[3] = new VertexPositionColorTexture(centre + (right - up) * size, tint, new Vector2(1f, 1f));
                graphics.BlendState = BlendState.Additive;
                graphics.DepthStencilState = DepthStencilState.None;
                glow.World = Matrix.Identity;
                glow.View = view;
                glow.Projection = projection;
                glow.CurrentTechnique.Passes[0].Apply();
                graphics.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, quad, 0, 4, QuadIndices, 0, 2);
            }
            else
            {
                // A sphere in the scene: depth tested, so it shows how far into a surface the ray reached.
                graphics.BlendState = opacity >= 0.999f ? BlendState.Opaque : BlendState.NonPremultiplied;
                graphics.DepthStencilState = opacity >= 0.999f ? DepthStencilState.Default : DepthStencilState.DepthRead;
                solid.World = Matrix.CreateScale(radius) * Matrix.CreateTranslation(point);
                solid.View = view;
                solid.Projection = projection;
                solid.DiffuseColor = colour;
                solid.Alpha = opacity;
                solid.CurrentTechnique.Passes[0].Apply();
                graphics.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, sphere, 0, sphere.Length, sphereIndices, 0, sphereIndices.Length / 3);
            }
        }
        finally
        {
            graphics.BlendState = blend;
            graphics.DepthStencilState = depth;
            graphics.RasterizerState = raster;
        }
    }

    public void Dispose()
    {
        solid.Dispose();
        glow.Dispose();
        disc.Dispose();
    }
}
