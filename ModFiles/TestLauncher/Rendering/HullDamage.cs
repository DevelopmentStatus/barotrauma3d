using System.Collections;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Live structural damage of the main submarine's walls, read from the stock wall sections every frame.
/// <para>
/// The 3D walls and decks are built from hull outlines, not from the wall structures, so damage reaches them through a
/// small texture in the ship lightmap's coordinates (<see cref="LightGrid.Uv(Vector2)"/>): each damaged section paints its
/// rectangle with its damage ratio, in red widened along X (read by the vertical wall planes) and in green widened along Y
/// (read by the floors and ceilings), so the faces on the hull edges, a little inside each room, read it from either side. The shader (Shaders/HullDamage.hlsl) then cracks, chars and cuts the plate like vanilla's
/// damageshader: see-through holes open once a section leaks (10% damage, vanilla's LeakThreshold).
/// </para>
/// </summary>
internal sealed class HullDamage : IDisposable
{
    /// <summary><c>:3d damage on|off</c>: draws the damage on walls, doors and props.</summary>
    internal static bool Enabled { get; set; } = true;

    /// <summary>Damage ratio from which a section has a gap (vanilla Structure.LeakThreshold).</summary>
    internal const float LeakThreshold = 0.1f;
    /// <summary>
    /// Section damage from which the shader can cut through: holes open where 1.55 x damage passes 0.1 at the
    /// stencil's weakest spots (HullDamage.hlsl, Damaged), so a little below <see cref="LeakThreshold"/>.
    /// </summary>
    internal const float HoleThreshold = 0.06f;
    /// <summary>How far from a damaged section holes can show: the front wall's fade-out.</summary>
    internal const float HoleReach = BackReach;

    /// <summary>How far a section's rectangle is widened across the wall, so the faces on both hull edges read it.</summary>
    private const float Reach = 0.45f;

    /// <summary>How far a damaged section's cracks spread over the back and front walls beside it, in metres.</summary>
    private const float BackReach = 1.1f;

    /// <summary>Wear drawn on every wall and deck of a wreck, as a damage ratio: cracks and soot, no holes by itself.</summary>
    internal const float WreckWear = 0.24f;
    private const int MapDivisor = 4;
    private const int StencilSize = 1024;

    private readonly Wall[] walls;
    private readonly float units;
    private readonly Func<object, Array> sections;
    private readonly Func<object, float> maxHealth;
    private readonly Func<object, Rectangle> sectionRect;
    private readonly Func<object, float> sectionDamage;
    private readonly Func<object, object?> sectionGap;
    private readonly Func<object, bool> roomToRoom;
    private readonly MethodInfo? setDamage;
    private readonly object gameScreen;
    private readonly List<Breach> breaches = [];
    private Texture2D? map, stencil;
    private Color[] pixels = [];
    private int mapWidth, mapHeight;
    private long signature = -1;
    private int damagedSections, damagedWalls;
    private float worst;
    private string? stencilFailure;

    /// <summary>A damaged wall section that lets the sea in. <c>Horizontal</c>: a floor or ceiling.</summary>
    internal readonly record struct Breach(Vector2 Centre, bool Horizontal, float Ratio);

    private sealed record Wall(object Structure, bool Horizontal, Array Sections, Vector2 Origin);

