using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// An ore sprite (deposit or loose ore) turned into a rounded, lumpy rock. The sprite's opaque silhouette is
/// inflated into a dome on the front and back, so the rock is thickest in the middle and closes at the outline.
/// Both sides are textured with the ore's own stock artwork: its pixels are copied into a small opaque texture
/// whose transparent margin is filled with the nearest edge colour, so the alpha test never cuts holes in the rim.
/// Item space matches <see cref="ItemMesh"/>: +X the sprite's right, +Y up, +Z the thickness, origin at the sprite
/// origin, in game metres.
/// </summary>
internal static class OreMesh
{
    /// <summary>Same cut-out threshold as <see cref="ItemMesh"/>.</summary>
    private const byte SolidAlpha = 96;
    /// <summary>Grid cells along the sprite's longer side.</summary>
    private const int MaxCells = 30;
    /// <summary>Half-thickness at the centre relative to the inscribed radius (1 = round cross-section).</summary>
    private const float Roundness = 0.8f;

    private static readonly Dictionary<(Texture2D, Rectangle, Vector2, float), ItemMesh?> cache = [];
    private static readonly List<Texture2D> owned = [];

    internal static void ClearCache()
    {
        cache.Clear();
        foreach (Texture2D texture in owned) { texture.Dispose(); }
        owned.Clear();
    }

    /// <param name="metresPerPixel">Item scale / display units per metre.</param>
    internal static ItemMesh? Get(Texture2D texture, Rectangle source, Vector2 origin, float metresPerPixel)
    {
        var key = (texture, source, origin, metresPerPixel);
        if (cache.TryGetValue(key, out ItemMesh? mesh) && mesh?.Texture.IsDisposed != true) { return mesh; }
        try
        {
            mesh = Build(texture, source, origin, metresPerPixel);
        }
        catch (Exception error)
        {
            TestLog.Write($"Ore mesh for {texture.Name ?? "?"} {source} failed; using the sprite. {error.GetBaseException().Message}");
            mesh = null;
        }
        cache[key] = mesh;
        return mesh;
    }

