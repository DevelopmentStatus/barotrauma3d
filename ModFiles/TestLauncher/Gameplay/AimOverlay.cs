using System.Reflection;
using Barotrauma3D.Rendering;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Gameplay;

internal static class AimOverlay
{
    private static FieldInfo? disableHud;
    private static bool disableHudLooked;

    /// <summary>The crosshair setting is on and the stock togglehud command has not hidden the HUD.</summary>
    private static bool ShowReticle
    {
        get
        {
            if (!RenderSettings.Crosshair) { return false; }
            if (!disableHudLooked)
            {
                disableHudLooked = true;
                disableHud = AccessTools.TypeByName("Barotrauma.GUI") is { } gui ? AccessTools.Field(gui, "DisableHUD") : null;
            }
            return disableHud?.GetValue(null) is not true;
        }
    }

    internal static void Draw(SpriteBatch batch, Texture2D pixel, Viewport viewport, GameplayAdapter status)
    {
        var centre = new Vector2(viewport.X + viewport.Width / 2f, viewport.Y + viewport.Height / 2f);
        Color reticle = status.Target switch
        {
            GameplayAdapter.TargetState.Ready => new Color(116, 239, 175),
            GameplayAdapter.TargetState.Denied => new Color(250, 151, 106),
            _ => new Color(232, 238, 244, 200),
        };
        var shadow = new Color(10, 15, 20, 225);
        batch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, SamplerState.PointClamp,
            DepthStencilState.None, RasterizerState.CullNone);
        try
        {
            status.DrawCharacterHover(batch, viewport);
            if (!ShowReticle) { return; }
            Stroke(centre - new Vector2(9f, 0f), centre - new Vector2(4f, 0f), reticle);
            Stroke(centre + new Vector2(4f, 0f), centre + new Vector2(9f, 0f), reticle);
            Stroke(centre - new Vector2(0f, 9f), centre - new Vector2(0f, 4f), reticle);
            Stroke(centre + new Vector2(0f, 4f), centre + new Vector2(0f, 9f), reticle);
        }
        finally
        {
            batch.End();
        }

        void Stroke(Vector2 start, Vector2 end, Color color)
        {
            Vector2 length = end - start;
            float angle = MathF.Atan2(length.Y, length.X);
            batch.Draw(pixel, start, null, shadow, angle, new Vector2(0, 0.5f), new Vector2(length.Length(), 3f), SpriteEffects.None, 0);
            batch.Draw(pixel, start, null, color, angle, new Vector2(0, 0.5f), new Vector2(length.Length(), 1.4f), SpriteEffects.None, 0);
        }
    }
}
