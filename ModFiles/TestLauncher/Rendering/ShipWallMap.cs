using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// <c>TintedGlass</c>: a background wall the designer made see-through with its colour's alpha (a common sub editor
/// window trick). Like <c>Glass</c> it opens the back wall to the sea, over its whole rectangle, and draws translucent.
/// </summary>
internal enum WallLayerKind { Panel, Glass, DecorativeGlass, InteriorGlass, Frame, ForegroundScenery, TintedGlass }

internal sealed record WallLayer(object Entity, object Owner, RoomRect Bounds, WallLayerKind Kind,
    RoomSprite? Sprite, float Depth, bool CanBackOpening)
{
    internal bool IsGlass => Kind is WallLayerKind.Glass or WallLayerKind.DecorativeGlass or WallLayerKind.InteriorGlass
        or WallLayerKind.TintedGlass;
    internal RoomRect[]? Apertures { get; init; }
}

internal readonly record struct WallSurface(RoomRect Bounds, RoomSprite Sprite);

/// <summary>Authored wall layers and the visible exterior openings, in ship-local metres.</summary>
internal sealed class ShipWallMap
{
    private readonly ILookup<object, WallLayer> layersByOwner;
    private readonly Dictionary<object, WallLayer> layersByEntity;
    private readonly ILookup<object, WallLayer> furnitureOverlays;
    private readonly ILookup<object, RoomRect> framedOpenings;
    private readonly Dictionary<object, RoomRect[]> exteriorByCell = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, RoomRect[]> visibleByOwner = new(ReferenceEqualityComparer.Instance);
    private readonly RoomSprite fallback;

    internal ShipWallMap(ShipCell[] shipCells, WallLayer[] layers,
        ILookup<object, RoomRect> framedOpenings, RoomSprite fallback)
    {
        this.framedOpenings = framedOpenings;
        this.fallback = fallback;
        layersByOwner = layers.ToLookup(layer => layer.Owner, ReferenceEqualityComparer.Instance);
        layersByEntity = layers.ToDictionary(layer => layer.Entity, ReferenceEqualityComparer.Instance);
        furnitureOverlays = layers.Where(layer => layer.Sprite.HasValue &&
            layer.Kind is WallLayerKind.DecorativeGlass or WallLayerKind.InteriorGlass or WallLayerKind.ForegroundScenery)
            .ToLookup(layer => layer.Owner, ReferenceEqualityComparer.Instance);
        foreach (var group in shipCells.ToLookup(cell => cell.Owner!, ReferenceEqualityComparer.Instance))
        {
            var visible = new List<RoomRect>();
            foreach (ShipCell cell in group)
            {
                IEnumerable<RoomRect> sections = [cell.Bounds];
                foreach (RoomRect covered in visible) { sections = sections.SelectMany(rect => Subtract(rect, covered)); }
                visible.AddRange(sections.ToArray());
            }
            visibleByOwner.Add(group.Key, visible.ToArray());
        }
        foreach (ShipCell cell in shipCells)
        {
            RoomRect[] apertures = ExteriorOpenings(cell).Distinct().ToArray();
            if (apertures.Length > 0) { exteriorByCell.Add(cell.Entity, apertures); }
        }
    }

    internal RoomRect[] VisibleRegions(object owner) => visibleByOwner.GetValueOrDefault(owner) ?? [];
    internal WallLayer? Layer(object entity) => layersByEntity.GetValueOrDefault(entity);
    internal IEnumerable<RoomRect> ExteriorOpenings() => exteriorByCell.Values.SelectMany(openings => openings);
    internal bool HasExteriorOpening(ShipCell cell) => exteriorByCell.ContainsKey(cell.Entity);
    /// <summary>The glazed panes in this hull's back wall (z = -HalfDepth) that look out to sea.</summary>
    internal IReadOnlyList<RoomRect> ExteriorPanes(ShipCell cell) =>
        exteriorByCell.TryGetValue(cell.Entity, out RoomRect[]? panes) ? panes : [];

    /// <summary>The visible room region of this submarine that contains <paramref name="position"/>, if any.</summary>
    internal RoomRect? RegionAt(object? owner, Vector2 position) =>
        owner is not null && VisibleRegions(owner).FirstOrDefault(region => Contains(region, position)) is { Width: > 0f } region
            ? region : null;

    internal float? FrontMount(object? owner, Vector2 position, float inset) =>
        owner is not null && VisibleRegions(owner).Any(region => Contains(region, position))
            ? ShipInterior.HalfDepth - Math.Clamp(inset, 0.001f, ShipInterior.HalfDepth)
            : null;

