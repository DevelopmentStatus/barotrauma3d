using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Hardware occlusion queries for the ship camera (<c>:3d occlusion on|off</c>), read one or more frames late so the
/// CPU never waits for the GPU. Objects that pass frustum and portal culling register a box under a key (a creature,
/// or a 4 m cell of static items). Late in the frame, after the ship, terrain, props and characters have written depth,
/// each key's box is drawn with colour and depth writes off inside a query. When the last finished query of the same
/// camera cut (<see cref="ViewCull.CutEpoch"/>) counted no pixels, the next frames skip the key's objects; their box is
/// still queried every frame, so they come back at most a frame or two after being uncovered.
/// Conservative: a box around the eye, a missing, failed or stale result, or any query error counts as visible.
/// Translucent things (water, glass, particles) are drawn after the queries and never hide anything.
/// The game creates its device with the Reach profile, where MonoGame refuses to make queries although the D3D 9_3
/// device supports them; <see cref="Create"/> constructs one past that check.
/// </summary>
internal static class OcclusionCull
{
    internal static bool Enabled { get; set; } = true;

    private sealed class Probe
    {
        internal OcclusionQuery? Query;
        internal BoundingBox Box;
        internal int BoxFrame = -1, LastUsed;
        internal bool Pending;
        internal int IssueEpoch, IssueFrame;
        internal bool Hidden;
        internal int ResultEpoch = -1, ResultFrame;
    }

    private const int MaxProbes = 1024;
    /// <summary>A result older than this many frames is not trusted.</summary>
    private const int StaleFrames = 4;
    /// <summary>A query not answered in this many frames is dropped and remade.</summary>
    private const int LostFrames = 30;

    private static readonly Dictionary<object, Probe> probes = new();
    private static readonly List<Probe> touched = [];
    private static readonly BlendState NoColour = new() { ColorWriteChannels = ColorWriteChannels.None, Name = "OcclusionNoColour" };
    private static readonly short[] BoxIndices =
    [
        0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7, // near, far
        0, 1, 5, 0, 5, 4, 3, 2, 6, 3, 6, 7, // top, bottom
        0, 3, 7, 0, 7, 4, 1, 2, 6, 1, 6, 5, // left, right
    ];
    private static readonly VertexPosition[] boxVertices = new VertexPosition[8];
    private static readonly Vector3[] corners = new Vector3[8];
    private static BasicEffect? boxEffect;
    private static Matrix? activeViewProjection;
    private static Vector3 eye;
    private static int frame;
    private static string? failure;
    private static int issued, lastIssued, answered, lastAnswered, hidden, lastHidden;
    private static long ticks, lastTicks;

    /// <summary>
    /// Starts the frame for the ship camera. <paramref name="active"/> is false where queries would not be trustworthy
    /// (see the caller); the frustums for this view then get no occlusion tests.
    /// </summary>
    internal static void BeginFrame(Matrix view, Matrix projection, bool active)
    {
        frame++;
        (lastIssued, lastAnswered, lastHidden, lastTicks) = (issued, answered, hidden, ticks);
        issued = answered = hidden = 0;
        ticks = 0;
        touched.Clear();
        activeViewProjection = Enabled && active && failure is null ? view * projection : null;
        eye = Matrix.Invert(view).Translation;
        if (frame % 120 == 0) { Prune(); }
    }

    /// <summary>Whether frustums made for this view and projection take occlusion tests this frame.</summary>
    internal static bool AppliesTo(in Matrix viewProjection) => activeViewProjection == viewProjection;

    /// <summary>
    /// Registers <paramref name="box"/> under <paramref name="key"/> for this frame's query (boxes under one key merge)
    /// and returns whether the key's last trusted result saw nothing.
    /// </summary>
    internal static bool Hidden(object key, in BoundingBox box)
    {
        if (!probes.TryGetValue(key, out Probe? probe))
        {
            if (probes.Count >= MaxProbes) { return false; }
            probes[key] = probe = new Probe();
        }
        if (probe.BoxFrame != frame)
        {
            probe.Box = box;
            probe.BoxFrame = frame;
            touched.Add(probe);
        }
        else
        {
            probe.Box = BoundingBox.CreateMerged(probe.Box, box);
        }
        probe.LastUsed = frame;
        bool result = probe.Hidden && probe.ResultEpoch == ViewCull.CutEpoch && frame - probe.ResultFrame <= StaleFrames;
        if (result) { hidden++; }
        return result;
    }

