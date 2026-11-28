using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

internal static class CameraTestScene
{
    internal static (VertexPositionTexture[] Vertices, short[] Indices) Create(
        VertexPositionTexture[] cubeVertices, short[] cubeIndices)
    {
        var vertices = new List<VertexPositionTexture>();
        var indices = new List<short>();
        for (int level = -2; level <= 2; level++)
        {
            float floor = level * 3.5f - 1.55f;
            for (int segment = -8; segment <= 8; segment++)
            {
                float x = segment * 5f;
                AddBox(new(x, floor, 0), new(2.49f, 0.07f, 2.7f), (segment & 1) == 0 ? 0 : 4);
                AddBox(new(x, floor + 1.25f, -2.55f), new(0.12f, 1.25f, 0.12f), 1);
                AddBox(new(x, floor + 1.25f, 2.55f), new(0.12f, 1.25f, 0.12f), 2);
            }
            AddBox(new(3.8f, floor + 0.66f, -0.70f), new(0.50f, 0.66f, 0.50f), 3);
            AddBox(new(-3.8f, floor + 0.66f, 0.70f), new(0.50f, 0.66f, 0.50f), 5);
        }
        return (vertices.ToArray(), indices.ToArray());

        void AddBox(Vector3 position, Vector3 halfSize, int textureBand)
        {
            int first = vertices.Count;
            foreach (short index in cubeIndices) { indices.Add(checked((short)(first + index))); }
            for (int i = 0; i < cubeVertices.Length; i++)
            {
                VertexPositionTexture vertex = cubeVertices[i];
                Vector2 uv = vertex.TextureCoordinate;
                uv.X += (textureBand - i / 4) / 6f;
                vertices.Add(new VertexPositionTexture(position + vertex.Position * halfSize, uv));
            }
        }
    }
}
