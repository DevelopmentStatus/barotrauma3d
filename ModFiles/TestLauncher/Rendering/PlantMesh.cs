using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// The plant growing in a planter, built in 3D from the game's own vine data every frame.
/// <para>
/// The stock <c>Growable</c> grows a 2D grid of 32-unit vine tiles out from a stem tile, each joined to its
/// neighbours on up to four sides. Here each join is a three-sided prism from the parent tile's centre towards the
/// child's (shortened while the child grows), thicker the more of the plant it carries. A short trunk joins the stem
/// tile to the soil, with a few surface roots. Tiles step a little in depth (from a hash of their grid position), so
/// the plant fills out round the pot and stays the same every frame.
/// </para>
/// <para>
/// Leaves and flowers use the stock leaf and flower sprites at vanilla's size, tint and rotation: each leaf is two
/// crossed upright quads, each flower one quad turned towards the room. All quads are alpha-tested.
/// </para>
/// </summary>
internal sealed class PlantMesh : IDisposable
{
    private const int StemFaces = 3;

    private readonly Type planterType;
    private readonly Func<object?, IEnumerable> components;
    private readonly Func<object?, Array> seeds;
    private readonly Func<object?, IDictionary> slots;
    private readonly Func<object?, Vector2> slotOffset;
    private readonly Func<object?, IList> vines, leafSprites, flowerSprites;
    private readonly Func<object?, object?> vineAtlas, decayAtlas;
    private readonly Func<object?, Color> leafTint, vineTint, flowerTint, deadTint, healthColor;
    private readonly Func<object?, float> baseLeafScale, baseFlowerScale, vineScale, vineStep, flowerStep;
    private readonly Func<object?, bool> decayed;
    private readonly Func<object?, Vector2> tilePosition;
    private readonly Func<object?, object> tileSides, flowerConfig, leafConfig;
    private readonly Func<object?, int> tileSize, variant;
    private readonly Func<object?, float> configRotation, configScale;
    private readonly Func<object?, Texture2D?> spriteTexture;
    private readonly Func<object?, Rectangle> spriteSource;
    private readonly Func<object?, Vector2> spriteOrigin;
    private readonly Func<object?, object?> spriteFile, contentPathValue;
    private readonly GraphicsDevice graphics;
    private readonly Texture2D stem;
    private readonly RoomSprite stemSprite;
    /// <summary>Average opaque colour of each leaf sprite (read back once), so stems match the leaf artwork.</summary>
    private readonly Dictionary<(Texture2D, Rectangle), Vector3?> leafColours = [];

    // Per-frame scratch.
    private readonly List<Node> nodes = [];
    private readonly Dictionary<(int X, int Y), int> byCell = [];
    private readonly Queue<int> queue = new();
    private readonly List<int> order = [];
    private Surface[] surfaces = [];
    private float[] lean = [], pathLength = [];

    /// <summary>What a vine tile grows on: the open room round the pot, a wall, or the ceiling.</summary>
    private enum Surface { Air, Wall, FarWall, Ceiling }

    private struct Node
    {
        internal object Tile;
        internal Vector2 Cell;
        internal int Parent, Depth, Carried;
        internal Vector3 At;
    }

