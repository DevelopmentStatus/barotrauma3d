using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Builds a 3D staircase from a vanilla stair structure. The stock sprite is a side view (stringer beam plus
/// handrail on posts), so it is placed twice, once per side of the stair, and cut out by the alpha test. The
/// steps between the two sides are generated, with a see-through grate: in the game characters walk through
/// stairs, and a grate keeps that from looking like walking through a solid block.
/// </summary>
internal static class StairMesh
{
    /// <summary>Stair width across the room, centred on the walking line z = 0.</summary>
    internal const float Width = 1.2f;

    private const float SlabThickness = 0.04f;
    private const float StepRun = 0.25f;
    private const float LipHeight = 0.04f;
    private const float GrateTile = 0.25f;
    private const float LandingHeadroom = 1.8f;
    private const float LandingHalfWidth = Width / 2 + 0.05f;

    /// <summary>Stringer and handrail on both sides, textured with the stair sprite.</summary>
    internal static void AddSides(SurfaceMesh mesh, ShipTraversal stair, bool mirror)
    {
        RoomRect b = stair.Bounds;
        foreach (float z in new[] { -Width / 2, -Width / 2 + SlabThickness, Width / 2 - SlabThickness, Width / 2 })
        {
            mesh.Add(stair.Sprite, new(b.Left, b.Bottom, z), new(b.Width, 0, 0), new(0, b.Height, 0),
                b.Width, b.Height, mirror);
        }
    }

    /// <summary>
    /// Which way the stair climbs and whether its sprite must be mirrored to match. The game's
    /// <c>StairDirection</c> is the truth (it includes an editor flip); the sprite's own slope is read from its
    /// pixels (every vanilla stair sprite climbs to the right).
    /// </summary>
    internal static (bool RisesRight, bool Mirror) Orient(ShipTraversal stair)
    {
        bool spriteRisesRight = SpriteRisesRight(stair.Sprite) ?? true;
        bool risesRight = stair.RisesRight ?? (stair.Mirror ? !spriteRisesRight : spriteRisesRight);
        return (risesRight, risesRight != spriteRisesRight);
    }

    /// <summary>Grate treads, each with a short front lip, along the 45° walking line.</summary>
    internal static void AddTreads(SurfaceMesh mesh, ShipTraversal stair, RoomSprite grate, bool risesRight,
        StairLandings landings)
    {
        (float left, float right, float low, float high) = WalkingRun(stair.Bounds, risesRight, landings);
        int steps = Math.Max(1, (int)MathF.Round((right - left) / StepRun));
        float run = (right - left) / steps;
        float inner = Width / 2 - SlabThickness;
        for (int i = 0; i < steps; i++)
        {
            float x0 = left + i * run;
            float y = MathHelper.Lerp(low, high, risesRight ? (i + 0.5f) / steps : (steps - i - 0.5f) / steps);
            mesh.Add(grate, new(x0, y, -inner), new(run, 0, 0), new(0, 0, 2 * inner), GrateTile, GrateTile);
            // The lip faces down the stair: on the tread's lower end.
            float lipX = risesRight ? x0 : x0 + run;
            mesh.Add(grate, new(lipX, y - LipHeight, -inner), new(0, 0, 2 * inner), new(0, LipHeight, 0),
                GrateTile, GrateTile);
        }
    }

    internal static bool IsInteriorDeck(RoomRect deck, RoomRect hull) =>
        deck.Left < hull.Right && deck.Right > hull.Left &&
        deck.Bottom > hull.Bottom && deck.Top < hull.Top - 0.25f &&
        deck.Top > hull.Bottom + 0.25f;

    internal static float LandingDistance(ShipTraversal stair, RoomRect deck, bool upper)
    {
        bool risesRight = stair.RisesRight ?? !stair.Mirror;
        (float left, float right, float low, float high) = WalkingRun(stair.Bounds, risesRight, default);
        bool rightEnd = upper == risesRight;
        float horizontal = MathF.Abs((rightEnd ? right : left) - (rightEnd ? deck.Left : deck.Right));
        float vertical = MathF.Abs((upper ? high : low) - deck.Top);
        return right - left > 0.5f && horizontal <= 0.35f && vertical <= 0.70f
            ? horizontal + vertical : float.PositiveInfinity;
    }

    /// <summary>
    /// A platform (walk-through deck): a grate floor across the room's depth at the platform's top, with the
    /// stock sprite (the deck's side view) as its edge on the back and front walls.
    /// </summary>
    internal static void AddPlatform(SurfaceMesh deck, SurfaceMesh edges, ShipTraversal platform, RoomSprite grate,
        float halfDepth, ShipLayout layout, (float From, float To)[] spans)
    {
        RoomRect b = platform.Bounds;
        float inner = halfDepth - 0.02f;
        (float From, float To)[] openings = PlatformOpenings(platform, layout).OrderBy(opening => opening.From).ToArray();
        // Keep the sprite's aspect; the structure resizes horizontally, so the sprite tiles along it.
        Rectangle source = platform.Sprite.Source;
        float tile = b.Height * source.Width / Math.Max(1, source.Height);
        foreach ((float start, float end) in spans)
        {
            if (!openings.Any(opening => opening.To > start && opening.From < end))
            {
                AddGrate(start, end, -inner, inner);
            }
            else
            {
                AddGrate(start, end, -inner, -LandingHalfWidth);
                AddGrate(start, end, LandingHalfWidth, inner);
                float next = start;
                foreach (var opening in openings)
                {
                    if (opening.To <= start || opening.From >= end) { continue; }
                    AddGrate(next, MathF.Max(start, opening.From), -LandingHalfWidth, LandingHalfWidth);
                    next = MathF.Max(next, MathF.Min(end, opening.To));
                }
                AddGrate(next, end, -LandingHalfWidth, LandingHalfWidth);
            }

            foreach (float z in new[] { -inner, inner })
            {
                edges.Add(platform.Sprite, new(start, b.Bottom, z), new(end - start, 0, 0), new(0, b.Height, 0),
                    tile, b.Height, platform.Mirror);
            }
        }

        void AddGrate(float from, float to, float back, float front)
        {
            if (to <= from || front <= back) { return; }
            deck.Add(grate, new(from, b.Top, back), new(to - from, 0, 0), new(0, 0, front - back),
                GrateTile, GrateTile);
        }
    }

    private static (float Left, float Right, float Low, float High) WalkingRun(RoomRect b, bool risesRight, StairLandings landings)
    {
        // The game's 45° stair body runs through the structure centre, clipped to the bounds.
        float half = MathF.Min(b.Width, b.Height) / 2;
        float midY = (b.Top + b.Bottom) / 2;
        float left = b.MidX - half, right = b.MidX + half;
        float low = midY - half, high = midY + half;
        RaisedDeck? leftDeck = risesRight ? landings.Lower : landings.Upper;
        RaisedDeck? rightDeck = risesRight ? landings.Upper : landings.Lower;
        float leftEnd = leftDeck?.Bounds.Right ?? left;
        float rightEnd = rightDeck?.Bounds.Left ?? right;
        float lowerY = landings.Lower?.Bounds.Top ?? low;
        float upperY = landings.Upper?.Bounds.Top ?? high;
        return leftEnd < rightEnd && lowerY < upperY ? (leftEnd, rightEnd, lowerY, upperY) : (left, right, low, high);
    }

    internal static IEnumerable<(float From, float To)> PlatformOpenings(ShipTraversal platform, ShipLayout layout)
    {
        RoomRect b = platform.Bounds;
        foreach (ShipTraversal stair in layout.Traversal)
        {
            if (stair.Ladder || stair.Platform || !ReferenceEquals(stair.Owner, platform.Owner)) { continue; }
            bool risesRight = stair.RisesRight ?? !stair.Mirror;
            (float left, float right, float low, float high) =
                WalkingRun(stair.Bounds, risesRight, layout.StairDecks.GetValueOrDefault(stair));
            if (right <= left || b.Top <= low + 0.5f || b.Top > high + StepRun) { continue; }

            // Open the deck above the upper treads until the stair meets it. The lower end needs room for a character.
            float lowX = risesRight ? left : right, highX = risesRight ? right : left;
            float approach = MathHelper.Lerp(lowX, highX, Math.Clamp((b.Top - LandingHeadroom - low) / (high - low), 0f, 1f));
            float landing = MathHelper.Lerp(lowX, highX, Math.Clamp((b.Top - low) / (high - low), 0f, 1f));
            float from = MathF.Max(b.Left, MathF.Min(approach, landing));
            float to = MathF.Min(b.Right, MathF.Max(approach, landing));
            if (to > from) { yield return (from, to); }
        }
    }

    /// <summary>The unflipped sprite's slope: the end whose opaque pixels reach higher is the top.</summary>
    private static bool? SpriteRisesRight(RoomSprite sprite)
    {
        Rectangle r = sprite.Source;
        if (r.Width < 3 || r.Height < 3 || sprite.Texture.Format != SurfaceFormat.Color) { return null; }
        var pixels = new Color[r.Width * r.Height];
        try { sprite.Texture.GetData(0, r, pixels, 0, pixels.Length); }
        catch (Exception) { return null; }
        int third = Math.Max(1, r.Width / 3);
        int leftTop = TopRow(0, third), rightTop = TopRow(r.Width - third, r.Width);
        return leftTop == rightTop ? null : rightTop < leftTop;

        int TopRow(int from, int to)
        {
            for (int y = 0; y < r.Height; y++)
            {
                for (int x = from; x < to; x++)
                {
                    if (pixels[y * r.Width + x].A > 128) { return y; }
                }
            }
            return r.Height;
        }
    }

    /// <summary>
    /// Platforms get a grate deck near a hull floor or where they connect to a stair or ladder.
    /// The hatch supplies geometry inside its cutout. Keep the authored spans beyond it.
    /// </summary>
    internal static IEnumerable<(float From, float To)> PlatformDeckSpans(ShipTraversal platform, ShipLayout layout)
    {
        const float near = 0.35f;
        const float minimumSpan = 0.002f;
        RoomRect b = platform.Bounds;
        // Match the walking surface so a hatch below the platform's side sprite doesn't hide the deck.
        RoomRect[] hatches = layout.Portals.Where(portal => !portal.WallGap && portal.Item is not null
            && portal.Cells.Any(cell => ReferenceEquals(cell.Owner, platform.Owner))
            && b.Left < portal.Bounds.Right && b.Right > portal.Bounds.Left
            && b.Top > portal.Bounds.Bottom - near && b.Top < portal.Bounds.Top + near)
            .Select(portal => portal.Bounds).OrderBy(hatch => hatch.Left).ToArray();
        if (hatches.Length == 0 && !layout.Cells.Any(cell => ReferenceEquals(cell.Owner, platform.Owner) &&
            cell.Bounds.Left < b.Right && cell.Bounds.Right > b.Left
            && (MathF.Abs(cell.Bounds.Bottom - b.Top) <= near
                || MathF.Abs(cell.Bounds.Bottom - b.Bottom) <= near
                || (b.Top > cell.Bounds.Bottom && b.Top < cell.Bounds.Top + near &&
                    (PlatformOpenings(platform, layout).Any() ||
                        layout.Traversal.Any(route => ConnectsPlatform(route, platform)))))))
        {
            yield break;
        }

        float next = b.Left;
        foreach (RoomRect hatch in hatches)
        {
            if (hatch.Left - next >= minimumSpan) { yield return (next, hatch.Left); }
            next = MathF.Max(next, hatch.Right);
        }
        if (b.Right - next >= minimumSpan) { yield return (next, b.Right); }
    }

    private static bool ConnectsPlatform(ShipTraversal route, ShipTraversal platform)
    {
        if (route.Platform || !ReferenceEquals(route.Owner, platform.Owner)) { return false; }
        RoomRect b = platform.Bounds, r = route.Bounds;
        if (route.Ladder) { return r.MidX >= b.Left - 0.1f && r.MidX <= b.Right + 0.1f &&
            b.Top >= r.Bottom - 0.35f && b.Top <= r.Top + 0.35f; }
        float half = MathF.Min(r.Width, r.Height) / 2;
        float high = (r.Top + r.Bottom) / 2 + half;
        float end = r.MidX + (route.RisesRight == true ? half : -half);
        return MathF.Abs(b.Top - high) <= 0.35f && end >= b.Left - 0.35f && end <= b.Right + 0.35f;
    }

    /// <summary>A tileable steel grate: bevelled bars around square holes (alpha 0).</summary>
    internal static Texture2D CreateGrate(GraphicsDevice graphics)
    {
        const int size = 64, cell = 16, bar = 4;
        var data = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int cx = x % cell, cy = y % cell;
                bool onBar = cx < bar || cy < bar;
                // Keep steel RGB in the holes so filtering toward transparent texels doesn't darken the bars.
                if (!onBar) { data[y * size + x] = new Color(0.50f, 0.53f, 0.55f, 0f); continue; }
                // Lighter on the bar's first pixel, darker on its last, for a slight bevel.
                int along = cx < bar ? cx : cy;
                float shade = along == 0 ? 1.12f : along == bar - 1 ? 0.78f : 1f;
                if (cx < bar && cy < bar) { shade *= 0.92f; }
                var steel = new Vector3(0.50f, 0.53f, 0.55f) * shade;
                data[y * size + x] = new Color(steel.X, steel.Y, steel.Z, 1f);
            }
        }
        var texture = new Texture2D(graphics, size, size, true, SurfaceFormat.Color);
        for (int level = 0, width = size; level < texture.LevelCount; level++, width /= 2)
        {
            texture.SetData(level, null, data, 0, data.Length);
            if (width == 1) { break; }

            int nextWidth = width / 2;
            var next = new Color[nextWidth * nextWidth];
            for (int y = 0; y < nextWidth; y++)
            {
                for (int x = 0; x < nextWidth; x++)
                {
                    int i = y * 2 * width + x * 2;
                    Vector4 average = (data[i].ToVector4() + data[i + 1].ToVector4() +
                        data[i + width].ToVector4() + data[i + width + 1].ToVector4()) * 0.25f;
                    next[y * nextWidth + x] = new Color(average);
                }
            }
            data = next;
        }
        return texture;
    }
}
