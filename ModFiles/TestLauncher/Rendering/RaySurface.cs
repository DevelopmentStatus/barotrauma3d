using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

internal readonly record struct RaySurface(Vector3 Start, Vector3 Across, Vector3 Up)
{
    internal bool Intersect(Vector3 origin, Vector3 direction, out float distance, float padding = 0f)
    {
        distance = 0f;
        Vector3 normal = Vector3.Cross(Across, Up);
        float denominator = Vector3.Dot(direction, normal);
        if (MathF.Abs(denominator) < 0.000001f) { return false; }
        float hit = Vector3.Dot(Start - origin, normal) / denominator;
        if (hit < FirstPersonCamera.NearClip) { return false; }
        Vector3 point = origin + direction * hit - Start;
        float a = Vector3.Dot(point, Across) / Across.LengthSquared();
        float b = Vector3.Dot(point, Up) / Up.LengthSquared();
        float horizontalMargin = padding > 0f ? padding / Across.Length() : 0f;
        float verticalMargin = padding > 0f ? padding / Up.Length() : 0f;
        if (a < -horizontalMargin || a > 1f + horizontalMargin ||
            b < -verticalMargin || b > 1f + verticalMargin) { return false; }
        distance = hit;
        return true;
    }
}

internal readonly record struct ButtonHitbox(BoundingBox Bounds, Matrix ModelFromScene)
{
    internal bool Intersect(Vector3 origin, Vector3 direction, out float distance)
    {
        float near = FirstPersonCamera.NearClip;
        var ray = new Ray(Vector3.Transform(origin + direction * near, ModelFromScene),
            Vector3.TransformNormal(direction, ModelFromScene));
        // Preserve the ray parameter in scene metres even when the model is scaled.
        float? hit = ray.Intersects(Bounds);
        distance = hit.GetValueOrDefault() + near;
        // A ray that starts inside the box (a third-person camera or the eye inside a large prop's bounds) doesn't
        // hit it, or that prop would take every click.
        return hit is > 0f;
    }
}

internal readonly record struct ItemSurface(object Item, RaySurface Surface, bool IsButton = false, ButtonHitbox? Hitbox = null)
{
    internal const float ButtonPadding = 0.035f;

    internal bool Intersect(Vector3 origin, Vector3 direction, out float distance) => Hitbox is { } box
        ? box.Intersect(origin, direction, out distance)
        : Surface.Intersect(origin, direction, out distance, IsButton ? ButtonPadding : 0f);
}

/// <summary>
/// A wire laid on a wall plane: its nodes (display units) start at <paramref name="Origin"/> (scene metres) at depth
/// <paramref name="Z"/>. <paramref name="Sub"/> is the submarine its nodes are relative to (the scene's own, a docked
/// outpost's, or for a held wire outside any hull, the sub its connections are in).
/// </summary>
internal readonly record struct WireSurface(object Item, Vector2 Origin, float Z, object Sub);

/// <summary>
/// The main 3D scene's frame, published each frame by its <see cref="EntitySprites"/>: a scene point in metres is the
/// draw-space world point <c>scene × DisplayUnits + WorldOrigin</c> (the scene sub's DrawPosition + HiddenSubPosition).
/// </summary>
internal static class SceneFrame
{
    internal static Vector2 WorldOrigin { get; set; }
    internal static float DisplayUnits { get; set; } = 100f;
    internal static bool Known { get; set; }

    internal static Vector2 ToWorld(Vector3 scene) => new Vector2(scene.X, scene.Y) * DisplayUnits + WorldOrigin;
    internal static Vector2 ToScene(Vector2 world) => (world - WorldOrigin) / DisplayUnits;
}

internal readonly record struct CharacterSurface(object Character, RaySurface Surface, Vector3 LabelAnchor);
