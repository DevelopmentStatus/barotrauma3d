using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>Solid exterior level objects authored in the stock object's local frame.</summary>
internal static class HazardMesh
{
    internal enum Kind { IceShard, CrystalShard, CrystalRock, IceStalactite, RockStalactite, Rock, Bulb, CaveVent, LavaVent, Smoker, Roots, Web, SonarFlora }
    internal enum State { Hidden, Intact, Spent }

    internal static Kind? Find(string id) => id switch
    {
        "icecaveshards" => Kind.IceShard,
        "crystalcaveshards1" or "crystalcaveshards2" => Kind.CrystalShard,
        "icecavehazards1" => Kind.IceStalactite,
        "rockcavehazards1" => Kind.RockStalactite,
        "crystalcavelevelobjects" => Kind.CrystalRock,
        "devilspikes" => Kind.Rock,
        "mushroomcavebulb1" or "mushroomcavebulb2" or "mushroomcavebulb3" or "mushroomcavebulb4" => Kind.Bulb,
        "forestcavevents" or "rockcavevents" => Kind.CaveVent,
        "lavavent" or "lavavent2" => Kind.LavaVent,
        "blacksmoker1" or "blacksmoker2" or "blacksmoker3" => Kind.Smoker,
        "forestcaveroots" => Kind.Roots,
        "web1" or "web2" or "web3" or "web4" or "web5" or "web6" or "web7" => Kind.Web,
        "sonarflora2" or "sonarflora3" or "sonarflora4" or "sonarflora5" or "sonarflora6" => Kind.SonarFlora,
        _ => null
    };

