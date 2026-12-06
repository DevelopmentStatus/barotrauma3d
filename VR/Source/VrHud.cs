using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.VR;

internal sealed partial class VrHud : IDisposable
{
    private static VrHud? pointer;
    private readonly Harmony harmony = new("barotrauma3d.vr.ui");
    private readonly GraphicsDevice graphics;
    private readonly SpriteBatch batch;
    private readonly BasicEffect effect;
    private readonly VertexPositionTexture[] quad = new VertexPositionTexture[4];
    private readonly VertexPositionColor[] line = new VertexPositionColor[2];
    private RenderTarget2D? inventory;
    private Panel? menu;
    private Rectangle menuPixels;
    private Matrix? ray;
    private Vector3 rayEndpoint;
    private bool down, previousDown, pendingDown;
    private Vector2 cursor = new(-2f);
    private int scroll;
    private bool criticalWasActive;
    internal Vector2? PanelPointer { get; private set; }
    internal bool NewCriticalAlert { get; private set; }

    internal VrHud(GraphicsDevice graphics)
    {
        this.graphics = graphics;
        batch = new SpriteBatch(graphics);
        effect = new BasicEffect(graphics);
    }

    internal void InstallInput()
    {
        Hook(AccessTools.PropertyGetter(typeof(PlayerInput), nameof(PlayerInput.MousePosition)), nameof(Position));
        Hook(AccessTools.PropertyGetter(typeof(PlayerInput), nameof(PlayerInput.LatestMousePosition)), nameof(Position));
        Hook(AccessTools.PropertyGetter(typeof(PlayerInput), nameof(PlayerInput.ScrollWheelSpeed)), nameof(Scroll));
        Hook(AccessTools.Method(typeof(PlayerInput), nameof(PlayerInput.PrimaryMouseButtonHeld)), nameof(Held));
        Hook(AccessTools.Method(typeof(PlayerInput), nameof(PlayerInput.PrimaryMouseButtonDown)), nameof(Pressed));
        Hook(AccessTools.Method(typeof(PlayerInput), nameof(PlayerInput.PrimaryMouseButtonReleased)), nameof(Released));
        Hook(AccessTools.Method(typeof(PlayerInput), nameof(PlayerInput.PrimaryMouseButtonClicked)), nameof(Clicked));
        Hook(AccessTools.Method(typeof(PlayerInput), nameof(PlayerInput.KeyDown), [typeof(InputType)]), nameof(InventoryModifier));
        Hook(AccessTools.Method(typeof(PlayerInput), nameof(PlayerInput.InventoryKeyHit), [typeof(int)]), nameof(HotbarKey));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(GameMain), "Update", [typeof(GameTime)]),
            prefix: new HarmonyMethod(typeof(VrHud), nameof(AdvanceInput)));

        void Hook(System.Reflection.MethodInfo method, string patch)
            => harmony.Patch(method, postfix: new HarmonyMethod(typeof(VrHud), patch));
    }

    internal bool Update(Character actor, Matrix head, Matrix? forearmPose, bool showMenu, Matrix? aim, bool trigger, float wheel,
        (string Label, Vector3 Position, bool Reachable)? prompt, Texture2D? stationFeed, Matrix? armAim,
        bool armTrigger, bool takeOne, bool takeHalf, bool browsing)
    {
        ray = aim;
        if (aim is { } pointerPose) { rayEndpoint = pointerPose.Translation + pointerPose.Forward * 1.5f; }
        if (prompt is { } target) { rayEndpoint = target.Position; }
        float vitality = actor.MaxVitality > 0f ? actor.Vitality / actor.MaxVitality : 0f;
        bool oxygenAlert = actor.NeedsOxygen && actor.Oxygen < 30f;
        bool pressureAlert = actor.InPressure && !actor.IsProtectedFromPressure;
        bool critical = pressureAlert || oxygenAlert || vitality < 0.25f;
        NewCriticalAlert = critical && !criticalWasActive;
        criticalWasActive = critical;
        if (NewCriticalAlert) { SoundPlayer.PlayUISound(GUISoundType.UIMessage); }
        if (!showMenu)
        {
            menu = null;
            return UpdateForearm(actor, head, forearmPose, armAim, armTrigger, takeOne, takeHalf, browsing);
        }
        armPanel = null;
        slotModifier = (false, false);
        int width = Math.Max(64, GameMain.GraphicsWidth), height = Math.Max(64, GameMain.GraphicsHeight);
        if (inventory is null || inventory.Width != width || inventory.Height != height)
        {
            inventory?.Dispose();
            inventory = new RenderTarget2D(graphics, width, height);
            menu = null;
        }
        bool treatment = CharacterHealth.OpenHealthWindow is { } health && Treatment(health) is { } treatmentFrame &&
            forearmPose is { } sleeve;
        menuPixels = inventory.Bounds;
        if (CharacterHealth.OpenHealthWindow is { } openHealth)
        {
            if (!treatment || forearmPose is not { } arm || Treatment(openHealth) is not { } window)
            {
                ClosePanel();
                return true;
            }
            menuPixels = Rectangle.Intersect(window.Rect, inventory.Bounds);
            if (menuPixels.Width <= 0 || menuPixels.Height <= 0) { ClosePanel(); return true; }
            Vector3 normal = -arm.Up;
            Vector3 side = arm.Forward;
            if (Vector3.Dot(Vector3.Cross(normal, side), head.Up) < 0f) { side = -side; }
            const float treatmentWidth = 0.46f;
            menu = new Panel(arm.Translation + normal * 0.08f, side, Vector3.Cross(normal, side),
                treatmentWidth, treatmentWidth * menuPixels.Height / menuPixels.Width);
        }
        else if (menu is null)
        {
            Vector3 center = head.Translation + head.Forward * 1.15f - head.Up * 0.12f;
            menu = Face(center, head.Translation, Vector3.Up, 1.16f, 1.16f * height / width);
        }
        Pointer(aim, menu.Value, menuPixels, trigger, wheel);
        Capture(inventory, treatment ? Color.Transparent : new Color(14, 23, 34), () =>
        {
            if (stationFeed is not null) { batch.Draw(stationFeed, new Rectangle(0, 0, width, height), Color.White); }
            if (GameMain.GameScreen?.Cam is { } camera)
            {
                actor.DrawHUD(batch, camera);
                GUI.Draw(camera, batch);
            }
            else { actor.Inventory?.DrawOwn(batch); }
        });
        return true;
    }

    private bool Pointer(Matrix? aim, Panel panel, Rectangle pixels, bool trigger, float wheel)
    {
        bool hit = false;
        PanelPointer = null;
        if (aim is { } pose)
        {
            Vector3 normal = Vector3.Cross(panel.Right, panel.Up);
            float denominator = Vector3.Dot(normal, pose.Forward);
            if (MathF.Abs(denominator) > 0.001f)
            {
                float distance = Vector3.Dot(panel.Center - pose.Translation, normal) / denominator;
                Vector3 endpoint = pose.Translation + pose.Forward * distance;
                Vector3 offset = endpoint - panel.Center;
                float u = Vector3.Dot(offset, panel.Right) / panel.Width + 0.5f;
                float v = 0.5f - Vector3.Dot(offset, panel.Up) / panel.Height;
                if (distance > 0f && u is >= 0f and <= 1f && v is >= 0f and <= 1f)
                {
                    hit = true;
                    PanelPointer = new Vector2(u, v);
                    cursor = new Vector2(pixels.X + MathF.Min(u * pixels.Width, pixels.Width - 1),
                        pixels.Y + MathF.Min(v * pixels.Height, pixels.Height - 1));
                    rayEndpoint = endpoint;
                }
            }
        }
        if (!hit && !down && !pendingDown) { cursor = new Vector2(-2f); }
        pendingDown = trigger && aim.HasValue && (hit || down || pendingDown);
        scroll = hit && MathF.Abs(wheel) > 0.25f ? (int)(wheel * 48f) : 0;
        pointer = this;
        return hit;
    }

    private void Capture(RenderTarget2D target, Color background, Action draw)
    {
        RenderTargetBinding[] targets = graphics.GetRenderTargets();
        Viewport viewport = graphics.Viewport;
        Rectangle scissor = graphics.ScissorRectangle;
        BlendState blend = graphics.BlendState;
        DepthStencilState depth = graphics.DepthStencilState;
        RasterizerState rasterizer = graphics.RasterizerState;
        SamplerState sampler = graphics.SamplerStates[0];
        graphics.SetRenderTarget(target);
        graphics.ScissorRectangle = target.Bounds;
        try
        {
            graphics.Clear(background);
            batch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, GUI.SamplerState);
            try { draw(); }
            finally { batch.End(); }
        }
        finally
        {
            graphics.SetRenderTargets(targets);
            graphics.Viewport = viewport;
            graphics.ScissorRectangle = scissor;
            graphics.BlendState = blend;
            graphics.DepthStencilState = depth;
            graphics.RasterizerState = rasterizer;
            graphics.SamplerStates[0] = sampler;
        }
    }

    internal void Draw(GraphicsDevice device, Matrix view, Matrix projection)
    {
        if (!ReferenceEquals(device, graphics)) { return; }
        graphics.BlendState = BlendState.NonPremultiplied;
        graphics.DepthStencilState = DepthStencilState.DepthRead;
        graphics.RasterizerState = RasterizerState.CullNone;
        graphics.SamplerStates[0] = SamplerState.LinearClamp;
        effect.View = view;
        effect.Projection = projection;
        if (menu is { } panel && inventory is not null) { DrawPanel(panel, inventory, menuPixels); }
        if (armPanel is { } arm && armImage is not null) { DrawPanel(arm, armImage, armPixels); }
        if (ray is { } controller)
        {
            line[0] = new VertexPositionColor(controller.Translation, Color.LightCyan);
            line[1] = new VertexPositionColor(rayEndpoint, Color.Cyan);
            effect.TextureEnabled = false;
            effect.VertexColorEnabled = true;
            effect.CurrentTechnique.Passes[0].Apply();
            graphics.DrawUserPrimitives(PrimitiveType.LineList, line, 0, 1);
        }
    }

    private void DrawPanel(Panel panel, Texture2D image, Rectangle? source = null)
    {
        Vector3 x = panel.Right * (panel.Width * 0.5f), y = panel.Up * (panel.Height * 0.5f);
        Rectangle pixels = source ?? image.Bounds;
        Vector2 from = new(pixels.Left / (float)image.Width, pixels.Top / (float)image.Height);
        Vector2 to = new(pixels.Right / (float)image.Width, pixels.Bottom / (float)image.Height);
        quad[0] = new VertexPositionTexture(panel.Center - x + y, from);
        quad[1] = new VertexPositionTexture(panel.Center + x + y, new Vector2(to.X, from.Y));
        quad[2] = new VertexPositionTexture(panel.Center - x - y, new Vector2(from.X, to.Y));
        quad[3] = new VertexPositionTexture(panel.Center + x - y, to);
        effect.Texture = image;
        effect.TextureEnabled = true;
        effect.VertexColorEnabled = false;
        effect.CurrentTechnique.Passes[0].Apply();
        graphics.DrawUserPrimitives(PrimitiveType.TriangleStrip, quad, 0, 2);
    }

    internal void Close()
    {
        ClosePanel();
        ray = null;
        armPanel = null;
        hotbarIndex = pendingHotbar = activeHotbar = -1;
        criticalWasActive = NewCriticalAlert = false;
    }

    private void ClosePanel()
    {
        if (ReferenceEquals(pointer, this))
        {
            pointer = null;
            if (down || pendingDown)
            {
                Inventory.DraggingItems.Clear();
                Inventory.DraggingSlot = null;
                Inventory.DraggingInventory = null;
            }
        }
        menu = null;
        slotModifier = (false, false);
        PanelPointer = null;
        down = previousDown = pendingDown = false;
        cursor = new Vector2(-2f);
    }

    public void Dispose()
    {
        Close();
        Harmony.UnpatchID(harmony.Id);
        inventory?.Dispose();
        armImage?.Dispose();
        effect.Dispose();
        batch.Dispose();
    }

    private static Panel Face(Vector3 center, Vector3 viewer, Vector3 up, float width, float height)
    {
        Vector3 facing = Vector3.Normalize(viewer - center);
        Vector3 right = Vector3.Cross(up, facing);
        if (right.LengthSquared() < 0.001f) { right = Vector3.Cross(Vector3.UnitZ, facing); }
        right = Vector3.Normalize(right);
        return new Panel(center, right, Vector3.Cross(facing, right), width, height);
    }

    private static void AdvanceInput()
    {
        if (pointer is not { } hud) { return; }
        hud.previousDown = hud.down;
        hud.down = hud.pendingDown;
        hud.activeHotbar = hud.pendingHotbar;
        hud.pendingHotbar = -1;
    }

    private static void Position(ref Vector2 __result) { if (pointer is { } hud) { __result = hud.cursor; } }
    private static void Scroll(ref int __result) { if (pointer is { } hud) { __result = hud.scroll; } }
    private static void Held(ref bool __result) { if (pointer is { } hud) { __result = hud.down; } }
    private static void Pressed(ref bool __result) { if (pointer is { } hud) { __result = hud.down && !hud.previousDown; } }
    private static void Released(ref bool __result) { if (pointer is { } hud) { __result = !hud.down; } }
    private static void Clicked(ref bool __result) { if (pointer is { } hud) { __result = !hud.down && hud.previousDown; } }

    private readonly record struct Panel(Vector3 Center, Vector3 Right, Vector3 Up, float Width, float Height);
}
