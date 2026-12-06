using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Frustum culling shared by the renderers (<c>:3d cull on|off</c>, <c>:3d cull</c> for statistics).
/// Each consumer asks for the frustum of the view and projection it actually draws with, because nearby
/// interiors are drawn through an offset view matrix. Rendering only: nothing here touches simulation,
/// picking or lighting. Tests are conservative (a box touching any frustum plane counts as visible).
/// </summary>
internal static class ViewCull
{
    internal enum Kind { ShipChunk, Prop, Character, Creature, Terrain, Item }
    private static readonly string[] KindNames = ["ship chunks", "props", "characters", "creatures", "terrain chunks", "static items (early)"];
    private const int Kinds = 6;

    internal static bool Enabled { get; set; } = true;

    /// <summary>
    /// View depth where this frame's linear fog is total (null when there is no fog). Beyond it a cut-out or lit
    /// surface draws as the fog colour, which is also the clear colour in every fogged view (underwater, EVA,
    /// periscope), so it becomes the frustum's far plane.
    /// </summary>
    internal static float? FogEnd { get; set; }

    private static readonly int[] tested = new int[Kinds], culled = new int[Kinds], portalCulled = new int[Kinds], occluded = new int[Kinds];
    private static readonly int[] lastTested = new int[Kinds], lastCulled = new int[Kinds], lastPortalCulled = new int[Kinds], lastOccluded = new int[Kinds];
    private static readonly HashSet<BoundingFrustum> occlusionFrustums = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The ship camera's mode. Interior: first or third person inside a hull, where portal traversal runs.
    /// Cutaway: the periscope's side view through a turret. Exterior: EVA, outside every hull.
    /// </summary>
    internal enum CameraMode { Interior, Cutaway, Exterior }
    internal static CameraMode Mode { get; private set; }
    /// <summary>
    /// Bumped on every camera cut: a mode change, the eye jumping further than <see cref="CutDistance"/> in one
    /// frame (switching first/third person, spectating someone else, a teleport) or the view turning more than
    /// <see cref="CutDegrees"/>. Anything that keeps visibility or level-of-detail history across frames compares
    /// it with the value it last saw and starts afresh when it changed.
    /// </summary>
    internal static int CutEpoch { get; private set; }
    private const float CutDistance = 1.5f, CutDegrees = 60f;
    private static Vector3? lastEye;
    private static Vector3 lastForward;
    private static string lastCut = "none yet";
    private static int occluderChunks, occluderChunksTotal;

    /// <summary>Sets this frame's ship camera and detects a cut. Call once per frame before drawing.</summary>
    internal static void SetCamera(CameraMode mode, Matrix view)
    {
        Matrix world = Matrix.Invert(view);
        Vector3 eye = world.Translation, forward = Vector3.Normalize(world.Forward);
        string? reason = lastEye is not { } previous ? "first frame"
            : mode != Mode ? $"{Mode} to {mode}"
            : Vector3.Distance(previous, eye) > CutDistance ? FormattableString.Invariant($"eye moved {Vector3.Distance(previous, eye):F1} m")
            : Vector3.Dot(lastForward, forward) < MathF.Cos(MathHelper.ToRadians(CutDegrees)) ? "view turned" : null;
        if (reason is not null)
        {
            CutEpoch++;
            lastCut = reason;
        }
        Mode = mode;
        lastEye = eye;
        lastForward = forward;
    }

    /// <summary>
    /// Ship chunks that count as occluders this frame (see <c>ShipInterior.Occluders</c>), for the occlusion
    /// queries of a later phase; reported by <c>:3d cull</c>.
    /// </summary>
    internal static void NoteOccluders(int chunks, int total) => (occluderChunks, occluderChunksTotal) = (chunks, total);

    /// <summary>Portal traversal on the ship view (<c>:3d portals on|off</c>).</summary>
    internal static bool PortalsEnabled { get; set; } = true;
    private static Matrix? portalViewProjection;
    private static PortalView? portalView, lastPortalView;
    private static readonly Dictionary<BoundingFrustum, PortalView> portalByFrustum = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The portal traversal for this frame's ship camera. Frustums later made for the same view and projection
    /// (with or without the fog far plane) also apply it; other views (nearby interiors) do not.
    /// </summary>
    internal static void SetPortals(Matrix view, Matrix projection, PortalView? traversal)
    {
        portalView = Enabled && PortalsEnabled ? traversal : null;
        portalViewProjection = portalView is null ? null : view * projection;
    }
    // A few distinct cameras per frame at most (the ship, nearby interiors, the exterior).
    // Keyed on the far plane too: FogEnd changes mid-frame for what is seen outside a flooded hull.
    private static readonly List<(Matrix ViewProjection, float? Far, BoundingFrustum Frustum)> cache = [];

