using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Seeded 3D gradient (improved Perlin) noise. Immutable after construction, so terrain workers can share one.
/// Every function returns roughly -1..1 unless noted.
/// </summary>
internal sealed class Noise3D
{
    private readonly byte[] permutation = new byte[512];

    internal Noise3D(int seed)
    {
        var random = new Random(seed);
        var table = new byte[256];
        for (int i = 0; i < 256; i++) { table[i] = (byte)i; }
        for (int i = 255; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (table[i], table[j]) = (table[j], table[i]);
        }
        for (int i = 0; i < 512; i++) { permutation[i] = table[i & 255]; }
    }

    internal float Sample(Vector3 p) => Sample(p.X, p.Y, p.Z);

    internal float Sample(float x, float y, float z)
    {
        float fx = MathF.Floor(x), fy = MathF.Floor(y), fz = MathF.Floor(z);
        int X = (int)fx & 255, Y = (int)fy & 255, Z = (int)fz & 255;
        x -= fx; y -= fy; z -= fz;
        float u = Fade(x), v = Fade(y), w = Fade(z);
        byte[] p = permutation;
        int a = p[X] + Y, aa = p[a] + Z, ab = p[a + 1] + Z;
        int b = p[X + 1] + Y, ba = p[b] + Z, bb = p[b + 1] + Z;
        return Lerp(w,
            Lerp(v, Lerp(u, Grad(p[aa], x, y, z), Grad(p[ba], x - 1, y, z)),
                    Lerp(u, Grad(p[ab], x, y - 1, z), Grad(p[bb], x - 1, y - 1, z))),
            Lerp(v, Lerp(u, Grad(p[aa + 1], x, y, z - 1), Grad(p[ba + 1], x - 1, y, z - 1)),
                    Lerp(u, Grad(p[ab + 1], x, y - 1, z - 1), Grad(p[bb + 1], x - 1, y - 1, z - 1))));
    }

    /// <summary>Fractal sum; each octave doubles the frequency and halves the amplitude. Normalised to about -1..1.</summary>
    internal float Fbm(Vector3 p, int octaves)
    {
        float sum = 0f, amplitude = 1f, total = 0f;
        for (int i = 0; i < octaves; i++)
        {
            sum += Sample(p) * amplitude;
            total += amplitude;
            amplitude *= 0.5f;
            // Offset each octave so the lattice origins never line up.
            p = p * 2.03f + new Vector3(17.1f, 31.7f, 5.3f);
        }
        return sum / total;
    }

    /// <summary>Ridged fractal: sharp crests where the noise crosses zero. Returns 0..1, crests near 1.</summary>
    internal float Ridged(Vector3 p, int octaves)
    {
        float sum = 0f, amplitude = 1f, total = 0f, weight = 1f;
        for (int i = 0; i < octaves; i++)
        {
            float ridge = 1f - MathF.Abs(Sample(p));
            ridge *= ridge * weight;
            weight = Math.Clamp(ridge * 1.6f, 0f, 1f);
            sum += ridge * amplitude;
            total += amplitude;
            amplitude *= 0.5f;
            p = p * 2.07f + new Vector3(41.3f, 7.9f, 23.1f);
        }
        return sum / total;
    }

    /// <summary>A smooth vector offset for domain warping, about -1..1 per axis.</summary>
    internal Vector3 Warp(Vector3 p) => new(
        Fbm(p + new Vector3(3.1f, 0f, 0f), 2),
        Fbm(p + new Vector3(0f, 11.7f, 0f), 2),
        Fbm(p + new Vector3(0f, 0f, 27.3f), 2));

    private static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);
    private static float Lerp(float t, float a, float b) => a + t * (b - a);

    private static float Grad(int hash, float x, float y, float z)
    {
        int h = hash & 15;
        float u = h < 8 ? x : y;
        float v = h < 4 ? y : h is 12 or 14 ? x : z;
        return ((h & 1) == 0 ? u : -u) + ((h & 2) == 0 ? v : -v);
    }
}
