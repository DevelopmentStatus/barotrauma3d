using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Items worn on the torso without an outfit model (guns and the riot shield in the Bag slot) are drawn with their
/// held mesh, an extruded sprite or a GLB from <see cref="ItemModels"/>, instead of the flat worn sprite.
/// <list type="bullet">
/// <item>The game's placement comes first: the worn sprite's origin on the torso centre, turned by the torso
/// rotation plus the wearable rotation, mirrored with the facing.</item>
/// <item>Long items (wider than tall in their sprite, so guns) are laid flat across the back, diagonally from
/// shoulder to hip like a sling, centred on the spine. The muzzle keeps the game's up or down.</item>
/// <item>Upright items (the riot shield) keep the game's angle but are drawn at 70 % and 8 cm lower.</item>
/// <item>Everything is then pushed back until it clears the back of the clothes.</item>
/// </list>
/// Off with <c>:3d hold off</c>, which also returns held items to sprites.
/// </summary>
internal sealed partial class EntitySprites
{
    private readonly record struct SlungItem(string Id, ItemMesh Mesh, Vector2 Loc, float Rotation, float TorsoRotation,
        float Dir, bool Flat, Color Color);

    private readonly List<SlungItem> slung = [];

    /// <summary>Model metres from the torso centre to the back of typical clothing (see build_human_bags.py).</summary>
    private const float SlingBackClearance = 0.17f;
    /// <summary>Angle of a slung gun from the spine, towards the character's right shoulder.</summary>
    private static readonly float SlingTilt = MathHelper.ToRadians(30f);
    /// <summary>Upright slung items (the riot shield) are drawn smaller than the game's held size and a little lower,
    /// so they stay below the head instead of towering over it.</summary>
    private const float UprightSlungScale = 0.7f;
    private const float UprightSlungDrop = 0.08f;

    /// <summary>Records a torso wearable to draw as a solid on the back. False leaves it to the sprite path.</summary>
    private bool TrySling(object wearable, Vector2 loc, float torsoRotation, float direction, float limbScale, float poseScale, Color color)
    {
        if (SlungMesh(wearable, limbScale, poseScale) is not { } solid) { return false; }
        Vector3 span = solid.Mesh.Max - solid.Mesh.Min;
        slung.Add(new SlungItem(solid.Id, solid.Mesh, loc, torsoRotation + wearableRotation(wearable) * direction, torsoRotation,
            direction, span.X > span.Y, color));
        return true;
    }

    private (string Id, ItemMesh Mesh)? SlungMesh(object wearable, float limbScale, float poseScale)
    {
        if (!HeldEnabled || heldFailure is not null) { return null; }
        try
        {
            if (wearableComponent(wearable) is not { } component || wearableItem(component) is not { } item ||
                itemPrefab(item) is not { } prefab || wearableSprite(wearable) is not { } extra ||
                Sprite(extra) is not RoomSprite art)
            {
                return null;
            }
            heldBindings ??= new HeldBindings(gameAssembly);
            HoldInfo info = InfoOf(item, prefab);
            if (info.Holdable is null) { return null; }
            float size = wearableScale(wearable) * (wearableInheritScale(wearable) ? limbScale : 1f);
            float metresPerPixel = size * poseScale / displayUnits;
            Vector2 pivot = spriteOrigin(extra);
            return GearMesh(info.Id, art, pivot, metresPerPixel) is { } mesh ? (info.Id, mesh) : null;
        }
        catch (Exception error)
        {
            heldFailure = error.GetBaseException().Message;
            TestLog.Write($"Slung items disabled after an error; they fall back to sprites. {error}");
            return null;
        }
    }

