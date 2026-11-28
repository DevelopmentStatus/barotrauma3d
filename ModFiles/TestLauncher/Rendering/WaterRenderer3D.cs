using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Draws the stock hull water in the 3D ship view: a wavy surface across the room's depth, translucent water
/// against the walls, jets and falls through gaps with heavy flow, and the stock water particles as billboards.
/// The level and waves come from <see cref="HullWater"/>; the simulation is not touched.
/// </summary>
internal sealed class WaterRenderer3D : IDisposable
{
    private const int SurfaceRows = 8;

    private const float WallInset = 0.01f;
    private const float JetHalfDepth = 0.85f;

    // Vanilla's interior water colour (WaterRenderer.waterColor), brightened for the surface.
    internal static readonly Vector3 WaterColour = new(0.375f, 0.4f, 0.45f);
    private static readonly Vector3 SurfaceColour = new(0.30f, 0.44f, 0.54f);
    private static readonly Vector3 BodyColour = new(0.16f, 0.28f, 0.38f);

    private readonly Assembly game;
    private readonly HullWater water;
    private readonly ParticleReader? particles;
    private readonly List<VertexPositionColorTexture> scratchVertices = [];
    private readonly List<short> scratchIndices = [];
    private readonly List<Piece> pieces = [];
    private readonly List<Run> runs = [];
    private VertexPositionColorTexture[] staging = [];
    private short[] stagingIndices = [];
    private DynamicVertexBuffer? vertices;
    private DynamicIndexBuffer? indices;
    private BasicEffect? effect;
    private Texture2D? ripple;
    private string? particleFailure;
    private string? postFailure;
    private int frameVertices, frameParticles, frameJets, wetRooms;

    internal bool ParticlesEnabled { get; set; } = true;
    internal bool PostEnabled { get; set; } = true;

    /// <summary>True when the last drawn frame had the eye below its hull's water surface.</summary>
    internal bool Underwater { get; private set; }
    internal HullWater Water => water;

    internal WaterRenderer3D(Assembly game, ShipLayout layout)
    {
        this.game = game;
        water = new HullWater(game, layout);
        try { particles = new ParticleReader(game, water); }
        catch (Exception error)
        {
            particleFailure = error.GetBaseException().Message;
            TestLog.Write($"3D water particles unavailable. {error}");
        }
    }

    /// <summary>Reads this frame's water and decides whether the eye is submerged. Call before the opaque pass.</summary>
    internal void Update(Vector3 eye)
    {
        water.Update();
        wetRooms = water.Rooms.Count(room => room.Wet);
        HullWater.Room? room = water.RoomAt(new Vector2(eye.X, eye.Y));
        Underwater = room is not null && room.Wet && eye.Y < room.SurfaceAt(eye.X);
    }

    /// <summary>The fog colour for the submerged view, dimmed by the stock lightmap at the eye.</summary>
    internal static Vector3 FogColour(ShipLighting? lighting, Vector3 eye)
    {
        Vector3 shade = lighting?.Shade(new Vector2(eye.X, eye.Y)) ?? Vector3.One;
        float light = Math.Clamp((shade.X + shade.Y + shade.Z) / 3f, 0.08f, 1.6f);
        return WaterColour * (0.18f + 0.5f * light);
    }

    internal void Draw(GraphicsDevice graphics, Matrix view, Matrix projection, ShipLighting? lighting, float time, (bool On, Vector3 Colour, float Start, float End) fog)
    {
        Matrix inverse = Matrix.Invert(view);
        Vector3 eye = inverse.Translation;
        scratchVertices.Clear();
        scratchIndices.Clear();
        pieces.Clear();
        pieceIndexStart = 0;
        frameJets = 0;

        Texture2D texture = ripple ??= CreateRipple(graphics);
        foreach (HullWater.Room room in water.Rooms)
        {
            if (!room.Wet) { continue; }
            AddRoom(room, lighting, time, eye, texture);
        }
        foreach (HullWater.Opening opening in water.Openings) { AddJet(opening, lighting, time, eye, texture); }
        frameParticles = 0;
        if (ParticlesEnabled && particles is not null && particleFailure is null)
        {
            try { frameParticles = particles.Collect(this, lighting, eye, inverse.Right, inverse.Up); }
            catch (Exception error)
            {
                particleFailure = error.GetBaseException().Message;
                TestLog.Write($"3D water particles disabled after an error. {error}");
            }
        }
        frameVertices = scratchVertices.Count;
        if (pieces.Count == 0) { return; }

        BuildRuns(graphics);
        effect ??= new BasicEffect(graphics) { TextureEnabled = true, VertexColorEnabled = true, LightingEnabled = false };
        effect.World = Matrix.Identity;
        effect.View = view;
        effect.Projection = projection;
        effect.FogEnabled = fog.On;
        effect.FogColor = fog.Colour;
        effect.FogStart = fog.Start;
        effect.FogEnd = fog.End;
        graphics.DepthStencilState = DepthStencilState.DepthRead;
        graphics.RasterizerState = RasterizerState.CullNone;
        graphics.SetVertexBuffer(vertices);
        graphics.Indices = indices;
        try
        {
            foreach (Run run in runs)
            {
                if (run.Texture.IsDisposed) { continue; }
                graphics.BlendState = run.Blend;
                effect.Texture = run.Texture;
                foreach (EffectPass pass in effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    graphics.SamplerStates[0] = run.Sampler;
                    graphics.DrawIndexedPrimitives(PrimitiveType.TriangleList, run.BaseVertex, run.StartIndex, run.IndexCount / 3);
                }
            }
        }
        finally
        {
            graphics.BlendState = BlendState.Opaque;
            graphics.DepthStencilState = DepthStencilState.Default;
        }
    }

