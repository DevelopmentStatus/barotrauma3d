using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Surface vertex with the atlas coordinate and a second coordinate into the ship lightmap.
/// Effects without a second texture ignore the extra element.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal readonly struct VertexPositionDualTexture(Vector3 position, Vector2 texture, Vector2 light) : IVertexType
{
    internal static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0),
        new VertexElement(20, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 1));

    public readonly Vector3 Position = position;
    public readonly Vector2 Texture = texture;
    public readonly Vector2 Light = light;

    VertexDeclaration IVertexType.VertexDeclaration => Declaration;
}
