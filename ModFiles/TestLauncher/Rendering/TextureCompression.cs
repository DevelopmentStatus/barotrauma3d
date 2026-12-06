using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Block compression for the images embedded in GLB models. They arrive as PNG/JPEG and MonoGame decodes them to
/// uncompressed RGBA (4 bytes a texel); DXT1 is 0.5 and DXT5 1 byte a texel, so a 1024x1024 model texture drops
/// from 4 MB to 0.5 or 1 MB. Opaque images become DXT1, any with alpha below 255 DXT5 (keeps the cut-outs and the
/// see-through texels <see cref="ItemModels"/> sorts as glass). Sizes that aren't multiples of four stay as they are.
/// The encoder fits each 4x4 block along its principal colour axis, like the usual real-time encoders.
/// </summary>
internal static class TextureCompression
{
    /// <summary>Off with the environment variable BAROTRAUMA3D_RAW_TEXTURES=1 (for before/after comparisons).</summary>
    internal static bool Enabled = Environment.GetEnvironmentVariable("BAROTRAUMA3D_RAW_TEXTURES") != "1";

    private static int compressed, skipped;
    private static long savedBytes;
    private static readonly System.Diagnostics.Stopwatch time = new();

    internal static string Describe() => Enabled
        ? FormattableString.Invariant($"Model texture compression: {compressed} compressed ({savedBytes / 1048576.0:F0} MB saved, {time.Elapsed.TotalSeconds:F1} s), {skipped} left uncompressed.")
        : "Model texture compression: off (BAROTRAUMA3D_RAW_TEXTURES=1).";

    /// <summary>Decodes an image file's bytes and returns it compressed when possible.</summary>
    internal static Texture2D Load(GraphicsDevice graphics, byte[] data)
    {
        using var stream = new MemoryStream(data);
        Texture2D decoded = Texture2D.FromStream(graphics, stream);
        return Enabled ? Compress(graphics, decoded) : decoded;
    }

    /// <summary>A DXT copy of an uncompressed texture (disposing the original), or the texture itself.</summary>
    internal static Texture2D Compress(GraphicsDevice graphics, Texture2D source)
    {
        int w = source.Width, h = source.Height;
        if (source.Format != SurfaceFormat.Color || w % 4 != 0 || h % 4 != 0 || source.LevelCount != 1)
        {
            Interlocked.Increment(ref skipped);
            return source;
        }
        time.Start();
        try { return CompressColour(graphics, source, w, h); }
        finally { time.Stop(); }
    }

    private static Texture2D CompressColour(GraphicsDevice graphics, Texture2D source, int w, int h)
    {
        var pixels = new Color[w * h];
        source.GetData(pixels);
        bool alpha = false;
        for (int i = 0; i < pixels.Length && !alpha; i++) { alpha = pixels[i].A < 255; }
        byte[] blocks = Encode(pixels, w, h, alpha);
        var compressed = new Texture2D(graphics, w, h, false, alpha ? SurfaceFormat.Dxt5 : SurfaceFormat.Dxt1) { Name = source.Name };
        compressed.SetData(blocks);
        source.Dispose();
        TextureCompression.compressed++;
        savedBytes += (long)w * h * 4 - blocks.Length;
        return compressed;
    }

    /// <summary>All texels of a Color, DXT1 or DXT5 texture (for tinting and glass detection); null for other formats.</summary>
    internal static Color[]? ReadColors(Texture2D texture)
    {
        int w = texture.Width, h = texture.Height;
        if (texture.Format == SurfaceFormat.Color)
        {
            var colours = new Color[w * h];
            texture.GetData(colours);
            return colours;
        }
        if (texture.Format is not (SurfaceFormat.Dxt1 or SurfaceFormat.Dxt5)) { return null; }
        bool dxt5 = texture.Format == SurfaceFormat.Dxt5;
        int blockBytes = dxt5 ? 16 : 8, bw = (w + 3) / 4, bh = (h + 3) / 4;
        var data = new byte[bw * bh * blockBytes];
        texture.GetData(data);
        var result = new Color[w * h];
        Span<Color> palette = stackalloc Color[4];
        Span<byte> alphas = stackalloc byte[8];
        for (int by = 0; by < bh; by++)
        {
            for (int bx = 0; bx < bw; bx++)
            {
                int offset = (by * bw + bx) * blockBytes;
                ulong alphaBits = 0;
                if (dxt5)
                {
                    AlphaPalette(data[offset], data[offset + 1], alphas);
                    for (int i = 0; i < 6; i++) { alphaBits |= (ulong)data[offset + 2 + i] << (8 * i); }
                    offset += 8;
                }
                int c0 = data[offset] | data[offset + 1] << 8, c1 = data[offset + 2] | data[offset + 3] << 8;
                ColourPalette(c0, c1, !dxt5, palette);
                uint indices = BitConverter.ToUInt32(data, offset + 4);
                for (int i = 0; i < 16; i++)
                {
                    int x = bx * 4 + i % 4, y = by * 4 + i / 4;
                    if (x >= w || y >= h) { continue; }
                    Color c = palette[(int)((indices >> (2 * i)) & 3)];
                    if (dxt5) { c.A = alphas[(int)((alphaBits >> (3 * i)) & 7)]; }
                    result[y * w + x] = c;
                }
            }
        }
        return result;
    }

    private static byte[] Encode(Color[] pixels, int w, int h, bool alpha)
    {
        int blockBytes = alpha ? 16 : 8, bw = w / 4, bh = h / 4;
        var output = new byte[bw * bh * blockBytes];
        Parallel.For(0, bh, by =>
        {
            Span<Color> block = stackalloc Color[16];
            for (int bx = 0; bx < bw; bx++)
            {
                for (int i = 0; i < 16; i++) { block[i] = pixels[(by * 4 + i / 4) * w + bx * 4 + i % 4]; }
                Span<byte> target = output.AsSpan((by * bw + bx) * blockBytes, blockBytes);
                if (alpha)
                {
                    EncodeAlpha(block, target[..8]);
                    EncodeColour(block, target[8..]);
                }
                else { EncodeColour(block, target); }
            }
        });
        return output;
    }