    private void AddRoom(HullWater.Room room, ShipLighting? lighting, float time, Vector3 eye, Texture2D texture)
    {
        RoomRect r = room.Bounds;
        float half = ShipInterior.HalfDepth - WallInset;
        var xs = new List<float>();
        for (float x = r.Left; x < r.Right - 0.05f; x += HullWater.ColumnMetres) { xs.Add(x); }
        xs.Add(r.Right);

        float Level(float x, float z)
        {
            // Vanilla's two-sine surface wiggle (client Hull.UpdateVertices), plus a ripple across the depth.
            float wiggle = MathF.Sin(x * 1.0f + time * 0.6f) * 0.02f + MathF.Sin(x * 5.0f - time * 2.4f) * 0.02f +
                MathF.Sin(z * 3.1f + x * 1.7f + time * 1.9f) * 0.012f;
            return Math.Clamp(room.SurfaceAt(x) + wiggle, r.Bottom, r.Top - 0.005f);
        }
        Color Tint(Vector3 colour, float x, float y, float alpha)
        {
            Vector3 shade = lighting?.Shade(new Vector2(x, y)) ?? Vector3.One;
            return new Color(Vector3.Clamp(colour * Vector3.Min(shade, new Vector3(1.4f)), Vector3.Zero, Vector3.One)) { A = (byte)(alpha * 255) };
        }
        Vector3 centre = new(r.MidX, (r.Bottom + room.Surface) / 2, 0f);

        // Surface heightfield: the stock wave columns along X, SurfaceRows strips across the depth.
        if (room.Surface < r.Top - 0.02f)
        {
            int start = BeginPiece();
            int columns = xs.Count;
            for (int i = 0; i < columns; i++)
            {
                for (int k = 0; k <= SurfaceRows; k++)
                {
                    float z = -half + 2 * half * k / SurfaceRows;
                    float y = Level(xs[i], z);
                    scratchVertices.Add(new VertexPositionColorTexture(new Vector3(xs[i], y, z), Tint(SurfaceColour, xs[i], y, 0.5f),
                        new Vector2(xs[i] * 0.35f + time * 0.03f, z * 0.35f + time * 0.02f)));
                }
            }
            for (int i = 0; i < columns - 1; i++)
            {
                for (int k = 0; k < SurfaceRows; k++)
                {
                    int a = i * (SurfaceRows + 1) + k, b = a + SurfaceRows + 1;
                    AddQuad(start, a, b, b + 1, a + 1);
                }
            }
            EndPiece(start, texture, BlendState.NonPremultiplied, SamplerState.LinearWrap, Vector3.Distance(eye, new Vector3(r.MidX, room.Surface, 0f)));
        }

        // Water against the back and front walls, from the floor up to the wavy edge.
        foreach (float z in new[] { -half, half })
        {
            int start = BeginPiece();
            foreach (float x in xs)
            {
                float y = Level(x, z);
                scratchVertices.Add(new(new Vector3(x, r.Bottom, z), Tint(BodyColour, x, r.Bottom, 0.42f), new Vector2(x * 0.35f, r.Bottom * 0.35f + time * 0.01f)));
                scratchVertices.Add(new(new Vector3(x, y, z), Tint(BodyColour, x, y, 0.42f), new Vector2(x * 0.35f, y * 0.35f + time * 0.01f)));
            }
            for (int i = 0; i < xs.Count - 1; i++) { AddQuad(start, 2 * i, 2 * i + 2, 2 * i + 3, 2 * i + 1); }
            EndPiece(start, texture, BlendState.NonPremultiplied, SamplerState.LinearWrap, Vector3.Distance(eye, centre with { Z = z }));
        }

        // Side walls, unless another hull continues the room on that side.
        foreach ((float x, bool left) in new[] { (r.Left + WallInset, true), (r.Right - WallInset, false) })
        {
            if (HasNeighbour(room, left)) { continue; }
            int start = BeginPiece();
            for (int k = 0; k <= SurfaceRows; k++)
            {
                float z = -half + 2 * half * k / SurfaceRows;
                float y = Level(x, z);
                scratchVertices.Add(new(new Vector3(x, r.Bottom, z), Tint(BodyColour, x, r.Bottom, 0.42f), new Vector2(z * 0.35f, r.Bottom * 0.35f + time * 0.01f)));
                scratchVertices.Add(new(new Vector3(x, y, z), Tint(BodyColour, x, y, 0.42f), new Vector2(z * 0.35f, y * 0.35f + time * 0.01f)));
            }
            for (int k = 0; k < SurfaceRows; k++) { AddQuad(start, 2 * k, 2 * k + 2, 2 * k + 3, 2 * k + 1); }
            EndPiece(start, texture, BlendState.NonPremultiplied, SamplerState.LinearWrap, Vector3.Distance(eye, centre with { X = x }));
        }
    }