    /// <summary>
    /// The frustum for this view and projection, or null when culling is off. With <paramref name="fog"/>, its far
    /// plane is pulled in to <see cref="FogEnd"/>; pass false for geometry whose shader fogs differently (the rock).
    /// </summary>
    internal static BoundingFrustum? For(Matrix view, Matrix projection, bool fog = true)
    {
        if (!Enabled) { return null; }
        Matrix viewProjection = view * projection;
        float? far = fog ? FogEnd : null;
        foreach ((Matrix key, float? keyFar, BoundingFrustum frustum) in cache)
        {
            if (key == viewProjection && keyFar == far) { return frustum; }
        }
        Matrix culling = far is { } end ? view * WithFar(projection, end) : viewProjection;
        // A new instance each time: a holder of an earlier frustum must not see it change.
        var created = new BoundingFrustum(culling);
        if (portalView is not null && portalViewProjection == viewProjection) { portalByFrustum[created] = portalView; }
        if (OcclusionCull.AppliesTo(viewProjection)) { occlusionFrustums.Add(created); }
        if (cache.Count >= 8) { cache.RemoveAt(0); }
        cache.Add((viewProjection, far, created));
        return created;
    }

    /// <summary>A right-handed perspective projection with its far plane moved nearer; others are returned as is.</summary>
    internal static Matrix WithFar(Matrix projection, float far)
    {
        if (projection.M34 != -1f || projection.M44 != 0f || projection.M33 == 0f) { return projection; }
        // CreatePerspectiveFieldOfView: M33 = f / (n - f), M43 = n f / (n - f).
        float near = projection.M43 / projection.M33;
        float currentFar = projection.M33 * near / (1f + projection.M33);
        if (!(far > near) || far >= currentFar) { return projection; }
        projection.M33 = far / (near - far);
        projection.M43 = near * far / (near - far);
        return projection;
    }

    private static long testTicks, lastTestTicks, sceneTicks, lastSceneTicks;
    private static int scanned, lastScanned, recorded, reused;
    private static long recordTicks;
    /// <summary>Stock draw recording last frame (see EntitySprites.Record): items recorded, reused from the cache, time.</summary>
    internal static void NoteRecords(int fresh, int cached, long ticks) => (recorded, reused, recordTicks) = (fresh, cached, ticks);
    /// <summary>Profiling for spatial indexing: time and items spent walking every entity to find the drawn ones.</summary>
    internal static void NoteScene(long ticks, int items) { sceneTicks += ticks; scanned += items; }
    private static double Ms(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    /// <summary>
    /// Frustum, then portal, then (with a <paramref name="key"/>, on the ship camera) occlusion culling.
    /// Boxes sharing a key are queried together; see <see cref="OcclusionCull"/>.
    /// </summary>
    /// <param name="portals">False for things standing in a doorway or hatch between rooms (door and hatch models),
    /// which lie in the gap between room boxes and would otherwise count as outside every room.</param>
    internal static bool Visible(BoundingFrustum? frustum, in BoundingBox box, Kind kind, object? key = null, bool portals = true)
    {
        if (frustum is null) { return true; }
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            if (!VisibleBox(frustum, box, kind, portals)) { return false; }
            if (key is not null && occlusionFrustums.Contains(frustum) && OcclusionCull.Hidden(key, box))
            {
                occluded[(int)kind]++;
                return false;
            }
            return true;
        }
        finally { testTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start; }
    }

    private static bool VisibleBox(BoundingFrustum frustum, in BoundingBox box, Kind kind, bool usePortals = true)
    {
        tested[(int)kind]++;
        if (frustum.Contains(box) == ContainmentType.Disjoint)
        {
            culled[(int)kind]++;
            return false;
        }
        if (usePortals && portalByFrustum.TryGetValue(frustum, out PortalView? portals) && !portals.Visible(box))
        {
            portalCulled[(int)kind]++;
            return false;
        }
        return true;
    }

