using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>Where a surface reads the ship lightmap: the grid and the hull it faces.</summary>
internal readonly record struct LightAnchor(LightGrid Grid, RoomRect Hull);

internal sealed class SurfaceMesh
{
    private readonly List<VertexPositionDualTexture> vertices = [];

    /// <summary>
    /// The lightmap quads read when <see cref="Add"/> is given no <see cref="LightAnchor"/>: ladders, stairs and grate
    /// platforms, which stand inside one room and need no hull to keep them off a neighbour's light.
    /// </summary>
    internal LightGrid? Grid { get; init; }

    /// <param name="tileOffset">Where the corner falls in the tiling, in tiles (0–1 each way): a piece cut out of a
    /// larger surface passes its offset into that surface's tiling so the two line up.</param>
    internal void Add(RoomSprite sprite, Vector3 corner, Vector3 across, Vector3 up, float tileWidth, float tileHeight,
        bool mirror = false, LightAnchor? light = null, Vector2 tileOffset = default)
    {
        float columns = across.Length() / tileWidth;
        float rows = up.Length() / tileHeight;
        if (columns <= 0.0001f || rows <= 0.0001f) { return; }
        Rectangle rect = sprite.Source;
        float uMin = (rect.Left + 0.5f) / sprite.Texture.Width;
        float uMax = (rect.Right - 0.5f) / sprite.Texture.Width;
        float vMax = (rect.Bottom - 0.5f) / sprite.Texture.Height;
        float vMin = (rect.Top + 0.5f) / sprite.Texture.Height;
        float startU = tileOffset.X, startV = tileOffset.Y;
        // Walk whole tiles of the (offset) tiling; each quad covers the part of one tile inside the surface.
        for (int row = (int)MathF.Floor(startV); row < startV + rows - 0.0001f; row++)
        {
            float v0 = MathF.Max(row, startV), v1 = MathF.Min(row + 1, startV + rows);
            for (int col = (int)MathF.Floor(startU); col < startU + columns - 0.0001f; col++)
            {
                float u0 = MathF.Max(col, startU), u1 = MathF.Min(col + 1, startU + columns);
                Vector3 a = corner + across * ((u0 - startU) / columns) + up * ((v0 - startV) / rows);
                Vector3 b = corner + across * ((u1 - startU) / columns) + up * ((v0 - startV) / rows);
                Vector3 c = corner + across * ((u1 - startU) / columns) + up * ((v1 - startV) / rows);
                Vector3 d = corner + across * ((u0 - startU) / columns) + up * ((v1 - startV) / rows);
                float from = mirror ? uMax : uMin, to = mirror ? uMin : uMax;
                float left = MathHelper.Lerp(from, to, u0 - col), right = MathHelper.Lerp(from, to, u1 - col);
                float bottom = MathHelper.Lerp(vMax, vMin, v0 - row), top = MathHelper.Lerp(vMax, vMin, v1 - row);
                vertices.Add(new(a, new(left, bottom), LightUv(a)));
                vertices.Add(new(b, new(right, bottom), LightUv(b)));
                vertices.Add(new(c, new(right, top), LightUv(c)));
                vertices.Add(new(d, new(left, top), LightUv(d)));
            }
        }

        Vector2 LightUv(Vector3 point) => light is { } anchor
            ? anchor.Grid.Uv(new Vector2(point.X, point.Y), anchor.Hull)
            : Grid?.Uv(new Vector2(point.X, point.Y)) ?? Vector2.Zero;
    }

    internal MeshBuffers Upload(GraphicsDevice graphics) => new(graphics, vertices.ToArray());

    internal MeshBuffers Upload(GraphicsDevice graphics, out BoundingBox bounds)
    {
        bounds = BoundsOf(vertices);
        return Upload(graphics);
    }

    /// <summary>
    /// Uploads the quads split into square cells of the 2D plane (by quad centre), each with the box around its
    /// own vertices, so a view can skip the cells outside its frustum. A quad crossing a cell edge stays whole.
    /// </summary>
    internal List<(MeshBuffers Mesh, BoundingBox Bounds)> UploadChunks(GraphicsDevice graphics, float cell)
    {
        var groups = new Dictionary<Point, List<VertexPositionDualTexture>>();
        for (int q = 0; q + 3 < vertices.Count; q += 4)
        {
            Vector3 centre = (vertices[q].Position + vertices[q + 1].Position + vertices[q + 2].Position + vertices[q + 3].Position) / 4f;
            var key = new Point((int)MathF.Floor(centre.X / cell), (int)MathF.Floor(centre.Y / cell));
            if (!groups.TryGetValue(key, out List<VertexPositionDualTexture>? group)) { groups.Add(key, group = []); }
            for (int i = 0; i < 4; i++) { group.Add(vertices[q + i]); }
        }
        var chunks = new List<(MeshBuffers, BoundingBox)>(groups.Count);
        foreach (List<VertexPositionDualTexture> group in groups.Values)
        {
            chunks.Add((new MeshBuffers(graphics, group.ToArray()), BoundsOf(group)));
        }
        return chunks;
    }

    private static BoundingBox BoundsOf(List<VertexPositionDualTexture> vertices)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (VertexPositionDualTexture vertex in vertices)
        {
            min = Vector3.Min(min, vertex.Position);
            max = Vector3.Max(max, vertex.Position);
        }
        return new BoundingBox(min, max);
    }
}