    private static void EncodeAlpha(ReadOnlySpan<Color> block, Span<byte> target)
    {
        byte min = 255, max = 0;
        foreach (Color c in block) { min = Math.Min(min, c.A); max = Math.Max(max, c.A); }
        target[0] = max;
        target[1] = min;
        target.Slice(2, 6).Clear();
        if (max == min) { return; }
        Span<byte> palette = stackalloc byte[8];
        AlphaPalette(max, min, palette);
        ulong bits = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = 0, bestError = int.MaxValue;
            for (int p = 0; p < 8; p++)
            {
                int error = Math.Abs(palette[p] - block[i].A);
                if (error < bestError) { bestError = error; best = p; }
            }
            bits |= (ulong)best << (3 * i);
        }
        for (int i = 0; i < 6; i++) { target[2 + i] = (byte)(bits >> (8 * i)); }
    }

    private static void EncodeColour(ReadOnlySpan<Color> block, Span<byte> target)
    {
        // Principal axis of the block's colours (fully transparent texels don't count: their colour is never seen).
        Vector3 mean = Vector3.Zero;
        int counted = 0;
        foreach (Color c in block)
        {
            if (c.A == 0) { continue; }
            mean += new Vector3(c.R, c.G, c.B);
            counted++;
        }
        if (counted == 0)
        {
            target.Clear();
            return;
        }
        mean /= counted;
        float xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
        foreach (Color c in block)
        {
            if (c.A == 0) { continue; }
            Vector3 d = new Vector3(c.R, c.G, c.B) - mean;
            xx += d.X * d.X; xy += d.X * d.Y; xz += d.X * d.Z;
            yy += d.Y * d.Y; yz += d.Y * d.Z; zz += d.Z * d.Z;
        }
        Vector3 axis = new(1f, 1f, 1f);
        for (int iteration = 0; iteration < 6; iteration++)
        {
            axis = new Vector3(xx * axis.X + xy * axis.Y + xz * axis.Z, xy * axis.X + yy * axis.Y + yz * axis.Z,
                xz * axis.X + yz * axis.Y + zz * axis.Z);
            float length = axis.Length();
            if (length < 1e-6f) { axis = new Vector3(0.577f); break; }
            axis /= length;
        }
        float low = float.MaxValue, high = float.MinValue;
        foreach (Color c in block)
        {
            if (c.A == 0) { continue; }
            float t = Vector3.Dot(new Vector3(c.R, c.G, c.B) - mean, axis);
            low = Math.Min(low, t);
            high = Math.Max(high, t);
        }
        // Inset the ends a little: the extremes are rarely worth a whole palette entry each.
        float inset = (high - low) / 16f;
        int c0 = Pack(mean + axis * (high - inset)), c1 = Pack(mean + axis * (low + inset));
        if (c0 < c1) { (c0, c1) = (c1, c0); }
        target[0] = (byte)c0; target[1] = (byte)(c0 >> 8);
        target[2] = (byte)c1; target[3] = (byte)(c1 >> 8);
        uint indices = 0;
        if (c0 != c1)
        {
            Span<Color> palette = stackalloc Color[4];
            ColourPalette(c0, c1, false, palette);
            for (int i = 0; i < 16; i++)
            {
                Color c = block[i];
                int best = 0, bestError = int.MaxValue;
                for (int p = 0; p < 4; p++)
                {
                    int dr = palette[p].R - c.R, dg = palette[p].G - c.G, db = palette[p].B - c.B;
                    int error = dr * dr + dg * dg + db * db;
                    if (error < bestError) { bestError = error; best = p; }
                }
                indices |= (uint)best << (2 * i);
            }
        }
        BitConverter.TryWriteBytes(target[4..8], indices);
    }

    private static int Pack(Vector3 rgb)
    {
        int r = Math.Clamp((int)MathF.Round(rgb.X * 31f / 255f), 0, 31);
        int g = Math.Clamp((int)MathF.Round(rgb.Y * 63f / 255f), 0, 63);
        int b = Math.Clamp((int)MathF.Round(rgb.Z * 31f / 255f), 0, 31);
        return r << 11 | g << 5 | b;
    }

    private static Color Unpack(int c) => new((c >> 11 & 31) * 255 / 31, (c >> 5 & 63) * 255 / 63, (c & 31) * 255 / 31, 255);

    /// <param name="punchThrough">DXT1 rules: with c0 &lt;= c1 the fourth entry is transparent black.</param>
    private static void ColourPalette(int c0, int c1, bool punchThrough, Span<Color> palette)
    {
        Color a = Unpack(c0), b = Unpack(c1);
        palette[0] = a;
        palette[1] = b;
        if (c0 > c1 || !punchThrough)
        {
            palette[2] = new Color((2 * a.R + b.R) / 3, (2 * a.G + b.G) / 3, (2 * a.B + b.B) / 3, 255);
            palette[3] = new Color((a.R + 2 * b.R) / 3, (a.G + 2 * b.G) / 3, (a.B + 2 * b.B) / 3, 255);
        }
        else
        {
            palette[2] = new Color((a.R + b.R) / 2, (a.G + b.G) / 2, (a.B + b.B) / 2, 255);
            palette[3] = Color.Transparent;
        }
    }

    private static void AlphaPalette(byte a0, byte a1, Span<byte> palette)
    {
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
    }
}