    internal static bool Visible(BoundingFrustum? frustum, in BoundingSphere sphere, Kind kind, object? key = null)
    {
        if (frustum is null) { return true; }
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            if (!VisibleSphere(frustum, sphere, kind)) { return false; }
            if (key is not null && occlusionFrustums.Contains(frustum) && OcclusionCull.Hidden(key, BoundingBox.CreateFromSphere(sphere)))
            {
                occluded[(int)kind]++;
                return false;
            }
            return true;
        }
        finally { testTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start; }
    }

    private static bool VisibleSphere(BoundingFrustum frustum, in BoundingSphere sphere, Kind kind)
    {
        tested[(int)kind]++;
        if (frustum.Contains(sphere) == ContainmentType.Disjoint)
        {
            culled[(int)kind]++;
            return false;
        }
        if (portalByFrustum.TryGetValue(frustum, out PortalView? portals) && !portals.Visible(BoundingBox.CreateFromSphere(sphere)))
        {
            portalCulled[(int)kind]++;
            return false;
        }
        return true;
    }

    /// <summary>The axis-aligned box around a model-space box placed by <paramref name="world"/>.</summary>
    internal static BoundingBox Transform(Vector3 min, Vector3 max, in Matrix world)
    {
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = new((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
            Vector3 p = Vector3.Transform(corner, world);
            lo = Vector3.Min(lo, p);
            hi = Vector3.Max(hi, p);
        }
        return new BoundingBox(lo, hi);
    }

    private static readonly System.Diagnostics.Stopwatch frameTimer = new();
    private static readonly double[] frameTimes = new double[60];
    private static int frameIndex, frameSamples;

    /// <summary>Ends the 3D ship frame's CPU timing (see <see cref="Describe"/>).</summary>
    internal static void EndFrame()
    {
        if (!frameTimer.IsRunning) { return; }
        frameTimer.Stop();
        frameTimes[frameIndex] = frameTimer.Elapsed.TotalMilliseconds;
        frameIndex = (frameIndex + 1) % frameTimes.Length;
        frameSamples = Math.Min(frameSamples + 1, frameTimes.Length);
    }

    /// <summary>Starts a frame: the previous frame's counts become the reported ones.</summary>
    internal static void BeginFrame()
    {
        frameTimer.Restart();
        Array.Copy(tested, lastTested, Kinds);
        Array.Copy(culled, lastCulled, Kinds);
        Array.Copy(portalCulled, lastPortalCulled, Kinds);
        Array.Copy(occluded, lastOccluded, Kinds);
        Array.Clear(occluded);
        occlusionFrustums.Clear();
        Array.Clear(tested);
        Array.Clear(culled);
        Array.Clear(portalCulled);
        (lastTestTicks, lastSceneTicks, lastScanned) = (testTicks, sceneTicks, scanned);
        testTicks = sceneTicks = 0;
        scanned = 0;
        cache.Clear();
        portalByFrustum.Clear();
        lastPortalView = portalView;
        portalView = null;
        portalViewProjection = null;
    }

    internal static string Describe()
    {
        double average = frameSamples == 0 ? 0 : frameTimes.Take(frameSamples).Average();
        string timing = FormattableString.Invariant($" 3D ship frame CPU time {average:F2} ms (mean of {frameSamples} frames).");
        if (!Enabled) { return "Frustum culling off." + timing; }
        string fog = FogEnd is { } end ? FormattableString.Invariant($" Fog far plane {end:F1} m.") : " No fog far plane.";
        var parts = new List<string>(Kinds);
        for (int k = 0; k < Kinds; k++)
        {
            parts.Add($"{KindNames[k]} {lastCulled[k]}+{lastPortalCulled[k]}+{lastOccluded[k]}/{lastTested[k]}");
        }
        string portals = !PortalsEnabled ? " Portal culling off." : lastPortalView is null
            ? " Portal culling idle (eye outside the hulls)." : $" Portals: {lastPortalView.Describe()}.";
        string mode = $" Camera {Mode}; {CutEpoch} cuts, last: {lastCut}. Occluders: {occluderChunks}/{occluderChunksTotal} ship chunks" +
            (Mode == CameraMode.Interior ? "." : ", terrain.");
        timing += FormattableString.Invariant($" Last frame: culling tests {Ms(lastTestTicks):F3} ms; entity scan {Ms(lastSceneTicks):F2} ms over {lastScanned} items; stock draws recorded {recorded} ({Ms(recordTicks):F2} ms), reused {reused}.");
        timing = OcclusionCull.Describe() + timing;
        return $"Frustum culling on. Culled last frame (frustum+portal+occlusion/tested): {string.Join(", ", parts)}." + portals + fog + mode + timing;
    }
}