    /// <summary>Collects finished results and issues this frame's queries against the depth drawn so far.</summary>
    internal static void Issue(GraphicsDevice graphics, Matrix view, Matrix projection)
    {
        if (activeViewProjection is null || touched.Count == 0) { return; }
        long start = Stopwatch.GetTimestamp();
        BlendState blend = graphics.BlendState;
        DepthStencilState depth = graphics.DepthStencilState;
        RasterizerState raster = graphics.RasterizerState;
        try
        {
            boxEffect ??= new BasicEffect(graphics) { TextureEnabled = false, VertexColorEnabled = false, LightingEnabled = false };
            boxEffect.World = Matrix.Identity;
            boxEffect.View = view;
            boxEffect.Projection = projection;
            graphics.BlendState = NoColour;
            graphics.DepthStencilState = DepthStencilState.DepthRead;
            graphics.RasterizerState = RasterizerState.CullNone;
            boxEffect.CurrentTechnique.Passes[0].Apply();
            float margin = FirstPersonCamera.NearClip * 2f;
            foreach (Probe probe in touched)
            {
                if (probe.Pending)
                {
                    if (probe.Query!.IsComplete)
                    {
                        probe.Hidden = probe.Query.PixelCount == 0;
                        probe.ResultEpoch = probe.IssueEpoch;
                        // The frame it measured, so a result collected late is judged by its age.
                        probe.ResultFrame = probe.IssueFrame;
                        probe.Pending = false;
                        answered++;
                    }
                    else if (frame - probe.IssueFrame > LostFrames)
                    {
                        probe.Query.Dispose();
                        probe.Query = null;
                        probe.Pending = false;
                    }
                    else { continue; }
                }
                // With the eye inside the box its near faces are clipped away and the count means nothing.
                var grown = new BoundingBox(probe.Box.Min - new Vector3(margin), probe.Box.Max + new Vector3(margin));
                if (grown.Contains(eye) != ContainmentType.Disjoint)
                {
                    probe.Hidden = false;
                    probe.ResultEpoch = -1;
                    continue;
                }
                probe.Query ??= Create(graphics);
                probe.Box.GetCorners(corners);
                for (int i = 0; i < 8; i++) { boxVertices[i] = new VertexPosition(corners[i]); }
                probe.Query.Begin();
                graphics.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, boxVertices, 0, 8, BoxIndices, 0, 12);
                probe.Query.End();
                probe.Pending = true;
                probe.IssueEpoch = ViewCull.CutEpoch;
                probe.IssueFrame = frame;
                issued++;
            }
        }
        catch (Exception error)
        {
            failure = error.GetBaseException().Message;
            TestLog.Write($"Occlusion queries disabled after an error. {error}");
            Clear();
        }
        finally
        {
            graphics.BlendState = blend;
            graphics.DepthStencilState = depth;
            graphics.RasterizerState = raster;
            ticks += Stopwatch.GetTimestamp() - start;
        }
    }

    /// <summary>
    /// A query object even on the Reach profile: MonoGame's constructor rejects Reach outright, but the D3D 11 device
    /// at feature level 9_2 or above supports occlusion queries, so the platform constructor is called directly.
    /// </summary>
    private static OcclusionQuery Create(GraphicsDevice graphics)
    {
        if (graphics.GraphicsProfile != GraphicsProfile.Reach) { return new OcclusionQuery(graphics); }
        var query = (OcclusionQuery)RuntimeHelpers.GetUninitializedObject(typeof(OcclusionQuery));
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        typeof(GraphicsResource).GetProperty(nameof(GraphicsResource.GraphicsDevice), flags)!.SetValue(query, graphics);
        typeof(OcclusionQuery).GetMethod("PlatformConstruct", flags)!.Invoke(query, null);
        return query;
    }

    private static void Prune()
    {
        foreach (var (key, probe) in probes.Where(p => frame - p.Value.LastUsed > 120).ToList())
        {
            probe.Query?.Dispose();
            probes.Remove(key);
        }
    }

    /// <summary>Drops every query, for a device change or after an error.</summary>
    internal static void Clear()
    {
        foreach (Probe probe in probes.Values) { probe.Query?.Dispose(); }
        probes.Clear();
        touched.Clear();
    }

    internal static string Describe()
    {
        if (!Enabled) { return " Occlusion queries off."; }
        if (failure is not null) { return $" Occlusion queries failed: {failure}"; }
        double ms = lastTicks * 1000.0 / Stopwatch.Frequency;
        return FormattableString.Invariant(
            $" Occlusion: {lastIssued} queries issued, {lastAnswered} answered, {lastHidden} hidden tests, {probes.Count} keys, {ms:F3} ms CPU.");
    }
}
