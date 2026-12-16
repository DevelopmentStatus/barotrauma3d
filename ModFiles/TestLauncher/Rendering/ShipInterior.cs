using System.Globalization;
using Barotrauma3D.VisualConstraints;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

internal sealed class ShipInterior : IDisposable
{
    /// <summary>
    /// Half the rooms' depth (front to back) in metres: the side walls stand at ±HalfDepth. The 2D game has no
    /// depth; <c>:3d roomdepth</c> changes it and rebuilds the ship. Wall-mounted props sit on the back wall.
    /// </summary>
    internal static float HalfDepth { get; set; } = 2.2f;
    /// <summary>
    /// Depth of the ladder rails' centre line: inside the hatch opening, flush against its back edge, so a ladder
    /// climbs up through the hole instead of through the solid floor and ceiling beside it. The hatch's hole is
    /// ±0.44 m (Hatch_Watertight, build_prop_hatch.py INNER); 0.44 less the rail radius (0.028) and a 1.2 cm gap.
    /// The climbing view already moves to the hole's centre (depth 0), so the rungs are in arm's reach in front of it.
    /// </summary>
    internal const float LadderDepth = -0.40f;
    internal const float LadderYaw = -MathHelper.PiOver2;
    private const float PortalHalfDepth = 1.02f;
    private const float EdgeTolerance = 0.035f;

    private const float SideOffset = 0.01f;

    /// <summary>
    /// How far the outer skin of the hull stands outside its room faces, in metres. The walls and decks on the hull's
    /// outline and the back and front walls get a second, outward face this far out, so from outside the hull reads as
    /// solid plate instead of the back of a room's wall with its posters and pipes showing through it.
    /// </summary>
    internal const float ShellThickness = 0.12f;

    /// <summary>How far grime decals stand off the face they dirty, in metres.</summary>
    private const float GrimeLift = 0.006f;

    /// <summary>
    /// How far grime stands off the front wall: under the front-wall decor (EntitySprites.DecorLift starts at 3 mm), so
    /// pipes and panels copied there stay clean.
    /// </summary>
    private const float FrontGrimeLift = 0.0015f;

    /// <summary>How much decal area is scattered per square metre of a grimy face; overlaps build up the layers.</summary>
    private const float GrimeCoverage = 0.7f;

    /// <summary>How opaque the grime stamps draw, so stacked stains darken gradually instead of going black.</summary>
    private const float GrimeAlpha = 0.85f;

    /// <summary>The outer skin is the same plate in the sea's shade, away from the room lights.</summary>
    private const float ShellShade = 0.5f;

    private readonly ShipLayout layout;
    private readonly Func<double> itemMotionTime;
    private readonly List<Batch> batches = [];
    private readonly List<Traversal> traversalBatches = [];
    private readonly List<(MeshBuffers Mesh, Texture2D Texture, Vector2 LightPoint)> grimeBatches = [];
    private readonly List<Panel> panels = [];
    private readonly List<RaySurface> solidSurfaces = [];
    private readonly List<HullOccluder> beamOccluders = [];
    private readonly List<ItemSurface> ladderSurfaces = [];
    private readonly List<DoorButton> doorButtons = [];
    private readonly Dictionary<object, Opening> wallDoors = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ShipPortal, Opening> openings = new(ReferenceEqualityComparer.Instance);
    private readonly List<ShipTraversal> modelLadders = [];
    private List<(MeshBuffers Mesh, BoundingBox Bounds)>? ladderShadows;
    private readonly PropModels? props;
    private Texture2D? grate;
    private readonly float doorHalfDepth = PortalHalfDepth, hatchHalfDepth = PortalHalfDepth;
    private readonly List<WeldSeam> welds = [];
    private ShipCell? currentCell;
    private HullDamageEffect? damageShader;
    private HullDamageEffect? plainShadowShader;
    private string? damageFailure;
    private Texture2D? white;
    private Texture2D? endWindowTexture;
    private PropQuadBatch? endWindowBatch;
    private readonly HashSet<ShipEndWindow> endWindows = [];
    private readonly List<Vector2[]> curvedPanes = [];
    private readonly float windowHalfDepth = HalfDepth * 0.68f;

