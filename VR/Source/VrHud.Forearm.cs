using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.VR;

internal sealed partial class VrHud
{
    private static readonly AccessTools.FieldRef<CharacterHealth, GUIFrame> HealthBar =
        AccessTools.FieldRefAccess<CharacterHealth, GUIFrame>("healthBarHolder");
    private static readonly AccessTools.FieldRef<CharacterHealth, GUIFrame> Treatment =
        AccessTools.FieldRefAccess<CharacterHealth, GUIFrame>("healthWindow");
    private static readonly AccessTools.FieldRef<CharacterHealth, GUIComponent> Afflictions =
        AccessTools.FieldRefAccess<CharacterHealth, GUIComponent>("afflictionIconContainer");

    private RenderTarget2D? armImage;
    private Panel? armPanel;
    private Rectangle armPixels;
    private bool healthFace, armPressed;
    private (bool One, bool Half) slotModifier;
    private int hotbarIndex = -1, pendingHotbar = -1, activeHotbar = -1;
    internal bool HotbarHovered { get; private set; }

    private bool UpdateForearm(Character actor, Matrix head, Matrix? pose, Matrix? aim,
        bool trigger, bool takeOne, bool takeHalf, bool browsing)
    {
        armPanel = null;
        HotbarHovered = false;
        slotModifier = (false, false);
        bool wasPressed = armPressed;
        armPressed = trigger;
        if (pose is not { } sleeve || actor.Inventory is not { } slots)
        {
            ClosePanel();
            return false;
        }

        Vector3 toViewer = head.Translation - sleeve.Translation;
        float facing = Vector3.Dot(sleeve.Up, toViewer);
        bool dragging = ReferenceEquals(pointer, this) && (down || pendingDown);
        if (!dragging && !browsing && (toViewer.LengthSquared() > 0.9f || MathF.Abs(facing) < 0.06f ||
            Vector3.Dot(head.Forward, -toViewer) <= 0.05f))
        {
            ClosePanel();
            return false;
        }
        if (!dragging) { healthFace = !browsing && facing < 0f; }

        int width = Math.Max(64, GameMain.GraphicsWidth), height = Math.Max(64, GameMain.GraphicsHeight);
        if (armImage is null || armImage.Width != width || armImage.Height != height)
        {
            armImage?.Dispose();
            armImage = new RenderTarget2D(graphics, width, height);
        }

        CharacterHealth health = actor.CharacterHealth;
        if (healthFace)
        {
            GUIFrame? bar = HealthBar(health);
            var icons = Afflictions(health);
            armPixels = bar?.Rect ?? Rectangle.Empty;
            if (icons is { CountChildren: > 0 }) { armPixels = Rectangle.Union(armPixels, icons.Rect); }
            Capture(armImage, Color.Transparent, () =>
            {
                bar?.DrawManually(batch, alsoChildren: true);
                icons?.DrawManually(batch, alsoChildren: true);
            });
        }
        else
        {
            if (browsing && slots.visualSlots?.FirstOrDefault(slot => slot.InventoryKeyIndex == hotbarIndex) is { } selected)
            {
                cursor = selected.InteractRect.Center.ToVector2();
                pointer = this;
            }
            Capture(armImage, Color.Transparent, () => slots.DrawOwn(batch));
            armPixels = Rectangle.Empty;
            if (slots.visualSlots is { } visuals)
            {
                for (int i = 0; i < visuals.Length; i++)
                {
                    if (slots.HideSlot(i) || visuals[i].InventoryKeyIndex < 0) { continue; }
                    Rectangle rect = visuals[i].InteractRect;
                    armPixels = armPixels.IsEmpty ? rect : Rectangle.Union(armPixels, rect);
                }
            }
        }
        armPixels = Rectangle.Intersect(armPixels, armImage.Bounds);
        if (armPixels.Width <= 0 || armPixels.Height <= 0) { ClosePanel(); return false; }

        Vector3 normal = sleeve.Up * (healthFace ? -1f : 1f);
        if (browsing && Vector3.Dot(normal, toViewer) < 0f) { normal = -normal; }
        Vector3 along = sleeve.Forward;
        if (Vector3.Dot(Vector3.Cross(normal, along), head.Up) < 0f) { along = -along; }
        float surfaceWidth = 0.34f;
        float surfaceHeight = Math.Clamp(surfaceWidth * armPixels.Height / armPixels.Width, 0.035f, 0.14f);
        armPanel = new Panel(sleeve.Translation + normal * 0.065f, along, Vector3.Cross(normal, along), surfaceWidth, surfaceHeight);
        if (browsing)
        {
            pointer = this;
            pendingDown = false;
            return true;
        }

        bool hit = Pointer(aim, armPanel.Value, armPixels, trigger && (!wasPressed || dragging), 0f);
        HotbarHovered = hit && !healthFace && slots.visualSlots is { } targets &&
            targets.Any(slot => slot.InventoryKeyIndex >= 0 && slot.InteractRect.Contains(new Point((int)cursor.X, (int)cursor.Y)));
        if (HotbarHovered) { slotModifier = (takeOne && !takeHalf, takeHalf); }
        if (hit) { ray = aim; }
        if (!hit && dragging && !trigger)
        {
            ClosePanel();
            return true;
        }
        if (hit && healthFace && trigger && !wasPressed)
        {
            CharacterHealth.OpenHealthWindow = health;
            pendingDown = false;
        }
        if (!hit && !dragging) { ClosePanel(); }
        return hit || dragging;
    }

    internal void BrowseHotbar(Character actor, int direction, bool confirm)
    {
        int[] keys = actor.Inventory?.visualSlots?
            .Where(slot => !slot.Disabled && slot.InventoryKeyIndex >= 0)
            .Select(slot => slot.InventoryKeyIndex).Distinct().Order().ToArray() ?? [];
        if (keys.Length == 0) { return; }
        int current = Array.IndexOf(keys, hotbarIndex);
        hotbarIndex = keys[current < 0 ? 0 : (current + direction + keys.Length) % keys.Length];
        if (confirm)
        {
            pendingHotbar = hotbarIndex;
            pointer = this;
        }
    }

    private static void InventoryModifier(InputType inputType, ref bool __result)
    {
        if (pointer is not { } hud) { return; }
        if (inputType == InputType.TakeOneFromInventorySlot) { __result |= hud.slotModifier.One; }
        if (inputType == InputType.TakeHalfFromInventorySlot) { __result |= hud.slotModifier.Half; }
    }

    private static void HotbarKey(int index, ref bool __result)
    {
        if (pointer is not { } hud || hud.activeHotbar < 0 || hud.activeHotbar != index) { return; }
        __result = true;
        hud.activeHotbar = -1;
    }
}