    private bool HasNeighbour(HullWater.Room room, bool left)
    {
        RoomRect r = room.Bounds;
        float edge = left ? r.Left : r.Right;
        return water.Rooms.Any(other => !ReferenceEquals(other, room) &&
            MathF.Abs((left ? other.Bounds.Right : other.Bounds.Left) - edge) < 0.05f &&
            MathF.Min(other.Bounds.Top, r.Top) - MathF.Max(other.Bounds.Bottom, r.Bottom) > 0.1f);
    }

    /// <summary>A jet through a doorway or wall breach, a fall through a hatch, or a fountain through a floor breach.</summary>
    private void AddJet(HullWater.Opening opening, ShipLighting? lighting, float time, Vector3 eye, Texture2D texture)
    {
        float force = opening.Flow.Length();
        float strength = Math.Clamp((force - 60f) / 340f, 0f, 1f);
        if (strength <= 0f || opening.Open < 0.01f) { return; }
        RoomRect g = opening.Bounds;
        HullWater.Room target = opening.Target ?? opening.Linked[^1];
        HullWater.Room? source = opening.Linked.FirstOrDefault(room => !ReferenceEquals(room, target));
        Color Tint(float x, float y, float alpha)
        {
            Vector3 shade = lighting?.Shade(new Vector2(x, y)) ?? Vector3.One;
            return new Color(Vector3.Clamp(SurfaceColour * Vector3.Min(shade, new Vector3(1.4f)), Vector3.Zero, Vector3.One)) { A = (byte)(Math.Clamp(alpha, 0f, 1f) * 255) };
        }
        const int segments = 8;
        int start = BeginPiece();
        if (opening.Horizontal)
        {
            float dir = MathF.Sign(opening.Flow.X);
            if (dir == 0f) { dir = target.Bounds.MidX >= g.MidX ? 1f : -1f; }
            float top = MathF.Min(g.Top, source?.Surface ?? g.Top);
            float bottom = g.Bottom;
            if (top - bottom < 0.03f) { scratchVertices.RemoveRange(start, scratchVertices.Count - start); return; }
            float landing = Math.Clamp(target.Surface, bottom, top);
            float length = 0.4f + 2.2f * strength;
            // Each ring is four corners of the stream's cross-section: floor and arcing top, at ±depth.
            for (int s = 0; s <= segments; s++)
            {
                float t = (float)s / segments;
                float x = g.MidX + dir * length * t;
                float y = MathHelper.Lerp(top, landing, t * t);
                float z = JetHalfDepth * (0.7f + 0.6f * t);
                float alpha = 0.6f * strength * (1f - 0.65f * t);
                float v = t * length * 0.6f - time * 1.6f;
                scratchVertices.Add(new(new Vector3(x, bottom, -z), Tint(x, bottom, alpha), new Vector2(0f, v)));
                scratchVertices.Add(new(new Vector3(x, y, -z), Tint(x, y, alpha), new Vector2(0.5f, v)));
                scratchVertices.Add(new(new Vector3(x, y, z), Tint(x, y, alpha), new Vector2(1f, v)));
                scratchVertices.Add(new(new Vector3(x, bottom, z), Tint(x, bottom, alpha), new Vector2(1.5f, v)));
            }
            AddTube(start, segments, closedBottom: false);
            frameJets++;
            EndPiece(start, texture, BlendState.NonPremultiplied, SamplerState.LinearWrap, Vector3.Distance(eye, new Vector3(g.MidX + dir * length / 2, (top + bottom) / 2, 0f)));
            return;
        }

        bool down = opening.Flow.Y < 0f;
        if (!down && opening.Linked.Length > 1) { scratchVertices.RemoveRange(start, scratchVertices.Count - start); return; }
        float from = down ? g.Bottom : g.Top;
        if (down && target.Bounds.Bottom >= from) { return; }
        float to = down
            ? Math.Clamp(target.Surface, target.Bounds.Bottom, from)
            : MathF.Min(from + 0.5f + 2f * strength, target.Bounds.Top);
        if (MathF.Abs(from - to) < 0.03f) { scratchVertices.RemoveRange(start, scratchVertices.Count - start); return; }
        float halfX = g.Width / 2 * (0.35f + 0.55f * strength) * MathF.Sqrt(Math.Clamp(opening.Open, 0f, 1f));
        float halfZ = MathF.Min(JetHalfDepth, 0.6f);
        for (int s = 0; s <= segments; s++)
        {
            float t = (float)s / segments;
            float y = MathHelper.Lerp(from, to, t);
            float spread = 1f + 0.35f * t;
            float alpha = 0.55f * strength * (down ? 1f : 1f - 0.6f * t);
            float v = t * MathF.Abs(to - from) * 0.6f - time * 2.2f;
            float x0 = g.MidX - halfX * spread, x1 = g.MidX + halfX * spread, z = halfZ * spread;
            scratchVertices.Add(new(new Vector3(x0, y, -z), Tint(x0, y, alpha), new Vector2(0f, v)));
            scratchVertices.Add(new(new Vector3(x1, y, -z), Tint(x1, y, alpha), new Vector2(0.5f, v)));
            scratchVertices.Add(new(new Vector3(x1, y, z), Tint(x1, y, alpha), new Vector2(1f, v)));
            scratchVertices.Add(new(new Vector3(x0, y, z), Tint(x0, y, alpha), new Vector2(1.5f, v)));
        }
        AddTube(start, segments, closedBottom: true);
        frameJets++;
        EndPiece(start, texture, BlendState.NonPremultiplied, SamplerState.LinearWrap, Vector3.Distance(eye, new Vector3(g.MidX, (from + to) / 2, 0f)));
    }

