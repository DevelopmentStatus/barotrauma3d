using System.Collections;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Ballast flora built in 3D from the game's own branch data every frame.
/// <para>
/// The stock <c>BallastFloraBehavior</c> lives on a hull (the infected ballast pump's) and grows a 2D grid of 32-unit
/// branch tiles out from a root, each tile knowing the branch it grew from. Vanilla draws the tiles from a branch
/// atlas (scaled by each tile's VineStep), a burned overlay tinted by damage, and leaf and flower sprites; until the
/// plant has <c>HasBrokenThrough</c> (more than BreakthroughPoint branches) only "hidden" flower bulges show through
/// the wall.
/// </para>
/// <para>
/// Here, like the wires, the plant lies on the back wall. Each tile is joined to its parent by a three-sided stem
/// prism (thicker the more of the plant it carries, grown out from the parent by the tile's VineStep), standing a
/// little off the wall. The root is a swollen bulb, and the decorative root growth round it are thick tendrils. Root
/// parts take the prefab's RootColor. Damage (the tile's HealthColor) chars the stems and swaps leaves and flowers to
/// the stock damaged sprites. Leaves lie on the wall, slightly tilted; flowers face the room and pulse like vanilla's.
/// </para>
/// </summary>
internal sealed class BallastFloraMesh
{
    private const float WallGap = 0.02f;
    private static readonly Vector3 Charred = new(0.11f, 0.08f, 0.06f);

    private readonly PlantMesh stems;
    private readonly Func<object?, IEnumerable> entityList;
    private readonly Func<object?, object?> parentHull, hullSubmarine, branchAtlas;
    private readonly Func<object?, Vector2> hullDraw, offset;
    private readonly Func<object?, IList> branches, flowerSprites, damagedFlowerSprites, hiddenFlowerSprites, leafSprites, damagedLeafSprites;
    private readonly Func<object?, bool> brokenThrough, isRoot, isRootGrowth, removed;
    private readonly Func<object?, float> branchScale, flowerScale, leafScale, health, maxHealth, pulse, vineStep, flowerStep;
    private readonly Func<object?, Color> rootColor, healthColor;
    private readonly Func<object?, object?> parentBranch;
    private readonly Func<object?, Vector2> branchPosition;
    private readonly Func<object?, Vector2>? shake;
    private readonly Func<object?, object> flowerConfig, leafConfig;
    private readonly Func<object?, int> variant;
    private readonly Func<object?, float> configScale, configRotation;
    private readonly Func<object?, Texture2D?> spriteTexture;
    private readonly Func<object?, object?> spriteFile;
    private Func<Vector2, (Vector3 At, Vector3 Normal)?> wrap = _ => null;
    private readonly Dictionary<Texture2D, Vector3> atlasColours = new(ReferenceEqualityComparer.Instance);

    // Per-frame scratch.
    private readonly Dictionary<object, int> index = new(ReferenceEqualityComparer.Instance);
    private readonly List<object> tiles = [];
    private int[] parents = [], carried = [], depth = [];
    private Vector3[] at = [], grown = [];
    private Vector3[] baseAt = [], normal = [];
    private Vector2[] flat = [];
    private float[] lift = [];
    private bool[] done = [];

    /// <summary>Branch tiles drawn in the last frame, for the status line.</summary>
    internal int Drawn { get; private set; }

    /// <summary>Of those, tiles lying on a prop model in front of the wall.</summary>
    internal int Climbing { get; private set; }

