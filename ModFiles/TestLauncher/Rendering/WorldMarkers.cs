using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

internal sealed class WorldMarkers
{
    private const float SameRoomHideDistance = 3f;
    private const float MinimumHideDistance = 1f;
    private const float IconHeightAboveAnchor = 0.9f;
    private const float InspectRange = 5f;
    private const float RepairRange = 3f;

    private static WorldMarkers? active;
    private readonly Type character;
    private readonly FieldInfo controlledHull, spriteBatch, styleColor, missionPrefab;
    private readonly FieldInfo brokenItems, brokenIcon, repairRed, repairOrange;
    private readonly Func<object?, object?> submarineTeam;
    private readonly PropertyInfo controlled, removed, dead, incapacitated, drawPosition, worldPosition,
        spriteTexture, spriteRectangle, guiScale, submarine, itemHeight, itemInteraction, itemIconStyle,
        displayMissionIcons, missionTargets, missionIcon, missionColor, missionRange;
    private readonly PropertyInfo repairableItems, repairables, needsRepair, itemHull, itemInventory, condition, maxCondition,
        brokenIconValue, brokenIconSprite, characterTeam, submarineInfo, isWreck;
    private readonly MethodInfo interactionIcon, drawHud, getStyle, getSprite, localize, measure, drawText;
    private readonly object smallFont, preserveCase, examine;
    private readonly object emptyBrokenItems;
    private readonly MethodInfo itemInteractable, guiColorConversion;
    private readonly MethodInfo drawIndicator, drawOrderIndicator, drawObjectiveIndicator;
    private readonly PropertyInfo rangeStart, rangeEnd, orderTarget, controllerItem, indicatorArrow;
    private readonly FieldInfo orderController, objectiveEntity;
    private bool indicatorsEnabled = true;
    private readonly MethodInfo drawSpeechBubbles, screenToWorld;
    private readonly FieldInfo speechBubbles, bubblePrevious, bubblePosition, bubbleMoveUp, bubbleSpeaker, bubbleSubmarine, bubbleTextSize;
    private readonly PropertyInfo characterPosition, submarineDrawPosition;
    private bool speechBubblesEnabled = true;
    // Just above the head; the bubble's bottom edge sits here rather than its centre.
    private const float SpeechBubbleHeightAboveAnchor = 0.7f;
    // Set while the stock character HUD draws, so only its indicators are redirected into 3D.
    private static int hudDepth;
    private static object? indicatorTarget;
    private readonly float displayUnitsPerMetre;
    private Frame? frame;
    private bool outpostMarkersEnabled = true;
    private bool missionMarkersEnabled = true;
    private bool repairMarkersEnabled = true;

    private readonly record struct Frame(Matrix ViewProjection, Rectangle Area, Vector2 ShipDrawOrigin, Vector3 PlayerPosition,
        IReadOnlyList<ItemSurface>? ItemSurfaces);

