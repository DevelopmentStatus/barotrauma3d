using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Drifting specks suspended in open water around the diver. They sit in a box that wraps around the eye and
/// are anchored to the level, so they stream past as the diver or the submarine moves. Carried lamps make the
/// specks in their beam glint.
/// </summary>
internal sealed class MarineSnow : IDisposable
{
    private const int Count = 700;
    private const float Box = 14f;
    private const float Half = Box / 2f;
    private readonly Vector3[] seeds = new Vector3[Count];
    private readonly float[] sizes = new float[Count];
    private readonly float[] phases = new float[Count];
    private readonly VertexPositionColorTexture[] vertices = new VertexPositionColorTexture[Count * 6];
    private readonly BasicEffect effect;
    private readonly DynamicVertexBuffer buffer;
    /// <summary>A soft white disc, so specks read as round motes instead of squares.</summary>
    private readonly Texture2D disc;
    private const float Sink = 0.02f;
    private Vector3 drift;
    private float? lastTime;
    private int drawn;

    internal MarineSnow(GraphicsDevice graphics)
    {
        var random = new Random(7193);
        for (int i = 0; i < Count; i++)
        {
            seeds[i] = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * Box;
            // Half-widths of about 6–22 mm: real marine snow is millimetres to a centimetre or two.
            sizes[i] = 0.006f + random.NextSingle() * random.NextSingle() * 0.016f;
            phases[i] = random.NextSingle() * MathHelper.TwoPi;
        }
        const int size = 16;
        var pixels = new Color[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = (x + 0.5f) / size * 2f - 1f, dy = (y + 0.5f) / size * 2f - 1f;
            float edge = Math.Clamp(1f - MathF.Sqrt(dx * dx + dy * dy), 0f, 1f);
            pixels[x + y * size] = new Color(1f, 1f, 1f, edge * edge * (3f - 2f * edge));
        }
        disc = new Texture2D(graphics, size, size);
        disc.SetData(pixels);
        effect = new BasicEffect(graphics) { VertexColorEnabled = true, TextureEnabled = true, Texture = disc, World = Matrix.Identity };
        buffer = new DynamicVertexBuffer(graphics, typeof(VertexPositionColorTexture), vertices.Length, BufferUsage.WriteOnly);
    }

    internal bool Enabled { get; set; } = true;

    /// <summary>Water current in metres per second, level space (Y up, Z along the depth axis).</summary>
    internal Vector3 Current { get; set; }

    internal string Describe() => Enabled
        ? FormattableString.Invariant($"Marine snow on: {drawn} of {Count} specks last frame, current ({Current.X:F2}, {Current.Y:F2}) m/s plus {Sink:F2} m/s sinking.")
        : "Marine snow off.";

    /// <param name="shipOrigin">The submarine's level position; specks are anchored to the level.</param>
    /// <param name="excluded">Submarine-local points where no speck is drawn (inside the hulls).</param>
    internal void Draw(GraphicsDevice graphics, Matrix view, Matrix projection, Vector2 shipOrigin, float time,
        IReadOnlyList<ItemLights.Light> lamps, Func<Vector3, bool> excluded)
    {
        drawn = 0;
        if (!Enabled) { return; }
        Matrix inverse = Matrix.Invert(view);
        Vector3 eye = inverse.Translation, right = inverse.Right, up = inverse.Up;
        Vector3 anchor = new(shipOrigin, 0f);
        Vector3 eyeLevel = eye + anchor;
        // The specks ride the level's current, sink slowly, and meander a little.
        float step = lastTime is float previous ? Math.Clamp(time - previous, 0f, 0.1f) : 0f;
        lastTime = time;
        Vector3 wander = new(MathF.Sin(time * 0.11f) * 0.015f, 0f, MathF.Cos(time * 0.07f) * 0.015f);
        drift += (Current + new Vector3(0f, -Sink, 0f) + wander) * step;
        // Keep the accumulated drift small; the box wraps every Box metres anyway.
        drift = new Vector3(Mod(drift.X), Mod(drift.Y), Mod(drift.Z));
        int v = 0;
        for (int i = 0; i < Count; i++)
        {
            float sway = MathF.Sin(time * 0.6f + phases[i]) * 0.12f;
            Vector3 level = seeds[i] + drift + new Vector3(sway, 0f, sway * 0.6f);
            // Wrap into the box centred on the eye.
            Vector3 offset = Wrap(level - eyeLevel);
            Vector3 local = eye + offset;
            float distance = offset.Length();
            // Specks right at the lens would fill the screen; they fade in from 0.4 m.
            float fade = Math.Clamp((Half - distance) / 2.5f, 0f, 1f) * Math.Clamp((distance - 0.4f) / 0.8f, 0f, 1f);
            if (fade <= 0f || excluded(local)) { continue; }

            float glow = 0.11f;
            foreach (ItemLights.Light lamp in lamps.Each())
            {
                Vector3 toLight = lamp.Position - local;
                float d = toLight.Length();
                float falloff = ItemLights.Falloff(lamp, d);
                if (falloff <= 0f) { continue; }
                float cone = 1f;
                if (lamp.Spot)
                {
                    float facing = d > 1e-4f ? Vector3.Dot(-toLight / d, lamp.Direction) : 1f;
                    cone = ItemLights.Cone(lamp, facing);
                }
                glow += falloff * cone * 0.5f * (lamp.Colour.X + lamp.Colour.Y + lamp.Colour.Z) / 3f;
            }
            // Distant specks dissolve into the haze before the box edge.
            glow *= fade * MathF.Exp(-distance * 0.12f);
            Color colour = new(new Vector3(0.62f, 0.74f, 0.72f) * MathF.Min(glow, 1.2f));
            float size = sizes[i];
            Vector3 a = local + (-right - up) * size, b = local + (right - up) * size;
            Vector3 c = local + (right + up) * size, e = local + (-right + up) * size;
            vertices[v++] = new(a, colour, new Vector2(0f, 1f)); vertices[v++] = new(b, colour, new Vector2(1f, 1f));
            vertices[v++] = new(c, colour, new Vector2(1f, 0f));
            vertices[v++] = new(a, colour, new Vector2(0f, 1f)); vertices[v++] = new(c, colour, new Vector2(1f, 0f));
            vertices[v++] = new(e, colour, new Vector2(0f, 0f));
            drawn++;
        }
        if (v == 0) { return; }

        // A private buffer: the game's immediate-mode draws reuse the shared user buffers.
        buffer.SetData(vertices, 0, v, SetDataOptions.Discard);
        graphics.BlendState = BlendState.Additive;
        graphics.DepthStencilState = DepthStencilState.DepthRead;
        SamplerState sampler = graphics.SamplerStates[0];
        graphics.SamplerStates[0] = SamplerState.LinearClamp;
        effect.View = view;
        effect.Projection = projection;
        graphics.SetVertexBuffer(buffer);
        foreach (EffectPass pass in effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            graphics.DrawPrimitives(PrimitiveType.TriangleList, 0, v / 3);
        }
        graphics.SetVertexBuffer(null);
        graphics.SamplerStates[0] = sampler;
        graphics.BlendState = BlendState.Opaque;
        graphics.DepthStencilState = DepthStencilState.Default;

        static Vector3 Wrap(Vector3 p) => new(Mod(p.X), Mod(p.Y), Mod(p.Z));
    }

    private static float Mod(float value) => value - Box * MathF.Floor((value + Half) / Box);

    public void Dispose()
    {
        buffer.Dispose();
        effect.Dispose();
        disc.Dispose();
    }
}