    internal static void Append(List<VertexPositionNormalColor> vertices, ExteriorLevel.Hazard hazard, Vector2 chunkOrigin, State state)
    {
        var random = new Random(hazard.Frame.X * 37 + hazard.Frame.Y * 101 + (int)hazard.Kind * 971);
        float width = hazard.Frame.Width, height = hazard.Frame.Height;
        bool hanging = hazard.Kind is Kind.IceStalactite or Kind.RockStalactite;
        Matrix transform = (hanging ? Matrix.CreateRotationX(MathHelper.Pi) * Matrix.CreateTranslation(0f, 1f, 0f) : Matrix.Identity)
            * Matrix.CreateScale(width, height, width) *
            Matrix.CreateTranslation(-hazard.Pivot.X, hazard.Pivot.Y - height, 0f) *
            Matrix.CreateScale(hazard.Scale) * Matrix.CreateRotationZ(hazard.Angle) *
            Matrix.CreateTranslation(new Vector3(hazard.Position - chunkOrigin, 0f));
        Vector3 basalt = new(0.22f, 0.25f, 0.24f);
        Vector3 rust = new(0.77f, 0.31f, 0.18f);
        Vector3 algae = new(0.38f, 0.59f, 0.30f);

        switch (hazard.Kind)
        {
            case Kind.IceShard:
            case Kind.CrystalShard:
            case Kind.CrystalRock:
            case Kind.IceStalactite:
            case Kind.RockStalactite:
            case Kind.Rock:
                Spikes();
                break;
            case Kind.CaveVent:
            case Kind.LavaVent:
            case Kind.Smoker:
                Vents();
                break;
            case Kind.Bulb:
            case Kind.SonarFlora:
                Bulbs();
                break;
            case Kind.Roots:
            case Kind.Web:
                Strands();
                break;
        }

        void Spikes()
        {
            bool crystal = hazard.Kind == Kind.CrystalShard;
            bool cutting = crystal || hazard.Kind == Kind.IceShard;
            Vector3 ice = hazard.Kind switch
            {
                Kind.CrystalShard => new(0.70f, 0.85f, 0.74f),
                Kind.IceShard => new(0.64f, 0.83f, 0.93f),
                Kind.CrystalRock => new(0.47f, 0.66f, 0.56f),
                Kind.IceStalactite => new(0.45f, 0.65f, 0.74f),
                _ => new(0.34f, 0.40f, 0.36f)
            };
            bool narrow = width < height * 0.72f;
            int count = narrow ? 3 : 6;
            Loft([new(0.50f, 0.03f, 0f), new(0.47f, 0.18f, 0f), new(0.55f, 0.32f, 0f)],
                [0.36f, 0.44f, 0.13f], 7, Vector3.Lerp(basalt, ice, 0.20f), 0);
            for (int i = 0; i < count; i++)
            {
                float x = 0.22f + 0.56f * i / (count - 1);
                float z = Jitter(0.23f);
                float top = i == count / 2 ? 0.98f : 0.45f + random.NextSingle() * 0.45f;
                float lean = (x - 0.5f) * 0.30f + Jitter(0.12f);
                Vector3 tip = new(x + lean, top, z + Jitter(0.17f));
                float girth = (narrow ? 0.19f : 0.13f) * (0.75f + random.NextSingle() * 0.55f);
                Loft([new(x, 0.11f, z), new(x + lean * 0.35f, top * 0.48f, z),
                        Vector3.Lerp(new(x, 0.11f, z), tip, 0.76f), tip],
                    [girth, girth * 0.81f, girth * 0.50f, 0.008f], 5,
                    ice, cutting ? 1 : 0, crystal && i == count / 2 ? rust : null);
            }
        }

        void Vents()
        {
            bool lava = hazard.Kind == Kind.LavaVent;
            bool cave = hazard.Kind == Kind.CaveVent;
            Vector3 stone = cave ? new(0.35f, 0.45f, 0.36f) : new(0.44f, 0.35f, 0.27f);
            Vector3 rim = lava ? rust : cave ? algae : new(0.57f, 0.61f, 0.52f);
            Loft([new(0.50f, 0.04f, 0f), new(0.50f, 0.17f, 0f), new(0.46f, 0.44f, 0f)],
                [0.31f, 0.47f, 0.12f], 9, basalt, 0);
            for (int i = 0; i < 3; i++)
            {
                float x = i == 0 ? 0.51f : 0.22f + (i - 1) * 0.55f;
                float z = i == 0 ? 0.03f : Jitter(0.24f);
                float top = i == 0 ? 0.94f : 0.35f + random.NextSingle() * 0.31f;
                float radius = i == 0 ? 0.23f : 0.13f;
                Loft([new(x, 0.14f, z), new(x + Jitter(0.06f), top * 0.66f, z),
                        new(x, top, z), new(x, top - 0.01f, z), new(x, top - 0.22f, z)],
                    [radius * 1.15f, radius * 0.77f, radius, radius * 0.64f, 0.015f],
                    8, stone, 0, rim, accentBand: 2, accentGlow: lava ? 3 : 1);
            }
        }

        void Bulbs()
        {
            bool spent = state == State.Spent;
            bool sonar = hazard.Kind == Kind.SonarFlora;
            Vector3 bloom = sonar ? new(0.40f, 0.73f, 0.78f) : new(0.62f, 0.79f, 0.37f);
            Loft([new(0.50f, 0.03f, 0f), new(0.48f, 0.14f, 0f), new(0.53f, 0.24f, 0f)],
                [0.23f, 0.37f, 0.11f], 8, basalt, 0);
            for (int i = 0; i < (spent ? 4 : 5); i++)
            {
                float angle = i * MathHelper.TwoPi / 5f;
                Vector3 centre = new(0.50f + MathF.Cos(angle) * 0.26f, 0.28f, MathF.Sin(angle) * 0.26f);
                Vector3 top = centre + new Vector3(Jitter(0.08f), 0.06f + random.NextSingle() * 0.13f, Jitter(0.07f));
                Loft([new(0.50f, 0.07f, 0f), centre, top], [0.09f, 0.11f, 0.013f], 5,
                    spent ? basalt : algae, 0);
            }
            if (spent) { return; }
            float tilt = Jitter(0.12f);
            Loft([new(0.50f, 0.16f, 0f), new(0.50f, 0.31f, 0f), new(0.50f + tilt, 0.56f, 0f),
                    new(0.50f + tilt, 0.79f, 0f), new(0.52f + tilt, 0.94f, 0.01f)],
                [0.13f, 0.29f, 0.37f, 0.29f, 0.036f], 9, bloom, sonar ? 3 : 2, algae, accentBand: 0);
        }

        void Strands()
        {
            bool web = hazard.Kind == Kind.Web;
            Vector3 fibre = web ? new(0.56f, 0.68f, 0.61f) : new(0.45f, 0.36f, 0.27f);
            var ends = new Vector3[7];
            var mids = new Vector3[ends.Length];
            for (int i = 0; i < ends.Length; i++)
            {
                float x = 0.07f + 0.86f * i / (ends.Length - 1);
                Vector3 from = new(0.50f + (x - 0.50f) * (web ? 0.70f : 0.30f), 0.03f, Jitter(0.14f));
                ends[i] = new(x, 0.79f + random.NextSingle() * 0.20f, Jitter(0.28f));
                mids[i] = Vector3.Lerp(from, ends[i], 0.55f) + new Vector3(Jitter(0.10f), 0f, Jitter(0.10f));
                Loft([from, mids[i], ends[i]], web ? [0.017f, 0.015f, 0.009f] : [0.075f, 0.045f, 0.012f],
                    5, fibre, web ? 1 : 0);
                if (i == 0) { continue; }
                if (web)
                {
                    for (int row = 0; row < 4; row++)
                    {
                        float t = (row + 0.3f) / 4f;
                        Vector3 a = Vector3.Lerp(mids[i - 1], ends[i - 1], t);
                        Vector3 b = Vector3.Lerp(mids[i], ends[i], t);
                        Loft([a, (a + b) * 0.5f - Vector3.UnitY * 0.025f, b],
                            [0.012f, 0.009f, 0.012f], 4, fibre, 1);
                    }
                }
                else
                {
                    Loft([mids[i], Vector3.Lerp(mids[i], ends[i - 1], 0.8f) + new Vector3(0f, 0f, Jitter(0.18f))],
                        [0.034f, 0.008f], 5, fibre, 0);
                }
            }
        }

        // Each ring shares its vertices with the next band. Face normals and color vary across facets.
        void Loft(Vector3[] centres, float[] radii, int sides, Vector3 tint, int glow,
            Vector3? accent = null, int accentBand = -1, int accentGlow = 2)
        {
            Vector3 axis = centres[^1] - centres[0];
            if (axis.LengthSquared() < 0.000001f) { axis = Vector3.UnitY; }
            Vector3 reference = MathF.Abs(axis.Z) > 0.9f * axis.Length() ? Vector3.UnitY : Vector3.UnitZ;
            Vector3 tangent = Vector3.Normalize(Vector3.Cross(axis, reference));
            Vector3 bitangent = Vector3.Normalize(Vector3.Cross(axis, tangent));
            float phase = random.NextSingle() * MathHelper.TwoPi;
            var rings = new Vector3[centres.Length, sides];
            for (int side = 0; side < sides; side++)
            {
                float angle = phase + side * MathHelper.TwoPi / sides;
                Vector3 radial = tangent * MathF.Cos(angle) + bitangent * MathF.Sin(angle);
                radial *= 0.83f + 0.33f * random.NextSingle();
                for (int ring = 0; ring < centres.Length; ring++)
                {
                    rings[ring, side] = Vector3.Transform(centres[ring] + radial * radii[ring], transform);
                }
            }
            Vector3 bottom = Vector3.Transform(centres[0], transform);
            Vector3 top = Vector3.Transform(centres[^1], transform);
            for (int side = 0; side < sides; side++)
            {
                int next = (side + 1) % sides;
                float shade = 0.70f + random.NextSingle() * 0.38f;
                for (int ring = 1; ring < centres.Length; ring++)
                {
                    bool marked = accent.HasValue && (accentBand < 0 ? ring == centres.Length - 1 : ring - 1 == accentBand);
                    Vector3 face = (marked ? accent!.Value : tint) * shade;
                    int faceGlow = marked ? accentGlow : glow;
                    Triangle(rings[ring - 1, side], rings[ring - 1, next], rings[ring, next], face, faceGlow);
                    Triangle(rings[ring - 1, side], rings[ring, next], rings[ring, side], face, faceGlow);
                }
                Triangle(bottom, rings[0, next], rings[0, side], tint * 0.55f, 0);
                Triangle(top, rings[centres.Length - 1, side], rings[centres.Length - 1, next], tint * shade, glow);
            }
        }

        void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 tint, int glow)
        {
            Vector3 normal = Vector3.Cross(b - a, c - a);
            if (normal.LengthSquared() < 0.0000000001f) { return; }
            normal.Normalize();
            var color = new Color(new Vector4(tint, glow / 255f));
            vertices.Add(new VertexPositionNormalColor(a, normal, color));
            vertices.Add(new VertexPositionNormalColor(b, normal, color));
            vertices.Add(new VertexPositionNormalColor(c, normal, color));
        }

        float Jitter(float amplitude) => (random.NextSingle() * 2f - 1f) * amplitude;
    }
}
