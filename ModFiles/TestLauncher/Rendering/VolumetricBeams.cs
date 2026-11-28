using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Visible light beams: each spot light (flashlights, suit lamps, scooters, turret searchlights) scatters off the water
/// or air it crosses. One shader for all of them; they differ by colour, range and cone, and the medium decides how
/// much they show.
/// <list type="number">
/// <item>Before the scene target is bound, a half-resolution radial depth view of the camera is drawn with the shadow
/// atlas's own depth shaders: the hull, ladders, door panels, props and characters. It is where each view ray stops.</item>
/// <item>Each beam draws the back faces of a convex cone around its light into a half-resolution target. The pixel
/// shader marches the view ray from where it enters the cone to where it leaves it or hits the scene, with the
/// light's cube shadow from the shadow atlas (when the light casts), so a character or a bunk cuts a dark shaft, and
/// the hull's walls, floors, ceilings and closed doors from <see cref="BeamHullOcclusion"/> (always, for every light).</item>
/// <item><see cref="Composite"/> adds the result over the scene after the water, before particles.</item>
/// </list>
/// Feature level 9_3 has no depth textures and allows 512 instruction slots per pixel shader, hence the packed depth
/// view and the march split into passes of four steps.
/// </summary>
internal sealed class VolumetricBeams : IDisposable
{
    /// <summary>Most beams and glows drawn at once, nearest the viewer first.</summary>
    internal const int MaxBeams = 10;

    private const int Segments = 20;

    /// <summary>
    /// Edge of the visible beam. Every vanilla spot light (flashlight, scooter, diving suit, turret searchlight) draws
    /// the same cone texture, Content/Lights/lightcone.png (divinghelmetlight.png has the same profile): full brightness
    /// on its axis, half at 14 degrees, faded out by 30. The shader reproduces that falloff.
    /// </summary>
    private static readonly float EdgeAngle = MathHelper.ToRadians(30f);

    /// <summary>A cone light's range is already its whole reach (<see cref="ItemLights.ConeReach"/>); a little margin.</summary>
    private const float Tail = 1.02f;

    /// <summary>How far behind its light the cone mesh starts, so a camera at the lens is still inside it.</summary>
    private const float ApexBack = 0.15f;

    private RenderTarget2D? depthView, beams;
    private Texture2D? noise, blank;
    private VolumetricBeamEffect? effect;
    private ShadowCasterEffect? casterEffect;
    private readonly BeamHullOcclusion hull = new();
    private readonly VertexPosition[] cone = new VertexPosition[Segments + 2];
    private static readonly short[] ConeIndices = BuildIndices();
    private readonly VertexPosition[] box = new VertexPosition[8];
    private static readonly short[] BoxIndices = BuildBoxIndices();
    private readonly List<(ItemLights.Light Light, float Distance, bool Water)> candidates = [];
    private readonly List<ItemLights.Light> drawn = [];
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private double milliseconds;
    private bool hasBeams;

    internal string? Failure { get; private set; }

    internal static readonly RasterizerState BackFaces = new() { Name = "Barotrauma3D.BeamBackFaces", CullMode = CullMode.CullClockwiseFace };

