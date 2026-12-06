using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// The ship's rooms as a visibility graph (occlusion plan, phase 3): one node per hull plus an
/// <see cref="Exterior"/> node for the sea, joined by portals. A portal is a 3D quad an observer can see
/// through: a gap between two hulls (wall doorway or deck hatch), a gap with only one hull (it opens to the
/// sea), a glazed pane in a back wall, an end window, or a hull breach. Rooms are the hull rectangles of the
/// 2D plane extruded to the room depth. Rendering only: built from <see cref="ShipLayout"/>, nothing here
/// feeds simulation. Portal traversal (phase 4) walks this graph.
/// </summary>
internal sealed class RoomGraph
{
    internal enum PortalKind { Doorway, Hatch, ExteriorGap, Window, EndWindow, Hole, Seam }

    /// <summary>
    /// An opening between two nodes. <see cref="Corners"/> outline it: a quad for doors, windows and seams, the
    /// eight corners of a box for a wall hole (which may show on several faces). <see cref="Source"/> is the stock
    /// gap, for door state.
    /// </summary>
    internal sealed record Portal(int A, int B, PortalKind Kind, Vector3[] Corners, BoundingBox Bounds, Func<float>? Open, string Label,
        ShipPortal? Source = null)
    {
        /// <summary>Passable: doors while any part is open; gaps without a door always.</summary>
        internal bool IsOpen => Open is null || Open() > 0.01f;
        internal int Other(int node) => node == A ? B : A;

        /// <summary>
        /// Whether the opening shows what is behind it this frame, as drawn: the door panel's actual position (it
        /// slides after the door state changes), holes in a damaged or broken panel, and panels that are see-through
        /// anyway (windowed doors, duct grates, anything not a plain door or hatch). Any read failure counts as open.
        /// </summary>
        internal bool SeeThrough
        {
            get
            {
                if (Open is null || !OpaquePanel) { return true; }
                try
                {
                    if (Source?.Holes?.Invoke() == true) { return true; }
                    // The panel as drawn (ShipInterior.VisualOpen reads the same values), and the stock state too, so
                    // a door counts from the first frame it opens until its panel is fully shut, sliver included.
                    const float shut = 0.0005f;
                    return Open() > shut || (Source?.PanelOpen?.Invoke() ?? 0f) > shut;
                }
                catch (Exception) { return true; }
            }
        }

        private bool OpaquePanel =>
            (Label.Contains("door", StringComparison.OrdinalIgnoreCase) || Label.Contains("hatch", StringComparison.OrdinalIgnoreCase)) &&
            !Label.Contains("window", StringComparison.OrdinalIgnoreCase) && !Label.Contains("glass", StringComparison.OrdinalIgnoreCase);
    }

    private const float Margin = 0.08f;
    private readonly ShipCell[] cells;
    private readonly BoundingBox[] boxes;
    private readonly List<Portal> fixedPortals = [];
    private readonly List<Portal> holePortals = [];
    private readonly List<Portal>[] adjacency;
    private RoomRect[] holeKey = [];
    private readonly float halfDepthForHoles;

    /// <summary>The sea node: everything outside every hull.</summary>
    internal int Exterior => cells.Length;
    internal int RoomCount => cells.Length;
    internal IReadOnlyList<ShipCell> Cells => cells;
    internal IReadOnlyList<BoundingBox> RoomBoxes => boxes;
    internal IEnumerable<Portal> Portals => fixedPortals.Concat(holePortals);
    internal IReadOnlyList<Portal> PortalsOf(int node) => adjacency[node];

    internal RoomGraph(ShipLayout layout, IEnumerable<ShipEndWindow> endWindows, IEnumerable<ShipInterior.HullSeam> seams,
        float halfDepth, float windowHalfDepth)
    {
        cells = layout.Cells;
        float depth = halfDepth + ShipInterior.ShellThickness;
        boxes = cells.Select(c => new BoundingBox(new Vector3(c.Bounds.Left, c.Bounds.Bottom, -depth),
            new Vector3(c.Bounds.Right, c.Bounds.Top, depth))).ToArray();
        adjacency = Enumerable.Range(0, cells.Length + 1).Select(_ => new List<Portal>()).ToArray();
        var index = new Dictionary<ShipCell, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < cells.Length; i++) { index[cells[i]] = i; }

