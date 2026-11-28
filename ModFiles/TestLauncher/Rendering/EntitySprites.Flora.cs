using System.Collections;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Ballast flora support: the back-wall prop models it climbs over, and <c>:3d flora</c>, a test helper. Infect a pump
/// with the stock console first (<c>enablecheats</c>, <c>ballastflora infect</c>, then <c>ballastflora growthwarp 150</c>
/// to grow it fast); the command lists each ballast flora and moves the controlled character next to the first one's
/// root.
/// </summary>
internal sealed partial class EntitySprites
{
    /// <summary>
    /// This frame's back-wall prop models, with their XY extent in ship space (min X, min Y, max X, max Y) and the depth
    /// of their bounding front and back.
    /// </summary>
    private readonly List<(PropModels.Piece Piece, Matrix World, Matrix Inverse, Vector4 Box, float Front, float Back)> wallProps = [];

    private void NoteWallProp(PropModels.Piece piece, Matrix world)
    {
        var box = new Vector4(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
        foreach (Vector3 corner in new[] { new Vector3(piece.Min.X, piece.Min.Y, 0f), new Vector3(piece.Max.X, piece.Min.Y, 0f),
            new Vector3(piece.Min.X, piece.Max.Y, 0f), new Vector3(piece.Max.X, piece.Max.Y, 0f) })
        {
            Vector3 p = Vector3.Transform(corner, world);
            box = new Vector4(MathF.Min(box.X, p.X), MathF.Min(box.Y, p.Y), MathF.Max(box.Z, p.X), MathF.Max(box.W, p.Y));
        }
        float front = Vector3.Transform(new Vector3(0f, 0f, piece.Max.Z), world).Z;
        float back = Vector3.Transform(new Vector3(0f, 0f, piece.Min.Z), world).Z;
        wallProps.Add((piece, world, Matrix.Invert(world), box, MathF.Max(front, back), MathF.Min(front, back)));
    }

    /// <summary>
    /// Where a back-wall point lands when the wall is folded round the props on it like paper round a box: over a prop,
    /// on its front (its real model surface); within the prop's depth of its outline, on the side or top facing that
    /// point, as far back from the front edge as the point lies outside it. Null on bare wall. The frontmost prop wins.
    /// </summary>
    private (Vector3 At, Vector3 Normal)? WallPropWrap(Vector2 at)
    {
        if (Props is not { } propModels) { return null; }
        (Vector3 At, Vector3 Normal)? best = null;
        foreach ((PropModels.Piece piece, Matrix world, Matrix inverse, Vector4 box, float front, float back) in wallProps)
        {
            float depth = front - back;
            float dx = at.X < box.X ? box.X - at.X : at.X > box.Z ? at.X - box.Z : 0f;
            float dy = at.Y < box.Y ? box.Y - at.Y : at.Y > box.W ? at.Y - box.W : 0f;
            (Vector3 At, Vector3 Normal) candidate;
            if (dx == 0f && dy == 0f)
            {
                Vector3 model = Vector3.Transform(new Vector3(at, 0f), inverse);
                float z = propModels.FrontAt(piece, new Vector2(model.X, model.Y)) is float surface
                    ? Vector3.Transform(new Vector3(model.X, model.Y, surface), world).Z : front;
                candidate = (new Vector3(at, z), Vector3.UnitZ);
            }
            else if (MathF.Max(dx, dy) < depth)
            {
                // Folded onto the face towards the point: a side for points beside it, the top (or bottom) above or below.
                Vector3 normal = dx > dy ? new Vector3(at.X < box.X ? -1f : 1f, 0f, 0f) : new Vector3(0f, at.Y < box.Y ? -1f : 1f, 0f);
                var onEdge = new Vector2(Math.Clamp(at.X, box.X, box.Z), Math.Clamp(at.Y, box.Y, box.W));
                candidate = (new Vector3(onEdge, front - MathF.Max(dx, dy)), normal);
            }
            else { continue; }
            if (best is null || candidate.At.Z > best.Value.At.Z) { best = candidate; }
        }
        return best;
    }

    internal string FloraCommand()
    {
        Type Get(string name) => gameAssembly.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type behavior = Get("MapCreatures.Behavior.BallastFloraBehavior"), character = Get("Character");
        var floras = ((IEnumerable)AccessTools.Property(behavior, "EntityList").GetValue(null)!).Cast<object>().ToList();
        if (floras.Count == 0) { return "No ballast flora. Infect a pump: enablecheats, then ballastflora infect"; }
        var report = new List<string>();
        foreach (object flora in floras)
        {
            object? hull = AccessTools.Property(behavior, "Parent").GetValue(flora);
            string hullName = hull is null ? "?" : AccessTools.Property(hull.GetType(), "DisplayName")?.GetValue(hull)?.ToString() ?? "?";
            int branches = ((IList)AccessTools.Field(behavior, "Branches").GetValue(flora)!).Count;
            bool open = (bool)AccessTools.Property(behavior, "HasBrokenThrough").GetValue(flora)!;
            report.Add($"{hullName}: {branches} branches, {(open ? "broken through" : "still in the wall")}");
        }
        string summary = $"Ballast flora: {string.Join("; ", report)}. Drawn last frame: {flora?.Drawn ?? 0} tiles " +
            $"({flora?.Climbing ?? 0} on props).";
        if (AccessTools.Property(character, "Controlled").GetValue(null) is not { } player) { return summary; }
        var root = (Vector2)AccessTools.Method(behavior, "GetWorldPosition").Invoke(floras[0], null)!;
        // Beside the root, so the view looks along the wall it grows on.
        AccessTools.Method(character, "TeleportTo", [typeof(Vector2)])!.Invoke(player, [root + new Vector2(150f, 0f)]);
        return summary + " Moved you next to the root.";
    }
}
