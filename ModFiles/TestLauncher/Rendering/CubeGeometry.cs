using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

internal static class CubeGeometry
{
    internal static (VertexPositionTexture[] Vertices, short[] Indices) Create()
    {
        Vector3[] corners =
        [
            new(-1, -1, 1), new(1, -1, 1), new(1, 1, 1), new(-1, 1, 1),
            new(-1, -1, -1), new(1, -1, -1), new(1, 1, -1), new(-1, 1, -1),
        ];
        int[][] faces =
        [
            [0, 1, 2, 3], [5, 4, 7, 6], [4, 0, 3, 7],
            [1, 5, 6, 2], [3, 2, 6, 7], [4, 5, 1, 0],
        ];
        var vertices = new VertexPositionTexture[24];
        var indices = new short[36];
        Vector2[] uv = [new(0, 1), new(1, 1), new(1, 0), new(0, 0)];
        for (int face = 0; face < faces.Length; face++)
        {
            int vertex = face * 4;
            for (int corner = 0; corner < 4; corner++)
            {
                // Give each face its own horizontal band in the texture.
                Vector2 tex = uv[corner];
                tex.X = (face * 32f + 0.5f + tex.X * 31f) / 192f;
                vertices[vertex + corner] = new VertexPositionTexture(corners[faces[face][corner]], tex);
            }
            int first = face * 6;
            indices[first] = (short)vertex;
            indices[first + 1] = (short)(vertex + 1);
            indices[first + 2] = (short)(vertex + 2);
            indices[first + 3] = (short)vertex;
            indices[first + 4] = (short)(vertex + 2);
            indices[first + 5] = (short)(vertex + 3);
        }
        return (vertices, indices);
    }

    internal static Texture2D CreateTexture(GraphicsDevice graphics)
    {
        Color[] colors = [Color.CornflowerBlue, Color.Orange, Color.MediumSeaGreen, Color.Goldenrod, Color.LightSkyBlue, Color.Tomato];
        var pixels = new Color[192 * 32];
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 192; x++)
            {
                Color color = colors[x / 32];
                pixels[y * 192 + x] = ((x / 8 + y / 8) % 2 == 0) ? color : Color.Lerp(color, Color.Black, 0.45f);
            }
        }
        var texture = new Texture2D(graphics, 192, 32);
        texture.SetData(pixels);
        return texture;
    }
}