    internal WallLayer? FurnitureOverlay(object owner, RoomRect prop, float depth, bool glassOnly)
    {
        WallLayer? best = null;
        float bestOverlap = 0.5f * prop.Width * prop.Height;
        foreach (WallLayer overlay in furnitureOverlays[owner])
        {
            if ((glassOnly && !overlay.IsGlass) || overlay.Depth >= depth || Intersect(prop, overlay.Bounds) is null) { continue; }
            foreach (RoomRect region in overlay.Apertures ?? [overlay.Bounds])
            {
                if (Intersect(prop, region) is not { } overlap) { continue; }
                float area = overlap.Width * overlap.Height;
                if (area < bestOverlap || (area == bestOverlap && best is not null && overlay.Depth <= best.Depth)) { continue; }
                best = overlay;
                bestOverlap = area;
            }
        }
        return best;
    }

    internal IEnumerable<WallSurface> Surfaces(ShipCell cell, bool front)
    {
        IEnumerable<RoomRect> remaining = [cell.Bounds];
        if (!front && exteriorByCell.TryGetValue(cell.Entity, out RoomRect[]? openings))
        {
            foreach (RoomRect opening in openings) { remaining = remaining.SelectMany(rect => Subtract(rect, opening)); }
        }
        // The decor pass lays the original tiles over these regions. Keeping the shell material local
        // to its authored span prevents an adjacent panel's texture from reappearing at clipped edges.
        foreach (WallLayer panel in layersByOwner[cell.Owner!].Where(layer => layer.CanBackOpening &&
            Intersect(layer.Bounds, cell.Bounds).HasValue).OrderBy(layer => layer.Depth))
        {
            RoomRect[] uncovered = remaining.ToArray();
            foreach (RoomRect rect in uncovered)
            {
                if (Intersect(rect, panel.Bounds) is { } section) { yield return new WallSurface(section, panel.Sprite!.Value); }
            }
            remaining = uncovered.SelectMany(rect => Subtract(rect, panel.Bounds));
        }
        foreach (RoomRect rect in remaining) { yield return new WallSurface(rect, fallback); }
    }

    private IEnumerable<RoomRect> ExteriorOpenings(ShipCell cell)
    {
        WallLayer[] layers = layersByOwner[cell.Owner!].Where(layer => Intersect(layer.Bounds, cell.Bounds).HasValue).ToArray();
        WallLayer[] panels = layers.Where(layer => layer.CanBackOpening).ToArray();
        WallLayer[] glass = layers.Where(layer => layer.IsGlass && layer.Sprite.HasValue).ToArray();
        foreach (WallLayer pane in glass)
        {
            if (pane.Kind == WallLayerKind.InteriorGlass) { continue; }
            // A stock pane can have another authored texture behind it. Leave that portion backed
            // and let the recorded layers provide the actual view through the glass.
            IEnumerable<RoomRect> opening = (pane.Apertures ?? [pane.Bounds])
                .Select(rect => Intersect(rect, cell.Bounds)).OfType<RoomRect>();
            foreach (WallLayer panel in panels.Where(panel => panel.Depth >= pane.Depth))
            {
                opening = opening.SelectMany(rect => Subtract(rect, panel.Bounds));
            }
            foreach (RoomRect rect in opening) { yield return rect; }
        }
        foreach (RoomRect frame in framedOpenings[cell.Owner!])
        {
            if (Intersect(frame, cell.Bounds) is not { } area) { continue; }
            IEnumerable<RoomRect> opening = [area];
            foreach (WallLayer layer in panels.Concat(glass))
            {
                opening = opening.SelectMany(rect => Subtract(rect, layer.Bounds));
            }
            foreach (RoomRect rect in opening) { yield return rect; }
        }
    }

    internal static RoomRect? Intersect(RoomRect a, RoomRect b)
    {
        float left = MathF.Max(a.Left, b.Left), right = MathF.Min(a.Right, b.Right);
        float bottom = MathF.Max(a.Bottom, b.Bottom), top = MathF.Min(a.Top, b.Top);
        return right > left && top > bottom ? new RoomRect(left, top, right - left, top - bottom) : null;
    }

    private static bool Contains(RoomRect rect, Vector2 position) =>
        position.X >= rect.Left && position.X <= rect.Right && position.Y >= rect.Bottom && position.Y <= rect.Top;

    private static IEnumerable<RoomRect> Subtract(RoomRect rect, RoomRect cut)
    {
        if (Intersect(rect, cut) is not { } intersection)
        {
            yield return rect;
            yield break;
        }
        if (rect.Left < intersection.Left) { yield return rect with { Width = intersection.Left - rect.Left }; }
        if (rect.Right > intersection.Right) { yield return rect with { Left = intersection.Right, Width = rect.Right - intersection.Right }; }
        if (rect.Bottom < intersection.Bottom)
        {
            yield return new RoomRect(intersection.Left, intersection.Bottom, intersection.Width, intersection.Bottom - rect.Bottom);
        }
        if (rect.Top > intersection.Top)
        {
            yield return new RoomRect(intersection.Left, rect.Top, intersection.Width, rect.Top - intersection.Top);
        }
    }
}
