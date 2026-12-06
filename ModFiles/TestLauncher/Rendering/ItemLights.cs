using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Lights that move with a physics body: held flashlights and guns, worn diving suits, scooters, loose
/// items and glowing limbs. Vanilla draws them as flat cones into the 2D lightmap, which the 3D view would
/// then paint onto the back wall. Each frame the nearest of them are taken out of the stock light pass and
/// drawn instead as real 3D point or spot lights from their source (see <see cref="ItemLightEffect"/>).
/// </summary>
internal sealed class ItemLights
{
    /// <summary>
    /// Cone of a light with vanilla's cone texture (Content/Lights/lightcone.png, and divinghelmetlight.png with the same
    /// profile), used by flashlights, scooters, diving suits and turret searchlights alike. Measured from the texture, the
    /// light falls off as a smoothstep in angle from full on the axis to nothing at 30 degrees (half at 14). As cosines:
    /// the edge at 30 degrees and the core on the axis.
    /// </summary>
    internal const float ConeOuter = 0.8660254f, ConeInner = 1f;

    /// <summary>
    /// How far past vanilla's TextureRange a cone light reaches. lightcone.png is drawn 2 × range long from its origin,
    /// at full brightness to about 1.1 × range and faded out by about 1.9 × range: as a share of TextureRange
    /// (1.5 × range), full to 0.75 and gone by 1.25. A cone light's <see cref="Light.Range"/> is that whole reach, so
    /// the shadow atlas and culling cover it; <see cref="Falloff"/> holds full brightness to 60% of it.
    /// </summary>
    internal const float ConeReach = 1.25f;

    /// <summary>
    /// The fade factor the shaders read from a spot light's fourth colour component: 1 / (1 - 0.6), so the cone fades
    /// over the last 40% of its reach. Sent as data because a literal would overflow the busiest shaders' 32 constant
    /// registers at feature level 9_3; the cone's core is always its axis, so that slot was free.
    /// </summary>
    internal const float ConeFade = 2.5f;

    /// <summary>
    /// Brightness at <paramref name="distance"/> from a light, as vanilla's light textures fall off. A cone: full to 60%
    /// of its reach, a smoothstep to nothing at the end (lightcone.png along its axis). A point light: about
    /// (1 - d / range)^1.5, within the spread of pointlight_rays, _bright and _bounce. The shaders compute the same.
    /// </summary>
    internal static float Falloff(in Light light, float distance)
    {
        float x = Math.Clamp(distance / MathF.Max(light.Range, 0.01f), 0f, 1f);
        return light.Spot ? 1f - Smoothstep(0.6f, 1f, x) : MathF.Pow(1f - x, 1.5f);
    }

    /// <summary>
    /// A light texture is a cone when its origin sits this close to an edge (lightcone.png at x 0, the diving helmet's
    /// at 0.05). Lamps' pointlight_bounce / pointlight_rays textures are centred (0.5, 0.5): point lights.
    /// </summary>
    private const float ConeOriginLimit = 0.25f;

    /// <summary>
    /// Carried spots also spill dim light past the cone (as Shaders/ItemLights.hlsl's SPILL): this much of the
    /// hotspot, fading out at this cosine (about 63°). It lights the floor ahead of a level beam, so shadows reach it.
    /// </summary>
    internal const float Spill = 0.3f, SpillCos = 0.45f;

    /// <summary>Vanilla multiplies the scene by twice its lightmap; the 3D lights use the same scale.</summary>
    private const float Gain = 2f;

    private const float DisplayUnitsPerMetre = 100f;

    /// <summary>Lights outside every submarine are used within this many metres of the viewer.</summary>
    private const float OpenWaterReach = 30f;

    /// <param name="Clip">The room the light may reach, in submarine-local metres (min X, min Y, max X, max Y): its hull
    /// plus the hulls behind open doorways and gaps. Null reaches everywhere (carried lights).</param>
    internal readonly record struct Light(Vector3 Position, Vector3 Direction, Vector3 Colour, float Range, bool Spot, string Label = "",
        Vector4? Clip = null, bool CastsShadows = false, float Outer = ConeOuter, float Inner = ConeInner)
    {
        /// <summary><see cref="Clip"/>, or a box around everything when the light isn't confined to a room.</summary>
        internal Vector4 Room => Clip ?? NoClip;

        /// <summary>The cone's edge as sqrt(2 - 2 cos), the angle measure the shaders use (close to radians).</summary>
        internal float EdgeAngle => Chord(Outer);

        /// <summary>The cone's full-brightness core in the same measure.</summary>
        internal float CoreAngle => Chord(Inner);
    }

    private static readonly Vector4 NoClip = new(-1e5f, -1e5f, 1e5f, 1e5f);

    /// <summary>sqrt(2 - 2 cos): the chord on the unit circle, within 1% of the angle in radians up to 30 degrees.</summary>
    internal static float Chord(float cosine) => MathF.Sqrt(MathF.Max(2f - 2f * cosine, 0f));

