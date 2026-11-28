using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>One-frame record of the stock map draws and the 3D submissions they correspond to.</summary>
internal sealed class TextureAudit(Assembly game)
{
    private static readonly Type[] DrawSignature = [typeof(SpriteBatch), typeof(bool), typeof(bool)];
    private readonly Dictionary<object, Entry> entities = new(ReferenceEqualityComparer.Instance);
    private readonly List<string> geometry = [];
    private readonly HashSet<Texture2D> sceneTextures = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Texture2D> stockMeshTextures = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> modelTextures = [];
    private Dictionary<Texture2D, string>? texturePaths;
    internal static TextureAudit? Drawing3D { get; set; }
    internal static TextureAudit? DrawingStock { get; set; }
    internal object? Entity { get; set; }
    internal string View { get; set; } = "";
    internal int UnsupportedStockDraws { get; set; }
    internal bool EntireLayout { get; private set; }

    private sealed class Entry
    {
        internal HashSet<(Texture2D Texture, Rectangle Source, Vector2 At, SpriteEffects Flip, float Depth)> Stock { get; } = [];
        internal HashSet<(Texture2D Texture, Rectangle Source, Vector3 At, SpriteEffects Flip)> Scene { get; } = [];
        internal HashSet<string> Geometry { get; } = [];
    }

    internal static void Install(Assembly game, Harmony harmony)
    {
        foreach (string name in new[] { "Structure", "Item" })
        {
            Type? type = game.GetType($"Barotrauma.{name}");
            MethodInfo? draw = type is null ? null : AccessTools.DeclaredMethod(type, "Draw", DrawSignature);
            if (draw is null) { continue; }
            harmony.Patch(draw, prefix: new HarmonyMethod(typeof(TextureAudit), nameof(BeginEntity)),
                postfix: new HarmonyMethod(typeof(TextureAudit), nameof(EndEntity)));
        }
    }

    private static void BeginEntity(object __instance, out object? __state)
    {
        __state = DrawingStock?.Entity;
        if (DrawingStock is { } audit) { audit.Entity = __instance; }
    }

    private static void EndEntity(object? __state)
    {
        if (DrawingStock is { } audit) { audit.Entity = __state; }
    }

    internal static void Stock(RecordedDraw draw)
    {
        if (DrawingStock is { Entity: { } entity } audit) { audit.Stock(entity, draw); }
    }

    internal void Stock(object entity, RecordedDraw draw)
    {
        if (draw.Color.A > 0)
        {
            For(entity).Stock.Add((draw.Texture, draw.Source, draw.Position, draw.Effects, draw.Depth));
        }
    }

    internal void CompleteStockInventory() => EntireLayout = true;

    internal static void Scene(in SpriteQuad quad)
    {
        if (Drawing3D is not { } audit) { return; }
        audit.sceneTextures.Add(quad.Sprite.Texture);
        if (audit.Entity is { } entity)
        {
            audit.For(entity).Scene.Add((quad.Sprite.Texture, quad.Sprite.Source, quad.Pivot, quad.Flip));
        }
    }

    internal void ModelTexture(string piece, Texture2D texture)
    {
        sceneTextures.Add(texture);
        modelTextures.Add($"{piece} {TextureName(texture)}");
    }

    internal void GeometryTexture(Texture2D texture) => sceneTextures.Add(texture);
    internal void StockMeshTexture(Texture2D texture) => stockMeshTextures.Add(texture);

    internal void Mark(object entity, string detail) => For(entity).Geometry.Add(detail);

    internal void Describe(ShipInterior ship, string name, Vector3 eye)
    {
        View = FormattableString.Invariant($"3D {name}, camera ({eye.X:F2}, {eye.Y:F2}, {eye.Z:F2}) m");
        geometry.Add(ship.Describe(name));
        ShipLayout layout = ship.Layout;
        sceneTextures.Add(layout.Trim.Texture);
        foreach (ShipCell cell in layout.Cells)
        {
            geometry.Add($"Hull #{cell.Id} {cell.Name} {cell.Bounds}");
            foreach (bool front in new[] { false, true })
            foreach (WallSurface wall in layout.Walls.Surfaces(cell, front))
            {
                sceneTextures.Add(wall.Sprite.Texture);
                geometry.Add($"  {(front ? "Front" : "Rear")} shell {wall.Bounds} {TextureName(wall.Sprite.Texture)} {wall.Sprite.Source}");
            }
        }
        foreach (RoomRect aperture in layout.Walls.ExteriorOpenings())
        {
            geometry.Add($"Exterior pane opening {aperture}");
        }
        foreach (ShipTraversal route in layout.Traversal)
        {
            var spans = route.Platform ? StairMesh.PlatformDeckSpans(route, layout).ToArray() : [];
            string detail = route.Platform
                ? spans.Length > 0 ? "platform deck" : "platform skipped"
                : route.Ladder ? "ladder" : "stair";
            string line = $"{detail} {route.Bounds} {TextureName(route.Sprite.Texture)} {route.Sprite.Source}";
            geometry.Add(line);
            if (route.Platform && spans.Length > 0)
            {
                geometry.Add("  Platform deck spans (X, metres) " + string.Join(", ", spans.Select(span =>
                    FormattableString.Invariant($"[{span.From:F2}, {span.To:F2}]"))));
            }
            if (detail != "platform skipped") { sceneTextures.Add(route.Sprite.Texture); }
            if (route.Entity is { } entity) { Mark(entity, detail); }
        }
        foreach (RaisedDeck deck in layout.RaisedDecks)
        {
            geometry.Add($"Solid landing {deck.Bounds} {TextureName(deck.Edge.Texture)} {deck.Edge.Source}");
            sceneTextures.Add(deck.Edge.Texture);
            if (deck.Entity is { } entity) { Mark(entity, "solid landing"); }
        }
        foreach (ShipPortal portal in layout.Portals.Where(portal => portal.Item is not null))
        {
            Mark(portal.Item!, $"{portal.Kind ?? "portal"} geometry");
            if (portal.Panel is { } panel) { sceneTextures.Add(panel.Texture); }
        }
    }

