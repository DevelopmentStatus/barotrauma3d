using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

internal sealed record ShipCell(ushort Id, string Name, RoomRect Bounds, RoomSprite Wall, object Entity)
{
    internal object? Owner { get; init; }

    /// <summary>
    /// The soft grime stamps (vanilla's rusted-wall decals) scattered over the room's floor, ceiling, side walls and
    /// front wall. Set only on rooms of wrecks and beacons (ShipLayout.CanWear) whose back wall is worn: a wear decal (cracked wall, rust, wreck growth, monster
    /// scum) overlaps the room or its backing plate is a wrecked panel; empty on clean rooms.
    /// </summary>
    internal GrimeDecal[] Grime { get; init; } = [];

    /// <summary>True when <see cref="Wall"/> is a wrecked background panel on a wreck or beacon (ShipLayout.CanWear).</summary>
    internal bool WreckedWall { get; init; }

    /// <summary>A grimy or wrecked room's floor and ceiling borrow its back-wall plate instead of the clean deck trim.</summary>
    internal bool DirtyDecks => Grime.Length > 0 || WreckedWall;
}

/// <summary>A grime decal's art and its authored size in metres.</summary>
internal readonly record struct GrimeDecal(RoomSprite Sprite, Vector2 Size);
/// <summary>
/// A gap between hulls; <c>Kind</c> is its door item's prefab identifier (door, windoweddoorwbuttons, hatch…).
/// <c>OpenFraction</c> is how passable it is (a broken door counts as open); <c>PanelOpen</c> is where the door panel
/// actually stands. <c>Damage</c> is the door's damage, 0–1 (vanilla's broken-sprite ratio), <c>Holes</c> whether it is
/// below its repair threshold (vanilla shows the broken sprite), and <c>Weld</c> how stuck it is, 0–1.
/// </summary>
internal sealed record ShipPortal(ushort Id, RoomRect Bounds, bool WallGap, ShipCell[] Cells, RoomSprite? Panel, Func<float>? OpenFraction, object? Item, string? Kind = null)
{
    internal Func<float>? PanelOpen { get; init; }
    internal Func<float>? Damage { get; init; }
    internal Func<bool>? Holes { get; init; }
    internal Func<float>? Weld { get; init; }
    internal RoomSprite? WeldSprite { get; init; }
    internal bool HasIntegratedButtons { get; init; }
    /// <summary>The stock Door component (test helpers only).</summary>
    internal object? Door { get; init; }
}
internal sealed record ShipTraversal(RoomRect Bounds, RoomSprite Sprite, bool Ladder, bool Mirror, object? Item, bool Platform = false, bool? RisesRight = null)
{
    internal string? ItemKind { get; init; }
    internal object? Owner { get; init; }
    internal object? Entity { get; init; }
}
internal sealed record RaisedDeck(RoomRect Bounds, RoomSprite Edge, ShipCell Cell)
{
    internal object? Entity { get; init; }
}
internal readonly record struct StairLandings(RaisedDeck? Lower, RaisedDeck? Upper);

/// <summary>
/// One collision polygon of a wreck's wall structure that the rooms don't already stand for (a bent shell, or a wall
/// left standing away from any hull), in sub-local metres. It is extruded through the room depth (ShipInterior).
/// </summary>
internal sealed record ShellPiece(Vector2[] Polygon, RoomSprite Plate, ShipCell Near, object Entity);
/// <summary>
/// A glazed stretch of a hull's outline: a side wall at x = <c>Position</c> (<c>Vertical</c>) or a floor or ceiling at
/// y = <c>Position</c>, from <c>From</c> to <c>To</c> along it, in sub-local metres. It comes from a wall structure
/// tagged "glass" (shuttle shell glass, the legacy windows, modded glass walls) lying on that edge.
/// </summary>
internal readonly record struct ShipEndWindow(ShipCell Cell, bool Vertical, float Position, float From, float To);

/// <summary>
/// A rounded glass wall piece (the curved shuttle shell glass) that bulges out past the rectangular rooms. <c>Line</c>
/// is the glass's inner edge traced from its sprite, in sub-local metres; <c>Gap</c> the space between the rooms and the
/// glass, as rectangles to cap front and back. The room edges facing the gap are left open (<see cref="ShipLayout.OpenEdges"/>).
/// </summary>
internal sealed record CurvedGlass(ShipCell Near, Vector2[] Line, RoomRect[] Gap)
{
    /// <summary>The parts of the rooms' rectangles past the glass, where their back and front walls are cut away.</summary>
    internal RoomRect[] Outside { get; init; } = [];

    /// <summary>The glass piece's rectangle, in sub-local metres.</summary>
    internal RoomRect Bounds { get; init; }

    /// <summary>
    /// The stepped rooms behind the glass: each fits inside <see cref="Bounds"/> across one way. Their hull surfaces
    /// under the curve are drawn without texture (they keep their collision), so the glass reads as one open window.
    /// </summary>
    internal ShipCell[] Behind { get; init; } = [];

    /// <summary>
    /// Whether a point of one of the <see cref="Behind"/> rooms lies under the glass: inside its rectangle, on the
    /// rooms' side of the curve, and not past either end of it.
    /// </summary>
    internal bool Covers(ShipCell cell, Vector2 point)
    {
        if (!Behind.Contains(cell) || point.X < Bounds.Left || point.X > Bounds.Right ||
            point.Y > Bounds.Top || point.Y < Bounds.Top - Bounds.Height || Line.Length < 2) { return false; }
        float best = float.PositiveInfinity;
        bool interior = false;
        for (int n = 1; n < Line.Length; n++)
        {
            Vector2 a = Line[n - 1], ab = Line[n] - a;
            float length = ab.LengthSquared();
            if (length < 1e-8f) { continue; }
            float raw = Vector2.Dot(point - a, ab) / length, t = Math.Clamp(raw, 0f, 1f);
            float distance = Vector2.DistanceSquared(point, a + ab * t);
            if (distance >= best) { continue; }
            best = distance;
            interior = !(n == 1 && raw < 0f) && !(n == Line.Length - 1 && raw > 1f);
        }
        return interior;
    }
}

/// <summary>A stretch of hull edge with no plate: it faces the gap behind a <see cref="CurvedGlass"/>.</summary>
internal readonly record struct OpenEdge(ShipCell Cell, bool Vertical, float Position, float From, float To);

