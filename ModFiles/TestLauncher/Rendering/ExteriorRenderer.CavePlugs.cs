using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

internal sealed partial class ExteriorRenderer
{
    private static readonly Vector4 RockMaterial = new(1f, 1f, 1f, 0f);
    // Stock draws spires with their own pale grey cobbled sprite, a step lighter than the level rock.
    private static readonly Vector3 SpireTint = new(1.30f, 1.32f, 1.36f);
    private static readonly Vector3 SpireChips = new(0.50f, 0.52f, 0.55f);
    private static readonly Vector3 IceChips = new(0.41f, 0.55f, 0.63f);
    private static readonly Vector3 RockChips = new(0.47f, 0.41f, 0.34f);
    private const int MaxChips = 96;
    private static readonly Vector3[] ChipCorners =
        [new(-0.79f, -0.14f, -0.35f), new(0.6f, 0.18f, -0.52f), new(0.81f, -0.18f, 0.26f),
        new(-0.38f, 0.15f, 0.59f), new(-0.29f, 0.69f, 0.05f), new(0.16f, -0.54f, 0.15f)];
    private static readonly int[] ChipFaces = [0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 4, 1, 0, 5, 2, 1, 5, 3, 2, 5, 0, 3, 5];
    private readonly Dictionary<object, Wall> cavePlugs = new(ReferenceEqualityComparer.Instance);
    /// <summary>Cave plugs and ice spires: the destructible walls whose stock hit effects are placed in 3D.</summary>
    private readonly Dictionary<object, Wall> breakables = new(ReferenceEqualityComparer.Instance);
    private readonly List<WallChip> chips = [];
    private readonly VertexPositionNormalColor[] chipVertices = new VertexPositionNormalColor[MaxChips * ChipFaces.Length];

    /// <summary>Where a breakable wall was struck. Chips is the rock-chip albedo; Dust tints the stock particles.</summary>
    internal readonly record struct WallImpact(Vector3 Point, Vector3 Normal, Vector3 Chips, Vector3 Dust);

    internal WallImpact? CaveImpact(object source, Vector2? stockHit, Vector3 eye, Vector3 aim, float time)
    {
        if (!preparation.IsCompletedSuccessfully || !breakables.TryGetValue(source, out Wall? wall) || reader.Destroyed(source))
        {
            return null;
        }
        Vector2 centre = wall.Source.InitialPosition;
        Vector2 eyeXY = new(eye.X, eye.Y);
        Vector2 target = stockHit ?? centre;
        if (Vector2.DistanceSquared(eyeXY, target) > viewDistance * viewDistance) { return null; }

        if (stockHit.HasValue || wall.LastImpact is null)
        {
            float max = Vector3.Distance(eye, new Vector3(target, eye.Z)) + 6f;
            float distance = wall.Cast(eye, aim, max);
            Vector3 hit = eye + aim * distance;
            Vector2 hitXY = new(hit.X, hit.Y);
            if (distance <= 0f || distance >= max || Vector2.DistanceSquared(hitXY, target) > 9f)
            {
                // Stock supplies an XY impact for hitscan, blast and remote damage. Approach the struck
                // side of the wall at the viewer's depth, then fall back to the simulation plane.
                Vector2 side = target - centre;
                if (side.LengthSquared() < 0.01f) { side = eyeXY - centre; }
                side = side.LengthSquared() > 0.01f ? Vector2.Normalize(side) : Vector2.UnitX;
                aim = new Vector3(-side, 0f);
                max = wall.Radius + 1f;
                Vector3 start = new(centre + side * max, eye.Z);
                distance = wall.Cast(start, aim, max);
                if (distance >= max)
                {
                    start.Z = 0f;
                    distance = wall.Cast(start, aim, max);
                    if (distance >= max) { return null; }
                }
                hit = start + aim * distance;
            }
            Vector3 normal = wall.Terrain.PlugNormal(hit - new Vector3(centre, 0f), -aim);
            if (Vector3.Dot(normal, aim) > 0f) { normal = -normal; }
            wall.LastImpact = wall.Source.Cave is { } cave
                ? cave.Icy ? new WallImpact(hit, normal, IceChips, Vector3.One)
                    : new WallImpact(hit, normal, RockChips, new Vector3(0.93f, 0.82f, 0.70f))
                : new WallImpact(hit, normal, SpireChips, new Vector3(0.86f, 0.88f, 0.92f));
        }

        WallImpact impact = wall.LastImpact.Value;
        if (!stockHit.HasValue) { ScatterChips(impact, time); }
        return impact;
    }

