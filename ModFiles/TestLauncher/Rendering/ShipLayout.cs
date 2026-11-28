using System.Collections;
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
internal readonly record struct ShipEndWindow(ShipCell Cell, float X, float Bottom, float Top);

internal sealed record ShipLayout(ShipCell[] Cells, ShipPortal[] Portals, ShipTraversal[] Traversal, RoomSprite Trim,
    IReadOnlyDictionary<object, Vector2> Origins, HullDamage? Damage, ShipWallMap Walls)
{
    internal RaisedDeck[] RaisedDecks { get; init; } = [];
    internal ShipEndWindow[] EndWindows { get; init; } = [];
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
    private static readonly string[] WearDecalPrefixes = ["crackedwall", "rustdecal", "rustwalldecal", "wreckdecal", "monsterscums"];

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
        foreach (var structure in structures)
        {
            if (!string.Equals(structure.Key, "sshellaglasse", StringComparison.OrdinalIgnoreCase) ||
                hiddenInGame.GetValue(structure.Value) is true ||
                MathF.Abs((float)structureRotation.GetValue(structure.Value)!) > 0.1f) { continue; }

            RoomRect glass = structure.Bounds;
            object? sub = owner.GetValue(structure.Value);
            foreach (ShipCell cell in cells.Where(cell => ReferenceEquals(cell.Owner, sub)))
            {
                float bottom = MathF.Max(glass.Bottom, cell.Bounds.Bottom + 0.08f);
                float top = MathF.Min(glass.Top, cell.Bounds.Top - 0.08f);
                if (top - bottom < 0.25f) { continue; }
                foreach (float x in new[] { cell.Bounds.Left, cell.Bounds.Right })
                {
                    if (x >= glass.Left && x <= glass.Right) { endWindows.Add(new(cell, x, bottom, top)); }
                }
            }
        }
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
            StairDecks = stairDecks,
            SolidDecks = solidDecks.ToLookup(deck => deck.Owner, deck => deck.Bounds, ReferenceEqualityComparer.Instance),
        };

        // A wreck's wall structures from their physics bodies, the shapes the 2D game collides with. A straight wall on a
        // room's edge is already that room's side wall or deck; everything else (bent shells, torn-off plates, walls
        // left standing where the hull around them is gone) becomes a ShellPiece.
        void ReadShells()
        {
            PropertyInfo bodies = AccessTools.Property(structureType, "Bodies")
                ?? throw new MissingMemberException(structureType.FullName, "Bodies");
            const float edgeReach = 0.35f;
            int read = 0, kept = 0, misplaced = 0;
            foreach (var structure in structures)
            {
                if (hasBody.GetValue(structure.Value) is not true || hiddenInGame.GetValue(structure.Value) is true ||
                    IsPlatform(structure.Prefab, structure.Key) ||
                    structure.Key?.StartsWith("stairs", StringComparison.OrdinalIgnoreCase) == true ||
                    bodies.GetValue(structure.Value) is not IEnumerable list) { continue; }
                object sub = owner.GetValue(structure.Value)!;
                Vector2 origin = origins[sub] / units;
                ShipCell[] rooms = cells.Where(cell => ReferenceEquals(cell.Owner, sub)).ToArray();
                if (rooms.Length == 0) { continue; }
                foreach (object body in list)
                {
                    if (body is null || AccessTools.Property(body.GetType(), "Enabled")?.GetValue(body) is false) { continue; }
                    Vector2 position = (Vector2)AccessTools.Property(body.GetType(), "Position").GetValue(body)!;
                    float rotation = (float)AccessTools.Property(body.GetType(), "Rotation").GetValue(body)!;
                    object? fixtures = AccessTools.Property(body.GetType(), "FixtureList")?.GetValue(body)
                        ?? AccessTools.Field(body.GetType(), "FixtureList")?.GetValue(body);
                    if (fixtures is not IEnumerable fixtureList) { continue; }
                    foreach (object fixture in fixtureList)
                    {
                        object? shape = AccessTools.Property(fixture.GetType(), "Shape")?.GetValue(fixture);
                        if (shape is null || AccessTools.Property(shape.GetType(), "Vertices")?.GetValue(shape) is not IEnumerable vertices) { continue; }
                        Matrix turn = Matrix.CreateRotationZ(rotation);
                        Vector2[] polygon = vertices.Cast<Vector2>()
                            .Select(v => Vector2.Transform(v, turn) + position - origin).ToArray();
                        if (polygon.Length < 3) { continue; }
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
