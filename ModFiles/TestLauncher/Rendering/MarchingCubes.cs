using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Marches the zero contour on each cube face, then triangulates the resulting loops. The caller turns each
/// corner (chunk-local position and the triangle's outward face normal) into a vertex, so it can supply a
/// smooth normal and shading of its own.
/// </summary>
internal sealed class MarchingCubes(List<VertexPositionNormalColor> vertices, Func<Vector3, Vector3, VertexPositionNormalColor> vertex)
{
    private static readonly Vector3[] Corners =
    [
        new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0),
        new(0, 0, 1), new(1, 0, 1), new(1, 1, 1), new(0, 1, 1),
    ];

    private static readonly (int First, int Second)[] Edges =
    [
        (0, 1), (1, 2), (2, 3), (3, 0), (4, 5), (5, 6), (6, 7), (7, 4), (0, 4), (1, 5), (2, 6), (3, 7),
    ];

    private static readonly (int A, int B, int C, int D, int AB, int BC, int CD, int DA)[] Faces =
    [
        (0, 1, 2, 3, 0, 1, 2, 3), (4, 5, 6, 7, 4, 5, 6, 7),
        (0, 1, 5, 4, 0, 9, 4, 8), (3, 2, 6, 7, 2, 10, 6, 11),
        (0, 3, 7, 4, 3, 11, 7, 8), (1, 2, 6, 5, 1, 10, 5, 9),
    ];

    internal void Append(ReadOnlySpan<float> density, Vector3 origin, Vector3 step)
    {
        int solid = 0;
        for (int i = 0; i < 8; i++) { if (density[i] < 0f) { solid |= 1 << i; } }
        if (solid is 0 or 255) { return; }

        Span<Vector3> cuts = stackalloc Vector3[12];
        Span<int> first = stackalloc int[12];
        Span<int> second = stackalloc int[12];
        first.Fill(-1);
        second.Fill(-1);
        int crossings = 0;
        for (int i = 0; i < Edges.Length; i++)
        {
            (int a, int b) = Edges[i];
            if (((solid >> a ^ solid >> b) & 1) == 0) { continue; }
            // Use the same direction for a shared edge even when adjacent cubes number it differently.
            if (a == 2 && b == 3 || a == 3 && b == 0 || a == 6 && b == 7 || a == 7 && b == 4) { (a, b) = (b, a); }
            cuts[i] = Vector3.Lerp(Corners[a], Corners[b], density[a] / (density[a] - density[b]));
            crossings |= 1 << i;
        }

        Span<int> faceCuts = stackalloc int[4];
        foreach (var face in Faces)
        {
            faceCuts[0] = face.AB; faceCuts[1] = face.BC; faceCuts[2] = face.CD; faceCuts[3] = face.DA;
            int count = 0;
            for (int i = 0; i < 4; i++)
            {
                if ((crossings & (1 << faceCuts[i])) != 0) { faceCuts[count++] = faceCuts[i]; }
            }
            if (count == 2) { Connect(first, second, faceCuts[0], faceCuts[1]); }
            if (count != 4) { continue; }

            // The bilinear saddle gives both cubes sharing this face the same connection.
            if (density[face.A] * density[face.C] >= density[face.B] * density[face.D])
            {
                Connect(first, second, face.AB, face.BC);
                Connect(first, second, face.CD, face.DA);
            }
            else
            {
                Connect(first, second, face.DA, face.AB);
                Connect(first, second, face.BC, face.CD);
            }
        }

        Span<int> loop = stackalloc int[12];
        int seen = 0;
        for (int edge = 0; edge < 12; edge++)
        {
            if ((crossings & ~seen & (1 << edge)) == 0) { continue; }
            int previous = -1, next = edge, count = 0;
            Vector3 centre = Vector3.Zero;
            do
            {
                loop[count++] = next;
                centre += cuts[next];
                seen |= 1 << next;
                int neighbour = first[next] == previous ? second[next] : first[next];
                previous = next;
                next = neighbour;
            }
            while (next >= 0 && next != edge && count < loop.Length);

            if (next != edge || count < 3) { continue; }
            if (count == 3)
            {
                Triangle(cuts[loop[0]], cuts[loop[1]], cuts[loop[2]], density, origin, step);
            }
            else
            {
                centre /= count;
                for (int i = 0; i < count; i++)
                {
                    Triangle(centre, cuts[loop[i]], cuts[loop[(i + 1) % count]], density, origin, step);
                }
            }
        }
    }

    private static void Connect(Span<int> first, Span<int> second, int a, int b)
    {
        if (first[a] < 0) { first[a] = b; } else { second[a] = b; }
        if (first[b] < 0) { first[b] = a; } else { second[b] = a; }
    }

    private void Triangle(Vector3 a, Vector3 b, Vector3 c, ReadOnlySpan<float> density, Vector3 origin, Vector3 step)
    {
        Vector3 normal = Vector3.Cross((b - a) * step, (c - a) * step);
        if (normal.LengthSquared() < 1e-12f) { return; }
        Vector3 gradient = Gradient(density, (a + b + c) / 3f, step);
        if (Vector3.Dot(normal, gradient) < 0f) { (b, c) = (c, b); normal = -normal; }
        normal.Normalize();
        Add(a); Add(b); Add(c);

        void Add(Vector3 corner)
        {
            vertices.Add(vertex(origin + corner * step, normal));
        }
    }

    private static Vector3 Gradient(ReadOnlySpan<float> d, Vector3 p, Vector3 step) => new Vector3(
        Bilerp(d[1] - d[0], d[2] - d[3], d[5] - d[4], d[6] - d[7], p.Y, p.Z),
        Bilerp(d[3] - d[0], d[2] - d[1], d[7] - d[4], d[6] - d[5], p.X, p.Z),
        Bilerp(d[4] - d[0], d[5] - d[1], d[7] - d[3], d[6] - d[2], p.X, p.Y)) / step;

    private static float Bilerp(float a, float b, float c, float d, float u, float v) =>
        MathHelper.Lerp(MathHelper.Lerp(a, b, u), MathHelper.Lerp(c, d, u), v);
}