        foreach (ShipPortal gap in layout.Portals)
        {
            int[] linked = gap.Cells.Select(c => index.TryGetValue(c, out int i) ? i : -1).Where(i => i >= 0).Distinct().ToArray();
            if (linked.Length == 0) { continue; }
            int a = linked[0], b = linked.Length > 1 ? linked[1] : Exterior;
            RoomRect r = gap.Bounds;
            // WallGap: the gap joins side-by-side hulls, so it stands in a wall (x = const); else it is in a deck.
            Vector3[] quad = gap.WallGap
                ? Quad(new(r.MidX, r.Bottom, -halfDepth), new(r.MidX, r.Bottom, halfDepth), new(r.MidX, r.Top, halfDepth), new(r.MidX, r.Top, -halfDepth))
                : Quad(new(r.Left, r.Top - r.Height / 2, -halfDepth), new(r.Right, r.Top - r.Height / 2, -halfDepth),
                    new(r.Right, r.Top - r.Height / 2, halfDepth), new(r.Left, r.Top - r.Height / 2, halfDepth));
            PortalKind kind = b == Exterior ? PortalKind.ExteriorGap : gap.WallGap ? PortalKind.Doorway : PortalKind.Hatch;
            Add(fixedPortals, new Portal(a, b, kind, quad, Box(quad), gap.OpenFraction, gap.Kind ?? "gap", gap));
        }
        for (int i = 0; i < cells.Length; i++)
        {
            foreach (RoomRect pane in layout.Walls.ExteriorPanes(cells[i]))
            {
                Vector3[] quad = Quad(new(pane.Left, pane.Bottom, -halfDepth), new(pane.Right, pane.Bottom, -halfDepth),
                    new(pane.Right, pane.Top, -halfDepth), new(pane.Left, pane.Top, -halfDepth));
                Add(fixedPortals, new Portal(i, Exterior, PortalKind.Window, quad, Box(quad), null, "window"));
            }
        }
        foreach (ShipEndWindow window in endWindows)
        {
            if (!index.TryGetValue(window.Cell, out int i)) { continue; }
            Vector3 At(float along, float z) => window.Vertical ? new(window.Position, along, z) : new(along, window.Position, z);
            Vector3[] quad = Quad(At(window.From, -windowHalfDepth), At(window.From, windowHalfDepth),
                At(window.To, windowHalfDepth), At(window.To, -windowHalfDepth));
            Add(fixedPortals, new Portal(i, Exterior, PortalKind.EndWindow, quad, Box(quad), null, "end window"));
        }
        foreach (ShipInterior.HullSeam seam in seams)
        {
            int[] linked = seam.Cells.Select(c => index.TryGetValue(c, out int i) ? i : -1).Where(i => i >= 0).Distinct().ToArray();
            if (linked.Length == 0) { continue; }
            int a = linked[0], b = linked.Length > 1 ? linked[1] : Exterior;
            float p = seam.Position;
            Vector3[] quad = seam.Vertical
                ? Quad(new(p, seam.From, -halfDepth), new(p, seam.From, halfDepth), new(p, seam.To, halfDepth), new(p, seam.To, -halfDepth))
                : Quad(new(seam.From, p, -halfDepth), new(seam.To, p, -halfDepth), new(seam.To, p, halfDepth), new(seam.From, p, halfDepth));
            Add(fixedPortals, new Portal(a, b, PortalKind.Seam, quad, Box(quad), null, "seam"));
        }
        halfDepthForHoles = halfDepth;
    }

    /// <summary>
    /// Replaces the wall-hole portals when the set of holed wall sections changed (cheap when it did not). The hull
    /// damage shader can cut holes in the side walls and decks near a damaged section and in the front wall a little
    /// further out (<see cref="HullDamage.HoleReach"/>), so each section becomes a box that joins every room it touches
    /// to each other and to the sea, whether the wall is an outer hull or between two rooms.
    /// </summary>
    internal void UpdateHoles(IReadOnlyList<RoomRect>? sections)
    {
        RoomRect[] key = sections?.ToArray() ?? [];
        if (key.SequenceEqual(holeKey)) { return; }
        holeKey = key;
        foreach (Portal old in holePortals)
        {
            adjacency[old.A].Remove(old);
            adjacency[old.B].Remove(old);
        }
        holePortals.Clear();
        float z = halfDepthForHoles + ShipInterior.ShellThickness + 0.05f, reach = HullDamage.HoleReach;
        var touched = new List<int>();
        foreach (RoomRect r in key)
        {
            var box = new BoundingBox(new Vector3(r.Left - reach, r.Bottom - reach, -z), new Vector3(r.Right + reach, r.Top + reach, z));
            Vector3[] corners = box.GetCorners();
            touched.Clear();
            for (int i = 0; i < cells.Length; i++)
            {
                if (boxes[i].Intersects(box)) { touched.Add(i); }
            }
            touched.Add(Exterior);
            for (int i = 0; i < touched.Count; i++)
            for (int j = i + 1; j < touched.Count; j++)
            {
                Add(holePortals, new Portal(touched[i], touched[j], PortalKind.Hole, corners, box, null, "wall hole"));
            }
        }
    }

    /// <summary>The room containing a point (a few centimetres of slack at the walls), else <see cref="Exterior"/>.</summary>
    internal int RoomAt(Vector3 point, float slack = Margin)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            RoomRect r = cells[i].Bounds;
            if (point.X >= r.Left - slack && point.X <= r.Right + slack && point.Y >= r.Bottom - slack && point.Y <= r.Top + slack &&
                MathF.Abs(point.Z) <= boxes[i].Max.Z + slack)
            {
                return i;
            }
        }
        return Exterior;
    }

    /// <summary>
    /// The rooms a box overlaps. A box that also pokes outside every hull (hull plating, an exterior prop, a
    /// creature at a window) adds <see cref="Exterior"/>, so an object is visible if any of its nodes is.
    /// </summary>
    internal void NodesOverlapping(in BoundingBox box, List<int> result)
    {
        result.Clear();
        float covered = 0f;
        for (int i = 0; i < cells.Length; i++)
        {
            if (!boxes[i].Intersects(box)) { continue; }
            result.Add(i);
            Vector3 lo = Vector3.Max(boxes[i].Min, box.Min), hi = Vector3.Min(boxes[i].Max, box.Max);
            covered += MathF.Max(0f, hi.X - lo.X) * MathF.Max(0f, hi.Y - lo.Y) * MathF.Max(0f, hi.Z - lo.Z);
        }
        Vector3 size = box.Max - box.Min;
        float volume = MathF.Max(size.X, 1e-4f) * MathF.Max(size.Y, 1e-4f) * MathF.Max(size.Z, 1e-4f);
        // Rooms do not overlap one another, so less coverage than the box's volume means part of it is outside.
        if (covered < volume * 0.999f) { result.Add(Exterior); }
    }

    /// <summary>Nodes reachable from <paramref name="start"/> through open portals, ignoring the view (for checks).</summary>
    internal HashSet<int> Reachable(int start)
    {
        var seen = new HashSet<int> { start };
        var queue = new Queue<int>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            int node = queue.Dequeue();
            foreach (Portal portal in adjacency[node])
            {
                int next = portal.Other(node);
                if (portal.IsOpen && seen.Add(next)) { queue.Enqueue(next); }
            }
        }
        return seen;
    }

    /// <summary>Hulls can share a name (a room split into several hulls), so the index is part of it.</summary>
    internal string Name(int node) => node == Exterior ? "exterior" : $"{cells[node].Name}#{node}";

    internal string Describe(Vector3 eye)
    {
        List<Portal> all = Portals.ToList();
        int room = RoomAt(eye);
        HashSet<int> reach = Reachable(room);
        string kinds = string.Join(", ", Enum.GetValues<PortalKind>().Select(k => $"{all.Count(p => p.Kind == k)} {k}"));
        string here = string.Join(", ", adjacency[room].Select(p =>
            $"{p.Label} to {Name(p.Other(room))} ({(p.IsOpen ? "open" : "closed")})"));
        return $"Rooms: {cells.Length} hulls + exterior, {all.Count} portals ({kinds}); {all.Count(p => p.IsOpen)} open. " +
            $"Eye in {Name(room)}; its portals: {(here.Length == 0 ? "none" : here)}. " +
            $"Reachable through open portals: {reach.Count} nodes{(reach.Contains(Exterior) ? " including the exterior" : "")}.";
    }

    /// <summary>One line per room and portal, for the test log.</summary>
    internal IEnumerable<string> Dump()
    {
        for (int i = 0; i < cells.Length; i++)
        {
            RoomRect r = cells[i].Bounds;
            yield return FormattableString.Invariant($"room {Name(i)}: x {r.Left:F2}..{r.Right:F2}, y {r.Bottom:F2}..{r.Top:F2}, {adjacency[i].Count} portals");
        }
        foreach (Portal p in Portals)
        {
            Vector3 lo = p.Bounds.Min, hi = p.Bounds.Max;
            yield return FormattableString.Invariant(
                $"portal {p.Kind} '{p.Label}' {Name(p.A)} <-> {Name(p.B)} {(p.IsOpen ? "open" : "closed")}: ({lo.X:F2}, {lo.Y:F2}, {lo.Z:F2})..({hi.X:F2}, {hi.Y:F2}, {hi.Z:F2})");
        }
    }

    private void Add(List<Portal> list, Portal portal)
    {
        list.Add(portal);
        adjacency[portal.A].Add(portal);
        if (portal.B != portal.A) { adjacency[portal.B].Add(portal); }
    }

    private static Vector3[] Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) => [a, b, c, d];

    private static BoundingBox Box(Vector3[] corners) => BoundingBox.CreateFromPoints(corners);
}
