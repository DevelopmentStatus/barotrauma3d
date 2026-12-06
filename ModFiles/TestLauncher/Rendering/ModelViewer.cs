using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace Barotrauma3D.Rendering;

/// <summary>
/// <c>:3d viewer</c>: a full-screen turntable for any GLB the mod can load (characters, creatures with their levels of
/// detail, outfits, items, props) and for every game item as the 3D view draws it (its fitted GLB, else the extruded
/// sprite fallback). Models are shown in bind pose, standing on a grid at a three-quarter angle. Right-drag orbits,
/// middle-drag pans, the wheel zooms. The round is paused while it is open.
/// </summary>
internal sealed partial class ModelViewer : IDisposable
{
    private enum Lighting { Unlit, Studio, Game }

    /// <summary>Read by the patches: while open the game screen does not update and Escape does not reach the game.</summary>
    internal static bool IsOpen { get; private set; }
    private static long escapeHiddenUntil;

    private readonly Assembly game;
    private readonly float displayUnitsPerMetre;
    private List<Entry>? catalog;
    private Shown? shown;
    private Entry? selected;
    private string? pendingRequest;
    private string? loadError;
    private ItemModels? itemModels;

    private Lighting lighting = Lighting.Studio;
    /// <summary>A pinned level of detail, or null for the game's own choice by projected size.</summary>
    private int? forcedLod;
    private bool spin, wireframe, showBounds;
    private float spinAngle;
    /// <summary>Index into <see cref="Shown.Pieces"/>, or -1 for the whole file.</summary>
    private int piece = -1;

    private float yaw, pitch, distance;
    private Vector3 pan;
    private int heldLevel;
    private float lastPixels;
    private int lastLevelIndex;

    private GraphicsDevice? device;
    private RenderTarget2D? target;
    private BasicEffect? basic, lines;
    private AlphaTestEffect? alphaTest;
    private ItemLightEffect? lampEffect;
    private string? lampFailure;
    private SpriteBatch? batch;
    private Texture2D? white;
    private VertexPositionColor[] grid = [];
    private float gridSpacing;
    private bool? mouseWasVisible;
    private long lastFrame;

    private const float FieldOfView = 35f * MathF.PI / 180f;
    private static readonly Color Background = new(68, 70, 75);
    private static readonly Vector3 GameAmbient = new(0.2f, 0.22f, 0.26f);

    /// <summary>Alpha blending for premultiplied images (this MonoGame build has no BlendState.AlphaBlend).</summary>
    internal static readonly BlendState PremultipliedBlend = new()
    {
        Name = "Barotrauma3D.ViewerPremultiplied",
        ColorSourceBlend = Blend.One, AlphaSourceBlend = Blend.One,
        ColorDestinationBlend = Blend.InverseSourceAlpha, AlphaDestinationBlend = Blend.InverseSourceAlpha,
    };
    private static readonly BlendState NoColour = new() { Name = "Barotrauma3D.ViewerDepthOnly", ColorWriteChannels = ColorWriteChannels.None };
    private static readonly DepthStencilState DepthEqual = new()
    {
        Name = "Barotrauma3D.ViewerDepthEqual", DepthBufferEnable = true, DepthBufferWriteEnable = false,
        DepthBufferFunction = CompareFunction.LessEqual,
    };
    private static readonly RasterizerState Solid = new() { Name = "Barotrauma3D.ViewerSolid", CullMode = CullMode.None };
    private static readonly RasterizerState SolidBiased = new()
    {
        Name = "Barotrauma3D.ViewerSolidBiased", CullMode = CullMode.None, DepthBias = -0.00002f, SlopeScaleDepthBias = -1f,
    };
    private static readonly RasterizerState Wire = new()
    {
        Name = "Barotrauma3D.ViewerWire", CullMode = CullMode.None, FillMode = FillMode.WireFrame, DepthBias = -0.00004f,
    };

    internal ModelViewer(Assembly game, float displayUnitsPerMetre)
    {
        this.game = game;
        this.displayUnitsPerMetre = displayUnitsPerMetre;
    }

