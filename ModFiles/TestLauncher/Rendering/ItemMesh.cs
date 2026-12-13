using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// A held item's sprite turned into a solid: the cut-out front and back, plus side walls around every opaque
/// pixel run on the outline, coloured by the edge pixel. Item space: +X along the sprite's right (the item's
/// forward), +Y up, +Z the thickness; the origin is the sprite origin, in game metres.
/// When the texture can't be read back, the sprite is stacked as a few cut-out slices instead.
/// </summary>
internal sealed class ItemMesh
{
    internal enum MeshSource { Glb, Extruded, Sliced }
    internal readonly record struct Vertex(Vector3 Position, Vector2 Uv, Vector3 Normal);
    internal readonly record struct FittedGrip(Vector3 Position, Quaternion? Rotation, string? Id = null);

    /// <summary>Same cut-out threshold as the character effect (AlphaTestEffect reference 96).</summary>
    private const byte SolidAlpha = 96;

    internal required Texture2D Texture { get; init; }
    internal required Vertex[] Triangles { get; init; }
    /// <summary>Opaque bounds in item space.</summary>
    internal Vector3 Min { get; init; }
    internal Vector3 Max { get; init; }
    internal MeshSource Source { get; init; }
    internal FittedGrip? LeftGrip { get; init; }
    internal FittedGrip? RightGrip { get; init; }
    /// <summary>GLB only: model space to item space, p * FitScale + FitOffset, for authored item-pose points.</summary>
    internal Vector3 FitScale { get; init; } = Vector3.One;
    internal Vector3 FitOffset { get; init; }
    /// <summary>
    /// Vertex index where the see-through triangles start (they come last); drawn blended with the glass
    /// (see <see cref="CharacterModels.AddSolid"/>). Only GLBs with partly transparent texels have any.
    /// </summary>
    internal int GlassFrom { get; init; } = int.MaxValue;

    private static readonly Dictionary<(Texture2D, Rectangle, Vector2, float), ItemMesh?> cache = [];

    internal static void ClearCache() => cache.Clear();

    /// <summary>For <c>:3d memory</c>: cached meshes (including misses) and their vertex bytes.</summary>
    internal static (int Entries, long Bytes) CacheSize() =>
        (cache.Count, cache.Values.Sum(mesh => (long)(mesh?.Triangles.Length ?? 0) * 32));

    /// <param name="metresPerPixel">Item scale / display units per metre.</param>
    internal static ItemMesh? Get(Texture2D texture, Rectangle source, Vector2 origin, float metresPerPixel)
    {
        var key = (texture, source, origin, metresPerPixel);
        if (cache.TryGetValue(key, out ItemMesh? mesh)) { return mesh; }
        try
        {
            mesh = Build(texture, source, origin, metresPerPixel);
        }
        catch (Exception error)
        {
            TestLog.Write($"Held item mesh for {texture.Name ?? "?"} {source} failed. {error.GetBaseException().Message}");
            mesh = null;
        }
        cache[key] = mesh;
        return mesh;
    }

