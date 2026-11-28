using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>Position, smooth surface normal and baked albedo for exterior rock and debris.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal readonly struct VertexPositionNormalColor(Vector3 position, Vector3 normal, Color colour) : IVertexType
{
    internal readonly Vector3 Position = position;
    internal readonly Vector3 Normal = normal;
    internal readonly Color Colour = colour;

    internal static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Vector3, VertexElementUsage.Normal, 0),
        new VertexElement(24, VertexElementFormat.Color, VertexElementUsage.Color, 0));

    VertexDeclaration IVertexType.VertexDeclaration => Declaration;
}