    internal PlantMesh(GraphicsDevice graphics, Assembly game)
    {
        Type Get(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type item = Get("Item"), sprite = Get("Sprite");
        planterType = Get("Items.Components.Planter");
        Type growable = Get("Items.Components.Growable"), tile = Get("Items.Components.VineTile");
        Type slot = Get("Items.Components.PlantSlot"), foliage = Get("Items.Components.FoliageConfig");
        components = Bind<IEnumerable>(item, "Components");
        seeds = Bind<Array>(planterType, "GrowableSeeds");
        slots = Bind<IDictionary>(planterType, "PlantSlots");
        slotOffset = Bind<Vector2>(slot, "Offset");
        vines = Bind<IList>(growable, "Vines");
        leafSprites = Bind<IList>(growable, "LeafSprites");
        flowerSprites = Bind<IList>(growable, "FlowerSprites");
        vineAtlas = Bind<object?>(growable, "VineAtlas");
        decayAtlas = Bind<object?>(growable, "DecayAtlas");
        leafTint = Bind<Color>(growable, "LeafTint");
        vineTint = Bind<Color>(growable, "VineTint");
        flowerTint = Bind<Color>(growable, "FlowerTint");
        deadTint = Bind<Color>(growable, "DeadTint");
        baseLeafScale = Bind<float>(growable, "BaseLeafScale");
        baseFlowerScale = Bind<float>(growable, "BaseFlowerScale");
        vineScale = Bind<float>(growable, "VineScale");
        decayed = Bind<bool>(growable, "Decayed");
        tilePosition = Bind<Vector2>(tile, "Position");
        tileSides = Bind<object>(tile, "Sides");
        flowerConfig = Bind<object>(tile, "FlowerConfig");
        leafConfig = Bind<object>(tile, "LeafConfig");
        healthColor = Bind<Color>(tile, "HealthColor");
        vineStep = Bind<float>(tile, "VineStep");
        flowerStep = Bind<float>(tile, "FlowerStep");
        tileSize = Bind<int>(tile, "Size");
        variant = Bind<int>(foliage, "Variant");
        configRotation = Bind<float>(foliage, "Rotation");
        configScale = Bind<float>(foliage, "Scale");
        spriteTexture = Bind<Texture2D?>(sprite, "Texture");
        spriteSource = Bind<Rectangle>(sprite, "SourceRect");
        spriteOrigin = Bind<Vector2>(sprite, "Origin");
        spriteFile = Bind<object?>(sprite, "FilePath");
        contentPathValue = Bind<object?>(Get("ContentPath"), "Value");
        this.graphics = graphics;
        stem = StemTexture(graphics);
        stemSprite = new RoomSprite(stem, new Rectangle(0, 0, stem.Width, stem.Height));
    }

    /// <summary>
    /// Adds the item's plants as quads. <paramref name="soil"/> is the soil centre and <paramref name="wallZ"/> the depth
    /// of the wall the pot stands against, both in the ship's local space; <paramref name="roomward"/> is +1 when the
    /// room lies towards +Z from that wall (the back wall) and -1 on the front wall. <paramref name="room"/> is the room
    /// the pot stands in (its floor and ceiling), when known. Returns the textures of
    /// the stock plant layers (vines, decay overlay, leaves, flowers) the caller should no longer draw flat, or null
    /// when the item has no planter.
    /// </summary>
    internal HashSet<Texture2D>? Add(object item, Vector2 drawPosition, Func<Vector2, Vector2> local, Vector3 soil, float wallZ,
        float roomward, RoomRect? room, float displayUnits, Action<SpriteQuad> add)
    {
        object? planter = null;
        foreach (object component in components(item))
        {
            if (planterType.IsInstanceOfType(component)) { planter = component; break; }
        }
        if (planter is null) { return null; }
        var skip = new HashSet<Texture2D>(ReferenceEqualityComparer.Instance);
        Array growables = seeds(planter);
        IDictionary plantSlots = slots(planter);
        for (int i = 0; i < growables.Length; i++)
        {
            if (growables.GetValue(i) is not { } growable) { continue; }
            Vector2 offset = plantSlots.Contains(i) ? slotOffset(plantSlots[i]) : Vector2.Zero;
            AddPlant(growable, drawPosition + offset, local, soil, wallZ, roomward, room, displayUnits, add, skip);
        }
        return skip;
    }

    private void AddPlant(object growable, Vector2 basePosition, Func<Vector2, Vector2> local, Vector3 soil, float wallZ,
        float roomward, RoomRect? room, float displayUnits, Action<SpriteQuad> add, HashSet<Texture2D> skip)
    {
        foreach (object? atlas in new[] { vineAtlas(growable), decayAtlas(growable) })
        {
            if (atlas is not null && spriteTexture(atlas) is { } texture) { skip.Add(texture); }
        }
        IList leaves = leafSprites(growable), flowers = flowerSprites(growable);
        foreach (object sprite in leaves) { if (spriteTexture(sprite) is { } t) { skip.Add(t); } }
        foreach (object sprite in flowers) { if (spriteTexture(sprite) is { } t) { skip.Add(t); } }

        if (!BuildGraph(vines(growable), basePosition, local)) { return; }
        bool dead = decayed(growable);
        Color stemTint = StemColour(growable, leaves, dead);
        float unit = 1f / displayUnits;
        float cell = tileSize(null) * unit;
        float thickness = Math.Clamp(vineScale(growable) / 0.25f, 0.5f, 2f);

        // The stock tiles sit on a 32-unit grid; nudge each (but the stem) within its cell so branches bend.
        for (int i = 1; i < nodes.Count; i++)
        {
            Node node = nodes[i];
            node.At.X += (Hash(node.Cell, 3) - 0.5f) * 0.6f * cell;
            node.At.Y += (Hash(node.Cell, 4) - 0.5f) * 0.5f * cell;
            nodes[i] = node;
        }

        PlaceInSphere(soil, wallZ, roomward, room, cell);

        // Grown positions: a child reaches out from its parent by its VineStep.
        var grown = new Vector3[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
        {
            Node node = nodes[i];
            if (node.Parent < 0)
            {
                // The stem tile grows up out of the soil.
                grown[i] = Vector3.Lerp(soil, node.At, Math.Clamp(vineStep(node.Tile), 0.05f, 1f));
                continue;
            }
            Vector3 from = grown[node.Parent];
            grown[i] = from + (node.At - nodes[node.Parent].At) * Math.Clamp(vineStep(node.Tile), 0f, 1f);
        }

        int total = nodes.Count;
        float Radius(int i) => thickness * (0.006f + 0.016f * MathF.Sqrt(nodes[i].Carried / (float)total));

        // Trunk from the soil and surface roots round it.
        float trunk = Radius(0) * 1.15f;
        Color tint0 = StemTint(stemTint, healthColor(nodes[0].Tile));
        var toRoom = new Vector3(0f, 0f, roomward);
        Prism(soil + new Vector3(0f, -0.02f, 0f), grown[0], trunk, tint0, toRoom, add);
        int roots = 3 + (int)(Hash(nodes[0].Cell, 7) * 2f);
        for (int r = 0; r < roots; r++)
        {
            float angle = MathHelper.TwoPi * (r + Hash(new Vector2(r, 3), 5) * 0.6f) / roots;
            float length = (0.05f + 0.04f * Hash(new Vector2(r, 9), 2)) * MathF.Min(1f, 0.4f + vineStep(nodes[0].Tile));
            var outward = new Vector3(MathF.Cos(angle) * length, 0f, MathF.Sin(angle) * length * 0.8f);
            // Arched over the soil: up out of the trunk's foot, then back down into the soil.
            Vector3 knee = soil + outward * 0.5f + new Vector3(0f, 0.012f, 0f);
            Prism(soil + new Vector3(0f, 0.004f, 0f), knee, trunk * 0.55f, tint0, toRoom, add);
            Prism(knee, soil + outward + new Vector3(0f, -0.015f, 0f), trunk * 0.4f, tint0, toRoom, add);
        }

        for (int i = 1; i < nodes.Count; i++)
        {
            Node node = nodes[i];
            if (vineStep(node.Tile) <= 0.01f) { continue; }
            float r = (Radius(i) + Radius(node.Parent)) * 0.5f;
            Prism(grown[node.Parent], grown[i], r, StemTint(stemTint, healthColor(node.Tile)), Facing(surfaces[i], roomward), add);
        }

        // Leaves and flowers at the grown tile centres, at vanilla's sprite scale (sprite px are world units).
        Color leafColour = dead ? deadTint(growable) : leafTint(growable);
        for (int i = 0; i < nodes.Count; i++)
        {
            object tile = nodes[i].Tile;
            float step = flowerStep(tile);
            if (step <= 0.01f) { continue; }
            object leaf = leafConfig(tile);
            int leafVariant = variant(leaf);
            if (leafVariant >= 0 && leafVariant < leaves.Count)
            {
                float scale = baseLeafScale(growable) * configScale(leaf) * step * unit;
                float yaw = (Hash(nodes[i].Cell, 11) - 0.5f) * 1.6f;
                float spin = -configRotation(leaf);
                if (surfaces[i] == Surface.Air)
                {
                    // Two crossed upright cards, the second a little smaller.
                    Foliage(leaves[leafVariant]!, grown[i], Yawed(yaw), Vector3.Up, spin, scale, leafColour, add);
                    Foliage(leaves[leafVariant]!, grown[i], Yawed(yaw + MathHelper.PiOver2), Vector3.Up, spin + 1.3f, scale * 0.85f,
                        leafColour, add);
                }
                else
                {
                    // On a wall or the ceiling: one card flat on the surface, one tipped 40 degrees out from it.
                    Vector3 n = Facing(surfaces[i], roomward), up = surfaces[i] == Surface.Ceiling ? Vector3.UnitZ : Vector3.Up;
                    Foliage(leaves[leafVariant]!, grown[i] + n * 0.015f, Vector3.UnitX, up, spin, scale, leafColour, add);
                    Foliage(leaves[leafVariant]!, grown[i] + n * 0.03f, Vector3.UnitX, Vector3.Normalize(up + n * 0.84f), spin + 1.3f,
                        scale * 0.8f, leafColour, add);
                }
            }
            object flower = flowerConfig(tile);
            int flowerVariant = variant(flower);
            if (!dead && flowerVariant >= 0 && flowerVariant < flowers.Count)
            {
                float scale = baseFlowerScale(growable) * configScale(flower) * step * unit;
                float yaw = (Hash(nodes[i].Cell, 13) - 0.5f) * 1.1f;
                Vector3 n = Facing(surfaces[i], roomward);
                // Flowers face the open room: upright in the air or off a wall, flat under the ceiling.
                (Vector3 right, Vector3 up) = surfaces[i] == Surface.Ceiling ? (Vector3.UnitX, Vector3.UnitZ) : (Yawed(yaw), Vector3.Up);
                Foliage(flowers[flowerVariant]!, grown[i] + n * 0.035f, right, up, -configRotation(flower), scale, flowerTint(growable), add);
            }
        }
    }

    /// <summary>Tiles as a tree rooted at the stem tile, joined through each tile's open sides.</summary>
    private bool BuildGraph(IList tiles, Vector2 basePosition, Func<Vector2, Vector2> local)
    {
        nodes.Clear();
        byCell.Clear();
        if (tiles.Count == 0) { return false; }
        int size = tileSize(null);
        foreach (object tile in tiles)
        {
            Vector2 position = tilePosition(tile);
            var key = ((int)MathF.Round(position.X / size), (int)MathF.Round(position.Y / size));
            if (byCell.ContainsKey(key)) { continue; }
            byCell[key] = nodes.Count;
            Vector2 at = local(basePosition + position);
            nodes.Add(new Node { Tile = tile, Cell = new Vector2(key.Item1, key.Item2), Parent = -2, At = new Vector3(at, 0f) });
        }
        // The stem tile sits at the slot itself.
        int stemIndex = byCell.TryGetValue((0, 0), out int s) ? s : 0;
        if (stemIndex != 0)
        {
            (nodes[0], nodes[stemIndex]) = (nodes[stemIndex], nodes[0]);
            byCell[((int)nodes[0].Cell.X, (int)nodes[0].Cell.Y)] = 0;
            byCell[((int)nodes[stemIndex].Cell.X, (int)nodes[stemIndex].Cell.Y)] = stemIndex;
        }
        order.Clear();
        Node first = nodes[0];
        first.Parent = -1;
        nodes[0] = first;
        queue.Clear();
        queue.Enqueue(0);
        while (queue.Count > 0)
        {
            int index = queue.Dequeue();
            order.Add(index);
            Node node = nodes[index];
            int sides = Convert.ToInt32(tileSides(node.Tile));
            // TileSide: Top = 1, Left = 2, Bottom = 4, Right = 8.
            foreach ((int flag, int dx, int dy) in new[] { (1, 0, 1), (2, -1, 0), (4, 0, -1), (8, 1, 0) })
            {
                if ((sides & flag) == 0 ||
                    !byCell.TryGetValue(((int)node.Cell.X + dx, (int)node.Cell.Y + dy), out int next) || nodes[next].Parent != -2)
                {
                    continue;
                }
                Node child = nodes[next];
                child.Parent = index;
                child.Depth = node.Depth + 1;
                nodes[next] = child;
                queue.Enqueue(next);
            }
        }
        // Tiles not reached (a side flag missing) join the nearest reached tile.
        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].Parent != -2) { continue; }
            int best = 0;
            float bestDistance = float.MaxValue;
            foreach (int j in order)
            {
                float d = Vector2.DistanceSquared(nodes[i].Cell, nodes[j].Cell);
                if (d < bestDistance) { bestDistance = d; best = j; }
            }
            Node orphan = nodes[i];
            orphan.Parent = best;
            orphan.Depth = nodes[best].Depth + 1;
            nodes[i] = orphan;
            order.Add(i);
        }
        // Each tile carries itself and everything beyond it.
        for (int i = 0; i < nodes.Count; i++) { Node n = nodes[i]; n.Carried = 1; nodes[i] = n; }
        for (int k = order.Count - 1; k > 0; k--)
        {
            int i = order[k];
            Node parent = nodes[nodes[i].Parent];
            parent.Carried += nodes[i].Carried;
            nodes[nodes[i].Parent] = parent;
        }
        return true;
    }

    /// <summary>A three-sided prism from <paramref name="a"/> to <paramref name="b"/>, one face turned towards <paramref name="facing"/> (the open side of what it grows on).</summary>
    internal void Prism(Vector3 a, Vector3 b, float radius, Color tint, Vector3 facing, Action<SpriteQuad> add)
    {
        Vector3 along = b - a;
        float length = along.Length();
        if (length < 0.002f || radius <= 0f) { return; }
        along /= length;
        // Overlap the joints a little so the faceted segments read as one stem.
        a -= along * radius * 0.6f;
        length += radius * 0.6f;
        Vector3 side = Vector3.Cross(along, facing);
        if (side.LengthSquared() < 0.0001f) { side = Vector3.Cross(along, Vector3.UnitX); }
        side.Normalize();
        Vector3 front = Vector3.Cross(side, along);
        if (Vector3.Dot(front, facing) < 0f) { front = -front; side = -side; }
        var corners = new Vector3[StemFaces];
        for (int k = 0; k < StemFaces; k++)
        {
            float angle = MathHelper.ToRadians(30f + 120f * k);
            corners[k] = (side * MathF.Cos(angle) + front * MathF.Sin(angle)) * radius;
        }
        Rectangle source = stemSprite.Source;
        // Lit from above and from the open side.
        Vector3 light = Vector3.Normalize(new Vector3(0.25f, 0.8f, 0f) + facing * 0.55f);
        for (int k = 0; k < StemFaces; k++)
        {
            Vector3 c0 = corners[k], c1 = corners[(k + 1) % StemFaces];
            Vector3 width = c1 - c0;
            float w = width.Length();
            Vector3 normal = Vector3.Normalize(c0 + c1);
            float shade = 0.6f + 0.4f * MathF.Max(0f, Vector3.Dot(normal, light));
            var faceTint = new Color(tint.ToVector3() * shade) { A = 255 };
            // Origin at the source's bottom-left: the quad starts at a + c0, across the face, up the stem.
            add(new SpriteQuad(stemSprite, new Vector2(0f, source.Height), new Vector2(w / source.Width, length / source.Height),
                a + c0, width / w, 0f, SpriteEffects.None, faceTint, along));
        }
    }

    internal void Foliage(object sprite, Vector3 at, Vector3 right, Vector3 up, float spin, float scale, Color tint, Action<SpriteQuad> add)
    {
        if (spriteTexture(sprite) is not { IsDisposed: false } texture) { return; }
        Rectangle source = spriteSource(sprite);
        add(new SpriteQuad(new RoomSprite(texture, source), spriteOrigin(sprite), new Vector2(scale), at, right, spin,
            SpriteEffects.None, tint, up));
    }

    private static Vector3 Yawed(float yaw) => new(MathF.Cos(yaw), 0f, MathF.Sin(yaw));

    /// <summary>The open side of what a tile grows on: where its stems' lit face and its leaves point.</summary>
    private static Vector3 Facing(Surface surface, float roomward) => surface switch
    {
        Surface.Ceiling => -Vector3.UnitY,
        Surface.FarWall => new Vector3(0f, 0f, -roomward),
        _ => new Vector3(0f, 0f, roomward),
    };

    /// <summary>
    /// Gives each tile its depth and the surface it grows on. The plant fills a sphere round the pot: a tile at
    /// distance d (in the 2D plane) from the stem, reached along a branch of length L, sits up to
    /// sqrt((1.25 L)^2 - d^2) in front of or behind the pot's centre, moving towards that depth by at most 0.6 of a
    /// tile per tile along its branch. A winding branch spreads further in depth than a straight one, and a tile's
    /// depth never changes once it has grown. Each branch keeps a lean (towards the room or
    /// the wall) inherited from its parent with a small random turn, so branches curve instead of zigzagging. A tile
    /// that would go through a wall lies on it instead (the wall behind the pot, or the far wall for a plant that big).
    /// Tiles at the ceiling lie on it at their depth. Tiles at the floor rest on it.
    /// </summary>
    private void PlaceInSphere(Vector3 soil, float wallZ, float roomward, RoomRect? room, float cell)
    {
        const float WallGap = 0.03f, Spread = 1.25f;
        float half = ShipInterior.HalfDepth;
        float home = roomward > 0f ? -half : half;
        float homeZ = home + roomward * WallGap, farZ = -home - roomward * WallGap;
        float? ceiling = room is { } r ? r.Top - WallGap : null, floor = room is { } f ? f.Bottom + WallGap : null;
        if (surfaces.Length < nodes.Count)
        {
            int size = nodes.Count * 2;
            surfaces = new Surface[size];
            lean = new float[size];
            pathLength = new float[size];
        }
        Vector2 root = new(nodes[0].At.X, nodes[0].At.Y);
        foreach (int i in order)
        {
            Node node = nodes[i];
            var at = new Vector2(node.At.X, node.At.Y);
            if (node.Parent < 0)
            {
                lean[i] = 0f;
                pathLength[i] = 0f;
                surfaces[i] = Surface.Air;
                node.At.Z = soil.Z;
                nodes[i] = node;
                continue;
            }
            int parent = node.Parent;
            Vector2 parentAt = new(nodes[parent].At.X, nodes[parent].At.Y);
            pathLength[i] = pathLength[parent] + Vector2.Distance(at, parentAt);
            // The stem's children pick a lean at random; their branches turn a little from it.
            lean[i] = parent == 0 ? Hash(node.Cell, 1) * 2f - 1f
                : Math.Clamp(lean[parent] + (Hash(node.Cell, 1) - 0.5f) * 0.6f, -1f, 1f);
            float d = Vector2.Distance(at, root), reach = Spread * pathLength[i];
            float target = soil.Z + lean[i] * MathF.Sqrt(MathF.Max(0f, reach * reach - d * d));
            // Towards that depth by at most 0.6 of a tile per tile, so no link becomes a long stick across the room.
            float parentZ = nodes[parent].At.Z, step = 0.6f * cell;
            float z = Math.Clamp(target, parentZ - step, parentZ + step);

            Surface surface = Surface.Air;
            // Beyond a wall: lie on it.
            if ((z - homeZ) * roomward < 0f) { surface = Surface.Wall; z = homeZ; }
            else if ((z - farZ) * roomward > 0f) { surface = Surface.FarWall; z = farZ; }
            // Never through the pot's own back while still in the bush round it.
            if (surface == Surface.Air && d < 0.3f && (z - wallZ) * roomward < 0.02f) { z = wallZ + roomward * 0.02f; }
            if (ceiling is float top && node.At.Y > top - 0.15f)
            {
                surface = Surface.Ceiling;
                node.At.Y = top;
            }
            // The floor: tiles that reach it rest on it where they are.
            if (floor is float bottom && node.At.Y < bottom) { node.At.Y = bottom; }
            node.At.Z = z;
            nodes[i] = node;
            surfaces[i] = surface;
        }
    }

    /// <summary>
    /// The stem colour: mostly the visible colour of the plant's leaf artwork (its opaque pixels times the leaf
    /// tint), with some of the vine tint over the stock vine atlas's mid-grey. A plant whose stock leaves are dark
    /// twigs (tobacco) gets dark stems; a green one green stems.
    /// </summary>
    private Color StemColour(object growable, IList leaves, bool dead)
    {
        const float textureMean = 0.85f, atlasGrey = 0.42f;
        Vector3 vine = (dead ? deadTint(growable) : vineTint(growable)).ToVector3() * atlasGrey;
        Vector3 leafTotal = Vector3.Zero;
        int count = 0;
        foreach (object sprite in leaves)
        {
            if (spriteTexture(sprite) is not { IsDisposed: false } texture) { continue; }
            if (AverageColour(texture, spriteSource(sprite), spriteFile(sprite)) is { } average) { leafTotal += average; count++; }
        }
        Vector3 colour = vine;
        if (count > 0)
        {
            Vector3 leaf = leafTotal / count * (dead ? deadTint(growable) : leafTint(growable)).ToVector3();
            colour = Vector3.Lerp(vine, leaf, 0.7f);
        }
        return new Color(Vector3.Clamp(colour / textureMean, Vector3.Zero, Vector3.One)) { A = 255 };
    }

    internal Vector3? AverageColour(Texture2D texture, Rectangle source, object? file)
    {
        if (leafColours.TryGetValue((texture, source), out Vector3? cached)) { return cached; }
        Vector3? result = null;
        Texture2D? decoded = null;
        try
        {
            // The game keeps sprite sheets block-compressed on the GPU, so read the pixels from the sheet's PNG.
            Texture2D readable = texture;
            if (texture.Format != SurfaceFormat.Color && file is not null && contentPathValue(file) is string path && File.Exists(path))
            {
                using FileStream stream = File.OpenRead(path);
                readable = decoded = Texture2D.FromStream(graphics, stream);
            }
            Rectangle rect = Rectangle.Intersect(source, readable.Bounds);
            var data = new Color[rect.Width * rect.Height];
            readable.GetData(0, rect, data, 0, data.Length);
            Vector3 sum = Vector3.Zero;
            int n = 0;
            foreach (Color c in data)
            {
                if (c.A < 200) { continue; }   // opaque pixels only: the same colour premultiplied or not
                sum += c.ToVector3();
                n++;
            }
            if (n > 0) { result = sum / n; }
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or NotSupportedException or IOException)
        {
            TestLog.Write($"Plant leaf colour unavailable ({texture.Name}): {exception.Message}");
        }
        finally
        {
            decoded?.Dispose();
        }
        leafColours[(texture, source)] = result;
        return result;
    }

    private static Color StemTint(Color tint, Color health)
    {
        // The stock decay overlay is plain white at an opacity of how dry the plant is (1 - health / max water),
        // fading a speckled overlay over the 2D vine. Here that dryness dulls the stem: towards its own grey, a
        // little paler, never white.
        float dryness = health.A / 255f;
        Vector3 colour = tint.ToVector3();
        float grey = Vector3.Dot(colour, new Vector3(0.299f, 0.587f, 0.114f));
        Vector3 dry = new Vector3(grey * 1.15f + 0.03f);
        return new Color(Vector3.Lerp(colour, dry, dryness * 0.5f)) { A = 255 };
    }

    internal static float Hash(Vector2 cell, int salt)
    {
        unchecked
        {
            uint h = (uint)((int)cell.X * 73856093 ^ (int)cell.Y * 19349663 ^ salt * 83492791);
            h ^= h >> 13;
            h *= 0x5bd1e995;
            h ^= h >> 15;
            return (h & 0xFFFF) / 65535f;
        }
    }

    /// <summary>
    /// A grey bark strip like the stock vine atlas (tinted by the plant's vine colour): dark at both edges of each
    /// face, lit along the middle, with faint lengthwise streaks.
    /// </summary>
    private static Texture2D StemTexture(GraphicsDevice graphics)
    {
        const int width = 16, height = 64;
        var data = new Color[width * height];
        var random = new Random(31);
        var streak = new float[width];
        for (int x = 0; x < width; x++) { streak[x] = (float)random.NextDouble() * 0.12f; }
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float across = (x + 0.5f) / width * 2f - 1f;
                // About the stock atlas's mid-tones: it is tinted by the vine colour and doubled by the lit sprite pass.
                // Averages about 0.85: StemColour divides by that, so a face's middle shows the plant's own colour.
                float value = 0.66f + 0.32f * (1f - across * across) - streak[x] * 0.5f + (float)random.NextDouble() * 0.03f;
                byte v = (byte)Math.Clamp(value * 255f, 0f, 255f);
                data[y * width + x] = new Color(v, v, v, (byte)255);
            }
        }
        var texture = new Texture2D(graphics, width, height, false, SurfaceFormat.Color) { Name = "PlantStem" };
        texture.SetData(data);
        return texture;
    }

    internal static Func<object?, T> Bind<T>(Type type, string name)
    {
        var instance = System.Linq.Expressions.Expression.Parameter(typeof(object), "instance");
        System.Linq.Expressions.Expression member;
        if (AccessTools.Property(type, name) is { GetMethod: { } getter } property)
        {
            member = System.Linq.Expressions.Expression.Property(
                getter.IsStatic ? null : System.Linq.Expressions.Expression.Convert(instance, property.DeclaringType!), property);
        }
        else if (AccessTools.Field(type, name) is { } field)
        {
            member = System.Linq.Expressions.Expression.Field(
                field.IsStatic ? null : System.Linq.Expressions.Expression.Convert(instance, field.DeclaringType!), field);
        }
        else
        {
            throw new MissingMemberException(type.FullName, name);
        }
        return System.Linq.Expressions.Expression.Lambda<Func<object?, T>>(
            System.Linq.Expressions.Expression.Convert(member, typeof(T)), instance).Compile();
    }

    public void Dispose() => stem.Dispose();
}
