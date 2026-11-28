using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace Barotrauma3D.Rendering;

/// <summary>
/// The stock interaction labels (hold Left Alt: a name tag on every item in reach) are laid out with the hidden 2D
/// camera. While the 3D ship view is on, the stock draw is skipped and the same labels are placed over each item's
/// 3D surface instead, pushed apart on screen and tied to their item by a leader line. The label under the pointer
/// (the reticle while the mouse is captured) is the stock hovered item, so clicking it interacts as in 2D.
/// </summary>
internal sealed class InteractionLabels3D
{
    private const float LineAlpha = 0.5f;
    private const float BackgroundAlpha = 0.7f;
    private const int Margin = 4;
    private const float PushStep = 6f;

    private static InteractionLabels3D? active;

    private readonly Func<WorldMarkers?> markers;
    private readonly FieldInfo labels, labelItem, labelText, hoveredItem, focusedItem, showBacking;
    private readonly PropertyInfo sanitized, controlled;
    private readonly MethodInfo drawString, drawLine, drawBackground, measure, localize, toColor;
    private readonly object font, preserveCase, background, labelColor, hoverColor;
    private readonly Dictionary<string, Vector2> sizes = [];
    private readonly List<Placed> placed = [];
    private bool enabled = true;

    /// <summary>Test only: behave as if Left Alt were held by the controlled character.</summary>
    internal bool ForceShow { get; set; }
    private static object? hovered;
    private static long shownAt;
    /// <summary>The 3D labels were drawn within the last few frames (the stock HUD draws them every frame Alt is held).</summary>
    internal static bool Showing => Environment.TickCount64 - shownAt < 150;
    /// <summary>The item whose 3D label is under the pointer, while the labels show.</summary>
    internal static object? Hovered => Showing ? hovered : null;
    private readonly Func<bool> pointerCaptured;
    private int lastDrawn, lastHidden;

    private readonly record struct Placed(object Item, string Text, Vector2 Anchor, Rectangle Box, float Distance);