    private static float Smoothstep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3 - 2 * t);
    }

    /// <summary>
    /// The spot cone at <paramref name="facing"/> (cosine to the light's aim), as the shaders compute it: a smoothstep in
    /// angle from the edge to the core, vanilla's cone texture profile. 1 for a point light.
    /// </summary>
    internal static float Cone(in Light light, float facing) =>
        !light.Spot ? 1f : facing <= 0f ? 0f : Smoothstep(light.EdgeAngle, light.CoreAngle, Chord(facing));

    /// <summary>A light's room box reaches this far past its hull walls, so the wall and deck faces 1 cm inside are lit.</summary>
    private const float ClipMargin = 0.05f;

    /// <summary>Strength of a lamp's 3D light against its light in vanilla's map (both on the lightmap's 2× scale).</summary>
    private const float LampGain = 1f;

    /// <summary>
    /// How many of the nearest screen and lamp glows are lit as 3D lights (the Real3DLightCount setting). The shader
    /// takes four per pass, so each four is another lighting pass. Farther glows only reach the props.
    /// </summary>
    internal int MaxSurfaceLights { get; set; } = 24;

    /// <summary>How far in front of the back wall a glow's light sits: about the face of a wall-mounted console.</summary>
    private const float SurfaceOffset = 0.55f;

    /// <summary>
    /// Strength of a glow's light against vanilla's sprite brightness. Kept low: the light sits right in front of
    /// its own console, whose faces (and the text displays beside it) already show the glow sprite.
    /// </summary>
    private const float SurfaceGain = 0.35f;

    /// <summary>Multiplier on <see cref="SurfaceGain"/> (the Real3DLightBrightness setting).</summary>
    internal float SurfaceBrightness { get; set; } = 1f;

    /// <summary>Multiplier on each glow light's reach (the Real3DLightRange setting).</summary>
    internal float SurfaceRange { get; set; } = 1f;

    /// <summary>Glows farther than this from the viewer (metres) don't become 3D lights (the Real3DLightDistance setting).</summary>
    internal float SurfaceDistance { get; set; } = RenderSettings.DefaultReal3DLightDistance;

    /// <summary>Flashlights, suit lamps and other body-attached lights shine in 3D; off, they stay in the flat lightmap.</summary>
    internal bool CarriedLightsEnabled { get; set; } = true;

    /// <summary>Reach of a glow's light: its sprite's size times this, kept within the limits below (metres).</summary>
    private const float SurfaceReachPerSize = 4f, MinSurfaceReach = 3.5f, MaxSurfaceReach = 9f;

    // Read every frame for every light: compiled accessors, so no boxing (see Accessor).
    private readonly Accessor<object?> lightSprite, deformableSprite;
    private readonly PropertyInfo paramsLightSprite;
    private readonly Accessor<Vector2> spriteScale, spriteSize;
    private readonly Accessor<float?> spriteAlpha;
    private readonly Accessor<float> lightRange;
    private readonly Accessor<bool> background;
    private readonly Action<object, SpriteBatch, object> drawSprite;
    private readonly Type hullType;
    private readonly Func<Vector2, object?> findHull;
    private readonly Accessor<Rectangle> hullRect, gapRect;
    private readonly Accessor<bool> gapRoomToRoom;
    private readonly Accessor<float> gapOpen;
    private readonly Accessor<object?> hullGaps, linkedTo;
    private readonly List<(object Source, Light Light, float Distance, bool Lamp)> surfaceCandidates = [];
    private readonly List<(object Params, object Sprite)> hiddenSprites = [];
    private readonly List<object> glowSources = [];
    private readonly List<Light> surface = [];

    /// <summary>
    /// Off (the default): screen and lamp glows reach the walls as a blurred glow layer (see ShipLighting).
    /// On: the nearest glows are also real 3D lights, and the walls get no glow layer.
    /// </summary>
    internal bool SurfaceLightsEnabled { get; set; }
    internal bool ShadowsEnabled { get; set; }

    /// <summary>Whether glow sprites are moved to their own layer; when false they stay in the stock lightmap.</summary>
    internal bool GlowLayer { get; set; }

    private readonly Accessor<bool> enabled;
    private readonly Accessor<object?> parentBody, overrideTexture, sourceParams;
    private readonly Accessor<Vector2> worldPosition, relativeOrigin;
    private readonly Accessor<float> rotation, range, brightness, paramsRotation;
    private readonly Accessor<Microsoft.Xna.Framework.Color> colour;

    /// <summary>
    /// Whether vanilla draws the light as a cone from one end (flashlight, diving suit, searchlight) rather than
    /// around its centre (every lamp, whose texture is a centred point-light gradient).
    /// </summary>
    private bool IsCone(object source) => overrideTexture.GetValue(source) is { } texture &&
        ((Vector2)relativeOrigin.GetValue(texture)!).X < ConeOriginLimit;
    private readonly Accessor<object?> parentSub, bodyUserData, controlled;
    private readonly Accessor<Vector2> subWorldPosition;
    private readonly Type itemType, limbType;
    private readonly MethodInfo rootOwner;
    private readonly Accessor<object?>? containerOf;
    private readonly Accessor<object?> limbCharacter;
    /// <summary>Each light owner's ToString, for the lights' names (built once, not every frame).</summary>
    private readonly Dictionary<object, string> ownerNames = new(ReferenceEqualityComparer.Instance);
    private readonly List<(object Source, Light Light, float Distance)> candidates = [];
    // Turret searchlights: the light sources of LightComponents on items with a Turret component (see TurretLights).
    // Each maps the light source to its turret item, so the turret cam can find its own gun's searchlight.
    private readonly Dictionary<object, object> turretLights = new(ReferenceEqualityComparer.Instance);
    private readonly Accessor<object?> itemList, itemComponents, componentLight;
    private readonly Type turretType, lightComponentType;
    private int turretScanFrame = int.MinValue, turretScanItems = -1, frame;
    // Each stationary light's room this frame (LampClip), shared by its beam and its surface light.
    private readonly Dictionary<object, Vector4?> lampClips = new(ReferenceEqualityComparer.Instance);
    private readonly List<object> suppressed = [];
    private readonly List<Light> active = [];

    internal ItemLights(Assembly game)
    {
        Type TypeOf(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
        PropertyInfo Prop(Type type, string name) => AccessTools.Property(type, name)
            ?? throw new MissingMemberException(type.FullName, name);
        FieldInfo Field(Type type, string name) => AccessTools.Field(type, name)
            ?? throw new MissingMemberException(type.FullName, name);

        Type source = TypeOf("Lights.LightSource");
        enabled = new(Field(source, "Enabled"));
        parentSub = new(Field(source, "ParentSub"));
        parentBody = new(Prop(source, "ParentBody"));
        worldPosition = new(Prop(source, "WorldPosition"));
        rotation = new(AccessTools.DeclaredProperty(source, "Rotation") ?? throw new MissingMemberException(source.FullName, "Rotation"));
        // A cone texture reaches past Range (vanilla scales it by the texture origin); use the drawn reach.
        range = new(Prop(source, "TextureRange"));
        colour = new(Prop(source, "Color"));
        brightness = new(Prop(source, "CurrentBrightness"));
        overrideTexture = new(Prop(source, "OverrideLightTexture"));
        relativeOrigin = new(Prop(TypeOf("Sprite"), "RelativeOrigin"));
        sourceParams = new(Prop(source, "LightSourceParams"));
        paramsRotation = new(Prop(TypeOf("Lights.LightSourceParams"), "RotationRad"));
        bodyUserData = new(Prop(TypeOf("PhysicsBody"), "UserData"));
        subWorldPosition = new(AccessTools.DeclaredProperty(TypeOf("Submarine"), "WorldPosition")
            ?? throw new MissingMemberException("Submarine", "WorldPosition"));
        controlled = new(Prop(TypeOf("Character"), "Controlled"));
        itemType = TypeOf("Item");
        limbType = TypeOf("Limb");
        rootOwner = AccessTools.Method(itemType, "GetRootInventoryOwner") ?? throw new MissingMethodException("Item", "GetRootInventoryOwner");
        // Optional: without it, lights on attachments keep the 2D aim.
        containerOf = AccessTools.Property(itemType, "Container") is { } container ? new(container) : null;
        limbCharacter = new(Field(limbType, "character"));
        lightSprite = new(Prop(source, "LightSprite"));
        // Private setter: the sprite is taken off only while the 3D lightmap renders (see HideSprites).
        paramsLightSprite = Prop(TypeOf("Lights.LightSourceParams"), "LightSprite");
        spriteScale = new(Prop(source, "SpriteScale"));
        spriteAlpha = new(Prop(source, "OverrideLightSpriteAlpha"));
        spriteSize = new(Field(TypeOf("Sprite"), "size"));
        deformableSprite = new(Prop(source, "DeformableLightSprite"));
        drawSprite = CompileDrawSprite(AccessTools.DeclaredMethod(source, "DrawSprite", [typeof(SpriteBatch), TypeOf("Camera")])
            ?? throw new MissingMethodException(source.FullName, "DrawSprite(SpriteBatch, Camera)"));
        lightRange = new(Prop(source, "Range"));
        background = new(Prop(source, "IsBackground"));
        hullType = TypeOf("Hull");
        Type gapType = TypeOf("Gap");
        findHull = CompileFindHull(AccessTools.Method(hullType, "FindHull", [typeof(Vector2), hullType, typeof(bool), typeof(bool)])
            ?? throw new MissingMethodException(hullType.FullName, "FindHull"), hullType);
        hullRect = new(Prop(hullType, "WorldRect"));
        hullGaps = new(Field(hullType, "ConnectedGaps"));
        gapRoomToRoom = new(Prop(gapType, "IsRoomToRoom"));
        gapOpen = new(Prop(gapType, "Open"));
        gapRect = new(Prop(gapType, "WorldRect"));
        linkedTo = new(Field(TypeOf("MapEntity"), "linkedTo"));
        itemList = new(Field(itemType, "ItemList"));
        itemComponents = new(Prop(itemType, "Components"));
        turretType = TypeOf("Items.Components.Turret");
        lightComponentType = TypeOf("Items.Components.LightComponent");
        componentLight = new(Prop(lightComponentType, "Light"));
    }

    /// <summary>
    /// Refreshes the set of turret-owned light sources: a searchlight is a LightComponent on an item that has a Turret
    /// component. Rescanned when the item count changes and every few seconds, not every frame.
    /// </summary>
    private void TurretLights()
    {
        var items = (IList)itemList.GetValue(null)!;
        if (items.Count == turretScanItems && frame - turretScanFrame < 300) { return; }
        turretScanItems = items.Count;
        turretScanFrame = frame;
        turretLights.Clear();
        foreach (object item in items)
        {
            if (itemComponents.GetValue(item) is not IList components) { continue; }
            bool turret = false;
            foreach (object component in components)
            {
                if (turretType.IsInstanceOfType(component)) { turret = true; break; }
            }
            if (!turret) { continue; }
            foreach (object component in components)
            {
                if (lightComponentType.IsInstanceOfType(component) && componentLight.GetValue(component) is { } light) { turretLights[light] = item; }
            }
        }
    }

    /// <summary>
    /// The room a stationary light fills (<see cref="RoomClip"/>), also for a lamp mounted just outside every room's
    /// box, such as a ceiling spotlight whose light sits in the ceiling: the room a little way along its beam, or else
    /// the room right beside it. Null only for a light with no room near it.
    /// </summary>
    private Vector4? LampClip(object source, Vector2 world, Vector2 origin, Vector2 direction, bool cone)
    {
        if (lampClips.TryGetValue(source, out Vector4? known)) { return known; }
        Vector4? clip = RoomClip(world, origin);
        if (clip is null && cone)
        {
            foreach (float step in LampProbe)
            {
                if ((clip = RoomClip(world + direction * step, origin)) is not null) { break; }
            }
        }
        if (clip is null)
        {
            foreach (float step in LampProbe)
            {
                foreach (Vector2 side in Sides)
                {
                    if ((clip = RoomClip(world + side * step, origin)) is not null) { break; }
                }
                if (clip is not null) { break; }
            }
        }
        lampClips[source] = clip;
        return clip;
    }

    /// <summary>How far, in display units, <see cref="LampClip"/> looks for a lamp's room: 0.25, 0.5 and 1 m.</summary>
    private static readonly float[] LampProbe = [25f, 50f, 100f];
    private static readonly Vector2[] Sides = [-Vector2.UnitY, Vector2.UnitY, -Vector2.UnitX, Vector2.UnitX];

    /// <summary>
    /// The box a stationary light may reach: its hull, grown to the hulls behind its open room-to-room gaps (doorways,
    /// open doors and hatches, the seams between hulls of one long corridor), in submarine-local metres.
    /// Vanilla's 2D light volumes stop at walls through their shadows; the 3D lights have none, so this stands in.
    /// </summary>
    /// <summary>How far a door or hatch frame reaches past its gap's rectangle, in metres.</summary>
    private const float GapDepth = 0.15f;

    private Vector4? RoomClip(Vector2 world, Vector2 origin)
    {
        if (findHull(world) is not { } hull) { return null; }
        Vector4 box = Metres((Rectangle)hullRect.GetValue(hull)!, origin);
        foreach (object gap in (IEnumerable)hullGaps.GetValue(hull)!)
        {
            if (!(bool)gapRoomToRoom.GetValue(gap)!) { continue; }
            // The door or hatch in the gap sits between the two hulls, outside both: the gap's own slab (a little
            // thicker, for the frame's depth) is lit from this side even while closed. The per-pixel facing test keeps
            // the light off the far face.
            Vector4 slab = Metres((Rectangle)gapRect.GetValue(gap)!, origin);
            bool vertical = slab.Z - slab.X < slab.W - slab.Y;
            slab += vertical ? new Vector4(-GapDepth, 0f, GapDepth, 0f) : new Vector4(0f, -GapDepth, 0f, GapDepth);
            box = new Vector4(MathF.Min(box.X, slab.X), MathF.Min(box.Y, slab.Y), MathF.Max(box.Z, slab.Z), MathF.Max(box.W, slab.W));
            if ((float)gapOpen.GetValue(gap)! <= 0.01f) { continue; }
            foreach (object linked in (IEnumerable)linkedTo.GetValue(gap)!)
            {
                if (ReferenceEquals(linked, hull) || !hullType.IsInstanceOfType(linked)) { continue; }
                Vector4 other = Metres((Rectangle)hullRect.GetValue(linked)!, origin);
                box = new Vector4(MathF.Min(box.X, other.X), MathF.Min(box.Y, other.Y), MathF.Max(box.Z, other.Z), MathF.Max(box.W, other.W));
            }
        }
        return box + new Vector4(-ClipMargin, -ClipMargin, ClipMargin, ClipMargin);

        // Barotrauma rectangles are anchored at their top-left corner, with Y up.
        static Vector4 Metres(Rectangle rect, Vector2 origin) => new Vector4(
            rect.X - origin.X, rect.Y - rect.Height - origin.Y, rect.Right - origin.X, rect.Y - origin.Y) / DisplayUnitsPerMetre;
    }

    /// <summary>
    /// Draws this frame's glow sprites (taken out of the stock lightmap by <see cref="Collect"/>) into the current
    /// target, through the given light camera. Call inside an additive SpriteBatch.Begin with the camera's transform.
    /// </summary>
    internal int DrawGlows(SpriteBatch batch, object camera)
    {
        foreach (object source in glowSources) { drawSprite(source, batch, camera); }
        return glowSources.Count;
    }

    /// <summary><c>Hull.FindHull(position, null, true, true)</c> without boxing its arguments.</summary>
    private static Func<Vector2, object?> CompileFindHull(MethodInfo method, Type hull)
    {
        var position = System.Linq.Expressions.Expression.Parameter(typeof(Vector2), "position");
        var call = System.Linq.Expressions.Expression.Call(method, position, System.Linq.Expressions.Expression.Constant(null, hull),
            System.Linq.Expressions.Expression.Constant(true), System.Linq.Expressions.Expression.Constant(true));
        return System.Linq.Expressions.Expression.Lambda<Func<Vector2, object?>>(
            System.Linq.Expressions.Expression.Convert(call, typeof(object)), position).Compile();
    }

    /// <summary><c>LightSource.DrawSprite(batch, camera)</c> without an argument array.</summary>
    private static Action<object, SpriteBatch, object> CompileDrawSprite(MethodInfo method)
    {
        var source = System.Linq.Expressions.Expression.Parameter(typeof(object), "source");
        var batch = System.Linq.Expressions.Expression.Parameter(typeof(SpriteBatch), "batch");
        var camera = System.Linq.Expressions.Expression.Parameter(typeof(object), "camera");
        var call = System.Linq.Expressions.Expression.Call(System.Linq.Expressions.Expression.Convert(source, method.DeclaringType!), method, batch,
            System.Linq.Expressions.Expression.Convert(camera, method.GetParameters()[1].ParameterType));
        return System.Linq.Expressions.Expression.Lambda<Action<object, SpriteBatch, object>>(call, source, batch, camera).Compile();
    }

    /// <summary>The owner's ToString, kept per owner so a light's name isn't rebuilt every frame.</summary>
    private string OwnerName(object? owner)
    {
        if (owner is null) { return "?"; }
        if (ownerNames.TryGetValue(owner, out string? name)) { return name; }
        if (ownerNames.Count > 1024) { ownerNames.Clear(); }
        return ownerNames[owner] = owner.ToString() ?? "?";
    }

    /// <summary>
    /// Screen and lamp glows near the viewer, lit as 3D lights in front of the wall they hang on. Vanilla draws
    /// them as flat sprites shaped like the screen, which the 3D view would copy onto the facing wall.
    /// </summary>
    internal IReadOnlyList<Light> Surface => surface;

    /// <summary>True when a body-attached or glow light reaches into <paramref name="box"/>.</summary>
    internal bool Reaches(BoundingBox box) => Reaches(active, box) || Reaches(surface, box);

    internal static bool Reaches(IReadOnlyList<Light> lights, BoundingBox box)
    {
        foreach (Light light in lights.Each())
        {
            if (Reaches(light, box, light.Range)) { return true; }
        }
        return false;
    }

    /// <summary>
    /// True when any of <paramref name="lights"/> can light (or shadow) part of the sphere: its room box and range as
    /// <see cref="Reaches(in Light, BoundingBox, float)"/>, and for a spot, its cone as the shaders draw it. Past the
    /// cone a spot gives nothing: past its edge for a room-clipped spot, past the spill (about 63°) for an unclipped one
    /// (carried lights, turret searchlights). An occluder outside that cone can't shadow anything inside it either.
    /// </summary>
    internal static bool ReachesSphere(IReadOnlyList<Light> lights, Vector3 centre, float radius)
    {
        foreach (Light light in lights.Each())
        {
            if (ReachesSphere(light, centre, radius)) { return true; }
        }
        return false;
    }

    internal static bool ReachesSphere(in Light light, Vector3 centre, float radius)
    {
        var box = new BoundingBox(centre - new Vector3(radius), centre + new Vector3(radius));
        if (!Reaches(light, box, light.Range)) { return false; }
        if (!light.Spot) { return true; }
        Vector3 toCentre = centre - light.Position;
        float distance = toCentre.Length();
        if (distance <= radius) { return true; }
        // Widest angle the shader lights, plus the angle the sphere subtends.
        float edge = MathF.Acos(light.Clip is null ? MathF.Min(SpillCos, light.Outer) : light.Outer);
        float spread = MathF.Asin(Math.Clamp(radius / distance, 0f, 1f));
        float facing = Vector3.Dot(toCentre / distance, light.Direction);
        return MathF.Acos(Math.Clamp(facing, -1f, 1f)) <= edge + spread;
    }

    internal static bool Reaches(in Light light, BoundingBox box, float range)
    {
        Vector4 room = light.Room;
        if (box.Max.X < room.X || box.Min.X > room.Z || box.Max.Y < room.Y || box.Min.Y > room.W) { return false; }
        Vector3 nearest = Vector3.Clamp(light.Position, box.Min, box.Max);
        return Vector3.DistanceSquared(nearest, light.Position) < range * range;
    }

    /// <summary>The 3D lights for this frame, nearest the viewer first.</summary>
    internal IReadOnlyList<Light> Active => active;

    /// <summary>
    /// Powered cone lights fixed to the submarine but outside every hull: turret searchlights, which stock turns
    /// with the barrel. They light the open water and rock, each with its own beam. The stock 2D pass keeps them.
    /// </summary>
    internal IReadOnlyList<Light> Exterior => exterior;
    private readonly List<Light> exterior = [];

    /// <summary>
    /// Every powered stationary light of the submarine with a range (lamps, emergency lights, lights on the hull's
    /// outside), whether or not it is a 3D light. The volumetric pass lights the water around the ones that sit in it,
    /// as vanilla's 2D water background shows their glow. They stay in the stock pass as well.
    /// </summary>
    internal IReadOnlyList<Light> Lamps => lamps;
    private readonly List<Light> lamps = [];

    internal bool Enabled { get; set; } = true;

    /// <summary>Lens and pointing direction of a posed held item in the last frame (see <c>EntitySprites.PosedLight</c>).</summary>
    internal Func<object, (Vector3 Lens, Vector3 Forward)?>? Posed { get; set; }

    /// <summary>
    /// The glow of the particles fired from a held item (weld flame, muzzle flash) in the last frame, as a point light.
    /// Vanilla lights the room with those particles through its lightmap, which they are kept out of in 3D.
    /// </summary>
    internal (Vector3 Position, Vector3 Colour, float Range)? Flash { get; set; }

    /// <summary>
    /// How a character's ragdoll was placed in 3D in the last frame (see <c>EntitySprites.PosedBody</c>), so a light on
    /// its body (a diving suit's helmet lamp, an unposed held item) shines from the posed model.
    /// </summary>
    internal Func<object, (Matrix Turn, float Depth)?>? Bodies { get; set; }

    /// <summary>
    /// The extra scene turn of a head limb whose head follows its player's look side to side in the last frame (see
    /// <c>EntitySprites.HeadTurn</c>), applied after <see cref="Bodies"/> so a helmet lamp turns with the head.
    /// </summary>
    internal Func<object, Matrix?>? HeadTurns { get; set; }

    /// <summary>Head position and look direction of the controlled character, in submarine-local metres.</summary>
    internal (Vector3 Head, Vector3 Forward)? Viewer { get; set; }

    /// <summary>
    /// Picks this frame's 3D lights from the stock light list and disables them for the stock pass.
    /// Call <see cref="Restore"/> once the pass has rendered so vanilla's own view still has them.
    /// </summary>
    internal void Collect(IEnumerable lights, object submarine, IReadOnlyDictionary<object, Vector2> origins)
    {
        active.Clear();
        candidates.Clear();
        surface.Clear();
        exterior.Clear();
        exteriorItems.Clear();
        searchlights.Clear();
        lamps.Clear();
        surfaceCandidates.Clear();
        glowSources.Clear();
        lampClips.Clear();
        if (!Enabled) { return; }
        frame++;
        TurretLights();
        Vector2 origin = (Vector2)subWorldPosition.GetValue(submarine)!;
        object? player = controlled.GetValue(null);
        Vector3 viewer = Viewer?.Head ?? Vector3.Zero;
        foreach (object source in lights)
        {
            if (!(bool)enabled.GetValue(source)!) { continue; }
            // Lights in open water (a diver's suit lamp and flashlight, glowing creatures) have no submarine.
            // They light the exterior rock, so take the ones near the viewer as well.
            object? sub = parentSub.GetValue(source);
            if (sub is not null && !origins.ContainsKey(sub)) { continue; }
            if (parentBody.GetValue(source) is not { } body)
            {
                if (sub is not null) { AddStationary(source, origin, viewer); }
                continue;
            }
            if (!CarriedLightsEnabled) { continue; }
            if (sub is null && Vector2.DistanceSquared(((Vector2)worldPosition.GetValue(source)! - origin) / DisplayUnitsPerMetre,
                new Vector2(viewer.X, viewer.Y)) > OpenWaterReach * OpenWaterReach) { continue; }
            Vector4 tint = ((Microsoft.Xna.Framework.Color)colour.GetValue(source)!).ToVector4();
            float level = (float)brightness.GetValue(source)! * tint.W;
            if (level <= 0.01f) { continue; }

            Vector2 local = ((Vector2)worldPosition.GetValue(source)! - origin) / DisplayUnitsPerMetre;
            object? sourceParameters = sourceParams.GetValue(source);
            float angle = (float)rotation.GetValue(source)! -
                (sourceParameters is null ? 0f : (float)paramsRotation.GetValue(sourceParameters)!);
            Vector3 direction = new(MathF.Cos(angle), MathF.Sin(angle), 0f);
            Vector3 position = new(local, 0f);
            object? userData = bodyUserData.GetValue(body);
            if (userData is not null && itemType.IsInstanceOfType(userData) && PosedHolder(userData) is { } posed)
            {
                // A held item posed in 3D shines from its lens along its barrel (the view model's for the player).
                // A light on an item inside it (a flashlight attachment on a gun) takes the held item's pose too.
                direction = posed.Forward;
                position = posed.Lens;
            }
            else if (Owner(userData) is { } owner && Bodies?.Invoke(owner) is { } posedBody)
            {
                // A light on a modelled character (a diving suit's helmet lamp follows the head limb): vanilla's own
                // position and aim, lifted onto the posed 3D body the same way its limbs are. The light comes from
                // the helmet on the model, aimed where the head faces, not from the camera.
                position = Vector3.Transform(new Vector3(local, posedBody.Depth), posedBody.Turn);
                Vector3 aim = Vector3.TransformNormal(direction, posedBody.Turn);
                // A head that follows its player's look also turns side to side (RenderSettings.HeadFollowsLook).
                if (userData is not null && HeadTurns?.Invoke(userData) is { } headTurn)
                {
                    position = Vector3.Transform(position, headTurn);
                    aim = Vector3.TransformNormal(aim, headTurn);
                }
                if (aim.LengthSquared() > 1e-8f) { direction = Vector3.Normalize(aim); }
                // The controlled character's own helmet lamp points where the player looks: the body only turns once
                // the view leaves its ±60° cone and never pitches, which left the lamp up to 60° off the view.
                if (limbType.IsInstanceOfType(userData) && player is not null && ReferenceEquals(owner, player) &&
                    Viewer is { } look && look.Forward.LengthSquared() > 1e-8f)
                {
                    direction = Vector3.Normalize(look.Forward);
                }
            }
            else if (Viewer is { } view && player is not null && ReferenceEquals(Owner(userData), player))
            {
                // Fallback without character models: from just below the eyes, along the view.
                // The controlled character's lights shine where the 3D camera looks, from just below the eyes.
                direction = view.Forward;
                position = view.Head + view.Forward * 0.25f - Vector3.UnitY * 0.12f;
            }
            bool spot = IsCone(source);
            var light = new Light(position, direction, new Vector3(tint.X, tint.Y, tint.Z) * level * Gain,
                (float)range.GetValue(source)! / DisplayUnitsPerMetre * (spot ? ConeReach : 1f), spot, OwnerName(userData),
                CastsShadows: userData is not null && itemType.IsInstanceOfType(userData) || spot);
            candidates.Add((source, light, Vector3.DistanceSquared(position, viewer)));
        }
        candidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        bool flash = CarriedLightsEnabled && Flash is { } glow && glow.Colour.LengthSquared() > 1e-4f;
        for (int i = 0; i < candidates.Count && i < ItemLightEffect.MaxLights - (flash ? 1 : 0); i++)
        {
            active.Add(candidates[i].Light);
            suppressed.Add(candidates[i].Source);
            enabled.SetValue(candidates[i].Source, false);
        }
        if (flash)
        {
            (Vector3 at, Vector3 tint, float reach) = Flash!.Value;
            active.Add(new Light(at, Vector3.UnitX, tint, reach, Spot: false, "muzzle glow"));
        }
        // Any beyond the shader's limit stay in the stock 2D pass.

        surfaceCandidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        for (int i = 0; i < surfaceCandidates.Count && i < MaxSurfaceLights; i++)
        {
            surface.Add(surfaceCandidates[i].Light);
            if (!surfaceCandidates[i].Lamp) { continue; }
            // Out of the stock pass, so its flat cone isn't drawn into the map as well. Lamps past the limit stay there.
            suppressed.Add(surfaceCandidates[i].Source);
            enabled.SetValue(surfaceCandidates[i].Source, false);
        }
    }

    /// <summary>
    /// A stationary light in the ship: a lamp, a console screen, an indicator.
    /// <list type="bullet">
    /// <item>Its glow sprite (a screen's image, a bulb's halo) comes out of the stock lightmap, whose shapes the walls
    /// would copy, and is redrawn on its own layer (<see cref="DrawGlows"/>).</item>
    /// <item>With 3D lights on, a lamp (a light with a range) becomes a 3D point or spot light confined to its room,
    /// and the nearest ones are taken out of the stock pass, so their flat cone no longer stretches across the
    /// room's depth. A screen with only a glow becomes a soft point light in front of it.</item>
    /// </list>
    /// </summary>
    /// <summary>A turret searchlight draws vanilla's same cone texture as every other spot light.</summary>
    internal const float SearchlightOuter = ConeOuter, SearchlightInner = ConeInner;

    /// <summary>Keeps a stationary cone light that sits outside every hull, such as a turret's searchlight.</summary>
    private void AddExterior(object source, Vector2 origin, Vector4 tint, float current)
    {
        // Only a turret's own light is a searchlight. Other cone lamps outside every room's box, such as an outpost's
        // ceiling spotlight mounted in the ceiling, are room lamps confined to the room they shine into (LampClip).
        if (!turretLights.TryGetValue(source, out object? item)) { return; }
        float level = current * tint.W;
        float reach = (float)range.GetValue(source)! / DisplayUnitsPerMetre;
        // Stock switches a searchlight only by its IsOn (the turret's toggle_light / set_light inputs) and the item's
        // condition, which clear the source's Enabled (Collect skips those) and its colour; neither reaches here.
        if (level <= 0.01f || reach < 1f || !IsCone(source)) { return; }
        Vector2 world = (Vector2)worldPosition.GetValue(source)!;
        object? parameters = sourceParams.GetValue(source);
        float angle = (float)rotation.GetValue(source)! - (parameters is null ? 0f : (float)paramsRotation.GetValue(parameters)!);
        // The cone matches the drawn beam (half brightness at 14 degrees, gone by 30). Its direction has Z exactly 0, which
        // tells the rock shader to test the cone in the simulation plane, as stock's 2D light does.
        var light = new Light(new Vector3((world - origin) / DisplayUnitsPerMetre, 0f),
            new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0f), new Vector3(tint.X, tint.Y, tint.Z) * level * Gain,
            reach * ConeReach, Spot: true, "searchlight", Outer: SearchlightOuter, Inner: SearchlightInner);
        // Recorded even when the light sits inside a room's box, so the turret cam still knows the light is on.
        searchlights[item] = light;
        if (RoomClip(world, origin) is not null) { return; }
        exterior.Add(light);
        exteriorItems.Add(item);
    }

    // This frame's lit searchlight of each turret item, and the turret item of each Exterior light.
    private readonly Dictionary<object, Light> searchlights = new(ReferenceEqualityComparer.Instance);
    private readonly List<object> exteriorItems = [];

    /// <summary>
    /// The turret's own searchlight this frame, or null when it has none or it is switched off, broken or dark.
    /// </summary>
    internal Light? Searchlight(object turretItem) =>
        searchlights.TryGetValue(turretItem, out Light light) ? light : null;

    /// <summary><see cref="Exterior"/> without the searchlight of <paramref name="turretItem"/>.</summary>
    internal void AddExteriorExcept(object? turretItem, List<Light> into)
    {
        for (int i = 0; i < exterior.Count; i++)
        {
            if (turretItem is null || !ReferenceEquals(exteriorItems[i], turretItem)) { into.Add(exterior[i]); }
        }
    }

    /// <summary>Records a powered stationary light for <see cref="Lamps"/>, at the depth lamps are drawn at.</summary>
    private void AddLamp(object source, Vector2 origin, Vector4 tint, float current)
    {
        float level = current * tint.W;
        float reach = (float)range.GetValue(source)! / DisplayUnitsPerMetre;
        if (level <= 0.01f || (float)lightRange.GetValue(source)! < 1f || (bool)background.GetValue(source)!) { return; }
        Vector2 world = (Vector2)worldPosition.GetValue(source)!;
        Vector2 local = (world - origin) / DisplayUnitsPerMetre;
        object? parameters = sourceParams.GetValue(source);
        float angle = (float)rotation.GetValue(source)! - (parameters is null ? 0f : (float)paramsRotation.GetValue(parameters)!);
        var direction = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        bool cone = IsCone(source);
        // Turret searchlights are in Exterior; skip them here so they aren't confined to a room they don't sit in.
        if (turretLights.ContainsKey(source) && cone && RoomClip(world, origin) is null) { return; }
        // The room clip keeps its beam or water glow out of the next room (lamps have no shadow map of their own).
        lamps.Add(new Light(new Vector3(local, -ShipInterior.HalfDepth + SurfaceOffset), new Vector3(direction, 0f),
            new Vector3(tint.X, tint.Y, tint.Z) * level * Gain, reach * (cone ? ConeReach : 1f), cone, "lamp",
            LampClip(source, world, origin, direction, cone)));
    }

    private void AddStationary(object source, Vector2 origin, Vector3 viewer)
    {
        Vector4 tint = ((Microsoft.Xna.Framework.Color)colour.GetValue(source)!).ToVector4();
        float current = (float)brightness.GetValue(source)!;
        object? sprite = GlowLayer ? lightSprite.GetValue(source) : null;
        float spriteLevel = current * ((float?)spriteAlpha.GetValue(source) ?? tint.W);
        bool glow = sprite is not null && deformableSprite.GetValue(source) is null && spriteLevel > 0.01f;
        if (glow)
        {
            object parameters = sourceParams.GetValue(source)!;
            hiddenSprites.Add((parameters, sprite!));
            paramsLightSprite.SetValue(parameters, null);
            glowSources.Add(source);
        }
        AddExterior(source, origin, tint, current);
        AddLamp(source, origin, tint, current);
        if ((!SurfaceLightsEnabled && !ShadowsEnabled) || SurfaceBrightness <= 0f) { return; }

        Vector2 world = (Vector2)worldPosition.GetValue(source)!;
        Vector2 local = (world - origin) / DisplayUnitsPerMetre;
        var position = new Vector3(local, -ShipInterior.HalfDepth + SurfaceOffset);
        float lampLevel = current * tint.W;
        bool lamp = (float)lightRange.GetValue(source)! >= 1f && lampLevel > 0.01f && !(bool)background.GetValue(source)!;
        Light light;
        if (lamp)
        {
            float reach = (float)range.GetValue(source)! / DisplayUnitsPerMetre * SurfaceRange;
            object? parameters = sourceParams.GetValue(source);
            float angle = (float)rotation.GetValue(source)! - (parameters is null ? 0f : (float)paramsRotation.GetValue(parameters)!);
            bool spot = IsCone(source);
            var direction = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            light = new Light(position, new Vector3(direction, 0f),
                new Vector3(tint.X, tint.Y, tint.Z) * lampLevel * Gain * LampGain * SurfaceBrightness, reach * (spot ? ConeReach : 1f), spot, "lamp",
                LampClip(source, world, origin, direction, spot), CastsShadows: true);
        }
        else if (glow && SurfaceLightsEnabled)
        {
            Vector2 size = (Vector2)spriteSize.GetValue(sprite!)! * (Vector2)spriteScale.GetValue(source)! / DisplayUnitsPerMetre;
            float reach = Math.Clamp(MathF.Max(MathF.Abs(size.X), MathF.Abs(size.Y)) * SurfaceReachPerSize, MinSurfaceReach, MaxSurfaceReach) *
                SurfaceRange;
            light = new Light(position, Vector3.UnitZ,
                new Vector3(tint.X, tint.Y, tint.Z) * spriteLevel * Gain * SurfaceGain * SurfaceBrightness, reach, Spot: false, "glow",
                RoomClip(world, origin));
        }
        else { return; }

        float distance = Vector3.Distance(position, viewer);
        if (distance > SurfaceDistance + light.Range) { return; }
        // On screen first: a light that can't reach anything in front of the viewer ranks as if four times as far,
        // so the count limit goes to the lights the camera can see.
        float rank = distance;
        if (Viewer is { } view && Vector3.Dot(position - view.Head, view.Forward) < -light.Range) { rank *= 4f; }
        surfaceCandidates.Add((source, light, rank, lamp));
    }

    internal void Clear()
    {
        active.Clear();
        surface.Clear();
        exterior.Clear();
        exteriorItems.Clear();
        searchlights.Clear();
        lamps.Clear();
    }

    internal void Restore()
    {
        foreach (object source in suppressed) { enabled.SetValue(source, true); }
        suppressed.Clear();
        foreach ((object parameters, object sprite) in hiddenSprites) { paramsLightSprite.SetValue(parameters, sprite); }
        hiddenSprites.Clear();
    }

    /// <summary>
    /// Light added at a point on the lightmap's 0–1 scale. With a surface normal, the light also falls off
    /// with the angle at which it hits the surface.
    /// </summary>
    internal Vector3 At(Vector3 point, Vector3? normal = null) => At(active, point, normal) + At(surface, point, normal);

    /// <summary>
    /// The 3D lights (carried and lamps) that reach a box, for shading a solid model per vertex with
    /// <see cref="At(List{Light}, Vector3, Vector3?)"/> without testing every light at every vertex.
    /// </summary>
    internal void Near(BoundingBox box, List<Light> into)
    {
        into.Clear();
        foreach (Light light in active) { if (Reaches(light, box, light.Range)) { into.Add(light); } }
        foreach (Light light in surface) { if (Reaches(light, box, light.Range)) { into.Add(light); } }
    }

    internal static Vector3 At(List<Light> lights, Vector3 point, Vector3? normal)
    {
        Vector3 total = Vector3.Zero;
        foreach (Light light in lights.Each())
        {
            Vector4 room = light.Room;
            if (point.X < room.X || point.X > room.Z || point.Y < room.Y || point.Y > room.W) { continue; }
            Vector3 toLight = light.Position - point;
            float distance = toLight.Length();
            float falloff = Falloff(light, distance);
            if (falloff <= 0f) { continue; }
            float cone = 1f;
            if (light.Spot)
            {
                float facing = distance > 1e-4f ? Vector3.Dot(-toLight / distance, light.Direction) : 1f;
                cone = Cone(light, facing);
                if (light.Clip is null)
                {
                    cone += (1f - cone) * Spill * Smoothstep(Chord(SpillCos), light.EdgeAngle, Chord(facing));
                }
            }
            float lambert = normal is Vector3 n ? MathF.Max(0f, Vector3.Dot(n, toLight) / MathF.Max(distance, 1e-4f)) : 1f;
            total += light.Colour * (falloff * cone * lambert / Gain);
        }
        return total;
    }

    internal string Describe() => $"{surface.Count} lamp and glow light(s) in 3D ({surface.Count(light => light.Label == "lamp")} lamps) of {surfaceCandidates.Count}. " + (active.Count == 0
        ? $"No body-attached lights in 3D ({candidates.Count} candidates)."
        : $"{active.Count} body-attached light(s) in 3D of {candidates.Count}: " + string.Join("; ", active.Select(light =>
            FormattableString.Invariant($"{light.Label} {(light.Spot ? "spot" : "point")} at ({light.Position.X:F2}, {light.Position.Y:F2}, {light.Position.Z:F2}) aim ({light.Direction.X:F2}, {light.Direction.Y:F2}, {light.Direction.Z:F2}) range {light.Range:F1} m colour {light.Colour.X:F2}/{light.Colour.Y:F2}/{light.Colour.Z:F2}"))));

    /// <summary>
    /// <c>:3d lighting sources</c>: every stock light within <paramref name="radius"/> metres of the viewer, and every
    /// light the controlled character carries, with its state and why <see cref="Collect"/> keeps or skips it.
    /// </summary>
    internal string DescribeSources(IEnumerable lights, object submarine, IReadOnlyDictionary<object, Vector2> origins, float radius = 5f)
    {
        Vector2 origin = (Vector2)subWorldPosition.GetValue(submarine)!;
        Vector3 viewer = Viewer?.Head ?? Vector3.Zero;
        object? player = controlled.GetValue(null);
        var lines = new List<string>();
        int total = 0;
        foreach (object source in lights)
        {
            total++;
            Vector2 local = ((Vector2)worldPosition.GetValue(source)! - origin) / DisplayUnitsPerMetre;
            float distance = Vector2.Distance(local, new Vector2(viewer.X, viewer.Y));
            object? body = parentBody.GetValue(source);
            object? userData = body is null ? null : bodyUserData.GetValue(body);
            bool owned = player is not null && ReferenceEquals(Owner(userData), player);
            if (distance > radius && !owned) { continue; }
            bool on = (bool)enabled.GetValue(source)!;
            object? sub = parentSub.GetValue(source);
            Vector4 tint = ((Microsoft.Xna.Framework.Color)colour.GetValue(source)!).ToVector4();
            float current = (float)brightness.GetValue(source)!;
            float level = current * tint.W;
            string verdict =
                !on ? "skipped: switched off (stock Enabled is false)"
                : sub is not null && !origins.ContainsKey(sub) ? "skipped: belongs to another submarine"
                : body is null ? (sub is null ? "skipped: no physics body and outside every submarine" : "stationary light, not carried")
                : !CarriedLightsEnabled ? "skipped: carried 3D lights are off"
                : sub is null && distance > OpenWaterReach ? "skipped: open water, too far from the viewer"
                : level <= 0.01f ? FormattableString.Invariant($"skipped: too dim (brightness {current:F2} × alpha {tint.W:F2})")
                : "3D candidate";
            lines.Add(FormattableString.Invariant(
                $"{userData?.ToString() ?? "(no body)"}{(owned ? " [yours]" : "")} {distance:F1} m away: enabled {on}, sub {(sub is null ? "none" : ReferenceEquals(sub, submarine) ? "main" : "other")}, brightness {current:F2}, colour {tint.X:F2}/{tint.Y:F2}/{tint.Z:F2}/{tint.W:F2}, range {(float)range.GetValue(source)! / DisplayUnitsPerMetre:F1} m, {(IsCone(source) ? "cone" : "point")} -> {verdict}"));
        }
        return lines.Count == 0
            ? $"No stock lights within {radius} m of the viewer or carried by the controlled character ({total} lights in all)."
            : $"{lines.Count} of {total} stock lights near the viewer or carried:" + Environment.NewLine + string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// The posed lens and aim of <paramref name="item"/> or, when it is not held itself, of the item it sits in
    /// (a flashlight attached to a gun), up a few container levels.
    /// </summary>
    private (Vector3 Lens, Vector3 Forward)? PosedHolder(object item)
    {
        if (Posed is not { } posed) { return null; }
        object? current = item;
        for (int depth = 0; depth < 4 && current is not null; depth++)
        {
            if (posed(current) is { } pose) { return pose; }
            current = containerOf?.GetValue(current);
        }
        return null;
    }

    private object? Owner(object? userData)
    {
        if (userData is null) { return null; }
        if (itemType.IsInstanceOfType(userData)) { return rootOwner.Invoke(userData, null); }
        if (limbType.IsInstanceOfType(userData)) { return limbCharacter.GetValue(userData); }
        return null;
    }
}