    /// <summary>Joins consecutive four-corner rings into a tube; an open bottom leaves out the floor side.</summary>
    private void AddTube(int start, int segments, bool closedBottom)
    {
        for (int s = 0; s < segments; s++)
        {
            int a = s * 4, b = a + 4;
            for (int side = 0; side < 4; side++)
            {
                if (!closedBottom && side == 3) { continue; }
                int n = (side + 1) % 4;
                AddQuad(start, a + side, b + side, b + n, a + n);
            }
        }
    }

    /// <summary>Adds one camera-facing quad (used by <see cref="ParticleReader"/>).</summary>
    internal void AddBillboard(Texture2D texture, BlendState blend, Vector3 a, Vector3 b, Vector3 c, Vector3 d,
        Vector2 ta, Vector2 tb, Vector2 tc, Vector2 td, Color colour, float distance)
    {
        int start = BeginPiece();
        scratchVertices.Add(new(a, colour, ta));
        scratchVertices.Add(new(b, colour, tb));
        scratchVertices.Add(new(c, colour, tc));
        scratchVertices.Add(new(d, colour, td));
        AddQuad(start, 0, 1, 2, 3);
        EndPiece(start, texture, blend, SamplerState.LinearClamp, distance);
    }

    private int BeginPiece() => scratchVertices.Count;

    /// <summary>Two triangles; the corner numbers are relative to the piece's first vertex.</summary>
    private void AddQuad(int start, int a, int b, int c, int d)
    {
        _ = start;
        scratchIndices.Add((short)a);
        scratchIndices.Add((short)b);
        scratchIndices.Add((short)c);
        scratchIndices.Add((short)a);
        scratchIndices.Add((short)c);
        scratchIndices.Add((short)d);
    }

    private int pieceIndexStart;

    private void EndPiece(int start, Texture2D texture, BlendState blend, SamplerState sampler, float distance)
    {
        int vertexCount = scratchVertices.Count - start;
        int indexCount = scratchIndices.Count - pieceIndexStart;
        if (vertexCount > 0 && indexCount > 0)
        {
            pieces.Add(new Piece(start, vertexCount, pieceIndexStart, indexCount, texture, blend, sampler, distance));
        }
        else
        {
            scratchVertices.RemoveRange(start, vertexCount);
            scratchIndices.RemoveRange(pieceIndexStart, indexCount);
        }
        pieceIndexStart = scratchIndices.Count;
    }

