using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Barotrauma3D.Gameplay;

namespace Barotrauma3D.Rendering;

/// <summary>
/// The attach preview of a held attachable item, drawn in 3D. Vanilla's <c>Holdable.Draw</c> shows it while Aim is
/// held: the item's sprite at half opacity where it will go (white, or red where it cannot be attached). The held item
/// is a posed 3D model here, so that stock draw never reaches the scene. Instead, while <see cref="AttachState"/> has
/// the reticle on the back wall, the same sprite and tint are drawn at the stock attach position (the game's own snap
/// and reach, read from the private GetAttachPosition), on the back-wall layer the item will sit on once attached.
/// </summary>
internal sealed partial class EntitySprites
{
    /// <summary>The ghost sits this far in front of its wall layer, so it shows over what is already there.</summary>
    private const float AttachGhostLift = 0.004f;

    /// <summary>Premultiplied alpha blending, as the stock sprite batch draws the preview.</summary>
    private static readonly BlendState AttachGhostBlend = new()
    {
        Name = "Barotrauma3D.AttachGhost",
        ColorSourceBlend = Blend.One, ColorDestinationBlend = Blend.InverseSourceAlpha,
        AlphaSourceBlend = Blend.One, AlphaDestinationBlend = Blend.InverseSourceAlpha,
    };

    private readonly SpriteQuadBatch attachGhost = new();
    private MethodInfo? attachPosition, canBeAttached;
    private bool attachGhostFailed;
    private int attachGhosts;

    private void AddAttachGhost(Func<Vector2, Vector2> local)
    {
        attachGhost.Clear();
        attachGhosts = 0;
        if (attachGhostFailed || !AttachState.Fresh || !AttachState.Valid ||
            AttachState.Item is not { } item || AttachState.Holdable is not { } holdable || AttachState.Player is not { } player) { return; }
        try
        {
            if (attachPosition is null)
            {
                Type type = holdable.GetType();
                while (type.BaseType is not null && AccessTools.DeclaredMethod(type, "GetAttachPosition") is null) { type = type.BaseType; }
                Type character = player.GetType();
                attachPosition = AccessTools.Method(type, "GetAttachPosition", [character, typeof(bool)])
                    ?? throw new MissingMethodException(type.FullName, "GetAttachPosition");
                canBeAttached = ReflectionCompat.Method(type, "CanBeAttached", character)
                    ?? throw new MissingMethodException(type.FullName, "CanBeAttached");
            }
            if (itemSprite(item) is not { } sprite || Sprite(sprite) is not RoomSprite art) { return; }
            // Sub-relative like Character.Position; the stock preview adds the sub's DrawPosition (none outside).
            Vector2 attach = (Vector2)attachPosition.Invoke(holdable, [player, false])!;
            if (owner(player) is { } sub) { attach += subDraw(sub); }
            bool allowed = ReflectionCompat.Invoke(canBeAttached!, holdable, player) is true;
            Color indicator = allowed ? Color.White : Color.Red;
            Color stock = itemColor(item);
            // Premultiplied, like the stock SpriteColor.Multiply(indicator) * 0.5f.
            Color tint = new Color(stock.ToVector4() * indicator.ToVector4()) * 0.5f;
            attachGhost.Add(new SpriteQuad(art, spriteOrigin(sprite), new Vector2(itemScale(item) / displayUnits),
                new Vector3(local(attach), AttachState.Hit.Z + AttachGhostLift), Vector3.UnitX, -itemRotation(item),
                SpriteEffects.None, tint));
            attachGhosts++;
        }
        catch (Exception error)
        {
            attachGhostFailed = true;
            TestLog.Write($"3D attach preview disabled. {error.GetBaseException().Message}");
        }
    }

    private void DrawAttachGhost(GraphicsDevice graphics, AlphaTestEffect effect)
    {
        if (attachGhosts > 0) { attachGhost.DrawGlow(graphics, effect, AttachGhostBlend); }
    }
}