    private WorldMarkers(Assembly game, float displayUnitsPerMetre)
    {
        this.displayUnitsPerMetre = displayUnitsPerMetre;
        Type Get(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
        character = Get("Character");
        Type entity = Get("Entity"), hud = Get("CharacterHUD"), style = Get("GUIStyle"), gui = Get("GUI");
        Type font = Get("GUIFont"), localized = Get("LocalizedString"), upper = Get("ForceUpperCase");
        Type item = Get("Item"), mission = Get("Mission");
        Type identifier = AccessTools.Field(character, "MerchantIdentifier").FieldType;

        // The compiler emits this local function as a static method. Match its name and arguments
        // without relying on the compiler's generated ordinal.
        interactionIcon = hud.GetMethods(BindingFlags.Static | BindingFlags.NonPublic).Single(method =>
            method.Name.StartsWith("<Draw>g__DrawInteractionIcon|", StringComparison.Ordinal) &&
            method.GetParameters() is [var target, var icon, ..] &&
            target.ParameterType == entity && icon.ParameterType == identifier);
        controlled = AccessTools.Property(character, "Controlled");
        controlledHull = AccessTools.Field(character, "CurrentHull");
        removed = AccessTools.Property(entity, "Removed");
        dead = AccessTools.Property(character, "IsDead");
        incapacitated = AccessTools.Property(character, "IsIncapacitated");
        drawPosition = AccessTools.Property(entity, "DrawPosition");
        worldPosition = AccessTools.Property(entity, "WorldPosition");
        submarine = AccessTools.Property(entity, "Submarine");
        spriteBatch = AccessTools.Field(Get("GameMain"), "spriteBatch");
        getStyle = AccessTools.Method(style, "GetComponentStyle", [identifier]);
        styleColor = AccessTools.Field(getStyle.ReturnType, "Color");
        getSprite = AccessTools.Method(getStyle.ReturnType, "GetDefaultSprite", Type.EmptyTypes);
        spriteTexture = AccessTools.Property(getSprite.ReturnType, "Texture");
        spriteRectangle = AccessTools.Property(getSprite.ReturnType, "SourceRect");
        guiScale = AccessTools.Property(gui, "Scale");
        smallFont = AccessTools.Field(style, "SmallFont").GetValue(null)!;
        preserveCase = Enum.Parse(upper, "No");
        localize = AccessTools.Method(localized, "op_Implicit", [typeof(string)]);
        measure = AccessTools.Method(font, "MeasureString", [localized, typeof(bool)]);
        drawText = AccessTools.Method(gui, "DrawString", [typeof(SpriteBatch), typeof(Vector2), typeof(string),
            typeof(Color), typeof(Color?), typeof(int), font, upper]);
        drawHud = AccessTools.DeclaredMethod(hud, "Draw", [typeof(SpriteBatch), character, Get("Camera")]);
        itemIconStyle = AccessTools.Property(item, "IconStyle");
        itemInteraction = AccessTools.Property(item, "CampaignInteractionType");
        itemHeight = AccessTools.Property(item, "RectHeight");
        examine = Enum.Parse(itemInteraction.PropertyType, "Examine");
        displayMissionIcons = AccessTools.Property(mission, "DisplayTargetHudIcons");
        missionTargets = AccessTools.Property(mission, "HudIconTargets");
        missionPrefab = AccessTools.Field(mission, "Prefab");
        missionIcon = AccessTools.Property(missionPrefab.FieldType, "HudIcon");
        missionColor = AccessTools.Property(missionPrefab.FieldType, "HudIconColor");
        missionRange = AccessTools.Property(missionPrefab.FieldType, "HudIconMaxDistance");
        brokenItems = AccessTools.Field(hud, "brokenItems");
        emptyBrokenItems = Activator.CreateInstance(brokenItems.FieldType)!;
        brokenIcon = AccessTools.Field(style, "BrokenIcon");
        brokenIconValue = AccessTools.Property(brokenIcon.FieldType, "Value");
        brokenIconSprite = AccessTools.Property(brokenIconValue.PropertyType, "Sprite");
        repairRed = AccessTools.Field(style, "Red");
        repairOrange = AccessTools.Field(style, "Orange");
        guiColorConversion = AccessTools.Method(repairRed.FieldType, "op_Implicit", [repairRed.FieldType]);
        repairableItems = AccessTools.Property(item, "RepairableItems");
        repairables = AccessTools.Property(item, "Repairables");
        needsRepair = AccessTools.Property(Get("Items.Components.Repairable"), "IsBelowRepairIconThreshold");
        itemHull = AccessTools.Property(item, "CurrentHull");
        itemInventory = AccessTools.Property(item, "ParentInventory");
        itemInteractable = ReflectionCompat.Method(item, "IsInteractable", character)!;
        condition = AccessTools.Property(item, "Condition");
        maxCondition = AccessTools.Property(item, "MaxCondition");
        characterTeam = AccessTools.Property(character, "TeamID");
        submarineTeam = ReflectionCompat.Getter(submarine.PropertyType, "TeamID") ?? throw new MissingMemberException(submarine.PropertyType.FullName, "TeamID");
        submarineInfo = AccessTools.Property(submarine.PropertyType, "Info");
        isWreck = AccessTools.Property(submarineInfo.PropertyType, "IsWreck");

        // Order, objective and deconstruct markers (medical reports, "ignore this", leaks...) all reach the
        // screen through GUI.DrawIndicator, which places them with the stock 2D camera.
        Type order = Get("Order");
        drawIndicator = gui.GetMethods(BindingFlags.Static | BindingFlags.Public).Single(method =>
            method.Name == "DrawIndicator" && method.GetParameters() is [_, _, _, var range, ..] &&
            range.ParameterType.IsByRef && range.ParameterType.GetElementType()!.Name.StartsWith("Range", StringComparison.Ordinal));
        Type rangeType = drawIndicator.GetParameters()[3].ParameterType.GetElementType()!;
        rangeStart = AccessTools.Property(rangeType, "Start");
        rangeEnd = AccessTools.Property(rangeType, "End");
        indicatorArrow = AccessTools.Property(gui, "Arrow");
        drawOrderIndicator = AccessTools.DeclaredMethod(hud, "DrawOrderIndicator");
        drawObjectiveIndicator = AccessTools.DeclaredMethod(hud, "DrawObjectiveIndicator");
        orderTarget = AccessTools.Property(order, "TargetSpatialEntity");
        orderController = AccessTools.Field(order, "ConnectedController");
        controllerItem = AccessTools.Property(orderController.FieldType, "Item");
        objectiveEntity = AccessTools.Field(drawObjectiveIndicator.GetParameters()[3].ParameterType, "Entity");

        // Chat speech bubbles float above the speaker in stock 2D world space.
        // Barotrauma 1.15 moved them from Character to a static SpeechBubbleManager, and the speaker to "Entity".
        Type bubbleOwner = game.GetType("Barotrauma.SpeechBubbleManager") ?? character;
        drawSpeechBubbles = AccessTools.DeclaredMethod(bubbleOwner, "DrawSpeechBubbles");
        screenToWorld = AccessTools.Method(Get("Camera"), "ScreenToWorld", [typeof(Vector2)]);
        speechBubbles = AccessTools.Field(bubbleOwner, "speechBubbles");
        Type bubble = game.GetType("Barotrauma.SpeechBubble") ?? AccessTools.Inner(character, "SpeechBubble");
        bubblePrevious = AccessTools.Field(bubble, "PrevPosition");
        bubblePosition = AccessTools.Field(bubble, "Position");
        bubbleMoveUp = AccessTools.Field(bubble, "MoveUpAmount");
        bubbleSpeaker = AccessTools.Field(bubble, "Character") ?? AccessTools.Field(bubble, "Entity");
        bubbleSubmarine = AccessTools.Field(bubble, "Submarine");
        bubbleTextSize = AccessTools.Field(bubble, "TextSize");
        characterPosition = AccessTools.Property(entity, "Position");
        submarineDrawPosition = AccessTools.Property(submarine.PropertyType, "DrawPosition");
    }

    internal static WorldMarkers? TryInstall(Assembly game, Harmony harmony, float displayUnitsPerMetre)
    {
        try
        {
            var markers = new WorldMarkers(game, displayUnitsPerMetre);
            harmony.Patch(markers.interactionIcon, prefix: new HarmonyMethod(
                AccessTools.DeclaredMethod(typeof(WorldMarkers), nameof(BeforeDrawInteractionIcon))));
            active = markers;
            try
            {
                harmony.Patch(markers.drawHud, transpiler: new HarmonyMethod(
                    AccessTools.DeclaredMethod(typeof(WorldMarkers), nameof(ReplaceStockMarkerChecks))));
            }
            catch (Exception error)
            {
                markers.DisableMissionMarkers(error);
                markers.repairMarkersEnabled = false;
            }
            try
            {
                HarmonyMethod Hook(string name) => new(AccessTools.DeclaredMethod(typeof(WorldMarkers), name));
                harmony.Patch(markers.drawHud, prefix: Hook(nameof(EnterHud)), finalizer: Hook(nameof(LeaveHud)));
                harmony.Patch(markers.drawOrderIndicator, prefix: Hook(nameof(BeforeOrderIndicator)),
                    finalizer: Hook(nameof(ClearIndicatorTarget)));
                harmony.Patch(markers.drawObjectiveIndicator, prefix: Hook(nameof(BeforeObjectiveIndicator)),
                    finalizer: Hook(nameof(ClearIndicatorTarget)));
                harmony.Patch(markers.drawIndicator, prefix: Hook(nameof(BeforeDrawIndicator)));
            }
            catch (Exception error)
            {
                markers.indicatorsEnabled = false;
                TestLog.Write($"3D HUD indicators unavailable. {error}");
            }
            try
            {
                // The focused-item ring and its name/hint label, and progress bars (repairs, welding), are
                // placed with Camera.WorldToScreen.
                var transpiler = new HarmonyMethod(AccessTools.DeclaredMethod(typeof(WorldMarkers), nameof(ProjectWorldToScreenCalls)));
                harmony.Patch(markers.drawHud, transpiler: transpiler);
                harmony.Patch(AccessTools.DeclaredMethod(game.GetType("Barotrauma.HUDProgressBar", throwOnError: true)!, "Draw"),
                    transpiler: transpiler);
            }
            catch (Exception error)
            {
                TestLog.Write($"3D item focus overlay unavailable. {error}");
            }
            try
            {
                harmony.Patch(markers.drawSpeechBubbles,
                    prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(WorldMarkers), nameof(BeforeSpeechBubbles))),
                    finalizer: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(WorldMarkers), nameof(AfterSpeechBubbles))));
            }
            catch (Exception error)
            {
                markers.speechBubblesEnabled = false;
                TestLog.Write($"3D speech bubbles unavailable. {error}");
            }
            return markers;
        }
        catch (Exception error)
        {
            TestLog.Write($"3D world markers unavailable. {error}");
            return null;
        }
    }

    internal void ClearFrame() => frame = null;

    /// <summary>The screen area of this frame's 3D ship view, or null while the 3D view is not drawn.</summary>
    internal Rectangle? LabelFrame => frame?.Area;

    /// <summary>
    /// Where an item appears on screen in this frame's 3D view (the centre of its 3D surface, or its position on the
    /// character plane), and its distance from the player in metres. Null when it is off screen or no frame is drawn.
    /// </summary>
    internal (Vector2 Screen, float Distance)? ProjectItem(object item)
    {
        if (frame is not { } currentFrame) { return null; }
        Vector3 anchor = SurfaceAnchor(item, currentFrame) ??
            new Vector3(((Vector2)drawPosition.GetValue(item)! - currentFrame.ShipDrawOrigin) / displayUnitsPerMetre, 0f);
        return Project(anchor, currentFrame) is { } screen ? (screen, Vector3.Distance(currentFrame.PlayerPosition, anchor)) : null;
    }

    internal void SetFrame(Matrix viewProjection, Rectangle area, Vector2 shipDrawOrigin, Vector3 playerPosition,
        IReadOnlyList<ItemSurface>? itemSurfaces) =>
        frame = new Frame(viewProjection, area, shipDrawOrigin, playerPosition, itemSurfaces);

    private static readonly List<(object Bubble, Vector2 Previous, Vector2 Position, float MoveUp)> movedBubbles = [];

    private static void BeforeSpeechBubbles(object __1)
    {
        if (active is not { speechBubblesEnabled: true, frame: { } currentFrame } markers) { return; }
        try
        {
            markers.PlaceSpeechBubbles(__1, currentFrame);
        }
        catch (Exception error)
        {
            RestoreSpeechBubbles();
            markers.speechBubblesEnabled = false;
            TestLog.Write($"3D speech bubbles disabled after an error. {error}");
        }
    }

    private static Exception? AfterSpeechBubbles(Exception? __exception)
    {
        RestoreSpeechBubbles();
        return __exception;
    }

    private static void RestoreSpeechBubbles()
    {
        if (active is not { } markers) { movedBubbles.Clear(); return; }
        foreach (var (bubble, previous, position, moveUp) in movedBubbles)
        {
            markers.bubblePrevious.SetValue(bubble, previous);
            markers.bubblePosition.SetValue(bubble, position);
            markers.bubbleMoveUp.SetValue(bubble, moveUp);
        }
        movedBubbles.Clear();
    }

    /// <summary>
    /// Moves each bubble, for this draw only, to the stock world point that lands on screen above the speaker's
    /// 3D head. The stock code then draws it with its own bubble frame and text; the finalizer restores the
    /// bubble state its update logic relies on.
    /// </summary>
    private void PlaceSpeechBubbles(object camera, Frame currentFrame)
    {
        movedBubbles.Clear();
        foreach (object bubble in (IEnumerable)speechBubbles.GetValue(null)!)
        {
            var previous = (Vector2)bubblePrevious.GetValue(bubble)!;
            var position = (Vector2)bubblePosition.GetValue(bubble)!;
            float moveUp = (float)bubbleMoveUp.GetValue(bubble)!;
            movedBubbles.Add((bubble, previous, position, moveUp));

            Vector2 screen = new(-100000f);
            if (bubbleSpeaker.GetValue(bubble) is { } speaker && character.IsInstanceOfType(speaker) && removed.GetValue(speaker) is not true)
            {
                // Keep the stock float-up and overlap offsets relative to the speaker, in metres.
                Vector2 desired = (Vector2)characterPosition.GetValue(speaker)! + Vector2.UnitY * 100f;
                Vector2 offset = (position - desired + Vector2.UnitY * moveUp) / displayUnitsPerMetre;
                Vector3 anchor = TargetAnchor(speaker, SpeechBubbleHeightAboveAnchor, currentFrame) + new Vector3(offset, 0f);
                if (Project(anchor, currentFrame) is { } projected) { screen = projected; }
            }

            Vector2 world = (Vector2)screenToWorld.Invoke(camera, [screen])!;
            // Stock draws the bubble centred on its point, in world units; lift it by half its height.
            world.Y += ((Vector2)bubbleTextSize.GetValue(bubble)!).Y / 2f + 8f;
            if (bubbleSubmarine.GetValue(bubble) is { } boat) { world -= (Vector2)submarineDrawPosition.GetValue(boat)!; }
            bubblePrevious.SetValue(bubble, world);
            bubblePosition.SetValue(bubble, world);
            bubbleMoveUp.SetValue(bubble, 0f);
        }
    }

    private static Vector2? Project(Vector3 anchor, Frame currentFrame)
    {
        Vector4 clip = Vector4.Transform(new Vector4(anchor, 1f), currentFrame.ViewProjection);
        if (clip.W <= 0f || clip.Z < 0f || clip.Z > clip.W ||
            MathF.Abs(clip.X) > clip.W || MathF.Abs(clip.Y) > clip.W)
        {
            return null;
        }
        Rectangle area = currentFrame.Area;
        return new Vector2(
            area.X + (1f + clip.X / clip.W) * area.Width / 2f,
            area.Y + (1f - clip.Y / clip.W) * area.Height / 2f);
    }

    private static IEnumerable<CodeInstruction> ProjectWorldToScreenCalls(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo replacement = AccessTools.DeclaredMethod(typeof(WorldMarkers), nameof(WorldToScreen3D));
        int replaced = 0;
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.operand is MethodInfo { Name: "WorldToScreen" } method &&
                method.DeclaringType?.FullName == "Barotrauma.Camera" &&
                method.GetParameters() is [{ ParameterType: var type }] && type == typeof(Vector2))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = replacement;
                replaced++;
            }
            yield return instruction;
        }
        if (replaced == 0) { TestLog.Write("3D item focus overlay: no WorldToScreen calls found."); }
    }

    private bool focusOverlayEnabled = true;
    private static MethodInfo? stockWorldToScreen;

    /// <summary>
    /// Stand-in for <c>Camera.WorldToScreen</c> inside the HUD: while the 3D view is on, a world point is placed on
    /// the 3D surface of the item drawn there (or on the character plane) and projected with the 3D camera.
    /// </summary>
    private static Vector2 WorldToScreen3D(object camera, Vector2 position)
    {
        var markers = active;
        if (markers is { focusOverlayEnabled: true, frame: { } currentFrame })
        {
            try
            {
                Vector3 anchor;
                if (markers.FindItemAt(position, currentFrame) is { } item && SurfaceAnchor(item, currentFrame) is { } surface)
                {
                    anchor = surface;
                }
                else
                {
                    Vector2 local = (position - currentFrame.ShipDrawOrigin) / markers.displayUnitsPerMetre;
                    anchor = new Vector3(local, 0f);
                }
                return Project(anchor, currentFrame) ?? new Vector2(-100000f);
            }
            catch (Exception error)
            {
                markers.focusOverlayEnabled = false;
                TestLog.Write($"3D item focus overlay disabled after an error. {error}");
            }
        }
        stockWorldToScreen ??= AccessTools.Method(camera.GetType(), "WorldToScreen", [typeof(Vector2)]);
        return (Vector2)stockWorldToScreen.Invoke(camera, [position])!;
    }

    private static void EnterHud() => hudDepth++;

    private static Exception? LeaveHud(Exception? __exception)
    {
        hudDepth = Math.Max(0, hudDepth - 1);
        indicatorTarget = null;
        return __exception;
    }

    private static void BeforeOrderIndicator(object[] __args)
    {
        if (active is not { } markers || __args[3] is not { } order) { return; }
        object? controller = markers.orderController.GetValue(order);
        indicatorTarget = (controller is null ? null : markers.controllerItem.GetValue(controller)) ??
            markers.orderTarget.GetValue(order);
    }

    private static void BeforeObjectiveIndicator(object[] __args)
    {
        if (active is not { } markers || __args[3] is not { } objective) { return; }
        indicatorTarget = markers.objectiveEntity.GetValue(objective);
    }

    private static Exception? ClearIndicatorTarget(Exception? __exception)
    {
        indicatorTarget = null;
        return __exception;
    }

    private static bool BeforeDrawIndicator(object[] __args)
    {
        if (hudDepth == 0 || active is not { indicatorsEnabled: true, frame: { } currentFrame } markers ||
            __args[0] is not SpriteBatch batch || __args[4] is not { } sprite)
        {
            return true;
        }

        try
        {
            markers.DrawIndicator(batch, (Vector2)__args[1], __args[3], sprite, (Color)__args[5],
                (bool)__args[6] && indicatorTarget is not null, (float)__args[7], (float?)__args[8], currentFrame);
            return false;
        }
        catch (Exception error)
        {
            markers.indicatorsEnabled = false;
            TestLog.Write($"3D HUD indicators disabled after an error. {error}");
            return true;
        }
    }

    private void DrawIndicator(SpriteBatch batch, Vector2 position, object range, object sprite, Color color,
        bool showDirection, float scaleMultiplier, float? overrideAlpha, Frame currentFrame)
    {
        object? target = indicatorTarget ?? FindItemAt(position, currentFrame);
        Vector3 anchor;
        // Order targets can also be bare positions, which have no entity anchor.
        if (target is not null && drawPosition.DeclaringType!.IsInstanceOfType(target) && removed.GetValue(target) is not true)
        {
            // Keep the stock side-by-side offset when several orders share one target.
            // Objectives pass WorldPosition. Orders pass DrawPosition with an optional side-by-side offset.
            Vector2 offset = position == (Vector2)worldPosition.GetValue(target)!
                ? Vector2.Zero : (position - (Vector2)drawPosition.GetValue(target)!) / displayUnitsPerMetre;
            float lift = character.IsInstanceOfType(target) ? IconHeightAboveAnchor : 0f;
            anchor = (SurfaceAnchor(target, currentFrame) ?? TargetAnchor(target, lift, currentFrame)) + new Vector3(offset, 0f);
        }
        else
        {
            Vector2 local = (position - currentFrame.ShipDrawOrigin) / displayUnitsPerMetre;
            anchor = new Vector3(local, 0f);
        }

        float distance = Vector3.Distance(currentFrame.PlayerPosition, anchor);
        float alpha;
        if (overrideAlpha is { } fixedAlpha)
        {
            alpha = fixedAlpha;
        }
        else
        {
            // Stock indicators fade over 100 display units at either end of their visible range.
            float fade = 100f / displayUnitsPerMetre;
            float start = (float)rangeStart.GetValue(range)! / displayUnitsPerMetre;
            float end = (float)rangeEnd.GetValue(range)! / displayUnitsPerMetre;
            if (distance < start || distance > end) { return; }
            alpha = Math.Min(Math.Min((distance - start) / fade, 1f - (distance - end + fade) / fade), 1f);
        }
        if (alpha <= 0f) { return; }
        DrawMarker(batch, anchor, sprite, color * alpha, null, alpha, currentFrame, scaleMultiplier, showDirection);
    }

    private object? FindItemAt(Vector2 position, Frame currentFrame)
    {
        if (currentFrame.ItemSurfaces is not { } surfaces) { return null; }
        foreach (ItemSurface surface in surfaces)
        {
            if (!surface.IsButton && Vector2.DistanceSquared((Vector2)drawPosition.GetValue(surface.Item)!, position) < 1f)
            {
                return surface.Item;
            }
        }
        return null;
    }

    private static Vector3? SurfaceAnchor(object item, Frame currentFrame)
    {
        if (currentFrame.ItemSurfaces is not { } surfaces) { return null; }
        foreach (ItemSurface surface in surfaces)
        {
            if (surface.IsButton || !ReferenceEquals(surface.Item, item)) { continue; }
            return surface.Surface.Start + (surface.Surface.Across + surface.Surface.Up) * 0.5f;
        }
        return null;
    }

    private static bool BeforeDrawInteractionIcon(object __0, object __1)
    {
        if (active is not { outpostMarkersEnabled: true, frame: { } currentFrame } markers ||
            !markers.character.IsInstanceOfType(__0))
        {
            return true;
        }

        string? iconName = __1.ToString();
        if (iconName is not ("CampaignInteractionIcon.Store" or "CampaignInteractionIcon.Upgrade" or
                "CampaignInteractionIcon.PurchaseSub" or "CampaignInteractionIcon.MedicalClinic" or
                "CampaignInteractionIcon.Cargo" or "CampaignInteractionIcon.Crew" or "CampaignInteractionIcon.Talk" or
                "CampaignInteractionIcon.Examine"))
        {
            return true;
        }

        try
        {
            markers.Draw(__0, __1, iconName == "CampaignInteractionIcon.Examine", currentFrame);
            return false;
        }
        catch (Exception error)
        {
            markers.outpostMarkersEnabled = false;
            TestLog.Write($"3D outpost markers disabled after an error. {error}");
            return true;
        }
    }

    private static IEnumerable<CodeInstruction> ReplaceStockMarkerChecks(IEnumerable<CodeInstruction> instructions)
    {
        var markers = active!;
        var code = instructions.ToList();
        ReplaceCheck(markers.displayMissionIcons.GetMethod!, nameof(DrawMissionOrUseVanilla));
        ReplaceCheck(markers.itemIconStyle.GetMethod!, nameof(DrawInspectItemOrUseVanilla), markers.itemIconStyle.PropertyType);
        int brokenList = code.FindIndex(instruction => instruction.LoadsField(markers.brokenItems));
        if (brokenList >= 0)
        {
            ReplaceWithDraw(brokenList, nameof(DrawRepairsOrUseVanilla), markers.brokenItems.FieldType);
        }
        else
        {
            TestLog.Write("3D HUD repair markers: stock item list not found.");
        }
        return code;

        void ReplaceCheck(MethodInfo getter, string replacementName, Type? returnType = null)
        {
            // Replace the eligibility check before the stock 2D projection and line-of-sight checks.
            for (int index = 0; index + 1 < code.Count; index++)
            {
                if (code[index].Calls(getter) &&
                    (code[index + 1].opcode == OpCodes.Brfalse || code[index + 1].opcode == OpCodes.Brfalse_S))
                {
                    ReplaceWithDraw(index, replacementName, returnType);
                    return;
                }
            }
            // Keep the other HUD patches installable when a game update changes an optional marker check.
            TestLog.Write($"3D HUD marker eligibility check not found for {getter.Name}.");
        }

        void ReplaceWithDraw(int index, string replacementName, Type? returnType)
        {
            MethodInfo replacement = AccessTools.DeclaredMethod(typeof(WorldMarkers), replacementName);
            if (returnType is not null) { replacement = replacement.MakeGenericMethod(returnType); }
            code[index].opcode = OpCodes.Ldarg_0;
            code[index].operand = null;
            code.InsertRange(index + 1, [new CodeInstruction(OpCodes.Ldarg_1), new CodeInstruction(OpCodes.Call, replacement)]);
        }
    }

    private static TList DrawRepairsOrUseVanilla<TList>(SpriteBatch batch, object player) where TList : class
    {
        var markers = active!;
        if (markers.frame is not { } currentFrame)
        {
            return (TList)markers.brokenItems.GetValue(null)!;
        }

        try
        {
            if (markers.repairMarkersEnabled) { markers.DrawRepairs(batch, player, currentFrame); }
        }
        catch (Exception error)
        {
            markers.repairMarkersEnabled = false;
            TestLog.Write($"3D repair markers disabled after an error. {error}");
        }
        return (TList)markers.emptyBrokenItems;
    }

    private void DrawRepairs(SpriteBatch batch, object player, Frame currentFrame)
    {
        if (controlledHull.GetValue(player) is not { } room ||
            submarine.GetValue(player) is not { } boat ||
            !Equals(submarineTeam(boat), characterTeam.GetValue(player)) ||
            submarineInfo.GetValue(boat) is not { } info || isWreck.GetValue(info) is true ||
            brokenIconValue.GetValue(brokenIcon.GetValue(null)) is not { } icon ||
            brokenIconSprite.GetValue(icon) is not { } sprite)
        {
            return;
        }

        var red = (Color)guiColorConversion.Invoke(null, [repairRed.GetValue(null)])!;
        var orange = (Color)guiColorConversion.Invoke(null, [repairOrange.GetValue(null)])!;
        foreach (object item in (IEnumerable)repairableItems.GetValue(null)!)
        {
            if (!ReferenceEquals(itemHull.GetValue(item), room) || removed.GetValue(item) is true ||
                itemInventory.GetValue(item) is not null) { continue; }

            Vector3 anchor = SurfaceAnchor(item, currentFrame) ?? TargetAnchor(item, 0f, currentFrame);

            float distance = Vector3.Distance(currentFrame.PlayerPosition, anchor);
            if (distance >= RepairRange || ReflectionCompat.Invoke(itemInteractable, item, player) is not true ||
                !((IEnumerable)repairables.GetValue(item)!).Cast<object>().Any(component => needsRepair.GetValue(component) is true))
            {
                continue;
            }

            float health = (float)condition.GetValue(item)! / (float)maxCondition.GetValue(item)!;
            float alpha = Math.Clamp((RepairRange - distance) / 0.75f, 0f, 1f);
            DrawMarker(batch, anchor, sprite, Color.Lerp(red, orange * 0.5f, health) * alpha, null, alpha, currentFrame);
        }
    }

    private static bool DrawMissionOrUseVanilla(object mission, SpriteBatch batch, object player)
    {
        var markers = active!;
        bool show = markers.displayMissionIcons.GetValue(mission) is true;
        if (!show || !markers.missionMarkersEnabled || markers.frame is not { } currentFrame) { return show; }

        try
        {
            object prefab = markers.missionPrefab.GetValue(mission)!;
            if (markers.missionIcon.GetValue(prefab) is not { } sprite) { return false; }
            var color = (Color)markers.missionColor.GetValue(prefab)!;
            float range = (float)markers.missionRange.GetValue(prefab)! / markers.displayUnitsPerMetre;
            foreach (object target in (IEnumerable)markers.missionTargets.GetValue(mission)!)
            {
                markers.DrawMissionTarget(batch, target, player, sprite, color, range, 0.3f, currentFrame);
            }
            return false;
        }
        catch (Exception error)
        {
            markers.DisableMissionMarkers(error);
            return show;
        }
    }

    private static TStyle? DrawInspectItemOrUseVanilla<TStyle>(object item, SpriteBatch batch, object player)
        where TStyle : class
    {
        var markers = active!;
        var style = (TStyle?)markers.itemIconStyle.GetValue(item);
        if (style is null || !markers.missionMarkersEnabled || markers.frame is not { } currentFrame ||
            !Equals(markers.itemInteraction.GetValue(item), markers.examine))
        {
            return style;
        }

        try
        {
            if (markers.getSprite.Invoke(style, null) is { } sprite)
            {
                var color = (Color)markers.styleColor.GetValue(style)!;
                float lift = Convert.ToSingle(markers.itemHeight.GetValue(item)) / markers.displayUnitsPerMetre * 0.65f;
                markers.DrawMissionTarget(batch, item, player, sprite, color, InspectRange, lift, currentFrame);
            }
            return null;
        }
        catch (Exception error)
        {
            markers.DisableMissionMarkers(error);
            return style;
        }
    }

    private void DisableMissionMarkers(Exception error)
    {
        missionMarkersEnabled = false;
        TestLog.Write($"3D mission markers unavailable. {error}");
    }

    private void DrawMissionTarget(SpriteBatch batch, object target, object player, object sprite, Color color,
        float range, float lift, Frame currentFrame)
    {
        if (range <= MinimumHideDistance || removed.GetValue(target) is true ||
            !ReferenceEquals(submarine.GetValue(target), submarine.GetValue(player))) { return; }

        float distance = Distance(target, player, currentFrame);
        float alpha = TargetAlpha(distance, range);
        if (alpha > 0f) { DrawMarker(batch, target, sprite, color * alpha, lift, distance, alpha, currentFrame); }
    }

    private static float TargetAlpha(float distance, float range) =>
        Math.Clamp((distance - MinimumHideDistance) * 2f, 0f, 1f) *
        Math.Clamp((range - distance) / (range * 0.5f), 0f, 1f);

    private float Distance(object target, object player, Frame currentFrame)
    {
        Vector2 separation = ((Vector2)worldPosition.GetValue(target)! - (Vector2)worldPosition.GetValue(player)!) / displayUnitsPerMetre;
        return new Vector3(separation, currentFrame.PlayerPosition.Z).Length();
    }

    private void Draw(object npc, object icon, bool inspect, Frame currentFrame)
    {
        if (controlled.GetValue(null) is not { } player || ReferenceEquals(player, npc) ||
            removed.GetValue(npc) is true || dead.GetValue(npc) is true || incapacitated.GetValue(npc) is true)
        {
            return;
        }

        float distance = Distance(npc, player, currentFrame);
        float hideDistance = ReferenceEquals(controlledHull.GetValue(player), controlledHull.GetValue(npc))
            ? SameRoomHideDistance : MinimumHideDistance;
        float alpha = inspect
            ? TargetAlpha(distance, InspectRange)
            : Math.Clamp((distance - hideDistance) * 2f, 0f, 1f);
        if (alpha <= 0f || getStyle.Invoke(null, [icon]) is not { } style || getSprite.Invoke(style, null) is not { } sprite ||
            spriteBatch.GetValue(null) is not SpriteBatch batch) { return; }

        DrawMarker(batch, npc, sprite, (Color)styleColor.GetValue(style)! * alpha, IconHeightAboveAnchor, distance, alpha, currentFrame);
    }

    private void DrawMarker(SpriteBatch batch, object target, object sprite, Color color, float lift,
        float distance, float alpha, Frame currentFrame) =>
        DrawMarker(batch, TargetAnchor(target, lift, currentFrame), sprite, color, distance, alpha, currentFrame);

    private Vector3 TargetAnchor(object target, float lift, Frame currentFrame)
    {
        Vector2 local = ((Vector2)drawPosition.GetValue(target)! - currentFrame.ShipDrawOrigin) / displayUnitsPerMetre;
        return new Vector3(local.X, local.Y + lift, 0f);
    }

    private void DrawMarker(SpriteBatch batch, Vector3 anchor, object sprite, Color color,
        float? distance, float alpha, Frame currentFrame, float scaleMultiplier = 1f, bool showDirection = false)
    {
        Vector2 direction = Vector2.Zero;
        Vector2? projected = Project(anchor, currentFrame);
        if (projected is null && showDirection)
        {
            projected = ProjectIndicatorEdge(anchor, currentFrame, out direction);
        }
        if (projected is not { } position || spriteTexture.GetValue(sprite) is not Texture2D texture) { return; }

        Rectangle source = (Rectangle)spriteRectangle.GetValue(sprite)!;
        float scale = Math.Min(64f / source.Width, 1f) * scaleMultiplier * (float)guiScale.GetValue(null)!;

        // The HUD batch has depth testing disabled, so the projected marker is visible through geometry.
        batch.Draw(texture, position, source, color, 0f,
            new Vector2(source.Width, source.Height) / 2f, scale, SpriteEffects.None, 0f);

        if (direction != Vector2.Zero && indicatorArrow.GetValue(null) is { } arrow &&
            spriteTexture.GetValue(arrow) is Texture2D arrowTexture)
        {
            Rectangle arrowSource = (Rectangle)spriteRectangle.GetValue(arrow)!;
            Vector2 arrowPosition = position + direction * source.Width * scale * 0.7f;
            float rotation = MathF.Atan2(direction.Y, direction.X) + MathHelper.PiOver2;
            batch.Draw(arrowTexture, arrowPosition, arrowSource, color, rotation,
                new Vector2(arrowSource.Width, arrowSource.Height) / 2f, 0.5f, SpriteEffects.None, 0f);
        }

        if (distance is not { } metres) { return; }
        string label = metres.ToString("0", CultureInfo.CurrentCulture) + " m";
        var labelSize = (Vector2)measure.Invoke(smallFont, [localize.Invoke(null, [label]), false])!;
        var labelPosition = new Vector2(MathF.Round(position.X - labelSize.X / 2f),
            MathF.Round(position.Y + source.Height * scale / 2f + 3f));
        drawText.Invoke(null, [batch, labelPosition, label, Color.White * alpha,
            Color.Black * (0.75f * alpha), 2, smallFont, preserveCase]);
    }

    private static Vector2 ProjectIndicatorEdge(Vector3 anchor, Frame currentFrame, out Vector2 direction)
    {
        Rectangle area = currentFrame.Area;
        Vector4 clip = Vector4.Transform(new Vector4(anchor, 1f), currentFrame.ViewProjection);
        // Keep the camera-space direction for targets behind the player, where dividing by W would flip it.
        direction = new Vector2(clip.X * area.Width, -clip.Y * area.Height);
        direction = direction.LengthSquared() > 0.0001f ? Vector2.Normalize(direction) : Vector2.UnitY;
        Vector2 inset = new(area.Width * 0.4f, area.Height * 0.4f);
        float edgeScale = 1f / Math.Max(MathF.Abs(direction.X) / inset.X, MathF.Abs(direction.Y) / inset.Y);
        return area.Center.ToVector2() + direction * edgeScale;
    }
}