    internal ShipInterior(GraphicsDevice graphics, ShipLayout layout, int screenWidth, int screenHeight, Func<double> itemMotionTime)
    {
        this.layout = layout;
        this.itemMotionTime = itemMotionTime;
        long timer = System.Diagnostics.Stopwatch.GetTimestamp();
        Grid = new LightGrid(layout, screenWidth, screenHeight);
        double gridMs = System.Diagnostics.Stopwatch.GetElapsedTime(timer).TotalMilliseconds;
        timer = System.Diagnostics.Stopwatch.GetTimestamp();
        // 3D door/hatch frames fill the wall or deck cut, so the cut narrows to the frame's width.
        props = PropModels.TryCreate(graphics);
        TestLog.Write(FormattableString.Invariant(
            $"Build timing: light grid {gridMs:F0} ms, prop models {System.Diagnostics.Stopwatch.GetElapsedTime(timer).TotalMilliseconds:F0} ms."));
        if (props?.Get("Door_Frame") is { } doorFrame) { doorHalfDepth = doorFrame.Max.X; }
        if (props?.Get("Hatch_Frame") is { } hatchFrame) { hatchHalfDepth = hatchFrame.Max.Z; }
        var geometry = new Dictionary<Material, SurfaceMesh>();
        var grime = new Dictionary<(ShipCell Cell, Texture2D Texture), SurfaceMesh>();
        var boundaries = new Dictionary<Plane, List<Span>>();

        // Where rooms poke out past rounded glass, their back and front walls and trim are cut away (see Flat).
        RoomRect[] cutAway = layout.CurvedGlass.SelectMany(glass => glass.Outside).ToArray();
        foreach (ShipCell cell in layout.Cells)
        {
            RoomRect r = cell.Bounds;
            var lit = new LightAnchor(Grid, r);
            Vector3 length = new(r.Width, 0, 0);
            Vector3 height = new(0, r.Height, 0);
            bool hasOpening = layout.Walls.HasExteriorOpening(cell);
            if (hasOpening)
            {
                // The panes still bound the room for camera collision and interaction rays.
                solidSurfaces.Add(new RaySurface(new(r.Left, r.Bottom, -HalfDepth), length, height));
            }
            foreach (WallSurface section in layout.Walls.Surfaces(cell, front: false))
            {
                RoomRect wall = section.Bounds;
                Flat(section.Sprite, new Vector3(0.86f, 0.82f, 0.75f), wall, -HalfDepth, 1.9f, 2.5f, lit, solid: !hasOpening);
                Flat(section.Sprite, new Vector3(0.86f, 0.82f, 0.75f) * ShellShade, wall, -HalfDepth - ShellThickness,
                    1.9f, 2.5f, lit, solid: false);
            }
            // The wall facing the props reads a blurred lightmap; see ShipLighting.SoftTexture.
            foreach (WallSurface section in layout.Walls.Surfaces(cell, front: true))
            {
                RoomRect wall = section.Bounds;
                Flat(section.Sprite, new Vector3(0.80f, 0.77f, 0.71f), wall, HalfDepth, 1.9f, 2.5f, lit, mirror: true, soft: true);
                Flat(section.Sprite, new Vector3(0.86f, 0.82f, 0.75f) * ShellShade, wall, HalfDepth + ShellThickness,
                    1.9f, 2.5f, lit, mirror: true, solid: false);
                // The back wall carries the designer's own decals; the front wall gets the scattered stains.
                Scatter(cell, new Vector3(0, 0, HalfDepth - FrontGrimeLift), Vector3.UnitX, Vector3.UnitY,
                    wall.Left, wall.Right, wall.Bottom, wall.Top,
                    HashCode.Combine(cell.Id, 'F', Tick(wall.Left), Tick(wall.Bottom)));
            }

            float trimHeight = MathF.Min(0.23f, r.Height / 5);
            foreach (int sign in new[] { -1, 1 })
            {
                float z = sign * (HalfDepth - 0.005f);
                // A trim edges its floor or ceiling: where that edge is open behind rounded glass, the trim goes too.
                Flat(layout.Trim, new Vector3(0.88f, 0.82f, 0.70f), new RoomRect(r.Left, r.Bottom + trimHeight, r.Width, trimHeight), z,
                    1.65f, trimHeight, lit, mirror: sign > 0, soft: sign > 0, holes: OpenAlong(cell, r.Bottom, r.Bottom + trimHeight).Concat(CoveredAlong(cell, r.Bottom, r.Bottom + trimHeight)));
                Flat(layout.Trim, new Vector3(0.74f, 0.75f, 0.76f), new RoomRect(r.Left, r.Top, r.Width, trimHeight), z,
                    1.65f, trimHeight, lit, mirror: sign > 0, soft: sign > 0, holes: OpenAlong(cell, r.Top, r.Top).Concat(CoveredAlong(cell, r.Top - trimHeight, r.Top)));
            }

            AddBoundary(new Plane(true, Tick(r.Left)), new Span(cell, r.Bottom, r.Top));
            AddBoundary(new Plane(true, Tick(r.Right)), new Span(cell, r.Bottom, r.Top));
            AddBoundary(new Plane(false, Tick(r.Bottom)), new Span(cell, r.Left, r.Right));
            AddBoundary(new Plane(false, Tick(r.Top)), new Span(cell, r.Left, r.Right));
        }

        foreach ((Plane plane, List<Span> spans) in boundaries)
        {
            ShipEndWindow[] windows = layout.EndWindows
                .Where(window => window.Vertical == plane.Vertical && Tick(window.Position) == plane.Coordinate).ToArray();
            OpenEdge[] opened = layout.OpenEdges
                .Where(open => open.Vertical == plane.Vertical && Tick(open.Position) == plane.Coordinate).ToArray();
            var cuts = layout.Portals
                .Where(portal => portal.WallGap == plane.Vertical && TouchesPlane(portal.Bounds, plane))
                .SelectMany(portal => spans.Where(span => portal.Cells.Contains(span.Cell))
                    .Select(span => Clip(portal, span, plane)))
                .Where(cut => cut.To - cut.From > EdgeTolerance).ToArray();
            // Adjacent openings can have a narrow gap between their hull rectangles even where
            // the module has no deck structure. Use structural spans to keep the real landings.
            Cut[] openDeckCuts = plane.Vertical ? [] : cuts.Where(cut => cut.Portal.Item is null &&
                cut.Portal.Cells.Length > 1).ToArray();
            RoomRect[] deckSupports = openDeckCuts.Length == 0 ? [] : spans.Select(span => span.Cell.Owner).OfType<object>()
                .Distinct(ReferenceEqualityComparer.Instance).SelectMany(owner => layout.SolidDecks[owner])
                .Where(deck => TouchesPlane(deck, plane)).ToArray();
            RaisedDeck[] landings = plane.Vertical ? [] : layout.RaisedDecks
                .Where(deck => plane.Position > deck.Bounds.Bottom && plane.Position <= deck.Bounds.Top + EdgeTolerance)
                .ToArray();
            var edges = spans.SelectMany(span => new[] { Tick(span.From), Tick(span.To) })
                .Concat(cuts.SelectMany(cut => new[] { Tick(cut.From), Tick(cut.To) }))
                .Concat(windows.SelectMany(window => new[] { Tick(window.From), Tick(window.To) }))
                .Concat(opened.SelectMany(open => new[] { Tick(open.From), Tick(open.To) }))
                .Concat(deckSupports.SelectMany(deck => new[] { Tick(deck.Left), Tick(deck.Right) }))
                .Concat(landings.SelectMany(deck => new[] { Tick(deck.Bounds.Left), Tick(deck.Bounds.Right) }))
                .Distinct().Order().ToArray();

            for (int i = 1; i < edges.Length; i++)
            {
                float from = edges[i - 1] * 0.01f;
                float to = edges[i] * 0.01f;
                float middle = (from + to) / 2;
                Span[] owners = spans.Where(span => middle > span.From && middle < span.To).ToArray();
                if (owners.Length == 0) { continue; }
                int faces = 0;
                Cut? cut = Array.Find(cuts, candidate => candidate.Portal.Item is not null &&
                    middle > candidate.From && middle < candidate.To)
                    ?? Array.Find(cuts, candidate => middle > candidate.From && middle < candidate.To);
                Vector3 tint = plane.Vertical ? new(0.84f, 0.79f, 0.72f) : new(0.73f, 0.74f, 0.73f);
                // A strip of shared wall between a doorway and an edge left open for rounded glass (the lintel over a
                // door between two of the stepped rooms behind the glass) would hang in front of the glass: drop it.
                bool lintelToGlass = cut is null && owners.Length == 2 && layout.OpenEdges.Length > 0 &&
                    ((cuts.Any(c => MathF.Abs(c.To - from) <= EdgeTolerance) && OnOpenEdge(plane, to)) ||
                     (cuts.Any(c => MathF.Abs(c.From - to) <= EdgeTolerance) && OnOpenEdge(plane, from)));
                // Under rounded glass, the stepped rooms' surfaces lose their texture but keep their collision, so the
                // glass reads as one open window. Both faces of a shared wall go, and the plates beside an opening.
                Vector2 at = plane.Vertical ? new(plane.Position, middle) : new(middle, plane.Position);
                if (owners.Any(o => layout.CurvedGlass.Any(glass => glass.Covers(o.Cell, at))))
                {
                    if (cut is null) { solidSurfaces.Add(InvisiblePlate(plane, from, to)); }
                    else if (cut.Portal.OpenFraction is not null)
                    {
                        float side = CutHalfDepth(plane.Vertical);
                        solidSurfaces.Add(InvisiblePlate(plane, from, to, -HalfDepth, -side));
                        solidSurfaces.Add(InvisiblePlate(plane, from, to, side, HalfDepth));
                    }
                    if (cut is not null) { RecordOpening(plane, cut.Portal, from, to); }
                    else { seams.Add(new HullSeam(plane.Vertical, plane.Position, from, to, owners.Select(o => o.Cell).ToArray())); }
                    continue;
                }
                // A wall or deck shared by two hulls gets one face per side, a centimetre into each
                // hull, so each face reads its own room's light. A single face stays on the plane.
                foreach (Span owner in owners)
                {
                    float offset = owners.Length == 1 ? 0f : SideOffset * MathF.Sign(plane.Vertical
                        ? owner.Cell.Bounds.MidX - plane.Position
                        : (owner.Cell.Bounds.Top + owner.Cell.Bounds.Bottom) / 2 - plane.Position);
                    var lit = new LightAnchor(Grid, owner.Cell.Bounds);
                    if (cut is null)
                    {
                        // Stripped of its plate but not its collision: an invisible surface still stops the camera.
                        if (lintelToGlass)
                        {
                            if (owner.Equals(owners[0])) { solidSurfaces.Add(InvisiblePlate(plane, from, to)); }
                            continue;
                        }
                        if (landings.Any(deck => ReferenceEquals(deck.Cell.Owner, owner.Cell.Owner) &&
                            middle > deck.Bounds.Left && middle < deck.Bounds.Right))
                        {
                            continue;
                        }
                        const float hullSeamWidth = 0.35f;
                        if (to - from <= hullSeamWidth && openDeckCuts.Any(opening =>
                            opening.Portal.Cells.Contains(owner.Cell) &&
                            (MathF.Abs(opening.To - from) <= EdgeTolerance || MathF.Abs(opening.From - to) <= EdgeTolerance)) &&
                            !deckSupports.Any(deck => middle > deck.Left && middle < deck.Right))
                        {
                            continue;
                        }
                        // Facing the gap behind rounded glass: no plate; the glass ribbon closes the hull instead.
                        if (owners.Length == 1 && opened.Any(open => ReferenceEquals(open.Cell, owner.Cell) &&
                            middle > open.From && middle < open.To))
                        {
                            solidSurfaces.Add(InvisiblePlate(plane, from, to));
                            continue;
                        }
                        RoomSprite sprite = plane.Vertical || owner.Cell.DirtyDecks ? owner.Cell.Wall : layout.Trim;
                        ShipEndWindow window = Array.Find(windows, pane => ReferenceEquals(pane.Cell, owner.Cell) &&
                            middle > pane.From && middle < pane.To);
                        if (owners.Length == 1 && window.Cell is not null)
                        {
                            endWindows.Add(window);
                            faces++;
                            PlaneSurface(sprite, tint, plane, offset, from, to, -HalfDepth, -windowHalfDepth, lit);
                            PlaneSurface(sprite, tint, plane, offset, from, to, windowHalfDepth, HalfDepth, lit);
                            GrimeSurface(plane, owner, offset, from, to, -HalfDepth, -windowHalfDepth);
                            GrimeSurface(plane, owner, offset, from, to, windowHalfDepth, HalfDepth);
                            ShellSurface(sprite, tint, plane, owner, from, to, -HalfDepth - ShellThickness, -windowHalfDepth, lit);
                            ShellSurface(sprite, tint, plane, owner, from, to, windowHalfDepth, HalfDepth + ShellThickness, lit);
                            // Glazing still stops camera collision and interaction rays.
                            solidSurfaces.Add(plane.Vertical
                                ? new RaySurface(new(plane.Position, from, -windowHalfDepth), new(0, 0, 2 * windowHalfDepth), new(0, to - from, 0))
                                : new RaySurface(new(from, plane.Position, -windowHalfDepth), new(to - from, 0, 0), new(0, 0, 2 * windowHalfDepth)));
                            continue;
                        }
                        faces++;
                        PlaneSurface(sprite, tint, plane, offset, from, to, -HalfDepth, HalfDepth, lit);
                        GrimeSurface(plane, owner, offset, from, to, -HalfDepth, HalfDepth);
                        // Only the hull's outline gets a skin; a wall between two rooms already has a face on each side.
                        if (owners.Length == 1)
                        {
                            ShellSurface(sprite, tint, plane, owner, from, to, -HalfDepth - ShellThickness, HalfDepth + ShellThickness, lit);
                        }
                        continue;
                    }
                    if (cut.Portal.OpenFraction is null)
                    {
                        // A doorless gap to the sea (a wreck's breached hull) is a hole in the wall, not a missing
                        // wall: keep the plate either side of a breach as deep as a doorway, with its outer skin.
                        if (cut.Portal.Cells.Length != 1) { continue; }
                        RoomSprite plate = plane.Vertical || owner.Cell.DirtyDecks ? owner.Cell.Wall : layout.Trim;
                        float breach = CutHalfDepth(plane.Vertical);
                        PlaneSurface(plate, tint, plane, offset, from, to, -HalfDepth, -breach, lit);
                        PlaneSurface(plate, tint, plane, offset, from, to, breach, HalfDepth, lit);
                        GrimeSurface(plane, owner, offset, from, to, -HalfDepth, -breach);
                        GrimeSurface(plane, owner, offset, from, to, breach, HalfDepth);
                        ShellSurface(plate, tint, plane, owner, from, to, -HalfDepth - ShellThickness, -breach, lit);
                        ShellSurface(plate, tint, plane, owner, from, to, breach, HalfDepth + ShellThickness, lit);
                        continue;
                    }
                    float half = CutHalfDepth(plane.Vertical);
                    PlaneSurface(layout.Trim, tint, plane, offset, from, to, -HalfDepth, -half, lit);
                    PlaneSurface(layout.Trim, tint, plane, offset, from, to, half, HalfDepth, lit);
                    GrimeSurface(plane, owner, offset, from, to, -HalfDepth, -half);
                    GrimeSurface(plane, owner, offset, from, to, half, HalfDepth);
                }
                if (cut is not null) { RecordOpening(plane, cut.Portal, from, to); }
                // A stretch of hull edge left without any face (under a stair landing, a seam beside an open
                // deck cut) is an opening with no stock gap; the room graph needs it as a portal.
                else if (faces == 0) { seams.Add(new HullSeam(plane.Vertical, plane.Position, from, to, owners.Select(o => o.Cell).ToArray())); }
            }
        }

        foreach (RaisedDeck deck in layout.RaisedDecks)
        {
            RoomRect b = deck.Bounds;
            float back = -HalfDepth;
            float front = HalfDepth;
            Vector3 length = new(b.Width, 0, 0);
            Vector3 depth = new(0, 0, front - back);
            Vector3 thickness = new(0, b.Height, 0);
            var lit = new LightAnchor(Grid, deck.Cell.Bounds);
            Vector3 topTint = new(0.73f, 0.74f, 0.73f);
            // The top and underside lie flat and the ends stand across the ship: their damage stencil runs along the
            // deck's own faces (a z-plane projection would smear into streaks through the room's depth).
            Surface(layout.Trim, topTint, new(b.Left, b.Top, back), length, depth, 1.65f, 0.73f, lit, face: HullFace.Ledge);
            Surface(layout.Trim, topTint * 0.75f, new(b.Left, b.Bottom, front), length, -depth, 1.65f, 0.73f, lit, face: HullFace.Ledge);

            float tileWidth = b.Height * deck.Edge.Source.Width / deck.Edge.Source.Height;
            Vector3 edgeTint = new(0.84f, 0.79f, 0.72f);
            Surface(deck.Edge, edgeTint, new(b.Left, b.Bottom, front), length, thickness, tileWidth, b.Height, lit);
            Surface(deck.Edge, edgeTint, new(b.Left, b.Bottom, back), depth, thickness, tileWidth, b.Height, lit, face: HullFace.LedgeEnd);
            Surface(deck.Edge, edgeTint, new(b.Right, b.Bottom, front), -depth, thickness, tileWidth, b.Height, lit, face: HullFace.LedgeEnd);
            // A raised landing in a grimy room is walked on like its floor.
            Scatter(deck.Cell, new Vector3(0, b.Top + GrimeLift, 0), Vector3.UnitX, Vector3.UnitZ, b.Left, b.Right, back, front,
                HashCode.Combine(deck.Cell.Id, 'L', Tick(b.Left), Tick(b.Top)));
        }

        // A wreck's bent shells and free-standing walls: each collision polygon extruded through the hull's depth, out to
        // the outer skin, plated like the nearest room's walls. Its faces stop the camera like any wall.
        foreach (ShellPiece shell in layout.Shells)
        {
            Vector2[] p = shell.Polygon;
            var lit = new LightAnchor(Grid, shell.Near.Bounds);
            float reach = HalfDepth + ShellThickness;
            Vector3 depth = new(0, 0, 2 * reach);
            Vector3 tint = new(0.84f, 0.79f, 0.72f);
            for (int i = 0; i < p.Length; i++)
            {
                Vector2 a = p[i], b = p[(i + 1) % p.Length];
                Vector2 edge = b - a;
                if (edge.LengthSquared() < 1e-6f) { continue; }
                // The damage stencil runs along the face: upright faces like side walls, flat ones like decks.
                HullFace face = MathF.Abs(edge.Y) >= MathF.Abs(edge.X) ? HullFace.Wall : HullFace.Deck;
                Surface(shell.Plate, tint, new(a, -reach), depth, new(edge, 0), 1.45f, 2.5f, lit, face: face);
            }
            // End caps where the hull's back and front skins would be: the rectangles (parallelograms) Barotrauma builds.
            if (p.Length == 4 && Vector2.DistanceSquared(p[0] + p[2], p[1] + p[3]) < 1e-4f)
            {
                foreach (float z in new[] { -reach, reach })
                {
                    Surface(shell.Plate, tint * ShellShade, new(p[0], z), new(p[1] - p[0], 0), new(p[3] - p[0], 0),
                        1.9f, 2.5f, lit);
                }
            }
        }

        // Rounded glass: the gap between the rooms and the glass gets back and front walls like a room, and the glass
        // itself is a ribbon through the hull's depth: plated at both ends, glazed across the middle like an end window.
        foreach (CurvedGlass piece in layout.CurvedGlass)
        {
            var lit = new LightAnchor(Grid, piece.Near.Bounds);
            Vector3 backTint = new(0.86f, 0.82f, 0.75f), frontTint = new(0.80f, 0.77f, 0.71f);
            foreach (RoomRect cap in piece.Gap)
            {
                Vector3 across = new(cap.Width, 0, 0), up = new(0, cap.Height, 0);
                Surface(piece.Near.Wall, backTint, new(cap.Left, cap.Bottom, -HalfDepth), across, up, 1.9f, 2.5f, lit);
                Surface(piece.Near.Wall, backTint * ShellShade, new(cap.Left, cap.Bottom, -HalfDepth - ShellThickness),
                    across, up, 1.9f, 2.5f, lit, solid: false);
                Surface(piece.Near.Wall, frontTint, new(cap.Left, cap.Bottom, HalfDepth), across, up, 1.9f, 2.5f, lit,
                    mirror: true, soft: true);
                Surface(piece.Near.Wall, backTint * ShellShade, new(cap.Left, cap.Bottom, HalfDepth + ShellThickness),
                    across, up, 1.9f, 2.5f, lit, mirror: true, solid: false);
            }
            Vector2[] line = piece.Line;
            Vector3 tint = new(0.84f, 0.79f, 0.72f);
            float reach = HalfDepth + ShellThickness;
            for (int i = 1; i < line.Length; i++)
            {
                Vector2 a = line[i - 1], b = line[i];
                if (Vector2.DistanceSquared(a, b) < 1e-6f) { continue; }
                Vector3 run = new(b - a, 0);
                Surface(piece.Near.Wall, tint, new(a, -reach), new(0, 0, reach - windowHalfDepth), run, 1.45f, 2.5f, lit, face: HullFace.Wall);
                Surface(piece.Near.Wall, tint, new(a, windowHalfDepth), new(0, 0, reach - windowHalfDepth), run, 1.45f, 2.5f, lit, face: HullFace.Wall);
                // Glazing still stops camera collision and interaction rays.
                solidSurfaces.Add(new RaySurface(new(a, -windowHalfDepth), new(0, 0, 2 * windowHalfDepth), run));
            }
            curvedPanes.Add(line);
        }

        try
        {
            if (endWindows.Count > 0 || curvedPanes.Count > 0)
            {
                using Stream png = typeof(ShipInterior).Assembly.GetManifestResourceStream("r29-captain-window.png")!;
                endWindowTexture = Texture2D.FromStream(graphics, png);
                endWindowBatch = new PropQuadBatch();
                var sprite = new RoomSprite(endWindowTexture, endWindowTexture.Bounds);
                foreach (ShipEndWindow window in endWindows)
                {
                    var scale = new Vector2(2 * windowHalfDepth / sprite.Source.Width,
                        (window.To - window.From) / sprite.Source.Height);
                    // A floor or ceiling pane lies flat: the texture's height runs along x.
                    Vector3 pivot = window.Vertical
                        ? new(window.Position, window.From, -windowHalfDepth)
                        : new(window.From, window.Position, -windowHalfDepth);
                    endWindowBatch.Add(new SpriteQuad(sprite, new(0, sprite.Source.Height), scale, pivot, Vector3.UnitZ,
                        0f, SpriteEffects.None, Color.White, window.Vertical ? null : Vector3.UnitX), translucent: true);
                }
                // A ribbon is one pane along the whole curve, 9-sliced: the texture's width spans the glazed depth, its
                // frame keeps its true size at both ends of the curve, and only the glass between them stretches.
                foreach (Vector2[] line in curvedPanes) { AddNineSlicedPane(line); }
            }
            foreach ((Material material, SurfaceMesh mesh) in geometry)
            {
                // Split by cell so a view can skip the parts of the ship outside its frustum (see ViewCull).
                foreach ((MeshBuffers chunk, BoundingBox bounds) in mesh.UploadChunks(graphics, CullCell))
                {
                    batches.Add(new Batch(chunk, material, bounds));
                }
            }
            // Grime blends over the walls after them, shaded by its room's light (see Draw).
            foreach (((ShipCell cell, Texture2D texture), SurfaceMesh mesh) in grime)
            {
                RoomRect r = cell.Bounds;
                grimeBatches.Add((mesh.Upload(graphics), texture, new Vector2(r.MidX, (r.Top + r.Bottom) / 2)));
            }
            foreach (Opening opening in openings.Values)
            {
                if (opening.Portal.Panel is not RoomSprite sprite || opening.Portal.OpenFraction is null) { continue; }
                var mesh = new SurfaceMesh();
                float half = CutHalfDepth(opening.Plane.Vertical);
                if (opening.Plane.Vertical)
                {
                    mesh.Add(sprite, new(opening.Plane.Position, 0, -half),
                        new(0, 0, 2 * half), Vector3.Up, 2 * half, 1);
                }
                else
                {
                    mesh.Add(sprite, new(0, opening.Plane.Position, -half),
                        Vector3.UnitX, new(0, 0, 2 * half), 1, 2 * half);
                }
                panels.Add(new Panel(opening, mesh.Upload(graphics), sprite.Texture));
            }
            foreach (Opening opening in openings.Values)
            {
                if (opening.Plane.Vertical && opening.Portal.Item is { } door)
                {
                    wallDoors[door] = opening;
                    if (opening.Portal.HasIntegratedButtons && HasModel(opening) && props?.Get("DoorButton") is { } button)
                    {
                        float radius = MathF.Max(-button.Min.X, button.Max.X);
                        float y = MathHelper.Lerp(opening.From, opening.To, 0.55f);
                        foreach (int side in new[] { -1, 1 })
                        {
                            if (ButtonMount(opening, y, side, radius, jamb: -1) is not { } mount) { continue; }
                            Matrix world = Matrix.CreateRotationY(side * MathHelper.PiOver2) * Matrix.CreateTranslation(mount);
                            doorButtons.Add(new DoorButton(button, world, button.ButtonSurface(door, world)));
                        }
                    }
                }
                if (opening.Portal.WeldSprite is { } seam && opening.Portal.Weld is not null) { AddWeld(graphics, opening, seam); }
            }
            // One draw per marker so each ladder or stair takes the light at its own position.
            foreach (ShipTraversal marker in layout.Traversal)
            {
                var platformSpans = marker.Platform ? StairMesh.PlatformDeckSpans(marker, layout).ToArray() : [];
                if (marker.Platform && platformSpans.Length == 0) { continue; }
                if (marker.Ladder && props?.Get("Ladder_Rails") is not null)
                {
                    // Drawn each frame from the ladder model parts; keep the same pick surface.
                    modelLadders.Add(marker);
                    if (marker.Item is { } modelled)
                    {
                        RoomRect r = marker.Bounds;
                        ladderSurfaces.Add(new ItemSurface(modelled,
                            new RaySurface(new Vector3(r.MidX - 0.245f, r.Bottom, LadderDepth),
                                new Vector3(0.49f, 0, 0), new Vector3(0, r.Height, 0))));
                    }
                    continue;
                }
                var mesh = new SurfaceMesh { Grid = Grid };
                {
                    if (marker.Ladder)
                    {
                        AddLadder(mesh, marker);
                        if (marker.Item is { } ladder)
                        {
                            RoomRect r = marker.Bounds;
                            ladderSurfaces.Add(new ItemSurface(ladder,
                                new RaySurface(new Vector3(r.MidX - 0.245f, r.Bottom, LadderDepth),
                                    new Vector3(0.49f, 0, 0), new Vector3(0, r.Height, 0))));
                        }
                    }
                    else if (marker.Platform)
                    {
                        // Grate deck with clearance for stairs, plus the stock sprite edges on the walls.
                        grate ??= StairMesh.CreateGrate(graphics);
                        var deck = new SurfaceMesh { Grid = Grid };
                        StairMesh.AddPlatform(deck, mesh, marker, new RoomSprite(grate, grate.Bounds), HalfDepth, layout, platformSpans);
                        RoomRect platform = marker.Bounds;
                        traversalBatches.Add(new Traversal(deck.Upload(graphics, out BoundingBox bounds), grate,
                            new Vector2(platform.MidX, platform.Top), bounds));
                    }
                    else if (props is not null)
                    {
                        // 3D stairs: sprite-cut stringers on both sides plus generated grate treads.
                        (bool risesRight, bool mirror) = StairMesh.Orient(marker);
                        StairMesh.AddSides(mesh, marker, mirror);
                        grate ??= StairMesh.CreateGrate(graphics);
                        var treads = new SurfaceMesh { Grid = Grid };
                        StairMesh.AddTreads(treads, marker, new RoomSprite(grate, grate.Bounds), risesRight,
                            layout.StairDecks.GetValueOrDefault(marker));
                        RoomRect stair = marker.Bounds;
                        traversalBatches.Add(new Traversal(treads.Upload(graphics, out BoundingBox bounds), grate,
                            new Vector2(stair.MidX, (stair.Top + stair.Bottom) / 2), bounds));
                    }
                    else
                    {
                        RoomRect bounds = marker.Bounds;
                        mesh.Add(marker.Sprite, new(bounds.Left, bounds.Bottom, -0.94f),
                            new(bounds.Width, 0, 0), new(0, bounds.Height, 0), bounds.Width, bounds.Height, marker.Mirror);
                    }
                }
                RoomRect area = marker.Bounds;
                traversalBatches.Add(new Traversal(mesh.Upload(graphics, out BoundingBox meshBounds), marker.Sprite.Texture,
                    new Vector2(area.MidX, (area.Top + area.Bottom) / 2), meshBounds));
            }
        }
        catch
        {
            Dispose();
            throw;
        }

        void AddBoundary(Plane key, Span span)
        {
            if (!boundaries.TryGetValue(key, out List<Span>? spans))
            {
                spans = [];
                boundaries.Add(key, spans);
            }
            spans.Add(span);
        }

        // Walls and decks on hull edges carry the structural damage (see HullDamage); the back and front walls read it
        // around each damaged section.
        // Grime stains on a side wall, floor or ceiling face, a few millimetres into the room (see Scatter).
        void GrimeSurface(Plane plane, Span owner, float offset, float from, float to, float zFrom, float zTo)
        {
            if (owner.Cell.Grime.Length == 0) { return; }
            RoomRect room = owner.Cell.Bounds;
            float side = MathF.Sign(plane.Vertical ? room.MidX - plane.Position : (room.Top + room.Bottom) / 2 - plane.Position);
            if (side == 0f) { return; }
            float at = plane.Position + offset + side * GrimeLift;
            // Face coordinates: "across" runs along the sprite's width, "up" along its height.
            (float across0, float across1, float up0, float up1) = plane.Vertical ? (zFrom, zTo, from, to) : (from, to, zFrom, zTo);
            Scatter(owner.Cell, plane.Vertical ? new Vector3(at, 0, 0) : new Vector3(0, at, 0),
                plane.Vertical ? Vector3.UnitZ : Vector3.UnitX, plane.Vertical ? Vector3.UnitY : Vector3.UnitZ,
                across0, across1, up0, up1, HashCode.Combine(owner.Cell.Id, plane.Vertical, plane.Coordinate, Tick(from), Tick(zFrom)));
        }

        // A room's grime stamps scattered over one flat face: random spots, sizes and flips, cropped to the face (so
        // doorways and hatches stay clear) and blended softly over each other, like vanilla's layered decals on the back
        // wall. The face is origin + acrossAxis * [across0, across1] + upAxis * [up0, up1]; seeded by the face, so the
        // same room always looks the same.
        void Scatter(ShipCell cell, Vector3 origin, Vector3 acrossAxis, Vector3 upAxis,
            float across0, float across1, float up0, float up1, int seed)
        {
            GrimeDecal[] decals = cell.Grime;
            if (decals.Length == 0 || across1 - across0 < 0.05f || up1 - up0 < 0.05f) { return; }
            var random = new Random(seed);
            float meanArea = decals.Average(decal => decal.Size.X * decal.Size.Y);
            float area = (across1 - across0) * (up1 - up0);
            int count = Math.Clamp((int)MathF.Ceiling(area * GrimeCoverage / meanArea), 1, 60);
            for (int i = 0; i < count; i++)
            {
                GrimeDecal decal = decals[random.Next(decals.Length)];
                float scale = 0.7f + random.NextSingle() * 1.2f;
                float width = decal.Size.X * scale, height = decal.Size.Y * scale;
                float centreAcross = across0 + random.NextSingle() * (across1 - across0);
                float centreUp = up0 + random.NextSingle() * (up1 - up0);
                bool mirror = random.Next(2) == 0;
                float left = MathF.Max(centreAcross - width / 2, across0), right = MathF.Min(centreAcross + width / 2, across1);
                float bottom = MathF.Max(centreUp - height / 2, up0), top = MathF.Min(centreUp + height / 2, up1);
                if (right - left < 0.02f || top - bottom < 0.02f) { continue; }
                // Crop the art to the part on the face; texture rows run top to bottom.
                float u0 = (left - (centreAcross - width / 2)) / width, u1 = (right - (centreAcross - width / 2)) / width;
                float v0 = (bottom - (centreUp - height / 2)) / height, v1 = (top - (centreUp - height / 2)) / height;
                (float su0, float su1) = mirror ? (1f - u1, 1f - u0) : (u0, u1);
                Rectangle source = decal.Sprite.Source;
                int sx0 = source.X + (int)MathF.Round(su0 * source.Width), sx1 = source.X + (int)MathF.Round(su1 * source.Width);
                int sy0 = source.Y + (int)MathF.Round((1f - v1) * source.Height), sy1 = source.Y + (int)MathF.Round((1f - v0) * source.Height);
                if (sx1 <= sx0 || sy1 <= sy0) { continue; }
                var piece = new RoomSprite(decal.Sprite.Texture, new Rectangle(sx0, sy0, sx1 - sx0, sy1 - sy0));
                var key = (cell, piece.Texture);
                if (!grime.TryGetValue(key, out SurfaceMesh? mesh))
                {
                    mesh = new SurfaceMesh();
                    grime.Add(key, mesh);
                }
                Vector3 corner = origin + acrossAxis * left + upAxis * bottom;
                mesh.Add(piece, corner, acrossAxis * (right - left), upAxis * (top - bottom), right - left, top - bottom, mirror);
            }
        }

        // The outer skin of a hull-outline wall or deck, ShellThickness outside its room, reaching past the back and
        // front walls so the hull's corners close. It doesn't stop the camera: the room face behind it does.
        void ShellSurface(RoomSprite sprite, Vector3 tint, Plane plane, Span owner, float from, float to,
            float zFrom, float zTo, LightAnchor lit, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        {
            RoomRect room = owner.Cell.Bounds;
            float side = MathF.Sign(plane.Vertical ? room.MidX - plane.Position : (room.Top + room.Bottom) / 2 - plane.Position);
            if (side == 0f) { return; }
            PlaneSurface(sprite, tint * ShellShade, plane, -side * ShellThickness, from, to, zFrom, zTo, lit, solid: false, line: line);
        }

        // A back or front wall (or its trim) at depth z, minus the parts past rounded glass. The pieces keep the whole
        // area's tiling so the texture lines up across the cuts.
        void Flat(RoomSprite sprite, Vector3 tint, RoomRect area, float z, float tileWidth, float tileHeight, LightAnchor lit,
            bool mirror = false, bool soft = false, bool solid = true, IEnumerable<RoomRect>? holes = null)
        {
            var pieces = new List<RoomRect> { area };
            // Stripped trim keeps its collision: an invisible surface still stops the camera and interaction rays.
            foreach (RoomRect hole in holes ?? [])
            {
                if (solid && ShipWallMap.Intersect(area, hole) is { } kept)
                {
                    solidSurfaces.Add(new RaySurface(new(kept.Left, kept.Bottom, z), new(kept.Width, 0, 0), new(0, kept.Height, 0)));
                }
            }
            foreach (RoomRect hole in holes is null ? cutAway : cutAway.Concat(holes))
            {
                if (ShipWallMap.Intersect(area, hole) is null) { continue; }
                pieces = pieces.SelectMany(piece => Subtract(piece, hole)).ToList();
            }
            foreach (RoomRect piece in pieces)
            {
                if (piece.Width < 1e-3f || piece.Height < 1e-3f) { continue; }
                var offset = new Vector2((piece.Left - area.Left) / tileWidth, (piece.Bottom - area.Bottom) / tileHeight);
                Surface(sprite, tint, new(piece.Left, piece.Bottom, z), new(piece.Width, 0, 0), new(0, piece.Height, 0),
                    tileWidth, tileHeight, lit, mirror: mirror, soft: soft, solid: solid, tileOffset: offset);
            }

            static IEnumerable<RoomRect> Subtract(RoomRect a, RoomRect b)
            {
                float bottom = MathF.Max(a.Bottom, b.Bottom), top = MathF.Min(a.Top, b.Top);
                float left = MathF.Max(a.Left, b.Left), right = MathF.Min(a.Right, b.Right);
                if (top <= bottom || right <= left) { yield return a; yield break; }
                if (a.Top > top) { yield return new RoomRect(a.Left, a.Top, a.Width, a.Top - top); }
                if (bottom > a.Bottom) { yield return new RoomRect(a.Left, bottom, a.Width, bottom - a.Bottom); }
                if (left > a.Left) { yield return new RoomRect(a.Left, top, left - a.Left, top - bottom); }
                if (a.Right > right) { yield return new RoomRect(right, top, a.Right - right, top - bottom); }
            }
        }

        // A hull plate's collision without its mesh: the full depth of the plane between from and to.
        RaySurface InvisiblePlate(Plane plane, float from, float to, float? zFrom = null, float? zTo = null)
        {
            float back = zFrom ?? -HalfDepth, front = zTo ?? HalfDepth;
            return plane.Vertical
                ? new RaySurface(new(plane.Position, from, back), new(0, 0, front - back), new(0, to - from, 0))
                : new RaySurface(new(from, plane.Position, back), new(to - from, 0, 0), new(0, 0, front - back));
        }

        // The stretches of a room's trim strip (from `bottom` to `top`) that lie under rounded glass, as holes.
        IEnumerable<RoomRect> CoveredAlong(ShipCell cell, float bottom, float top)
        {
            const float sample = 0.05f;
            RoomRect r = cell.Bounds;
            float y = (bottom + top) / 2f, runFrom = float.NaN;
            for (float x = r.Left; x <= r.Right + sample; x += sample)
            {
                bool covered = x <= r.Right && layout.CurvedGlass.Any(glass => glass.Covers(cell, new Vector2(x, y)));
                if (covered && float.IsNaN(runFrom)) { runFrom = x - sample / 2f; }
                if (!covered && !float.IsNaN(runFrom))
                {
                    yield return new RoomRect(runFrom, top + 0.01f, x - sample / 2f - runFrom, top - bottom + 0.02f);
                    runFrom = float.NaN;
                }
            }
        }

        // The stretches of a room's floor or ceiling (at height `edge`) left open behind rounded glass, as holes over
        // its trim strip, whose top is at `top`.
        IEnumerable<RoomRect> OpenAlong(ShipCell cell, float edge, float top) => layout.OpenEdges
            .Where(open => !open.Vertical && ReferenceEquals(open.Cell, cell) && MathF.Abs(open.Position - edge) <= EdgeTolerance)
            .Select(open => new RoomRect(open.From, top + 0.01f, open.To - open.From, MathF.Min(0.23f, cell.Bounds.Height / 5) + 0.02f));

        // Whether the point at `along` on the plane lies on a hull edge left open behind rounded glass.
        bool OnOpenEdge(Plane plane, float along)
        {
            Vector2 p = plane.Vertical ? new(plane.Position, along) : new(along, plane.Position);
            return layout.OpenEdges.Any(open =>
            {
                Vector2 q = open.Vertical ? new(open.Position, Math.Clamp(p.Y, open.From, open.To))
                    : new(Math.Clamp(p.X, open.From, open.To), open.Position);
                return Vector2.DistanceSquared(p, q) <= EdgeTolerance * EdgeTolerance;
            });
        }

        void PlaneSurface(RoomSprite sprite, Vector3 tint, Plane plane, float offset, float from, float to,
            float zFrom, float zTo, LightAnchor lit, bool solid = true, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        {
            if (plane.Vertical)
            {
                Surface(sprite, tint, new(plane.Position + offset, from, zFrom),
                    new(0, 0, zTo - zFrom), new(0, to - from, 0), MathF.Min(zTo - zFrom, 1.45f), MathF.Min(to - from, 2.5f), lit,
                    face: HullFace.Wall, solid: solid, line: line);
            }
            else
            {
                Surface(sprite, tint, new(from, plane.Position + offset, zFrom),
                    new(to - from, 0, 0), new(0, 0, zTo - zFrom), 1.65f, 0.73f, lit, face: HullFace.Deck, solid: solid, line: line);
            }
        }

        void Surface(RoomSprite sprite, Vector3 tint, Vector3 start, Vector3 across, Vector3 up,
            float tileWidth, float tileHeight, LightAnchor lit, bool mirror = false, bool soft = false, HullFace face = HullFace.Back,
            bool solid = true, Vector2 tileOffset = default, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        {
            builtSurfaces.Add(new BuiltSurface(sprite.Texture.Name ?? "?", start, across, up, line));
            var material = new Material(sprite.Texture, tint, soft, face);
            if (!geometry.TryGetValue(material, out SurfaceMesh? mesh))
            {
                mesh = new SurfaceMesh();
                geometry.Add(material, mesh);
            }
            mesh.Add(sprite, start, across, up, tileWidth, tileHeight, mirror, lit, tileOffset);
            if (solid) { solidSurfaces.Add(new RaySurface(start, across, up)); }
            // Every plate that runs through the ship's depth (walls, decks, ledges, shells, the outer skin) stops the
            // volumetric beams; the back and front walls don't (see BeamHullOcclusion).
            if (HullOccluder.From(start, across, up) is { } occluder) { beamOccluders.Add(occluder); }
        }
    }

    /// <summary>
    /// The hull plates that stop light for the volumetric beams, as segments in the ship's plane with the depth band they
    /// fill (see <see cref="BeamHullOcclusion"/>). End-window glazing isn't one: light passes through it.
    /// </summary>
    internal IReadOnlyList<HullOccluder> BeamOccluders => beamOccluders;

    /// <summary>
    /// Adds the closed part of every door and hatch panel, as drawn, to <paramref name="into"/>. Returns a hash of their
    /// state that changes when a door moves.
    /// </summary>
    internal int AddPanelOccluders(List<HullOccluder> into)
    {
        int hash = panels.Count;
        for (int i = 0; i < panels.Count; i++)
        {
            Opening opening = panels[i].Opening;
            float length = (opening.To - opening.From) * (1f - VisualOpen(opening.Portal));
            if (length <= 0.008f) { continue; }
            RaySurface surface = PanelSurface(opening, length);
            if (HullOccluder.From(surface.Start, surface.Across, surface.Up) is not { } occluder) { continue; }
            // The panel fills the cut in the plate; together they close the whole depth.
            into.Add(occluder with { Inner = 0f });
            hash = HashCode.Combine(hash, i, (int)(length * 1000f));
        }
        return hash;
    }

    /// <summary>Margin (metres) around each pane's box, so it overlaps the room it glazes for the portal test.</summary>
    private const float WindowBoxPadding = 0.1f;
    private BoundingBox[]? windowBoxes;

    /// <summary>
    /// Whether any glazing (end windows, rounded glass, see-through back walls) is on screen: inside
    /// <paramref name="frustum"/> and, when portal traversal ran from the eye's room, in a room seen from the eye.
    /// Conservative like the culling it reuses; a pane behind a shut door or the far side of the hull doesn't count.
    /// </summary>
    internal bool SeesWindow(BoundingFrustum frustum, PortalView? portals)
    {
        windowBoxes ??= WindowBoxes();
        foreach (BoundingBox box in windowBoxes)
        {
            if (frustum.Contains(box) == ContainmentType.Disjoint) { continue; }
            if (portals is null || portals.Visible(box)) { return true; }
        }
        return false;
    }

    private BoundingBox[] WindowBoxes()
    {
        var boxes = new List<BoundingBox>();
        foreach (ShipEndWindow pane in endWindows)
        {
            boxes.Add(pane.Vertical
                ? Padded(new(pane.Position, pane.From, -windowHalfDepth), new(pane.Position, pane.To, windowHalfDepth))
                : Padded(new(pane.From, pane.Position, -windowHalfDepth), new(pane.To, pane.Position, windowHalfDepth)));
        }
        foreach (Vector2[] line in curvedPanes)
        {
            for (int i = 1; i < line.Length; i++)
            {
                boxes.Add(Padded(new Vector3(line[i - 1], -windowHalfDepth), new Vector3(line[i], windowHalfDepth)));
            }
        }
        foreach (RoomRect pane in layout.Walls.ExteriorOpenings())
        {
            boxes.Add(Padded(new(pane.Left, pane.Bottom, -HalfDepth), new(pane.Right, pane.Top, -HalfDepth)));
        }
        return boxes.ToArray();

        static BoundingBox Padded(Vector3 a, Vector3 b) =>
            new(Vector3.Min(a, b) - new Vector3(WindowBoxPadding), Vector3.Max(a, b) + new Vector3(WindowBoxPadding));
    }

    internal bool HasNearbyWindow(Vector3 eye, float range)
    {
        foreach (ShipEndWindow pane in endWindows)
        {
            float along = Math.Clamp(pane.Vertical ? eye.Y : eye.X, pane.From, pane.To);
            float z = Math.Clamp(eye.Z, -windowHalfDepth, windowHalfDepth);
            Vector3 nearest = pane.Vertical ? new(pane.Position, along, z) : new(along, pane.Position, z);
            if (Vector3.DistanceSquared(eye, nearest) <= range * range) { return true; }
        }
        foreach (Vector2[] line in curvedPanes)
        {
            foreach (Vector2 point in line)
            {
                float z = Math.Clamp(eye.Z, -windowHalfDepth, windowHalfDepth);
                if (Vector3.DistanceSquared(eye, new Vector3(point, z)) <= range * range) { return true; }
            }
        }
        foreach (RoomRect pane in layout.Walls.ExteriorOpenings())
        {
            float x = Math.Clamp(eye.X, pane.Left, pane.Right);
            float y = Math.Clamp(eye.Y, pane.Bottom, pane.Top);
            if (Vector3.DistanceSquared(eye, new Vector3(x, y, -HalfDepth)) <= range * range) { return true; }
        }
        return false;
    }

    /// <summary>The window pane texture's frame, in texels; it is the same on all four sides.</summary>
    private const int PaneFrame = 64;

    /// <summary>
    /// Lays the window pane along a curve through the glazed depth. The texture's width spans the depth; along the
    /// curve the bottom and top frame rows keep the texture's own proportions and only the glass between them stretches.
    /// </summary>
    private void AddNineSlicedPane(Vector2[] line)
    {
        if (endWindowTexture is null || endWindowBatch is null || line.Length < 2) { return; }
        var walked = new float[line.Length];
        for (int i = 1; i < line.Length; i++) { walked[i] = walked[i - 1] + Vector2.Distance(line[i - 1], line[i]); }
        float total = walked[^1];
        if (total <= 1e-3f) { return; }
        int texW = endWindowTexture.Width, texH = endWindowTexture.Height;
        float frame = MathF.Min(PaneFrame * 2 * windowHalfDepth / texW, total / 2f);
        float middle = MathF.Max(total - 2 * frame, 1e-4f);
        // Texture row, counted up from the bottom, at distance s along the curve.
        float Row(float s) => s <= frame ? s / frame * PaneFrame
            : s >= total - frame ? texH - (total - s) / frame * PaneFrame
            : PaneFrame + (s - frame) / middle * (texH - 2 * PaneFrame);
        Vector2 At(float s)
        {
            int i = Math.Clamp(Array.FindIndex(walked, d => d >= s), 1, line.Length - 1);
            float span = walked[i] - walked[i - 1];
            return span <= 0f ? line[i] : Vector2.Lerp(line[i - 1], line[i], (s - walked[i - 1]) / span);
        }
        float[] cuts = walked.Concat([frame, total - frame]).Where(s => s >= 0f && s <= total).Distinct().Order().ToArray();
        for (int k = 1; k < cuts.Length; k++)
        {
            float s0 = cuts[k - 1], s1 = cuts[k];
            if (s1 - s0 < 1e-3f) { continue; }
            Vector2 a = At(s0), b = At(s1);
            // Texture rows run top to bottom while the quad runs a → b: walk the texture up from its bottom.
            int bottom = texH - (int)MathF.Round(Row(s0)), top = texH - (int)MathF.Round(Row(s1));
            if (bottom - top < 1) { top = Math.Max(0, bottom - 1); bottom = top + 1; }
            var slice = new RoomSprite(endWindowTexture, new Rectangle(0, top, texW, bottom - top));
            var scale = new Vector2(2 * windowHalfDepth / texW, Vector2.Distance(a, b) / slice.Source.Height);
            endWindowBatch.Add(new SpriteQuad(slice, new(0, slice.Source.Height), scale, new(a, -windowHalfDepth),
                Vector3.UnitZ, 0f, SpriteEffects.None, Color.White, new Vector3(Vector2.Normalize(b - a), 0)), translucent: true);
        }
    }

    internal void DrawEndWindows(GraphicsDevice graphics, Matrix view, AlphaTestEffect cutout,
        DualTextureEffect lit, ShipLighting? lighting)
    {
        if (endWindowBatch is null) { return; }
        Matrix priorView = cutout.View;
        cutout.View = view;
        try { endWindowBatch.Draw(graphics, cutout, lit, lighting); }
        finally { cutout.View = priorView; }
    }

    internal LightGrid Grid { get; }
    internal ShipLayout Layout => layout;

    private RoomGraph? rooms;
    private readonly List<HullSeam> seams = [];
    /// <summary>Undrawn stretches of hull edge (see the wall builder), open between their cells or to the sea.</summary>
    internal IReadOnlyList<HullSeam> Seams => seams;
    /// <summary>The visibility graph of hulls, portals and the sea (built on first use, after the surfaces).</summary>
    internal RoomGraph Rooms => rooms ??= new RoomGraph(layout, endWindows, seams, HalfDepth, windowHalfDepth);
    internal (Vector2 Position, Vector2 Normal)? ExteriorHatch(Vector3 eye)
    {
        (Vector2 Position, Vector2 Normal)? nearest = null;
        float distance = float.PositiveInfinity;
        foreach (Opening opening in openings.Values)
        {
            ShipPortal portal = opening.Portal;
            if (portal.Cells.Length != 1 || (portal.OpenFraction?.Invoke() ?? 0f) <= 0.01f) { continue; }
            ShipCell cell = portal.Cells[0];
            float middle = (opening.From + opening.To) / 2f;
            float plane = opening.Plane.Position;
            Vector2 position = opening.Plane.Vertical ? new(plane, middle) : new(middle, plane);
            Vector2 normal = opening.Plane.Vertical
                ? new(MathF.Sign(plane - cell.Bounds.MidX), 0f)
                : new(0f, MathF.Sign(plane - (cell.Bounds.Bottom + cell.Bounds.Top) / 2f));
            float candidateDistance = Vector2.DistanceSquared(position, new Vector2(eye.X, eye.Y));
            if (candidateDistance >= distance) { continue; }
            distance = candidateDistance;
            nearest = (position, normal);
        }
        // A hull breach to the sea opens the view out like an open hatch.
        if (HullDamage.Enabled && layout.Damage is { } damage)
        {
            foreach (HullDamage.Breach breach in damage.Breaches)
            {
                ShipCell cell = layout.Cells.MinBy(candidate => DistanceTo(candidate.Bounds, breach.Centre))!;
                Vector2 normal = breach.Horizontal
                    ? new(0f, MathF.Sign(breach.Centre.Y - (cell.Bounds.Bottom + cell.Bounds.Top) / 2f))
                    : new(MathF.Sign(breach.Centre.X - cell.Bounds.MidX), 0f);
                float candidateDistance = Vector2.DistanceSquared(breach.Centre, new Vector2(eye.X, eye.Y));
                if (candidateDistance >= distance || normal == Vector2.Zero) { continue; }
                distance = candidateDistance;
                nearest = (breach.Centre, normal);
            }
        }
        return nearest;

        static float DistanceTo(RoomRect r, Vector2 point)
        {
            float dx = MathF.Max(0f, MathF.Max(r.Left - point.X, point.X - r.Right));
            float dy = MathF.Max(0f, MathF.Max(r.Bottom - point.Y, point.Y - r.Top));
            return dx * dx + dy * dy;
        }
    }

    internal bool Contains(Vector2 local)
    {
        const float margin = 0.08f;
        currentCell = Array.Find(layout.Cells, cell =>
            local.X >= cell.Bounds.Left - margin && local.X <= cell.Bounds.Right + margin &&
            local.Y >= cell.Bounds.Bottom - margin && local.Y <= cell.Bounds.Top + margin);
        return currentCell is not null;
    }

    internal bool IsAtOpenHatch(Vector2 local)
    {
        foreach (Opening opening in openings.Values)
        {
            if (opening.Plane.Vertical || opening.To - opening.From < 0.7f || opening.Portal.OpenFraction is null ||
                local.X < opening.From || local.X > opening.To || MathF.Abs(local.Y - opening.Plane.Position) > 0.4f)
            {
                continue;
            }
            if (opening.Portal.OpenFraction() > 0.9f) { return true; }
        }
        return false;
    }

    /// <summary>
    /// The depth range (±metres) the head may use at <paramref name="local"/>, or null when the whole room is free.
    /// Near an open doorway (with the narrower 3D door frames) or an open hatch, the range funnels into the frame,
    /// narrowing with distance to its plane, so the view never clips through the frame and is never pulled
    /// sideways all at once. Closed doors and hatches, and doorless gaps, leave the depth alone.
    /// </summary>
    internal (float Min, float Max)? DepthRange(Vector2 local)
    {
        float limit = float.PositiveInfinity;
        foreach (Opening opening in openings.Values)
        {
            // Doorless gaps are cut through the full depth, so they never narrow the head's range.
            if (opening.Portal.OpenFraction is not { } open || open() < 0.05f) { continue; }
            if (opening.Plane.Vertical)
            {
                if (props is null || doorHalfDepth >= PortalHalfDepth ||
                    local.Y < opening.From - 0.3f || local.Y > opening.To + 0.3f) { continue; }
                limit = MathF.Min(limit, Funnel(doorHalfDepth, MathF.Abs(local.X - opening.Plane.Position)));
            }
            else
            {
                if (opening.To - opening.From < 0.7f || local.X < opening.From || local.X > opening.To) { continue; }
                limit = MathF.Min(limit, Funnel(hatchHalfDepth, MathF.Abs(local.Y - opening.Plane.Position)));
            }
        }
        return float.IsPositiveInfinity(limit) ? null : (-limit, limit);
    }

    /// <summary>Half-width of the allowed depth at <paramref name="distance"/> from a frame's plane.</summary>
    private static float Funnel(float frameHalfDepth, float distance)
    {
        const float headClearance = 0.22f, straight = 0.3f, flare = 1.6f;
        return MathF.Max(0.1f, frameHalfDepth - headClearance) + MathF.Max(0f, distance - straight) * flare;
    }

    internal PropModels? Props => props;

    internal bool HasWallDoorModel(object item) => wallDoors.TryGetValue(item, out Opening? opening) && HasModel(opening);

    internal bool IsWallDoor(object item) => wallDoors.ContainsKey(item);

    internal (Vector3 Position, int Side)? WiredDoorButtonMount(object door, Vector2 button, float radius)
    {
        return wallDoors.TryGetValue(door, out Opening? opening) ? WiredDoorButtonMount(opening, button, radius) : null;
    }

    internal (Vector3 Position, int Side)? ExteriorDoorButtonMount(Vector2 button, float radius, Predicate<object> sameSubmarine)
    {
        // An airlock can wire the exterior control to its inner door as part of an interlock.
        return wallDoors.Where(entry => sameSubmarine(entry.Key) && IsOutside(entry.Value, button.X))
            .Select(entry => WiredDoorButtonMount(entry.Value, button, radius))
            .Where(mount => mount.HasValue)
            .MinBy(mount => MathF.Abs(mount!.Value.Position.X - button.X));
    }

    private static bool IsOutside(Opening opening, float x) => opening.Portal.Cells is [var cell] &&
        (x - opening.Plane.Position) * (cell.Bounds.MidX - opening.Plane.Position) < 0f;

    private (Vector3 Position, int Side)? WiredDoorButtonMount(Opening opening, Vector2 button, float radius)
    {
        float offset = button.X - opening.Plane.Position;
        if (MathF.Abs(offset) > 1.5f || button.Y < opening.From + radius || button.Y > opening.To - radius) { return null; }
        int side = MathF.Sign(offset);
        if (side == 0) { return null; }
        if (!IsOutside(opening, button.X) && !opening.Portal.Cells.Any(cell => side == MathF.Sign(cell.Bounds.MidX - opening.Plane.Position) &&
            button.X >= cell.Bounds.Left - EdgeTolerance && button.X <= cell.Bounds.Right + EdgeTolerance)) { return null; }
        int jamb = opening.Portal.HasIntegratedButtons ? 1 : -1;
        return ButtonMount(opening, button.Y, side, radius, jamb) is { } mount ? (mount, side) : null;
    }

    private Vector3? ButtonMount(Opening opening, float y, int side, float radius, int jamb)
    {
        const float clearance = 0.035f;
        float depth = doorHalfDepth + radius + clearance;
        if (depth + radius + clearance > HalfDepth) { return null; }
        return new Vector3(opening.Plane.Position + side * (SideOffset + 0.002f), y, jamb * depth);
    }

    internal bool IsLadder(object item) => layout.Traversal.Any(marker => marker.Ladder && ReferenceEquals(marker.Item, item));

    internal Vector3? NearestVrRung(Vector3 hand)
    {
        Vector3? nearest = null;
        float limit = 0.18f * 0.18f;
        foreach (ShipTraversal marker in layout.Traversal)
        {
            if (!marker.Ladder) { continue; }
            RoomRect bounds = marker.Bounds;
            bool model = modelLadders.Contains(marker);
            float start = bounds.Bottom + (model ? 0.125f : 0.1835f);
            float spacing = model ? 0.25f : 0.26f;
            int last = (int)MathF.Floor((bounds.Top - 0.05f - start) / spacing);
            if (last < 0) { continue; }
            float height = start + Math.Clamp(MathF.Round((hand.Y - start) / spacing), 0, last) * spacing;
            Vector3 position = new(Math.Clamp(hand.X, bounds.MidX - 0.18f, bounds.MidX + 0.18f), height, LadderDepth + 0.025f);
            float distance = Vector3.DistanceSquared(position, hand);
            if (distance >= limit) { continue; }
            limit = distance;
            nearest = position;
        }
        return nearest;
    }

    /// <summary>A built hull quad, kept for the glass diagnostics: its texture, corner, edges and the line that built it.</summary>
    private readonly record struct BuiltSurface(string Texture, Vector3 Start, Vector3 Across, Vector3 Up, int Line);
    private readonly List<BuiltSurface> builtSurfaces = [];

    /// <summary>
    /// Test helper (<c>:3d glass surfaces</c>): the hull quads near each rounded glass piece that run most of the way
    /// through the hull's depth, i.e. everything that can show as a strip across the glass.
    /// </summary>
    internal string DescribeGlassSurfaces()
    {
        if (layout.CurvedGlass.Length == 0) { return "No rounded glass on this ship."; }
        var lines = new List<string>();
        foreach (CurvedGlass glass in layout.CurvedGlass)
        {
            RoomRect b = glass.Bounds;
            lines.Add(FormattableString.Invariant(
                $"Glass x {b.Left:F2}..{b.Right:F2}, y {b.Top - b.Height:F2}..{b.Top:F2}; line {glass.Line[0].X:F2},{glass.Line[0].Y:F2} → {glass.Line[^1].X:F2},{glass.Line[^1].Y:F2}; behind: {string.Join(", ", glass.Behind.Select(c => c.Name))}"));
            foreach (BuiltSurface s in builtSurfaces)
            {
                Vector3 min = Vector3.Min(Vector3.Min(s.Start, s.Start + s.Across), Vector3.Min(s.Start + s.Up, s.Start + s.Across + s.Up));
                Vector3 max = Vector3.Max(Vector3.Max(s.Start, s.Start + s.Across), Vector3.Max(s.Start + s.Up, s.Start + s.Across + s.Up));
                if (max.Z - min.Z < HalfDepth * 0.5f || max.X < b.Left - 0.1f || min.X > b.Right + 0.1f ||
                    max.Y < b.Top - b.Height - 0.1f || min.Y > b.Top + 0.1f) { continue; }
                lines.Add(FormattableString.Invariant(
                    $"  line {s.Line}: x {min.X:F2}..{max.X:F2}, y {min.Y:F2}..{max.Y:F2}, z {min.Z:F2}..{max.Z:F2} [{s.Texture}]"));
            }
        }
        return string.Join(Environment.NewLine, lines);
    }

    internal string Describe(string name)
    {
        int walls = openings.Values.Count(opening => opening.Plane.Vertical);
        int openPanels = panels.Count(panel => panel.Opening.Portal.OpenFraction!() >= 0.95f);
        return $"{name}: {layout.Cells.Length} hulls, {openings.Count} cut openings ({walls} in walls, {openings.Count - walls} between decks), " +
            $"{panels.Count} live panels ({openPanels} open), {layout.Traversal.Length} ladder/stair/platform markers, " +
            $"{layout.RaisedDecks.Length} raised decks, " +
            $"{batches.Count + traversalBatches.Count} static batches. Camera hull: {currentCell?.Name ?? "outside"}. " +
            (props is null ? "Doors, hatches and ladders use sprites." : props.Describe());
    }

    /// <summary><c>:3d damage</c>: wall sections, breaches, and damaged or welded doors and hatches.</summary>
    internal string DescribeDamage()
    {
        string shader = damageFailure is not null ? $"shader failed ({damageFailure})" : damageShader is null ? "shader not built yet" : "shader on";
        string walls = layout.Damage?.Describe(shader) ?? "Hull damage unavailable (see the test log).";
        var doors = openings.Values.Where(opening => opening.Portal.Damage is not null)
            .Select(opening => (opening, Damage: opening.Portal.Damage!(), Weld: opening.Portal.Weld?.Invoke() ?? 0f))
            .Where(entry => entry.Damage > 0.004f || entry.Weld > 0.004f).ToArray();
        if (doors.Length == 0) { return walls + " No damaged or welded doors."; }
        return walls + " Doors: " + string.Join(", ", doors.Select(entry => FormattableString.Invariant(
            $"{entry.opening.Portal.Kind ?? "door"} {entry.opening.Portal.Id} {entry.Damage:P0} damaged{(entry.opening.Portal.Holes?.Invoke() == true ? " (holed)" : "")}{(entry.Weld > 0.004f ? $", {entry.Weld:P0} welded" : "")}"))) + ".";
    }

    /// <summary>
    /// The door or hatch item nearest a sub-local point (metres), for the damage test helpers. With a view direction,
    /// doors in front of it win over doors behind.
    /// </summary>
    internal ShipPortal? NearestDoor(Vector2 point, Vector2? facing = null) => openings.Values
        .Where(opening => opening.Portal.Item is not null && opening.Portal.Damage is not null)
        .MinBy(opening =>
        {
            Vector2 centre = new(opening.Portal.Bounds.MidX, (opening.Portal.Bounds.Top + opening.Portal.Bounds.Bottom) / 2);
            bool behind = facing is { } direction && Vector2.Dot(centre - point, direction) < 0f;
            return Vector2.DistanceSquared(point, centre) + (behind ? 1e4f : 0f);
        })?.Portal;

    /// <summary>Doors and hatches with an item, by gap id, nearest a sub-local point first: <c>:3d damage doors</c>.</summary>
    internal string ListDoors(Vector2 point) => string.Join("; ", openings.Values
        .Where(opening => opening.Portal.Item is not null && opening.Portal.Damage is not null)
        .Select(opening => (opening.Portal, Centre: new Vector2(opening.Portal.Bounds.MidX, (opening.Portal.Bounds.Top + opening.Portal.Bounds.Bottom) / 2)))
        .OrderBy(entry => Vector2.DistanceSquared(entry.Centre, point))
        .Select(entry => FormattableString.Invariant($"#{entry.Portal.Id} {entry.Portal.Kind} ({entry.Centre.X:F2}, {entry.Centre.Y:F2})")));

    internal ShipPortal? DoorById(ushort id) =>
        openings.Values.FirstOrDefault(opening => opening.Portal.Id == id && opening.Portal.Item is not null && opening.Portal.Damage is not null)?.Portal;

    /// <summary>The cell containing the camera after the last <see cref="Contains"/>, or null outside.</summary>
    internal ShipCell? CurrentCell => currentCell;

    internal string DescribePortal(string[] words)
    {
        if (words is not ["portal", var x, var y] ||
            !float.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out float localX) ||
            !float.TryParse(y, NumberStyles.Float, CultureInfo.InvariantCulture, out float localY) ||
            !float.IsFinite(localX) || !float.IsFinite(localY))
        {
            return "Use :3d portal <submarine-local X> <submarine-local Y> in metres.";
        }
        Vector2 point = new(localX, localY);
        Opening? nearest = openings.Values.MinBy(opening =>
        {
            RoomRect b = opening.Portal.Bounds;
            return Vector2.DistanceSquared(point, new Vector2(b.MidX, (b.Top + b.Bottom) / 2));
        });
        if (nearest is null) { return "No cut openings found."; }
        string kind = nearest.Portal.OpenFraction is null ? "Open gap" : nearest.Plane.Vertical ? "Door" : "Hatch";
        float fraction = nearest.Portal.OpenFraction?.Invoke() ?? 1f;
        string result = FormattableString.Invariant($"{kind} {nearest.Portal.Id} at {nearest.Plane.Position:F2} m: {fraction:P0} open.");
        if (kind != "Hatch") { return result; }
        float visual = VisualOpen(nearest.Portal);
        if (props?.Get(HatchPoseProfile.LeafA) is not { } a || props.Get(HatchPoseProfile.LeafB) is not { } b ||
            !HasModel(nearest))
        {
            return result + FormattableString.Invariant($" Visual fraction {visual:F3}; Classic fallback.");
        }
        bool authored = TryHatchPose(nearest, visual, out HatchPose pose);
        Vector3 offsetA = HatchLeafOffset(a, HatchLeafAnchor(a), visual, authored ? pose.LeafA : null);
        Vector3 offsetB = HatchLeafOffset(b, HatchLeafAnchor(b), visual, authored ? pose.LeafB : null);
        string mode = authored ? "Slider profile" : "Classic";
        string leaves = authored && pose.Clip is { } clip
            ? $"with Clip Box ({PropModels.ClippedTriangleCount(a, LeafClipBounds(clip, pose.LeafA))} A, " +
              $"{PropModels.ClippedTriangleCount(b, LeafClipBounds(clip, pose.LeafB))} B triangles)"
            : visual < FullyRetracted ? "submitted" : "retracted";
        string button = authored && pose.Button is { } buttonOffset
            ? FormattableString.Invariant($" Follow offset {buttonOffset.X:F3},{buttonOffset.Y:F3},{buttonOffset.Z:F3} m.") : "";
        return result + FormattableString.Invariant(
            $" Visual fraction {visual:F3}; {mode}; local Z {offsetA.Z:F5}, {offsetB.Z:F5} m; leaves {leaves}.") + button;
    }

    /// <summary>How far (metres) the interaction ray reaches.</summary>
    private const float MaxPickDistance = 3.5f;
    /// <summary>Margin (metres) added around each limb's sprite cutout for the character pick.</summary>
    private const float CharacterPadding = 0.1f;
    /// <summary>A character counts as aimed at when a limb centre passes within this distance (metres) of the ray.</summary>
    private const float CharacterAimRadius = 0.3f;
    /// <summary>A near miss may lie this far (metres) past the surface the ray stopped at, if nothing hides it.</summary>
    private const float CharacterFloorSlack = 0.6f;

    /// <summary>What kind of surface the last item pick hit, for the "target" command.</summary>
    internal static string? LastPickKind { get; private set; }

    /// <summary>Every item surface the last pick ray crossed (before any wall), for the "target" command.</summary>
    internal static List<(object Item, string Kind, float Distance)> LastPickHits { get; } = [];
    internal static float LastPickWall { get; private set; }

    /// <summary>
    /// How far behind an item the player can't use another one they can use still wins the pick: items stacked on one
    /// spot (an outpost's ship vent and the loose vent spawned on it) have boxes within a few centimetres of each other.
    /// </summary>
    private const float StackedPickTolerance = 0.05f;

    /// <param name="usable">Whether the player can use an item (the game's own check); null to take the nearest hit.</param>
    internal (object? Item, CharacterSurface? Character, bool Wall, float Distance, bool DirectFocus) Pick(Vector3 origin, Vector3 direction,
        IReadOnlyList<ItemSurface>? items, IReadOnlyList<CharacterSurface>? characters, Func<object, bool>? usable = null)
    {
        float distance = MaxPickDistance;
        bool wall = false;
        bool directFocus = false;
        object? target = null;
        foreach (RaySurface solid in solidSurfaces)
        {
            if (!solid.Intersect(origin, direction, out float hit) || hit >= distance) { continue; }
            distance = hit;
            wall = true;
        }
        // The nearest usable item in front of the walls, in case an unusable one stacked on it is hit first.
        float solidDistance = distance, usableDistance = float.MaxValue;
        object? usableTarget = null;
        bool usableDirect = false;
        string? usableKind = null;
        LastPickKind = null;
        LastPickHits.Clear();
        LastPickWall = distance;
        foreach (Panel panel in panels)
        {
            Opening opening = panel.Opening;
            float length = RemainingPanel(opening);
            if (opening.Portal.Item is not { } item) { continue; }
            // The leaf and the integrated button activate the same stock item. A hit on either
            // can focus it even when the door is missing from the 2D camera's candidate list.
            bool integratedDoor = opening.Plane.Vertical && opening.Portal.HasIntegratedButtons;
            if (length > 0.008f)
            {
                TryItem(new ItemSurface(item, PanelSurface(opening, length)), allowDirectFocus: integratedDoor);
            }
            // Keep jamb access for doors without a rendered button.
            if (opening.Plane.Vertical && opening.To - opening.From > 1.2f &&
                !(opening.Portal.HasIntegratedButtons && HasModel(opening) && props?.Get("DoorButton") is not null))
            {
                float buttonY = opening.From + 0.90f;
                var jamb = new RaySurface(new Vector3(opening.Plane.Position, buttonY, doorHalfDepth),
                    new Vector3(0, 0, 0.16f), new Vector3(0, 0.30f, 0));
                TryItem(new ItemSurface(item, jamb), edgeTolerance: 0.002f, allowDirectFocus: integratedDoor);
            }
        }
        foreach (DoorButton button in doorButtons) { TryItem(button.Pick); }
        foreach (ItemSurface ladder in ladderSurfaces) { TryItem(ladder); }
        if (items is not null)
        {
            foreach (ItemSurface item in items) { TryItem(item); }
        }
        // An open hatch has no panel left to aim at; like clicking it in 2D, the opening itself selects the hatch so
        // it can be closed. Only when nothing else is in the way, so ladders and items seen through it still win.
        // Whether it may be used directly (or only from its button) is CanFocus's call, as in vanilla.
        if (target is null)
        {
            foreach (Panel panel in panels)
            {
                Opening opening = panel.Opening;
                if (opening.Plane.Vertical || opening.Portal.Item is not { } hatch || RemainingPanel(opening) > 0.008f) { continue; }
                TryItem(new ItemSurface(hatch, PanelSurface(opening, opening.To - opening.From)));
            }
        }
        if (usableTarget is not null && target is not null && !ReferenceEquals(usableTarget, target) &&
            usableDistance <= distance + StackedPickTolerance && usable?.Invoke(target) == false)
        {
            LastPickKind = $"{usableKind}, {usableDistance - distance:F3} m behind unusable {target}";
            target = usableTarget;
            distance = usableDistance;
            directFocus = usableDirect;
        }
        CharacterSurface? character = null;
        if (characters is not null)
        {
            // The limbs are flat sprite cutouts through the middle of the body, so the 3D model reaches past them and
            // thin limbs are easy to miss. Each cutout is padded, and when the ray hits none, the limb whose centre
            // passes nearest the ray (within CharacterAimRadius) is taken if nothing solid stands between the eye and
            // it. That also catches a body lying on the floor, whose cutout the ray would otherwise meet below the floor.
            float closest = CharacterAimRadius;
            // An item the ray hit keeps priority over a near miss behind it; only a wall or floor gets the slack.
            float reach = target is null ? distance + CharacterFloorSlack : distance;
            CharacterSurface? nearMiss = null;
            Vector3 nearPoint = default;
            foreach (CharacterSurface candidate in characters)
            {
                RaySurface limb = candidate.Surface;
                if (limb.Intersect(origin, direction, out float hit, CharacterPadding) && hit < distance)
                {
                    distance = hit;
                    character = candidate;
                    continue;
                }
                if (character is not null) { continue; }
                Vector3 centre = limb.Start + (limb.Across + limb.Up) * 0.5f;
                float along = Vector3.Dot(centre - origin, direction);
                if (along < FirstPersonCamera.NearClip || along > reach || along > MaxPickDistance) { continue; }
                float miss = Vector3.Distance(origin + direction * along, centre);
                if (miss >= closest) { continue; }
                closest = miss;
                nearMiss = candidate;
                nearPoint = centre;
            }
            if (character is null && nearMiss is { } near && Clear(nearPoint))
            {
                character = near;
                distance = Vector3.Distance(origin, nearPoint);
            }
        }
        return character.HasValue
            ? (null, character, false, distance, false)
            : (target, null, wall && target is null, distance, directFocus);

        // Nothing solid (hull or a closed door or hatch) lies between the eye and the point.
        bool Clear(Vector3 point)
        {
            Vector3 toward = point - origin;
            float length = toward.Length();
            if (length < 0.001f) { return true; }
            toward /= length;
            float limit = length - 0.02f;
            foreach (RaySurface solid in solidSurfaces)
            {
                if (solid.Intersect(origin, toward, out float hit) && hit < limit) { return false; }
            }
            foreach (Panel panel in panels)
            {
                float remaining = RemainingPanel(panel.Opening);
                if (remaining > 0.008f && PanelSurface(panel.Opening, remaining).Intersect(origin, toward, out float hit) &&
                    hit < limit) { return false; }
            }
            return true;
        }

        void TryItem(ItemSurface candidate, float edgeTolerance = 0f, bool allowDirectFocus = false)
        {
            if (!candidate.Intersect(origin, direction, out float hit)) { return; }
            string kind = candidate.IsButton ? "button" : candidate.Hitbox is null ? "flat sprite plane" : "3D model box";
            if (LastPickHits.Count < 12) { LastPickHits.Add((candidate.Item, kind, hit)); }
            if (usable is not null && hit < solidDistance + edgeTolerance && hit < usableDistance && usable(candidate.Item))
            {
                usableDistance = hit;
                usableTarget = candidate.Item;
                usableDirect = candidate.IsButton || allowDirectFocus;
                usableKind = kind;
            }
            if (hit >= distance + edgeTolerance) { return; }
            distance = hit;
            target = candidate.Item;
            LastPickKind = kind;
            directFocus = candidate.IsButton || allowDirectFocus;
        }
    }

    /// <summary>
    /// Distance along a normalised ray to the nearest hull surface or closed door/hatch panel, or
    /// <paramref name="max"/> when nothing is hit before it. Used by the third-person boom.
    /// </summary>
    internal float Cast(Vector3 origin, Vector3 direction, float max)
    {
        float distance = max;
        foreach (RaySurface solid in solidSurfaces)
        {
            if (solid.Intersect(origin, direction, out float hit) && hit < distance) { distance = hit; }
        }
        foreach (Panel panel in panels)
        {
            float length = RemainingPanel(panel.Opening);
            if (length > 0.008f && PanelSurface(panel.Opening, length).Intersect(origin, direction, out float hit) && hit < distance)
            {
                distance = hit;
            }
        }
        return distance;
    }

    /// <summary>The closed part of a door (vertical plane) or hatch (horizontal plane) panel.</summary>
    private RaySurface PanelSurface(Opening opening, float length)
    {
        float half = CutHalfDepth(opening.Plane.Vertical);
        return opening.Plane.Vertical
            ? new(new Vector3(opening.Plane.Position, opening.To - length, -half),
                new Vector3(0, 0, 2 * half), new Vector3(0, length, 0))
            : new(new Vector3(opening.From, opening.Plane.Position, -half),
                new Vector3(length, 0, 0), new Vector3(0, 0, 2 * half));
    }

    /// <summary>Half the cut's extent in depth: the 3D frame's half width when modelled, else the stock 1.02 m.</summary>
    private float CutHalfDepth(bool vertical) => vertical ? doorHalfDepth : hatchHalfDepth;

    internal void PrepareDamage(GraphicsDevice graphics)
    {
        HullDamage? damage = HullDamage.Enabled ? layout.Damage : null;
        damage?.Update(graphics, Grid);
    }

    internal void DrawShadowFace(GraphicsDevice graphics, in ItemLights.Light light, Matrix view, Matrix projection)
    {
        Texture2D blank = White(graphics);
        HullDamageEffect shader = DamageShader(graphics) ?? (plainShadowShader ??= new HullDamageEffect(graphics, blank));
        HullDamage? damage = HullDamage.Enabled && layout.Damage is { AnyWalls: true, Map: not null } map ? map : null;
        var frustum = new BoundingFrustum(view * projection);
        float inverseRange = 1f / light.Range;
        shader.SetShadowFrame(view, projection, light.Position, inverseRange);
        HullDamageEffect.PrepareSamplers(graphics);
        foreach (Batch batch in batches)
        {
            if (!ItemLights.Reaches(light, batch.Bounds, light.Range) || frustum.Contains(batch.Bounds) == ContainmentType.Disjoint) { continue; }
            if (damage is not null)
            {
                DrawDamagedBatch(graphics, shader, shader.ShadowDepth, batch, blank, 1f, damage);
                continue;
            }
            Draw(batch.Mesh, blank, 0f);
        }
        foreach (Traversal marker in traversalBatches)
        {
            if (!ItemLights.Reaches(light, marker.Bounds, light.Range) || frustum.Contains(marker.Bounds) == ContainmentType.Disjoint) { continue; }
            Draw(marker.Mesh, marker.Texture, 96f / 255f);
        }
        foreach (var (mesh, bounds) in LadderShadows(graphics))
        {
            if (!ItemLights.Reaches(light, bounds, light.Range) || frustum.Contains(bounds) == ContainmentType.Disjoint) { continue; }
            Draw(mesh, blank, 0f);
        }
        foreach (Panel panel in panels)
        {
            Opening opening = panel.Opening;
            float length = (opening.To - opening.From) * (1f - VisualOpen(opening.Portal));
            if (length <= 0.008f) { continue; }
            bool vertical = opening.Plane.Vertical;
            RaySurface surface = PanelSurface(opening, length);
            Vector3 end = surface.Start + surface.Across + surface.Up;
            var bounds = new BoundingBox(Vector3.Min(surface.Start, end), Vector3.Max(surface.Start, end));
            if (!ItemLights.Reaches(light, bounds, light.Range) || frustum.Contains(bounds) == ContainmentType.Disjoint) { continue; }
            Matrix world = PanelWorld(opening, length);
            shader.SetShadowWorld(world, light.Position, inverseRange);
            Draw(panel.Mesh, panel.Texture, 96f / 255f, DoorDamage(opening.Portal), opening.Portal.Holes?.Invoke() == true,
                vertical ? Vector3.UnitZ : Vector3.UnitX, vertical ? Vector3.UnitY : Vector3.UnitZ);
        }

        void Draw(MeshBuffers mesh, Texture2D texture, float alpha, float uniformDamage = 0f, bool holes = false,
            Vector3 u = default, Vector3 v = default)
        {
            shader.Effect.CurrentTechnique = shader.ShadowDepth;
            shader.SetSurface(texture, Vector4.One, blank, 1f, blank, Vector4.Zero, u, v, uniformDamage, holes, alpha);
            mesh.Draw(graphics, shader.Effect);
        }
    }

    private static Matrix PanelWorld(Opening opening, float length) => opening.Plane.Vertical
        ? Matrix.CreateScale(1, length, 1) * Matrix.CreateTranslation(0, opening.To - length, 0)
        : Matrix.CreateScale(length, 1, 1) * Matrix.CreateTranslation(opening.From, 0, 0);

    private List<(MeshBuffers Mesh, BoundingBox Bounds)> LadderShadows(GraphicsDevice graphics)
    {
        if (ladderShadows is not null) { return ladderShadows; }
        ladderShadows = [];
        foreach (ShipTraversal ladder in modelLadders)
        {
            var vertices = new List<VertexPositionDualTexture>();
            var indices = new List<short>();
            BoundingBox? bounds = null;
            foreach (var (piece, world) in LadderPieces(props!, ladder))
            {
                BoundingBox box = ViewCull.Transform(piece.Min, piece.Max, world);
                bounds = bounds is { } previous ? BoundingBox.CreateMerged(previous, box) : box;
                foreach (GlbModel.Primitive primitive in piece.Mesh.Primitives)
                {
                    if (primitive.Mode == GlbModel.AlphaMode.Blend || primitive.Indices.Length == 0 ||
                        primitive.Positions.Length > ushort.MaxValue) { continue; }
                    if (vertices.Count + primitive.Positions.Length > ushort.MaxValue) { Upload(); }
                    int offset = vertices.Count;
                    foreach (Vector3 point in primitive.Positions) { vertices.Add(new(Vector3.Transform(point, world), Vector2.Zero, Vector2.Zero)); }
                    foreach (int index in primitive.Indices) { indices.Add(unchecked((short)(offset + index))); }
                }
            }
            Upload();

            void Upload()
            {
                if (indices.Count == 0 || bounds is not { } box) { return; }
                ladderShadows.Add((new MeshBuffers(graphics, vertices.ToArray(), indices.ToArray()), box));
                vertices.Clear();
                indices.Clear();
            }
        }
        return ladderShadows;
    }

    internal void Draw(GraphicsDevice graphics, BasicEffect effect, AlphaTestEffect cutout, DualTextureEffect lit, ShipLighting? lighting)
    {
        if (TextureAudit.Drawing3D is { } audit)
        {
            foreach (Batch batch in batches) { audit.GeometryTexture(batch.Material.Texture); }
            foreach (Traversal marker in traversalBatches) { audit.GeometryTexture(marker.Texture); }
        }
        // Structural damage: read the stock wall sections, then draw damaged walls, decks, doors and props with the shader.
        HullDamage? damage = HullDamage.Enabled ? layout.Damage : null;
        if (lighting?.ShadowsPrepared != true) { PrepareDamage(graphics); }
        rooms?.UpdateHoles(damage?.HoledSections);
        UpdateOccluders(damage?.HoledSections);
        HullDamageEffect? shader = DamageShader(graphics);
        if (props is not null) { props.DamageEffect = shader; }
        bool damagedWalls = shader is not null && damage is { AnyWalls: true, Map: not null };
        BoundingFrustum? frustum = ViewCull.For(effect.View, effect.Projection);
        // The hull itself only takes frustum culling: its batches are prebuilt and cheap, and a wall wrongly portal-culled
        // (a stairwell hull, a room seen edge-on through its opening) leaves a hole straight into the sea.
        bool InView(in Batch batch) => ViewCull.Visible(frustum, batch.Bounds, ViewCull.Kind.ShipChunk, portals: false);

        graphics.SamplerStates[0] = SamplerState.LinearClamp;
        // Walls and decks read the map without the focused-item highlight (see ShipLighting.RoomTexture).
        if (lighting?.RoomTexture is { } lightmap)
        {
            // Vanilla multiplies the world by twice its lightmap; DualTextureEffect's modulate is the same 2×.
            graphics.SamplerStates[1] = SamplerState.LinearClamp;
            lit.World = Matrix.Identity;
            lit.View = effect.View;
            lit.Projection = effect.Projection;
            if (damagedWalls) { shader!.SetFrame(effect.View, effect.Projection, lit); }
            foreach (Batch batch in batches)
            {
                if (!InView(batch)) { continue; }
                Texture2D map = batch.Material.Soft ? lighting.SoftTexture ?? lightmap : lightmap;
                if (damagedWalls)
                {
                    DrawDamagedBatch(graphics, shader!, shader!.Surface, batch, map, 2f, damage!);
                    continue;
                }
                lit.Texture2 = map;
                lit.Texture = batch.Material.Texture;
                lit.DiffuseColor = batch.Material.Tint;
                batch.Mesh.Draw(graphics, lit);
            }
            // Flashlights, diving suits and other carried lights shine from their source in 3D.
            // Screen and lamp glows too, four lights per pass.
            if (lighting.PrepareItemPass(graphics, effect.View, effect.Projection, lit) is { } itemPass)
            for (int pass = 0; pass < lighting.ItemPassCount; pass++)
            {
                IReadOnlyList<ItemLights.Light> passLights = lighting.ItemPassLights(pass);
                lighting.UseItemPass(itemPass, pass);
                EffectTechnique? damagePass = damagedWalls ? lighting.UseDamageLightPass(shader!, pass) : null;
                foreach (Batch batch in batches)
                {
                    // Not counted again: the main pass above already tested these boxes.
                    if (frustum is not null && frustum.Contains(batch.Bounds) == ContainmentType.Disjoint) { continue; }
                    if (!ItemLights.Reaches(passLights, batch.Bounds)) { continue; }
                    if (damagedWalls)
                    {
                        // The same holes, so the light doesn't paint the missing plate over the room or sea behind it.
                        BlendState blend = graphics.BlendState;
                        DepthStencilState depth = graphics.DepthStencilState;
                        graphics.BlendState = ItemLightEffect.Additive;
                        graphics.DepthStencilState = DepthStencilState.DepthRead;
                        try { DrawDamagedBatch(graphics, shader!, damagePass!, batch, lightmap, 2f, damage!); }
                        finally
                        {
                            graphics.BlendState = blend;
                            graphics.DepthStencilState = depth;
                        }
                        continue;
                    }
                    ShipLighting.DrawItemPass(graphics, itemPass, batch.Material.Texture, batch.Material.Tint,
                        pass => batch.Mesh.Draw(graphics, pass));
                }
            }
        }
        else
        {
            effect.World = Matrix.Identity;
            if (damagedWalls) { shader!.SetFrame(effect.View, effect.Projection, effect); }
            foreach (Batch batch in batches)
            {
                if (!InView(batch)) { continue; }
                if (damagedWalls)
                {
                    DrawDamagedBatch(graphics, shader!, shader!.Surface, batch, White(graphics), 1f, damage!);
                    continue;
                }
                effect.Texture = batch.Material.Texture;
                effect.DiffuseColor = batch.Material.Tint;
                batch.Mesh.Draw(graphics, effect);
            }
        }
        graphics.SamplerStates[0] = SamplerState.LinearClamp;

        // A remaining door panel is a solid occluder. Reject transparent atlas pixels
        // in the shader so only the visible part of the panel writes the depth buffer.
        cutout.View = effect.View;
        cutout.Projection = effect.Projection;
        foreach (Panel panel in panels)
        {
            Opening opening = panel.Opening;
            float length = (opening.To - opening.From) * (1f - VisualOpen(opening.Portal));
            if (length <= 0.008f || HasModel(opening)) { continue; }
            RoomRect gap = opening.Portal.Bounds;
            Vector3 shade = 0.90f * (lighting?.Shade(new Vector2(gap.MidX, (gap.Top + gap.Bottom) / 2)) ?? Vector3.One);
            Matrix world = PanelWorld(opening, length);
            float doorDamage = DoorDamage(opening.Portal);
            if (shader is not null && doorDamage > 0.004f)
            {
                // Like vanilla's broken door sprite: cracks, then holes once the door is below its repair threshold.
                bool vertical = opening.Plane.Vertical;
                shader.SetFrame(effect.View, effect.Projection, cutout);
                shader.SetWorld(world);
                shader.Effect.CurrentTechnique = shader.Surface;
                shader.SetSurface(panel.Texture, new Vector4(shade, 1f), White(graphics), 1f, White(graphics), Vector4.Zero,
                    vertical ? Vector3.UnitZ : Vector3.UnitX, vertical ? Vector3.UnitY : Vector3.UnitZ,
                    doorDamage, opening.Portal.Holes?.Invoke() == true, cutout.ReferenceAlpha / 255f);
                HullDamageEffect.PrepareSamplers(graphics);
                panel.Mesh.Draw(graphics, shader.Effect);
                graphics.SamplerStates[0] = SamplerState.LinearClamp;
                continue;
            }
            cutout.DiffuseColor = shade;
            cutout.Texture = panel.Texture;
            cutout.World = world;
            panel.Mesh.Draw(graphics, cutout);
        }
        cutout.World = Matrix.Identity;
        DrawGrime(graphics, cutout, lighting);
        DrawWelds(graphics, cutout, lighting);
        DrawTraversals(graphics, cutout, lighting, DamageShader(graphics));
        if (props is not null)
        {
            props.Frustum = frustum;
            DrawProps(cutout, lit, lighting, Matrix.Invert(effect.View).Translation);
        }
    }

    /// <summary>
    /// Ladders, stairs and grate platforms. With the hull-damage shader (at zero damage) they read the lightmap per pixel,
    /// keep their alpha cut-outs (grate holes, rungs), and take the 3D light passes like the walls; without it, one
    /// light value per piece.
    /// </summary>
    private void DrawTraversals(GraphicsDevice graphics, AlphaTestEffect cutout, ShipLighting? lighting, HullDamageEffect? shader)
    {
        if (traversalBatches.Count == 0) { return; }
        SamplerState sampler = graphics.SamplerStates[0];
        if (shader is null || lighting?.RoomTexture is not { } map)
        {
            foreach (Traversal marker in traversalBatches)
            {
                graphics.SamplerStates[0] = ReferenceEquals(marker.Texture, grate) ? SamplerState.AnisotropicClamp : sampler;
                cutout.Texture = marker.Texture;
                cutout.DiffuseColor = lighting?.Shade(marker.LightPoint) ?? Vector3.One;
                marker.Mesh.Draw(graphics, cutout);
            }
            graphics.SamplerStates[0] = sampler;
            return;
        }
        float reference = cutout.ReferenceAlpha / 255f;
        shader.SetFrame(cutout.View, cutout.Projection, cutout);
        void Draw(EffectTechnique technique, IReadOnlyList<ItemLights.Light>? passLights = null)
        {
            shader.Effect.CurrentTechnique = technique;
            foreach (Traversal marker in traversalBatches)
            {
                if (passLights is not null && !ItemLights.Reaches(passLights, marker.Bounds)) { continue; }
                // A white damage map read through a zero channel: no damage, but the shader's lighting and alpha test.
                shader.SetSurface(marker.Texture, Vector4.One, map, 2f, White(graphics), Vector4.Zero,
                    Vector3.UnitX, Vector3.UnitY, 0f, false, reference);
                HullDamageEffect.PrepareSamplers(graphics);
                if (ReferenceEquals(marker.Texture, grate)) { graphics.SamplerStates[0] = SamplerState.AnisotropicClamp; }
                marker.Mesh.Draw(graphics, shader.Effect);
            }
        }
        shader.SetLights([]);
        Draw(shader.Surface);
        graphics.SamplerStates[0] = SamplerState.LinearClamp;
        if (lighting.ItemPassCount == 0) { return; }
        BlendState blend = graphics.BlendState;
        DepthStencilState depth = graphics.DepthStencilState;
        graphics.BlendState = ItemLightEffect.Additive;
        graphics.DepthStencilState = DepthStencilState.DepthRead;
        try
        {
            for (int pass = 0; pass < lighting.ItemPassCount; pass++)
            {
                IReadOnlyList<ItemLights.Light> passLights = lighting.ItemPassLights(pass);
                Draw(lighting.UseDamageLightPass(shader, pass), passLights);
            }
        }
        finally
        {
            graphics.BlendState = blend;
            graphics.DepthStencilState = depth;
            graphics.SamplerStates[0] = SamplerState.LinearClamp;
        }
    }

    /// <summary>The grime decals, blended over the walls and decks without writing depth, so overlaps layer softly.</summary>
    private void DrawGrime(GraphicsDevice graphics, AlphaTestEffect cutout, ShipLighting? lighting)
    {
        if (grimeBatches.Count == 0) { return; }
        BlendState blend = graphics.BlendState;
        DepthStencilState depth = graphics.DepthStencilState;
        int reference = cutout.ReferenceAlpha;
        float alpha = cutout.Alpha;
        graphics.BlendState = BlendState.NonPremultiplied;
        graphics.DepthStencilState = DepthStencilState.DepthRead;
        cutout.ReferenceAlpha = 2;
        cutout.Alpha = GrimeAlpha;
        try
        {
            foreach (var marker in grimeBatches)
            {
                cutout.Texture = marker.Texture;
                cutout.DiffuseColor = lighting?.Shade(marker.LightPoint) ?? Vector3.One;
                marker.Mesh.Draw(graphics, cutout);
            }
        }
        finally
        {
            cutout.ReferenceAlpha = reference;
            cutout.Alpha = alpha;
            graphics.BlendState = blend;
            graphics.DepthStencilState = depth;
        }
    }

    private bool HasModel(Opening opening) =>
        props?.Get(opening.Plane.Vertical ? "Door_Frame" : HatchPoseProfile.Frame) is not null;

    private const float FullyRetracted = 0.995f;

    private bool TryHatchPose(Opening opening, float open, out HatchPose pose)
    {
        pose = default;
        return props?.Get(HatchPoseProfile.LeafA) is not null && props.Get(HatchPoseProfile.LeafB) is not null &&
            ModelSources.HatchPose(opening.Portal.Kind) is { } profile && profile.TryEvaluate(open, out pose) &&
            (!pose.Button.HasValue || props.Get(HatchPoseProfile.Button) is not null);
    }

    private static float HatchLeafAnchor(PropModels.Piece leaf) =>
        MathF.Abs(leaf.Min.Z) > MathF.Abs(leaf.Max.Z) ? leaf.Min.Z : leaf.Max.Z;

    private static Vector3 HatchLeafOffset(PropModels.Piece leaf, float anchor, float open, System.Numerics.Vector3? authored)
    {
        if (authored is { } offset) { return RenderVector(offset); }
        float travel = leaf.Mesh.Extras.TryGetValue("open_travel_m", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.Number
            ? t.GetSingle() : MathF.Abs(anchor) + 0.01f;
        return new Vector3(0f, 0f, MathF.Sign(anchor) * open * travel);
    }

    private static Vector3 RenderVector(System.Numerics.Vector3 value) => new(value.X, value.Y, value.Z);

    private static BoundingBox LeafClipBounds(ClipBox box, System.Numerics.Vector3 localOffset)
    {
        var (min, max) = box.AtLeaf(localOffset);
        return new BoundingBox(RenderVector(min), RenderVector(max));
    }

    /// <summary>Door and hatch models in every cut opening that has a door item, and the ladder models.</summary>
    private void DrawProps(AlphaTestEffect effect, DualTextureEffect mapped, ShipLighting? lighting, Vector3 camera)
    {
        PropModels models = props!;
        bool lit = lighting?.Active == true;
        Vector3 Light(Vector2 point) => lit ? lighting!.Sample(point) : Vector3.One;
        double motionTime = itemMotionTime();
        bool ApplyPlacement(object? item, string? id, ref Matrix world)
        {
            if (item == null || id == null) { return false; }
            bool moved = false;
            if (ModelSources.ItemMotion(id)?.Sample(ItemMotionView.Placed, motionTime) is { } motion)
            {
                world = motion.Apply(world.Numerics()).Xna();
                moved = true;
            }
            if (ModelSources.Behavior(id)?.Evaluate(item, motionTime, ModelSources.ReportProblem) is { } poses &&
                poses.TryGetValue("item", out var pose))
            {
                world = pose.Apply(world.Numerics()).Xna();
                moved = true;
            }
            return moved;
        }
        foreach (Opening opening in openings.Values)
        {
            if (opening.Portal.OpenFraction is null || !HasModel(opening)) { continue; }
            float open = VisualOpen(opening.Portal);
            // Door and hatch models fill the gap between the rooms they join, outside both room boxes.
            models.InPortal = true;
            try
            {
                if (opening.Plane.Vertical) { AddDoor(opening, open); }
                else { AddHatch(opening, open); }
            }
            finally { models.InPortal = false; }
        }
        foreach (ShipTraversal ladder in modelLadders) { AddLadderModel(ladder); }
        foreach (DoorButton button in doorButtons)
        {
            Vector3 at = button.World.Translation;
            models.Add(button.Piece, button.World, Light(new Vector2(at.X, at.Y)), lit, camera, lighting);
        }
        // The lightmap effect draws the pieces queued with the lighting map (the ladder models) per pixel.
        models.Draw(effect, lit, mapped, lighting);

        // A damaged leaf keeps the hull-damage shader (cracks and holes), lit by one value per vertex.
        ShipLighting? Mapped(float damage) => damage > 0.004f && models.DamageEffect is not null ? null : lighting;

        // Moves a point inside a door slab (across, half-width around the gap's centre line) out to the near room,
        // a little past the gap so it lands inside the hull, and keeps it inside the opening along the gap.
        static Vector2 Outside(float across, float along, float line, float half, float from, float to)
        {
            const float Margin = 0.12f;
            float offset = across - line;
            if (MathF.Abs(offset) < half + Margin) { across = line + (offset < 0f ? -1f : 1f) * (half + Margin); }
            float inset = MathF.Min(Margin, (to - from) / 2);
            return new Vector2(across, Math.Clamp(along, from + inset, to - inset));
        }

        void AddDoor(Opening opening, float open)
        {
            PropModels.Piece frame = models.Get("Door_Frame")!;
            float openHeight = frame.Mesh.Extras.TryGetValue("opening_m", out var size) && size.GetArrayLength() >= 2
                ? size[1].GetSingle() : 2.08f;
            float x = opening.Plane.Position;
            // Model: opening across X, height up Y, depth along Z. Turn it into the wall plane
            // (depth along X) and stretch it to the cut's height.
            float heightScale = (opening.To - opening.From) / openHeight;
            Matrix world = Matrix.CreateScale(1f, heightScale, 1f) *
                Matrix.CreateRotationY(MathHelper.PiOver2) * Matrix.CreateTranslation(x, opening.From, 0f);
            bool moved = ApplyPlacement(opening.Portal.Item, opening.Portal.Kind, ref world);
            Vector3 light = Light(new Vector2(x, (opening.From + opening.To) / 2));
            // The sill sinks into the floor; cut it at the floor so it can't show through the ceiling below.
            const float Far = 1000f;
            var aboveFloor = new BoundingBox(new Vector3(-Far, opening.From - 0.01f, -Far), new Vector3(Far, Far, Far));
            // The model fills the gap between two hulls, which the lightmap leaves unlit; each face reads the room
            // on its own side instead (see Outside).
            Func<Vector3, Vector2> lightAt = p => Outside(p.X, p.Y, x, opening.Portal.Bounds.Width / 2, opening.From, opening.To);
            BoundingBox? localFloor = moved ? new BoundingBox(
                new Vector3(-Far, -0.01f / heightScale, -Far), new Vector3(Far, Far, Far)) : null;
            models.Add(frame, world, light, lit, camera, lighting, clip: moved ? null : aboveFloor,
                lightAt: lightAt, leafClip: localFloor);
            string kind = opening.Portal.Kind ?? "";
            bool windowed = kind.Contains("windowed", StringComparison.OrdinalIgnoreCase);
            if (open < 0.995f)
            {
                // Like the stock door, the panel slides up into the header as it opens; what passes the top of the
                // opening is cut off rather than the panel being squashed.
                Matrix slide = Matrix.CreateTranslation(0f, open * openHeight, 0f) * world;
                var doorway = new BoundingBox(new Vector3(-Far, opening.From - 0.01f, -Far), new Vector3(Far, opening.To, Far));
                BoundingBox? leafCut = moved ? new BoundingBox(
                    new Vector3(-Far, -0.01f / heightScale - open * openHeight, -Far),
                    new Vector3(Far, (1f - open) * openHeight, Far)) : null;
                float damage = DoorDamage(opening.Portal);
                bool holes = opening.Portal.Holes?.Invoke() == true;
                BoundingBox? clip = moved ? null : doorway;
                if (models.Get(windowed ? "Door_Leaf_Windowed" : "Door_Leaf") is { } leaf) { models.Add(leaf, slide, light, lit, camera, Mapped(damage), damage, holes, clip, lightAt: lightAt, leafClip: leafCut); }
                if (windowed && models.Get("Door_Leaf_Windowed_Glass") is { } pane) { models.Add(pane, slide, light, lit, camera, Mapped(damage), damage, holes, clip, lightAt: lightAt, leafClip: leafCut); }
            }
        }

        void AddHatch(Opening opening, float open)
        {
            PropModels.Piece frame = models.Get(HatchPoseProfile.Frame)!;
            RoomRect gap = opening.Portal.Bounds;
            float width = MathF.Max(opening.To - opening.From, 0.3f);
            // Model origin is the walkable top surface; the frame keeps its modelled depth (Hatch_Watertight.blend)
            // and only stretches across to the gap's width.
            Matrix world = Matrix.CreateScale(width / (frame.Max.X - frame.Min.X), 1f, 1f) *
                Matrix.CreateTranslation((opening.From + opening.To) / 2, gap.Top, 0f);
            bool moved = ApplyPlacement(opening.Portal.Item, opening.Portal.Kind, ref world);
            Vector3 light = Light(new Vector2((opening.From + opening.To) / 2, opening.Plane.Position));
            float centre = gap.Top - gap.Height / 2;
            Func<Vector3, Vector2> lightAt = p =>
            {
                Vector2 flipped = Outside(p.Y, p.X, centre, gap.Height / 2, opening.From, opening.To);
                return new Vector2(flipped.Y, flipped.X);
            };
            models.Add(frame, world, light, lit, camera, lighting, lightAt: lightAt);
            bool authored = TryHatchPose(opening, open, out HatchPose pose);
            if (authored && pose.Button is { } relativeButton && models.Get(HatchPoseProfile.Button) is { } button)
            {
                Matrix attached = Matrix.CreateTranslation(RenderVector(relativeButton)) * world;
                models.Add(button, attached, light, lit, camera, lighting, lightAt: lightAt);
            }
            if (open >= FullyRetracted && (!authored || pose.Clip is null)) { return; }
            float damage = DoorDamage(opening.Portal);
            bool holes = opening.Portal.Holes?.Invoke() == true;
            // The double leaves slide apart, under the frame's bars; past the lid's edge they are cut off.
            AddLeaf(HatchPoseProfile.LeafA, authored ? pose.LeafA : null);
            AddLeaf(HatchPoseProfile.LeafB, authored ? pose.LeafB : null);

            void AddLeaf(string name, System.Numerics.Vector3? offset)
            {
                if (models.Get(name) is not { } leaf) { return; }
                float anchor = HatchLeafAnchor(leaf);
                float lidHalf = MathF.Abs(anchor);
                Vector3 leafShift = HatchLeafOffset(leaf, anchor, open, offset);
                Matrix slide = Matrix.CreateTranslation(leafShift) * world;
                if (offset is { } localOffset && pose.Clip is { } box)
                {
                    // Both the leaf translation and the authored box use the fitted frame's local axes.
                    // Taking the box into mesh-local space first keeps the clip exact if the frame moves or rotates.
                    models.Add(leaf, slide, light, lit, camera, Mapped(damage), damage, holes,
                        lightAt: lightAt, leafClip: LeafClipBounds(box, localOffset));
                    return;
                }
                if (moved)
                {
                    var localLid = new BoundingBox(new Vector3(-1000f, -1000f, -lidHalf) - leafShift,
                        new Vector3(1000f, 1000f, lidHalf) - leafShift);
                    models.Add(leaf, slide, light, lit, camera, Mapped(damage), damage, holes, lightAt: lightAt, leafClip: localLid);
                    return;
                }
                // The lid's footprint, in the hatch's own space, carried to world space.
                Vector3 a = Vector3.Transform(new Vector3(-1000f, -1000f, -lidHalf), world);
                Vector3 b = Vector3.Transform(new Vector3(1000f, 1000f, lidHalf), world);
                var lid = new BoundingBox(Vector3.Min(a, b), Vector3.Max(a, b));
                models.Add(leaf, slide, light, lit, camera, Mapped(damage), damage, holes, lid, lightAt: lightAt);
            }
        }

        void AddLadderModel(ShipTraversal ladder)
        {
            RoomRect r = ladder.Bounds;
            Vector3 light = Light(new Vector2(r.MidX, (r.Top + r.Bottom) / 2));
            Matrix pivot = Matrix.CreateTranslation(r.MidX, r.Bottom, LadderDepth);
            Matrix edited = pivot;
            bool moved = ApplyPlacement(ladder.Item, ladder.ItemKind, ref edited);
            Matrix delta = moved ? Matrix.Invert(pivot) * edited : Matrix.Identity;
            foreach (var (piece, world) in LadderPieces(models, ladder))
            {
                models.Add(piece, moved ? world * delta : world, light, lit, camera, lighting);
            }
        }
    }

    private static IEnumerable<(PropModels.Piece Piece, Matrix World)> LadderPieces(PropModels models, ShipTraversal ladder)
    {
        PropModels.Piece rails = models.Get("Ladder_Rails")!;
        RoomRect r = ladder.Bounds;
        // Keep the rails at the stock ladder depth even when the model extends in front of its mount.
        float wall = LadderDepth - (rails.Min.Z + rails.Max.Z) / 2;
        yield return (rails, Matrix.CreateScale(1f, r.Height, 1f) * Matrix.CreateTranslation(r.MidX, r.Bottom, wall));
        if (models.Get("Ladder_Rung") is { } rung)
        {
            for (float y = 0.125f; y < r.Height - 0.05f; y += 0.25f)
            {
                yield return (rung, Matrix.CreateTranslation(r.MidX, r.Bottom + y, wall));
            }
        }
        if (models.Get("Ladder_Bottom") is { } foot)
        {
            yield return (foot, Matrix.CreateTranslation(r.MidX, r.Bottom, wall));
        }
    }

    public void Dispose()
    {
        foreach (Batch batch in batches) { batch.Mesh.Dispose(); }
        foreach (Panel panel in panels) { panel.Mesh.Dispose(); }
        foreach (Traversal marker in traversalBatches) { marker.Mesh.Dispose(); }
        if (ladderShadows is not null)
        {
            foreach (var (mesh, _) in ladderShadows) { mesh.Dispose(); }
        }
        foreach (var marker in grimeBatches) { marker.Mesh.Dispose(); }
        grimeBatches.Clear();
        batches.Clear();
        panels.Clear();
        traversalBatches.Clear();
        grate?.Dispose();
        grate = null;
        foreach (WeldSeam weld in welds) { weld.Mesh.Dispose(); }
        welds.Clear();
        damageShader?.Dispose();
        plainShadowShader?.Dispose();
        damageShader = null;
        white?.Dispose();
        white = null;
        endWindowBatch?.Dispose();
        endWindowBatch = null;
        endWindowTexture?.Dispose();
        endWindowTexture = null;
        layout.Damage?.Dispose();
        props?.Dispose();
    }

    /// <summary>The damage shader, built on first use; null when damage is off, its stencil is missing or it failed.</summary>
    private HullDamageEffect? DamageShader(GraphicsDevice graphics)
    {
        if (!HullDamage.Enabled || damageFailure is not null || layout.Damage?.Stencil is not { } stencil) { return null; }
        if (damageShader is not null && ReferenceEquals(damageShader.Effect.GraphicsDevice, graphics)) { return damageShader; }
        try
        {
            damageShader?.Dispose();
            damageShader = new HullDamageEffect(graphics, stencil);
            return damageShader;
        }
        catch (Exception error)
        {
            damageShader = null;
            damageFailure = error.GetBaseException().Message;
            TestLog.Write($"Hull damage shader could not be created; walls and doors draw undamaged. {error}");
            return null;
        }
    }

    private Texture2D White(GraphicsDevice graphics)
    {
        if (white is null || white.IsDisposed)
        {
            white = new Texture2D(graphics, 1, 1);
            white.SetData(new[] { Color.White });
        }
        return white;
    }

    /// <summary>Draws a wall or deck batch with the damage shader, reading the damage map channel for its face.</summary>
    private static void DrawDamagedBatch(GraphicsDevice graphics, HullDamageEffect shader, EffectTechnique technique, Batch batch,
        Texture2D light, float lightScale, HullDamage damage)
    {
        HullFace face = batch.Material.Face;
        shader.Effect.CurrentTechnique = technique;
        // Walls stand on x planes (stencil along depth and height), decks on y planes (along the ship and depth), and
        // the back and front walls on z planes (along the ship and height).
        (Vector4 channel, Vector3 u, Vector3 v) = face switch
        {
            HullFace.Wall or HullFace.LedgeEnd => (Vector4.UnitX, Vector3.UnitZ, Vector3.UnitY),
            HullFace.Deck or HullFace.Ledge => (Vector4.UnitY, Vector3.UnitX, Vector3.UnitZ),
            _ => (Vector4.UnitZ, Vector3.UnitX, Vector3.UnitY),
        };
        // Back and front walls and raised landings only crack and char: nothing is drawn behind them to show through a
        // hole. A wreck's overall wear would hole every weak spot, so its surfaces keep their plate as well.
        bool holes = face is HullFace.Wall or HullFace.Deck && damage.Baseline <= 0f;
        shader.SetSurface(batch.Material.Texture, new Vector4(batch.Material.Tint, 1f), light, lightScale, damage.Map!,
            channel, u, v, damage.Baseline, holes, 0f);
        HullDamageEffect.PrepareSamplers(graphics);
        batch.Mesh.Draw(graphics, shader.Effect);
    }

    /// <summary>
    /// Where a door or hatch panel stands. With the damage shader a broken door keeps its panel where it was, holed like
    /// vanilla's broken sprite; without it a broken door is drawn open, so it doesn't look whole while it lets you pass.
    /// </summary>
    private float VisualOpen(ShipPortal portal) =>
        damageShader is not null && HullDamage.Enabled && portal.PanelOpen is { } panel ? panel() : portal.OpenFraction?.Invoke() ?? 1f;

    private static float DoorDamage(ShipPortal portal) => HullDamage.Enabled ? portal.Damage?.Invoke() ?? 0f : 0f;

    /// <summary>
    /// The stock welded sprite as a seam on both faces of a door or hatch panel: upright down the middle of a door, like
    /// vanilla draws it, and along the line where a hatch's two leaves meet.
    /// </summary>
    private void AddWeld(GraphicsDevice graphics, Opening opening, RoomSprite sprite)
    {
        var mesh = new SurfaceMesh();
        float aspect = (float)sprite.Source.Width / Math.Max(1, sprite.Source.Height);
        if (opening.Plane.Vertical)
        {
            float height = (opening.To - opening.From) * 0.94f;
            float width = height * MathF.Min(aspect, 1f / aspect);
            float x = opening.Plane.Position;
            (float back, float front) = props?.Get("Door_Leaf") is { } leaf ? (leaf.Min.Z, leaf.Max.Z) : (-0.004f, 0.004f);
            foreach (float face in new[] { x + back - 0.006f, x + front + 0.006f })
            {
                // Upright, down the middle of the leaf like vanilla's welded sprite over the door.
                mesh.Add(sprite, new Vector3(face, opening.From + (opening.To - opening.From - height) / 2, -width / 2),
                    new Vector3(0, 0, width), new Vector3(0, height, 0), width, height);
            }
        }
        else
        {
            float width = (opening.To - opening.From) * 0.95f;
            float depth = width * MathF.Min(aspect, 1f / aspect);
            float top = opening.Plane.Position, bottom = top;
            if (HasModel(opening) && props?.Get("Hatch_Leaf_A") is { } leaf)
            {
                // As in AddHatch: the model at its own depth, its top surface on the gap's top.
                top = opening.Portal.Bounds.Top + leaf.Max.Y;
                bottom = opening.Portal.Bounds.Top + leaf.Min.Y;
            }
            float left = (opening.From + opening.To - width) / 2;
            foreach (float y in new[] { top + 0.006f, bottom - 0.006f })
            {
                // The sprite is a wide strip along the hatch, centred on the seam between the leaves.
                mesh.Add(sprite, new Vector3(left, y, -depth / 2), new Vector3(width, 0, 0), new Vector3(0, 0, depth), width, depth);
            }
        }
        welds.Add(new WeldSeam(opening, mesh.Upload(graphics), sprite.Texture));
    }

    /// <summary>Vanilla fades the welded sprite in with Door.Stuck; the alpha test makes the seam grow in instead.</summary>
    private void DrawWelds(GraphicsDevice graphics, AlphaTestEffect cutout, ShipLighting? lighting)
    {
        if (welds.Count == 0) { return; }
        float alpha = cutout.Alpha;
        try
        {
            cutout.World = Matrix.Identity;
            foreach (WeldSeam weld in welds)
            {
                ShipPortal portal = weld.Opening.Portal;
                float amount = portal.Weld?.Invoke() ?? 0f;
                if (amount <= 0.01f || VisualOpen(portal) >= 0.995f) { continue; }
                RoomRect gap = portal.Bounds;
                cutout.DiffuseColor = lighting?.Shade(new Vector2(gap.MidX, (gap.Top + gap.Bottom) / 2)) ?? Vector3.One;
                cutout.Alpha = MathHelper.Lerp(0.4f, 1f, amount);
                cutout.Texture = weld.Texture;
                weld.Mesh.Draw(graphics, cutout);
            }
        }
        finally { cutout.Alpha = alpha; }
    }

    private void RecordOpening(Plane plane, ShipPortal portal, float from, float to)
    {
        if (openings.TryGetValue(portal, out Opening? existing))
        {
            if (existing.Plane == plane)
            {
                openings[portal] = existing with { From = MathF.Min(from, existing.From), To = MathF.Max(to, existing.To) };
                return;
            }
            float centre = plane.Vertical ? portal.Bounds.MidX : (portal.Bounds.Bottom + portal.Bounds.Top) / 2;
            if (MathF.Abs(existing.Plane.Position - centre) <= MathF.Abs(plane.Position - centre)) { return; }
        }
        openings[portal] = new Opening(plane, portal, from, to);
    }

    private static int Tick(float metres) => (int)MathF.Round(metres * 100f);

    private static float RemainingPanel(Opening opening) => (opening.To - opening.From) * (1f - opening.Portal.OpenFraction!());

    private static void AddLadder(SurfaceMesh mesh, ShipTraversal ladder)
    {
        const float width = 0.49f;
        const float railWidth = 0.055f;
        const float rungHeight = 0.047f;
        RoomRect bounds = ladder.Bounds;
        Rectangle source = ladder.Sprite.Source;
        // The stock ladder sprite is a narrow side view. Sample its metal strip
        // for a pair of rails and rungs that are legible from inside the shaft.
        var metal = new RoomSprite(ladder.Sprite.Texture, new Rectangle(
            source.X + source.Width / 3, source.Y + source.Height / 4,
            Math.Max(1, source.Width / 3), Math.Max(1, source.Height / 8)));
        float left = bounds.MidX - width / 2;
        AddStrip(left, bounds.Bottom, railWidth, bounds.Height);
        AddStrip(left + width - railWidth, bounds.Bottom, railWidth, bounds.Height);
        for (float y = bounds.Bottom + 0.16f; y + rungHeight < bounds.Top; y += 0.26f)
        {
            AddStrip(left + railWidth, y, width - 2 * railWidth, rungHeight);
        }

        void AddStrip(float x, float y, float span, float height) =>
            mesh.Add(metal, new(x, y, LadderDepth), new(span, 0, 0), new(0, height, 0), span, height);
    }

    private static bool TouchesPlane(RoomRect gap, Plane plane) => plane.Vertical
        ? plane.Position >= gap.Left - EdgeTolerance && plane.Position <= gap.Right + EdgeTolerance
        : plane.Position >= gap.Bottom - EdgeTolerance && plane.Position <= gap.Top + EdgeTolerance;

    private static Cut Clip(ShipPortal portal, Span span, Plane plane)
    {
        float start = plane.Vertical ? portal.Bounds.Bottom : portal.Bounds.Left;
        float end = plane.Vertical ? portal.Bounds.Top : portal.Bounds.Right;
        return new Cut(portal, MathF.Max(span.From, start), MathF.Min(span.To, end));
    }

    /// <summary>Back: the back and front walls and trim. Wall: end walls on hull edges. Deck: floors and ceilings.</summary>
    /// <summary>
    /// Which way a surface faces, for the damage stencil: hull walls (x planes), hull decks (y planes), back and front
    /// walls (z planes), and a raised landing's flat top and underside (Ledge) and its ends (LedgeEnd), which never hole.
    /// </summary>
    private enum HullFace { Back, Wall, Deck, Ledge, LedgeEnd }
    private readonly record struct Material(Texture2D Texture, Vector3 Tint, bool Soft = false, HullFace Face = HullFace.Back);
    private readonly record struct WeldSeam(Opening Opening, MeshBuffers Mesh, Texture2D Texture);
    private readonly record struct Batch(MeshBuffers Mesh, Material Material, BoundingBox Bounds);

    private bool[] occluder = [];
    private RoomRect[] occluderHoles = [];

    /// <summary>
    /// Ship chunks that can hide what is behind them: every wall and deck chunk (all opaque) except those a wall hole
    /// could cut through (<see cref="HullDamage.HoleReach"/> around each holed section). The same in every camera mode:
    /// the periscope's cutaway view looks at the outer shell, which is drawn, so nothing near the camera is cut away.
    /// Characters, creatures, props, glass and particles never occlude; terrain does outside the hull (see
    /// <see cref="ViewCull.CameraMode"/>). Recomputed only when the holed set changes.
    /// </summary>
    internal IEnumerable<int> Occluders => Enumerable.Range(0, occluder.Length).Where(i => occluder[i]);

    private void UpdateOccluders(IReadOnlyList<RoomRect>? holes)
    {
        RoomRect[] key = holes?.ToArray() ?? [];
        if (occluder.Length == batches.Count && key.SequenceEqual(occluderHoles))
        {
            ViewCull.NoteOccluders(occluder.Count(o => o), occluder.Length);
            return;
        }
        occluderHoles = key;
        float reach = HullDamage.HoleReach, z = HalfDepth + ShellThickness + 0.05f;
        var boxes = key.Select(r => new BoundingBox(new Vector3(r.Left - reach, r.Bottom - reach, -z),
            new Vector3(r.Right + reach, r.Top + reach, z))).ToArray();
        occluder = batches.Select(batch => !boxes.Any(box => box.Intersects(batch.Bounds))).ToArray();
        ViewCull.NoteOccluders(occluder.Count(o => o), occluder.Length);
    }

    /// <summary>Cell size for splitting the static surfaces, in metres: large enough to keep draw calls low.</summary>
    private const float CullCell = 12f;
    private readonly record struct Traversal(MeshBuffers Mesh, Texture2D Texture, Vector2 LightPoint, BoundingBox Bounds);
    private readonly record struct Panel(Opening Opening, MeshBuffers Mesh, Texture2D Texture);
    private readonly record struct DoorButton(PropModels.Piece Piece, Matrix World, ItemSurface Pick);
    /// <summary>An undrawn stretch of a hull edge on the plane x = Position (vertical) or y = Position.</summary>
    internal sealed record HullSeam(bool Vertical, float Position, float From, float To, ShipCell[] Cells);

    private readonly record struct Plane(bool Vertical, int Coordinate)
    {
        internal float Position => Coordinate * 0.01f;
    }
    private sealed record Span(ShipCell Cell, float From, float To);
    private sealed record Cut(ShipPortal Portal, float From, float To);
    private sealed record Opening(Plane Plane, ShipPortal Portal, float From, float To);
}
