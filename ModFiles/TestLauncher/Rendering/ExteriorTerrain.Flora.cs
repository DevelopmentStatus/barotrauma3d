using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Seafloor plant life grown on the chunk's rock surface: kelp, seagrass tufts, branching coral, tube sponges
/// and bioluminescent bulbs. Patches come from low-frequency noise, so meadows and bare rock alternate.
///
/// Vertex alpha carries two 4-bit values for the rock shader: <c>alpha = sway * 16 + glow</c>. Sway (0–15) is
/// how far the vertex moves with the water; glow (0–15) makes it emissive. Rock and debris use alpha 0.
/// </summary>
internal sealed partial class ExteriorTerrain
{
    /// <summary>Stop growing plants in a chunk past this many vertices.</summary>
    private const int FloraVertexBudget = 120_000;

    /// <summary>Grows plants on the chunk's rock vertices (chunk-local positions with smooth normals).</summary>
    private int AddFlora(Point key, Vector2 origin, IEnumerable<VertexPositionNormalColor> surface,
        List<VertexPositionNormalColor> vertices, CancellationToken cancel)
    {
        FloraMix mix = look.Flora;
        var random = new Random(unchecked(seed * 31 ^ key.X * 83492791 ^ key.Y * 297121507));
        int plants = 0, start = vertices.Count, visited = 0;
        foreach (VertexPositionNormalColor point in surface)
        {
            if ((++visited & 1023) == 0) { cancel.ThrowIfCancellationRequested(); }
            if (vertices.Count - start > FloraVertexBudget) { break; }
            Vector3 p = point.Position, n = point.Normal;
            // Nothing grows where the submarine's rooms pass, so no plant can poke through the hull.
            float clearance = MathF.Abs(p.Z) - hullKeep;
            if (clearance < 0f) { continue; }
            Vector3 world = p + new Vector3(origin, 0f);
            // Meadows: dense in noise patches, sparse elsewhere. A second field picks what grows there.
            float meadow = MathHelper.SmoothStep(0f, 1f, Math.Clamp((noise.Fbm(world * 0.06f + new Vector3(13f), 2) + 0.15f) / 0.5f, 0f, 1f));
            float kind = noise.Fbm(world * 0.11f + new Vector3(-41f, 7f, 3f), 2);
            float flat = n.Y;
            // Chance per surface vertex (roughly 4–8 per square metre). Sized so a lush chunk stays well under budget.
            // The biome's mix scales each plant type.
            float grass = flat > 0.55f ? (0.016f + 0.07f * meadow) * (kind < 0.1f ? 1f : 0.4f) * mix.Grass : 0f;
            float kelp = flat > 0.6f ? 0.016f * meadow * (kind < -0.05f ? 1.6f : 0.5f) * mix.Kelp : 0f;
            float coral = flat > 0.15f ? 0.008f * (0.3f + meadow) * (kind > 0.05f ? 2f : 0.5f) * mix.Coral : 0f;
            float sponge = flat > 0.35f ? 0.006f * (0.4f + meadow) * mix.Sponge : 0f;
            // Glowing bulbs also cling to walls and under ledges.
            float bulb = flat > -0.3f ? 0.004f * (0.5f + meadow) * mix.Bulb : 0f;
            // Tubeworm colonies cling to walls and ledges alike.
            float tubeworm = flat > -0.5f ? 0.004f * (0.4f + meadow) * mix.Tubeworm : 0f;
            float mushroom = flat > 0.45f ? 0.005f * (0.3f + meadow) * (kind > -0.1f ? 1.5f : 0.5f) * mix.Mushroom : 0f;
            float roll = random.NextSingle();
            if (roll < grass) { Seagrass(p, n, random); }
            else if ((roll -= grass) < kelp)
            {
                float height = 1.5f + random.NextSingle() * random.NextSingle() * 6f;
                if (clearance < height * 0.3f) { continue; }
                Kelp(p, n, height, random);
            }
            else if ((roll -= kelp) < coral) { Coral(p, n, random); }
            else if ((roll -= coral) < sponge) { Sponges(p, n, random); }
            else if ((roll -= sponge) < bulb) { Bulbs(p, n, random); }
            else if ((roll -= bulb) < mushroom)
            {
                if (clearance < 1.2f) { continue; }
                Mushrooms(p, n, random);
            }
            else if ((roll -= mushroom) < tubeworm) { Tubeworms(p, n, random); }
            else { continue; }
            plants++;
        }
        return plants;

        void Seagrass(Vector3 p, Vector3 n, Random random)
        {
            int blades = 3 + random.Next(5);
            Vector3 tint = Vector3.Lerp(look.Grass.Low, look.Grass.High, random.NextSingle());
            for (int i = 0; i < blades; i++)
            {
                Vector3 offset = Tangent(n, random) * random.NextSingle() * 0.35f;
                float height = 0.25f + random.NextSingle() * 0.8f;
                Vector3 grow = Vector3.Normalize(Vector3.UnitY * 0.7f + n * 0.3f + Horizontal(random) * 0.35f);
                Ribbon(p + offset - n * 0.05f, grow, Horizontal(random) * 0.3f, height, 0.03f + random.NextSingle() * 0.03f,
                    2, 1.2f, tint * (0.85f + random.NextSingle() * 0.3f), tint * 1.35f, 0.9f, random);
            }
        }

        void Kelp(Vector3 p, Vector3 n, float height, Random random)
        {
            int fronds = 1 + random.Next(3);
            Vector3 low = look.Grass.Low * 0.85f, high = look.Grass.High * 1.1f;
            for (int i = 0; i < fronds; i++)
            {
                Vector3 offset = Tangent(n, random) * random.NextSingle() * 0.4f;
                Vector3 grow = Vector3.Normalize(Vector3.UnitY * 0.9f + n * 0.1f + Horizontal(random) * 0.12f);
                float h = height * (0.7f + random.NextSingle() * 0.3f);
                // Lean mostly along X, so tall fronds don't reach toward the hull's depth.
                Vector3 lean = new((random.NextSingle() - 0.5f) * 0.5f, 0f, (random.NextSingle() - 0.5f) * 0.12f);
                Ribbon(p + offset - n * 0.1f, grow, lean, h, 0.14f + random.NextSingle() * 0.16f,
                    6 + (int)(h * 1.2f), 2.6f, low, high, 1f, random);
            }
        }

        void Coral(Vector3 p, Vector3 n, Random random)
        {
            Vector3 colour = look.Coral[random.Next(look.Coral.Length)] * (0.8f + random.NextSingle() * 0.35f);
            Vector3 up = Vector3.Normalize(n * 0.6f + Vector3.UnitY * 0.4f);
            Branch(p - n * 0.05f, up, 0.3f + random.NextSingle() * 0.4f, 0.05f, 2, 0f);

            void Branch(Vector3 from, Vector3 direction, float length, float radius, int depth, float sway)
            {
                Vector3 to = from + direction * length;
                float swayTip = sway + length * 3f;
                Prism(from, to, radius, radius * 0.75f, 4, colour, sway, swayTip, 0f, cap: depth == 0);
                if (depth == 0) { return; }
                int children = 2 + random.Next(2);
                for (int i = 0; i < children; i++)
                {
                    Vector3 spread = Vector3.Normalize(direction + Tangent(direction, random) * (0.55f + random.NextSingle() * 0.5f));
                    Branch(to, spread, length * (0.65f + random.NextSingle() * 0.2f), radius * 0.72f, depth - 1, swayTip);
                }
            }
        }

        void Sponges(Vector3 p, Vector3 n, Random random)
        {
            int tubes = 2 + random.Next(4);
            Vector3 colour = Vector3.Lerp(look.Sponge.A, look.Sponge.B, random.NextSingle());
            for (int i = 0; i < tubes; i++)
            {
                Vector3 at = p + Tangent(n, random) * random.NextSingle() * 0.3f - n * 0.05f;
                Vector3 up = Vector3.Normalize(n + Tangent(n, random) * 0.3f);
                float height = 0.25f + random.NextSingle() * 0.6f;
                float radius = 0.06f + random.NextSingle() * 0.1f;
                Prism(at, at + up * height, radius * 0.9f, radius, 6, colour * (0.85f + random.NextSingle() * 0.3f), 0f, height * 2f, 0f, cap: false);
            }
        }

        void Bulbs(Vector3 p, Vector3 n, Random random)
        {
            int count = 3 + random.Next(5);
            Vector3 light = look.Glow[random.Next(look.Glow.Length)];
            Vector3 stalk = look.Grass.Low * 0.85f;
            for (int i = 0; i < count; i++)
            {
                Vector3 at = p + Tangent(n, random) * random.NextSingle() * 0.4f - n * 0.03f;
                // Stalks bend upward even from walls.
                Vector3 up = Vector3.Normalize(n + Vector3.UnitY * 0.5f + Tangent(n, random) * 0.3f);
                float height = 0.15f + random.NextSingle() * 0.5f;
                Vector3 top = at + up * height;
                float sway = height * 6f;
                Prism(at, top, 0.012f, 0.01f, 3, stalk, 0f, sway, 0f);
                Bulb(top + up * 0.04f, 0.04f + random.NextSingle() * 0.07f, light * (0.75f + random.NextSingle() * 0.25f), sway);
            }
        }

        // A colony of pale tubes, each topped by a feathery red plume that sways and glows faintly.
        void Tubeworms(Vector3 p, Vector3 n, Random random)
        {
            int count = 5 + random.Next(9);
            Vector3 tube = new(0.80f, 0.78f, 0.72f);
            Vector3 plume = Vector3.Lerp(new Vector3(0.85f, 0.18f, 0.16f), new Vector3(0.95f, 0.45f, 0.55f), random.NextSingle());
            for (int i = 0; i < count; i++)
            {
                Vector3 at = p + Tangent(n, random) * random.NextSingle() * 0.45f - n * 0.04f;
                // Tubes grow out of the wall and curve upward.
                Vector3 up = Vector3.Normalize(n * 0.6f + Vector3.UnitY * 0.4f + Tangent(n, random) * 0.15f);
                float height = 0.3f + random.NextSingle() * 0.9f;
                Vector3 top = at + up * height;
                Prism(at, top, 0.035f, 0.03f, 5, tube * (0.85f + random.NextSingle() * 0.2f), 0f, height * 1.5f, 0f, cap: false);
                // The plume: a short flared cone of fronds, glowing so it reads in the dark.
                float flare = 0.06f + random.NextSingle() * 0.05f;
                Prism(top, top + up * 0.12f, 0.03f, flare, 6, plume, height * 1.5f, height * 1.5f + 2f, 3f, cap: false);
            }
        }

        // A cluster of stalked caps with glowing gills underneath: one tall one and a few small ones around it.
        void Mushrooms(Vector3 p, Vector3 n, Random random)
        {
            int count = 1 + random.Next(4);
            Vector3 gills = look.Glow[random.Next(look.Glow.Length)];
            for (int i = 0; i < count; i++)
            {
                float size = i == 0 ? 0.8f + random.NextSingle() * 1.4f : 0.25f + random.NextSingle() * 0.5f;
                Vector3 at = p + (i == 0 ? Vector3.Zero : Tangent(n, random) * (0.3f + random.NextSingle() * 0.5f)) - n * 0.05f;
                Vector3 up = Vector3.Normalize(Vector3.UnitY * 0.8f + n * 0.2f + Horizontal(random) * 0.15f);
                float height = size * (0.8f + random.NextSingle() * 0.5f);
                float capRadius = size * (0.45f + random.NextSingle() * 0.25f);
                Vector3 top = at + up * height;
                Vector3 stem = Vector3.Lerp(look.Sponge.A, Vector3.One * 0.7f, 0.3f) * (0.85f + random.NextSingle() * 0.2f);
                Vector3 capColour = look.Sponge.B * (0.8f + random.NextSingle() * 0.3f);
                Prism(at, top, size * 0.09f, size * 0.06f, 6, stem, 0f, height * 0.6f, 0f, cap: false);
                // Domed cap, then a shallow glowing cone underneath for the gills.
                Prism(top - up * capRadius * 0.15f, top + up * capRadius * 0.45f, capRadius, capRadius * 0.2f, 8,
                    capColour, height * 0.6f, height * 0.7f, 0f);
                Prism(top - up * capRadius * 0.15f, top - up * capRadius * 0.05f, capRadius * 0.98f, size * 0.07f, 8,
                    gills * 0.8f, height * 0.6f, height * 0.6f, 9f, cap: false);
            }
        }

        // A tapering, slightly twisting strip that bends with its lean and sways more toward the tip.
        void Ribbon(Vector3 basePoint, Vector3 grow, Vector3 lean, float height, float width, int segments,
            float twist, Vector3 low, Vector3 high, float swayScale, Random random)
        {
            Vector3 side = Vector3.Normalize(Vector3.Cross(grow, Horizontal(random) + new Vector3(0f, 0.001f, 0f)));
            float phase = random.NextSingle() * MathHelper.TwoPi;
            Vector3 previousLeft = default, previousRight = default;
            float previousSway = 0f;
            Vector3 previousColour = low;
            for (int k = 0; k <= segments; k++)
            {
                float t = k / (float)segments;
                Vector3 centre = basePoint + grow * height * t + lean * height * t * t;
                float angle = phase + t * twist;
                Vector3 across = Vector3.Normalize(side * MathF.Cos(angle) + Vector3.Cross(grow, side) * MathF.Sin(angle));
                // Blade shape: narrow at the base, widest past the middle, pointed tip.
                float w = width * (0.35f + MathF.Sin(MathF.PI * MathF.Min(t * 1.15f, 1f)) * 0.9f);
                Vector3 left = centre - across * w * 0.5f, right = centre + across * w * 0.5f;
                float sway = MathF.Min(15f, t * t * 15f * swayScale + t * 3f);
                Vector3 colour = Vector3.Lerp(low, high, t);
                if (k > 0)
                {
                    Quad(previousLeft, previousRight, right, left, previousColour, colour, previousSway, sway, 0f);
                }
                previousLeft = left; previousRight = right; previousSway = sway; previousColour = colour;
            }
        }

        // An n-sided tube from a to b; optionally capped at b.
        void Prism(Vector3 a, Vector3 b, float radiusA, float radiusB, int sides, Vector3 colour,
            float swayA, float swayB, float glow, bool cap = true)
        {
            Vector3 axis = b - a;
            if (axis.LengthSquared() < 1e-8f) { return; }
            axis.Normalize();
            Vector3 u = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.95f ? Vector3.UnitY : Vector3.UnitX));
            Vector3 v = Vector3.Cross(axis, u);
            Vector3 dark = colour * 0.75f;
            for (int i = 0; i < sides; i++)
            {
                float a0 = i * MathHelper.TwoPi / sides, a1 = (i + 1) * MathHelper.TwoPi / sides;
                Vector3 r0 = u * MathF.Cos(a0) + v * MathF.Sin(a0), r1 = u * MathF.Cos(a1) + v * MathF.Sin(a1);
                Quad(a + r0 * radiusA, a + r1 * radiusA, b + r1 * radiusB, b + r0 * radiusB, dark, colour, swayA, swayB, glow);
                if (cap)
                {
                    Triangle(b, b + r0 * radiusB, b + r1 * radiusB, colour, swayB, glow);
                }
            }
        }

        // An octahedron, lit from within.
        void Bulb(Vector3 centre, float radius, Vector3 colour, float sway)
        {
            Span<Vector3> axes = stackalloc Vector3[] { Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitX, -Vector3.UnitZ };
            Vector3 top = centre + Vector3.UnitY * radius * 1.2f, bottom = centre - Vector3.UnitY * radius * 0.9f;
            for (int i = 0; i < 4; i++)
            {
                Vector3 a = centre + axes[i] * radius, b = centre + axes[(i + 1) % 4] * radius;
                Triangle(top, a, b, colour, sway, 14f);
                Triangle(bottom, b, a, colour, sway, 14f);
            }
        }

        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 colourAB, Vector3 colourCD, float swayAB, float swayCD, float glow)
        {
            Vector3 normal = Face(a, b, c);
            Add(a, normal, colourAB, swayAB, glow); Add(b, normal, colourAB, swayAB, glow); Add(c, normal, colourCD, swayCD, glow);
            Add(a, normal, colourAB, swayAB, glow); Add(c, normal, colourCD, swayCD, glow); Add(d, normal, colourCD, swayCD, glow);
        }

        void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 colour, float sway, float glow)
        {
            Vector3 normal = Face(a, b, c);
            Add(a, normal, colour, sway, glow); Add(b, normal, colour, sway, glow); Add(c, normal, colour, sway, glow);
        }

        void Add(Vector3 position, Vector3 normal, Vector3 colour, float sway, float glow) =>
            vertices.Add(new VertexPositionNormalColor(position, normal, Packed(colour, sway, glow)));
    }

    /// <summary>Albedo with the shader's sway and glow packed into alpha.</summary>
    private static Color Packed(Vector3 colour, float sway, float glow)
    {
        int s = Math.Clamp((int)MathF.Round(sway), 0, 15), g = Math.Clamp((int)MathF.Round(glow), 0, 15);
        Vector3 c = Vector3.Clamp(colour, Vector3.Zero, Vector3.One) * 255f;
        return new Color((int)c.X, (int)c.Y, (int)c.Z, s * 16 + g);
    }

    private static Vector3 Face(Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 normal = Vector3.Cross(b - a, c - a);
        return normal.LengthSquared() > 1e-14f ? Vector3.Normalize(normal) : Vector3.UnitY;
    }

    private static Vector3 Horizontal(Random random)
    {
        float angle = random.NextSingle() * MathHelper.TwoPi;
        return new Vector3(MathF.Cos(angle), 0f, MathF.Sin(angle));
    }

    /// <summary>A random unit vector perpendicular to <paramref name="n"/>.</summary>
    private static Vector3 Tangent(Vector3 n, Random random)
    {
        Vector3 u = Vector3.Normalize(Vector3.Cross(n, MathF.Abs(n.Y) < 0.95f ? Vector3.UnitY : Vector3.UnitX));
        Vector3 v = Vector3.Cross(n, u);
        float angle = random.NextSingle() * MathHelper.TwoPi;
        return u * MathF.Cos(angle) + v * MathF.Sin(angle);
    }
}
