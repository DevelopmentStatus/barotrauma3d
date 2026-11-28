using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>Copies the loaded game's level data on the game thread. Workers only see plain geometry.</summary>
internal sealed class ExteriorLevel
{
    private readonly PropertyInfo loaded, seed, start, wallColor, extraWalls, wallCells, wallBody, objectManager;
    private readonly FieldInfo islands, islandCells, cellEdges, cellBody, translation, point1, point2;
    private readonly MethodInfo getCells, getObjects;
    private readonly PropertyInfo bodyType, objectPosition, objectSprite, texture, source, origin;
    private readonly FieldInfo scale, rotation, flip;
    private readonly FieldInfo objectPrefab, activePrefab;
    private readonly PropertyInfo prefabName, objectHealth, hideWhenBroken, deformableSprite, deformableSource;
    private readonly PropertyInfo? caves, caveTunnelCells, caveName, wallDamage, wallHealth, wallDestroyed;
    private readonly FieldInfo? caveStart, caveTunnels, caveParameters;
    private readonly float units;

    internal ExteriorLevel(Assembly game)
    {
        Type level = game.GetType("Barotrauma.Level", throwOnError: true)!;
        loaded = Property(level, "Loaded");
        seed = Property(level, "Seed");
        start = Property(level, "StartPosition");
        wallColor = Property(level, "WallColor");
        getCells = AccessTools.Method(level, "GetAllCells", Type.EmptyTypes);
        Type cell = getCells.ReturnType.GenericTypeArguments[0];
        cellBody = Field(cell, "Body");
        translation = Field(cell, "Translation");
        cellEdges = Field(cell, "Edges");
        Type edge = cellEdges.FieldType.GenericTypeArguments[0];
        point1 = Field(edge, "Point1");
        point2 = Field(edge, "Point2");
        Type? cave = AccessTools.Inner(level, "Cave");
        Type? tunnel = AccessTools.Inner(level, "Tunnel");
        caves = AccessTools.Property(level, "Caves");
        caveStart = cave is null ? null : AccessTools.Field(cave, "StartPos");
        caveTunnels = cave is null ? null : AccessTools.Field(cave, "Tunnels");
        caveParameters = cave is null ? null : AccessTools.Field(cave, "CaveGenerationParams");
        caveName = caveParameters is null ? null : AccessTools.Property(caveParameters.FieldType, "Name");
        caveTunnelCells = tunnel is null ? null : AccessTools.Property(tunnel, "Cells");
        islands = Field(level, "AbyssIslands");
        islandCells = Field(islands.FieldType.GenericTypeArguments[0], "Cells");
        extraWalls = Property(level, "ExtraWalls");
        Type wall = extraWalls.PropertyType.GenericTypeArguments[0];
        wallCells = Property(wall, "Cells");
        wallBody = Property(wall, "Body");
        bodyType = Property(wallBody.PropertyType, "BodyType");
        Type? breakable = game.GetType("Barotrauma.DestructibleLevelWall");
        if (breakable is not null)
        {
            wallDamage = AccessTools.Property(breakable, "Damage");
            wallHealth = AccessTools.Property(breakable, "MaxHealth");
            wallDestroyed = AccessTools.Property(breakable, "Destroyed");
        }

        objectManager = Property(level, "LevelObjectManager");
        getObjects = AccessTools.Method(objectManager.PropertyType, "GetAllObjects", Type.EmptyTypes);
        Type decoration = getObjects.ReturnType.GenericTypeArguments[0];
        objectPosition = Property(decoration, "Position");
        objectSprite = Property(decoration, "Sprite");
        scale = Field(decoration, "Scale");
        rotation = Field(decoration, "Rotation");
        objectPrefab = Field(decoration, "Prefab");
        activePrefab = Field(decoration, "ActivePrefab");
        objectHealth = Property(decoration, "Health");
        Type prefab = objectPrefab.FieldType;
        prefabName = Property(prefab, "Name");
        hideWhenBroken = Property(prefab, "HideWhenBroken");
        deformableSprite = Property(prefab, "DeformableSprite");
        deformableSource = Property(deformableSprite.PropertyType, "Sprite");
        Type sprite = objectSprite.PropertyType;
        texture = Property(sprite, "Texture");
        source = Property(sprite, "SourceRect");
        origin = Property(sprite, "Origin");
        flip = Field(sprite, "effects");
        Type physics = game.GetType("Barotrauma.Physics", throwOnError: true)!;
        units = (float)Field(physics, "DisplayToSimRation").GetRawConstantValue()!;
    }

    internal object? Loaded => loaded.GetValue(null);