    private InteractionLabels3D(Assembly game, Harmony harmony, Func<WorldMarkers?> markers, Func<bool> pointerCaptured)
    {
        this.markers = markers;
        this.pointerCaptured = pointerCaptured;
        Type Get(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type manager = Get("InteractionLabelManager"), gui = Get("GUI"), style = Get("GUIStyle"), guiFont = Get("GUIFont"),
            localized = Get("LocalizedString"), upper = Get("ForceUpperCase"), character = Get("Character");
        Type labelData = AccessTools.Inner(manager, "LabelData") ?? throw new MissingMemberException(manager.FullName, "LabelData");
        labels = Field(manager, "labels");
        hoveredItem = Field(manager, "hoveredItem");
        labelItem = Field(labelData, "Item");
        labelText = Field(labelData, "Text");
        sanitized = AccessTools.Property(labelText.FieldType, "SanitizedValue") ?? throw new MissingMemberException(labelText.FieldType.FullName, "SanitizedValue");
        controlled = AccessTools.Property(character, "Controlled");
        focusedItem = Field(character, "focusedItem");
        showBacking = Field(character, "<ShowInteractionLabels>k__BackingField");
        font = AccessTools.Field(style, "SubHeadingFont").GetValue(null)!;
        background = AccessTools.Field(style, "InteractionLabelBackground").GetValue(null)!;
        FieldInfo color = AccessTools.Field(style, "InteractionLabelColor");
        labelColor = color.GetValue(null)!;
        hoverColor = AccessTools.Field(style, "InteractionLabelHoverColor").GetValue(null)!;
        toColor = AccessTools.Method(color.FieldType, "op_Implicit", [color.FieldType]);
        preserveCase = Enum.Parse(upper, "No");
        localize = AccessTools.Method(localized, "op_Implicit", [typeof(string)]);
        measure = AccessTools.Method(guiFont, "MeasureString", [localized, typeof(bool)]);
        drawString = AccessTools.Method(gui, "DrawString", [typeof(SpriteBatch), typeof(Vector2), typeof(string),
            typeof(Color), typeof(Color?), typeof(int), guiFont, upper]);
        drawLine = AccessTools.Method(gui, "DrawLine", [typeof(SpriteBatch), typeof(Vector2), typeof(Vector2), typeof(Color), typeof(float), typeof(float)]);
        drawBackground = AccessTools.Method(background.GetType(), "Draw", [typeof(SpriteBatch), typeof(Rectangle), typeof(Color), typeof(SpriteEffects)]);
        foreach (var (method, name) in new[] { (toColor, "GUIColor→Color"), (localize, "LocalizedString"), (measure, "MeasureString"),
            (drawString, "GUI.DrawString"), (drawLine, "GUI.DrawLine"), (drawBackground, "GUISprite.Draw") })
        {
            if (method is null) { throw new MissingMethodException(name); }
        }

        MethodInfo draw = AccessTools.DeclaredMethod(manager, "DrawLabels") ?? throw new MissingMethodException(manager.FullName, "DrawLabels");
        harmony.Patch(draw, prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(InteractionLabels3D), nameof(BeforeDrawLabels))));
        MethodInfo control = AccessTools.DeclaredMethod(character, "ControlLocalPlayer") ?? throw new MissingMethodException(character.FullName, "ControlLocalPlayer");
        harmony.Patch(control, postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(InteractionLabels3D), nameof(AfterControl))));
    }

    internal static InteractionLabels3D? TryInstall(Assembly game, Harmony harmony, Func<WorldMarkers?> markers, Func<bool> pointerCaptured)
    {
        try
        {
            active = new InteractionLabels3D(game, harmony, markers, pointerCaptured);
            TestLog.Write("3D interaction labels ready.");
            return active;
        }
        catch (Exception error)
        {
            TestLog.Write($"3D interaction labels unavailable; the stock 2D labels stay. {error}");
            return null;
        }
    }

    private static void AfterControl(object __instance)
    {
        if (active is not { ForceShow: true } labels || !ReferenceEquals(__instance, labels.controlled.GetValue(null))) { return; }
        // Same as holding the key: show the labels and take focus from the hovered label.
        labels.showBacking.SetValue(__instance, true);
        labels.focusedItem.SetValue(__instance, labels.hoveredItem.GetValue(null));
    }

    private static bool BeforeDrawLabels(SpriteBatch __0)
    {
        if (active is not { enabled: true } labels || labels.markers() is not { } world || world.LabelFrame is not { } frame)
        {
            return true;
        }
        try
        {
            labels.Draw(__0, world, frame);
            return false;
        }
        catch (Exception error)
        {
            labels.enabled = false;
            shownAt = 0;
            hovered = null;
            TestLog.Write($"3D interaction labels disabled after an error; the stock 2D labels are back. {error}");
            return true;
        }
    }

    private void Draw(SpriteBatch batch, WorldMarkers world, Rectangle area)
    {
        placed.Clear();
        int hidden = 0;
        foreach (object label in (IEnumerable)labels.GetValue(null)!)
        {
            object item = labelItem.GetValue(label)!;
            // An item behind the camera or outside the view gets no label.
            if (world.ProjectItem(item) is not { } projected) { hidden++; continue; }
            var (anchor, distance) = projected;
            string text = (string)sanitized.GetValue(labelText.GetValue(label))!;
            Vector2 size = Measure(text);
            int width = (int)MathF.Ceiling(size.X) + 2 * Margin, height = (int)MathF.Ceiling(size.Y) + 2 * Margin;
            var box = new Rectangle((int)MathF.Round(anchor.X - width / 2f), (int)MathF.Round(anchor.Y - height / 2f), width, height);
            placed.Add(new Placed(item, text, anchor, box, distance));
        }
        lastDrawn = placed.Count;
        lastHidden = hidden;

        Vector2 centre = new(area.X + area.Width / 2f, area.Y + area.Height / 2f);
        Spread(centre, area);

        // Pointer: the reticle while the mouse is captured, otherwise the freed mouse pointer.
        Vector2 pointer = pointerCaptured() ? centre : Mouse.GetState().Position.ToVector2();
        int under = -1;
        for (int i = placed.Count - 1; i >= 0; i--)
        {
            if (placed[i].Box.Contains(pointer)) { under = i; break; }
        }
        hovered = under >= 0 ? placed[under].Item : null;
        hoveredItem.SetValue(null, hovered);
        shownAt = Environment.TickCount64;

        Color normal = (Color)toColor.Invoke(null, [labelColor])!, highlight = (Color)toColor.Invoke(null, [hoverColor])!;
        for (int i = 0; i < placed.Count; i++)
        {
            if (i != under) { Line(batch, placed[i], normal * LineAlpha); }
        }
        for (int i = 0; i < placed.Count; i++)
        {
            if (i != under) { Box(batch, placed[i], normal); }
        }
        if (under >= 0)
        {
            Line(batch, placed[under], highlight * LineAlpha);
            Box(batch, placed[under], highlight);
        }
    }

    /// <summary>
    /// Pushes overlapping labels apart on screen, away from the view centre. Nearer items keep their place, so a
    /// label sits on its item where it can and only the farther ones move out to a leader line.
    /// </summary>
    private void Spread(Vector2 centre, Rectangle area)
    {
        placed.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        for (int i = 1; i < placed.Count; i++)
        {
            Placed label = placed[i];
            Vector2 away = label.Anchor - centre;
            away = away.LengthSquared() < 1f ? -Vector2.UnitY : Vector2.Normalize(away);
            Rectangle box = label.Box;
            for (int step = 0; step < 200 && Overlaps(box, i); step++)
            {
                Vector2 moved = new Vector2(label.Box.X, label.Box.Y) + away * PushStep * (step + 1);
                box.X = (int)MathF.Round(moved.X);
                box.Y = (int)MathF.Round(moved.Y);
            }
            box.X = Math.Clamp(box.X, area.Left, Math.Max(area.Left, area.Right - box.Width));
            box.Y = Math.Clamp(box.Y, area.Top, Math.Max(area.Top, area.Bottom - box.Height));
            placed[i] = label with { Box = box };
        }

        bool Overlaps(Rectangle box, int count)
        {
            for (int j = 0; j < count; j++)
            {
                // Identical items at the same spot may stack, as in the stock layout.
                if (placed[j].Text == placed[count].Text && Vector2.DistanceSquared(placed[j].Anchor, placed[count].Anchor) < 4f) { continue; }
                if (placed[j].Box.Intersects(box)) { return true; }
            }
            return false;
        }
    }

    private void Line(SpriteBatch batch, Placed label, Color color)
    {
        Rectangle inner = label.Box;
        inner.Inflate(-1, -1);
        if (inner.Contains(label.Anchor)) { return; }
        var edge = new Vector2(Math.Clamp(label.Anchor.X, inner.Left, inner.Right), Math.Clamp(label.Anchor.Y, inner.Top, inner.Bottom));
        drawLine.Invoke(null, [batch, edge, label.Anchor, color, 0f, 2f]);
    }

    private void Box(SpriteBatch batch, Placed label, Color color)
    {
        drawBackground.Invoke(background, [batch, label.Box, color * BackgroundAlpha, SpriteEffects.None]);
        drawString.Invoke(null, [batch, new Vector2(label.Box.X + Margin, label.Box.Y + Margin), label.Text, color,
            null, 0, font, preserveCase]);
    }

    private Vector2 Measure(string text)
    {
        if (!sizes.TryGetValue(text, out Vector2 size))
        {
            size = (Vector2)measure.Invoke(font, [localize.Invoke(null, [text]), false])!;
            if (sizes.Count > 512) { sizes.Clear(); }
            sizes[text] = size;
        }
        return size;
    }

    internal string Command(string command)
    {
        switch (command)
        {
            case "labels hold": ForceShow = true; return "Interaction labels held on (as if Left Alt were down).";
            case "labels release": ForceShow = false; return "Interaction labels released.";
            default:
                string state = !enabled ? "disabled after an error (stock 2D labels)" : Showing ? "showing in 3D" : "not showing";
                string name = Hovered is { } item ? item.ToString() ?? "?" : "none";
                return $"3D interaction labels {state}{(ForceShow ? " (held by test)" : "")}. Last frame: {lastDrawn} drawn, {lastHidden} off screen. Hovered: {name}.";
        }
    }

    private static FieldInfo Field(Type type, string name) =>
        AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
}