    /// <summary>
    /// Picks this frame's beams and renders them into the half-resolution target. Call before the scene target is
    /// bound; <see cref="Composite"/> then adds them over it. False when nothing was drawn.
    /// </summary>
    /// <param name="inWater">Whether a point sits in water (the open sea or below a flooded room's surface).</param>
    internal bool Render(GraphicsDevice graphics, ShipInterior scene, ShipLighting lighting, IEnumerable<ItemLights.Light> lights,
        Matrix view, Matrix projection, Vector3 eye, int width, int height, float depthRange, Func<Vector3, bool> inWater,
        (bool On, float Start, float End) fog)
    {
        hasBeams = false;
        drawn.Clear();
        if (Failure is not null || !RenderSettings.VolumetricBeams) { return false; }
        long start = Stopwatch.GetTimestamp();
        candidates.Clear();
        foreach (ItemLights.Light light in lights)
        {
            if (light.Range < 0.5f || light.Colour.LengthSquared() < 1e-4f) { continue; }
            float distance = Vector3.Distance(light.Position, eye);
            if (distance > Reach + light.Range) { continue; }
            // Spots show a beam in air or water. A point light only shows in water, like vanilla's lit water background:
            // a lamp in a dry room lights the walls, not the air.
            bool water = inWater(light.Position);
            if (!light.Spot && !water) { continue; }
            candidates.Add((light, distance, water));
        }
        if (candidates.Count == 0) { return false; }
        candidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));

        RenderTargetBinding[] targets = graphics.GetRenderTargets();
        Viewport viewport = graphics.Viewport;
        BlendState blend = graphics.BlendState;
        DepthStencilState depth = graphics.DepthStencilState;
        RasterizerState rasterizer = graphics.RasterizerState;
        try
        {
            Prepare(graphics, Math.Max(1, width / 2), Math.Max(1, height / 2));
            hull.Begin(graphics, scene);
            RenderDepth(graphics, scene, lighting, view, projection, eye, depthRange);

            graphics.SetRenderTarget(beams);
            graphics.Clear(Color.Transparent);
            graphics.BlendState = ItemLightEffect.Additive;
            graphics.DepthStencilState = DepthStencilState.None;
            graphics.RasterizerState = BackFaces;
            graphics.SamplerStates[0] = SamplerState.PointClamp;
            graphics.SamplerStates[1] = SamplerState.PointClamp;
            graphics.SamplerStates[2] = SamplerState.LinearWrap;
            graphics.SamplerStates[3] = SamplerState.PointClamp;

            float strength = RenderSettings.VolumetricBeamStrength;
            // Water scatters nearly evenly (low anisotropy), so a diver's own lamp still lights the water ahead of them
            // as it does in 2D. Air scatters little, mostly forward.
            var waterMedium = new Vector4(RenderSettings.VolumetricWaterDensity, 0.35f, 0.15f, RenderSettings.VolumetricBeamNoise);
            var airMedium = new Vector4(RenderSettings.VolumetricAirDensity, 0.3f, 0.25f, RenderSettings.VolumetricBeamNoise);
            effect!.SetFrame(view * projection, eye, (float)clock.Elapsed.TotalSeconds, waterMedium,
                new Vector4(1f / depthRange, 0f, 0.35f, 1f), fog, depthView!, noise!, hull.Texture ?? blank!);
            int steps = Math.Clamp(RenderSettings.VolumetricBeamSteps, VolumetricBeamEffect.StepsPerPass, 30);
            int passes = (steps + VolumetricBeamEffect.StepsPerPass - 1) / VolumetricBeamEffect.StepsPerPass;
            steps = passes * VolumetricBeamEffect.StepsPerPass;
            for (int i = 0; i < candidates.Count && drawn.Count < MaxBeams; i++)
            {
                (ItemLights.Light light, _, bool water) = candidates[i];
                (Texture2D? map, Vector4 parameters) = lighting.ShadowFor(light);
                effect.SetMedium(water ? waterMedium : airMedium);
                // The cone mesh reaches Range × Tail past the light (plus the apex margin behind it); a glow its range.
                Vector4 hullRow = hull.Row(drawn.Count + 1, light, light.Spot ? light.Range * Tail + ApexBack : light.Range * 1.02f);
                effect.SetLight(light, light.Colour * strength, MathF.Cos(EdgeAngle), 1f / EdgeAngle, map, parameters, blank!, hullRow);
                VertexPosition[] mesh = light.Spot ? BuildCone(light, EdgeAngle) : BuildBox(light);
                short[] indices = light.Spot ? ConeIndices : BoxIndices;
                // A point light's glow is integrated exactly in one pass; only the cone march is split into passes.
                for (int pass = 0; pass < (light.Spot ? passes : 1); pass++)
                {
                    effect.Apply(pass * VolumetricBeamEffect.StepsPerPass, steps, point: !light.Spot);
                    graphics.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, mesh, 0, mesh.Length, indices, 0, indices.Length / 3);
                }
                drawn.Add(light);
            }
            hasBeams = drawn.Count > 0;
        }
        catch (Exception error)
        {
            // Optional: the scene draws without beams.
            Failure = error.GetBaseException().Message;
            TestLog.Write($"Volumetric beams disabled after an error. {error}");
        }
        finally
        {
            graphics.SetRenderTargets(targets);
            graphics.Viewport = viewport;
            graphics.BlendState = blend;
            graphics.DepthStencilState = depth;
            graphics.RasterizerState = rasterizer;
            graphics.Textures[0] = graphics.Textures[1] = graphics.Textures[2] = graphics.Textures[3] = null;
        }
        milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return hasBeams;
    }

    /// <summary>Adds this frame's beams over the bound scene target.</summary>
    internal void Composite(GraphicsDevice graphics, SpriteBatch batch)
    {
        if (!hasBeams || beams is null) { return; }
        Viewport viewport = graphics.Viewport;
        BlendState blend = graphics.BlendState;
        DepthStencilState depth = graphics.DepthStencilState;
        RasterizerState rasterizer = graphics.RasterizerState;
        SamplerState sampler = graphics.SamplerStates[0];
        try
        {
            // One + One: the beam target's alpha stays 0 (its passes leave alpha alone), so BlendState.Additive, which
            // weights the source by its alpha, would add nothing.
            batch.Begin(SpriteSortMode.Immediate, ItemLightEffect.Additive, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
            batch.Draw(beams, new Rectangle(0, 0, viewport.Width, viewport.Height), Color.White);
            batch.End();
        }
        finally
        {
            graphics.BlendState = blend;
            graphics.DepthStencilState = depth;
            graphics.RasterizerState = rasterizer;
            graphics.SamplerStates[0] = sampler;
        }
    }

    private void RenderDepth(GraphicsDevice graphics, ShipInterior scene, ShipLighting lighting, Matrix view, Matrix projection,
        Vector3 eye, float range)
    {
        graphics.Textures[1] = null;
        graphics.Textures[4] = null;
        graphics.SetRenderTarget(depthView);
        graphics.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Color.White, 1f, 0);
        graphics.BlendState = BlendState.Opaque;
        graphics.DepthStencilState = DepthStencilState.Default;
        graphics.RasterizerState = RasterizerState.CullNone;
        scene.PrepareDamage(graphics);
        // The eye as a light: the same radial depth the shadow atlas writes, from the camera through its own projection.
        var viewer = new ItemLights.Light(eye, Vector3.UnitZ, Vector3.One, range, false, "view");
        scene.DrawShadowFace(graphics, viewer, view, projection);
        IReadOnlyList<IShadowCaster> casters = lighting.ViewCasters;
        if (casters.Count == 0) { return; }
        casterEffect ??= new ShadowCasterEffect(graphics);
        Matrix viewProjection = view * projection;
        var frustum = new BoundingFrustum(viewProjection);
        foreach (IShadowCaster caster in casters)
        {
            if (!caster.BeginShadowLight(graphics, viewer)) { continue; }
            casterEffect.SetFace(viewProjection, eye, 1f / range);
            graphics.SamplerStates[0] = SamplerState.LinearClamp;
            caster.DrawShadowFace(graphics, casterEffect, frustum);
        }
        graphics.SetVertexBuffer(null);
        graphics.Indices = null;
    }

    private void Prepare(GraphicsDevice graphics, int width, int height)
    {
        if (depthView is null || depthView.Width != width || depthView.Height != height || !ReferenceEquals(depthView.GraphicsDevice, graphics))
        {
            depthView?.Dispose();
            beams?.Dispose();
            depthView = new RenderTarget2D(graphics, width, height, false, SurfaceFormat.Color, DepthFormat.Depth24);
            beams = new RenderTarget2D(graphics, width, height, false, SurfaceFormat.Color, DepthFormat.None);
        }
        effect ??= new VolumetricBeamEffect(graphics);
        noise ??= NoiseTexture(graphics);
        if (blank is null)
        {
            blank = new Texture2D(graphics, 1, 1);
            blank.SetData([Color.White]);
        }
    }

    /// <summary>
    /// A cone around the light, from just behind it to past its range: a ring of <see cref="Segments"/> and a flat
    /// cap. Outward faces wind clockwise; the beam pass draws the inward (back) faces, once per covered pixel.
    /// </summary>
    /// <summary>Lights farther than this past their own range (metres) from the viewer draw no beam or glow.</summary>
    private const float Reach = 40f;

    /// <summary>A box around a point light's sphere of light; its back faces cover every pixel the sphere does.</summary>
    private VertexPosition[] BuildBox(in ItemLights.Light light)
    {
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f);
            box[i] = new VertexPosition(light.Position + corner * light.Range * 1.02f);
        }
        return box;
    }

    /// <summary>Twelve triangles wound like the cone's: clockwise seen from outside.</summary>
    private static short[] BuildBoxIndices()
    {
        var indices = new List<short>();
        static Vector3 P(int c) => new((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1);
        // Each face: the axis it faces along and its sign; corners by bit (x 1, y 2, z 4).
        for (int axis = 0; axis < 3; axis++)
        for (int sign = 0; sign < 2; sign++)
        {
            int bit = 1 << axis, u = 1 << ((axis + 1) % 3), v = 1 << ((axis + 2) % 3);
            int b = sign == 1 ? bit : 0;
            short c0 = (short)b, c1 = (short)(b | u), c2 = (short)(b | u | v), c3 = (short)(b | v);
            Vector3 outward = P(c0) + P(c2);
            // Clockwise from outside: the right-hand normal points inward.
            bool flip = Vector3.Dot(Vector3.Cross(P(c1) - P(c0), P(c2) - P(c0)), outward) > 0;
            if (flip) { indices.AddRange([c0, c2, c1, c0, c3, c2]); }
            else { indices.AddRange([c0, c1, c2, c0, c2, c3]); }
        }
        return [.. indices];
    }

    private VertexPosition[] BuildCone(in ItemLights.Light light, float edge)
    {
        Vector3 axis = Vector3.Normalize(light.Direction);
        Vector3 side = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        Vector3 up = Vector3.Cross(side, axis);
        float angle = edge + MathHelper.ToRadians(2f);
        float length = light.Range * Tail + ApexBack;
        // The polygon's edges must enclose the circle: push the ring out by 1 / cos(half a segment).
        float radius = length * MathF.Tan(angle) / MathF.Cos(MathF.PI / Segments);
        Vector3 apex = light.Position - axis * ApexBack;
        Vector3 centre = apex + axis * length;
        cone[0] = new VertexPosition(apex);
        cone[1] = new VertexPosition(centre);
        for (int i = 0; i < Segments; i++)
        {
            float a = MathF.Tau * i / Segments;
            cone[2 + i] = new VertexPosition(centre + (side * MathF.Cos(a) + up * MathF.Sin(a)) * radius);
        }
        return cone;
    }

    private static short[] BuildIndices()
    {
        var indices = new short[Segments * 6];
        int at = 0;
        for (int i = 0; i < Segments; i++)
        {
            short a = (short)(2 + i), b = (short)(2 + (i + 1) % Segments);
            // Side, then cap.
            indices[at++] = 0; indices[at++] = b; indices[at++] = a;
            indices[at++] = 1; indices[at++] = a; indices[at++] = b;
        }
        return indices;
    }

    /// <summary>A tiling 64×64 value noise of two octaves for the drifting density of the medium.</summary>
    private static Texture2D NoiseTexture(GraphicsDevice graphics)
    {
        const int size = 64;
        var random = new Random(7331);
        float[] Lattice(int cells)
        {
            var values = new float[cells * cells];
            for (int i = 0; i < values.Length; i++) { values[i] = (float)random.NextDouble(); }
            return values;
        }
        float[] coarse = Lattice(8), fine = Lattice(16);
        float Sample(float[] values, int cells, float x, float y)
        {
            float fx = x * cells / size, fy = y * cells / size;
            int x0 = (int)fx, y0 = (int)fy;
            float tx = fx - x0, ty = fy - y0;
            tx = tx * tx * (3 - 2 * tx);
            ty = ty * ty * (3 - 2 * ty);
            float V(int cx, int cy) => values[(cy % cells) * cells + cx % cells];
            return MathHelper.Lerp(MathHelper.Lerp(V(x0, y0), V(x0 + 1, y0), tx), MathHelper.Lerp(V(x0, y0 + 1), V(x0 + 1, y0 + 1), tx), ty);
        }
        var pixels = new Color[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float v = Sample(coarse, 8, x, y) * 0.65f + Sample(fine, 16, x, y) * 0.35f;
            byte b = (byte)Math.Clamp((int)(v * 255f), 0, 255);
            pixels[y * size + x] = new Color(b, b, b, (byte)255);
        }
        var texture = new Texture2D(graphics, size, size);
        texture.SetData(pixels);
        return texture;
    }

    internal string Describe() => Failure is not null ? $"Volumetric beams disabled after an error: {Failure}."
        : !RenderSettings.VolumetricBeams ? "Volumetric beams off."
        : FormattableString.Invariant($"Volumetric beams: {drawn.Count} drawn of {candidates.Count} candidates ({drawn.Count(light => !light.Spot)} point glows in water), {RenderSettings.VolumetricBeamSteps} steps, half resolution {depthView?.Width ?? 0}×{depthView?.Height ?? 0}, {milliseconds:F2} ms CPU, {hull.Describe()}") +
          (drawn.Count == 0 ? "." : ": " + string.Join("; ", drawn.Select(light => FormattableString.Invariant(
              $"{light.Label} range {light.Range:F1} m"))) + ".");

    public void Dispose()
    {
        depthView?.Dispose();
        beams?.Dispose();
        noise?.Dispose();
        blank?.Dispose();
        effect?.Dispose();
        casterEffect?.Dispose();
        hull.Dispose();
        depthView = beams = null;
        noise = blank = null;
        effect = null;
        casterEffect = null;
    }
}