    internal Landscape Read(object level)
    {
        var cells = new HashSet<object>(Entries(getCells.Invoke(level, null)), ReferenceEqualityComparer.Instance);
        foreach (object island in Entries(islands.GetValue(level))) { cells.UnionWith(Entries(islandCells.GetValue(island))); }
        Cave[] caveAreas = ReadCaves(level);
        var moving = new List<MovingWall>();
        foreach (object wall in Entries(extraWalls.GetValue(level)))
        {
            object[] parts = Entries(wallCells.GetValue(wall)).ToArray();
            bool breakable = wallDestroyed?.DeclaringType?.IsInstanceOfType(wall) == true;
            if (breakable) { cells.ExceptWith(parts); }
            if (wallBody.GetValue(wall) is not { } body || Destroyed(wall)) { continue; }
            bool stationary = bodyType.GetValue(body)?.ToString() == "Static";
            if (stationary && !breakable)
            {
                cells.UnionWith(parts);
            }
            else if (parts.Length > 0)
            {
                Vector2 offset = Position(parts[0]);
                Polygon[] outlines = parts.Select(part => ReadPolygon(part, offset)).Where(Valid).ToArray();
                if (outlines.Length == 0) { continue; }
                Cave? cave = stationary && breakable
                    ? caveAreas.FirstOrDefault(area => area.Passages.Any(passage => passage.Contains(offset))) : null;
                // Ice spires are the only fixed, breakable walls stock places outside caves.
                moving.Add(new MovingWall(wall, parts[0], outlines, offset, cave, stationary && breakable && cave is null));
            }
        }
        Polygon[] terrain = cells.Where(cell => cellBody.GetValue(cell) is not null)
            .Select(cell => ReadPolygon(cell, Vector2.Zero)).Where(Valid).ToArray();
        BiomeLook look = BiomeLook.For(level);
        var (cards, hazards) = ReadObjects(level, look);
        return new Landscape((string)seed.GetValue(level)!, (Vector2)start.GetValue(level)! / units,
            look, terrain, caveAreas, moving.ToArray(), cards, hazards);
    }

    private Cave[] ReadCaves(object level)
    {
        if (caves is null || caveStart is null || caveTunnels is null || caveTunnelCells is null) { return []; }
        var result = new List<Cave>();
        foreach (object cave in Entries(caves.GetValue(level)))
        {
            var mouth = (Point)caveStart.GetValue(cave)!;
            Polygon[] passages = Entries(caveTunnels.GetValue(cave))
                .SelectMany(tunnel => Entries(caveTunnelCells.GetValue(tunnel)))
                .Distinct(ReferenceEqualityComparer.Instance)
                .Select(cell => ReadPolygon(cell, Vector2.Zero)).Where(Valid).ToArray();
            if (passages.Length == 0) { continue; }
            string? name = caveParameters?.GetValue(cave) is { } parameters ? caveName?.GetValue(parameters) as string : null;
            bool icy = name is "icecave" or "fallbackcave";
            result.Add(new Cave(mouth.ToVector2() / units, passages, icy));
        }
        return result.ToArray();
    }

    /// <summary>
    /// The level's water drift in metres per second: the stock <c>WaterParticleVelocity</c> that moves vanilla's
    /// 2D water specks (display units per second, world Y up). Zero when this build doesn't have it.
    /// </summary>
    internal Vector2 WaterCurrent(object level)
    {
        object? parameters = AccessTools.Property(level.GetType(), "GenerationParams")?.GetValue(level);
        if (parameters is null) { return Vector2.Zero; }
        Type type = parameters.GetType();
        object? value = AccessTools.Property(type, "WaterParticleVelocity")?.GetValue(parameters)
            ?? AccessTools.Field(type, "WaterParticleVelocity")?.GetValue(parameters);
        return value is Vector2 velocity ? velocity / units : Vector2.Zero;
    }

    internal bool Destroyed(object wall) => wallDestroyed?.DeclaringType?.IsInstanceOfType(wall) == true &&
        wallDestroyed.GetValue(wall) is true;

    internal float DamageRatio(object wall) => wallHealth?.GetValue(wall) is float health && health > 0f &&
        wallDamage?.GetValue(wall) is float damage ? Math.Clamp(damage / health, 0f, 1f) : 0f;
    internal Vector2 Position(object cell) => (Vector2)translation.GetValue(cell)! / units;

    private Polygon ReadPolygon(object cell, Vector2 offset)
    {
        Vector2 shift = Position(cell) - offset;
        Segment[] segments = Entries(cellEdges.GetValue(cell)).Select(edge => new Segment(
            (Vector2)point1.GetValue(edge)! / units + shift, (Vector2)point2.GetValue(edge)! / units + shift))
            .Where(edge => Vector2.DistanceSquared(edge.A, edge.B) > 0.000001f).ToArray();
        return new Polygon(segments);
    }

