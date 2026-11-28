using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Barotrauma3D.Rendering;

namespace Barotrauma3D.Gameplay;

internal sealed class CharacterHover
{
    private readonly PropertyInfo info, displayName, infoDisplayName, removed, canInteract, canEat, isDead,
        disableInteract, disableFocus, simplePhysics, openHealthWindow, customText, showCustomText,
        isPet, incapacitated, aiController, petBehavior;
    private readonly FieldInfo title, animation, customInteraction, disableHud;
    private readonly MethodInfo canReach, canGrab, canHeal, canPlay, nameColor, hint, localize, measure, draw;
    private readonly object use, grab, health, noUpperCase, headingFont, smallFont;
    private readonly Type enemyAI;
    private readonly List<(string Text, object Font, Color Color, Vector2 Size)> lines = [];
    private CharacterSurface? target;
    private Matrix viewProjection;

    internal CharacterHover(Assembly game)
    {
        Type Get(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type character = Get("Character"), hud = Get("CharacterHUD"), gui = Get("GUI"), style = Get("GUIStyle"),
            font = Get("GUIFont"), localized = Get("LocalizedString"), input = Get("InputType"), upper = Get("ForceUpperCase");
        info = AccessTools.Property(character, "Info");
        displayName = AccessTools.Property(character, "DisplayName");
        infoDisplayName = AccessTools.Property(info.PropertyType, "DisplayName");
        title = AccessTools.Field(info.PropertyType, "Title");
        removed = AccessTools.Property(character, "Removed");
        canInteract = AccessTools.Property(character, "CanInteract");
        canEat = AccessTools.Property(character, "CanEat");
        isDead = AccessTools.Property(character, "IsDead");
        disableInteract = AccessTools.Property(character, "DisableInteract");
        disableFocus = AccessTools.Property(character, "DisableFocusingOnEntities");
        animation = AccessTools.Field(character, "AnimController");
        simplePhysics = AccessTools.Property(animation.FieldType, "SimplePhysicsEnabled");
        openHealthWindow = AccessTools.Property(Get("CharacterHealth"), "OpenHealthWindow");
        customInteraction = AccessTools.Field(character, "onCustomInteract");
        customText = AccessTools.Property(character, "CustomInteractHUDText");
        showCustomText = AccessTools.Property(character, "ShouldShowCustomInteractText");
        isPet = AccessTools.Property(character, "IsPet");
        incapacitated = AccessTools.Property(character, "IsIncapacitated");
        aiController = AccessTools.Property(character, "AIController");
        enemyAI = Get("EnemyAIController");
        petBehavior = AccessTools.Property(enemyAI, "PetBehavior");
        canPlay = AccessTools.Method(petBehavior.PropertyType, "CanPlayWith", [character]);
        canReach = AccessTools.Method(character, "CanInteractWith", [character, typeof(float), typeof(bool), typeof(bool)]);
        canGrab = AccessTools.Method(character, "CanBeDraggedBy", [character]);
        canHeal = AccessTools.Method(character, "CanBeHealedBy", [character, typeof(bool)]);
        nameColor = AccessTools.Method(character, "GetNameColor");
        hint = AccessTools.Method(hud, "GetCachedHudText", [typeof(string), input]);
        localize = AccessTools.Method(localized, "op_Implicit", [typeof(string)]);
        measure = AccessTools.Method(font, "MeasureString", [localized, typeof(bool)]);
        draw = AccessTools.Method(gui, "DrawString", [typeof(SpriteBatch), typeof(Vector2), typeof(string),
            typeof(Color), typeof(Color?), typeof(int), font, upper]);
        disableHud = AccessTools.Field(gui, "DisableHUD");
        headingFont = AccessTools.Field(style, "SubHeadingFont").GetValue(null)!;
        smallFont = AccessTools.Field(style, "SmallFont").GetValue(null)!;
        noUpperCase = Enum.Parse(upper, "No");
        use = Enum.Parse(input, "Use");
        grab = Enum.Parse(input, "Grab");
        health = Enum.Parse(input, "Health");
        Reach = (float)AccessTools.Field(character, "MaxDragDistance").GetRawConstantValue()!;
    }

    private float Reach { get; }
    internal object? Target => target?.Character;
    internal string? Name => lines.Count == 0 ? null : lines[0].Text;
    internal bool HasAction { get; private set; }

    internal void Sample(CharacterSurface? hit, Matrix projection, object player)
    {
        target = hit;
        viewProjection = projection;
        lines.Clear();
        HasAction = false;
        if (hit is not { Character: var character }) { return; }

        object? characterInfo = info.GetValue(character);
        Color color = (Color)nameColor.Invoke(character, null)!;
        Add(characterInfo is null ? displayName.GetValue(character) : infoDisplayName.GetValue(characterInfo), headingFont, color);
        if (characterInfo is not null) { Add(title.GetValue(characterInfo), smallFont, color); }
        if (!CanFocus(player, character)) { return; }

        int identificationLines = lines.Count;
        var promptColor = new Color(140, 226, 169);
        bool canUse = canInteract.GetValue(player) is true;
        bool canEatTarget = isDead.GetValue(character) is true && canEat.GetValue(player) is true;
        if (canUse && incapacitated.GetValue(character) is false && isPet.GetValue(character) is true &&
            aiController.GetValue(character) is { } ai && enemyAI.IsInstanceOfType(ai) &&
            petBehavior.GetValue(ai) is { } pet && canPlay.Invoke(pet, [player]) is true)
        {
            Add(hint.Invoke(null, ["PlayHint", use]), smallFont, promptColor);
        }
        if ((canUse || canEatTarget) && canGrab.Invoke(character, [player]) is true)
        {
            Add(hint.Invoke(null, [canEatTarget ? "EatHint" : "GrabHint", grab]), smallFont, promptColor);
        }
        if (canHeal.Invoke(character, [player, true]) is true)
        {
            Add(hint.Invoke(null, ["HealHint", health]), smallFont, promptColor);
        }
        if (canUse && customInteraction.GetValue(character) is not null && showCustomText.GetValue(character) is true)
        {
            Add(customText.GetValue(character), smallFont, promptColor);
        }
        HasAction = lines.Count > identificationLines;

        void Add(object? value, object font, Color tint)
        {
            string? text = value?.ToString();
            if (string.IsNullOrWhiteSpace(text)) { return; }
            object? localized = value is string ? localize.Invoke(null, [text]) : value;
            Vector2 size = (Vector2)measure.Invoke(font, [localized, false])!;
            lines.Add((text, font, tint, size));
        }
    }

    internal bool CanFocus(object player, object character) =>
        removed.GetValue(character) is false && disableInteract.GetValue(player) is false &&
        disableFocus.GetValue(player) is false && openHealthWindow.GetValue(null) is null &&
        (canInteract.GetValue(player) is true || canEat.GetValue(player) is true) &&
        animation.GetValue(character) is { } controller && simplePhysics.GetValue(controller) is false &&
        canReach.Invoke(player, [character, Reach, true, false]) is true;

    internal void Clear()
    {
        target = null;
        HasAction = false;
        lines.Clear();
    }

    internal void Draw(SpriteBatch batch, Viewport viewport)
    {
        if (target is not { } hit || lines.Count == 0 || disableHud.GetValue(null) is true) { return; }
        Vector4 clip = Vector4.Transform(new Vector4(hit.LabelAnchor, 1f), viewProjection);
        if (clip.W <= 0f || clip.Z < 0f || clip.Z > clip.W) { return; }
        const float margin = 6f;
        float height = lines.Sum(line => line.Size.Y + 3f);
        float x = (1f + clip.X / clip.W) * viewport.Width / 2f;
        float y = Math.Clamp((1f - clip.Y / clip.W) * viewport.Height / 2f - height - margin,
            margin, MathF.Max(margin, viewport.Height - height - margin));
        foreach (var line in lines)
        {
            float left = Math.Clamp(x - line.Size.X / 2f, margin, MathF.Max(margin, viewport.Width - line.Size.X - margin));
            draw.Invoke(null, [batch, new Vector2(MathF.Round(left), MathF.Round(y)), line.Text, line.Color,
                Color.Black * 0.8f, 2, line.Font, noUpperCase]);
            y += line.Size.Y + 3f;
        }
    }
}