    /// <summary>Copies pieces far to near into one buffer, merging neighbours that share texture and blend.</summary>
    private void BuildRuns(GraphicsDevice graphics)
    {
        pieceIndexStart = 0;
        pieces.Sort((a, b) => b.Distance.CompareTo(a.Distance));
        int totalVertices = scratchVertices.Count, totalIndices = scratchIndices.Count;
        if (staging.Length < totalVertices) { staging = new VertexPositionColorTexture[Grow(totalVertices)]; }
        if (stagingIndices.Length < totalIndices) { stagingIndices = new short[Grow(totalIndices)]; }
        runs.Clear();
        int vertex = 0, index = 0;
        Run? current = null;
        foreach (Piece piece in pieces)
        {
            bool merge = current is { } run && ReferenceEquals(run.Texture, piece.Texture) && ReferenceEquals(run.Blend, piece.Blend) &&
                ReferenceEquals(run.Sampler, piece.Sampler) && vertex - run.BaseVertex + piece.VertexCount < short.MaxValue;
            if (!merge)
            {
                if (current is { } done) { runs.Add(done); }
                current = new Run(vertex, index, 0, piece.Texture, piece.Blend, piece.Sampler);
            }
            Run active = current!.Value;
            int offset = vertex - active.BaseVertex;
            for (int i = 0; i < piece.VertexCount; i++) { staging[vertex + i] = scratchVertices[piece.VertexStart + i]; }
            for (int i = 0; i < piece.IndexCount; i++) { stagingIndices[index + i] = (short)(scratchIndices[piece.IndexStart + i] + offset); }
            vertex += piece.VertexCount;
            index += piece.IndexCount;
            current = active with { IndexCount = active.IndexCount + piece.IndexCount };
        }
        if (current is { } last) { runs.Add(last); }

        if (vertices is null || vertices.VertexCount < totalVertices)
        {
            vertices?.Dispose();
            vertices = new DynamicVertexBuffer(graphics, typeof(VertexPositionColorTexture), Grow(totalVertices), BufferUsage.WriteOnly);
        }
        if (indices is null || indices.IndexCount < totalIndices)
        {
            indices?.Dispose();
            indices = new DynamicIndexBuffer(graphics, IndexElementSize.SixteenBits, Grow(totalIndices), BufferUsage.WriteOnly);
        }
        vertices.SetData(staging, 0, totalVertices, SetDataOptions.Discard);
        indices.SetData(stagingIndices, 0, totalIndices, SetDataOptions.Discard);

        static int Grow(int needed)
        {
            int capacity = 1024;
            while (capacity < needed) { capacity *= 2; }
            return capacity;
        }
    }

