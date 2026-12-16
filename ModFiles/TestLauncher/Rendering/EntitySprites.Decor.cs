using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Set dressing and wall-prop layout: the stock decorative structures (wires, cable holders, pipes, support beams,
/// panels, background wall pieces) recorded once and laid on the walls, wall props stacked in front of the props
/// they overlap in 2D, and ammo storage moved to the front wall.
/// </summary>
internal sealed partial class EntitySprites
{
    private ShipLayout? Layout => Ship?.Layout;

    /// <summary>Ammo storage stands on the front wall, facing the loaders on the back wall; so does the surveillance center.</summary>
    private static readonly HashSet<string> FrontWallPieces = new(StringComparer.Ordinal)
    {
        "RailgunShellRack", "CoilgunAmmoShelf",
        // Kept clear of the machines that share its back wall (the oxygen generator on the R-29).
        "SurveillanceCenter",
    };

    private static bool UsesFrontWall(string piece, ModelSources.PropMount mount) =>
        mount == ModelSources.PropMount.FrontWall ||
        mount == ModelSources.PropMount.Auto && FrontWallPieces.Contains(piece);

    /// <summary>Planters (Garden.glb) stand on the front wall, clear of the front-wall props they overlap.</summary>
    private static readonly HashSet<string> PlanterPieces = new(StringComparer.Ordinal)
    {
        "Planter", "GardenPlanterRound", "GardenPlanterTrough", "GardenPlanterHanging", "LargePlanter",
    };

    /// <summary>
    /// Decor also copied onto the front wall: generic infrastructure (and the wear decals, see ShipLayout.IsWearDecal).
    /// Signs, labels, posters and loose objects (boxes, cranes) stay on the back wall, so text never reads mirrored and
    /// nothing obvious is duplicated.
    /// </summary>
    private static readonly string[] FrontDecorPrefixes =
        ["decowire", "cableholder", "vent", "opdeco_supportbeam", "decocolumn", "decopanel", "bgpanels", "pipes"];

    /// <summary>The wall tint the room walls use, so the decor matches them under the same light.</summary>
    private static readonly Vector3 DecorTint = new(0.86f, 0.82f, 0.75f);

    private readonly record struct DecorLayer(SpriteQuad Quad, float Lift, bool Front, bool Window, bool WallArtwork, object Entity);
    private readonly record struct StructureFurniture(PropModels.Piece Piece, Vector2 Position, Matrix World, object Entity);
    private readonly record struct ChairPlacement(object Entity, Vector2 Centre, RoomRect Bounds, float Depth);
    private readonly record struct FurnitureTop(object Owner, float X, float HalfWidth, float Y, float Z, bool Pedestal);

    private readonly List<DecorLayer> decor = [];
    private readonly List<FurnitureTop> furnitureTops = [];
    private float[] decorDepths = [];
    private readonly List<StructureFurniture> structureFurniture = [];
    private readonly HashSet<object> centredChairs = new(ReferenceEqualityComparer.Instance);
    private ShipLayout? decorLayout;
    private int decorStructures;
    private Action<object, SpriteBatch, bool>? drawStructure;

    private readonly Dictionary<object, float> wallLift = new(ReferenceEqualityComparer.Instance);
    /// <summary>The back-wall props in placement order (back to front), with their lift; see <see cref="LiftOver"/>.</summary>
    private readonly List<(PropModels.Piece Piece, Matrix World, Matrix Inverse, Vector2 Min, Vector2 Max, float Depth, float Lift, bool Support)> backWallProps = [];
    private ShipLayout? liftLayout;
    private int liftedProps;
    private int liftedDecor;

    private static float CentredPropDepth(PropModels.Piece piece, float scale) =>
        -(piece.Min.Z + piece.Max.Z) * scale / 2;

    private Matrix PlaceChair(object item, PropModels.Piece piece, Matrix world, float scale) =>
        centredChairs.Contains(item)
            ? world * Matrix.CreateTranslation(0f, 0f, CentredPropDepth(piece, scale))
            : PlaceFurniture(piece, world, scale, frontWall: false);

    private static Matrix PlaceFurniture(PropModels.Piece piece, Matrix world, float scale, bool frontWall)
    {
        const float wallGap = 0.006f;
        if (frontWall)
        {
            // Reverse depth so the front faces the room, keeping the authored X/Y footprint and overlays.
            world = Matrix.CreateScale(1f, 1f, -1f) * world;
            return world * Matrix.CreateTranslation(0f, 0f, ShipInterior.HalfDepth + piece.Min.Z * scale - wallGap);
        }
        float depth = -ShipInterior.HalfDepth - piece.Min.Z * scale + wallGap;
        return world * Matrix.CreateTranslation(0f, 0f, depth);
    }

    /// <summary>
    /// Records every bodiless structure of the ship once (both stock passes, so low-depth caps are included), clips
    /// each tile to the hulls it lies in, and orders the layers like vanilla: higher sprite depth nearer the wall.
    /// </summary>
    private void BuildDecor(Func<Vector2, Vector2> local, object submarine)
    {
        decor.Clear();
        liftedDecor = 0;
        decorDepths = [];
        structureFurniture.Clear();
        centredChairs.Clear();
        furnitureTops.Clear();
        decorStructures = 0;
        decorLayout = Layout;
        if (Layout is not { } layout || recorder is null) { return; }
        Type Get(string name) => gameAssembly.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type structure = Get("Structure"), map = Get("MapEntity");
        if (drawStructure is null)
        {
            MethodInfo draw = AccessTools.DeclaredMethod(structure, "Draw", [typeof(SpriteBatch), typeof(bool), typeof(bool)])
                ?? throw new MissingMethodException(structure.FullName, "Draw(SpriteBatch, bool, bool)");
            var instance = Expression.Parameter(typeof(object), "structure");
            var target = Expression.Parameter(typeof(SpriteBatch), "batch");
            var back = Expression.Parameter(typeof(bool), "back");
            drawStructure = Expression.Lambda<Action<object, SpriteBatch, bool>>(Expression.Call(
                Expression.Convert(instance, structure), draw, target, Expression.Constant(false), back), instance, target, back).Compile();
        }
        Func<object?, bool> hasBody = Bind<bool>(structure, "HasBody");
        Func<object?, object?> structureSprite = Bind<object?>(structure, "Sprite");
        Func<object?, object?> prefab = Bind<object?>(map, "Prefab");
        PropertyInfo? platform = null;
        var hulls = layout.Origins.Keys.ToDictionary(sub => sub, layout.Walls.VisibleRegions, ReferenceEqualityComparer.Instance);

        var chairs = new List<(object Owner, ChairPlacement Placement)>();
        foreach (object item in items(null))
        {
            if (owner(item) is not { } sub || !hulls.ContainsKey(sub) || entityRemoved(item) ||
                itemHidden(item) || !itemVisible(item) || parentInventory(item) is not null ||
                PieceName(item) is not { } name || !IsSittableChair(name) ||
                (itemBody(item) is not null && itemBodyType(item) != staticBodyType))
            {
                continue;
            }
            Vector2 centre = local(entityDraw(item));
            if (IsBackgroundFurniture(item, centre)) { continue; }
            chairs.Add((sub, new ChairPlacement(item, centre, ItemSpriteBounds(item, centre), itemDepth(item))));
        }
        var chairsByOwner = chairs.ToLookup(chair => chair.Owner, chair => chair.Placement, ReferenceEqualityComparer.Instance);

        // Signs and labels a designer placed over a cabinet or box stand on that prop's front, not hidden behind it.
        if (!ReferenceEquals(liftLayout, Layout)) { BuildWallLift(submarine, local); }
        var layers = new List<(SpriteQuad Quad, float Depth, int Structure, bool Front, bool Window, bool WallArtwork, object Entity, float PropLift)>();
        int index = 0;
        foreach (object entity in (IEnumerable)AccessTools.Field(map, "MapEntityList").GetValue(null)!)
        {
            if (!structure.IsInstanceOfType(entity) || entityRemoved(entity) || owner(entity) is not { } sub ||
                !hulls.TryGetValue(sub, out RoomRect[]? rooms) ||
                hasBody(entity) || prefab(entity) is not { } entry)
            {
                continue;
            }
            platform ??= AccessTools.Property(entry.GetType(), "Platform");
            if (platform?.GetValue(entry) is true) { continue; }
            string id = prefabId(entry).ToString() ?? "";
            if (id.StartsWith("stairs", StringComparison.OrdinalIgnoreCase)) { continue; }
            WallLayer? wallLayer = layout.Walls.Layer(entity);
            bool window = wallLayer?.IsGlass == true;
            bool backing = wallLayer?.Kind == WallLayerKind.Panel;
            // Wear decals (cracks, rust, wreck growth, scum) carry the wall's damage onto the front wall as well.
            bool front = !window && (backing || (ShipLayout.IsWearDecal(id) && ShipLayout.CanWear(sub)) ||
                FrontDecorPrefixes.Any(prefix => id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));

            if (RecordStructure(entity, id) is not { } draws) { continue; }
            if (Props?.Get(FurniturePrefix + id) is { } furniture && structureSprite(entity) is { } sprite &&
                CacheStructureFurniture(furniture, sprite, draws, local, rooms, sub, id, chairsByOwner[sub], entity))
            {
                continue;
            }
            bool added = false;
            foreach (RecordedDraw draw in draws)
            {
                Vector2 at = local(new Vector2(draw.Position.X, -draw.Position.Y));
                var tint = new Color(new Vector4(draw.Color.ToVector3() * DecorTint, draw.Color.A / 255f));
                var quad = new SpriteQuad(new RoomSprite(draw.Texture, draw.Source), draw.Origin, draw.Scale / displayUnits,
                    new Vector3(at, 0f), Vector3.UnitX, -draw.Rotation, draw.Effects, tint);
                bool inside = false;
                foreach (SpriteQuad piece in ClipToHulls(quad, rooms))
                {
                    float propLift = front || window || backing ? 0f : LiftOver(piece, draw.Depth);
                    if (propLift > 0f) { liftedDecor++; }
                    layers.Add((piece, draw.Depth, index, front, window, wallLayer is not null, entity, propLift));
                    added = inside = true;
                }
                // Scaffolding, trusses and other dressing that lies wholly outside the rooms (beacon masts, outpost
                // supports, wreck debris) stays whole on the hull's back plane, where vanilla draws it behind the hull.
                if (!inside && !window && OutsideHulls(quad, rooms))
                {
                    layers.Add((quad, draw.Depth, index, false, false, false, entity, 0f));
                    added = true;
                }
            }
            if (added) { decorStructures++; }
            index++;
        }

        // Vanilla draws higher depths first (further back). One small step per structure layer keeps
        // overlapping layers apart in the depth buffer; tiles of one layer share a plane and never overlap.
        var ordered = layers.GroupBy(layer => (layer.Structure, layer.Depth))
            .OrderByDescending(group => group.Key.Depth).ThenBy(group => group.Key.Structure).ToArray();
        decorDepths = ordered.Select(group => group.Key.Depth).ToArray();
        for (int rank = 0; rank < ordered.Length; rank++)
        {
            float lift = DecorLift(rank);
            foreach (var layer in ordered[rank])
            {
                decor.Add(new DecorLayer(layer.Quad, lift + layer.PropLift, false, layer.Window, layer.WallArtwork, layer.Entity));
                if (layer.Front) { decor.Add(new DecorLayer(layer.Quad, lift, true, false, layer.WallArtwork, layer.Entity)); }
            }
        }
        TestLog.Write($"Wall decor: {decorStructures} structures as {decor.Count} layers; {liftedDecor} pieces stand in front of props behind them.");
    }

    private List<RecordedDraw>? RecordStructure(object entity, string identifier)
    {
        if (recorder is null || drawStructure is null) { return null; }
        List<RecordedDraw> draws = SpriteRecorder.Draws;
        draws.Clear();
        SpriteRecorder.Target = recorder;
        try
        {
            drawStructure(entity, recorder, true);
            drawStructure(entity, recorder, false);
            return draws;
        }
        catch (Exception error)
        {
            TestLog.Write($"Recording structure {identifier} failed. {error.GetBaseException().Message}");
            return null;
        }
        finally
        {
            SpriteRecorder.Target = null;
        }
    }

    private void AuditStockStructures(TextureAudit audit, object submarine)
    {
        int unsupported = SpriteRecorder.Unsupported;
        Type map = gameAssembly.GetType("Barotrauma.MapEntity", throwOnError: true)!;
        Type structure = gameAssembly.GetType("Barotrauma.Structure", throwOnError: true)!;
        Func<object?, object?> prefab = Bind<object?>(map, "Prefab");
        foreach (object entity in (IEnumerable)AccessTools.Field(map, "MapEntityList").GetValue(null)!)
        {
            if (!structure.IsInstanceOfType(entity) || entityRemoved(entity) || !InScene(owner(entity), submarine) ||
                prefab(entity) is not { } entry ||
                RecordStructure(entity, prefabId(entry).ToString() ?? structure.Name) is not { } draws) { continue; }
            foreach (RecordedDraw draw in draws) { audit.Stock(entity, draw); }
        }
        audit.UnsupportedStockDraws += SpriteRecorder.Unsupported - unsupported;
    }

    private static float DecorLift(float rank) => 0.003f + rank * 0.00005f;

    private float WallDecorLift(float depth)
    {
        int index = Array.FindIndex(decorDepths, value => value < depth);
        return DecorLift(index >= 0 ? index - 0.5f : decorDepths.Length);
    }

    /// <summary>Margin around a static item's stock rectangle for what it may draw past it (door buttons, shelf contents, tops).</summary>
    private const float StaticItemMargin = 2.5f;

    /// <summary>
    /// A conservative box for everything a static item can draw: its stock rectangle grown by
    /// <see cref="StaticItemMargin"/>, through the room depth (props stand on the back wall, the front wall or in
    /// between). It stops just inside the outer shell, so from outside the hull hides it (occlusion queries).
    /// </summary>
    private BoundingBox StaticItemBounds(object item, Vector2 position)
    {
        RoomRect r = ItemSpriteBounds(item, position);
        float m = StaticItemMargin, z = ShipInterior.HalfDepth + ShipInterior.ShellThickness * 0.5f;
        return new BoundingBox(new Vector3(r.Left - m, r.Bottom - m, -z), new Vector3(r.Left + r.Width + m, r.Top + m, z));
    }

    /// <summary>Occlusion key for static items: one query per 4 m cell of the ship.</summary>
    private readonly record struct StaticCellKey(int X, int Y);
    private static object StaticCell(Vector2 loc) => new StaticCellKey((int)MathF.Floor(loc.X / 4f), (int)MathF.Floor(loc.Y / 4f));

    private bool IsWire(object item) => itemPrefab(item) is { } prefab &&
        prefabId(prefab).ToString()?.EndsWith("wire", StringComparison.OrdinalIgnoreCase) == true;

    private RoomRect ItemSpriteBounds(object item, Vector2 position)
    {
        Rectangle rect = itemRect(item);
        float width = rect.Width / displayUnits, height = rect.Height / displayUnits;
        return new RoomRect(position.X - width / 2f, position.Y + height / 2f, width, height);
    }

    private bool IsBackgroundFurniture(object item, Vector2 position)
    {
        if (Layout is not { } layout || owner(item) is not { } sub) { return false; }
        bool spriteBehindOverlay = PropConfig(item)?.SpriteBehindOverlay == true;
        if (!spriteBehindOverlay && !itemNonInteractable(item)) { return false; }
        WallLayer? pane = layout.Walls.FurnitureOverlay(sub, ItemSpriteBounds(item, position), itemDepth(item), glassOnly: !spriteBehindOverlay);
        if (spriteBehindOverlay) { return pane is not null; }
        return pane?.Kind == WallLayerKind.InteriorGlass ||
            (pane is not null && PieceName(item) is { } piece && IsFurniture(piece));
    }

    private bool CacheStructureFurniture(PropModels.Piece piece, object sprite, List<RecordedDraw> draws,
        Func<Vector2, Vector2> local, RoomRect[] hulls, object sub, string identifier, IEnumerable<ChairPlacement> chairs, object entity)
    {
        if (draws.Count == 0 || spriteTexture(sprite) is not { } texture) { return false; }
        Rectangle source = sourceRect(sprite);
        RecordedDraw first = draws[0];
        if (!ReferenceEquals(first.Texture, texture) || !source.Contains(first.Source)) { return false; }

        // Structure.Draw sends one or more cropped tiles. Reassemble their bounds along the stock rotation
        // before fitting the model, so resized and flipped structures keep their authored position.
        Matrix rotation = Matrix.CreateRotationZ(-first.Rotation);
        Matrix unrotate = Matrix.Transpose(rotation);
        Vector2 minimum = new(float.PositiveInfinity), maximum = new(float.NegativeInfinity);
        bool inHull = false;
        foreach (RecordedDraw draw in draws)
        {
            if (!ReferenceEquals(draw.Texture, texture) || !source.Contains(draw.Source)) { continue; }
            Vector2 position = local(new Vector2(draw.Position.X, -draw.Position.Y));
            var quad = new SpriteQuad(new RoomSprite(draw.Texture, draw.Source), draw.Origin, draw.Scale / displayUnits,
                new Vector3(position, 0f), Vector3.UnitX, -draw.Rotation, draw.Effects, draw.Color);
            RaySurface surface = quad.Surface();
            Vector2 bottomLeft = Vector2.Transform(new Vector2(surface.Start.X, surface.Start.Y), unrotate);
            Vector3 end = surface.Start + surface.Across + surface.Up;
            Vector2 topRight = Vector2.Transform(new Vector2(end.X, end.Y), unrotate);
            minimum = Vector2.Min(minimum, bottomLeft);
            maximum = Vector2.Max(maximum, topRight);
            inHull |= ClipToHulls(quad, hulls).Any();
        }
        Vector2 size = maximum - minimum;
        if (!inHull || size.X <= 0f || size.Y <= 0f) { return false; }

        Vector2 centre = Vector2.Transform((minimum + maximum) / 2, rotation);
        Vector2 half = size / 2f;
        Vector2 extent = new(MathF.Abs(rotation.M11) * half.X + MathF.Abs(rotation.M21) * half.Y,
            MathF.Abs(rotation.M12) * half.X + MathF.Abs(rotation.M22) * half.Y);
        var bounds = new RoomRect(centre.X - extent.X, centre.Y + extent.Y, extent.X * 2f, extent.Y * 2f);
        // Keep furniture behind panes or foreground scenery in the same stack of wall sprites.
        if (Layout?.Walls.FurnitureOverlay(sub, bounds, first.Depth, glassOnly: false) is not null) { return false; }

        Vector2 fit = size * (displayUnits / 0.5f) / source.Size.ToVector2();
        SpriteEffects flip = first.Effects;
        if ((flip & SpriteEffects.FlipHorizontally) != 0) { fit.X = -fit.X; }
        if ((flip & SpriteEffects.FlipVertically) != 0) { fit.Y = -fit.Y; }
        float depthScale = first.Scale.X / 0.5f;
        Matrix world = Matrix.CreateScale(fit.X, fit.Y, depthScale) * rotation *
            Matrix.CreateTranslation(centre.X, centre.Y, 0f);
        bool table = identifier.Contains("table", StringComparison.OrdinalIgnoreCase);
        bool desk = identifier.Contains("desk", StringComparison.OrdinalIgnoreCase);
        bool besideChair = false;
        if (table || desk)
        {
            foreach (ChairPlacement chair in chairs)
            {
                if (chair.Bounds.Right < bounds.Left - 0.75f || chair.Bounds.Left > bounds.Right + 0.75f ||
                    MathF.Abs(chair.Bounds.Bottom - bounds.Bottom) > 0.45f ||
                    !Array.Exists(hulls, hull => InRoom(hull, centre) && InRoom(hull, chair.Centre))) { continue; }
                besideChair = true;
                if (bounds.Width >= 2f * bounds.Height && chair.Depth < first.Depth &&
                    ShipWallMap.Intersect(bounds, chair.Bounds) is { } overlap &&
                    overlap.Width >= 0.2f * chair.Bounds.Width && overlap.Height >= 0.2f * chair.Bounds.Height)
                {
                    centredChairs.Add(chair.Entity);
                }
            }
        }
        world = PlaceFurniture(piece, world, depthScale, frontWall: !besideChair);
        structureFurniture.Add(new StructureFurniture(piece, centre, world, entity));
        bool pedestal = string.Equals(identifier, "opdeco_cashier_desk", StringComparison.OrdinalIgnoreCase);
        if (pedestal || table)
        {
            Vector3 top = Vector3.Transform(new Vector3((piece.Min.X + piece.Max.X) / 2, piece.Max.Y,
                (piece.Min.Z + piece.Max.Z) / 2), world);
            float halfWidth = MathF.Abs(world.M11) * (piece.Max.X - piece.Min.X) / 2;
            furnitureTops.Add(new FurnitureTop(sub, top.X, halfWidth, top.Y, top.Z, pedestal));
        }
        return true;
    }

    private static bool InRoom(RoomRect room, Vector2 position) =>
        position.X > room.Left && position.X < room.Right && position.Y > room.Bottom && position.Y < room.Top;

    private bool AddFurnitureTopSprites(object item, Vector3 camera, Func<Vector2, Vector2> local, bool statue)
    {
        if (owner(item) is not { } sub || Record(item) is not { } draws) { return false; }
        bool added = false;
        foreach (RecordedDraw draw in draws)
        {
            if (draw.Color.A == 0) { continue; }
            Vector2 at = local(new Vector2(draw.Position.X, -draw.Position.Y));
            Vector3 right = statue ? -Vector3.UnitX : Vector3.UnitX;
            float rotation = statue ? draw.Rotation : -draw.Rotation;
            var quad = new SpriteQuad(new RoomSprite(draw.Texture, draw.Source), draw.Origin, draw.Scale / displayUnits,
                new Vector3(at, 0f), right, rotation, draw.Effects, draw.Color);
            RaySurface surface = quad.Surface();
            float bottom = MathF.Min(surface.Start.Y, surface.Start.Y + surface.Across.Y);
            FurnitureTop? nearest = null;
            float distance = 0.2f;
            foreach (FurnitureTop candidate in furnitureTops)
            {
                float height = MathF.Abs(bottom - candidate.Y);
                if (candidate.Pedestal != statue || !ReferenceEquals(candidate.Owner, sub) ||
                    MathF.Abs(at.X - candidate.X) > candidate.HalfWidth + 0.02f ||
                    height > distance) { continue; }
                nearest = candidate;
                distance = height;
            }
            if (nearest is not { } table) { continue; }
            Vector3 pivot = new(at.X, at.Y + table.Y - bottom + 0.003f, table.Z);
            batch.Add(quad with { Pivot = pivot, Right = statue ? right : FaceCamera(camera, pivot).Right });
            added = true;
        }
        return added;
    }

    private static bool OutsideHulls(SpriteQuad quad, RoomRect[] hulls)
    {
        RaySurface surface = quad.Surface();
        Vector3 centre = surface.Start + (surface.Across + surface.Up) / 2;
        return !Array.Exists(hulls, hull => centre.X > hull.Left && centre.X < hull.Right && centre.Y > hull.Bottom && centre.Y < hull.Top);
    }

    /// <summary>
    /// The parts of an unrotated tile inside each hull, with the source rectangle cropped to match, so decor never
    /// floats in the wall slabs between rooms. A rotated tile is kept whole when its centre is in a hull.
    /// </summary>
    private static IEnumerable<SpriteQuad> ClipToHulls(SpriteQuad quad, RoomRect[] hulls)
    {
        RaySurface surface = quad.Surface();
        if (MathF.Abs(quad.Rotation) > 0.001f)
        {
            Vector3 centre = surface.Start + (surface.Across + surface.Up) / 2;
            if (Array.Exists(hulls, hull => centre.X > hull.Left && centre.X < hull.Right && centre.Y > hull.Bottom && centre.Y < hull.Top))
            {
                yield return quad;
            }
            yield break;
        }
        float x0 = surface.Start.X, y0 = surface.Start.Y, width = surface.Across.X, height = surface.Up.Y;
        if (width <= 0f || height <= 0f) { yield break; }
        Rectangle source = quad.Sprite.Source;
        bool flipX = (quad.Flip & SpriteEffects.FlipHorizontally) != 0, flipY = (quad.Flip & SpriteEffects.FlipVertically) != 0;
        foreach (RoomRect hull in hulls)
        {
            float left = MathF.Max(x0, hull.Left), right = MathF.Min(x0 + width, hull.Right);
            float bottom = MathF.Max(y0, hull.Bottom), top = MathF.Min(y0 + height, hull.Top);
            if (right - left < 0.002f || top - bottom < 0.002f) { continue; }
            if (left <= x0 + 0.0005f && right >= x0 + width - 0.0005f && bottom <= y0 + 0.0005f && top >= y0 + height - 0.0005f)
            {
                yield return quad;
                continue;
            }
            // Fractions of the quad kept, measured from its left and bottom edges.
            float u0 = (left - x0) / width, u1 = (right - x0) / width;
            float v0 = (bottom - y0) / height, v1 = (top - y0) / height;
            // Texture columns run left to right unless flipped; texture rows run top to bottom (quad bottom = source bottom).
            (float su0, float su1) = flipX ? (1f - u1, 1f - u0) : (u0, u1);
            (float sv0, float sv1) = flipY ? (v0, v1) : (1f - v1, 1f - v0);
            int sx0 = source.X + (int)MathF.Round(su0 * source.Width), sx1 = source.X + (int)MathF.Round(su1 * source.Width);
            int sy0 = source.Y + (int)MathF.Round(sv0 * source.Height), sy1 = source.Y + (int)MathF.Round(sv1 * source.Height);
            if (sx1 <= sx0 || sy1 <= sy0) { continue; }
            var cropped = new Rectangle(sx0, sy0, sx1 - sx0, sy1 - sy0);
            yield return quad with
            {
                Sprite = new RoomSprite(quad.Sprite.Texture, cropped),
                Origin = new Vector2(0f, cropped.Height),
                Scale = new Vector2((right - left) / cropped.Width, (top - bottom) / cropped.Height),
                Pivot = new Vector3(left, bottom, 0f),
                Rotation = 0f,
            };
        }
    }

    /// <summary>Queues the decor near the camera on the back wall (and the infrastructure copy on the front wall).</summary>
    private void AddDecor(Func<Vector2, bool> nearby)
    {
        PropModels? propModels = Props;
        var lighting = batch.Lighting;
        bool lit = lighting?.Active == true;
        TextureAudit? audit = TextureAudit.Drawing3D;
        foreach (StructureFurniture furniture in structureFurniture)
        {
            if (propModels is null || !nearby(furniture.Position)) { continue; }
            Vector3 light = lit ? lighting!.Sample(furniture.Position) : Vector3.One;
            propModels.Add(furniture.Piece, furniture.World, light, lit, Vector3.Zero, lighting);
            audit?.Mark(furniture.Entity, $"model {furniture.Piece.Mesh.Name} at {furniture.World.Translation}");
            modelledProps++;
        }
        float wall = ShipInterior.HalfDepth;
        foreach (DecorLayer layer in decor)
        {
            Vector3 pivot = layer.Quad.Pivot;
            if (!layer.WallArtwork && !nearby(new Vector2(pivot.X, pivot.Y))) { continue; }
            float z = layer.Front ? wall - layer.Lift : -wall + layer.Lift;
            if (audit is not null) { audit.Entity = layer.Entity; }
            props.Add(layer.Quad with { Pivot = new Vector3(pivot.X, pivot.Y, z) }, translucent: layer.Window);
        }
        if (audit is not null) { audit.Entity = null; }
    }

    /// <summary>
    /// How far a back-wall prop stands off the wall: in front of every back-wall prop it overlaps that vanilla draws
    /// behind it (a higher sprite depth), on that prop's surface where they overlap. A periscope hanging over the
    /// edge of a loader in 2D hangs in front of the loader instead of sinking into it. Computed once per ship.
    /// </summary>
    private float WallLift(object item, object submarine, Func<Vector2, Vector2> local)
    {
        if (!ReferenceEquals(liftLayout, Layout) || !wallLift.ContainsKey(item)) { BuildWallLift(submarine, local); }
        return wallLift.GetValueOrDefault(item);
    }

    /// <summary>The stock vents and their wrecked variants, whatever prop piece a mod maps them to.</summary>
    private bool IsVentItem(object item)
    {
        if (itemPrefab(item) is not { } prefab || prefabId(prefab).ToString() is not { } id) { return false; }
        if (id.EndsWith(WreckedSuffix, StringComparison.OrdinalIgnoreCase)) { id = id[..^WreckedSuffix.Length]; }
        return id.ToLowerInvariant() is "vent" or "loosevent" or "intakevent";
    }

    private void BuildWallLift(object submarine, Func<Vector2, Vector2> local)
    {
        wallLift.Clear();
        backWallProps.Clear();
        planterClearance.Clear();
        liftedProps = 0;
        liftLayout = Layout;
        if (Props is null) { return; }
        var entries = new List<(object Item, PropModels.Piece Piece, Matrix World, Vector2 Min, Vector2 Max, float Depth, bool Support)>();
        foreach (object item in items(null))
        {
            if (entityRemoved(item) || !InScene(owner(item), submarine) || parentInventory(item) is not null) { continue; }
            if (itemBody(item) is not null && itemBodyType(item) != staticBodyType) { continue; }
            if (WallPiece(item) is not (string name, PropModels.Piece piece)) { continue; }
            Matrix world = PropWorld(item, piece, local(entityDraw(item)), 0f, front: false);
            Vector2 min = new(float.MaxValue), max = new(float.MinValue);
            foreach (Vector3 corner in new[] { new Vector3(piece.Min.X, piece.Min.Y, 0f), new Vector3(piece.Max.X, piece.Min.Y, 0f),
                new Vector3(piece.Min.X, piece.Max.Y, 0f), new Vector3(piece.Max.X, piece.Max.Y, 0f) })
            {
                Vector3 at = Vector3.Transform(corner, world);
                min = Vector2.Min(min, new Vector2(at.X, at.Y));
                max = Vector2.Max(max, new Vector2(at.X, at.Y));
            }
            // Vents are thin wall grilles: props overlapping one stay on the wall and may clip it. Matched by item as
            // well as stock piece, since a mod's vent model has its own piece name; otherwise a ship vent placed over a
            // loose vent is lifted in front of it and takes its pick (a vent can never be focused).
            entries.Add((item, piece, world, min, max, itemDepth(item), name is not ("Vent" or "IntakeVent") && !IsVentItem(item)));
        }
        // Back to front, so a prop's own lift is known before anything in front of it reads its surface.
        entries.Sort((a, b) => b.Depth.CompareTo(a.Depth));
        foreach (var entry in entries)
        {
            // Overlapping bunks share the wall plane, including layouts with vertically stacked bunks.
            float lift = IsBunk(entry.Piece.Mesh.Name) ? 0f : LiftOver(entry.Min, entry.Max, entry.Depth);
            if (lift > 0f) { liftedProps++; }
            wallLift[entry.Item] = lift;
            backWallProps.Add((entry.Piece, entry.World, Matrix.Invert(entry.World), entry.Min, entry.Max, entry.Depth, lift, entry.Support));
        }
    }

    /// <summary>
    /// How far off the back wall something covering <paramref name="min"/>–<paramref name="max"/> (ship-local metres)
    /// at sprite depth <paramref name="depth"/> must stand to be in front of the back-wall props vanilla draws behind
    /// it (a higher sprite depth): their front surface where they overlap, plus 1 cm. 0 when it overlaps none.
    /// </summary>
    private float LiftOver(SpriteQuad quad, float depth, bool anyProp = false)
    {
        RaySurface s = quad.Surface();
        Vector3 a = s.Start, b = s.Start + s.Across, c = s.Start + s.Up, d = s.Start + s.Across + s.Up;
        var min = new Vector2(MathF.Min(MathF.Min(a.X, b.X), MathF.Min(c.X, d.X)), MathF.Min(MathF.Min(a.Y, b.Y), MathF.Min(c.Y, d.Y)));
        var max = new Vector2(MathF.Max(MathF.Max(a.X, b.X), MathF.Max(c.X, d.X)), MathF.Max(MathF.Max(a.Y, b.Y), MathF.Max(c.Y, d.Y)));
        return LiftOver(min, max, depth, anyProp);
    }

    /// <param name="anyProp">Also in front of vents (which props normally stay flat over), for hidden items' picks.</param>
    private float LiftOver(Vector2 min, Vector2 max, float depth, bool anyProp = false)
    {
        if (Props is not { } props) { return 0f; }
        float lift = 0f;
        Vector2 size = max - min;
        foreach (var behind in backWallProps)
        {
            if (!behind.Support && !anyProp || behind.Depth <= depth + 0.0001f) { continue; }
            Vector2 low = Vector2.Max(min, behind.Min), high = Vector2.Min(max, behind.Max);
            // Grazing contact (a label just touching a loader's top) leaves the prop on the wall.
            if (high.X - low.X < 0.2f * size.X || high.Y - low.Y < 0.2f * size.Y) { continue; }
            for (int i = 0; i < 5; i++)
            {
                for (int j = 0; j < 5; j++)
                {
                    var point = new Vector3(low.X + (high.X - low.X) * (i + 0.5f) / 5f, low.Y + (high.Y - low.Y) * (j + 0.5f) / 5f, 0f);
                    Vector3 model = Vector3.Transform(point, behind.Inverse);
                    if (props.FrontAt(behind.Piece, new Vector2(model.X, model.Y)) is not float front) { continue; }
                    float z = Vector3.Transform(new Vector3(model.X, model.Y, front), behind.World).Z + behind.Lift;
                    lift = MathF.Max(lift, z + 0.01f);
                }
            }
        }
        return lift;
    }

    private readonly Dictionary<object, (Vector2 At, ShipLayout? Layout, float Clearance)> planterClearance =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// How far a planter stands off the front wall: in front of every front-wall model its outline overlaps (ammo
    /// racks, front-wall tables and desks, and planters vanilla draws behind it or that come earlier at the same
    /// depth), by that model's depth (and its own clearance) plus 1 cm.
    /// Kept per planter until it moves (a smallplanter can be detached and fixed elsewhere) or the ship changes.
    /// </summary>
    private float PlanterClearance(object item, PropModels.Piece piece, Vector2 loc, float size)
    {
        if (planterClearance.TryGetValue(item, out var cached) && cached.At == loc && ReferenceEquals(cached.Layout, Layout))
        {
            return cached.Clearance;
        }
        (Vector2 Min, Vector2 Max) Outline(object other, PropModels.Piece p, Vector2 at, float scale)
        {
            bool flip = (itemEffects(other) & SpriteEffects.FlipHorizontally) != 0;
            float x0 = flip ? -p.Max.X : p.Min.X, x1 = flip ? -p.Min.X : p.Max.X;
            return (at + new Vector2(x0, p.Min.Y) * scale, at + new Vector2(x1, p.Max.Y) * scale);
        }
        var (min, max) = Outline(item, piece, loc, size);
        Vector2 extent = max - min;
        object? sub = owner(item);
        float depth = itemDepth(item), clearance = 0f;
        Vector2 origin = sub is null ? Vector2.Zero : subDraw(sub) + subHidden(sub);
        bool before = true;     // planters at the same sprite depth: the one earlier in the item list stays behind
        foreach (object other in items(null))
        {
            if (ReferenceEquals(other, item)) { before = false; continue; }
            if (!ReferenceEquals(owner(other), sub) || entityRemoved(other) ||
                parentInventory(other) is not null || (itemBody(other) is not null && itemBodyType(other) != staticBodyType) ||
                ResolveProp(other) is not (string name, PropModels.Piece model))
            {
                continue;
            }
            ModelSources.PropEntry? placement = PropConfig(other);
            ModelSources.PropMount mount = placement?.Mount ?? ModelSources.PropMount.Auto;
            bool overlappingPlanter = mount == ModelSources.PropMount.Auto && PlanterPieces.Contains(name) &&
                (itemDepth(other) > depth + 0.0001f || (before && MathF.Abs(itemDepth(other) - depth) <= 0.0001f));
            bool frontProp = UsesFrontWall(name, mount) ||
                (mount == ModelSources.PropMount.Auto && IsFurniture(name) && !IsSittableChair(name) &&
                    !string.Equals(name, FurniturePrefix + "op_cafeteriatable", StringComparison.OrdinalIgnoreCase)) ||
                overlappingPlanter;
            if (!frontProp) { continue; }
            float scale = itemScale(other) / 0.5f;
            var (otherMin, otherMax) = Outline(other, model, (entityDraw(other) - origin) / displayUnits, scale);
            Vector2 low = Vector2.Max(min, otherMin), high = Vector2.Min(max, otherMax);
            // Grazing contact leaves the pot at the wall, as on the back wall.
            if (high.X - low.X < 0.2f * extent.X || high.Y - low.Y < 0.2f * extent.Y) { continue; }
            float otherDepth = (model.Max.Z - model.Min.Z) * scale - (placement?.ZOffset ?? 0f);
            if (overlappingPlanter) { otherDepth += PlanterClearance(other, model, (entityDraw(other) - origin) / displayUnits, scale); }
            clearance = MathF.Max(clearance, otherDepth + 0.01f);
        }
        planterClearance[item] = (loc, Layout, clearance);
        return clearance;
    }

    /// <summary>The item's prop piece when it stands on the back wall (not hull-mounted, centred, docking or front-wall).</summary>
    private (string Name, PropModels.Piece Piece)? WallPiece(object item)
    {
        if (ResolveProp(item) is not (string name, PropModels.Piece piece)) { return null; }
        ModelSources.PropMount mount = PropConfig(item)?.Mount ?? ModelSources.PropMount.Auto;
        if (mount != ModelSources.PropMount.Auto)
        {
            return mount == ModelSources.PropMount.BackWall ? (name, piece) : null;
        }
        if (name.StartsWith("Docking", StringComparison.Ordinal) || CentredPieces.Contains(name) || CeilingPieces.Contains(name) ||
            IsFurniture(name) || HullPieces.Contains(name) ||
            FrontWallPieces.Contains(name) || PlanterPieces.Contains(name))
        {
            return null;
        }
        return (name, piece);
    }

    /// <summary>
    /// A wall prop's transform: scaled and flipped like the item, turned by its rotation, with its back on the wall
    /// plane at <paramref name="z"/>. A front-wall prop is turned half a turn about the vertical, so it faces the room
    /// from the other side and reads the same way round.
    /// </summary>
    private Matrix PropWorld(object item, PropModels.Piece piece, Vector2 loc, float z, bool front)
    {
        float size = itemScale(item) / 0.5f;
        SpriteEffects effects = itemEffects(item);
        bool flip = (effects & SpriteEffects.FlipHorizontally) != 0;
        bool flipY = UsesProjectedPlacement(piece) && (effects & SpriteEffects.FlipVertically) != 0;
        Matrix world = Matrix.CreateScale(flip ? -size : size, flipY ? -size : size, size) * Matrix.CreateRotationZ(-itemRotation(item));
        if (front) { world *= Matrix.CreateRotationY(MathHelper.Pi); }
        return world * Matrix.CreateTranslation(loc.X, loc.Y, z);
    }
}