    /// <summary>Poses the recorded slung items into <see cref="request"/> once its turn is final.</summary>
    private void PoseSlung()
    {
        if (slung.Count == 0 || models is null) { return; }
        try
        {
            float k = models.ScaleOf(request);
            Matrix turn = request.Turn;
            float facing = request.Limbs[0].Valid && request.Limbs[0].Dir < 0f ? -1f : 1f;
            Vector3 bodyForward = CharacterModels.SafeNormal(Vector3.TransformNormal(new Vector3(facing, 0f, 0f), turn), Vector3.UnitX);
            Vector3 bodyRight = CharacterModels.SafeNormal(Vector3.TransformNormal(new Vector3(0f, 0f, facing), turn), Vector3.UnitZ);
            foreach (SlungItem s in slung)
            {
                float dir = s.Dir < 0f ? -1f : 1f;
                float r = s.Rotation;
                Vector3 itemForward = CharacterModels.SafeNormal(
                    Vector3.TransformNormal(new Vector3(dir * MathF.Cos(r), dir * MathF.Sin(r), 0f), turn), bodyForward);
                Vector3 itemUp = CharacterModels.SafeNormal(
                    Vector3.TransformNormal(new Vector3(-MathF.Sin(r), MathF.Cos(r), 0f), turn), Vector3.Up);
                Vector3 centre = Vector3.Transform(new Vector3(s.Loc, request.Depth), turn);
                Vector3 origin = centre;
                if (s.Flat)
                {
                    float t = s.TorsoRotation;
                    Vector3 spine = CharacterModels.SafeNormal(
                        Vector3.TransformNormal(new Vector3(-MathF.Sin(t), MathF.Cos(t), 0f), turn), Vector3.Up);
                    spine = CharacterModels.SafeNormal(spine - bodyForward * Vector3.Dot(spine, bodyForward), Vector3.Up);
                    float muzzle = Vector3.Dot(itemForward, spine) < 0f ? -1f : 1f;
                    itemForward = muzzle * CharacterModels.SafeNormal(spine * MathF.Cos(SlingTilt) + bodyRight * MathF.Sin(SlingTilt), spine);
                    itemUp = Vector3.Cross(bodyForward, itemForward);
                    Vector3 mid = (s.Mesh.Min + s.Mesh.Max) * 0.5f;
                    origin = centre - itemForward * mid.X - itemUp * mid.Y;
                }
                Vector3 itemRight = Vector3.Cross(itemForward, itemUp);
                Matrix world = Pose(itemForward, itemUp, itemRight, origin);
                if (!s.Flat)
                {
                    world = Matrix.CreateScale(UprightSlungScale) * world;
                    world.Translation -= Vector3.Up * UprightSlungDrop * k;
                }

                // Behind the back: the corner nearest the chest must stay behind the clothes.
                float front = float.MinValue;
                Vector3 lo = s.Mesh.Min, hi = s.Mesh.Max;
                for (int c = 0; c < 8; c++)
                {
                    Vector3 corner = new((c & 1) == 0 ? lo.X : hi.X, (c & 2) == 0 ? lo.Y : hi.Y, (c & 4) == 0 ? lo.Z : hi.Z);
                    front = MathF.Max(front, Vector3.Dot(Vector3.Transform(corner, world) - centre, bodyForward));
                }
                float shift = front + SlingBackClearance * k;
                if (shift > 0f) { world.Translation -= bodyForward * shift; }

                Vector3 light = batch.Lighting?.Active == true
                    ? batch.Lighting.Sample(new Vector2(world.Translation.X, world.Translation.Y)) : Vector3.One;
                request.HeldItems.Add(new HeldItemDraw(s.Mesh, world, s.Color, light, false));
                string source = s.Mesh.Source == ItemMesh.MeshSource.Glb ? "GLB" : s.Mesh.Source == ItemMesh.MeshSource.Extruded ? "extruded" : "sliced";
                heldReport.Add($"{s.Id} slung on the back{(s.Flat ? " (flat, diagonal)" : "")}, {source} {s.Mesh.Triangles.Length / 3} tris");
            }
        }
        catch (Exception error)
        {
            heldFailure = error.GetBaseException().Message;
            TestLog.Write($"Slung items disabled after an error; they fall back to sprites. {error}");
        }
        finally { slung.Clear(); }
    }
}