    internal BallastFloraMesh(PlantMesh stems, Assembly game)
    {
        Type Get(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type behavior = Get("MapCreatures.Behavior.BallastFloraBehavior"), branch = Get("MapCreatures.Behavior.BallastFloraBranch");
        Type hull = Get("Hull"), tile = Get("Items.Components.VineTile"), foliage = Get("Items.Components.FoliageConfig");
        Type sprite = Get("Sprite");
        this.stems = stems;
        entityList = PlantMesh.Bind<IEnumerable>(behavior, "EntityList");
        parentHull = PlantMesh.Bind<object?>(behavior, "Parent");
        offset = PlantMesh.Bind<Vector2>(behavior, "Offset");
        branches = PlantMesh.Bind<IList>(behavior, "Branches");
        brokenThrough = PlantMesh.Bind<bool>(behavior, "HasBrokenThrough");
        branchScale = PlantMesh.Bind<float>(behavior, "BaseBranchScale");
        flowerScale = PlantMesh.Bind<float>(behavior, "BaseFlowerScale");
        leafScale = PlantMesh.Bind<float>(behavior, "BaseLeafScale");
        rootColor = PlantMesh.Bind<Color>(behavior, "RootColor");
        branchAtlas = PlantMesh.Bind<object?>(behavior, "branchAtlas");
        flowerSprites = PlantMesh.Bind<IList>(behavior, "FlowerSprites");
        damagedFlowerSprites = PlantMesh.Bind<IList>(behavior, "DamagedFlowerSprites");
        hiddenFlowerSprites = PlantMesh.Bind<IList>(behavior, "HiddenFlowerSprites");
        leafSprites = PlantMesh.Bind<IList>(behavior, "LeafSprites");
        damagedLeafSprites = PlantMesh.Bind<IList>(behavior, "DamagedLeafSprites");
        hullDraw = PlantMesh.Bind<Vector2>(hull, "DrawPosition");
        hullSubmarine = PlantMesh.Bind<object?>(hull, "Submarine");
        parentBranch = PlantMesh.Bind<object?>(branch, "ParentBranch");
        isRoot = PlantMesh.Bind<bool>(branch, "IsRoot");
        isRootGrowth = PlantMesh.Bind<bool>(branch, "IsRootGrowth");
        removed = PlantMesh.Bind<bool>(branch, "Removed");
        health = PlantMesh.Bind<float>(branch, "Health");
        maxHealth = PlantMesh.Bind<float>(branch, "MaxHealth");
        pulse = PlantMesh.Bind<float>(branch, "Pulse");
        // Client-only (the damage shake); a build without it just doesn't shake.
        try { shake = PlantMesh.Bind<Vector2>(branch, "ShakeAmount"); } catch (MissingMemberException) { shake = null; }
        branchPosition = PlantMesh.Bind<Vector2>(tile, "Position");
        vineStep = PlantMesh.Bind<float>(tile, "VineStep");
        flowerStep = PlantMesh.Bind<float>(tile, "FlowerStep");
        healthColor = PlantMesh.Bind<Color>(tile, "HealthColor");
        flowerConfig = PlantMesh.Bind<object>(tile, "FlowerConfig");
        leafConfig = PlantMesh.Bind<object>(tile, "LeafConfig");
        variant = PlantMesh.Bind<int>(foliage, "Variant");
        configScale = PlantMesh.Bind<float>(foliage, "Scale");
        configRotation = PlantMesh.Bind<float>(foliage, "RotationRad");
        spriteTexture = PlantMesh.Bind<Texture2D?>(sprite, "Texture");
        spriteFile = PlantMesh.Bind<object?>(sprite, "FilePath");
    }

    /// <summary>
    /// Adds every ballast flora on a ship in the scene as quads. <paramref name="inScene"/> says whether a submarine
    /// is drawn here, <paramref name="local"/> maps world draw positions to the ship's local space, and
    /// <paramref name="nearby"/> culls tiles (in local space) out of view. <paramref name="wrap"/> gives, for a wall point
    /// over or round a back-wall prop, the point on the prop's front, top or side it folds onto and that face's
    /// normal (null on bare wall): the plant wraps over props like paper folded round a box.
    /// </summary>
    internal void Add(Func<object?, bool> inScene, Func<Vector2, Vector2> local, Func<Vector2, bool> nearby,
        Func<Vector2, (Vector3 At, Vector3 Normal)?> wrap, float displayUnits, Action<SpriteQuad> add)
    {
        Drawn = Climbing = 0;
        this.wrap = wrap;
        foreach (object flora in entityList(null))
        {
            if (parentHull(flora) is not { } hull || !inScene(hullSubmarine(hull))) { continue; }
            AddFlora(flora, hullDraw(hull) + offset(flora), local, nearby, 1f / displayUnits, add);
        }
    }

    private void AddFlora(object flora, Vector2 origin, Func<Vector2, Vector2> local, Func<Vector2, bool> nearby, float unit,
        Action<SpriteQuad> add)
    {
        IList list = branches(flora);
        if (!Collect(list, origin, local)) { return; }
        int count = tiles.Count;
        float wall = -ShipInterior.HalfDepth;
        bool open = brokenThrough(flora);

        // Hidden: only the flower bulges pushing through the wall, flush on it.
        if (!open)
        {
            IList hidden = hiddenFlowerSprites(flora);
            for (int i = 0; i < count; i++)
            {
                object tile = tiles[i];
                Vector2 xy = new(at[i].X, at[i].Y);
                if (!nearby(xy)) { continue; }
                (Vector3 right, Vector3 up) = Basis(normal[i]);
                object config = flowerConfig(tile);
                int v = variant(config);
                if (v < 0 || v >= hidden.Count) { continue; }
                float scale = flowerScale(flora) * configScale(config) * flowerStep(tile) * unit;
                stems.Foliage(hidden[v]!, baseAt[i] + normal[i] * (0.006f + Layer(i)), right, up,
                    -configRotation(config), scale, Color.White, add);
                Drawn++;
            }
            return;
        }

        // Grown positions: a child reaches out from its parent by its VineStep, parents first.
        for (int i = 0; i < count; i++) { done[i] = false; }
        for (int i = 0; i < count; i++) { Grow(i); }

        float thickness = Math.Clamp(branchScale(flora) / 0.5f, 0.5f, 2f);
        Color root = rootColor(flora);
        Vector3 stem = AtlasColour(branchAtlas(flora));
        float Radius(int i) => thickness * (0.016f + 0.03f * MathF.Sqrt(carried[i] / (float)count));

        for (int i = 0; i < count; i++)
        {
            object tile = tiles[i];
            Vector3 p = grown[i];
            bool rootPart = isRoot(tile) || isRootGrowth(tile);
            if (!nearby(new Vector2(p.X, p.Y))) { continue; }
            Drawn++;
            Vector3 n = normal[i];
            if (n != Vector3.UnitZ || baseAt[i].Z > wall + 0.001f) { Climbing++; }
            (Vector3 faceRight, Vector3 faceUp) = Basis(n);
            // The grown point on its surface (the stem stands lift[i] off it).
            Vector3 onSurface = p - n * lift[i];
            float damage = healthColor(tile).A / 255f;
            Color tint = StemTint(stem, rootPart ? root : Color.White, damage);

            if (isRoot(tile))
            {
                // The swollen root: a fat knot standing out of the wall with short lobes round it.
                float bulb = thickness * 0.075f;
                stems.Prism(onSurface, onSurface + n * bulb * 2.2f, bulb, tint, faceUp, add);
                for (int lobe = 0; lobe < 5; lobe++)
                {
                    float angle = MathHelper.TwoPi * (lobe + PlantMesh.Hash(new Vector2(lobe, 1), 21) * 0.5f) / 5f;
                    Vector3 outward = (faceRight * MathF.Cos(angle) + faceUp * MathF.Sin(angle)) * bulb * 1.6f;
                    Vector3 from = onSurface + n * bulb * 1.1f;
                    stems.Prism(from, from + outward - n * bulb * 0.6f, bulb * 0.55f, tint, n, add);
                }
            }
            else if (parents[i] >= 0)
            {
                int parent = parents[i];
                float r = (Radius(i) + Radius(parent)) * 0.5f * (isRootGrowth(tile) ? 1.25f : 1f);
                bool flatJoin = n == Vector3.UnitZ && normal[parent] == Vector3.UnitZ;
                if (vineStep(tile) > 0.01f) { Stem(grown[parent], p, r, tint, n, flatJoin, add); }
            }

            float step = flowerStep(tile);
            if (step <= 0.01f) { continue; }
            float damaged = damage > 0.5f ? 1f : 0f;
            Color foliageTint = rootPart ? root : Color.White;

            object leaf = leafConfig(tile);
            int leafVariant = variant(leaf);
            IList leaves = damaged > 0f && damagedLeafSprites(flora).Count > leafVariant ? damagedLeafSprites(flora) : leafSprites(flora);
            if (leafVariant >= 0 && leafVariant < leaves.Count)
            {
                float scale = leafScale(flora) * configScale(leaf) * step * unit;
                // Lying on its surface, tipped a little so leaves overlap like scales; lifted so the low edge stays off it.
                float tilt = (PlantMesh.Hash(Cell(i), 11) - 0.5f) * 0.4f;
                Vector3 up = Vector3.Normalize(faceUp * MathF.Cos(tilt) + n * MathF.Sin(tilt));
                float leafLift = MathF.Abs(MathF.Sin(tilt)) * scale * 128f + 0.03f + Layer(i);
                stems.Foliage(leaves[leafVariant]!, onSurface + n * leafLift, faceRight, up,
                    -configRotation(leaf), scale, foliageTint, add);
            }

            object flower = flowerConfig(tile);
            int flowerVariant = variant(flower);
            IList flowers = damaged > 0f && damagedFlowerSprites(flora).Count > flowerVariant ? damagedFlowerSprites(flora) : flowerSprites(flora);
            if (flowerVariant >= 0 && flowerVariant < flowers.Count)
            {
                float scale = flowerScale(flora) * configScale(flower) * step * pulse(tile) * unit;
                // Bulbs stand off the stems and face out from their surface.
                stems.Foliage(flowers[flowerVariant]!, p + n * (0.05f + Layer(i)), faceRight, faceUp,
                    -configRotation(flower), scale, foliageTint, add);
            }
        }
    }

    /// <summary>The live branches with their parents, wall positions and how much of the plant each one carries.</summary>
    private bool Collect(IList list, Vector2 origin, Func<Vector2, Vector2> local)
    {
        tiles.Clear();
        index.Clear();
        foreach (object branch in list)
        {
            if (removed(branch) || index.ContainsKey(branch)) { continue; }
            index[branch] = tiles.Count;
            tiles.Add(branch);
        }
        int count = tiles.Count;
        if (count == 0) { return false; }
        if (parents.Length < count)
        {
            int size = count * 2;
            parents = new int[size];
            carried = new int[size];
            depth = new int[size];
            at = new Vector3[size];
            grown = new Vector3[size];
            done = new bool[size];
            baseAt = new Vector3[size];
            normal = new Vector3[size];
            flat = new Vector2[size];
            lift = new float[size];
        }
        float wall = -ShipInterior.HalfDepth;
        for (int i = 0; i < count; i++)
        {
            object tile = tiles[i];
            parents[i] = parentBranch(tile) is { } p && index.TryGetValue(p, out int pi) && pi != i ? pi : -1;
            carried[i] = 1;
            Vector2 world = origin + branchPosition(tile) + (shake?.Invoke(tile) ?? Vector2.Zero);
            Vector2 xy = local(world);
            flat[i] = xy;
            // Folded onto a prop's front, top or side where one stands under or beside the tile.
            (baseAt[i], normal[i]) = wrap(xy) is { } folded && folded.At.Z > wall ? folded : (new Vector3(xy, wall), Vector3.UnitZ);
            at[i] = baseAt[i];
        }
        // Depth from the root (parent chains are short trees, but guard against a loop).
        for (int i = 0; i < count; i++)
        {
            int d = 0;
            for (int j = parents[i]; j >= 0 && d <= count; j = parents[j]) { d++; }
            depth[i] = d;
        }
        // Carried tiles: deepest first, each adds itself and what it carries to its parent.
        var order = Enumerable.Range(0, count).OrderByDescending(i => depth[i]);
        foreach (int i in order)
        {
            if (parents[i] >= 0) { carried[parents[i]] += carried[i]; }
        }
        // Off the wall: thicker stems stand further out, with a little relief per tile.
        for (int i = 0; i < count; i++)
        {
            lift[i] = WallGap + 0.03f * MathF.Sqrt(carried[i] / (float)count) + PlantMesh.Hash(Cell(i), 5) * 0.015f;
            at[i] = baseAt[i] + normal[i] * lift[i];
        }
        return true;
    }

    /// <summary>
    /// A stem between two tiles. Where one lies on a prop and the other on the wall (or a lower prop), it climbs the
    /// prop's side: straight out from the lower tile to the upper one's depth, then across onto it.
    /// </summary>
    private void Stem(Vector3 a, Vector3 b, float radius, Color tint, Vector3 facing, bool flatJoin, Action<SpriteQuad> add)
    {
        // Tiles folded round a prop already follow its faces; only a jump between two flat surfaces needs a knee.
        if (!flatJoin || MathF.Abs(a.Z - b.Z) < 0.08f)
        {
            stems.Prism(a, b, radius, tint, facing, add);
            return;
        }
        (Vector3 low, Vector3 high) = a.Z < b.Z ? (a, b) : (b, a);
        // The knee stands just off the prop's side, a little towards the upper tile.
        Vector3 knee = new(Vector2.Lerp(new Vector2(low.X, low.Y), new Vector2(high.X, high.Y), 0.15f), high.Z);
        Vector2 across = new(high.X - low.X, high.Y - low.Y);
        Vector3 side = across.LengthSquared() > 1e-6f ? new Vector3(-Vector2.Normalize(across), 0f) : Vector3.UnitY;
        stems.Prism(low, knee, radius, tint, side, add);
        stems.Prism(knee, high, radius, tint, Vector3.UnitZ, add);
    }

    private void Grow(int i)
    {
        if (done[i]) { return; }
        done[i] = true;
        int parent = parents[i];
        if (parent < 0) { grown[i] = at[i]; return; }
        Grow(parent);
        float step = Math.Clamp(vineStep(tiles[i]), 0f, 1f);
        grown[i] = grown[parent] + (at[i] - at[parent]) * step;
    }

    private Vector2 Cell(int i) => new(MathF.Round(flat[i].X * 10f), MathF.Round(flat[i].Y * 10f));

    /// <summary>The right and up directions of a sprite card lying on a face with this normal.</summary>
    private static (Vector3 Right, Vector3 Up) Basis(Vector3 n) =>
        MathF.Abs(n.Y) > 0.7f ? (Vector3.UnitX, -Vector3.UnitZ)
        : MathF.Abs(n.X) > 0.7f ? (Vector3.UnitZ, Vector3.UnitY)
        : (Vector3.UnitX, Vector3.UnitY);

    /// <summary>A small per-tile depth step so overlapping leaves and flowers don't flicker against each other.</summary>
    private float Layer(int i) => PlantMesh.Hash(Cell(i), 17) * 0.008f;

    /// <summary>The stem colour: the branch atlas's opaque pixels, tinted, charred towards black-brown by damage.</summary>
    private static Color StemTint(Vector3 stem, Color tint, float damage)
    {
        Vector3 colour = stem * tint.ToVector3();
        colour = Vector3.Lerp(colour, Charred, Math.Clamp(damage, 0f, 1f) * 0.85f);
        return new Color(Vector3.Clamp(colour, Vector3.Zero, Vector3.One)) { A = 255 };
    }

    private Vector3 AtlasColour(object? atlas)
    {
        // Fallback: the stock branch art's fleshy olive-brown.
        var fallback = new Vector3(0.55f, 0.42f, 0.32f);
        if (atlas is null || spriteTexture(atlas) is not { IsDisposed: false } texture) { return fallback; }
        if (atlasColours.TryGetValue(texture, out Vector3 cached)) { return cached; }
        // The stem texture averages about 0.85 (see PlantMesh.StemTexture), so a face's middle shows this colour.
        Vector3 colour = stems.AverageColour(texture, texture.Bounds, spriteFile(atlas)) is { } average
            ? Vector3.Clamp(average / 0.85f, Vector3.Zero, Vector3.One) : fallback;
        atlasColours[texture] = colour;
        return colour;
    }
}