    internal static void Install(Assembly game, Harmony harmony, Type gameScreen)
    {
        MethodInfo update = AccessTools.DeclaredMethod(gameScreen, "Update", [typeof(double)])
            ?? throw new MissingMethodException(gameScreen.FullName, "Update(double)");
        harmony.Patch(update, prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(ModelViewer), nameof(HoldWorld))));
        Type input = game.GetType("Barotrauma.PlayerInput", throwOnError: true)!;
        MethodInfo keyHit = AccessTools.DeclaredMethod(input, "KeyHit", [typeof(Keys)])
            ?? throw new MissingMethodException(input.FullName, "KeyHit(Keys)");
        harmony.Patch(keyHit, postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(ModelViewer), nameof(HideEscape))));
    }

    private static bool HoldWorld() => !IsOpen;

    private static void HideEscape(Keys __0, ref bool __result)
    {
        if (__0 == Keys.Escape && (IsOpen || Environment.TickCount64 < escapeHiddenUntil)) { __result = false; }
    }

    internal void Open()
    {
        if (IsOpen) { return; }
        IsOpen = true;
        lastFrame = 0;
        previousMouse = Mouse.GetState();
        previousKeys = Keyboard.GetState();
        TestLog.Write("Model viewer opened; the round is paused until it closes.");
    }

    internal void Close()
    {
        if (!IsOpen) { return; }
        IsOpen = false;
        searchFocused = false;
        // The Escape that closed the viewer must not open the pause menu on the next update.
        escapeHiddenUntil = Environment.TickCount64 + 400;
        RestoreMouse();
        TestLog.Write("Model viewer closed.");
    }

    private Game? gameInstance;

    private void RestoreMouse()
    {
        if (mouseWasVisible is { } visible && gameInstance is { } instance) { instance.IsMouseVisible = visible; }
        mouseWasVisible = null;
    }

    internal string Command(string[] words)
    {
        switch (words)
        {
            case []:
                Open();
                return Describe();
            case ["close" or "off"]:
                Close();
                return "Model viewer closed.";
            case ["status"]:
                return Describe();
            case ["lighting", var mode] when Enum.TryParse(mode, ignoreCase: true, out Lighting value):
                lighting = value;
                return Describe();
            case ["lod", "auto"]:
                forcedLod = null;
                return Describe();
            case ["lod", var text] when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n is >= 0 and <= 3:
                forcedLod = n;
                return Describe();
            case ["spin", "on" or "off"]:
                spin = words[1] == "on";
                return Describe();
            case ["wireframe", "on" or "off"]:
                wireframe = words[1] == "on";
                return Describe();
            case ["bounds", "on" or "off"]:
                showBounds = words[1] == "on";
                return Describe();
            case ["piece", "all"]:
                SetPiece(-1);
                return Describe();
            case ["piece", var text] when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n):
                SetPiece(n - 1);
                return Describe();
            case ["view", var yawText, var pitchText, .. var rest] when Number(yawText, out float y) && Number(pitchText, out float p):
                yaw = MathHelper.ToRadians(y);
                pitch = MathHelper.ToRadians(Math.Clamp(p, -80f, 89f));
                if (rest is [var zoomText] && Number(zoomText, out float zoom) && zoom > 0f) { distance = FitDistance() / zoom; }
                return Describe();
            case ["search", .. var text]:
                Open();
                search = string.Join(' ', text).ToLowerInvariant();
                listScroll = 0f;
                return $"Search \"{search}\": {Filtered().Count()} matches.";
            case ["list", .. var filter]:
                {
                    string needle = string.Join(' ', filter).ToLowerInvariant();
                    var matches = Catalog().Where(e => e.Search.Contains(needle, StringComparison.Ordinal)).ToList();
                    foreach (Entry e in matches) { TestLog.Write($"viewer entry: {e.Category} | {e.Label} | {e.Path ?? "game item"}"); }
                    return $"{matches.Count} entries (written to the test log): {string.Join(", ", matches.Take(20).Select(e => e.Label))}{(matches.Count > 20 ? ", ..." : "")}";
                }
            case ["item", var id]:
                Open();
                pendingRequest = "\u0001" + id;
                return $"Showing game item {id} on the next frame.";
            case ["show", .. var name] when name.Length > 0:
                Open();
                pendingRequest = string.Join(' ', name);
                return $"Showing {pendingRequest} on the next frame.";
            default:
                Open();
                pendingRequest = string.Join(' ', words);
                return $"Showing {pendingRequest} on the next frame. Other viewer commands: close, status, lighting unlit|studio|game, lod auto|0-3, spin on|off, wireframe on|off, bounds on|off, piece all|<n>, view <yaw> <pitch> [zoom], search <text>, list [text], item <id>, show <name>.";
        }

        static bool Number(string text, out float value) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
    }

    private string Describe()
    {
        if (!IsOpen) { return "Model viewer closed. Use :3d viewer [name] to open it."; }
        string model;
        if (shown is null) { model = loadError is not null ? $"Last load failed: {loadError}" : "No model selected; pick one from the list."; }
        else
        {
            Level level = CurrentLevel();
            string part = piece < 0 ? "whole file" : $"piece {piece + 1}/{shown.Pieces.Length} {shown.Pieces[piece]}";
            model = I($"{shown.Entry.Category} / {shown.Entry.Label}: LOD{level.Number} of {string.Join("/", shown.Levels.Select(l => l.Number))} ") +
                I($"({level.Triangles} triangles), {part}, projected radius {lastPixels:F0} px. Source: {shown.Source}.");
        }
        string lamps = lampFailure is null ? "" : $" (game lights unavailable: {lampFailure})";
        string lod = forcedLod is { } f ? f.ToString(CultureInfo.InvariantCulture) : "auto";
        string lodOff = CharacterModels.LodEnabled ? "" : " (creature LOD is off: :3d lod on)";
        return $"Model viewer open. {model} Lighting {lighting}{lamps}, LOD {lod}{lodOff}, spin {(spin ? "on" : "off")}, " +
            $"wireframe {(wireframe ? "on" : "off")}, bounds {(showBounds ? "on" : "off")}, " +
            I($"view {MathHelper.ToDegrees(yaw):F0}/{MathHelper.ToDegrees(pitch):F0} at {distance:F2} m. {Catalog().Count} entries listed.");
    }

    private static string I(FormattableString text) => FormattableString.Invariant(text);

    private List<Entry> Catalog() => catalog ??= BuildCatalog();

    private Entry? Find(string request)
    {
        List<Entry> all = Catalog();
        if (request.StartsWith('\u0001'))
        {
            string id = request[1..];
            return all.FirstOrDefault(e => e.Prefab is not null && BareLabel(e).Equals(id, StringComparison.OrdinalIgnoreCase));
        }
        return all.FirstOrDefault(e => BareLabel(e).Equals(request, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(e => e.Path is not null && Path.GetFileNameWithoutExtension(e.Path).Equals(request, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(e => e.Search.Contains(request.ToLowerInvariant(), StringComparison.Ordinal));
    }

    private static string BareLabel(Entry entry) => entry.Prefab is null ? entry.Label : entry.Label.Split(' ')[0];

    private void Select(Entry entry)
    {
        selected = entry;
        if (device is null) { pendingRequest = null; return; }
        shown?.Dispose();
        shown = null;
        loadError = null;
        try
        {
            shown = Load(device, entry);
            TestLog.Write($"Model viewer: {entry.Category} / {entry.Label}: {string.Join(", ", shown.Levels.Select(l => $"LOD{l.Number} {l.Triangles}"))} triangles from {shown.Source}.");
        }
        catch (Exception error)
        {
            loadError = error.GetBaseException().Message;
            TestLog.Write($"Model viewer could not load {entry.Label}. {error}");
        }
        piece = -1;
        heldLevel = 0;
        ResetView();
    }

    private void SetPiece(int index)
    {
        if (shown is null || shown.Pieces.Length == 0) { piece = -1; return; }
        piece = index < 0 ? -1 : Math.Clamp(index, 0, shown.Pieces.Length - 1);
        ResetView();
    }

    private BoundingBox Bounds() => shown is null ? new BoundingBox(-Vector3.One * 0.5f, Vector3.One * 0.5f)
        : shown.Bounds[piece >= 0 && piece < shown.Bounds.Length - 1 ? piece : shown.Bounds.Length - 1];

    private float Radius()
    {
        BoundingBox box = Bounds();
        return MathF.Max((box.Max - box.Min).Length() * 0.5f, 0.01f);
    }

    private float FitDistance() => Radius() / MathF.Sin(FieldOfView * 0.5f) * 1.1f;

    private void ResetView()
    {
        yaw = MathHelper.ToRadians(45f);
        pitch = MathHelper.ToRadians(22f);
        distance = FitDistance();
        pan = Vector3.Zero;
        spinAngle = 0f;
        BuildGrid();
    }

    /// <summary>The model stands on the grid: its bounds centred on the origin in X and Z, its lowest point at Y = 0.</summary>
    private Matrix World()
    {
        BoundingBox box = Bounds();
        Vector3 centre = (box.Min + box.Max) * 0.5f;
        return Matrix.CreateTranslation(-centre.X, -box.Min.Y, -centre.Z) * Matrix.CreateRotationY(spinAngle);
    }

    private Vector3 Focus()
    {
        BoundingBox box = Bounds();
        return new Vector3(0f, (box.Max.Y - box.Min.Y) * 0.5f, 0f) + pan;
    }

    private Vector3 Eye() => Focus() + distance * new Vector3(MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Sin(pitch), MathF.Cos(pitch) * MathF.Cos(yaw));

    private Level CurrentLevel() => shown!.Levels[Math.Clamp(lastLevelIndex, 0, shown.Levels.Count - 1)];

    /// <summary>The level the game would draw at this size on screen (CharacterModels.LevelFor), or the pinned one.</summary>
    private int LevelIndex(Matrix view, Matrix projection, int viewportHeight)
    {
        if (shown is null) { return 0; }
        BoundingBox box = Bounds();
        float depth = MathF.Max(-Vector3.Transform(new Vector3(0f, (box.Max.Y - box.Min.Y) * 0.5f, 0f), view).Z, 0.05f);
        lastPixels = Radius() * projection.M22 * viewportHeight * 0.5f / depth;
        if (forcedLod is { } forced)
        {
            int pinned = shown.Levels.FindIndex(l => l.Number == forced);
            return pinned >= 0 ? pinned : 0;
        }
        if (!CharacterModels.LodEnabled || shown.Levels.Count < 2) { return 0; }
        float[] thresholds = CharacterModels.LodPixels;
        int level = 0;
        while (level < thresholds.Length && lastPixels < thresholds[level]) { level++; }
        if (level < heldLevel)
        {
            int held = heldLevel;
            while (held > level && lastPixels >= thresholds[held - 1] * CharacterModels.LodHysteresis) { held--; }
            level = held;
        }
        heldLevel = level;
        return Math.Max(shown.Levels.FindLastIndex(l => l.Number <= level), 0);
    }

    /// <summary>Draws the viewer over the finished game frame (GameMain.Draw postfix).</summary>
    internal void Draw(Game instance)
    {
        GraphicsDevice graphics = instance.GraphicsDevice;
        if (graphics.GetRenderTargets().Length != 0) { return; }
        gameInstance = instance;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        float delta = lastFrame == 0 ? 0f : (float)Math.Min(System.Diagnostics.Stopwatch.GetElapsedTime(lastFrame, now).TotalSeconds, 0.1);
        lastFrame = now;

        EnsureResources(graphics);
        if (mouseWasVisible is null)
        {
            mouseWasVisible = instance.IsMouseVisible;
        }
        instance.IsMouseVisible = true;
        if (pendingRequest is { } request)
        {
            pendingRequest = null;
            if (Find(request) is { } entry) { Select(entry); RevealSelection(); }
            else { loadError = $"Nothing in the list matches \"{request.TrimStart('\u0001')}\"."; }
        }
        else if (selected is not null && shown is null && loadError is null) { Select(selected); }
        if (distance <= 0f) { ResetView(); }

        Viewport screen = graphics.Viewport;
        Layout(screen.Width, screen.Height);
        if (instance.IsActive) { HandleInput(delta, screen); }
        if (!IsOpen) { return; }
        if (spin) { spinAngle = (spinAngle + delta * 0.6f) % MathF.Tau; }

        Render3D(graphics);
        graphics.SetRenderTarget(null);
        graphics.Viewport = screen;
        DrawOverlay(graphics, screen);
    }

    private void EnsureResources(GraphicsDevice graphics)
    {
        if (!ReferenceEquals(device, graphics))
        {
            ReleaseResources();
            device = graphics;
        }
        Viewport viewport = graphics.Viewport;
        if (target is null || target.Width != viewport.Width || target.Height != viewport.Height)
        {
            target?.Dispose();
            target = new RenderTarget2D(graphics, viewport.Width, viewport.Height, false, SurfaceFormat.Color,
                DepthFormat.Depth24, 4, RenderTargetUsage.DiscardContents);
        }
        basic ??= new BasicEffect(graphics);
        lines ??= new BasicEffect(graphics) { VertexColorEnabled = true, LightingEnabled = false, TextureEnabled = false };
        alphaTest ??= new AlphaTestEffect(graphics) { AlphaFunction = CompareFunction.Greater, ReferenceAlpha = 96 };
        batch ??= new SpriteBatch(graphics);
        if (white is null)
        {
            white = new Texture2D(graphics, 1, 1);
            white.SetData([Color.White]);
        }
        if (lampEffect is null && lampFailure is null)
        {
            try { lampEffect = new ItemLightEffect(graphics); }
            catch (Exception error)
            {
                lampFailure = error.GetBaseException().Message;
                TestLog.Write($"Model viewer: game lights unavailable. {error}");
            }
        }
        InitText();
    }

    private void Render3D(GraphicsDevice graphics)
    {
        graphics.SetRenderTarget(target);
        graphics.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Background, 1f, 0);
        Viewport view3d = graphics.Viewport;
        float radius = Radius();
        Vector3 eye = Eye();
        Matrix view = Matrix.CreateLookAt(eye, Focus(), Vector3.Up);
        float near = Math.Clamp(distance * 0.01f, 0.002f, radius * 0.5f);
        Matrix projection = Matrix.CreatePerspectiveFieldOfView(FieldOfView, view3d.AspectRatio, near, distance + radius * 4f + gridSpacing * 60f);

        DrawGrid(graphics, view, projection);
        if (shown is not null)
        {
            lastLevelIndex = LevelIndex(view, projection, view3d.Height);
            Matrix world = World();
            List<Part> parts = CurrentLevel().Parts.Where(p => piece < 0 || p.Piece == piece).ToList();
            DrawParts(graphics, parts, world, view, projection, eye);
            if (wireframe) { DrawWireframe(graphics, parts, world, view, projection); }
            if (showBounds) { DrawBounds(graphics, world, view, projection); }
        }
        if (lighting == Lighting.Game) { DrawLampMarkers(graphics, view, projection); }
    }

    private void DrawParts(GraphicsDevice graphics, List<Part> parts, Matrix world, Matrix view, Matrix projection, Vector3 eye)
    {
        BasicEffect effect = basic!;
        effect.World = world;
        effect.View = view;
        effect.Projection = projection;
        ConfigureLights(effect);
        graphics.RasterizerState = Solid;

        // Opaque, then cut-outs (alpha-tested depth, then shaded where that depth holds), then see-through parts.
        foreach (Part part in parts.Where(p => !p.Blend && !(p.Cutout && p.Texture is not null)))
        {
            graphics.BlendState = BlendState.Opaque;
            graphics.DepthStencilState = DepthStencilState.Default;
            DrawShaded(graphics, effect, part);
        }
        foreach (Part part in parts.Where(p => !p.Blend && p.Cutout && p.Texture is not null))
        {
            AlphaTestEffect test = alphaTest!;
            test.World = world;
            test.View = view;
            test.Projection = projection;
            test.Texture = part.Texture;
            test.DiffuseColor = Vector3.One;
            test.Alpha = part.Colour.W;
            graphics.BlendState = NoColour;
            graphics.DepthStencilState = DepthStencilState.Default;
            graphics.RasterizerState = Solid;
            test.CurrentTechnique.Passes[0].Apply();
            graphics.SamplerStates[0] = SamplerState.LinearWrap;
            graphics.SetVertexBuffer(part.Vertices);
            graphics.DrawPrimitives(PrimitiveType.TriangleList, 0, part.Triangles);

            graphics.BlendState = part.Premultiplied ? PremultipliedBlend : BlendState.NonPremultiplied;
            graphics.DepthStencilState = DepthEqual;
            graphics.RasterizerState = SolidBiased;
            DrawShaded(graphics, effect, part);
            graphics.RasterizerState = Solid;
        }
        if (lighting == Lighting.Game) { DrawLamps(graphics, parts.Where(p => !p.Blend && !p.Emissive), world, view, projection, eye); }
        foreach (Part part in parts.Where(p => p.Blend))
        {
            graphics.BlendState = part.Premultiplied ? PremultipliedBlend : BlendState.NonPremultiplied;
            graphics.DepthStencilState = DepthStencilState.DepthRead;
            graphics.RasterizerState = Solid;
            DrawShaded(graphics, effect, part);
        }
    }

    private void DrawShaded(GraphicsDevice graphics, BasicEffect effect, Part part)
    {
        effect.TextureEnabled = part.Texture is not null;
        effect.Texture = part.Texture;
        Vector3 colour = new(part.Colour.X, part.Colour.Y, part.Colour.Z);
        effect.Alpha = part.Colour.W;
        switch (lighting)
        {
            case Lighting.Unlit:
                effect.DiffuseColor = colour;
                effect.EmissiveColor = Vector3.Zero;
                break;
            case Lighting.Studio:
                effect.DiffuseColor = colour;
                effect.EmissiveColor = part.Emissive ? colour * 0.85f : Vector3.Zero;
                break;
            case Lighting.Game:
                // The base the lamps add to: the dim ambient a room has with its lights out; emissive parts stay full.
                effect.DiffuseColor = part.Emissive ? colour : colour * GameAmbient;
                effect.EmissiveColor = Vector3.Zero;
                break;
        }
        effect.CurrentTechnique.Passes[0].Apply();
        graphics.SamplerStates[0] = SamplerState.LinearWrap;
        graphics.SetVertexBuffer(part.Vertices);
        graphics.DrawPrimitives(PrimitiveType.TriangleList, 0, part.Triangles);
    }

    private void ConfigureLights(BasicEffect effect)
    {
        effect.LightingEnabled = lighting == Lighting.Studio;
        if (lighting != Lighting.Studio) { return; }
        // Fixed in the world (not on the camera): key from the front left and above, a cool fill from the right, a rim behind.
        effect.PreferPerPixelLighting = true;
        effect.AmbientLightColor = new Vector3(0.24f, 0.25f, 0.28f);
        effect.SpecularColor = new Vector3(0.08f);
        effect.SpecularPower = 24f;
        SetLight(effect.DirectionalLight0, new Vector3(0.1f, 1.1f, 1f), new Vector3(0.85f, 0.82f, 0.77f));
        SetLight(effect.DirectionalLight1, new Vector3(1f, 0.25f, 0.1f), new Vector3(0.3f, 0.34f, 0.4f));
        SetLight(effect.DirectionalLight2, new Vector3(-1f, 0.8f, -1f), new Vector3(0.42f, 0.44f, 0.48f));

        static void SetLight(DirectionalLight light, Vector3 from, Vector3 colour)
        {
            light.Enabled = true;
            light.Direction = -Vector3.Normalize(from);
            light.DiffuseColor = colour;
            light.SpecularColor = colour * 0.5f;
        }
    }

    /// <summary>Two point lamps placed around the model, in the world, as the 3D view's room lamps.</summary>
    private List<ItemLights.Light> Lamps()
    {
        BoundingBox box = Bounds();
        float r = Radius();
        float height = box.Max.Y - box.Min.Y;
        return
        [
            new ItemLights.Light(new Vector3(r * 0.9f, height + r * 0.6f, r * 1.1f), Vector3.Down, new Vector3(1.15f, 1.05f, 0.9f), r * 4.5f, false, "key lamp"),
            new ItemLights.Light(new Vector3(-r * 1.3f, height * 0.55f, -r * 0.7f), Vector3.Down, new Vector3(0.35f, 0.45f, 0.65f), r * 3.5f, false, "back lamp"),
        ];
    }

    private void DrawLamps(GraphicsDevice graphics, IEnumerable<Part> parts, Matrix world, Matrix view, Matrix projection, Vector3 eye)
    {
        if (lampEffect is not { } lamps) { return; }
        // The shader lights positions as they come in; give it the lamps in the model's own space instead of transforming every vertex.
        Matrix toModel = Matrix.Invert(world);
        var local = Lamps().Select(l => l with { Position = Vector3.Transform(l.Position, toModel) }).ToList();
        lamps.SetFrame(world * view, projection, Vector3.Transform(eye, toModel), local, (false, 0f, 0f));
        lamps.SetShadow(null, Vector4.Zero);
        lamps.SelectSurface(false);
        foreach (Part part in parts)
        {
            lamps.SetSurface(part.Texture ?? white!, new Vector3(part.Colour.X, part.Colour.Y, part.Colour.Z));
            graphics.BlendState = part.Cutout ? ItemLightEffect.AlphaAdditive : ItemLightEffect.Additive;
            graphics.DepthStencilState = DepthEqual;
            graphics.RasterizerState = SolidBiased;
            lamps.Effect.CurrentTechnique.Passes[0].Apply();
            graphics.SamplerStates[0] = SamplerState.LinearWrap;
            graphics.SetVertexBuffer(part.Vertices);
            graphics.DrawPrimitives(PrimitiveType.TriangleList, 0, part.Triangles);
        }
        graphics.RasterizerState = Solid;
    }

    private void DrawWireframe(GraphicsDevice graphics, List<Part> parts, Matrix world, Matrix view, Matrix projection)
    {
        BasicEffect effect = basic!;
        effect.World = world;
        effect.View = view;
        effect.Projection = projection;
        effect.LightingEnabled = false;
        effect.TextureEnabled = false;
        effect.DiffuseColor = new Vector3(0.05f, 0.06f, 0.08f);
        effect.EmissiveColor = Vector3.Zero;
        effect.Alpha = 0.55f;
        graphics.BlendState = PremultipliedBlend;
        graphics.DepthStencilState = DepthStencilState.DepthRead;
        graphics.RasterizerState = Wire;
        effect.CurrentTechnique.Passes[0].Apply();
        foreach (Part part in parts)
        {
            graphics.SetVertexBuffer(part.Vertices);
            graphics.DrawPrimitives(PrimitiveType.TriangleList, 0, part.Triangles);
        }
        graphics.RasterizerState = Solid;
    }

    /// <summary>Grid lines every <see cref="gridSpacing"/>, heavier every fifth, red X and blue Z axes, fading out with distance.</summary>
    private void BuildGrid()
    {
        BoundingBox box = Bounds();
        Vector3 size = box.Max - box.Min;
        float largest = MathF.Max(MathF.Max(size.X, size.Y), size.Z);
        gridSpacing = Nice(MathF.Max(largest / 6f, 0.001f));
        const int cells = 30;
        float extent = cells * gridSpacing;
        var minor = new Color(84, 87, 93);
        var major = new Color(104, 108, 116);
        var xAxis = new Color(178, 70, 70);
        var zAxis = new Color(70, 104, 182);
        var list = new List<VertexPositionColor>();
        for (int i = -cells; i <= cells; i++)
        {
            Color across = i == 0 ? xAxis : i % 5 == 0 ? major : minor;
            Color along = i == 0 ? zAxis : i % 5 == 0 ? major : minor;
            for (int j = -cells; j < cells; j++)
            {
                Segment(new Vector3(j * gridSpacing, 0f, i * gridSpacing), new Vector3((j + 1) * gridSpacing, 0f, i * gridSpacing), across);
                Segment(new Vector3(i * gridSpacing, 0f, j * gridSpacing), new Vector3(i * gridSpacing, 0f, (j + 1) * gridSpacing), along);
            }
        }
        grid = list.ToArray();

        void Segment(Vector3 a, Vector3 b, Color colour)
        {
            list.Add(new VertexPositionColor(a, Faded(a, colour)));
            list.Add(new VertexPositionColor(b, Faded(b, colour)));
        }
        Color Faded(Vector3 p, Color colour)
        {
            float d = new Vector2(p.X, p.Z).Length() / extent;
            float t = Math.Clamp((d - 0.3f) / 0.7f, 0f, 1f);
            float alpha = 1f - t * t * (3f - 2f * t);
            return new Color(colour.R, colour.G, colour.B, (byte)(alpha * 255f));
        }
    }

    private static float Nice(float value)
    {
        float power = MathF.Pow(10f, MathF.Floor(MathF.Log10(value)));
        float m = value / power;
        return (m < 1.5f ? 1f : m < 3.5f ? 2f : m < 7.5f ? 5f : 10f) * power;
    }

    private void DrawGrid(GraphicsDevice graphics, Matrix view, Matrix projection)
    {
        if (grid.Length == 0) { BuildGrid(); }
        BasicEffect effect = lines!;
        effect.World = Matrix.Identity;
        effect.View = view;
        effect.Projection = projection;
        effect.Alpha = 1f;
        graphics.BlendState = BlendState.NonPremultiplied;
        graphics.DepthStencilState = DepthStencilState.None;
        graphics.RasterizerState = Solid;
        effect.CurrentTechnique.Passes[0].Apply();
        const int batchLines = 20000;
        for (int start = 0; start < grid.Length / 2; start += batchLines)
        {
            graphics.DrawUserPrimitives(PrimitiveType.LineList, grid, start * 2, Math.Min(batchLines, grid.Length / 2 - start));
        }
    }

    private void DrawBounds(GraphicsDevice graphics, Matrix world, Matrix view, Matrix projection)
    {
        BoundingBox box = Bounds();
        Vector3[] c = box.GetCorners();
        int[] edges = [0, 1, 1, 2, 2, 3, 3, 0, 4, 5, 5, 6, 6, 7, 7, 4, 0, 4, 1, 5, 2, 6, 3, 7];
        var colour = new Color(235, 200, 70);
        var vertices = new List<VertexPositionColor>(edges.Select(i => new VertexPositionColor(c[i], colour)));
        // The model's own origin (its pivot in game), as a small cross.
        float s = Radius() * 0.08f;
        var pivot = new Color(240, 240, 240);
        foreach (Vector3 axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
        {
            vertices.Add(new VertexPositionColor(-axis * s, pivot));
            vertices.Add(new VertexPositionColor(axis * s, pivot));
        }
        DrawLines(graphics, vertices.ToArray(), world, view, projection);
    }

    private void DrawLampMarkers(GraphicsDevice graphics, Matrix view, Matrix projection)
    {
        if (lampEffect is null) { return; }
        float s = Radius() * 0.06f;
        var vertices = new List<VertexPositionColor>();
        foreach (ItemLights.Light lamp in Lamps())
        {
            var colour = new Color(Vector3.Clamp(lamp.Colour, Vector3.Zero, Vector3.One));
            foreach (Vector3 axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            {
                vertices.Add(new VertexPositionColor(lamp.Position - axis * s, colour));
                vertices.Add(new VertexPositionColor(lamp.Position + axis * s, colour));
            }
        }
        DrawLines(graphics, vertices.ToArray(), Matrix.Identity, view, projection);
    }

    private void DrawLines(GraphicsDevice graphics, VertexPositionColor[] vertices, Matrix world, Matrix view, Matrix projection)
    {
        BasicEffect effect = lines!;
        effect.World = world;
        effect.View = view;
        effect.Projection = projection;
        graphics.BlendState = BlendState.NonPremultiplied;
        graphics.DepthStencilState = DepthStencilState.None;
        graphics.RasterizerState = Solid;
        effect.CurrentTechnique.Passes[0].Apply();
        graphics.DrawUserPrimitives(PrimitiveType.LineList, vertices, 0, vertices.Length / 2);
    }

    private void ReleaseResources()
    {
        target?.Dispose();
        target = null;
        basic?.Dispose();
        basic = null;
        lines?.Dispose();
        lines = null;
        alphaTest?.Dispose();
        alphaTest = null;
        lampEffect?.Dispose();
        lampEffect = null;
        batch?.Dispose();
        batch = null;
        white?.Dispose();
        white = null;
        shown?.Dispose();
        shown = null;
        itemModels?.Dispose();
        itemModels = null;
    }

    public void Dispose()
    {
        Close();
        ReleaseResources();
        device = null;
    }
}