    private static ItemMesh? Build(Texture2D texture, Rectangle source, Vector2 origin, float s)
    {
        int w = source.Width, h = source.Height;
        if (w < 3 || h < 3 || texture.IsDisposed) { return null; }
        if (ReadPixels(texture, source) is not { } pixels) { return null; }
        bool Opaque(int x, int y) => x >= 0 && y >= 0 && x < w && y < h && pixels[y * w + x].A > SolidAlpha;

        // Grid vertices every `step` pixels; a vertex is inside when most of the pixels around it are opaque.
        int step = Math.Max(1, (int)MathF.Ceiling(Math.Max(w, h) / (float)MaxCells));
        int gw = (w + step - 1) / step + 1, gh = (h + step - 1) / step + 1;
        float Px(int i) => Math.Min(i * step, w);
        float Py(int j) => Math.Min(j * step, h);
        var inside = new bool[gw * gh];
        int insideCount = 0;
        for (int j = 0; j < gh; j++)
        {
            for (int i = 0; i < gw; i++)
            {
                int cx = (int)Px(i), cy = (int)Py(j), half = Math.Max(1, step / 2), solid = 0, total = 0;
                for (int y = cy - half; y < cy + half; y++)
                {
                    for (int x = cx - half; x < cx + half; x++)
                    {
                        total++;
                        if (Opaque(x, y)) { solid++; }
                    }
                }
                if (solid * 2 >= total) { inside[j * gw + i] = true; insideCount++; }
            }
        }
        if (insideCount < 4) { return null; }

        // Chamfer distance (in cells) from each inside vertex to the nearest outside one.
        var distance = new float[gw * gh];
        const float Far = 1e6f, Diagonal = 1.41421356f;
        for (int k = 0; k < distance.Length; k++) { distance[k] = inside[k] ? Far : 0f; }
        float At(int i, int j) => i < 0 || j < 0 || i >= gw || j >= gh ? 0f : distance[j * gw + i];
        for (int j = 0; j < gh; j++)
        {
            for (int i = 0; i < gw; i++)
            {
                int k = j * gw + i;
                if (!inside[k]) { continue; }
                distance[k] = Math.Min(distance[k], Math.Min(Math.Min(At(i - 1, j) + 1f, At(i, j - 1) + 1f),
                    Math.Min(At(i - 1, j - 1) + Diagonal, At(i + 1, j - 1) + Diagonal)));
            }
        }
        for (int j = gh - 1; j >= 0; j--)
        {
            for (int i = gw - 1; i >= 0; i--)
            {
                int k = j * gw + i;
                if (!inside[k]) { continue; }
                distance[k] = Math.Min(distance[k], Math.Min(Math.Min(At(i + 1, j) + 1f, At(i, j + 1) + 1f),
                    Math.Min(At(i + 1, j + 1) + Diagonal, At(i - 1, j + 1) + Diagonal)));
            }
        }
        // Boundary vertices (distance 1) sit on the seam where the front and back meet.
        float maxDistance = 0f;
        foreach (float d in distance) { maxDistance = Math.Max(maxDistance, d); }
        float reach = maxDistance - 1f;
        if (reach <= 0f) { return null; }

        float centreHalf = Math.Clamp(reach * step * s * Roundness, 0.015f, 0.8f);
        var height = new float[gw * gh];
        for (int j = 0; j < gh; j++)
        {
            for (int i = 0; i < gw; i++)
            {
                int k = j * gw + i;
                if (!inside[k]) { continue; }
                float t = Math.Clamp((distance[k] - 1f) / reach, 0f, 1f);
                // A dome profile with deterministic lumps, so the rock reads as chipped stone rather than a pillow.
                float dome = MathF.Sqrt(1f - (1f - t) * (1f - t));
                float lump = t > 0f ? 1f + 0.22f * (Hash(i, j) - 0.5f) : 1f;
                height[k] = centreHalf * dome * lump;
            }
        }

        Vector3 Position(int i, int j, float z) => new((Px(i) - origin.X) * s, (origin.Y - Py(j)) * s, z);
        Vector2 Uv(int i, int j) => new(Math.Clamp(Px(i), 0.5f, w - 0.5f) / w, Math.Clamp(Py(j), 0.5f, h - 0.5f) / h);

        // Front-face triangles over the inside grid; cells on the outline keep the one triangle that is fully inside.
        var faces = new List<(int A, int B, int C)>();
        for (int j = 0; j + 1 < gh; j++)
        {
            for (int i = 0; i + 1 < gw; i++)
            {
                int a = j * gw + i, b = a + 1, d = a + gw, c = d + 1;
                bool ia = inside[a], ib = inside[b], ic = inside[c], id = inside[d];
                if (ia && ib && ic && id) { faces.Add((a, b, c)); faces.Add((a, c, d)); }
                else if (ia && ib && ic) { faces.Add((a, b, c)); }
                else if (ia && ic && id) { faces.Add((a, c, d)); }
                else if (ia && ib && id) { faces.Add((a, b, d)); }
                else if (ib && ic && id) { faces.Add((b, c, d)); }
            }
        }
        if (faces.Count == 0) { return null; }

        // Smooth normals from the front surface; the back mirrors them through the sprite plane.
        var front = new Vector3[gw * gh];
        for (int j = 0; j < gh; j++)
        {
            for (int i = 0; i < gw; i++) { front[j * gw + i] = Position(i, j, height[j * gw + i]); }
        }
        var normals = new Vector3[gw * gh];
        foreach ((int a, int b, int c) in faces)
        {
            Vector3 n = Vector3.Cross(front[b] - front[a], front[c] - front[a]);
            if (n.Z < 0f) { n = -n; }
            normals[a] += n;
            normals[b] += n;
            normals[c] += n;
        }
        for (int k = 0; k < normals.Length; k++) { normals[k] = CharacterModels.SafeNormal(normals[k], Vector3.UnitZ); }

        var triangles = new ItemMesh.Vertex[faces.Count * 6];
        int at = 0;
        void Add(int k, bool back)
        {
            int i = k % gw, j = k / gw;
            Vector3 p = front[k], n = normals[k];
            if (back) { p.Z = -p.Z; n.Z = -n.Z; }
            triangles[at++] = new ItemMesh.Vertex(p, Uv(i, j), n);
        }
        foreach ((int a, int b, int c) in faces)
        {
            Add(a, false); Add(b, false); Add(c, false);
            Add(a, true); Add(c, true); Add(b, true);
        }

        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (ItemMesh.Vertex vertex in triangles)
        {
            min = Vector3.Min(min, vertex.Position);
            max = Vector3.Max(max, vertex.Position);
        }
        Texture2D skin = OpaqueSkin(texture.GraphicsDevice, pixels, w, h);
        owned.Add(skin);
        return new ItemMesh { Texture = skin, Triangles = triangles, Min = min, Max = max, Source = ItemMesh.MeshSource.Extruded };
    }

