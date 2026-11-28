using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>Locates the panes in stock sprites that combine opaque wall art and glazing.</summary>
internal sealed class WindowApertures
{
    private readonly Dictionary<RoomSprite, Rectangle[]?> regions = [];
    private readonly Dictionary<Texture2D, byte[]?> alphaByTexture = [];

    internal RoomRect[]? Map(RoomSprite sprite, RoomRect wall, Vector2 scale, Vector2 offset, SpriteEffects effects)
    {
        if (!float.IsFinite(scale.X) || !float.IsFinite(scale.Y) || scale.X <= 0f || scale.Y <= 0f) { return null; }
        if (!regions.TryGetValue(sprite, out Rectangle[]? panes)) { regions.Add(sprite, panes = FindPanes(sprite)); }
        if (panes is null) { return null; }
        if (panes.Length == 0) { return []; }

        float tileWidth = sprite.Source.Width * scale.X, tileHeight = sprite.Source.Height * scale.Y;
        float firstX = -PositiveModulo(-offset.X, tileWidth);
        float firstY = -PositiveModulo(-offset.Y, tileHeight);
        bool flipX = (effects & SpriteEffects.FlipHorizontally) != 0;
        bool flipY = (effects & SpriteEffects.FlipVertically) != 0;
        var openings = new List<RoomRect>();
        for (float y = firstY; y < wall.Height; y += tileHeight)
        for (float x = firstX; x < wall.Width; x += tileWidth)
        foreach (Rectangle pane in panes)
        {
            float left = x + pane.Left * scale.X, right = x + pane.Right * scale.X;
            float top = y + pane.Top * scale.Y, bottom = y + pane.Bottom * scale.Y;
            if (flipX) { (left, right) = (wall.Width - right, wall.Width - left); }
            if (flipY) { (top, bottom) = (wall.Height - bottom, wall.Height - top); }
            var opening = new RoomRect(wall.Left + left, wall.Top - top, right - left, bottom - top);
            if (ShipWallMap.Intersect(wall, opening) is { } clipped) { openings.Add(clipped); }
        }
        return openings.ToArray();

        static float PositiveModulo(float value, float size) => (value % size + size) % size;
    }

    private Rectangle[]? FindPanes(RoomSprite sprite)
    {
        Texture2D texture = sprite.Texture;
        if (!alphaByTexture.TryGetValue(texture, out byte[]? alpha))
        {
            alphaByTexture.Add(texture, alpha = ReadAlpha(texture));
        }
        Rectangle source = sprite.Source;
        if (alpha is null || !texture.Bounds.Contains(source)) { return null; }
        int width = source.Width, height = source.Height;
        var transparent = new bool[width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            transparent[y * width + x] = alpha[(source.Y + y) * texture.Width + source.X + x] < 240;
        }

        var panes = new List<Rectangle>();
        var pending = new Queue<int>();
        int minimumArea = Math.Max(8, transparent.Length / 300);
        for (int index = 0; index < transparent.Length; index++)
        {
            if (!transparent[index]) { continue; }
            Enqueue(index);
            int left = width, top = height, right = 0, bottom = 0, area = 0;
            while (pending.TryDequeue(out int pixel))
            {
                int x = pixel % width, y = pixel / width;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x + 1);
                bottom = Math.Max(bottom, y + 1);
                area++;
                if (x > 0) { Enqueue(pixel - 1); }
                if (x + 1 < width) { Enqueue(pixel + 1); }
                if (y > 0) { Enqueue(pixel - width); }
                if (y + 1 < height) { Enqueue(pixel + width); }
            }
            if (area >= minimumArea) { panes.Add(new Rectangle(left, top, right - left, bottom - top)); }
        }
        return panes.ToArray();

        void Enqueue(int pixel)
        {
            if (!transparent[pixel]) { return; }
            transparent[pixel] = false;
            pending.Enqueue(pixel);
        }
    }

    private static byte[]? ReadAlpha(Texture2D texture)
    {
        try
        {
            var alpha = new byte[texture.Width * texture.Height];
            switch (texture.Format)
            {
                case SurfaceFormat.Dxt5:
                    var blocks = new byte[(texture.Width + 3) / 4 * ((texture.Height + 3) / 4) * 16];
                    texture.GetData(blocks);
                    HullDamage.DecodeDxt5Alpha(blocks, texture.Width, texture.Height, alpha);
                    return alpha;
                case SurfaceFormat.Alpha8:
                    texture.GetData(alpha);
                    return alpha;
                case SurfaceFormat.Color:
                    var colors = new Color[alpha.Length];
                    texture.GetData(colors);
                    for (int i = 0; i < alpha.Length; i++) { alpha[i] = colors[i].A; }
                    return alpha;
                default:
                    return null;
            }
        }
        catch (Exception error)
        {
            TestLog.Write($"Could not read the alpha mask for window texture {texture.Name}. {error.GetBaseException().Message}");
            return null;
        }
    }
}