    /// <summary>
    /// A greyscale copy of the stock water bump map (Content/Effects/waterbump.png) for the surface's moving
    /// ripples, or a generated pattern when the stock renderer is unavailable.
    /// </summary>
    private Texture2D CreateRipple(GraphicsDevice graphics)
    {
        Texture2D? stock = StockRenderer(game) is { } renderer
            ? AccessTools.Property(renderer.GetType(), "WaterTexture")?.GetValue(renderer) as Texture2D : null;
        int width = stock?.Width ?? 128, height = stock?.Height ?? 128;
        var pixels = new Color[width * height];
        if (stock is not null && stock.Format == SurfaceFormat.Color) { stock.GetData(pixels); }
        else
        {
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float u = x * MathF.Tau / width, v = y * MathF.Tau / height;
                    float n = 0.5f + 0.25f * MathF.Sin(u * 3 + MathF.Sin(v * 2) * 2) + 0.25f * MathF.Sin(v * 5 + MathF.Sin(u * 3));
                    pixels[y * width + x] = new Color(n, n, 0.5f);
                }
            }
        }
        for (int i = 0; i < pixels.Length; i++)
        {
            // The bump map stores an offset around 0.5 in red and green; keep its shape as 0.72–1.0 brightness.
            float n = (pixels[i].R + pixels[i].G) / 510f;
            float value = 0.72f + 0.28f * Math.Clamp((n - 0.5f) * 2.5f + 0.5f, 0f, 1f);
            pixels[i] = new Color(value, value, value, 1f);
        }
        var texture = new Texture2D(graphics, width, height);
        texture.SetData(pixels);
        return texture;
    }

    internal static object? StockRenderer(Assembly game) =>
        game.GetType("Barotrauma.WaterRenderer") is { } type ? AccessTools.Field(type, "Instance")?.GetValue(null) : null;

    /// <summary>
    /// Draws the 3D frame through the stock <c>WaterShaderPostProcess</c> technique (bump distortion and a light blur).
    /// Returns false when the stock effect is unavailable; the caller then draws the frame plainly.
    /// </summary>
    internal bool DrawUnderwater(SpriteBatch batch, GraphicsDevice graphics, Texture2D scene, Rectangle area, float time)
    {
        float distortion = RenderSettings.UnderwaterDistortion;
        if (!PostEnabled || distortion <= 0f || postFailure is not null) { return false; }
        try
        {
            object? renderer = StockRenderer(game);
            if (renderer is null) { return false; }
            var stockEffect = AccessTools.Property(renderer.GetType(), "WaterEffect")?.GetValue(renderer) as Effect;
            var bump = AccessTools.Property(renderer.GetType(), "WaterTexture")?.GetValue(renderer) as Texture2D;
            if (stockEffect is null || bump is null || stockEffect.Techniques["WaterShaderPostProcess"] is not { } technique) { return false; }

            EffectTechnique previous = stockEffect.CurrentTechnique;
            stockEffect.CurrentTechnique = technique;
            stockEffect.Parameters["xTexture"].SetValue(scene);
            stockEffect.Parameters["xWaterBumpMap"].SetValue(bump);
            stockEffect.Parameters["xUvOffset"].SetValue(new Vector2(time * 0.021f % 1f, time * 0.013f % 1f));
            stockEffect.Parameters["xBumpPos"].SetValue(new Vector2(time * 0.008f % 1f, 0f));
            stockEffect.Parameters["xWaveWidth"].SetValue(0.012f * distortion);
            stockEffect.Parameters["xWaveHeight"].SetValue(0.012f * distortion);
            stockEffect.Parameters["xBlurDistance"].SetValue(0.0012f * distortion);
            // SpriteBatch binds its own texture to slot 0. Give it whichever texture the pixel shader samples there.
            bool sceneFirst = SamplesSceneInSlotZero(technique);
            Texture2D slotZero = sceneFirst ? scene : bump;
            batch.Begin(SpriteSortMode.Immediate, BlendState.Opaque, sceneFirst ? SamplerState.LinearClamp : SamplerState.LinearWrap,
                DepthStencilState.None, RasterizerState.CullNone, stockEffect);
            try
            {
                graphics.SamplerStates[1] = sceneFirst ? SamplerState.LinearWrap : SamplerState.LinearClamp;
                batch.Draw(slotZero, area, Color.White);
            }
            finally
            {
                batch.End();
                stockEffect.CurrentTechnique = previous;
                stockEffect.Parameters["xBlurDistance"].SetValue(0f);
            }
            return true;
        }
        catch (Exception error)
        {
            postFailure = error.GetBaseException().Message;
            TestLog.Write($"Underwater post effect disabled after an error. {error}");
            return false;
        }
    }

    private bool? sceneInSlotZero;

    /// <summary>Reads the compiled pixel shader's sampler table to see which texture parameter it binds to slot 0.</summary>
    private bool SamplesSceneInSlotZero(EffectTechnique technique)
    {
        if (sceneInSlotZero is { } known) { return known; }
        bool result = false;
        try
        {
            EffectPass pass = technique.Passes[0];
            object? shader = AccessTools.Field(typeof(EffectPass), "_pixelShader")?.GetValue(pass);
            if (shader is not null && AccessTools.Property(shader.GetType(), "Samplers")?.GetValue(shader) is Array samplers)
            {
                foreach (object sampler in samplers)
                {
                    Type type = sampler.GetType();
                    int slot = (int)(AccessTools.Field(type, "textureSlot")?.GetValue(sampler) ?? -1);
                    string? name = AccessTools.Field(type, "name")?.GetValue(sampler) as string;
                    if (slot == 0) { result = name?.Contains("Texture", StringComparison.OrdinalIgnoreCase) == true && name?.Contains("Bump", StringComparison.OrdinalIgnoreCase) != true; }
                }
                TestLog.Write($"Underwater post effect: slot 0 samples the {(result ? "scene" : "bump map")}.");
            }
        }
        catch (Exception error)
        {
            TestLog.Write($"Could not read the water shader's sampler table; assuming the bump map is in slot 0. {error.GetBaseException().Message}");
        }
        sceneInSlotZero = result;
        return result;
    }

    internal string Describe() =>
        $"Water: {wetRooms} of {water.Rooms.Length} hulls wet, {frameVertices} vertices, {frameJets} jets, " +
        (particleFailure is not null ? $"particles disabled ({particleFailure}), " : ParticlesEnabled ? $"{frameParticles} particles, " : "particles off, ") +
        $"eye {(Underwater ? "underwater" : "in air")}, post effect {(postFailure is not null ? $"disabled ({postFailure})" : PostEnabled ? "on" : "off")}.";

    internal string Fill(Vector2 point, string text)
    {
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float percent) || !float.IsFinite(percent) || percent < 0f || percent > 100f)
        {
            return "Use :3d water fill <percent>, from 0 to 100.";
        }
        if (water.RoomAt(point) is not { } room) { return "The camera is not inside a hull."; }
        water.SetFill(room, percent / 100f);
        return FormattableString.Invariant($"Hull {room.Id} set to {percent:F0}% water.");
    }

    internal string DescribePoint(string[] words)
    {
        if (words.Length < 4 ||
            !float.TryParse(words[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
            !float.TryParse(words[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float y))
        {
            return "Use :3d water at <X> <Y> (submarine-local metres).";
        }
        HullWater.Room? room = water.RoomAt(new Vector2(x, y));
        if (room is null) { return FormattableString.Invariant($"No hull at {x:F2}, {y:F2}."); }
        RoomRect r = room.Bounds;
        return FormattableString.Invariant(
            $"Hull {room.Id} ({r.Left:F2}..{r.Right:F2} × {r.Bottom:F2}..{r.Top:F2}): fill {room.Fill * 100:F1}%, surface {room.Surface:F3} m, ") +
            FormattableString.Invariant($"{room.SurfaceAt(x) - room.Surface:F3} m wave at X, {room.Waves.Length} wave columns.");
    }

    public void Dispose()
    {
        vertices?.Dispose();
        indices?.Dispose();
        effect?.Dispose();
        ripple?.Dispose();
        vertices = null;
        indices = null;
        effect = null;
        ripple = null;
    }

    private readonly record struct Piece(int VertexStart, int VertexCount, int IndexStart, int IndexCount, Texture2D Texture, BlendState Blend, SamplerState Sampler, float Distance);
    private readonly record struct Run(int BaseVertex, int StartIndex, int IndexCount, Texture2D Texture, BlendState Blend, SamplerState Sampler);

    /// <summary>
    /// Reads the stock particle pool and adds the water particles inside the main submarine (splashes, spatter,
    /// drops and bubbles from gaps and swimmers) as billboards. The stock simulation moves them; this only draws.
    /// </summary>
    private sealed class ParticleReader
    {
        private static readonly string[] WaterNames = ["water", "bubble", "splash", "spatter", "drop"];

        private readonly HullWater water;
        private readonly FieldInfo manager, pool, count;
        private readonly FieldInfo prefab, drawPosition, size, colour, rotation, spriteIndex, animFrame, startDelay, hull, totalLife, life;
        private readonly FieldInfo multiplier;
        private readonly FieldInfo sprites;
        private readonly PropertyInfo name, blend, growTime;
        private readonly PropertyInfo spriteTexture, spriteSource, spriteOrigin;
        private readonly FieldInfo? sheetRects;
        private readonly Type? sheetType;
        private readonly Dictionary<object, bool> isWater = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<object> rooms;

        internal ParticleReader(Assembly game, HullWater water)
        {
            this.water = water;
            Type TypeOf(string typeName) => game.GetType($"Barotrauma.{typeName}", throwOnError: true)!;
            Type main = TypeOf("GameMain");
            Type managerType = TypeOf("Particles.ParticleManager");
            Type particleType = TypeOf("Particles.Particle");
            Type prefabType = TypeOf("Particles.ParticlePrefab");
            Type spriteType = TypeOf("Sprite");
            sheetType = game.GetType("Barotrauma.SpriteSheet");
            manager = Field(main, "ParticleManager");
            pool = Field(managerType, "particles");
            count = Field(managerType, "particleCount");
            prefab = Field(particleType, "prefab");
            drawPosition = Field(particleType, "drawPosition");
            size = Field(particleType, "size");
            colour = Field(particleType, "color");
            multiplier = Field(particleType, "ColorMultiplier");
            rotation = Field(particleType, "drawRotation");
            spriteIndex = Field(particleType, "spriteIndex");
            animFrame = Field(particleType, "animFrame");
            startDelay = Field(particleType, "startDelay");
            hull = Field(particleType, "currentHull");
            totalLife = Field(particleType, "totalLifeTime");
            life = Field(particleType, "lifeTime");
            name = Property(prefabType, "Name");
            sprites = Field(prefabType, "Sprites");
            blend = Property(prefabType, "BlendState");
            growTime = Property(prefabType, "GrowTime");
            spriteTexture = Property(spriteType, "Texture");
            spriteSource = Property(spriteType, "SourceRect");
            spriteOrigin = Property(spriteType, "Origin");
            sheetRects = sheetType is null ? null : AccessTools.Field(sheetType, "sourceRects");
            rooms = water.Rooms.Select(room => room.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        }

        private IList? Sprites(object entry) => sprites.GetValue(entry) as IList;

        internal int Collect(WaterRenderer3D renderer, ShipLighting? lighting, Vector3 eye, Vector3 right, Vector3 up)
        {
            if (manager.GetValue(null) is not { } stock || pool.GetValue(stock) is not Array active) { return 0; }
            int live = Math.Min((int)count.GetValue(stock)!, active.Length);
            int drawn = 0;
            float spread = MathF.Min(JetHalfDepth, ShipInterior.HalfDepth - 0.2f);
            for (int i = 0; i < live; i++)
            {
                object? particle = active.GetValue(i);
                if (particle is null || hull.GetValue(particle) is not { } owner || !rooms.Contains(owner)) { continue; }
                if ((float)startDelay.GetValue(particle)! > 0f) { continue; }
                object entry = prefab.GetValue(particle)!;
                if (!isWater.TryGetValue(entry, out bool wet))
                {
                    string id = (name.GetValue(entry) as string ?? "").ToLowerInvariant();
                    wet = WaterNames.Any(id.Contains);
                    isWater.Add(entry, wet);
                }
                if (!wet || Sprites(entry) is not { Count: > 0 } list) { continue; }
                object sprite = list[Math.Clamp((int)spriteIndex.GetValue(particle)!, 0, list.Count - 1)]!;
                if (spriteTexture.GetValue(sprite) is not Texture2D texture || texture.IsDisposed) { continue; }
                Rectangle source = (Rectangle)spriteSource.GetValue(sprite)!;
                if (sheetType is not null && sheetType.IsInstanceOfType(sprite) && sheetRects?.GetValue(sprite) is Rectangle[] frames && frames.Length > 0)
                {
                    source = frames[Math.Clamp((int)animFrame.GetValue(particle)!, 0, frames.Length - 1)];
                }
                if (source.Width <= 0 || source.Height <= 0) { continue; }
                Vector2 origin = (Vector2)spriteOrigin.GetValue(sprite)!;

                Vector2 scale = (Vector2)size.GetValue(particle)!;
                float grow = (float)growTime.GetValue(entry)!;
                float total = (float)totalLife.GetValue(particle)!, remaining = (float)life.GetValue(particle)!;
                if (grow > 0f && total - remaining < grow) { scale *= MathHelper.SmoothStep(0f, 1f, (total - remaining) / grow); }
                Vector4 tint = ((Color)colour.GetValue(particle)!).ToVector4() * (Vector4)multiplier.GetValue(particle)!;
                if (tint.W <= 0.004f) { continue; }

                Vector2 local = water.ToLocal((Vector2)drawPosition.GetValue(particle)!, owner);
                // A stable depth per pool slot spreads the particles across the doorway or room.
                uint hash = (uint)RuntimeHelpers.GetHashCode(particle) * 2654435761u;
                // Bubbles from an item lying loose (a lit flare) rise from that item's depth.
                float z = ItemParticleSource.FromLooseItem(particle) ? ItemParticleSource.LooseDepth
                    : ((hash >> 8) / (float)(1 << 24) * 2f - 1f) * spread;
                var centre = new Vector3(local, z);
                Vector3 shade = lighting?.Shade(local) ?? Vector3.One;
                bool additive = blend.GetValue(entry)?.ToString() == "Additive";
                // As the stock draw: the textures are not premultiplied, the vertex colour is the particle colour
                // scaled by its alpha (all four channels), and the batch blends by source alpha.
                var premultiplied = new Vector4(new Vector3(tint.X, tint.Y, tint.Z) * Vector3.Min(shade, new Vector3(2f)), tint.W) * tint.W;

                float angle = -(float)rotation.GetValue(particle)!;
                float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
                Vector3 Corner(float px, float py)
                {
                    // Source pixel offsets from the origin; screen Y points down in the stock sprite.
                    float ox = (px - origin.X) * scale.X / water.Units, oy = -(py - origin.Y) * scale.Y / water.Units;
                    return centre + right * (ox * cos - oy * sin) + up * (ox * sin + oy * cos);
                }
                float w = source.Width, h = source.Height;
                float u0 = (float)source.Left / texture.Width, u1 = (float)source.Right / texture.Width;
                float v0 = (float)source.Top / texture.Height, v1 = (float)source.Bottom / texture.Height;
                renderer.AddBillboard(texture, additive ? BlendState.Additive : BlendState.NonPremultiplied,
                    Corner(0, h), Corner(w, h), Corner(w, 0), Corner(0, 0),
                    new(u0, v1), new(u1, v1), new(u1, v0), new(u0, v0),
                    new Color(Vector4.Clamp(premultiplied, Vector4.Zero, Vector4.One)), Vector3.Distance(eye, centre));
                drawn++;
            }
            return drawn;
        }

        private static FieldInfo Field(Type type, string fieldName) =>
            AccessTools.Field(type, fieldName) ?? throw new MissingMemberException(type.FullName, fieldName);

        private static PropertyInfo Property(Type type, string propertyName) =>
            AccessTools.Property(type, propertyName) ?? throw new MissingMemberException(type.FullName, propertyName);
    }
}