    private static float Hash(int i, int j)
    {
        uint x = (uint)(i * 73856093) ^ (uint)(j * 19349663);
        x ^= x >> 13;
        x *= 0x5bd1e995;
        x ^= x >> 15;
        return (x & 0xFFFF) / 65535f;
    }

    /// <summary>The ore artwork, fully opaque: transparent pixels take the colour of the nearest opaque one.</summary>
    private static Texture2D OpaqueSkin(GraphicsDevice graphics, Color[] pixels, int w, int h)
    {
        var colours = (Color[])pixels.Clone();
        var known = new bool[colours.Length];
        for (int k = 0; k < colours.Length; k++) { known[k] = colours[k].A > SolidAlpha; }
        var next = new List<(int Index, Color Colour)>();
        for (int pass = 0; pass < Math.Max(w, h); pass++)
        {
            next.Clear();
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (known[y * w + x]) { continue; }
                    int r = 0, g = 0, b = 0, n = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, ny = y + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h || !known[ny * w + nx]) { continue; }
                            Color c = colours[ny * w + nx];
                            r += c.R; g += c.G; b += c.B; n++;
                        }
                    }
                    if (n > 0) { next.Add((y * w + x, new Color(r / n, g / n, b / n))); }
                }
            }
            if (next.Count == 0) { break; }
            foreach ((int index, Color colour) in next)
            {
                colours[index] = colour;
                known[index] = true;
            }
        }
        for (int k = 0; k < colours.Length; k++) { colours[k].A = 255; }
        var skin = new Texture2D(graphics, w, h, false, SurfaceFormat.Color) { Name = "OreSkin" };
        skin.SetData(colours);
        return skin;
    }

    /// <summary>
    /// The colours of every pixel in <paramref name="source"/> (row-major, straight alpha), from an uncompressed
    /// texture or from DXT1/3/5 blocks. Null for other formats.
    /// </summary>
    private static Color[]? ReadPixels(Texture2D texture, Rectangle source)
    {
        int w = source.Width, h = source.Height;
        var result = new Color[w * h];
        if (texture.Format == SurfaceFormat.Color)
        {
            texture.GetData(0, source, result, 0, result.Length);
            return result;
        }
        int blockBytes = texture.Format switch
        {
            SurfaceFormat.Dxt1 or SurfaceFormat.Dxt1a => 8,
            SurfaceFormat.Dxt3 or SurfaceFormat.Dxt5 => 16,
            _ => 0,
        };
        if (blockBytes == 0) { return null; }
        int x0 = source.X / 4 * 4, y0 = source.Y / 4 * 4;
        int x1 = Math.Min((source.Right + 3) / 4 * 4, texture.Width), y1 = Math.Min((source.Bottom + 3) / 4 * 4, texture.Height);
        int bw = (x1 - x0 + 3) / 4, bh = (y1 - y0 + 3) / 4;
        var data = new byte[bw * bh * blockBytes];
        texture.GetData(0, new Rectangle(x0, y0, x1 - x0, y1 - y0), data, 0, data.Length);
        Span<Color> block = stackalloc Color[16];
        Span<Color> palette = stackalloc Color[4];
        Span<byte> alphas = stackalloc byte[8];
        for (int by = 0; by < bh; by++)
        {
            for (int bx = 0; bx < bw; bx++)
            {
                int offset = (by * bw + bx) * blockBytes;
                int colourOffset = texture.Format is SurfaceFormat.Dxt3 or SurfaceFormat.Dxt5 ? offset + 8 : offset;
                int c0 = data[colourOffset] | data[colourOffset + 1] << 8, c1 = data[colourOffset + 2] | data[colourOffset + 3] << 8;
                palette[0] = Rgb565(c0);
                palette[1] = Rgb565(c1);
                bool fourColour = c0 > c1 || blockBytes == 16;
                if (fourColour)
                {
                    palette[2] = Mix(palette[0], palette[1], 2, 1, 3);
                    palette[3] = Mix(palette[0], palette[1], 1, 2, 3);
                }
                else
                {
                    palette[2] = Mix(palette[0], palette[1], 1, 1, 2);
                    palette[3] = Color.Transparent;
                }
                uint indices = BitConverter.ToUInt32(data, colourOffset + 4);
                for (int i = 0; i < 16; i++) { block[i] = palette[(int)((indices >> (2 * i)) & 3)]; }

                if (texture.Format == SurfaceFormat.Dxt3)
                {
                    for (int i = 0; i < 16; i++) { block[i].A = (byte)(((data[offset + i / 2] >> (4 * (i % 2))) & 0xF) * 17); }
                }
                else if (texture.Format == SurfaceFormat.Dxt5)
                {
                    byte a0 = data[offset], a1 = data[offset + 1];
                    alphas[0] = a0;
                    alphas[1] = a1;
                    if (a0 > a1)
                    {
                        for (int i = 1; i < 7; i++) { alphas[i + 1] = (byte)(((7 - i) * a0 + i * a1) / 7); }
                    }
                    else
                    {
                        for (int i = 1; i < 5; i++) { alphas[i + 1] = (byte)(((5 - i) * a0 + i * a1) / 5); }
                        alphas[6] = 0;
                        alphas[7] = 255;
                    }
                    ulong bits = 0;
                    for (int i = 0; i < 6; i++) { bits |= (ulong)data[offset + 2 + i] << (8 * i); }
                    for (int i = 0; i < 16; i++) { block[i].A = alphas[(int)((bits >> (3 * i)) & 7)]; }
                }

                for (int i = 0; i < 16; i++)
                {
                    int x = x0 + bx * 4 + i % 4 - source.X, y = y0 + by * 4 + i / 4 - source.Y;
                    if (x >= 0 && y >= 0 && x < w && y < h) { result[y * w + x] = block[i]; }
                }
            }
        }
        // The game premultiplies its sprite sheets; undo that so faint edge pixels keep their real colour.
        for (int k = 0; k < result.Length; k++)
        {
            Color c = result[k];
            if (c.A is > 0 and < 255)
            {
                result[k] = new Color(Math.Min(255, c.R * 255 / c.A), Math.Min(255, c.G * 255 / c.A), Math.Min(255, c.B * 255 / c.A), c.A);
            }
        }
        return result;
    }

    private static Color Rgb565(int value) =>
        new((value >> 11 & 31) * 255 / 31, (value >> 5 & 63) * 255 / 63, (value & 31) * 255 / 31, 255);

    private static Color Mix(Color a, Color b, int wa, int wb, int total) =>
        new((a.R * wa + b.R * wb) / total, (a.G * wa + b.G * wb) / total, (a.B * wa + b.B * wb) / total, 255);
}