    private (SpriteQuad[], Hazard[]) ReadObjects(object level, BiomeLook look)
    {
        if (objectManager.GetValue(level) is not { } manager) { return ([], []); }
        var result = new List<SpriteQuad>();
        var hazards = new List<Hazard>();
        foreach (object item in Entries(getObjects.Invoke(manager, null)))
        {
            Vector3 stock = (Vector3)objectPosition.GetValue(item)!;
            object prefab = objectPrefab.GetValue(item)!;
            string id = (string)prefabName.GetValue(prefab)!;
            float worldScale = (float)scale.GetValue(item)! / units;
            float angle = -(float)rotation.GetValue(item)!;
            if (HazardMesh.Find(id) is { } kind)
            {
                object? modelSprite = deformableSprite.GetValue(prefab) is { } deformable
                    ? deformableSource.GetValue(deformable) : objectSprite.GetValue(item);
                if (modelSprite is not null && source.GetValue(modelSprite) is Rectangle frame &&
                    frame.Width > 1 && frame.Height > 1 && worldScale > 0f)
                {
                    hazards.Add(new Hazard(item, prefab, id, kind, new Vector2(stock.X, stock.Y) / units,
                        frame, (Vector2)origin.GetValue(modelSprite)!, worldScale, angle, hideWhenBroken.GetValue(prefab) is true));
                }
                continue;
            }
            // Positive stock depth is the far parallax layer. Gameplay objects occupy the middle and front layers.
            if (stock.Z < 0.01f || objectSprite.GetValue(item) is not { } sprite ||
                texture.GetValue(sprite) is not Texture2D { IsDisposed: false } atlas) { continue; }
            var bounds = (Rectangle)source.GetValue(sprite)!;
            if (bounds.Width <= 0 || bounds.Height <= 0) { continue; }
            float depth = Math.Clamp(7f + stock.Z / units * 0.7f, 7f, 52f);
            var position = new Vector3(stock.X / units, stock.Y / units, -depth);
            result.Add(new SpriteQuad(new RoomSprite(atlas, bounds), (Vector2)origin.GetValue(sprite)!, new(worldScale),
                position, Vector3.UnitX, angle, (SpriteEffects)flip.GetValue(sprite)!,
                // Unlit, so darker than the rock's lit faces to sit in the same deep water.
                look.CardTint));
        }
        return (result.ToArray(), hazards.ToArray());
    }

    internal HazardMesh.State HazardState(Hazard hazard)
    {
        if (hazard.HideWhenBroken && objectHealth.GetValue(hazard.Object) is float health && health <= 0f)
        {
            return HazardMesh.State.Hidden;
        }
        if (hazard.Kind == HazardMesh.Kind.Bulb && !ReferenceEquals(activePrefab.GetValue(hazard.Object), hazard.Prefab))
        {
            return HazardMesh.State.Spent;
        }
        if (hazard.Kind is HazardMesh.Kind.IceShard or HazardMesh.Kind.CrystalShard &&
            (objectSprite.GetValue(hazard.Object) is not { } sprite ||
                source.GetValue(sprite) is Rectangle { Width: <= 1, Height: <= 1 }))
        {
            return HazardMesh.State.Hidden;
        }
        return HazardMesh.State.Intact;
    }

    private static bool Valid(Polygon polygon) => polygon.Edges.Length > 2;
    private static IEnumerable<object> Entries(object? value) => value is IEnumerable list ? list.Cast<object>() : [];
    private static PropertyInfo Property(Type type, string name) =>
        AccessTools.Property(type, name) ?? throw new MissingMemberException(type.FullName, name);
    private static FieldInfo Field(Type type, string name) =>
        AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);

    internal sealed record Landscape(string Seed, Vector2 Start, BiomeLook Look, Polygon[] Terrain, Cave[] Caves,
        MovingWall[] Moving, SpriteQuad[] Cards, Hazard[] Hazards);
    internal sealed record Hazard(object Object, object Prefab, string Identifier, HazardMesh.Kind Kind, Vector2 Position,
        Rectangle Frame, Vector2 Pivot, float Scale, float Angle, bool HideWhenBroken);
    internal sealed record Cave(Vector2 Mouth, Polygon[] Passages, bool Icy = false);
    internal sealed record MovingWall(object Wall, object Cell, Polygon[] Outlines, Vector2 InitialPosition, Cave? Cave, bool Spire = false);

    internal readonly record struct Segment(Vector2 A, Vector2 B)
    {
        internal float DistanceSquared(Vector2 point)
        {
            Vector2 delta = B - A;
            float t = Math.Clamp(Vector2.Dot(point - A, delta) / delta.LengthSquared(), 0f, 1f);
            return Vector2.DistanceSquared(point, A + delta * t);
        }
    }

    internal sealed class Polygon
    {
        internal Segment[] Edges { get; }
        internal Vector2 Min { get; }
        internal Vector2 Max { get; }

        internal Polygon(Segment[] edges)
        {
            Edges = edges;
            if (edges.Length == 0) { return; }
            Min = Max = edges[0].A;
            foreach (Segment edge in edges)
            {
                Min = Vector2.Min(Min, Vector2.Min(edge.A, edge.B));
                Max = Vector2.Max(Max, Vector2.Max(edge.A, edge.B));
            }
        }

        internal bool Contains(Vector2 p)
        {
            if (p.X < Min.X || p.X > Max.X || p.Y < Min.Y || p.Y > Max.Y) { return false; }
            bool inside = false;
            foreach (Segment edge in Edges)
            {
                if ((edge.A.Y > p.Y) != (edge.B.Y > p.Y) &&
                    p.X < edge.A.X + (p.Y - edge.A.Y) * (edge.B.X - edge.A.X) / (edge.B.Y - edge.A.Y))
                {
                    inside = !inside;
                }
            }
            return inside;
        }
    }
}