    internal string Save()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "Barotrauma3D-audits");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"texture-audit-{DateTime.Now:yyyyMMdd-HHmmss-fff}.txt");
        var report = new StringBuilder();
        report.AppendLine($"Barotrauma 3D texture audit  {DateTimeOffset.Now:O}");
        report.AppendLine(View);
        report.AppendLine(EntireLayout
            ? "Scope: all loaded rooms in the active 3D ship and docked outpost. Stock entity draws were replayed without 2D camera culling."
            : "Scope: stock draws from the current 2D frame. Switch to 3D and run :3d audit for the full loaded layout.");
        report.AppendLine("A submission records renderer input. Pixel visibility can differ due to lighting and depth.");
        report.AppendLine("Stock positions are in 2D display units (Y down). Scene positions are ship-local metres.");
        report.AppendLine($"Entities with stock draws: {entities.Values.Count(entry => entry.Stock.Count > 0)}");
        report.AppendLine($"Entities with 3D sprite submissions: {entities.Values.Count(entry => entry.Scene.Count > 0)}");
        report.AppendLine($"Stock mesh draws without a sprite rectangle: {UnsupportedStockDraws}");
        if (EntireLayout)
        {
            report.AppendLine($"Entities with stock draws and no traced 3D submission: {entities.Values.Count(entry => entry.Stock.Count > 0 && entry.Scene.Count == 0 && entry.Geometry.Count == 0)}");
        }
        var stockTextures = entities.Values.SelectMany(entry => entry.Stock).Select(draw => draw.Texture).Concat(stockMeshTextures)
            .ToHashSet<Texture2D>(ReferenceEqualityComparer.Instance);
        report.AppendLine($"Unique stock textures: {stockTextures.Count} | Unique traced 3D textures: {sceneTextures.Count}");
        foreach (Texture2D texture in stockTextures.Concat(sceneTextures).Distinct<Texture2D>(ReferenceEqualityComparer.Instance).OrderBy(TextureName))
        {
            report.AppendLine($"  Texture {TextureName(texture)} | stock={stockTextures.Contains(texture)} 3D={sceneTextures.Contains(texture)}");
        }
        foreach (string material in modelTextures.Order()) { report.AppendLine($"  Model material {material}"); }
        report.AppendLine();
        foreach (string line in geometry) { report.AppendLine(line); }
        report.AppendLine();

        Type map = game.GetType("Barotrauma.MapEntity", throwOnError: true)!;
        FieldInfo id = AccessTools.Field(map, "ID");
        FieldInfo prefab = AccessTools.Field(map, "Prefab");
        FieldInfo identifier = AccessTools.Field(prefab.FieldType, "Identifier");
        foreach ((object entity, Entry entry) in entities.OrderBy(pair => id.GetValue(pair.Key)))
        {
            object? source = prefab.GetValue(entity);
            string label = source is null ? entity.GetType().Name : identifier.GetValue(source)?.ToString() ?? entity.GetType().Name;
            report.AppendLine($"#{id.GetValue(entity)} {label} | {entry.Stock.Count} stock draws, {entry.Scene.Count} scene draws");
            foreach (string detail in entry.Geometry) { report.AppendLine($"  3D geometry {detail}"); }
            foreach (var draw in entry.Stock)
            {
                bool match = entry.Scene.Any(scene => ReferenceEquals(draw.Texture, scene.Texture) && draw.Source.Intersects(scene.Source));
                report.AppendLine($"  2D {TextureName(draw.Texture)} {draw.Source} at {draw.At} {draw.Flip} depth {draw.Depth:F5}" +
                    (match ? " [atlas overlap in 3D]" : ""));
            }
            foreach (var draw in entry.Scene)
            {
                report.AppendLine($"  3D {TextureName(draw.Texture)} {draw.Source} at {draw.At} {draw.Flip}");
            }
        }
        File.WriteAllText(path, report.ToString());
        return path;
    }

    private Entry For(object entity)
    {
        if (!entities.TryGetValue(entity, out Entry? entry)) { entities.Add(entity, entry = new Entry()); }
        return entry;
    }

    private string TextureName(Texture2D texture)
    {
        texturePaths ??= ReadTexturePaths();
        if (texturePaths.TryGetValue(texture, out string? path)) { return path; }
        return string.IsNullOrWhiteSpace(texture.Name)
            ? $"texture@{RuntimeHelpers.GetHashCode(texture):X} ({texture.Width}x{texture.Height})" : texture.Name;
    }

    private Dictionary<Texture2D, string> ReadTexturePaths()
    {
        var paths = new Dictionary<Texture2D, string>(ReferenceEqualityComparer.Instance);
        Type? sprite = game.GetType("Barotrauma.Sprite");
        if (sprite is null || AccessTools.Property(sprite, "LoadedSprites")?.GetValue(null) is not IEnumerable loaded ||
            AccessTools.Property(sprite, "texture") is not { } texture || AccessTools.Property(sprite, "FilePath") is not { } file)
        {
            return paths;
        }
        foreach (object resource in loaded)
        {
            if (texture.GetValue(resource) is not Texture2D atlas || paths.ContainsKey(atlas)) { continue; }
            if (file.GetValue(resource)?.ToString() is { Length: > 0 } path) { paths.Add(atlas, path); }
        }
        return paths;
    }
}
