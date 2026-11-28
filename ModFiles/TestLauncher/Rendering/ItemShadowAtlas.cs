using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Something besides the hull that blocks the 3D lights: props, characters. Drawn into every cube face of every
/// shadow-casting light with the shared <see cref="ShadowCasterEffect"/>, from what the previous frame queued (the
/// atlas renders before this frame's sprites and models are posed, so casters lag one frame).
/// </summary>
internal interface IShadowCaster
{
    /// <summary>Once per light, before its faces: pick (and upload) what can reach it. False when nothing does.</summary>
    bool BeginShadowLight(GraphicsDevice graphics, in ItemLights.Light light);

    /// <summary>One cube face; the effect already holds the face's view-projection and the light.</summary>
    void DrawShadowFace(GraphicsDevice graphics, ShadowCasterEffect effect, BoundingFrustum frustum);

    /// <summary>What it drew into the atlas this frame, for <c>:3d lighting</c>.</summary>
    string ShadowSummary { get; }
}

/// <summary>Six radial-depth views per light, packed into a single Reach-compatible colour target.</summary>
internal sealed class ItemShadowAtlas : IDisposable
{
    /// <summary>
    /// Lights that cast shadows at once (the ShadowLightCount setting), carried lights first, then lamps on screen and
    /// nearest. One row of six faces each. Faces are 256 px (a texel is about 2.7 cm at 3.5 m) up to 16 rows, a
    /// 1536×4096 atlas; more rows shrink the faces so the atlas stays within feature level 9_3's 4096 px.
    /// </summary>
    internal const int MinRows = 4, MaxRows = 32;
    private const int MaxTextureSize = 4096, MaxFaceSize = 256;
    internal int Rows { get; }
    private readonly int FaceSize;
    private static readonly Vector3[] Directions =
        [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ];
    private readonly RenderTarget2D atlas;
    private ShadowCasterEffect? casterEffect;
    private bool casterFailed;
    private readonly List<IShadowCaster> reaching = [];

    /// <summary>Why the prop and character casters are off, if the caster shader could not be built.</summary>
    internal string? CasterFailure { get; private set; }

    internal ItemShadowAtlas(GraphicsDevice graphics, int rows)
    {
        Rows = Math.Clamp(rows, MinRows, MaxRows);
        FaceSize = Math.Min(MaxFaceSize, MaxTextureSize / Rows / 8 * 8);
        atlas = new RenderTarget2D(graphics, Directions.Length * FaceSize, Rows * FaceSize, false,
            SurfaceFormat.Color, DepthFormat.Depth24);
    }

    internal int Face => FaceSize;

    internal Texture2D Texture => atlas;

    /// <param name="lightSize">The light's size in metres for soft, contact-hardening edges; 0 for hard edges.</param>
    internal Vector4 Parameters(int row, float lightSize = 0f) =>
        new((row + 0.5f) / Rows, 1f / Rows, 0.5f / FaceSize, lightSize);

    internal void Render(ShipInterior scene, IReadOnlyList<ItemLights.Light> lights, IReadOnlyList<IShadowCaster> casters)
    {
        GraphicsDevice graphics = atlas.GraphicsDevice;
        RenderTargetBinding[] targets = graphics.GetRenderTargets();
        Viewport viewport = graphics.Viewport;
        BlendState blend = graphics.BlendState;
        DepthStencilState depth = graphics.DepthStencilState;
        RasterizerState rasterizer = graphics.RasterizerState;
        try
        {
            // Remove the atlas from both receiver slots before using it as a target.
            graphics.Textures[1] = null;
            graphics.Textures[4] = null;
            graphics.SetRenderTarget(atlas);
            graphics.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Color.White, 1f, 0);
            graphics.BlendState = BlendState.Opaque;
            graphics.DepthStencilState = DepthStencilState.Default;
            graphics.RasterizerState = RasterizerState.CullNone;
            for (int row = 0; row < Math.Min(lights.Count, Rows); row++)
            {
                ItemLights.Light light = lights[row];
                Matrix projection = Matrix.CreatePerspectiveFieldOfView(MathHelper.PiOver2, 1f, 0.025f, light.Range);
                reaching.Clear();
                if (casters.Count > 0 && Casters(graphics) is not null)
                {
                    foreach (IShadowCaster caster in casters)
                    {
                        if (caster.BeginShadowLight(graphics, light)) { reaching.Add(caster); }
                    }
                }
                for (int face = 0; face < Directions.Length; face++)
                {
                    Vector3 direction = Directions[face];
                    // The far corner of a cube face is about 55 degrees from its forward axis.
                    if (light.Spot && Vector3.Dot(direction, light.Direction) < -0.05f) { continue; }
                    Vector3 up = face is 2 or 3 ? Vector3.UnitZ : Vector3.UnitY;
                    Matrix view = Matrix.CreateLookAt(light.Position, light.Position + direction, up);
                    graphics.Viewport = new Viewport(face * FaceSize, row * FaceSize, FaceSize, FaceSize);
                    scene.DrawShadowFace(graphics, light, view, projection);
                    if (reaching.Count == 0) { continue; }
                    Matrix viewProjection = view * projection;
                    var frustum = new BoundingFrustum(viewProjection);
                    casterEffect!.SetFace(viewProjection, light.Position, 1f / light.Range);
                    graphics.SamplerStates[0] = SamplerState.LinearClamp;
                    foreach (IShadowCaster caster in reaching) { caster.DrawShadowFace(graphics, casterEffect, frustum); }
                }
            }
        }
        finally
        {
            graphics.SetVertexBuffer(null);
            graphics.Indices = null;
            graphics.SetRenderTargets(targets);
            graphics.Viewport = viewport;
            graphics.BlendState = blend;
            graphics.DepthStencilState = depth;
            graphics.RasterizerState = rasterizer;
        }
    }

    private ShadowCasterEffect? Casters(GraphicsDevice graphics)
    {
        if (casterEffect is not null || casterFailed) { return casterEffect; }
        try { casterEffect = new ShadowCasterEffect(graphics); }
        catch (Exception error)
        {
            // Without it the hull still casts; props and characters don't.
            casterFailed = true;
            CasterFailure = error.GetBaseException().Message;
            TestLog.Write($"Prop and character shadows unavailable: {error}");
        }
        return casterEffect;
    }

    public void Dispose()
    {
        atlas.Dispose();
        casterEffect?.Dispose();
    }
}
