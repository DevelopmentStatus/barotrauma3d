using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// How submarine-local metres map into a lightmap framed by a fixed camera on the submarine's centre.
/// The camera moves with the submarine, so each vertex's lightmap coordinate stays constant.
/// </summary>
internal sealed class LightGrid
{
    private const float Margin = 1f;

    internal LightGrid(ShipLayout layout, int width, int height)
    {
        float left = layout.Cells.Min(cell => cell.Bounds.Left) - Margin;
        float right = layout.Cells.Max(cell => cell.Bounds.Right) + Margin;
        float bottom = layout.Cells.Min(cell => cell.Bounds.Bottom) - Margin;
        float top = layout.Cells.Max(cell => cell.Bounds.Top) + Margin;
        Width = width;
        Height = height;
        Centre = new Vector2((left + right) / 2, (bottom + top) / 2);
        Zoom = MathF.Min(width / ((right - left) * 100f), height / ((top - bottom) * 100f));
    }

    /// <summary>Screen resolution the camera frames; the lightmap is this size times the light-map scale.</summary>
    internal int Width { get; }
    internal int Height { get; }
    internal Vector2 Centre { get; }
    internal float Zoom { get; }
    internal float PixelMetres => 1f / (100f * Zoom);

    internal bool Matches(int width, int height) => Width == width && Height == height;

    internal Vector2 Uv(Vector2 point) => new(
        0.5f + (point.X - Centre.X) * 100f * Zoom / Width,
        0.5f - (point.Y - Centre.Y) * 100f * Zoom / Height);

    /// <summary>
    /// Lightmap coordinate for a surface point, kept two lightmap pixels inside its hull. Vanilla
    /// stencils walls black into the map, so a coordinate on the hull edge would read the wall.
    /// </summary>
    internal Vector2 Uv(Vector2 point, RoomRect hull)
    {
        float inset = 2 * PixelMetres;
        return Uv(new Vector2(Inset(point.X, hull.Left, hull.Right), Inset(point.Y, hull.Bottom, hull.Top)));

        float Inset(float value, float min, float max) => max - min <= 2 * inset
            ? (min + max) / 2
            : Math.Clamp(value, min + inset, max - inset);
    }
}

/// <summary>
/// Lights the 3D view with Barotrauma's own lightmap. Each frame, before the vanilla world draws, it
/// renders the stock light pass once more through a private camera that frames the whole submarine.
/// The result has the same lights, shadows, light sprites, hull ambient and character halo as the 2D
/// view, at a fixed submarine-local mapping. Vanilla then renders its own view as usual.
/// </summary>
internal sealed class ShipLighting : IDisposable
{
    private const int ProbeWidth = 320;
    private const int ProbeHeight = 180;
    private const int ProbeInterval = 4;

    private readonly LightGrid grid;
    private readonly FieldInfo lightManager, disableHighlights;
    private readonly FieldInfo lightingEnabled;
    private readonly PropertyInfo lights;
    private readonly PropertyInfo lightMap;
    private readonly MethodInfo renderLightMap;
    private readonly MethodInfo? updateHighlights;
    private readonly PropertyInfo? highlightMap, cameraTransform;
    private readonly FieldInfo? lightMapScale;
    private RenderTarget2D? highlitMap;
    private bool highlightsFailed;
    private readonly FieldInfo? highlightedList;
    private readonly HashSet<object> highlighted = new(ReferenceEqualityComparer.Instance);
    private readonly Stopwatch pulse = Stopwatch.StartNew();
    private Vector3 glow;
    private readonly FieldInfo managerTime;
    private readonly FieldInfo lightEnabled;
    private readonly FieldInfo lightSub;
    private readonly PropertyInfo lightBackground;
    private readonly MethodInfo lightUpdate;
    private readonly object submarine;
    private readonly IReadOnlyDictionary<object, Vector2> origins;
    private readonly PropertyInfo hiddenSub;
    private readonly PropertyInfo subDraw;
    private readonly PropertyInfo cameraPosition;
    private readonly MethodInfo cameraUpdate;
    private readonly object camera;
    private readonly float units;
    private readonly object[] one = new object[1];
    private readonly Color[] probe = new Color[ProbeWidth * ProbeHeight];

    private ItemLightEffect? itemEffect;
    private ItemShadowAtlas? shadowAtlas;
    private bool shadowFailed;
    private bool itemEffectFailed;
    private RenderTarget2D? probeTarget, halfTarget, quarterTarget;
    private bool probeValid;
    private byte minimumAlpha;
    private int frame;
    private int refreshed;
    private double updateMilliseconds;
    private string state = "waiting for the first frame";

