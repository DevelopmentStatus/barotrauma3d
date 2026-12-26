using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

internal sealed partial class EntitySprites
{
    private void PoseVrHands(CharacterRequest request)
    {
        VrIntegration.Forearms = default;
        if (PlayerView is not { } view || !request.Limbs[2].Valid) { return; }
        Vector3 forward = new(MathF.Cos(view.Yaw), 0f, MathF.Sin(view.Yaw));
        Vector3 right = Vector3.Cross(forward, Vector3.Up);
        Vector3 waist = Vector3.Transform(new Vector3(request.Limbs[2].Position, request.Depth), request.Turn);
        VrIntegration.Waist = Matrix.Invert(Matrix.CreateLookAt(waist, waist + forward, Vector3.Up));
        request.TrackedArms = true;
        request.ForegroundArms = false;
        PoseHand(0, VrIntegration.State.LeftHand, -1f);
        PoseHand(1, VrIntegration.State.RightHand, 1f);

        (object? left, object? rightItem, Vector2 offset) = VrIntegration.Belt;
        PoseClip(left, -1f, offset);
        PoseClip(rightItem, 1f, offset);

        void PoseHand(int index, Matrix? hand, float side)
        {
            if (hand is not { } pose) { return; }
            Vector3 local = pose.Translation - waist;
            float overhead = Math.Clamp((local.Y - 0.45f) * 2f, 0f, 1f);
            float across = Math.Clamp(-Vector3.Dot(local, right) * side * 3f, 0f, 1f);
            Vector3 pole = right * side * (0.65f + across) - forward * 0.35f
                + Vector3.Up * MathHelper.Lerp(-1f, 0.5f, overhead);
            request.Hands[index] = new HandTarget(pose.Translation, pose.Forward, pose.Right, pole);
        }

        void PoseClip(object? item, float side, Vector2 offset)
        {
            if (item is null || itemPrefab(item) is not { } prefab || itemSprite(item) is not { } sprite ||
                Sprite(sprite) is not RoomSprite art) { return; }
            HoldInfo info = InfoOf(item, prefab);
            float size = itemScale(item) / displayUnits;
            Vector2 pivot = spriteOrigin(sprite);
            ItemMesh? mesh = itemModels?.Get(info.Id, art.Texture, art.Source, pivot, size)
                ?? ItemMesh.Get(art.Texture, art.Source, pivot, size);
            if (mesh is null) { return; }
            Vector3 location = waist + right * (0.24f * side) + forward * (0.12f + offset.X) + Vector3.Up * offset.Y;
            Matrix world = Matrix.CreateScale(0.7f) * Pose(Vector3.Down, forward, right, location);
            request.HeldItems.Add(new HeldItemDraw(mesh, Thicken(mesh, world), itemColor(item), Vector3.One, false));
        }
    }
}