    private void ScatterChips(WallImpact impact, float time)
    {
        Random random = Random.Shared;
        Vector3 across = Vector3.Cross(impact.Normal, MathF.Abs(impact.Normal.Y) < 0.85f ? Vector3.Up : Vector3.UnitX);
        across.Normalize();
        Vector3 along = Vector3.Cross(impact.Normal, across);
        for (int i = 0; i < 7; i++)
        {
            if (chips.Count >= MaxChips) { chips.RemoveAt(0); }
            Vector3 spread = across * (random.NextSingle() - 0.5f) + along * (random.NextSingle() - 0.5f);
            Vector3 point = impact.Point + impact.Normal * 0.33f + spread * 0.55f;
            Vector3 velocity = impact.Normal * (0.7f + random.NextSingle() * 1.8f) + spread * 2.9f + Vector3.Up * 0.28f;
            float size = 0.14f + random.NextSingle() * 0.28f;
            // Terrain alpha encodes plant sway and glow. Rock chips carry neither.
            Color colour = new(new Vector4(impact.Chips * (0.78f + random.NextSingle() * 0.25f), 0f));
            chips.Add(new WallChip(point, velocity, size, random.NextSingle() * 10f, time,
                1.6f + random.NextSingle() * 1.4f, colour));
        }
    }

    private void DrawChips(GraphicsDevice graphics, float time)
    {
        chips.RemoveAll(chip => time - chip.Start >= chip.Lifetime);
        int count = 0;
        foreach (WallChip chip in chips)
        {
            float age = MathF.Max(0f, time - chip.Start);
            float scale = chip.Size * Math.Clamp((chip.Lifetime - age) / 0.45f, 0f, 1f);
            Vector3 p = chip.Position + chip.Velocity * (age / (1f + age)) - Vector3.Up * (0.36f * age * age);
            Matrix turn = Matrix.CreateFromYawPitchRoll(chip.Spin + age * 2.2f, chip.Spin * 0.7f - age * 1.5f, age);
            for (int i = 0; i < ChipFaces.Length; i += 3)
            {
                Vector3 a = Vector3.TransformNormal(ChipCorners[ChipFaces[i]], turn);
                Vector3 b = Vector3.TransformNormal(ChipCorners[ChipFaces[i + 1]], turn);
                Vector3 c = Vector3.TransformNormal(ChipCorners[ChipFaces[i + 2]], turn);
                Vector3 normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
                chipVertices[count++] = new(p + a * scale, normal, chip.Colour);
                chipVertices[count++] = new(p + b * scale, normal, chip.Colour);
                chipVertices[count++] = new(p + c * scale, normal, chip.Colour);
            }
        }
        if (count == 0) { return; }
        if (rock is not null)
        {
            rock.SetChunk(new Vector3(-shipOrigin, 0f), Vector2.Zero, RockMaterial);
            rock.Apply();
            graphics.DrawUserPrimitives(PrimitiveType.TriangleList, chipVertices, 0, count / 3);
        }
        else if (fallback is not null)
        {
            fallback.World = Matrix.CreateTranslation(new Vector3(-shipOrigin, 0f));
            fallback.DiffuseColor = Vector3.One;
            foreach (EffectPass pass in fallback.CurrentTechnique.Passes)
            {
                pass.Apply();
                graphics.DrawUserPrimitives(PrimitiveType.TriangleList, chipVertices, 0, count / 3);
            }
        }
    }

    private readonly record struct WallChip(Vector3 Position, Vector3 Velocity, float Size, float Spin,
        float Start, float Lifetime, Color Colour);
}