    /// <summary>
    /// The alpha of every pixel in <paramref name="source"/> (row-major), from an uncompressed texture or from the
    /// DXT1/3/5 blocks the game compresses its sprite sheets to. Null for other formats.
    /// </summary>
    private static byte[]? ReadAlpha(Texture2D texture, Rectangle source)
    {
        int w = source.Width, h = source.Height;
        var alpha = new byte[w * h];
        if (texture.Format == SurfaceFormat.Color)
        {
            var colours = new Color[w * h];
            texture.GetData(0, source, colours, 0, colours.Length);
            for (int i = 0; i < colours.Length; i++) { alpha[i] = colours[i].A; }
            return alpha;
        }
        int blockBytes = texture.Format switch
        {
            SurfaceFormat.Dxt1 or SurfaceFormat.Dxt1a => 8,
            SurfaceFormat.Dxt3 or SurfaceFormat.Dxt5 => 16,
            _ => 0,
        };
        if (blockBytes == 0) { return null; }
        // Compressed reads must cover whole 4x4 blocks.
        int x0 = source.X / 4 * 4, y0 = source.Y / 4 * 4;
        int x1 = Math.Min((source.Right + 3) / 4 * 4, texture.Width), y1 = Math.Min((source.Bottom + 3) / 4 * 4, texture.Height);
        int bw = (x1 - x0 + 3) / 4, bh = (y1 - y0 + 3) / 4;
        var data = new byte[bw * bh * blockBytes];
        texture.GetData(0, new Rectangle(x0, y0, x1 - x0, y1 - y0), data, 0, data.Length);
        Span<byte> block = stackalloc byte[16];
        Span<byte> palette = stackalloc byte[8];
        for (int by = 0; by < bh; by++)
        {
            for (int bx = 0; bx < bw; bx++)
            {
                int offset = (by * bw + bx) * blockBytes;
                switch (texture.Format)
                {
                    case SurfaceFormat.Dxt5:
                    {
                        byte a0 = data[offset], a1 = data[offset + 1];
                        palette[0] = a0;
                        palette[1] = a1;
                        if (a0 > a1)
                        {
                            for (int i = 1; i < 7; i++) { palette[i + 1] = (byte)(((7 - i) * a0 + i * a1) / 7); }
                        }
                        else
                        {
                            for (int i = 1; i < 5; i++) { palette[i + 1] = (byte)(((5 - i) * a0 + i * a1) / 5); }
                            palette[6] = 0;
                            palette[7] = 255;
                        }
                        ulong bits = 0;
                        for (int i = 0; i < 6; i++) { bits |= (ulong)data[offset + 2 + i] << (8 * i); }
                        for (int i = 0; i < 16; i++) { block[i] = palette[(int)((bits >> (3 * i)) & 7)]; }
                        break;
                    }
                    case SurfaceFormat.Dxt3:
                        for (int i = 0; i < 16; i++) { block[i] = (byte)(((data[offset + i / 2] >> (4 * (i % 2))) & 0xF) * 17); }
                        break;
                    default:
                    {
                        int c0 = data[offset] | data[offset + 1] << 8, c1 = data[offset + 2] | data[offset + 3] << 8;
                        uint indices = BitConverter.ToUInt32(data, offset + 4);
                        for (int i = 0; i < 16; i++)
                        {
                            block[i] = c0 <= c1 && ((indices >> (2 * i)) & 3) == 3 ? (byte)0 : (byte)255;
                        }
                        break;
                    }
                }
                for (int i = 0; i < 16; i++)
                {
                    int x = x0 + bx * 4 + i % 4 - source.X, y = y0 + by * 4 + i / 4 - source.Y;
                    if (x >= 0 && y >= 0 && x < w && y < h) { alpha[y * w + x] = block[i]; }
                }
            }
        }
        return alpha;
    }