internal sealed record ShipLayout(ShipCell[] Cells, ShipPortal[] Portals, ShipTraversal[] Traversal, RoomSprite Trim,
    IReadOnlyDictionary<object, Vector2> Origins, HullDamage? Damage, ShipWallMap Walls)
{
    internal RaisedDeck[] RaisedDecks { get; init; } = [];
    internal ShipEndWindow[] EndWindows { get; init; } = [];
    internal CurvedGlass[] CurvedGlass { get; init; } = [];
    internal OpenEdge[] OpenEdges { get; init; } = [];
    internal ShellPiece[] Shells { get; init; } = [];
    internal IReadOnlyDictionary<ShipTraversal, StairLandings> StairDecks { get; init; } =
        new Dictionary<ShipTraversal, StairLandings>(ReferenceEqualityComparer.Instance);
    internal ILookup<object, RoomRect> SolidDecks { get; init; } =
        Array.Empty<(object Owner, RoomRect Bounds)>()
            .ToLookup(deck => deck.Owner, deck => deck.Bounds, ReferenceEqualityComparer.Instance);

    /// <summary>Stock wear decals: cracked walls (beacons), rust (abandoned outposts), wreck growth and monster scum.</summary>
    internal static bool IsWearDecal(string identifier) =>
        WearDecalPrefixes.Any(prefix => identifier.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Wear (grime on floors, ceilings and front walls, wear decals mirrored to the front) is only for wrecks and beacon
    /// stations. Player subs, enemy subs and outposts use rust decals as design accents on the back wall only.
    /// </summary>
    internal static bool CanWear(object sub) =>
        AccessTools.Property(sub.GetType(), "Info")?.GetValue(sub) is { } info &&
        AccessTools.Property(info.GetType(), "Type")?.GetValue(info)?.ToString() is "Wreck" or "BeaconStation";
    private static readonly (int X, int Y)[] Neighbours = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    /// <summary>A background wall whose colour alpha is below this (of 255) is a tinted window (<see cref="WallLayerKind.TintedGlass"/>).</summary>
    private const byte TintedGlassAlpha = 250;

    /// <summary>
    /// Points along the middle of each rounded glass sprite, end to end, in the sprite's own pixels (unflipped). A
    /// Catmull-Rom spline through them is the 3D glass ribbon. Add an entry to give a modded rounded glass piece one.
    /// </summary>
    internal static readonly Dictionary<string, Vector2[]> GlassSplines = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sshellaglassa"] = [new(28, 45), new(227, 118), new(314, 242), new(320, 475)],
        ["sshellaglassb"] = [new(28, 48), new(333, 169), new(501, 422)],
        ["sshellaglassc"] = [new(14, 68), new(261, 202), new(388, 414)],
        ["sshellaglassd"] = [new(19, 47), new(246, 121), new(312, 268)],
    };

    /// <summary>
    /// Source-rectangle size (pixels) of the sprite each <see cref="GlassSplines"/> entry was placed on. A variant drawn
    /// from other art of the same shape (the shipwreck copies, at half size or redrawn) scales the points to its own
    /// sprite. Entries missing here are used unscaled.
    /// </summary>
    private static readonly Dictionary<string, Vector2> GlassSplineSizes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sshellaglassa"] = new(362, 498),
        ["sshellaglassb"] = new(536, 436),
        ["sshellaglassc"] = new(442, 436),
        ["sshellaglassd"] = new(362, 286),
    };

    /// <summary>
    /// The spline for a glass structure: its own entry, else that of the piece it is a shipwreck copy of
    /// (<c>sshellaglassbwrecked</c>, <c>sshellaglassbwrecked2</c> → <c>sshellaglassb</c>).
    /// </summary>
    internal static bool TryGlassSpline(string? key, out string baseKey, [NotNullWhen(true)] out Vector2[]? points)
    {
        baseKey = key ?? "";
        if (GlassSplines.TryGetValue(baseKey, out points)) { return true; }
        foreach (string suffix in new[] { "wrecked2", "wrecked" })
        {
            if (baseKey.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                GlassSplines.TryGetValue(baseKey[..^suffix.Length], out points))
            {
                baseKey = baseKey[..^suffix.Length];
                return true;
            }
        }
        return false;
    }

    /// <summary>A Catmull-Rom spline through <paramref name="points"/>, sampled about every <paramref name="spacing"/>.</summary>
    internal static Vector2[] CatmullRom(Vector2[] points, float spacing)
    {
        if (points.Length < 2) { return points; }
        var line = new List<Vector2> { points[0] };
        for (int i = 0; i + 1 < points.Length; i++)
        {
            Vector2 p0 = points[Math.Max(i - 1, 0)], p1 = points[i], p2 = points[i + 1], p3 = points[Math.Min(i + 2, points.Length - 1)];
            int steps = Math.Max(2, (int)MathF.Ceiling(Vector2.Distance(p1, p2) / spacing));
            for (int s = 1; s <= steps; s++) { line.Add(Vector2.CatmullRom(p0, p1, p2, p3, s / (float)steps)); }
        }
        return line.ToArray();
    }

    /// <summary>
    /// Moves each end of <paramref name="line"/> that lies within 0.6 m of an end of a flat pane onto that pane end,
    /// blending the move smoothly over the last stretch of the curve (half of it, at most a metre).
    /// </summary>
    private static Vector2[] BendOnto(Vector2[] line, IReadOnlyList<ShipEndWindow> flat, IReadOnlyList<ShipCell> rooms)
    {
        const float inside = 0.3f;
        const float reach = 0.6f;
        var walked = new float[line.Length];
        for (int i = 1; i < line.Length; i++) { walked[i] = walked[i - 1] + Vector2.Distance(line[i - 1], line[i]); }
        float total = walked[^1], blend = MathF.Min(total * 0.5f, 1f);
        if (blend <= 0f) { return line; }
        var bent = (Vector2[])line.Clone();
        foreach (bool atEnd in new[] { false, true })
        {
            Vector2 tip = atEnd ? line[^1] : line[0];
            Vector2? target = null;
            float best = reach;
            foreach (ShipEndWindow pane in flat)
            {
                foreach (float along in new[] { pane.From, pane.To })
                {
                    Vector2 end = pane.Vertical ? new(pane.Position, along) : new(along, pane.Position);
                    float distance = Vector2.Distance(tip, end);
                    if (distance < best) { best = distance; target = end; }
                }
            }
            // An end just inside a room (the Hemulen's glass starts a little under its room's ceiling) bends out onto
            // the nearest side of that room, so the ceiling or wall can run on to meet it.
            if (target is null && rooms.FirstOrDefault(room => tip.X > room.Bounds.Left && tip.X < room.Bounds.Right &&
                tip.Y > room.Bounds.Bottom && tip.Y < room.Bounds.Top) is { } holder)
            {
                RoomRect r = holder.Bounds;
                (float distance, Vector2 point)[] sides =
                [
                    (tip.X - r.Left, new(r.Left, tip.Y)), (r.Right - tip.X, new(r.Right, tip.Y)),
                    (tip.Y - r.Bottom, new(tip.X, r.Bottom)), (r.Top - tip.Y, new(tip.X, r.Top)),
                ];
                var nearest = sides.MinBy(side => side.distance);
                if (nearest.distance <= inside) { target = nearest.point; }
            }
            if (target is not { } goal) { continue; }
            Vector2 offset = goal - tip;
            for (int i = 0; i < line.Length; i++)
            {
                float s = atEnd ? total - walked[i] : walked[i];
                if (s >= blend) { continue; }
                float t = 1f - s / blend;
                bent[i] += offset * (t * t * (3f - 2f * t));
            }
        }
        return bent;
    }

    private static float DistanceToLine(Vector2 point, IReadOnlyList<Vector2> line)
    {
        float best = float.PositiveInfinity;
        for (int i = 1; i < line.Count; i++)
        {
            Vector2 a = line[i - 1], ab = line[i] - a;
            float t = ab.LengthSquared() < 1e-8f ? 0f : Math.Clamp(Vector2.Dot(point - a, ab) / ab.LengthSquared(), 0f, 1f);
            best = MathF.Min(best, Vector2.Distance(point, a + ab * t));
        }
        return best;
    }
    private static readonly string[] WearDecalPrefixes =["crackedwall", "rustdecal", "rustwalldecal", "wreckdecal", "monsterscums"];

    internal static ShipLayout Read(Assembly game, object submarine, object? dockedOutpost)
    {
        Type TypeOf(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type submarineType = TypeOf("Submarine");
        PropertyInfo hidden = AccessTools.Property(submarineType, "HiddenSubPosition");
        PropertyInfo world = AccessTools.Property(submarineType, "WorldPosition");
        var origins = new Dictionary<object, Vector2>(ReferenceEqualityComparer.Instance)
        {
            [submarine] = (Vector2)hidden.GetValue(submarine)!,
        };
        if (dockedOutpost is not null)
        {
            Vector2 offset = (Vector2)world.GetValue(dockedOutpost)! - (Vector2)world.GetValue(submarine)!;
            origins.Add(dockedOutpost, (Vector2)hidden.GetValue(dockedOutpost)! - offset);
        }
        float units = (float)AccessTools.Field(TypeOf("Physics"), "DisplayToSimRation").GetRawConstantValue()!;
        Type map = TypeOf("MapEntity");
        PropertyInfo owner = AccessTools.Property(map, "Submarine");
        PropertyInfo rect = AccessTools.Property(map, "Rect");
        PropertyInfo spriteDepth = AccessTools.Property(map, "SpriteDepth");
        FieldInfo id = AccessTools.Field(map, "ID");
        FieldInfo prefab = AccessTools.Field(map, "Prefab");
        FieldInfo prefabId = AccessTools.Field(prefab.FieldType, "Identifier");
        PropertyInfo tags = AccessTools.Property(prefab.FieldType, "Tags");
        PropertyInfo subcategory = AccessTools.Property(prefab.FieldType, "Subcategory");
        PropertyInfo mapSprite = AccessTools.Property(map, "Sprite");
        PropertyInfo source = AccessTools.Property(mapSprite.PropertyType, "SourceRect");
        PropertyInfo texture = AccessTools.Property(mapSprite.PropertyType, "Texture");
        FieldInfo spriteEffects = AccessTools.Field(mapSprite.PropertyType, "effects");
        Type hullType = TypeOf("Hull");
        Type gapType = TypeOf("Gap");
        Type structureType = TypeOf("Structure");
        PropertyInfo? flippedX = AccessTools.Property(map, "FlippedX");
        PropertyInfo hiddenInGame = AccessTools.Property(map, "IsHidden");
        PropertyInfo disabled = AccessTools.Property(map, "IsDisabled");
        PropertyInfo? stairDirection = AccessTools.Property(structureType, "StairDirection");
        PropertyInfo structureRotation = AccessTools.Property(structureType, "Rotation");
        PropertyInfo structureColor = AccessTools.Property(structureType, "SpriteColor");
        PropertyInfo structureScale = AccessTools.Property(structureType, "Scale");
        PropertyInfo textureScale = AccessTools.Property(structureType, "TextureScale");
        PropertyInfo textureOffset = AccessTools.Property(structureType, "TextureOffset");
        FieldInfo structureEffects = AccessTools.Field(structureType, "SpriteEffects");
        PropertyInfo hasBody = AccessTools.Property(structureType, "HasBody");
        PropertyInfo bodyRotation = AccessTools.Property(structureType, "BodyRotation");
        PropertyInfo? structureBodies = AccessTools.Property(structureType, "Bodies");
        Type doorType = TypeOf("Items.Components.Door");
        PropertyInfo roomName = AccessTools.Property(hullType, "RoomName");
        FieldInfo linkedTo = AccessTools.Field(map, "linkedTo");
        PropertyInfo gapHorizontal = AccessTools.Property(gapType, "IsHorizontal");
        PropertyInfo connectedDoor = AccessTools.Property(gapType, "ConnectedDoor");
        FieldInfo doorSprite = AccessTools.Field(doorType, "doorSprite");
        PropertyInfo open = AccessTools.Property(doorType, "OpenState");
        PropertyInfo broken = AccessTools.Property(doorType, "IsBroken");
        PropertyInfo doorItem = AccessTools.Property(doorType, "Item");
        PropertyInfo integratedButtons = AccessTools.Property(doorType, "HasIntegratedButtons");
        FieldInfo connectedWall = AccessTools.Field(gapType, "ConnectedWall");
        FieldInfo weldedSprite = AccessTools.Field(doorType, "weldedSprite");
        PropertyInfo stuck = AccessTools.Property(doorType, "Stuck");
        Type itemType = TypeOf("Item");
        PropertyInfo condition = AccessTools.Property(itemType, "Condition");
        PropertyInfo maxCondition = AccessTools.Property(itemType, "MaxCondition");
        PropertyInfo repairables = AccessTools.Property(itemType, "Repairables");
        PropertyInfo repairThreshold = AccessTools.Property(TypeOf("Items.Components.Repairable"), "RepairThreshold");

        bool Owns(object entity) => owner.GetValue(entity) is { } sub && origins.ContainsKey(sub);
        ushort Id(object entity) => (ushort)id.GetValue(entity)!;
        RoomRect Bounds(object entity)
        {
            Rectangle r = (Rectangle)rect.GetValue(entity)!;
            Vector2 origin = origins[owner.GetValue(entity)!];
            return new RoomRect((r.X - origin.X) / units, (r.Y - origin.Y) / units, r.Width / units, r.Height / units);
        }
        RoomSprite? ReadSprite(object? candidate)
        {
            if (candidate is null || texture.GetValue(candidate) is not Texture2D atlas) { return null; }
            var r = (Rectangle)source.GetValue(candidate)!;
            return r.Width > 0 && r.Height > 0 ? new RoomSprite(atlas, r) : null;
        }
        // Walk-through decks: StructurePrefab.Platform ("platform", "largeplatform" and modded ones).
        static bool IsPlatform(object? entry, string? key) =>
            entry is not null && AccessTools.Property(entry.GetType(), "Platform")?.GetValue(entry) is bool flag
                ? flag
                : key?.Contains("platform", StringComparison.OrdinalIgnoreCase) == true;
        static IEnumerable<object> Entries(object? list) => ((IEnumerable)list!).Cast<object>();

        object[] entities = Entries(AccessTools.Field(map, "MapEntityList").GetValue(null)).Where(Owns).ToArray();
        var structures = entities.Where(structureType.IsInstanceOfType)
            .Select(value =>
            {
                object entry = prefab.GetValue(value)!;
                return (Value: value, Prefab: entry, Bounds: Bounds(value), Key: prefabId.GetValue(entry)!.ToString());
            }).ToArray();
        RoomSprite StockSprite(string key)
        {
            object? value = structures.FirstOrDefault(structure => string.Equals(structure.Key, key, StringComparison.OrdinalIgnoreCase)).Value;
            if (value is not null && ReadSprite(mapSprite.GetValue(value)) is { } placed) { return placed; }

            Type structurePrefab = TypeOf("StructurePrefab");
            object? stock = Entries(AccessTools.Field(structurePrefab, "Prefabs").GetValue(null))
                .FirstOrDefault(entry => string.Equals(prefabId.GetValue(entry)?.ToString(), key, StringComparison.OrdinalIgnoreCase));
            return ReadSprite(stock is null ? null : AccessTools.Property(structurePrefab, "Sprite").GetValue(stock))
                ?? throw new InvalidOperationException($"Missing stock texture for {key}.");
        }
        RoomSprite defaultWall = StockSprite("ff_wall_c3");
        RoomSprite trim = StockSprite("decopanel4");
        var wallLayers = new List<WallLayer>();
        var wreckedPanels = new HashSet<object>(ReferenceEqualityComparer.Instance);
        // Wear decals placed on the back wall; only the rooms they touch get the soft grime stamps (see ShipCell.Grime).
        var wear = new List<(object Owner, RoomRect Bounds)>();
        var rails = new List<(object Owner, RoomRect Bounds, bool Horizontal)>();
        var apertureMasks = new WindowApertures();
        foreach (var structure in structures)
        {
            if (hiddenInGame.GetValue(structure.Value) is true) { continue; }
            string key = structure.Key?.ToLowerInvariant() ?? "";
            // The decals themselves stay on the back wall as decor (EntitySprites.BuildDecor); they only mark their rooms.
            if (IsWearDecal(key))
            {
                wear.Add((owner.GetValue(structure.Value)!, structure.Bounds));
                continue;
            }
            if (key.EndsWith("wrecked", StringComparison.Ordinal)) { wreckedPanels.Add(structure.Value); }
            bool aligned = structureRotation.GetValue(structure.Value) is float angle && MathF.Abs(angle) < 0.1f;
            WallLayerKind? kind = key switch
            {
                "windowglass" => WallLayerKind.DecorativeGlass,
                "opdeco_hrglassoffice" or "opdeco_hrwindow3" or "opdeco_hrwindow4" => WallLayerKind.InteriorGlass,
                "metal_wall_7" or "opbg_generic7" or "bgpanelswindow" or "bgorangepanelwindow"
                    or "opbg_airlock1" or "opbg_shop4" => WallLayerKind.Glass,
                "windowgframehorizontal" or "windowgframevertical" => WallLayerKind.Frame,
                "miningengine" => WallLayerKind.ForegroundScenery,
                _ when !key.StartsWith("op_clowncurtain", StringComparison.Ordinal) &&
                    (string.Equals(subcategory.GetValue(structure.Prefab) as string, "backgroundwall", StringComparison.OrdinalIgnoreCase) ||
                     Entries(tags.GetValue(structure.Prefab)).Any(tag => string.Equals(tag.ToString(), "backgroundwall", StringComparison.OrdinalIgnoreCase)))
                    => WallLayerKind.Panel,
                _ => null,
            };
            if (kind is null) { continue; }
            // A background wall made see-through in the sub editor (its colour's alpha) is a window, as it is in 2D.
            if (kind == WallLayerKind.Panel && structureColor.GetValue(structure.Value) is Color wallTint && wallTint.A < TintedGlassAlpha)
            {
                kind = WallLayerKind.TintedGlass;
            }
            object sub = owner.GetValue(structure.Value)!;
            object? visual = mapSprite.GetValue(structure.Value);
            RoomSprite? sprite = aligned ? ReadSprite(visual) : null;
            bool canBackOpening = kind == WallLayerKind.Panel && sprite.HasValue &&
                structureColor.GetValue(structure.Value) is Color color && color.A == byte.MaxValue;
            RoomRect[]? apertures = null;
            if (kind is WallLayerKind.Glass or WallLayerKind.InteriorGlass && sprite is { } glass)
            {
                float scale = (float)structureScale.GetValue(structure.Value)! / units;
                var tileScale = (Vector2)textureScale.GetValue(structure.Value)! * scale;
                var tileOffset = (Vector2)textureOffset.GetValue(structure.Value)! / units;
                var effects = (SpriteEffects)spriteEffects.GetValue(visual)! ^
                    (SpriteEffects)structureEffects.GetValue(structure.Value)!;
                apertures = apertureMasks.Map(glass, structure.Bounds, tileScale, tileOffset, effects);
            }
            wallLayers.Add(new WallLayer(structure.Value, sub, structure.Bounds, kind.Value, sprite,
                (float)spriteDepth.GetValue(structure.Value)!, canBackOpening) { Apertures = apertures });
            if (kind == WallLayerKind.Frame && aligned)
            {
                rails.Add((sub, structure.Bounds, key == "windowgframehorizontal"));
            }
        }
        var framedOpenings = rails.GroupBy(rail => rail.Owner, ReferenceEqualityComparer.Instance)
            .SelectMany(group => FramedOpenings(group.Where(rail => rail.Horizontal).Select(rail => rail.Bounds).ToArray(),
                group.Where(rail => !rail.Horizontal).Select(rail => rail.Bounds).ToArray(), 4f / units)
                .Select(bounds => (Owner: group.Key, Bounds: bounds)))
            .ToLookup(opening => opening.Owner, opening => opening.Bounds, ReferenceEqualityComparer.Instance);
        var backing = wallLayers.Where(layer => layer.Kind == WallLayerKind.Panel && layer.Sprite.HasValue)
            .ToLookup(layer => layer.Owner, ReferenceEqualityComparer.Instance);
        // Abandoned outposts place their rust and scum as noninteractable decorative items, not structures.
        foreach (object entity in entities)
        {
            if (itemType.IsInstanceOfType(entity) && prefab.GetValue(entity) is { } itemEntry &&
                IsWearDecal(prefabId.GetValue(itemEntry)?.ToString() ?? "") && owner.GetValue(entity) is { } itemSub)
            {
                wear.Add((itemSub, Bounds(entity)));
            }
        }
        var wearBySub = wear.ToLookup(decal => decal.Owner, decal => decal.Bounds, ReferenceEqualityComparer.Instance);
        // The soft stamps: the stock cracked/hole decals and wreck growths are hard-edged cut-outs that only read on
        // the back wall, where the designer placed them; the rusted-wall decals are soft stains that tile anywhere.
        GrimeDecal[] softGrime = wear.Count == 0 && wreckedPanels.Count == 0 ? [] : Enumerable.Range(1, 6)
            .Select(i => StockDecal($"rustwalldecal{i}")).OfType<GrimeDecal>().ToArray();
        // Vanilla registers the rusted-wall decals as items (AbandonedOutpostDecals.xml); a mod may make them structures.
        GrimeDecal? StockDecal(string key)
        {
            object? stock = null;
            Type? kind = null;
            foreach (Type candidate in new[] { TypeOf("ItemPrefab"), TypeOf("StructurePrefab") })
            {
                stock = Entries(AccessTools.Field(candidate, "Prefabs")?.GetValue(null) ?? AccessTools.Property(candidate, "Prefabs")?.GetValue(null))
                    .FirstOrDefault(entry => string.Equals(prefabId.GetValue(entry)?.ToString(), key, StringComparison.OrdinalIgnoreCase));
                if (stock is not null) { kind = candidate; break; }
            }
            object? stockSprite = stock is null ? null
                : AccessTools.Property(kind!, "Sprite")?.GetValue(stock) ?? AccessTools.Field(kind!, "Sprite")?.GetValue(stock);
            if (ReadSprite(stockSprite) is not { } sprite) { return null; }
            float scale = AccessTools.Property(stock!.GetType(), "Scale")?.GetValue(stock) is float s && s > 0f ? s : 0.5f;
            return new GrimeDecal(sprite, new Vector2(sprite.Source.Width, sprite.Source.Height) * scale / units);
        }
        if ((wear.Count > 0 || wreckedPanels.Count > 0) && softGrime.Length == 0) { TestLog.Write("Grime: the stock rustwalldecal stamps are missing; floors, ceilings and front walls stay clean."); }
        var byHull = new Dictionary<object, ShipCell>(ReferenceEqualityComparer.Instance);
        foreach (object hull in Entries(AccessTools.Field(hullType, "HullList").GetValue(null)).Where(Owns))
        {
            RoomRect bounds = Bounds(hull);
            if (bounds.Width <= 0f || bounds.Height <= 0f) { continue; }
            ushort hullId = Id(hull);
            object sub = owner.GetValue(hull)!;
            var best = backing[sub].Select(layer => (Layer: layer, Overlap: IntersectionArea(layer.Bounds, bounds)))
                .Where(section => section.Overlap > 0).OrderByDescending(section => section.Overlap).FirstOrDefault();
            RoomSprite wall = best.Layer?.Sprite ?? defaultWall;
            bool wrecked = CanWear(sub) && best.Layer is { } panel && wreckedPanels.Contains(panel.Entity);
            // A room on a wreck or beacon is dirty only when its own back wall is: a wear decal touches it or its plate is wrecked.
            bool dirty = wrecked || (CanWear(sub) && wearBySub[sub].Any(decal => IntersectionArea(decal, bounds) > 0));
            var cell = new ShipCell(hullId, roomName.GetValue(hull) as string ?? "unknown", bounds, wall, hull)
            {
                Owner = sub,
                Grime = dirty ? softGrime : [],
                WreckedWall = wrecked,
            };
            byHull.Add(hull, cell);
        }

        // Outpost generation disables one of the two doors where modules meet in a short hallway (and the gap too when
        // the hallway is under a unit long). Vanilla neither draws nor collides with them, but a disabled door keeps its
        // OpenState at 0, so it would show as a closed panel you can walk through. Its gap stays as a plain opening.
        object[] gaps = Entries(AccessTools.Field(gapType, "GapList").GetValue(null))
            .Where(gap => Owns(gap) && disabled.GetValue(gap) is not true).ToArray();
        object? LiveDoor(object gap) =>
            connectedDoor.GetValue(gap) is { } door && doorItem.GetValue(door) is { } doorEntity && disabled.GetValue(doorEntity) is not true
                ? door : null;
        if (dockedOutpost is not null)
        {
            PropertyInfo freed = AccessTools.Property(gapType, "IdFreed");
            foreach (object gap in gaps)
            {
                if (freed.GetValue(gap) is not true || LiveDoor(gap) is not null) { continue; }
                ShipCell[] linked = LinkedCells(gap);
                if (linked.Length != 2 || ReferenceEquals(owner.GetValue(linked[0].Entity), owner.GetValue(linked[1].Entity))) { continue; }
                AlignDockingSeam(linked, Bounds(gap), (bool)gapHorizontal.GetValue(gap)!);
            }
        }

        var portals = new List<ShipPortal>();
        foreach (object gap in gaps)
        {
            // Docking links can cross submarine ownership, and temporary hulls can reuse entity IDs.
            // Wall breaches are drawn by HullDamage and close again when repaired.
            if (connectedWall.GetValue(gap) is not null) { continue; }
            ShipCell[] linked = LinkedCells(gap);
            if (linked.Length == 0) { continue; }
            object? door = LiveDoor(gap);
            RoomSprite? panel = door is null ? null : ReadSprite(doorSprite.GetValue(door)) ?? trim;
            Func<float>? fraction = door is null ? null : () => (bool)broken.GetValue(door)! ? 1f : Math.Clamp((float)open.GetValue(door)!, 0f, 1f);
            object? item = door is null ? null : doorItem.GetValue(door);
            string? kind = item is not null && prefab.GetValue(item) is { } itemPrefab ? prefabId.GetValue(itemPrefab)?.ToString() : null;
            var portal = new ShipPortal(Id(gap), Bounds(gap), (bool)gapHorizontal.GetValue(gap)!, linked, panel, fraction, item, kind);
            if (door is not null && item is not null)
            {
                // Vanilla Door.Draw: the broken sprite shows below the lowest repair threshold, scaled by the missing health.
                float threshold = Entries(repairables.GetValue(item)).Select(r => (float)repairThreshold.GetValue(r)!)
                    .DefaultIfEmpty(100f).Min() / 100f;
                float Health() => (float)condition.GetValue(item)! / MathF.Max((float)maxCondition.GetValue(item)!, 0.001f);
                portal = portal with
                {
                    PanelOpen = () => Math.Clamp((float)open.GetValue(door)!, 0f, 1f),
                    Damage = () => (bool)broken.GetValue(door)! ? 1f : Math.Clamp(1f - Health(), 0f, 1f),
                    Holes = () => (bool)broken.GetValue(door)! || Health() < threshold,
                    Weld = () => Math.Clamp((float)stuck.GetValue(door)! / 100f, 0f, 1f),
                    WeldSprite = ReadSprite(weldedSprite.GetValue(door)),
                    HasIntegratedButtons = (bool)integratedButtons.GetValue(door)!,
                    Door = door,
                };
            }
            portals.Add(portal);
        }
        if (byHull.Count == 0) { throw new InvalidOperationException("No hulls found in the active interior."); }
        var traversal = new List<ShipTraversal>();
        var stairs = new List<ShipTraversal>();
        foreach (object entity in entities)
        {
            string? key = prefab.GetValue(entity) is { } entry ? prefabId.GetValue(entry)?.ToString() : null;
            // Outposts also use this identifier for a decorative structure.
            bool ladder = itemType.IsInstanceOfType(entity) && string.Equals(key, "ladder", StringComparison.OrdinalIgnoreCase);
            bool structure = structureType.IsInstanceOfType(entity);
            bool platform = structure && IsPlatform(prefab.GetValue(entity), key);
            if (structure && hiddenInGame.GetValue(entity) is true) { continue; }
            if (!ladder && !platform && !(structure && key?.StartsWith("stairs", StringComparison.OrdinalIgnoreCase) == true))
            {
                continue;
            }
            object? candidate = mapSprite.GetValue(entity);
            if (ReadSprite(candidate) is not RoomSprite sprite) { continue; }
            bool mirror = spriteEffects.GetValue(candidate) is SpriteEffects flags && flags.HasFlag(SpriteEffects.FlipHorizontally);
            // A structure flipped in the editor draws its sprite flipped again (Structure.Draw XORs the two).
            if (flippedX?.GetValue(entity) is true) { mirror = !mirror; }
            // The game's own climb direction (it already accounts for the editor flip).
            bool? risesRight = !ladder && !platform && stairDirection?.GetValue(entity)?.ToString() is { } direction
                ? direction == "Right" ? true : direction == "Left" ? false : null
                : null;
            var route = new ShipTraversal(Bounds(entity), sprite, ladder, mirror, ladder ? entity : null, platform, risesRight)
            {
                ItemKind = ladder ? key : null,
                Owner = owner.GetValue(entity),
                Entity = entity,
            };
            traversal.Add(route);
            if (risesRight.HasValue) { stairs.Add(route); }
        }
        var raisedDecks = new List<RaisedDeck>();
        var stairDecks = new Dictionary<ShipTraversal, StairLandings>(ReferenceEqualityComparer.Instance);
        var solidDecks = new List<(object Owner, RoomRect Bounds)>();
        foreach (var structure in structures)
        {
            RoomRect b = structure.Bounds;
            if (b.Height <= 0f || b.Width < b.Height * 1.5f || hasBody.GetValue(structure.Value) is not true ||
                hiddenInGame.GetValue(structure.Value) is true ||
                bodyRotation.GetValue(structure.Value) is not float rotation || MathF.Abs(MathF.Sin(rotation)) > 0.01f ||
                IsPlatform(structure.Prefab, structure.Key))
            {
                continue;
            }
            object sub = owner.GetValue(structure.Value)!;
            solidDecks.Add((sub, b));
            // A raised landing may extend across a hull seam. Only its interior portion needs to
            // establish that this deck is above a hull floor, and one stair is enough to reach it.
            ShipCell? cell = byHull.Values.Where(candidate => ReferenceEquals(candidate.Owner, sub)
                && StairMesh.IsInteriorDeck(b, candidate.Bounds)).MaxBy(candidate => IntersectionArea(b, candidate.Bounds));
            if (cell is null || ReadSprite(mapSprite.GetValue(structure.Value)) is not RoomSprite edge) { continue; }
            var approaches = stairs.Where(stair => ReferenceEquals(stair.Owner, sub))
                .Select(stair => (Stair: stair, Upper: StairMesh.LandingDistance(stair, b, upper: true),
                    Lower: StairMesh.LandingDistance(stair, b, upper: false)))
                .Where(approach => float.IsFinite(approach.Upper) || float.IsFinite(approach.Lower)).ToArray();
            if (approaches.Length == 0) { continue; }
            var deck = new RaisedDeck(b, edge, cell) { Entity = structure.Value };
            raisedDecks.Add(deck);
            foreach (var (stair, upper, lower) in approaches)
            {
                StairLandings landings = stairDecks.GetValueOrDefault(stair);
                if (upper < (landings.Upper is { } otherUpper ? StairMesh.LandingDistance(stair, otherUpper.Bounds, true) : float.PositiveInfinity))
                {
                    landings = landings with { Upper = deck };
                }
                if (lower < (landings.Lower is { } otherLower ? StairMesh.LandingDistance(stair, otherLower.Bounds, false) : float.PositiveInfinity))
                {
                    landings = landings with { Lower = deck };
                }
                stairDecks[stair] = landings;
            }
        }
        HullDamage? damage = null;
        // A wreck's walls and decks all show wear, like its rusted 2D sprites; outposts and live subs start clean.
        object? info = AccessTools.Property(submarineType, "Info").GetValue(submarine);
        bool wreck = info is not null && AccessTools.Property(info.GetType(), "IsWreck")?.GetValue(info) is true;
        try { damage = new HullDamage(game, origins, units, wreck ? HullDamage.WreckWear : 0f); }
        catch (Exception error) { TestLog.Write($"Hull damage unavailable; walls draw undamaged. {error}"); }
        ShipCell[] cells = byHull.Values.ToArray();
        var endWindows = new List<ShipEndWindow>();
        var curvedGlass = new List<CurvedGlass>();
        var openEdges = new List<OpenEdge>();
        try { ReadGlass(); }
        catch (Exception error) { TestLog.Write($"Hull glass unavailable; glass walls draw solid. {error.GetBaseException().Message}"); }
        var shells = new List<ShellPiece>();
        if (wreck)
        {
            try { ReadShells(); }
            catch (Exception error) { TestLog.Write($"Wreck shells unavailable; bent hull pieces stay 2D only. {error.GetBaseException().Message}"); }
        }
        var walls = new ShipWallMap(cells, wallLayers.ToArray(), framedOpenings, defaultWall);
        return new ShipLayout(cells, portals.ToArray(), traversal.ToArray(), trim, origins, damage, walls)
        {
            Shells = shells.ToArray(),
            RaisedDecks = raisedDecks.ToArray(),
            EndWindows = endWindows.ToArray(),
            CurvedGlass = curvedGlass.ToArray(),
            OpenEdges = openEdges.ToArray(),
            StairDecks = stairDecks,
            SolidDecks = solidDecks.ToLookup(deck => deck.Owner, deck => deck.Bounds, ReferenceEqualityComparer.Instance),
        };

        // A wreck's wall structures from their physics bodies, the shapes the 2D game collides with. A straight wall on a
        // room's edge is already that room's side wall or deck; everything else (bent shells, torn-off plates, walls
        // left standing where the hull around them is gone) becomes a ShellPiece.
        // A wall structure's enabled collision polygons, in sub-local metres (each Farseer fixture is convex).
        IEnumerable<(Vector2[] Polygon, float Rotation)> BodyPolygons(object structure, Vector2 origin)
        {
            if (structureBodies?.GetValue(structure) is not IEnumerable list) { yield break; }
            foreach (object body in list)
            {
                if (body is null || AccessTools.Property(body.GetType(), "Enabled")?.GetValue(body) is false) { continue; }
                Vector2 position = (Vector2)AccessTools.Property(body.GetType(), "Position").GetValue(body)!;
                float rotation = (float)AccessTools.Property(body.GetType(), "Rotation").GetValue(body)!;
                object? fixtures = AccessTools.Property(body.GetType(), "FixtureList")?.GetValue(body)
                    ?? AccessTools.Field(body.GetType(), "FixtureList")?.GetValue(body);
                if (fixtures is not IEnumerable fixtureList) { continue; }
                Matrix turn = Matrix.CreateRotationZ(rotation);
                foreach (object fixture in fixtureList)
                {
                    object? shape = AccessTools.Property(fixture.GetType(), "Shape")?.GetValue(fixture);
                    if (shape is null || AccessTools.Property(shape.GetType(), "Vertices")?.GetValue(shape) is not IEnumerable vertices) { continue; }
                    Vector2[] polygon = vertices.Cast<Vector2>()
                        .Select(v => Vector2.Transform(v, turn) + position - origin).ToArray();
                    if (polygon.Length >= 3) { yield return (polygon, rotation); }
                }
            }
        }

        // Glass in the hull wall: every wall structure tagged "glass" (the shuttle shell glass, the legacy windows,
        // modded glass walls). The 3D walls follow the hull outlines, so wherever a glass body lies on a hull's edge
        // (within Reach of it, either side) that stretch of the edge is glazed instead of plated. Back-wall glass
        // (background structures without a body) is handled by the wall map instead.
        void ReadGlass()
        {
            const float reach = 0.5f, inset = 0.08f, shortest = 0.25f, join = 0.05f;
            var found = new Dictionary<(ShipCell Cell, bool Vertical, float Position), List<(float From, float To)>>();
            int pieces = 0, curved = 0;
            var rounded = new List<(object Value, RoomRect Bounds, ShipCell[] Rooms, Vector2[] Spline, object Sub, string Key, string SplineKey)>();
            bool IsGlass(object prefab) =>
                Entries(tags.GetValue(prefab)).Any(tag => string.Equals(tag.ToString(), "glass", StringComparison.OrdinalIgnoreCase));
            // The straight glass pieces' rectangles: where rounded glass runs down onto one (the Venture's nose), that pane
            // closes the gap behind the curve as much as a room wall does.
            var straightPanes = structures.Where(s => hasBody.GetValue(s.Value) is true && hiddenInGame.GetValue(s.Value) is not true &&
                    IsGlass(s.Prefab) && !TryGlassSpline(s.Key, out _, out _))
                .Select(s => (Owner: owner.GetValue(s.Value), s.Bounds)).ToArray();
            foreach (var structure in structures)
            {
                if (hasBody.GetValue(structure.Value) is not true || hiddenInGame.GetValue(structure.Value) is true ||
                    IsPlatform(structure.Prefab, structure.Key) ||
                    !Entries(tags.GetValue(structure.Prefab)).Any(tag => string.Equals(tag.ToString(), "glass", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                object sub = owner.GetValue(structure.Value)!;
                ShipCell[] rooms = cells.Where(cell => ReferenceEquals(cell.Owner, sub)).ToArray();
                if (rooms.Length == 0) { continue; }
                var bodyShapes = BodyPolygons(structure.Value, origins[sub] / units).ToArray();
                Vector2[][] polygons = bodyShapes.Select(body => body.Polygon).ToArray();
                // Rounded pieces follow a spline through hand-placed points on their sprite (GlassSplines). A slanted
                // piece without one stays solid: glazing the room edges near a diagonal bar stacks panes on every step.
                // The slant may sit in the body's rotation or be baked into the fixture's vertices: test the edges.
                string key = structure.Key?.ToLowerInvariant() ?? "";
                bool slanted = polygons.Any(polygon => polygon.Select((p, n) => polygon[(n + 1) % polygon.Length] - p)
                    .Any(e => e.LengthSquared() > 1e-4f && MathF.Abs(e.X) > 0.05f * e.Length() && MathF.Abs(e.Y) > 0.05f * e.Length()));
                if (TryGlassSpline(key, out string splineKey, out Vector2[]? spline))
                {
                    // Traced once the straight panes are placed, so a curve can end on one.
                    rounded.Add((structure.Value, structure.Bounds, rooms, spline, sub, key, splineKey));
                    continue;
                }
                if (slanted)
                {
                    TestLog.Write($"Rounded glass {key} has no spline (ShipLayout.GlassSplines); left solid.");
                    continue;
                }
                if (polygons.Length == 0 && MathF.Abs((float)structureRotation.GetValue(structure.Value)!) < 0.1f)
                {
                    RoomRect r = structure.Bounds;
                    polygons = [[new(r.Left, r.Bottom), new(r.Right, r.Bottom), new(r.Right, r.Top), new(r.Left, r.Top)]];
                }
                if (polygons.Length == 0) { continue; }
                pieces++;
                foreach (ShipCell cell in rooms)
                {
                    RoomRect b = cell.Bounds;
                    foreach (Vector2[] polygon in polygons)
                    {
                        foreach (float x in new[] { b.Left, b.Right })
                        {
                            Glaze(cell, true, x, Slab(polygon, x, true), b.Bottom + inset, b.Top - inset);
                        }
                        foreach (float y in new[] { b.Bottom, b.Top })
                        {
                            Glaze(cell, false, y, Slab(polygon, y, false), b.Left + inset, b.Right - inset);
                        }
                    }
                }
            }
            foreach (((ShipCell cell, bool vertical, float position), List<(float From, float To)> ranges) in found)
            {
                ranges.Sort((a, b) => a.From.CompareTo(b.From));
                (float From, float To)? open = null;
                foreach ((float from, float to) in ranges.Append((float.PositiveInfinity, float.PositiveInfinity)))
                {
                    if (open is { } run && from <= run.To + join) { open = (run.From, MathF.Max(run.To, to)); continue; }
                    if (open is { } done && done.To - done.From >= shortest)
                    {
                        endWindows.Add(new(cell, vertical, position, done.From, done.To));
                    }
                    open = (from, to);
                }
            }
            foreach ((object value, RoomRect bounds, ShipCell[] rooms, Vector2[] spline, object sub, string key, string splineKey) in rounded)
            {
                RoomRect[] panes = straightPanes.Where(p => ReferenceEquals(p.Owner, sub)).Select(p => p.Bounds).ToArray();
                ShipEndWindow[] flat = endWindows.Where(pane => rooms.Contains(pane.Cell)).ToArray();
                string? why = Trace(value, bounds, rooms, spline, GlassSplineSizes.GetValueOrDefault(splineKey), panes, flat);
                if (why is null) { pieces++; curved++; }
                else { TestLog.Write($"Rounded glass {key} at ({bounds.Left:F2}, {bounds.Top:F2}) left solid: {why}."); }
            }
            TestLog.Write($"Hull glass: {pieces} glass wall pieces glaze {endWindows.Count} stretches of hull edge; " +
                $"{curved} rounded pieces traced, opening {openEdges.Count} room edges.");

            // Rounded glass: a spline through the piece's points, mapped onto its rectangle, is the glass. On a fine grid
            // over the rectangle, the free cells between the rooms and the spline (on its concave side) are the gap it
            // encloses: they get back and front walls, and the room edges facing them open onto the glass.
            string? Trace(object structure, RoomRect bounds, ShipCell[] rooms, Vector2[] points, Vector2 placedOn,
                RoomRect[] panes, ShipEndWindow[] flat)
            {
                const float step = 0.05f;
                if (MathF.Abs((float)structureRotation.GetValue(structure)!) > 0.1f) { return "the structure is rotated"; }
                object? visual = mapSprite.GetValue(structure);
                if (ReadSprite(visual) is not { } sprite) { return "no sprite"; }
                var effects = (SpriteEffects)spriteEffects.GetValue(visual)! ^ (SpriteEffects)structureEffects.GetValue(structure)!;
                bool flipX = (effects & SpriteEffects.FlipHorizontally) != 0, flipY = (effects & SpriteEffects.FlipVertically) != 0;
                int sw = sprite.Source.Width, sh = sprite.Source.Height;
                // Points placed on other art of the same piece (a shipwreck copy's sprite) scale to this sprite.
                if (placedOn.X > 0f && placedOn.Y > 0f && (sw != (int)placedOn.X || sh != (int)placedOn.Y))
                {
                    var scale = new Vector2(sw / placedOn.X, sh / placedOn.Y);
                    points = points.Select(p => p * scale).ToArray();
                }
                // Sprite pixels to sub-local metres: the sprite fills the structure's rectangle.
                Vector2 ToLocal(Vector2 p)
                {
                    float u = flipX ? sw - p.X : p.X, v = flipY ? sh - p.Y : p.Y;
                    return new(bounds.Left + u / sw * bounds.Width, bounds.Top - v / sh * bounds.Height);
                }
                Vector2[] line = CatmullRom(points.Select(ToLocal).ToArray(), 0.08f);
                if (line.Length < 2) { return "its spline has fewer than two points"; }
                // Where an end of the curve runs down onto a straight pane (the Venture's nose), bend that end onto the
                // pane's own end so the two glass pieces meet.
                line = BendOnto(line, flat, rooms);

                int w = (int)MathF.Ceiling(bounds.Width / step), h = (int)MathF.Ceiling(bounds.Height / step);
                if (w < 4 || h < 4 || w * h > 250_000) { return $"a {w}x{h} grid is out of range"; }
                const byte free = 0, glass = 1, hull = 2, pane = 3;
                var grid = new byte[w * h];
                Vector2 Centre(int i, int j) => new(bounds.Left + (i + 0.5f) * step, bounds.Top - (j + 0.5f) * step);
                ShipCell? RoomAt(Vector2 p) => Array.Find(rooms, room => p.X > room.Bounds.Left && p.X < room.Bounds.Right &&
                    p.Y > room.Bounds.Bottom && p.Y < room.Bounds.Top);
                // The barrier runs half a metre past both ends of the spline so the flood can't slip round them.
                var barrier = new List<Vector2> { line[0] + Vector2.Normalize(line[0] - line[1]) * 0.5f };
                barrier.AddRange(line);
                barrier.Add(line[^1] + Vector2.Normalize(line[^1] - line[^2]) * 0.5f);
                for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    Vector2 c = Centre(i, j);
                    grid[j * w + i] = RoomAt(c) is not null ? hull
                        : Array.Exists(panes, p => c.X >= p.Left - step / 2f && c.X <= p.Right + step / 2f && c.Y <= p.Top + step / 2f && c.Y >= p.Top - p.Height - step / 2f) ? pane
                        : DistanceToLine(c, barrier) <= step * 0.75f ? glass : free;
                }

                // The bulge points away from the rooms: the rectangle corner the glass leans towards is open sea.
                Vector2 glassMean = line.Aggregate(Vector2.Zero, (sum, p) => sum + p) / line.Length;
                Vector2 middle = new(bounds.MidX, bounds.Top - bounds.Height / 2f);
                int outerI = glassMean.X > middle.X ? w - 1 : 0, outerJ = glassMean.Y > middle.Y ? 0 : h - 1;

                // Free cells in reach of the rooms without crossing the glass, minus the region holding the outer corner.
                var component = new int[w * h];
                Array.Fill(component, -1);
                var touchesRoom = new List<bool>();
                var touchesEdge = new List<bool>();
                var queue = new Queue<int>();
                for (int start = 0; start < grid.Length; start++)
                {
                    if (grid[start] != free || component[start] >= 0) { continue; }
                    int id = touchesRoom.Count;
                    touchesRoom.Add(false);
                    touchesEdge.Add(false);
                    component[start] = id;
                    queue.Enqueue(start);
                    while (queue.TryDequeue(out int k))
                    {
                        int i = k % w, j = k / w;
                        foreach ((int di, int dj) in Neighbours)
                        {
                            int x = i + di, y = j + dj;
                            if (x < 0 || y < 0 || x >= w || y >= h) { touchesEdge[id] = true; continue; }
                            int n = y * w + x;
                            if (grid[n] == hull) { touchesRoom[id] = true; }
                            if (grid[n] == free && component[n] < 0) { component[n] = id; queue.Enqueue(n); }
                        }
                    }
                }
                int outer = component[outerJ * w + outerI];
                // A gap reaching the edge of the glass's rectangle isn't enclosed by it (say, between a room's ceiling
                // and the glass's raised end): leave it out, so the room's plate runs on to where it meets the glass.
                bool IsGap(int k) => component[k] >= 0 && component[k] != outer && touchesRoom[component[k]] && !touchesEdge[component[k]];
                bool NextToGap(int k)
                {
                    int i = k % w, j = k / w;
                    foreach ((int di, int dj) in Neighbours)
                    {
                        int x = i + di, y = j + dj;
                        if (x >= 0 && y >= 0 && x < w && y < h && IsGap(y * w + x)) { return true; }
                    }
                    return false;
                }

                // Caps: the gap plus the barrier cells beside it (so they reach under the ribbon), as runs along each
                // row, stacked where consecutive rows share a run.
                bool IsCap(int k) => IsGap(k) || (grid[k] == glass && NextToGap(k));
                List<RoomRect> caps = Rectangles(IsCap);

                // The cells of a set as rectangles: runs along each row, stacked where consecutive rows share a run.
                List<RoomRect> Rectangles(Func<int, bool> member)
                {
                    var found = new List<RoomRect>();
                    var openRuns = new Dictionary<(int From, int To), (int Top, int Rows)>();
                    for (int j = 0; j <= h; j++)
                    {
                        var runs = new HashSet<(int From, int To)>();
                        for (int i = 0; j < h && i < w; i++)
                        {
                            if (!member(j * w + i)) { continue; }
                            int from = i;
                            while (i + 1 < w && member(j * w + i + 1)) { i++; }
                            runs.Add((from, i + 1));
                        }
                        foreach (var run in openRuns.Keys.ToArray())
                        {
                            if (runs.Contains(run)) { continue; }
                            (int top, int rows) = openRuns[run];
                            found.Add(new RoomRect(bounds.Left + run.From * step, bounds.Top - top * step,
                                (run.To - run.From) * step, rows * step));
                            openRuns.Remove(run);
                        }
                        foreach (var run in runs)
                        {
                            openRuns[run] = openRuns.TryGetValue(run, out var open) ? (open.Top, open.Rows + 1) : (j, 1);
                        }
                    }
                    return found;
                }

                // The room edges that face the gap.
                var faces = new Dictionary<(ShipCell Cell, bool Vertical, float Position), List<(float From, float To)>>();
                for (int k = 0; k < grid.Length; k++)
                {
                    if (!IsGap(k)) { continue; }
                    int i = k % w, j = k / w;
                    Vector2 here = Centre(i, j);
                    foreach ((int di, int dj) in Neighbours)
                    {
                        int x = i + di, y = j + dj;
                        if (x < 0 || y < 0 || x >= w || y >= h) { continue; }
                        if (grid[y * w + x] != hull || RoomAt(Centre(x, y)) is not { } room) { continue; }
                        // The gap cell lies past one side of the room: that side opens over the cell's width.
                        bool vertical = di != 0;
                        float position = di > 0 ? room.Bounds.Left : di < 0 ? room.Bounds.Right : dj > 0 ? room.Bounds.Top : room.Bounds.Bottom;
                        float along = vertical ? here.Y : here.X;
                        var key = (room, vertical, position);
                        if (!faces.TryGetValue(key, out var list)) { faces[key] = list = []; }
                        list.Add((along - step / 2f, along + step / 2f));
                    }
                }
                // Room edges past the glass: the rooms' rectangles only approximate the hull, and where a corner pokes out
                // through the curve its ceiling and wall would stand in front of the glass. They get no plate either.
                float Side(Vector2 p)
                {
                    float best = float.PositiveInfinity, sign = 0f;
                    for (int n = 1; n < line.Length; n++)
                    {
                        Vector2 a = line[n - 1], ab = line[n] - a;
                        float t = ab.LengthSquared() < 1e-8f ? 0f : Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0f, 1f);
                        Vector2 q = a + ab * t;
                        float distance = Vector2.DistanceSquared(p, q);
                        if (distance < best) { best = distance; sign = ab.X * (p.Y - q.Y) - ab.Y * (p.X - q.X); }
                    }
                    return sign;
                }
                float outerSide = MathF.Sign(Side(new Vector2(outerI == 0 ? bounds.Left : bounds.Right, outerJ == 0 ? bounds.Top : bounds.Top - bounds.Height)));
                bool Within(Vector2 p) => p.X >= bounds.Left && p.X <= bounds.Right && p.Y <= bounds.Top && p.Y >= bounds.Top - bounds.Height;
                foreach (ShipCell room in rooms)
                {
                    RoomRect r = room.Bounds;
                    foreach ((bool vertical, float position, float from, float to) in new[]
                    {
                        (true, r.Left, r.Bottom, r.Top), (true, r.Right, r.Bottom, r.Top),
                        (false, r.Bottom, r.Left, r.Right), (false, r.Top, r.Left, r.Right),
                    })
                    {
                        for (float along = from + step / 2f; along < to; along += step)
                        {
                            Vector2 p = vertical ? new(position, along) : new(along, position);
                            if (!Within(p) || Side(p) * outerSide <= 0f) { continue; }
                            var key = (room, vertical, position);
                            if (!faces.TryGetValue(key, out var list)) { faces[key] = list = []; }
                            list.Add((MathF.Max(from, along - step / 2f), MathF.Min(to, along + step / 2f)));
                        }
                    }
                }
                if (faces.Count == 0) { return "the gap doesn't reach a room edge"; }

                ShipCell near = rooms.MinBy(room => Vector2.DistanceSquared(glassMean, Vector2.Clamp(glassMean,
                    new Vector2(room.Bounds.Left, room.Bounds.Bottom), new Vector2(room.Bounds.Right, room.Bounds.Top))))!;
                // The glass runs only where something lies just inside it (a room or an enclosed gap): an end that
                // overhangs a room's ceiling or wall is trimmed back to where it crosses that plate.
                bool Backed(Vector2 p, Vector2 tangent)
                {
                    Vector2 probe = p - outerSide * 0.02f * Vector2.Normalize(new Vector2(-tangent.Y, tangent.X));
                    if (RoomAt(probe) is not null) { return true; }
                    int i = (int)((probe.X - bounds.Left) / step), j = (int)((bounds.Top - probe.Y) / step);
                    return i >= 0 && j >= 0 && i < w && j < h && (IsGap(j * w + i) || grid[j * w + i] == pane);
                }
                Vector2 Tangent(int n) => line[Math.Min(n + 1, line.Length - 1)] - line[Math.Max(n - 1, 0)];
                bool[] backed = line.Select((p, n) => Backed(p, Tangent(n))).ToArray();
                int first = Array.IndexOf(backed, true), last = Array.LastIndexOf(backed, true);
                if (first < 0 || last - first < 1) { return "no part of the glass borders a room"; }
                // Find the crossing between the last overhanging point and the first backed one.
                Vector2 Crossing(int outside, int inside)
                {
                    Vector2 a = line[outside], b = line[inside], tangent = Tangent(inside);
                    for (int n = 0; n < 12; n++)
                    {
                        Vector2 m = (a + b) / 2f;
                        if (Backed(m, tangent)) { b = m; } else { a = m; }
                    }
                    return b;
                }
                var trimmed = line[first..(last + 1)].ToList();
                if (first > 0) { trimmed.Insert(0, Crossing(first - 1, first)); }
                if (last < line.Length - 1) { trimmed.Add(Crossing(last + 1, last)); }
                // The parts of the rooms past the glass: their back and front walls and trim are cut away there.
                List<RoomRect> outside = Rectangles(k => grid[k] == hull && Side(Centre(k % w, k / w)) * outerSide > 0f);
                // The stepped rooms fit the glass's rectangle across one way (their whole width, or their whole height);
                // the main room the glass starts from runs on past it.
                const float fit = 0.05f;
                ShipCell[] behind = rooms.Where(room => ShipWallMap.Intersect(room.Bounds, bounds) is not null &&
                    ((room.Bounds.Left >= bounds.Left - fit && room.Bounds.Right <= bounds.Right + fit) ||
                     (room.Bounds.Bottom >= bounds.Top - bounds.Height - fit && room.Bounds.Top <= bounds.Top + fit))).ToArray();
                curvedGlass.Add(new CurvedGlass(near, trimmed.ToArray(), caps.ToArray())
                {
                    Outside = outside.ToArray(),
                    Bounds = bounds,
                    Behind = behind,
                });
                // The grid doesn't line up with the room corners: join stretches a little apart, and carry an end out to
                // a room corner close by, so no centimetre-wide sliver of plate (and its skin) is left standing.
                const float snap = 0.15f;
                foreach (((ShipCell cell, bool vertical, float position), var ranges) in faces)
                {
                    // Room corners, and the ends of flat panes on this edge (where a straight pane leads into the curve).
                    float[] corners = rooms.SelectMany(room => vertical
                            ? new[] { room.Bounds.Bottom, room.Bounds.Top }
                            : new[] { room.Bounds.Left, room.Bounds.Right })
                        .Concat(flat.Where(pane => pane.Vertical == vertical && MathF.Abs(pane.Position - position) < 0.01f)
                            .SelectMany(pane => new[] { pane.From, pane.To }))
                        .ToArray();
                    float edgeFrom = vertical ? cell.Bounds.Bottom : cell.Bounds.Left, edgeTo = vertical ? cell.Bounds.Top : cell.Bounds.Right;
                    ranges.Sort((a, b) => a.From.CompareTo(b.From));
                    (float From, float To) run = ranges[0];
                    foreach ((float From, float To) next in ranges.Skip(1).Append((float.PositiveInfinity, float.PositiveInfinity)))
                    {
                        if (next.From <= run.To + snap) { run = (run.From, MathF.Max(run.To, next.To)); continue; }
                        float from = corners.Where(c => c <= run.From && run.From - c <= snap).DefaultIfEmpty(run.From).Max();
                        float to = corners.Where(c => c >= run.To && c - run.To <= snap).DefaultIfEmpty(run.To).Min();
                        openEdges.Add(new OpenEdge(cell, vertical, position, MathF.Max(from, edgeFrom), MathF.Min(to, edgeTo)));
                        run = next;
                    }
                }
                return null;
            }

            void Glaze(ShipCell cell, bool vertical, float position, (float From, float To)? range, float min, float max)
            {
                if (range is not { } r) { return; }
                float from = MathF.Max(r.From, min), to = MathF.Min(r.To, max);
                if (to - from <= 0f) { return; }
                if (!found.TryGetValue((cell, vertical, position), out var list)) { found[(cell, vertical, position)] = list = []; }
                list.Add((from, to));
            }

            // The stretch along a hull edge (x = c when vertical, else y = c) of the part of a convex polygon within
            // Reach of that edge line.
            static (float From, float To)? Slab(Vector2[] polygon, float c, bool vertical)
            {
                float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
                void Take(float along) { lo = MathF.Min(lo, along); hi = MathF.Max(hi, along); }
                for (int i = 0; i < polygon.Length; i++)
                {
                    Vector2 p = polygon[i], q = polygon[(i + 1) % polygon.Length];
                    float pa = vertical ? p.X : p.Y, qa = vertical ? q.X : q.Y;
                    float pl = vertical ? p.Y : p.X, ql = vertical ? q.Y : q.X;
                    if (MathF.Abs(pa - c) <= reach) { Take(pl); }
                    foreach (float bound in new[] { c - reach, c + reach })
                    {
                        if ((pa - bound) * (qa - bound) < 0f) { Take(pl + (ql - pl) * (bound - pa) / (qa - pa)); }
                    }
                }
                return hi > lo ? (lo, hi) : null;
            }
        }

        void ReadShells()
        {
            if (structureBodies is null) { throw new MissingMemberException(structureType.FullName, "Bodies"); }
            const float edgeReach = 0.35f;
            int read = 0, kept = 0, misplaced = 0;
            foreach (var structure in structures)
            {
                if (hasBody.GetValue(structure.Value) is not true || hiddenInGame.GetValue(structure.Value) is true ||
                    IsPlatform(structure.Prefab, structure.Key) ||
                    structure.Key?.StartsWith("stairs", StringComparison.OrdinalIgnoreCase) == true) { continue; }
                object sub = owner.GetValue(structure.Value)!;
                Vector2 origin = origins[sub] / units;
                ShipCell[] rooms = cells.Where(cell => ReferenceEquals(cell.Owner, sub)).ToArray();
                if (rooms.Length == 0) { continue; }
                foreach ((Vector2[] polygon, float rotation) in BodyPolygons(structure.Value, origin))
                {
                    {
                        read++;
                        Vector2 min = polygon.Aggregate(Vector2.Min), max = polygon.Aggregate(Vector2.Max);
                        // Sanity: a body should lie within its structure's rectangle (give or take its body offset).
                        RoomRect own = structure.Bounds;
                        if (Vector2.Distance((min + max) / 2f, new Vector2(own.MidX, own.Top - own.Height / 2f)) >
                            MathF.Max(own.Width, own.Height) / 2f + 0.5f) { misplaced++; }
                        var box = new RoomRect(min.X, max.Y, max.X - min.X, max.Y - min.Y);
                        bool square = MathF.Abs(MathF.Sin(2f * rotation)) < 0.01f;
                        var grown = new RoomRect(box.Left - edgeReach, box.Top + edgeReach, box.Width + 2 * edgeReach, box.Height + 2 * edgeReach);
                        if (square && rooms.Any(cell => IntersectionArea(grown, cell.Bounds) > 0f)) { continue; }
                        Vector2 centre = (min + max) / 2f;
                        ShipCell near = rooms.MinBy(cell => Vector2.DistanceSquared(centre,
                            Vector2.Clamp(centre, new Vector2(cell.Bounds.Left, cell.Bounds.Bottom), new Vector2(cell.Bounds.Right, cell.Bounds.Top))))!;
                        shells.Add(new ShellPiece(polygon, near.Wall, near, structure.Value));
                        kept++;
                    }
                }
            }
            TestLog.Write($"Wreck shells: {kept} of {read} wall collision shapes extruded in 3D (the rest are room walls); {misplaced} lie outside their structure's rectangle.");
        }

        ShipCell[] LinkedCells(object gap) => Entries(linkedTo.GetValue(gap))
            .Select(hull => byHull.GetValueOrDefault(hull)).OfType<ShipCell>().ToArray();

        // The stock docking hulls overlap for 2D collision. Their 3D boundary faces must meet at the
        // connecting gap, otherwise one of those faces can cap the open passage.
        void AlignDockingSeam(ShipCell[] linked, RoomRect gap, bool wallGap)
        {
            foreach (ShipCell cell in linked)
            {
                RoomRect room = cell.Bounds;
                float y = gap.Top - gap.Height / 2f;
                RoomRect aligned = wallGap
                    ? room.MidX < gap.MidX ? room with { Width = gap.MidX - room.Left }
                        : room with { Left = gap.MidX, Width = room.Right - gap.MidX }
                    : room.Top - room.Height / 2f < y ? room with { Top = y, Height = y - room.Bottom }
                        : room with { Height = room.Top - y };
                if (aligned.Width > 0f && aligned.Height > 0f) { byHull[cell.Entity] = cell with { Bounds = aligned }; }
            }
        }
    }

    private static IEnumerable<RoomRect> FramedOpenings(RoomRect[] horizontal, RoomRect[] vertical, float tolerance)
    {
        foreach (RoomRect upper in horizontal)
        foreach (RoomRect lower in horizontal)
        {
            float height = upper.Bottom - lower.Top;
            if (height <= tolerance || MathF.Abs(upper.Left - lower.Left) > tolerance ||
                MathF.Abs(upper.Right - lower.Right) > tolerance) { continue; }

            RoomRect left = Array.Find(vertical, rail => SpansOpening(rail) &&
                MathF.Abs(rail.Left - upper.Left) <= tolerance);
            RoomRect right = Array.Find(vertical, rail => SpansOpening(rail) &&
                MathF.Abs(rail.Right - upper.Right) <= tolerance);
            if (left.Width > 0f && right.Width > 0f && right.Left - left.Right > tolerance)
            {
                yield return new RoomRect(left.Right, upper.Bottom, right.Left - left.Right, height);
            }

            bool SpansOpening(RoomRect rail) => rail.Top >= upper.Bottom - tolerance && rail.Bottom <= lower.Top + tolerance;
        }
    }

    private static float IntersectionArea(RoomRect a, RoomRect b) =>
        MathF.Max(0, MathF.Min(a.Right, b.Right) - MathF.Max(a.Left, b.Left)) *
        MathF.Max(0, MathF.Min(a.Top, b.Top) - MathF.Max(a.Bottom, b.Bottom));
}