    internal ShipLighting(Assembly game, LightGrid grid, object sceneSubmarine, ShipLayout layout)
    {
        this.grid = grid;
        this.submarine = sceneSubmarine;
        origins = layout.Origins;
        Type TypeOf(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
        PropertyInfo Prop(Type type, string name) => AccessTools.Property(type, name)
            ?? throw new MissingMemberException(type.FullName, name);
        FieldInfo Field(Type type, string name) => AccessTools.Field(type, name)
            ?? throw new MissingMemberException(type.FullName, name);

        Type manager = TypeOf("Lights.LightManager");
        Type source = TypeOf("Lights.LightSource");
        Type submarine = TypeOf("Submarine");
        Type cameraType = TypeOf("Camera");
        lightManager = Field(TypeOf("GameMain"), "LightManager");
        lightingEnabled = Field(manager, "LightingEnabled");
        disableHighlights = Field(TypeOf("GUI"), "DisableItemHighlights");
        lights = Prop(manager, "Lights");
        lightMap = Prop(manager, "LightMap");
        managerTime = Field(manager, "time");
        // Optional: the focused-item highlight layer, lit onto the items only (see RenderHighlights).
        updateHighlights = AccessTools.DeclaredMethod(manager, "UpdateHighlights",
            [typeof(GraphicsDevice), typeof(SpriteBatch), typeof(Matrix), cameraType]);
        highlightMap = AccessTools.Property(manager, "HighlightMap");
        lightMapScale = AccessTools.Field(manager, "currLightMapScale");
        cameraTransform = AccessTools.Property(cameraType, "Transform");
        highlightedList = AccessTools.Field(manager, "highlightedEntities");
        renderLightMap = AccessTools.DeclaredMethod(manager, "RenderLightMap",
                [typeof(GraphicsDevice), typeof(SpriteBatch), cameraType, typeof(RenderTarget2D)])
            ?? throw new MissingMethodException(manager.FullName, "RenderLightMap");
        lightEnabled = Field(source, "Enabled");
        lightSub = Field(source, "ParentSub");
        lightBackground = Prop(source, "IsBackground");
        lightUpdate = AccessTools.DeclaredMethod(source, "Update", [typeof(float)])
            ?? throw new MissingMethodException(source.FullName, "Update(float)");
        hiddenSub = Prop(submarine, "HiddenSubPosition");
        subDraw = AccessTools.DeclaredProperty(submarine, "DrawPosition")
            ?? throw new MissingMemberException(submarine.FullName, "DrawPosition");
        units = (float)Field(TypeOf("Physics"), "DisplayToSimRation").GetRawConstantValue()!;

        cameraPosition = Prop(cameraType, "Position");
        cameraUpdate = AccessTools.DeclaredMethod(cameraType, "UpdateTransform", [typeof(bool), typeof(bool)])
            ?? throw new MissingMethodException(cameraType.FullName, "UpdateTransform(bool, bool)");
        camera = Activator.CreateInstance(cameraType)!;
        Prop(cameraType, "MinZoom").SetValue(camera, 0.001f);
        Prop(cameraType, "Zoom").SetValue(camera, grid.Zoom);
        PatchCharacterObstruction(manager, TypeOf("Particles.ParticleManager"));
        Items = new ItemLights(game)
        {
            // Glow sprites can only be redrawn on their own layer with the light camera's transform.
            GlowLayer = lightMapScale is not null && cameraTransform is not null,
        };
    }

    /// <summary>Harmony owner of the character-obstruction patch; the Workshop plugin unpatches it on unload.</summary>
    internal const string PatchId = "barotrauma3d.lighting";
    private static bool obstructionPatched;
    private static bool hideCharacters;

    /// <summary>
    /// Vanilla draws every character into the lightmap as a solid silhouette in its hull's ambient colour, so that
    /// in 2D they hide the light sprites behind them. The 3D view extrudes the flat map through the room's depth,
    /// which stamps each silhouette onto the walls, floor and ceiling. This skips that step (a local function of
    /// RenderLightMap) only while the 3D light pass renders; vanilla's own view still draws it.
    /// </summary>
    private static void PatchCharacterObstruction(Type manager, Type particles)
    {
        if (obstructionPatched) { return; }
        obstructionPatched = true;
        try
        {
            // Vanilla also draws every additive particle (weld flames, sparks, muzzle flashes, fire) into the
            // lightmap as its flat sprite. Extruded through the room, that paints the flame's shape onto the walls.
            // The 3D view draws those particles as billboards and lights them with a 3D point light instead
            // (ParticleRenderer3D.Flash), so they stay out of the 3D pass's map.
            MethodInfo? particleDraw = AccessTools.GetDeclaredMethods(particles)
                .FirstOrDefault(method => method.Name == "Draw" && method.GetParameters() is { Length: >= 4 } p && p[0].ParameterType == typeof(SpriteBatch));
            if (particleDraw is null) { TestLog.Write("Particles stay in the 3D lightmap: ParticleManager.Draw was not found."); }
            else { new Harmony(PatchId).Patch(particleDraw, prefix: new HarmonyMethod(typeof(ShipLighting), nameof(DrawParticlesPrefix))); }
        }
        catch (Exception error)
        {
            TestLog.Write($"Particles stay in the 3D lightmap. {error.GetBaseException().Message}");
        }
        try
        {
            MethodInfo? draw = AccessTools.GetDeclaredMethods(manager)
                .FirstOrDefault(method => method.IsStatic && method.Name.Contains("g__DrawCharacters", StringComparison.Ordinal));
            if (draw is null)
            {
                TestLog.Write("Character obstruction stays in the 3D lightmap: RenderLightMap's DrawCharacters was not found.");
                return;
            }
            new Harmony(PatchId).Patch(draw, prefix: new HarmonyMethod(typeof(ShipLighting), nameof(DrawCharactersPrefix)));
        }
        catch (Exception error)
        {
            TestLog.Write($"Character obstruction stays in the 3D lightmap. {error.GetBaseException().Message}");
        }
    }

    private static bool DrawCharactersPrefix() => !hideCharacters;

    /// <summary>Skips the stock particle draw while the 3D light pass renders (the only time <see cref="hideCharacters"/> is set).</summary>
    private static bool DrawParticlesPrefix() => !hideCharacters;

    /// <summary>After the patch owner is unpatched (plugin unload), lets the next ship patch again.</summary>
    internal static void ResetPatches()
    {
        obstructionPatched = false;
        hideCharacters = false;
    }

    /// <summary>Flashlights, diving suits and other body-attached lights, drawn in 3D instead of the lightmap.</summary>
    internal ItemLights Items { get; }

    internal bool Enabled { get; set; } = true;

    internal LightGrid Grid => grid;

    /// <summary>True when this frame's lightmap is valid and the 3D view should use it.</summary>
    internal bool Active { get; private set; }

    /// <summary>
    /// The lightmap items and props read: <see cref="RoomTexture"/> plus vanilla's focused-item highlight
    /// (the pulsing outline), or the room map itself when nothing is highlighted.
    /// </summary>
    internal Texture2D? Texture { get; private set; }

    /// <summary>
    /// The lightmap walls, decks and ceilings read: the stock map (or a retained copy when another interior
    /// still needs to render its own) without the item highlight, which would smear through the ship's depth.
    /// </summary>
    internal Texture2D? RoomTexture { get; private set; }
    private RenderTarget2D? retainedMap;

    /// <summary>A blurred copy of this frame's lightmap for surfaces that face away from the props.</summary>
    internal Texture2D? SoftTexture { get; private set; }

    internal void Update(GraphicsDevice graphics, SpriteBatch batch, bool retainMap = false)
    {
        Active = false;
        Texture = RoomTexture = null;
        highlighted.Clear();
        glow = Vector3.Zero;
        Items.Clear();
        passCount = 0;
        ShadowsPrepared = false;
        long start = Stopwatch.GetTimestamp();
        object? manager = lightManager.GetValue(null);
        if (!Enabled) { state = "off"; return; }
        if (manager is null) { state = "no light manager"; return; }
        if (!(bool)lightingEnabled.GetValue(manager)!) { state = "vanilla lighting is disabled"; return; }

        // Vanilla refreshes blink, pulse and flicker only for lights in its own camera view.
        // The 3D view sees the whole interior, so run the stock update for every lamp first.
        one[0] = (float)managerTime.GetValue(manager)!;
        refreshed = 0;
        foreach (object light in (IEnumerable)lights.GetValue(manager)!)
        {
            if (!(bool)lightEnabled.GetValue(light)! || (bool)lightBackground.GetValue(light)! ||
                lightSub.GetValue(light) is not { } sub || !origins.ContainsKey(sub))
            {
                continue;
            }
            lightUpdate.Invoke(light, one);
            refreshed++;
        }

        Vector2 origin = (Vector2)subDraw.GetValue(submarine)! + (Vector2)hiddenSub.GetValue(submarine)!;
        cameraPosition.SetValue(camera, grid.Centre * units + origin);
        cameraUpdate.Invoke(camera, [false, false]);
        // Read every frame so the mod settings apply without reloading the ship.
        Items.SurfaceLightsEnabled = RenderSettings.Real3DLights;
        Items.SurfaceBrightness = RenderSettings.Real3DLightBrightness;
        Items.SurfaceRange = RenderSettings.Real3DLightRange;
        Items.MaxSurfaceLights = RenderSettings.Real3DLightCount;
        Items.SurfaceDistance = RenderSettings.Real3DLightDistance;
        Items.CarriedLightsEnabled = RenderSettings.CarriedLights3D;
        Items.ShadowsEnabled = RenderSettings.LightShadows && !shadowFailed;
        Items.Collect((IEnumerable)lights.GetValue(manager)!, submarine, origins);
        // Vanilla paints the focused item's highlight silhouette into the lightmap. Walls and decks extrude
        // that flat map through the ship's depth, so the highlight would spill across them. Render the room
        // map without it; RenderHighlights adds it back in a separate map that only items read.
        bool highlights = (bool)disableHighlights.GetValue(null)!;
        disableHighlights.SetValue(null, true);
        hideCharacters = true;
        try { renderLightMap.Invoke(manager, [graphics, batch, camera, null]); }
        finally
        {
            hideCharacters = false;
            disableHighlights.SetValue(null, highlights);
            Items.Restore();
        }
        var map = (RenderTarget2D)lightMap.GetValue(manager)!;
        graphics.SetRenderTarget(null);

        GroupItemPasses(false);
        Texture2D? glows = RenderGlowLayer(graphics, batch, manager, map);
        // With 3D lights on, the nearest glows light the walls themselves; otherwise a blur of the glow layer does.
        Texture2D room = glows is not null && !Items.SurfaceLightsEnabled && RenderSettings.GlowLayerBrightness > 0f
            ? ComposeRoomMap(graphics, batch, map, glows)
            : map;
        RenderSoft(graphics, batch, room, read: frame++ % ProbeInterval == 0 || !probeValid);
        RoomTexture = retainMap && ReferenceEquals(room, map) ? RetainMap(graphics, batch, map) : room;
        Texture2D? highlight = !highlights ? RenderHighlights(graphics, batch, manager) : null;
        Texture = ComposeItemMap(graphics, batch, map, glows, highlight) ?? RoomTexture;
        Active = true;
        state = "on";
        updateMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    /// <summary>
    /// Sets up the additive item-light pass for this frame, or returns null when no body-attached light is
    /// active. The pass then draws each lit surface a second time with <see cref="DrawItemPass"/>.
    /// </summary>
    internal ItemLightEffect? PrepareItemPass(GraphicsDevice graphics, Matrix view, Matrix projection, IEffectFog fog)
    {
        if (!Active || passCount == 0 || itemEffectFailed) { return null; }
        try
        {
            if (itemEffect is null || !ReferenceEquals(itemEffect.Effect.GraphicsDevice, graphics))
            {
                itemEffect?.Dispose();
                itemEffect = new ItemLightEffect(graphics);
            }
        }
        catch (Exception error)
        {
            // Without the shader the lights go back into the stock 2D pass.
            itemEffectFailed = true;
            Items.Enabled = false;
            itemEffect = null;
            TestLog.Write($"3D item lights disabled: the shader could not be created. {error}");
            return null;
        }
        itemEffect.SetFrame(view, projection, Matrix.Invert(view).Translation, passes[0],
            (fog.FogEnabled, fog.FogStart, fog.FogEnd));
        return itemEffect;
    }

    private readonly List<List<ItemLights.Light>> passes = [];
    private readonly List<int> shadowRows = [];
    private readonly List<ItemLights.Light> shadowLights = [];
    private int passCount;

    internal bool ShadowsPrepared { get; private set; }

    private readonly List<IShadowCaster> casters = [];
    private readonly List<IShadowCaster> viewCasters = [];

    /// <summary>Props and characters for the volumetric beams' depth view of the camera (see <see cref="VolumetricBeams"/>).</summary>
    internal IReadOnlyList<IShadowCaster> ViewCasters => viewCasters;

    /// <summary>The shadow atlas and its parameters when <paramref name="light"/> casts this frame, else a null map.</summary>
    internal (Texture2D? Map, Vector4 Parameters) ShadowFor(in ItemLights.Light light)
    {
        if (!ShadowsPrepared || shadowAtlas is null) { return (null, Vector4.Zero); }
        int row = shadowLights.IndexOf(light);
        // Hard taps in the march; the soft edges come from the haze itself.
        return row < 0 ? (null, Vector4.Zero) : (shadowAtlas.Texture, shadowAtlas.Parameters(row));
    }
    private double shadowMilliseconds;

    /// <param name="characters">Character and creature models, which cast from the last frame's pose.</param>
    /// <summary>Exterior rock as a shadow caster, for the beam depth view and the beam lights' shadow maps.</summary>
    internal IShadowCaster? Rock { get; set; }

    /// <summary>The periscope's own lamp this frame, if any: a beam light that is not one of the ship's lights.</summary>
    internal ItemLights.Light? BeamLamp { get; set; }

    internal void PrepareShadows(GraphicsDevice graphics, ShipInterior scene, IShadowCaster? characters = null)
    {
        bool enabled = Active && Items.ShadowsEnabled;
        // The volumetric beams' depth view draws the same casters as the shadow atlas.
        bool view = Active && RenderSettings.VolumetricBeams;
        // Beam shadows: the cone lights that draw beams get atlas rows even with surface shadows off.
        bool beams = Active && RenderSettings.VolumetricShadows && !shadowFailed;
        // Props remember what they queued only while shadows or beams are on (see PropModels.Shadows.cs).
        if (scene.Props is { } props) { props.RecordShadowCasters = enabled || view; }
        viewCasters.Clear();
        if (view)
        {
            if (scene.Props is { } viewProps) { viewCasters.Add(viewProps); }
            if (characters is not null) { viewCasters.Add(characters); }
            if (Rock is not null) { viewCasters.Add(Rock); }
        }
        if (!enabled && !beams) { return; }
        long start = Stopwatch.GetTimestamp();
        shadowLights.Clear();
        int shadowRowCount = RenderSettings.ShadowLightCount;
        float shadowReach = RenderSettings.ShadowDistance;
        Vector3? shadowViewer = Items.Viewer?.Head;
        // Carried lights first (a diver's lamp, a flashlight), then searchlights and the periscope lamp, then lamps.
        foreach (ItemLights.Light light in Items.Active)
        {
            if (enabled || light.Spot) { Queue(light); }
        }
        if (beams)
        {
            if (BeamLamp is { } lamp) { Queue(lamp, always: true); }
            foreach (ItemLights.Light light in Items.Exterior) { Queue(light, always: true); }
        }
        if (enabled)
        {
            foreach (ItemLights.Light light in Items.Surface) { Queue(light); }
        }
        if (shadowLights.Count == 0) { return; }
        try
        {
            if (shadowAtlas is null || !ReferenceEquals(shadowAtlas.Texture.GraphicsDevice, graphics) || shadowAtlas.Rows != shadowRowCount)
            {
                shadowAtlas?.Dispose();
                shadowAtlas = new ItemShadowAtlas(graphics, shadowRowCount);
            }
            scene.PrepareDamage(graphics);
            casters.Clear();
            if (scene.Props is { } propCasters) { casters.Add(propCasters); }
            if (characters is not null) { casters.Add(characters); }
            if (Rock is not null) { casters.Add(Rock); }
            shadowAtlas.Render(scene, shadowLights, casters);
            shadowMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            // Surfaces read the shadow rows only with surface shadows on; beam-only rows serve the beams.
            GroupItemPasses(enabled);
            ShadowsPrepared = true;
        }
        catch (Exception error)
        {
            shadowFailed = true;
            shadowAtlas?.Dispose();
            shadowAtlas = null;
            TestLog.Write($"3D light shadows disabled: {error}");
        }

        void Queue(ItemLights.Light light, bool always = false)
        {
            // Lamps past the shadow distance still light in 3D, without a shadow row; searchlights always cast.
            if ((always || light.CastsShadows) && light.Range > 0.05f && shadowLights.Count < shadowRowCount &&
                (always || shadowViewer is not Vector3 eye || Vector3.Distance(light.Position, eye) <= shadowReach + light.Range))
            {
                shadowLights.Add(light);
            }
        }
    }

    /// <summary>
    /// The additive light passes this frame, four lights each (the shader's limit): body-attached lights first,
    /// then screen and lamp glows. Draw each with <see cref="UseItemPass"/> after <see cref="PrepareItemPass"/>.
    /// </summary>
    internal int ItemPassCount => passCount;

    /// <summary>The lights of one additive pass, for culling surfaces they can't reach.</summary>
    internal IReadOnlyList<ItemLights.Light> ItemPassLights(int index) => passes[index];

    /// <summary>Loads pass <paramref name="index"/>'s lights into the effect.</summary>
    internal void UseItemPass(ItemLightEffect effect, int index)
    {
        effect.SetLights(passes[index]);
        int row = shadowRows[index];
        effect.SetShadow(row >= 0 ? shadowAtlas?.Texture : null, AtlasParameters(row));
    }

    internal EffectTechnique UseDamageLightPass(HullDamageEffect effect, int index)
    {
        effect.SetLights(passes[index]);
        int row = shadowRows[index];
        return effect.LightTechnique(row >= 0 ? shadowAtlas?.Texture : null, AtlasParameters(row));
    }

    /// <summary>Flashlight lens and lamp tube sizes (metres) for the soft shadow edges, times the softness setting.</summary>
    private const float CarriedLightSize = 0.08f, LampSize = 0.25f;

    private Vector4 AtlasParameters(int row) => shadowAtlas?.Parameters(row, ShadowLightSize(row)) ?? Vector4.Zero;

    private float ShadowLightSize(int row) => row < 0 || row >= shadowLights.Count ? 0f
        : RenderSettings.LightShadowSoftness * (shadowLights[row].Label == "lamp" ? LampSize : CarriedLightSize);

    private void GroupItemPasses(bool shadows)
    {
        passCount = 0;
        shadowRows.Clear();
        void Add(ItemLights.Light light, bool searchlight = false)
        {
            // A light with an atlas row gets a pass of its own that reads it. A searchlight always reads its row (from
            // Beam shadows, even with surface shadows off): it has no room clip, so without its shadow it would light
            // the floors, ceilings and walls of every room in its cone, through the hull.
            int row = shadows || searchlight ? shadowLights.IndexOf(light) : -1;
            // With no row at all (beam shadows off, or the atlas full), a searchlight lights only the rock and water.
            if (searchlight && row < 0) { return; }
            bool shadow = row >= 0;
            if (shadow || passCount == 0 || shadowRows[^1] >= 0 || passes[passCount - 1].Count == ItemLightEffect.MaxLights)
            {
                if (passes.Count == passCount) { passes.Add([]); }
                passes[passCount++].Clear();
                shadowRows.Add(row);
            }
            passes[passCount - 1].Add(light);
        }
        foreach (ItemLights.Light light in Items.Active) { Add(light); }
        foreach (ItemLights.Light light in Items.Surface) { Add(light); }
        // Turret searchlights light the hull, docked outposts and anything else in their beam.
        foreach (ItemLights.Light light in Items.Exterior) { Add(light, searchlight: true); }
    }

    /// <summary>Draws a surface again with the item lights added on top of what is already there.</summary>
    internal static void DrawItemPass(GraphicsDevice graphics, ItemLightEffect pass, Texture2D texture, Vector3 tint,
        Action<Effect> draw, bool quad = false, bool cutout = false)
    {
        BlendState blend = graphics.BlendState;
        DepthStencilState depth = graphics.DepthStencilState;
        SamplerState sampler = graphics.SamplerStates[1];
        // Cut-out surfaces add light weighted by texture alpha, so their holes stay unlit (the pass itself can't discard).
        graphics.BlendState = quad || cutout ? ItemLightEffect.AlphaAdditive : ItemLightEffect.Additive;
        graphics.DepthStencilState = DepthStencilState.DepthRead;
        graphics.SamplerStates[1] = SamplerState.PointClamp;
        try
        {
            pass.SetSurface(texture, tint);
            pass.SelectSurface(quad);
            draw(pass.Effect);
        }
        finally
        {
            graphics.BlendState = blend;
            graphics.DepthStencilState = depth;
            graphics.SamplerStates[1] = sampler;
        }
    }

    /// <summary>
    /// The stock lightmap and glow at a point, without the 3D lights: for models that take those per pixel in their own
    /// light passes (GPU-skinned characters, see <see cref="ItemPass"/>).
    /// </summary>
    internal Vector3 SampleBase(Vector2 point) => SampleMap(point) + glow;

    /// <summary>One additive light pass for a shader of its own: its lights, and the shadow atlas when it casts.</summary>
    internal (IReadOnlyList<ItemLights.Light> Lights, Texture2D? Shadow, Vector4 Parameters) ItemPass(int index)
    {
        int row = shadowRows[index];
        return (passes[index], row >= 0 ? shadowAtlas?.Texture : null, AtlasParameters(row));
    }

    /// <summary>The lightmap value at a submarine-local point, 0–1 per channel, from a small CPU copy.</summary>
    internal Vector3 Sample(Vector2 point) => SampleMap(point) + Items.At(new Vector3(point, 0f)) + glow;

    /// <summary>
    /// Per-vertex light for a solid model (loose and held items): the stock map at the vertex, plus the 3D lights in
    /// <paramref name="near"/> (from <see cref="ItemLights.Near"/>) with a Lambert term on its normal, plus the
    /// focus highlight. <paramref name="mapShape"/> scales only the stock map, which has no direction of its own.
    /// </summary>
    internal Vector3 SampleSolid(Vector3 point, Vector3 normal, List<ItemLights.Light> near, float mapShape) =>
        SampleMap(new Vector2(point.X, point.Y)) * mapShape + ItemLights.At(near, point, normal) + glow;

    internal Vector3 ShadeWire(Vector3 point, Vector3 normal) =>
        (SampleMap(new Vector2(point.X, point.Y)) + Items.At(point, normal)) * 2f;

    /// <summary>
    /// Sets the item whose geometry is queued next. While it is one vanilla highlights (the focused item),
    /// <see cref="Sample"/> adds a pulsing light-blue glow: loose items and plain sprites take one light value
    /// each, so they can't read the highlight outline from the lightmap the way props do. Pass null when done.
    /// </summary>
    internal void Focus(object? item)
    {
        if (item is null || !highlighted.Contains(item)) { glow = Vector3.Zero; return; }
        // Vanilla pulses its highlight with sin(3t), between a bright and a dim inner fill.
        float phase = (MathF.Sin((float)pulse.Elapsed.TotalSeconds * 3f) + 1f) / 2f;
        glow = Color.LightBlue.ToVector3() * MathHelper.Lerp(0.45f, 0.18f, phase);
    }

    private Vector3 SampleMap(Vector2 point)
    {
        if (!probeValid) { return new Vector3(0.5f); }
        Vector2 uv = grid.Uv(point);
        float fx = uv.X * ProbeWidth - 0.5f, fy = uv.Y * ProbeHeight - 0.5f;
        int x0 = (int)MathF.Floor(fx), y0 = (int)MathF.Floor(fy);
        float tx = fx - x0, ty = fy - y0;
        Vector3 At(int x, int y) => probe[Math.Clamp(y, 0, ProbeHeight - 1) * ProbeWidth + Math.Clamp(x, 0, ProbeWidth - 1)].ToVector3();
        return Vector3.Lerp(Vector3.Lerp(At(x0, y0), At(x0 + 1, y0), tx), Vector3.Lerp(At(x0, y0 + 1), At(x0 + 1, y0 + 1), tx), ty);
    }

    /// <summary>Colour multiplier matching vanilla's scene × 2 × lightmap, or neutral when lighting is inactive.</summary>
    internal Vector3 Shade(Vector2 point) => Active ? Sample(point) * 2f : Vector3.One;

    /// <summary>The stock lights near the viewer and carried by the controlled character, and what the 3D pass makes of them.</summary>
    internal string DescribeSources() =>
        Items.DescribeSources((IEnumerable)lights.GetValue(lightManager.GetValue(null)!)!, submarine, origins);

    internal string Describe() =>
        $"Lighting {state}. Stock light pass through a submarine camera at zoom " +
        FormattableString.Invariant($"{grid.Zoom:F3} ({grid.PixelMetres * 100:F1} cm per pixel at {grid.Width}×{grid.Height}), ") +
        $"{refreshed} submarine lights refreshed. {Items.Describe()} " +
        (ShadowsPrepared ? FormattableString.Invariant($"{shadowLights.Count} lights casting 3D shadows ({shadowMilliseconds:F2} ms CPU, casters: hull") +
            (casters.Count > 0 ? $", {string.Join(", ", casters.Select(caster => caster.ShadowSummary))}" : "") +
            (shadowAtlas?.CasterFailure is { } failure ? $"; prop and character casters failed: {failure}" : "") + "): " +
            string.Join("; ", shadowLights.Select(light => FormattableString.Invariant(
                $"{light.Label} {(light.Spot ? "spot" : "point")} ({light.Position.X:F2}, {light.Position.Y:F2}, {light.Position.Z:F2}) range {light.Range:F1}"))) + ". " : "") +
        $"Sprite probe {ProbeWidth}×{ProbeHeight}, read every {ProbeInterval} frames, minimum lightmap alpha {minimumAlpha}/255. " +
        FormattableString.Invariant($"Update {updateMilliseconds:F2} ms.");

    /// <summary>
    /// Debug check: reads vanilla's player-view lightmap at points along X through a submarine-local
    /// position and prints it next to this view's copy, so mapping or intensity errors show as numbers.
    /// </summary>
    internal string CompareWithVanilla(Assembly game, Vector2 local)
    {
        if (!Active) { return $"Lighting {state}."; }
        Type TypeOf(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
        object manager = lightManager.GetValue(null)!;
        var map = (RenderTarget2D)lightMap.GetValue(manager)!;
        float scale = (float)AccessTools.Field(manager.GetType(), "currLightMapScale").GetValue(manager)!;
        object screen = AccessTools.Field(TypeOf("GameMain"), "GameScreen").GetValue(null)!;
        object cam = AccessTools.Property(TypeOf("Screen"), "Cam").GetValue(screen)!;
        MethodInfo toScreen = AccessTools.Method(cam.GetType(), "WorldToScreen", [typeof(Vector2)]);
        Vector2 origin = (Vector2)subDraw.GetValue(submarine)! + (Vector2)hiddenSub.GetValue(submarine)!;
        var lines = new List<string> { $"Vanilla lightmap {map.Width}×{map.Height} (player view) against the 3D submarine view." };
        var pixel = new Color[1];
        foreach (float dx in new[] { -4f, -2f, 0f, 2f, 4f })
        {
            Vector2 point = local + new Vector2(dx, 0);
            Vector2 at = (Vector2)toScreen.Invoke(cam, [point * units + origin])! * scale;
            string vanilla = "off screen";
            if (at.X >= 0 && at.Y >= 0 && at.X < map.Width && at.Y < map.Height)
            {
                map.GetData(0, new Rectangle((int)at.X, (int)at.Y, 1, 1), pixel, 0, 1);
                Vector3 v = pixel[0].ToVector3();
                vanilla = FormattableString.Invariant($"{v.X:F3}/{v.Y:F3}/{v.Z:F3}");
            }
            Vector3 ours = SampleMap(point);
            lines.Add(FormattableString.Invariant(
                $"x {point.X:F2} y {point.Y:F2}: vanilla {vanilla}, 3D {ours.X:F3}/{ours.Y:F3}/{ours.Z:F3}"));
        }
        return string.Join(Environment.NewLine, lines);
    }

    internal string DescribePoint(string[] words)
    {
        if (words is not ["lighting", "at", var xText, var yText] ||
            !float.TryParse(xText, NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
            !float.TryParse(yText, NumberStyles.Float, CultureInfo.InvariantCulture, out float y) ||
            !float.IsFinite(x) || !float.IsFinite(y))
        {
            return "Use :3d lighting at <submarine-local X> <submarine-local Y> in metres.";
        }
        if (!Active) { return $"Lighting {state}."; }
        Vector3 value = Sample(new Vector2(x, y));
        return FormattableString.Invariant(
            $"Light at ({x:F2}, {y:F2}) m: R {value.X:F3}, G {value.Y:F3}, B {value.Z:F3} (scene multiplier ×{2 * value.X:F2}/{2 * value.Y:F2}/{2 * value.Z:F2}).");
    }

    public void Dispose()
    {
        itemEffect?.Dispose();
        shadowAtlas?.Dispose();
        shadowAtlas = null;
        itemEffect = null;
        probeTarget?.Dispose();
        halfTarget?.Dispose();
        quarterTarget?.Dispose();
        retainedMap?.Dispose();
        retainedMap = null;
        highlitMap?.Dispose();
        highlitMap = null;
        foreach (RenderTarget2D? target in new[] { glowTarget, glowRoom, glowProbe, glowHalf, glowQuarter, glowEighth, glowBlur })
        {
            target?.Dispose();
        }
        glowTarget = glowRoom = glowProbe = glowHalf = glowQuarter = glowEighth = glowBlur = null;
        RoomTexture = null;
        probeTarget = halfTarget = quarterTarget = null;
        SoftTexture = null;
        probeValid = false;
        Active = false;
        Texture = RoomTexture = null;
    }

    /// <summary>The light camera's sprite transform, as vanilla's light pass builds it.</summary>
    private Matrix LightTransform(object manager)
    {
        float scale = (float)lightMapScale!.GetValue(manager)!;
        return (Matrix)cameraTransform!.GetValue(camera)! * Matrix.CreateScale(scale, scale, 1f);
    }

    /// <summary>
    /// Runs vanilla's highlight pass through this lighting camera and returns its layer, or null when nothing
    /// is highlighted. Vanilla draws the same layer additively onto its own lightmap.
    /// </summary>
    private Texture2D? RenderHighlights(GraphicsDevice graphics, SpriteBatch batch, object manager)
    {
        if (highlightsFailed || updateHighlights is null || highlightMap is null || lightMapScale is null || cameraTransform is null)
        {
            return null;
        }
        try
        {
            bool any = (bool)updateHighlights.Invoke(manager, [graphics, batch, LightTransform(manager), camera])!;
            if (any && highlightedList?.GetValue(manager) is IEnumerable entities)
            {
                foreach (object entity in entities) { highlighted.Add(entity); }
            }
            return any ? highlightMap.GetValue(manager) as Texture2D : null;
        }
        catch (Exception error)
        {
            highlightsFailed = true;
            TestLog.Write($"3D item highlight disabled. {error}");
            return null;
        }
        finally { graphics.SetRenderTarget(null); }
    }

    /// <summary>
    /// The map props and items read: the stock map plus the sharp glow layer (a console's screen image is its
    /// glow sprite) and the focused-item highlight, or null when there is neither.
    /// </summary>
    private Texture2D? ComposeItemMap(GraphicsDevice graphics, SpriteBatch batch, Texture2D room, Texture2D? glows, Texture2D? highlight)
    {
        if (glows is null && highlight is null) { return null; }
        highlitMap = Target(highlitMap, graphics, room.Width, room.Height, room.Format);
        graphics.SetRenderTarget(highlitMap);
        try
        {
            var full = new Rectangle(0, 0, room.Width, room.Height);
            batch.Begin(SpriteSortMode.Immediate, BlendState.Opaque, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);
            batch.Draw(room, Vector2.Zero, Color.White);
            batch.End();
            if (glows is not null)
            {
                batch.Begin(SpriteSortMode.Immediate, ItemLightEffect.Additive, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);
                batch.Draw(glows, full, Color.White);
                batch.End();
            }
            if (highlight is not null)
            {
                batch.Begin(SpriteSortMode.Immediate, BlendState.Additive, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);
                batch.Draw(highlight, full, Color.White);
                batch.End();
            }
        }
        finally { graphics.SetRenderTarget(null); }
        return highlitMap;
    }

    private RenderTarget2D? glowTarget, glowRoom, glowProbe, glowHalf, glowQuarter, glowEighth, glowBlur;
    private bool glowFailed;

    /// <summary>
    /// Draws the screen and lamp glow sprites that <see cref="ItemLights.Collect"/> took out of the stock pass onto
    /// their own layer, the size of the stock map. Null when there are none or drawing failed.
    /// </summary>
    private Texture2D? RenderGlowLayer(GraphicsDevice graphics, SpriteBatch batch, object manager, Texture2D map)
    {
        if (glowFailed || !Items.GlowLayer) { return null; }
        glowTarget = Target(glowTarget, graphics, map.Width, map.Height, map.Format);
        graphics.SetRenderTarget(glowTarget);
        try
        {
            graphics.Clear(Color.Transparent);
            // Additive, as vanilla draws the same sprites onto its own map.
            batch.Begin(SpriteSortMode.Deferred, BlendState.Additive, transformMatrix: LightTransform(manager));
            int drawn = Items.DrawGlows(batch, camera);
            batch.End();
            return drawn > 0 ? glowTarget : null;
        }
        catch (Exception error)
        {
            // The sprites are back on the lights already, so the next frames draw them the stock way.
            glowFailed = true;
            Items.GlowLayer = false;
            TestLog.Write($"3D glow layer disabled. {error}");
            return null;
        }
        finally { graphics.SetRenderTarget(null); }
    }

    /// <summary>
    /// The map walls, decks and ceilings read with the glow layer on: the stock map plus a wide blur of the glows,
    /// so a screen lights the room around it in its colour without its shape being stamped onto the walls.
    /// </summary>
    private Texture2D ComposeRoomMap(GraphicsDevice graphics, SpriteBatch batch, Texture2D map, Texture2D glows)
    {
        glowProbe = Target(glowProbe, graphics, ProbeWidth, ProbeHeight, SurfaceFormat.Color);
        glowHalf = Target(glowHalf, graphics, ProbeWidth / 2, ProbeHeight / 2, SurfaceFormat.Color);
        glowQuarter = Target(glowQuarter, graphics, ProbeWidth / 4, ProbeHeight / 4, SurfaceFormat.Color);
        glowEighth = Target(glowEighth, graphics, ProbeWidth / 8, ProbeHeight / 8, SurfaceFormat.Color);
        glowBlur = Target(glowBlur, graphics, ProbeWidth / 8, ProbeHeight / 8, SurfaceFormat.Color);
        glowRoom = Target(glowRoom, graphics, map.Width, map.Height, map.Format);
        try
        {
            Texture2D source = glows;
            foreach (RenderTarget2D step in new[] { glowProbe, glowHalf, glowQuarter, glowEighth })
            {
                graphics.SetRenderTarget(step);
                var area = new Rectangle(0, 0, step.Width, step.Height);
                batch.Begin(SpriteSortMode.Immediate, BlendState.Opaque, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
                batch.Draw(source, area, Color.White);
                batch.End();
                if (ReferenceEquals(step, glowProbe))
                {
                    // Part of the gain goes in here, while the glow is still sharp and bright: after the blur its
                    // values are small enough that 8-bit steps would band once multiplied up.
                    batch.Begin(SpriteSortMode.Immediate, ItemLightEffect.Additive, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
                    batch.Draw(source, area, Color.White);
                    batch.End();
                }
                source = step;
            }
            byte[] weights = GlowBlurWeights(RenderSettings.GlowLayerSpread);
            Blur(graphics, batch, glowEighth, glowBlur, horizontal: true, weights);
            Blur(graphics, batch, glowBlur, glowEighth, horizontal: false, weights);

            graphics.SetRenderTarget(glowRoom);
            batch.Begin(SpriteSortMode.Immediate, BlendState.Opaque, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);
            batch.Draw(map, Vector2.Zero, Color.White);
            batch.End();
            // A tint can't exceed one, so the rest of the gain is added in whole draws.
            batch.Begin(SpriteSortMode.Immediate, ItemLightEffect.Additive, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
            for (float left = GlowLayerGain / 2f * RenderSettings.GlowLayerBrightness; left > 0.001f; left -= 1f)
            {
                float step = MathF.Min(left, 1f);
                batch.Draw(glowEighth, new Rectangle(0, 0, map.Width, map.Height), new Color(step, step, step, 1f));
            }
            batch.End();
        }
        finally { graphics.SetRenderTarget(null); }
        return glowRoom;
    }

    /// <summary>
    /// Strength of the blurred glow on the walls. The blur spreads a screen's light (about a metre of sprite) over
    /// tens of square metres, which drops its peak to a few percent; this brings it up to a faint wash (roughly a
    /// quarter of the sprite's brightness at its centre), brightest nearest the screen and fading along the wall.
    /// </summary>
    private const float GlowLayerGain = 8f;

    /// <summary>Metres per pixel of the 40×22 map the glow layer is blurred at.</summary>
    private const float GlowPixelMetres = 1.1f;

    private float glowSpread = float.NaN;
    private byte[] glowWeights = [255];

    /// <summary>
    /// The glow layer's blur for a spread in metres (the GlowLayerSpread setting, 2.2 m by default), so a glow reads
    /// as a broad wash, not a shape. Rebuilt only when the setting changes.
    /// </summary>
    private byte[] GlowBlurWeights(float metres)
    {
        if (metres != glowSpread)
        {
            float sigma = metres / GlowPixelMetres;
            glowWeights = BuildBlurWeights(Math.Clamp((int)MathF.Ceiling(sigma * 2.5f), 1, 10), sigma);
            glowSpread = metres;
        }
        return glowWeights;
    }

    private static RenderTarget2D Target(RenderTarget2D? existing, GraphicsDevice graphics, int width, int height, SurfaceFormat format)
    {
        if (existing is { IsDisposed: false } && existing.Width == width && existing.Height == height &&
            existing.Format == format && ReferenceEquals(existing.GraphicsDevice, graphics))
        {
            return existing;
        }
        existing?.Dispose();
        return new RenderTarget2D(graphics, width, height, false, format, DepthFormat.None);
    }

    private RenderTarget2D RetainMap(GraphicsDevice graphics, SpriteBatch batch, RenderTarget2D map)
    {
        // The stock light manager reuses its target on every pass, including the player-view pass.
        if (retainedMap is null || retainedMap.Width != map.Width || retainedMap.Height != map.Height ||
            !ReferenceEquals(retainedMap.GraphicsDevice, graphics))
        {
            retainedMap?.Dispose();
            retainedMap = new RenderTarget2D(graphics, map.Width, map.Height, false, map.Format, DepthFormat.None);
        }
        graphics.SetRenderTarget(retainedMap);
        try
        {
            batch.Begin(SpriteSortMode.Immediate, BlendState.Opaque, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);
            batch.Draw(map, Vector2.Zero, Color.White);
            batch.End();
        }
        finally { graphics.SetRenderTarget(null); }
        return retainedMap;
    }

    /// <summary>
    /// Downsamples the lightmap in steps. The 320×180 copy is read back every few frames so sprites,
    /// doors and ladders can be tinted per vertex. The 80×45 copy (about 55 cm per pixel) is a blurred map for the wall facing
    /// the props: vanilla's map is flat, so its prop-shaped highlights would otherwise repeat there. The screen and
    /// lamp glow sprites, whose shapes repeated most, are already off this map (see RenderGlowLayer). A wider blur
    /// here would mix in the dark outside the hull, since a room is only a few of these pixels tall.
    /// </summary>
    private void RenderSoft(GraphicsDevice graphics, SpriteBatch batch, Texture2D map, bool read)
    {
        RenderTarget2D Ensure(RenderTarget2D? existing, int width, int height) =>
            existing is { IsDisposed: false } && ReferenceEquals(existing.GraphicsDevice, graphics)
                ? existing
                : new RenderTarget2D(graphics, width, height, false, SurfaceFormat.Color, DepthFormat.None);
        if (probeTarget is not null && !ReferenceEquals(probeTarget.GraphicsDevice, graphics)) { Dispose(); }
        probeTarget = Ensure(probeTarget, ProbeWidth, ProbeHeight);
        halfTarget = Ensure(halfTarget, ProbeWidth / 2, ProbeHeight / 2);
        quarterTarget = Ensure(quarterTarget, ProbeWidth / 4, ProbeHeight / 4);
        Texture2D source = map;
        foreach (RenderTarget2D step in new[] { probeTarget, halfTarget, quarterTarget })
        {
            graphics.SetRenderTarget(step);
            batch.Begin(SpriteSortMode.Immediate, BlendState.Opaque, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
            batch.Draw(source, new Rectangle(0, 0, step.Width, step.Height), Color.White);
            batch.End();
            source = step;
        }
        graphics.SetRenderTarget(null);
        SoftTexture = quarterTarget;
        if (!read) { return; }
        probeTarget.GetData(probe);
        probeValid = true;
        minimumAlpha = probe.Min(texel => texel.A);
    }

    /// <summary>Plain sum of weighted taps (SpriteBatch's tint carries each weight on all four channels).</summary>
    private static readonly BlendState Accumulate = new()
    {
        ColorSourceBlend = Blend.One, ColorDestinationBlend = Blend.One,
        AlphaSourceBlend = Blend.One, AlphaDestinationBlend = Blend.One,
    };

    /// <summary>Byte weights (the tint's precision) that sum to exactly 255 so the blur keeps brightness.</summary>
    private static byte[] BuildBlurWeights(int radius, float sigma)
    {
        var raw = new float[radius + 1];
        float total = 0f;
        for (int i = 0; i <= radius; i++)
        {
            raw[i] = MathF.Exp(-i * i / (2f * sigma * sigma));
            total += i == 0 ? raw[i] : 2f * raw[i];
        }
        var weights = new byte[radius + 1];
        int sides = 0;
        for (int i = 1; i <= radius; i++)
        {
            weights[i] = (byte)MathF.Round(raw[i] / total * 255f);
            sides += 2 * weights[i];
        }
        weights[0] = (byte)(255 - sides);
        return weights;
    }

    /// <summary>One pass of a separable blur. Taps shift the source rectangle so clamping repeats the edge.</summary>
    private static void Blur(GraphicsDevice graphics, SpriteBatch batch, Texture2D source, RenderTarget2D target, bool horizontal,
        byte[] weights)
    {
        graphics.SetRenderTarget(target);
        graphics.Clear(Color.Transparent);
        batch.Begin(SpriteSortMode.Immediate, Accumulate, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);
        var destination = new Rectangle(0, 0, target.Width, target.Height);
        for (int i = -weights.Length + 1; i < weights.Length; i++)
        {
            byte weight = weights[Math.Abs(i)];
            var offset = horizontal ? new Rectangle(i, 0, source.Width, source.Height) : new Rectangle(0, i, source.Width, source.Height);
            batch.Draw(source, destination, offset, new Color(weight, weight, weight, weight));
        }
        batch.End();
    }
}
