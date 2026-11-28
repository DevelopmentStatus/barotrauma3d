using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>A ribbon edge stored as a centreline point, unit tangent and signed half-width.</summary>
internal readonly struct WallWireVertex(Vector3 centre, Vector3 tangent, float width, Color tint) : IVertexType
{
    /// <summary>Limits how far either edge can tilt towards the wall or a mounted display.</summary>
    internal const float MaxDepthOverhang = 0.012f;

    private static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 0),
        new VertexElement(28, VertexElementFormat.Color, VertexElementUsage.Color, 0));

    internal readonly Vector3 Centre = centre;
    internal readonly Vector4 Edge = new(tangent, width);
    internal readonly Color Tint = tint;

    VertexDeclaration IVertexType.VertexDeclaration => Declaration;

    // Keep the CPU fallback in step with the expansion in WireLighting.hlsl.
    internal Vector3 FaceCamera(Vector3 camera)
    {
        Vector3 tangent = new(Edge.X, Edge.Y, Edge.Z);
        Vector3 side = Vector3.Cross(camera - Centre, tangent);
        if (side.LengthSquared() < 1e-8f) { side = Vector3.Cross(Vector3.UnitZ, tangent); }
        Vector3 offset = Vector3.Normalize(side) * Edge.W;
        offset.Z = Math.Clamp(offset.Z, -MaxDepthOverhang, MaxDepthOverhang);
        return Centre + offset;
    }
}