    private static ItemMesh? Build(Texture2D texture, Rectangle source, Vector2 origin, float s)
    {
        int w = source.Width, h = source.Height;
        if (w <= 0 || h <= 0 || texture.IsDisposed) { return null; }
        byte[]? pixels = null;
        try
        {
            pixels = ReadAlpha(texture, source);
            if (pixels is null) { TestLog.Write($"Held item texture {texture.Name ?? "?"} is {texture.Format}; using slices."); }
        }
        catch (Exception error)
        {
            TestLog.Write($"Reading {texture.Name ?? "?"} {source} for a held item mesh failed; using slices. {error.GetBaseException().Message}");
        }
        bool Solid(int x, int y) => pixels is null
            ? x >= 0 && y >= 0 && x < w && y < h
            : x >= 0 && y >= 0 && x < w && y < h && pixels[y * w + x] > SolidAlpha;

        // Opaque bounds, so the front and back quads don't cover empty margins.
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (!Solid(x, y)) { continue; }
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }
        }
        if (maxX < 0) { return null; }

        float thickness = Math.Clamp(Math.Min(maxX - minX + 1, maxY - minY + 1) * s * 0.45f, 0.012f, 0.05f);
        float half = thickness / 2;
        float tw = texture.Width, th = texture.Height;
        Vector3 At(float px, float py, float z) => new((px - origin.X) * s, (origin.Y - py) * s, z);
        Vector2 Uv(float px, float py) => new((source.X + px) / tw, (source.Y + py) / th);

        var triangles = new List<Vertex>();
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud, Vector3 normal)
        {
            triangles.Add(new(a, ua, normal));
            triangles.Add(new(b, ub, normal));
            triangles.Add(new(c, uc, normal));
            triangles.Add(new(a, ua, normal));
            triangles.Add(new(c, uc, normal));
            triangles.Add(new(d, ud, normal));
        }
        void Face(float z, Vector3 normal)
        {
            float x0 = minX, x1 = maxX + 1, y0 = minY, y1 = maxY + 1;
            Quad(At(x0, y1, z), At(x1, y1, z), At(x1, y0, z), At(x0, y0, z),
                Uv(x0 + 0.5f, y1 - 0.5f), Uv(x1 - 0.5f, y1 - 0.5f), Uv(x1 - 0.5f, y0 + 0.5f), Uv(x0 + 0.5f, y0 + 0.5f), normal);
        }

        if (pixels is null)
        {
            // No readback: a stack of cut-out slices reads as solid from most angles.
            const int slices = 5;
            for (int i = 0; i < slices; i++)
            {
                Face(-half + thickness * i / (slices - 1), i < slices / 2 ? -Vector3.UnitZ : Vector3.UnitZ);
            }
        }
        else
        {
            Face(half, Vector3.UnitZ);
            Face(-half, -Vector3.UnitZ);
            // Top and bottom walls: runs of pixels along a row whose neighbour above (below) is empty.
            for (int y = minY; y <= maxY; y++)
            {
                foreach (int dy in new[] { -1, 1 })
                {
                    for (int x = minX; x <= maxX; x++)
                    {
                        if (!Solid(x, y) || Solid(x, y + dy)) { continue; }
                        int start = x;
                        while (x + 1 <= maxX && Solid(x + 1, y) && !Solid(x + 1, y + dy)) { x++; }
                        float edge = dy < 0 ? y : y + 1;
                        Vector2 u0 = Uv(start + 0.5f, y + 0.5f), u1 = Uv(x + 0.5f, y + 0.5f);
                        Quad(At(start, edge, -half), At(x + 1, edge, -half), At(x + 1, edge, half), At(start, edge, half),
                            u0, u1, u1, u0, dy < 0 ? Vector3.UnitY : -Vector3.UnitY);
                    }
                }
            }
            // Left and right walls: runs down a column.
            for (int x = minX; x <= maxX; x++)
            {
                foreach (int dx in new[] { -1, 1 })
                {
                    for (int y = minY; y <= maxY; y++)
                    {
                        if (!Solid(x, y) || Solid(x + dx, y)) { continue; }
                        int start = y;
                        while (y + 1 <= maxY && Solid(x, y + 1) && !Solid(x + dx, y + 1)) { y++; }
                        float edge = dx < 0 ? x : x + 1;
                        Vector2 u0 = Uv(x + 0.5f, start + 0.5f), u1 = Uv(x + 0.5f, y + 0.5f);
                        Quad(At(edge, start, -half), At(edge, y + 1, -half), At(edge, y + 1, half), At(edge, start, half),
                            u0, u1, u1, u0, dx < 0 ? -Vector3.UnitX : Vector3.UnitX);
                    }
                }
            }
        }

        Vector3 low = At(minX, maxY + 1, -half), high = At(maxX + 1, minY, half);
        return new ItemMesh
        {
            Texture = texture,
            Triangles = triangles.ToArray(),
            Min = Vector3.Min(low, high),
            Max = Vector3.Max(low, high),
            Source = pixels is not null ? MeshSource.Extruded : MeshSource.Sliced,
        };
    }
}