    internal HullDamage(Assembly game, IReadOnlyDictionary<object, Vector2> origins, float units, float baseline = 0f)
    {
        this.units = units;
        Baseline = baseline;
        Type TypeOf(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type structure = TypeOf("Structure");
        Type section = TypeOf("WallSection");
        Type gap = TypeOf("Gap");
        Type map = TypeOf("MapEntity");
        sections = Bind<Array>(structure, "Sections");
        maxHealth = Bind<float>(structure, "MaxHealth");
        sectionRect = Bind<Rectangle>(section, "rect");
        sectionDamage = Bind<float>(section, "damage");
        sectionGap = Bind<object?>(section, "gap");
        roomToRoom = Bind<bool>(gap, "IsRoomToRoom");
        Func<object, object?> owner = Bind<object?>(map, "Submarine");
        Func<object, bool> hasBody = Bind<bool>(structure, "HasBody");
        Func<object, bool> platform = Bind<bool>(structure, "IsPlatform");
        Func<object, bool> horizontal = Bind<bool>(structure, "IsHorizontal");
        setDamage = AccessTools.Method(structure, "SetDamage",
            [typeof(int), typeof(float), TypeOf("Character"), typeof(bool), typeof(bool), typeof(bool), typeof(bool)]);
        gameScreen = AccessTools.Field(TypeOf("GameMain"), "GameScreen").GetValue(null)!;

        var list = (IEnumerable)AccessTools.Field(structure, "WallList").GetValue(null)!;
        walls = list.Cast<object>()
            .Select(wall => (Wall: wall, Submarine: owner(wall)))
            .Where(entry => entry.Submarine is not null && origins.ContainsKey(entry.Submarine) && hasBody(entry.Wall) && !platform(entry.Wall))
            .Select(entry => new Wall(entry.Wall, horizontal(entry.Wall), sections(entry.Wall), origins[entry.Submarine!]))
            .Where(wall => wall.Sections.Length > 0)
            .ToArray();
    }

    /// <summary>True when a wall section has damage and the walls and decks should draw with the damage shader.</summary>
    internal bool AnyWalls => Enabled && (damagedSections > 0 || Baseline > 0f) && map is not null;

    /// <summary>Damage every surface shows before its own sections are hit: <see cref="WreckWear"/> for a wreck, else 0.</summary>
    internal float Baseline { get; }

    /// <summary>
    /// Damage ratios by section in lightmap coordinates: red for walls, green for floors and ceilings, blue for the back
    /// and front walls around a damaged section.
    /// </summary>
    internal Texture2D? Map => map;

    /// <summary>The wall-damage stencil (see Shaders/HullDamage.hlsl), or null when it could not be built.</summary>
    internal Texture2D? Stencil => stencil;

    /// <summary>Damaged sections that let the sea in, from the last <see cref="Update"/>.</summary>
    internal IReadOnlyList<Breach> Breaches => breaches;
    private readonly List<RoomRect> holed = [];
    /// <summary>Wall sections damaged enough to show holes; none while a wreck's baseline wear disables holes.</summary>
    internal IReadOnlyList<RoomRect> HoledSections => Enabled && Baseline <= 0f ? holed : [];

    internal int WallCount => walls.Length;

    /// <summary>Reads every wall section and repaints the damage map when any damage changed.</summary>
    internal void Update(GraphicsDevice graphics, LightGrid grid)
    {
        if (stencil is null && stencilFailure is null)
        {
            try { stencil = BuildStencil(graphics); }
            catch (Exception error)
            {
                stencilFailure = error.GetBaseException().Message;
                TestLog.Write($"Hull damage stencil unavailable; damage is not drawn. {error}");
            }
        }

        long hash = 17;
        int count = 0;
        foreach (Wall wall in walls)
        {
            float max = MathF.Max(maxHealth(wall.Structure), 0.001f);
            for (int i = 0; i < wall.Sections.Length; i++)
            {
                float ratio = sectionDamage(wall.Sections.GetValue(i)!) / max;
                if (ratio <= 0.002f) { continue; }
                count++;
                hash = hash * 31 + (int)(ratio * 255f) * 7919 + i;
                hash ^= wall.Structure.GetHashCode();
            }
        }
        int width = Math.Max(64, grid.Width / MapDivisor), height = Math.Max(36, grid.Height / MapDivisor);
        // An undamaged wreck still needs a (blank) map for its overall wear.
        if (count == 0 && (Baseline <= 0f || (signature == 0 && map is not null && mapWidth == width && mapHeight == height)))
        {
            damagedSections = damagedWalls = 0;
            worst = 0f;
            breaches.Clear();
            holed.Clear();
            signature = 0;
            return;
        }
        if (count == 0) { hash = 0; }
        if (hash == signature && map is not null && mapWidth == width && mapHeight == height) { return; }
        signature = hash;
        Repaint(graphics, grid, width, height);
    }

    private void Repaint(GraphicsDevice graphics, LightGrid grid, int width, int height)
    {
        if (map is null || mapWidth != width || mapHeight != height || map.GraphicsDevice != graphics)
        {
            map?.Dispose();
            map = new Texture2D(graphics, width, height, false, SurfaceFormat.Color);
            pixels = new Color[width * height];
            mapWidth = width;
            mapHeight = height;
        }
        Array.Clear(pixels);
        breaches.Clear();
        holed.Clear();
        damagedSections = damagedWalls = 0;
        worst = 0f;
        foreach (Wall wall in walls)
        {
            float max = MathF.Max(maxHealth(wall.Structure), 0.001f);
            bool any = false;
            for (int i = 0; i < wall.Sections.Length; i++)
            {
                object section = wall.Sections.GetValue(i)!;
                float ratio = Math.Clamp(sectionDamage(section) / max, 0f, 1f);
                if (ratio <= 0.002f) { continue; }
                any = true;
                damagedSections++;
                worst = MathF.Max(worst, ratio);
                RoomRect r = Local(wall, section);
                if (ratio >= HoleThreshold) { holed.Add(r); }
                if (ratio >= LeakThreshold && sectionGap(section) is { } gap && !roomToRoom(gap))
                {
                    breaches.Add(new Breach(new Vector2(r.MidX, r.Top - r.Height / 2), wall.Horizontal, ratio));
                }
                // Red (read by the wall planes) is widened along X, green (read by the decks) along Y, whatever the
                // structure's orientation: thick blocks and sloped pieces face both. A thin wall lies outside the hull
                // rectangles, so the planes beside it don't reach its narrow side.
                byte value = (byte)MathF.Round(ratio * 255f);
                Paint(grid, new RoomRect(r.Left - Reach, r.Top, r.Width + 2 * Reach, r.Height), horizontal: false, value);
                Paint(grid, new RoomRect(r.Left, r.Top + Reach, r.Width, r.Height + 2 * Reach), horizontal: true, value);
                // The back and front walls crack around the section too, fading out over BackReach.
                PaintBack(grid, r, value);
            }
            if (any) { damagedWalls++; }
        }
        map.SetData(pixels);
    }

    private void Paint(LightGrid grid, RoomRect r, bool horizontal, byte value)
    {
        Vector2 a = grid.Uv(new Vector2(r.Left, r.Top)), b = grid.Uv(new Vector2(r.Right, r.Bottom));
        int x0 = Math.Clamp((int)MathF.Floor(a.X * mapWidth), 0, mapWidth), x1 = Math.Clamp((int)MathF.Ceiling(b.X * mapWidth), 0, mapWidth);
        int y0 = Math.Clamp((int)MathF.Floor(a.Y * mapHeight), 0, mapHeight), y1 = Math.Clamp((int)MathF.Ceiling(b.Y * mapHeight), 0, mapHeight);
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                ref Color pixel = ref pixels[y * mapWidth + x];
                if (horizontal) { pixel.G = Math.Max(pixel.G, value); }
                else { pixel.R = Math.Max(pixel.R, value); }
                pixel.A = 255;
            }
        }
    }

    private void PaintBack(LightGrid grid, RoomRect r, byte value)
    {
        Vector2 a = grid.Uv(new Vector2(r.Left - BackReach, r.Top + BackReach));
        Vector2 b = grid.Uv(new Vector2(r.Right + BackReach, r.Bottom - BackReach));
        Vector2 inner0 = grid.Uv(new Vector2(r.Left, r.Top)), inner1 = grid.Uv(new Vector2(r.Right, r.Bottom));
        Vector2 origin = grid.Uv(Vector2.Zero);
        float spanX = MathF.Max(MathF.Abs(grid.Uv(new Vector2(BackReach, 0f)).X - origin.X) * mapWidth, 0.5f);
        float spanY = MathF.Max(MathF.Abs(grid.Uv(new Vector2(0f, BackReach)).Y - origin.Y) * mapHeight, 0.5f);
        int x0 = Math.Clamp((int)MathF.Floor(MathF.Min(a.X, b.X) * mapWidth), 0, mapWidth);
        int x1 = Math.Clamp((int)MathF.Ceiling(MathF.Max(a.X, b.X) * mapWidth), 0, mapWidth);
        int y0 = Math.Clamp((int)MathF.Floor(MathF.Min(a.Y, b.Y) * mapHeight), 0, mapHeight);
        int y1 = Math.Clamp((int)MathF.Ceiling(MathF.Max(a.Y, b.Y) * mapHeight), 0, mapHeight);
        float ix0 = MathF.Min(inner0.X, inner1.X) * mapWidth, ix1 = MathF.Max(inner0.X, inner1.X) * mapWidth;
        float iy0 = MathF.Min(inner0.Y, inner1.Y) * mapHeight, iy1 = MathF.Max(inner0.Y, inner1.Y) * mapHeight;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                // Full strength on the section, fading linearly to nothing BackReach away from it.
                float dx = MathF.Max(0f, MathF.Max(ix0 - (x + 0.5f), (x + 0.5f) - ix1)) / spanX;
                float dy = MathF.Max(0f, MathF.Max(iy0 - (y + 0.5f), (y + 0.5f) - iy1)) / spanY;
                float fade = 1f - MathF.Min(1f, MathF.Sqrt(dx * dx + dy * dy));
                if (fade <= 0f) { continue; }
                ref Color pixel = ref pixels[y * mapWidth + x];
                pixel.B = Math.Max(pixel.B, (byte)(value * fade));
                pixel.A = 255;
            }
        }
    }

    private RoomRect Local(Wall wall, object section)
    {
        Rectangle r = sectionRect(section);
        return new RoomRect((r.X - wall.Origin.X) / units, (r.Y - wall.Origin.Y) / units, r.Width / units, r.Height / units);
    }

    /// <summary>
    /// The stock stencil's alpha in red, plus two tiling value noises: broad blobs (green), where a section gives way first,
    /// and fine soot (blue). Mipmapped on the CPU so distant walls don't shimmer.
    /// </summary>
    private Texture2D BuildStencil(GraphicsDevice graphics)
    {
        int size = StencilSize;
        byte[] crack = new byte[size * size];
        if (AccessTools.Field(gameScreen.GetType(), "damageStencil")?.GetValue(gameScreen) is Texture2D { IsDisposed: false } stock)
        {
            // The game compresses walldamage.png to DXT5 on load; only its alpha is needed.
            byte[] alpha = new byte[stock.Width * stock.Height];
            if (stock.Format == SurfaceFormat.Dxt5)
            {
                byte[] blocks = new byte[(stock.Width + 3) / 4 * ((stock.Height + 3) / 4) * 16];
                stock.GetData(blocks);
                DecodeDxt5Alpha(blocks, stock.Width, stock.Height, alpha);
            }
            else if (stock.Format == SurfaceFormat.Alpha8)
            {
                stock.GetData(alpha);
            }
            else if (stock.Format == SurfaceFormat.Color)
            {
                var source = new Color[alpha.Length];
                stock.GetData(source);
                for (int i = 0; i < alpha.Length; i++) { alpha[i] = source[i].A; }
            }
            else
            {
                throw new NotSupportedException($"walldamage.png is loaded as {stock.Format}.");
            }
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    crack[y * size + x] = alpha[(y * stock.Height / size) * stock.Width + x * stock.Width / size];
                }
            }
            TestLog.Write(FormattableString.Invariant(
                $"Hull damage stencil from {stock.Width}x{stock.Height} {stock.Format}: mean alpha {crack.Average(value => (double)value):F1}, {crack.Count(value => value < 20) / (double)crack.Length:P1} below 20."));
        }
        else
        {
            throw new InvalidOperationException("GameScreen.damageStencil (Content/Map/walldamage.png) is not loaded.");
        }

        float[] blob = TilingNoise(size, [(4, 0.6f), (8, 0.3f), (16, 0.1f)], seed: 9127);
        float[] soot = TilingNoise(size, [(16, 0.55f), (32, 0.3f), (64, 0.15f)], seed: 4410);
        var level = new Color[size * size];
        for (int i = 0; i < level.Length; i++)
        {
            level[i] = new Color(crack[i], Stretch(blob[i]), Stretch(soot[i]), (byte)255);
        }
        var texture = new Texture2D(graphics, size, size, true, SurfaceFormat.Color);
        try
        {
            int mip = 0;
            for (int s = size; ; s /= 2, mip++)
            {
                texture.SetData(mip, null, level, 0, s * s);
                if (s == 1 || mip + 1 >= texture.LevelCount) { break; }
                level = Downsample(level, s);
            }
        }
        catch
        {
            texture.Dispose();
            throw;
        }
        return texture;

        static byte Stretch(float value) => (byte)Math.Clamp((int)MathF.Round(((value - 0.5f) * 1.7f + 0.5f) * 255f), 0, 255);
    }

    /// <summary>The alpha of DXT5 (BC3) blocks: two endpoints and 3-bit indices into an 8- or 6-step ramp.</summary>
    internal static void DecodeDxt5Alpha(byte[] blocks, int width, int height, byte[] alpha)
    {
        Span<byte> ramp = stackalloc byte[8];
        int across = (width + 3) / 4;
        for (int by = 0; by < (height + 3) / 4; by++)
        {
            for (int bx = 0; bx < across; bx++)
            {
                int offset = (by * across + bx) * 16;
                byte a0 = blocks[offset], a1 = blocks[offset + 1];
                ramp[0] = a0;
                ramp[1] = a1;
                if (a0 > a1)
                {
                    for (int i = 1; i < 7; i++) { ramp[i + 1] = (byte)(((7 - i) * a0 + i * a1) / 7); }
                }
                else
                {
                    for (int i = 1; i < 5; i++) { ramp[i + 1] = (byte)(((5 - i) * a0 + i * a1) / 5); }
                    ramp[6] = 0;
                    ramp[7] = 255;
                }
                ulong bits = 0;
                for (int i = 0; i < 6; i++) { bits |= (ulong)blocks[offset + 2 + i] << (8 * i); }
                for (int p = 0; p < 16; p++)
                {
                    int x = bx * 4 + (p & 3), y = by * 4 + (p >> 2);
                    if (x < width && y < height) { alpha[y * width + x] = ramp[(int)((bits >> (3 * p)) & 7)]; }
                }
            }
        }
    }

    private static Color[] Downsample(Color[] source, int size)
    {
        int half = size / 2;
        var result = new Color[half * half];
        for (int y = 0; y < half; y++)
        {
            for (int x = 0; x < half; x++)
            {
                Color a = source[2 * y * size + 2 * x], b = source[2 * y * size + 2 * x + 1];
                Color c = source[(2 * y + 1) * size + 2 * x], d = source[(2 * y + 1) * size + 2 * x + 1];
                result[y * half + x] = new Color((a.R + b.R + c.R + d.R) / 4, (a.G + b.G + c.G + d.G) / 4,
                    (a.B + b.B + c.B + d.B) / 4, 255);
            }
        }
        return result;
    }

    /// <summary>Value noise that tiles over the texture: a few octaves of smoothed lattice values, roughly 0–1.</summary>
    private static float[] TilingNoise(int size, (int Cells, float Weight)[] octaves, int seed)
    {
        var random = new Random(seed);
        var result = new float[size * size];
        foreach ((int cells, float weight) in octaves)
        {
            var lattice = new float[cells * cells];
            for (int i = 0; i < lattice.Length; i++) { lattice[i] = (float)random.NextDouble(); }
            float step = (float)cells / size;
            for (int y = 0; y < size; y++)
            {
                float fy = y * step;
                int y0 = (int)fy;
                float ty = Smooth(fy - y0);
                int r0 = (y0 % cells) * cells, r1 = ((y0 + 1) % cells) * cells;
                for (int x = 0; x < size; x++)
                {
                    float fx = x * step;
                    int x0 = (int)fx;
                    float tx = Smooth(fx - x0);
                    int c0 = x0 % cells, c1 = (x0 + 1) % cells;
                    float top = MathHelper.Lerp(lattice[r0 + c0], lattice[r0 + c1], tx);
                    float bottom = MathHelper.Lerp(lattice[r1 + c0], lattice[r1 + c1], tx);
                    result[y * size + x] += weight * MathHelper.Lerp(top, bottom, ty);
                }
            }
        }
        return result;

        static float Smooth(float t) => t * t * (3f - 2f * t);
    }

    internal string Describe(string shader)
    {
        string state = !Enabled ? "off" : stencilFailure is not null ? $"unavailable ({stencilFailure})" : shader;
        if (damagedSections == 0) { return $"Hull damage {state}: {walls.Length} walls, none damaged."; }
        return FormattableString.Invariant(
            $"Hull damage {state}: {damagedSections} damaged sections on {damagedWalls} of {walls.Length} walls, worst {worst:P0}, ") +
            $"{breaches.Count} breach{(breaches.Count == 1 ? "" : "es")} to the sea; damage map {mapWidth}x{mapHeight}.";
    }

    /// <summary>
    /// Test helper: sets the damage of every wall section within <paramref name="reach"/> metres of a rectangle (sub-local
    /// metres) to a ratio of its health, through the stock <c>Structure.SetDamage</c>. Returns how many sections changed.
    /// </summary>
    internal int SetDamage(RoomRect area, float reach, float ratio, bool? horizontal = null)
    {
        if (setDamage is null) { throw new MissingMethodException("Structure.SetDamage"); }
        int changed = 0;
        foreach (Wall wall in walls)
        {
            if (horizontal is { } only && wall.Horizontal != only) { continue; }
            float max = maxHealth(wall.Structure);
            for (int i = 0; i < wall.Sections.Length; i++)
            {
                RoomRect r = Local(wall, wall.Sections.GetValue(i)!);
                if (r.Right < area.Left - reach || r.Left > area.Right + reach ||
                    r.Bottom > area.Top + reach || r.Top < area.Bottom - reach)
                {
                    continue;
                }
                setDamage.Invoke(wall.Structure, [i, ratio * max, null, false, true, false, false]);
                changed++;
            }
        }
        return changed;
    }

    /// <summary>Test helper: the wall section nearest a sub-local point (metres), and its distance.</summary>
    internal (RoomRect Bounds, bool Horizontal, float Ratio, float Distance)? Nearest(Vector2 point)
    {
        (RoomRect, bool, float, float)? best = null;
        foreach (Wall wall in walls)
        {
            float max = MathF.Max(maxHealth(wall.Structure), 0.001f);
            for (int i = 0; i < wall.Sections.Length; i++)
            {
                object section = wall.Sections.GetValue(i)!;
                RoomRect r = Local(wall, section);
                float dx = MathF.Max(0f, MathF.Max(r.Left - point.X, point.X - r.Right));
                float dy = MathF.Max(0f, MathF.Max(r.Bottom - point.Y, point.Y - r.Top));
                float distance = MathF.Sqrt(dx * dx + dy * dy);
                if (best is null || distance < best.Value.Item4) { best = (r, wall.Horizontal, sectionDamage(section) / max, distance); }
            }
        }
        return best;
    }

    /// <summary>
    /// Debug: saves the damage map as a PNG (red: read by walls, green: read by decks) with every wall section outlined in
    /// grey and the hull rectangles in blue, at the map's resolution.
    /// </summary>
    internal string Dump(GraphicsDevice graphics, LightGrid grid, IEnumerable<RoomRect> hulls, string path)
    {
        int width = Math.Max(64, grid.Width / MapDivisor) * 2, height = Math.Max(36, grid.Height / MapDivisor) * 2;
        var image = new Color[width * height];
        for (int i = 0; i < image.Length; i++) { image[i] = Color.Black; }
        if (pixels.Length == mapWidth * mapHeight && mapWidth > 0)
        {
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    Color source = pixels[(y * mapHeight / height) * mapWidth + x * mapWidth / width];
                    image[y * width + x] = new Color(source.R, source.G, (byte)0, (byte)255);
                }
            }
        }
        foreach (Wall wall in walls)
        {
            for (int i = 0; i < wall.Sections.Length; i++) { Outline(Local(wall, wall.Sections.GetValue(i)!), new Color(110, 110, 110)); }
        }
        foreach (RoomRect hull in hulls) { Outline(hull, new Color(60, 120, 255)); }
        using var texture = new Texture2D(graphics, width, height, false, SurfaceFormat.Color);
        texture.SetData(image);
        using (FileStream stream = File.Create(path)) { texture.SaveAsPng(stream, width, height); }
        return $"Saved the damage map ({width}x{height}) to {path}.";

        void Outline(RoomRect r, Color colour)
        {
            Vector2 a = grid.Uv(new Vector2(r.Left, r.Top)), b = grid.Uv(new Vector2(r.Right, r.Bottom));
            int x0 = Math.Clamp((int)(a.X * width), 0, width - 1), x1 = Math.Clamp((int)(b.X * width), 0, width - 1);
            int y0 = Math.Clamp((int)(a.Y * height), 0, height - 1), y1 = Math.Clamp((int)(b.Y * height), 0, height - 1);
            for (int x = x0; x <= x1; x++) { Blend(x, y0); Blend(x, y1); }
            for (int y = y0; y <= y1; y++) { Blend(x0, y); Blend(x1, y); }

            void Blend(int x, int y)
            {
                ref Color pixel = ref image[y * width + x];
                pixel = new Color(Math.Max(pixel.R, colour.R), Math.Max(pixel.G, colour.G), Math.Max(pixel.B, colour.B), (byte)255);
            }
        }
    }

    public void Dispose()
    {
        map?.Dispose();
        map = null;
        stencil?.Dispose();
        stencil = null;
        signature = -1;
    }

    private static Func<object, T> Bind<T>(Type type, string name)
    {
        var instance = Expression.Parameter(typeof(object), "instance");
        Expression member = AccessTools.Property(type, name) is { GetMethod: not null } property
            ? Expression.Property(Expression.Convert(instance, property.DeclaringType!), property)
            : AccessTools.Field(type, name) is { } field
                ? Expression.Field(Expression.Convert(instance, field.DeclaringType!), field)
                : throw new MissingMemberException(type.FullName, name);
        return Expression.Lambda<Func<object, T>>(Expression.Convert(member, typeof(T)), instance).Compile();
    }
}
