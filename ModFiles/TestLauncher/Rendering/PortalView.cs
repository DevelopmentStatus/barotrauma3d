using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Clipped portal traversal (occlusion plan, phase 4). Starting in the room or rooms that hold the eye with the
/// whole screen, each see-through portal's quad is projected to the screen and clipped to the region its room
/// is seen through; the result is the region the next room is seen through. Regions are axis-aligned rectangles
/// in normalised device coordinates, and a room reached along several paths keeps their union, so the test is
/// conservative: it never hides something the stock walls would not hide.
/// An object is visible when its projected box overlaps the region of a node it touches (a room, or the sea for
/// anything partly outside the hulls). Anything that crosses the near plane counts as covering the whole screen.
/// </summary>
internal sealed class PortalView
{
    private readonly struct Rect(float minX, float minY, float maxX, float maxY)
    {
        internal readonly float MinX = minX, MinY = minY, MaxX = maxX, MaxY = maxY;
        internal static Rect Screen => new(-1f, -1f, 1f, 1f);
        internal bool Empty => MinX >= MaxX || MinY >= MaxY;
        internal Rect Intersect(Rect o) => new(MathF.Max(MinX, o.MinX), MathF.Max(MinY, o.MinY), MathF.Min(MaxX, o.MaxX), MathF.Min(MaxY, o.MaxY));
        internal Rect Union(Rect o) => new(MathF.Min(MinX, o.MinX), MathF.Min(MinY, o.MinY), MathF.Max(MaxX, o.MaxX), MathF.Max(MaxY, o.MaxY));
        internal bool Contains(Rect o) => o.MinX >= MinX && o.MinY >= MinY && o.MaxX <= MaxX && o.MaxY <= MaxY;
        internal bool Overlaps(Rect o) => o.MinX < MaxX && o.MaxX > MinX && o.MinY < MaxY && o.MaxY > MinY;
    }

    private readonly RoomGraph graph;
    private readonly Matrix viewProjection;
    private readonly Rect?[] region;
    private readonly List<int> scratch = [];
    private readonly Vector3[] corners = new Vector3[8];

    internal int RoomsReached { get; }
    internal int PortalsPassed { get; }
    internal bool ExteriorReached => region[graph.Exterior].HasValue;

    private PortalView(RoomGraph graph, Matrix viewProjection, IReadOnlyList<int> start)
    {
        this.graph = graph;
        this.viewProjection = viewProjection;
        region = new Rect?[graph.RoomCount + 1];
        var queue = new Queue<int>();
        foreach (int node in start)
        {
            region[node] = Rect.Screen;
            queue.Enqueue(node);
        }
        // Each pop either grows a region or is the first visit, and regions only grow, so this ends quickly;
        // the cap is a guard against float noise making a region creep.
        int budget = 64 + 16 * graph.Portals.Count();
        int passed = 0;
        while (queue.Count > 0 && budget-- > 0)
        {
            int node = queue.Dequeue();
            Rect through = region[node]!.Value;
            foreach (RoomGraph.Portal portal in graph.PortalsOf(node))
            {
                if (!SeeThrough(portal)) { continue; }
                int next = portal.Other(node);
                Rect seen = Project(portal.Corners).Intersect(through);
                if (seen.Empty) { continue; }
                passed++;
                if (region[next] is { } known)
                {
                    if (known.Contains(seen)) { continue; }
                    seen = known.Union(seen);
                }
                region[next] = seen;
                queue.Enqueue(next);
            }
        }
        RoomsReached = region.Take(graph.RoomCount).Count(r => r.HasValue);
        PortalsPassed = passed;
    }

    private const float StartSlack = 0.75f;

    /// <summary>The traversal from the rooms holding the eye, or null when the eye is outside every hull.</summary>
    internal static PortalView? From(RoomGraph graph, Vector3 eye, Matrix view, Matrix projection)
    {
        var start = new List<int>();
        for (int i = 0; i < graph.RoomCount; i++)
        {
            // Inside the room box with slack, so an eye near a wall or deck starts on both sides. A portal seen edge-on
            // from close by (the eye level with a stair opening's deck) projects to a sliver and would let almost
            // nothing through, so every room within StartSlack of the eye starts fully visible.
            BoundingBox box = graph.RoomBoxes[i];
            if (eye.X >= box.Min.X - StartSlack && eye.X <= box.Max.X + StartSlack &&
                eye.Y >= box.Min.Y - StartSlack && eye.Y <= box.Max.Y + StartSlack &&
                eye.Z >= box.Min.Z && eye.Z <= box.Max.Z)
            {
                start.Add(i);
            }
        }
        return start.Count == 0 ? null : new PortalView(graph, view * projection, start);
    }

    /// <summary>
    /// Doors and hatches block the view only while shut; windowed doors, duct grates and anything else whose
    /// panel may be see-through count as always open.
    /// </summary>
    internal static bool SeeThrough(RoomGraph.Portal portal) => portal.SeeThrough;

    internal bool Visible(in BoundingBox box)
    {
        graph.NodesOverlapping(box, scratch);
        Rect? projected = null;
        foreach (int node in scratch)
        {
            if (region[node] is not { } seen) { continue; }
            projected ??= ProjectBox(box);
            if (seen.Overlaps(projected.Value)) { return true; }
        }
        return false;
    }

    private Rect ProjectBox(in BoundingBox box)
    {
        for (int i = 0; i < 8; i++)
        {
            corners[i] = new Vector3((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z);
        }
        return Project(corners);
    }

    private Rect Project(Vector3[] points)
    {
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        int behind = 0;
        foreach (Vector3 p in points)
        {
            Vector4 clip = Vector4.Transform(new Vector4(p, 1f), viewProjection);
            if (clip.W <= 0.02f) { behind++; continue; }
            float x = clip.X / clip.W, y = clip.Y / clip.W;
            minX = MathF.Min(minX, x); maxX = MathF.Max(maxX, x);
            minY = MathF.Min(minY, y); maxY = MathF.Max(maxY, y);
        }
        // Wholly behind the eye: nothing of it is on screen. Partly: it may wrap around the view, so assume all of it.
        if (behind == points.Length) { return new Rect(0f, 0f, 0f, 0f); }
        if (behind > 0) { return Rect.Screen; }
        return new Rect(minX, minY, maxX, maxY).Intersect(Rect.Screen);
    }

    internal string Describe() =>
        $"{RoomsReached}/{graph.RoomCount} rooms reached{(ExteriorReached ? " and the exterior" : "")}, {PortalsPassed} portal passes";
}
