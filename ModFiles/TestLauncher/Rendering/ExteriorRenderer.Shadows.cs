using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Exterior rock as a shadow caster (<see cref="IShadowCaster"/>): the loaded terrain chunks and the standing cave
/// plugs and spires, drawn position-only into the beam depth view (so beams end at the rock) and into the shadow maps
/// of the beam lights (so rock cuts shafts out of a searchlight's beam). Hazards, cards and chips don't cast.
/// </summary>
internal sealed partial class ExteriorRenderer : IShadowCaster
{
    private readonly List<(Chunk Chunk, Vector3 Shift)> shadowChunks = [];

    bool IShadowCaster.BeginShadowLight(GraphicsDevice graphics, in ItemLights.Light light)
    {
        shadowChunks.Clear();
        var reach = new BoundingSphere(light.Position, light.Range);
        foreach ((Point key, Chunk chunk) in landscape) { Consider(chunk, ExteriorTerrain.Origin(key), reach); }
        foreach (Wall wall in walls)
        {
            if (reader.Destroyed(wall.Source.Wall)) { continue; }
            Vector2 offset = reader.Position(wall.Source.Cell);
            foreach ((Point key, Chunk chunk) in wall.Chunks) { Consider(chunk, ExteriorTerrain.Origin(key) + offset, reach); }
        }
        return shadowChunks.Count > 0;

        void Consider(Chunk chunk, Vector2 level, BoundingSphere reach)
        {
            if (chunk.Buffer is null) { return; }
            var shift = new Vector3(level - shipOrigin, 0f);
            var bounds = new BoundingBox(chunk.Bounds.Min + shift, chunk.Bounds.Max + shift);
            if (bounds.Intersects(reach)) { shadowChunks.Add((chunk, shift)); }
        }
    }

    void IShadowCaster.DrawShadowFace(GraphicsDevice graphics, ShadowCasterEffect effect, BoundingFrustum frustum)
    {
        foreach ((Chunk chunk, Vector3 shift) in shadowChunks)
        {
            if (!frustum.Intersects(new BoundingBox(chunk.Bounds.Min + shift, chunk.Bounds.Max + shift))) { continue; }
            effect.UseRock(Matrix.CreateTranslation(shift));
            effect.Apply();
            graphics.SetVertexBuffer(chunk.Buffer);
            graphics.DrawPrimitives(PrimitiveType.TriangleList, 0, chunk.VertexCount / 3);
        }
    }

    string IShadowCaster.ShadowSummary => $"rock ({shadowChunks.Count} chunks in reach of the last light)";
}
