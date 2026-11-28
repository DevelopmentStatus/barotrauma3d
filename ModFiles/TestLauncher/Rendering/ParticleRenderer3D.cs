using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Draws the stock particles (fire, smoke, sparks, muzzle flashes, explosions, blood, debris, tracers) in the 3D ship
/// view as billboards with their original textures, animation frames, colours and blend modes. The stock particle
/// manager spawns, moves, grows and fades them; this only reads the pool and draws it. Water particles inside the
/// main submarine are left to <see cref="WaterRenderer3D"/>.
/// <para>
/// The game has no depth for a particle, so one is chosen when it spawns and kept for its life. A particle that
/// is fired from a posed held item (a muzzle flash, a weld flame, the sparks where the beam hits) is placed along
/// that item's 3D barrel (see <see cref="MuzzleFrame"/>); the flame and flash at the muzzle follow it every frame.
/// Others that spawn next to the local player's head (a wound) are placed in the frame of the player's turned 3D
/// body. Others inside a hull spread across the room's depth by pool slot; outside, they stay near the hull's
/// centre line, where the turrets are.
/// </para>
/// <para>
/// Vanilla also lights the scene with these glowing particles by drawing them into its lightmap, which the 3D view
/// would paint onto the walls in their flat shape; they are kept out of it (see ShipLighting), and the glow of the
/// ones fired from a held item becomes a 3D point light instead (<see cref="Flash"/>).
/// </para>
/// </summary>
internal sealed class ParticleRenderer3D : IDisposable
{
    private const int MaxQuads = 4096;
    /// <summary>Spawned within this distance (metres, in the plane) of the local head: placed in the body's frame.</summary>
    private const float AttachRadius = 1.6f;
    /// <summary>Particles further than this from the eye (metres) are skipped.</summary>
    private static float DrawDistance => RenderSettings.ParticleRenderDistance;
    /// <summary>Sprites stretched further than this (length over width) turn along their 2D direction, not the screen.</summary>
    private const float StretchedAspect = 2.5f;
    private const float ExteriorJitter = 0.3f;
    /// <summary>Particles closer than this to the eye (metres) are fully faded; they fade in over their own radius.</summary>
    private const float NearFade = 0.15f;
    /// <summary>A particle spawned within this many metres of a muzzle follows it (flame, flash); farther ones only start on its line.</summary>
    private const float MuzzleFollow = 0.35f;
    /// <summary>Along a muzzle's 2D aim, a particle spawned up to this far ahead (metres) belongs to it: a welder's beam reaches 1.5 m.</summary>
    private const float MuzzleReach = 2.6f, MuzzleBehind = 0.3f, MuzzleWidth = 0.35f;
    /// <summary>Muzzle glow light: strength per unit of particle glow, cap, and reach (metres).</summary>
    private const float FlashGain = 0.6f, FlashMax = 1.6f, FlashRange = 3.5f;
    private static readonly string[] WaterNames = ["water", "bubble", "splash", "spatter", "drop"];

    private readonly FieldInfo manager, pool, count;
    private readonly FieldInfo prefab, drawPosition, size, colour, rotation, spriteIndex, animFrame, startDelay, hull, totalLife, life, multiplier, sprites;
    private readonly PropertyInfo name, blend, growTime, spriteTexture, spriteSource, spriteOrigin;
    private readonly PropertyInfo entitySubmarine, subDrawPosition, hiddenPosition, controlled, drawTarget, surface;
    private readonly FieldInfo position;
    private readonly int airTarget, waterTarget;
    private readonly Dictionary<string, int> names = [];
    private readonly FieldInfo animation;
    private readonly PropertyInfo direction;
    private readonly FieldInfo? sheetRects;
    private readonly Type? sheetType;
    private readonly float units;
    private readonly Dictionary<object, (bool Wet, bool Glow)> kinds = new(ReferenceEqualityComparer.Instance);
    private Dictionary<object, Placement> placements = new(ReferenceEqualityComparer.Instance);
    private Dictionary<object, Placement> nextPlacements = new(ReferenceEqualityComparer.Instance);
    private readonly List<Quad> quads = [];
    private VertexPositionColorTexture[] staging = new VertexPositionColorTexture[MaxQuads * 4];
    private DynamicVertexBuffer? vertices;
    private IndexBuffer? indices;
    private BasicEffect? effect;
    private int drawn, attached, skipped, atMuzzle;
    private readonly Dictionary<object, (Vector3 Position, Vector3 Colour, float Weight)> flashes = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The glow of the particles fired from the posed held item nearest the eye in the last frame (a weld flame and
    /// its sparks, a muzzle flash), as a point light in scene metres; null when none glowed.
    /// </summary>
    internal (Vector3 Position, Vector3 Colour, float Range)? Flash { get; private set; }

    internal bool Enabled { get; set; } = true;

    /// <param name="Turn">Maps a plane point at the particle's depth into the scene (the body's turn, a muzzle's map, or identity).</param>
    /// <param name="Muzzle">The held item whose muzzle the particle follows each frame; null when its map is fixed at spawn.</param>
    /// <param name="Fired">The held item it was fired from (its glow counts towards <see cref="Flash"/>).</param>
    private readonly record struct Placement(float Remaining, float Z, Matrix Turn, bool Attached, object? Muzzle = null, object? Fired = null);
    private readonly record struct Quad(Texture2D Texture, bool Glow, float Distance, Vector3 A, Vector3 B, Vector3 C, Vector3 D,
        Vector2 UvMin, Vector2 UvMax, Color Colour);

    internal ParticleRenderer3D(Assembly game)
    {
        Type TypeOf(string typeName) => game.GetType($"Barotrauma.{typeName}", throwOnError: true)!;
        Type managerType = TypeOf("Particles.ParticleManager");
        Type particleType = TypeOf("Particles.Particle");
        Type prefabType = TypeOf("Particles.ParticlePrefab");
        Type spriteType = TypeOf("Sprite");
        Type submarine = TypeOf("Submarine");
        Type character = TypeOf("Character");
        sheetType = game.GetType("Barotrauma.SpriteSheet");
        manager = Field(TypeOf("GameMain"), "ParticleManager");
        pool = Field(managerType, "particles");
        count = Field(managerType, "particleCount");
        prefab = Field(particleType, "prefab");
        drawPosition = Field(particleType, "drawPosition");
        size = Field(particleType, "size");
        colour = Field(particleType, "color");
        multiplier = Field(particleType, "ColorMultiplier");
        rotation = Field(particleType, "drawRotation");
        spriteIndex = Field(particleType, "spriteIndex");
        animFrame = Field(particleType, "animFrame");
        startDelay = Field(particleType, "startDelay");
        hull = Field(particleType, "currentHull");
        totalLife = Field(particleType, "totalLifeTime");
        life = Field(particleType, "lifeTime");
        name = Property(prefabType, "Name");
        sprites = Field(prefabType, "Sprites");
        blend = Property(prefabType, "BlendState");
        growTime = Property(prefabType, "GrowTime");
        spriteTexture = Property(spriteType, "Texture");
        spriteSource = Property(spriteType, "SourceRect");
        spriteOrigin = Property(spriteType, "Origin");
        sheetRects = sheetType is null ? null : AccessTools.Field(sheetType, "sourceRects");
        entitySubmarine = Property(TypeOf("Entity"), "Submarine");
        subDrawPosition = Property(submarine, "DrawPosition");
        hiddenPosition = Property(submarine, "HiddenSubPosition");
        position = Field(particleType, "position");
        drawTarget = Property(particleType, "DrawTarget");
        surface = Property(TypeOf("Hull"), "Surface");
        airTarget = Convert.ToInt32(Enum.Parse(drawTarget.PropertyType, "Air"));
        waterTarget = Convert.ToInt32(Enum.Parse(drawTarget.PropertyType, "Water"));
        controlled = Property(character, "Controlled");
        animation = Field(character, "AnimController");
        direction = Property(animation.FieldType, "Dir");
        units = (float)Field(TypeOf("Physics"), "DisplayToSimRation").GetRawConstantValue()!;
    }

    /// <summary>Draws this frame's particles, back to front, over the opaque scene (depth read, not written).</summary>
    /// <param name="player">The local body's head and view yaw, when it is modelled; null otherwise.</param>
    internal void Draw(GraphicsDevice graphics, Matrix view, Matrix projection, ShipLighting? lighting, object submarine, ShipLayout layout,
        (bool On, Vector3 Colour, float Start, float End) fog, PlayerViewState? player,
        IReadOnlyDictionary<object, MuzzleFrame>? muzzles = null)
    {
        drawn = attached = skipped = atMuzzle = 0;
        flashes.Clear();
        Flash = null;
        if (!Enabled || manager.GetValue(null) is not { } stock || pool.GetValue(stock) is not Array active)
        {
            placements.Clear();
            return;
        }
        Matrix inverse = Matrix.Invert(view);
        Vector3 eye = inverse.Translation;
        // Sub-relative stock positions sit around HiddenSubPosition; DrawPosition turns them into world positions.
        // The scene origin is the active interior's world position (DrawPosition + HiddenSubPosition).
        Vector2 origin = (Vector2)subDrawPosition.GetValue(submarine)! + (Vector2)hiddenPosition.GetValue(submarine)!;
        Matrix playerTurn = Matrix.Identity;
        if (player is { } body && controlled.GetValue(null) is { } localPlayer && animation.GetValue(localPlayer) is { } controller)
        {
            float facing = (float)direction.GetValue(controller)! < 0f ? MathHelper.Pi : 0f;
            playerTurn = Matrix.CreateTranslation(-body.Head.X, 0f, -body.Head.Z) * Matrix.CreateRotationY(facing - body.Yaw) *
                Matrix.CreateTranslation(body.Head.X, 0f, body.Head.Z);
        }

        quads.Clear();
        nextPlacements.Clear();
        names.Clear();
        int live = Math.Min((int)count.GetValue(stock)!, active.Length);
        for (int i = 0; i < live && quads.Count < MaxQuads; i++)
        {
            object? particle = active.GetValue(i);
            if (particle is null || (float)startDelay.GetValue(particle)! > 0f) { continue; }
            object entry = prefab.GetValue(particle)!;
            (bool wet, bool glow) = Kind(entry);
            object? room = hull.GetValue(particle);
            object? roomSub = room is null ? null : entitySubmarine.GetValue(room);
            // The water renderer draws the splashes and bubbles inside the active interior.
            if (wet && roomSub is not null && layout.Origins.ContainsKey(roomSub)) { continue; }
            if (sprites.GetValue(entry) is not IList { Count: > 0 } list) { continue; }
            // As vanilla: a particle draws only where its target is, in air or in water (outside, or below the
            // hull's surface). Explosions spawn both kinds, and the water kind is dark smoke.
            bool inWater = room is null || roomSub is not null && ((Vector2)position.GetValue(particle)!).Y < (float)surface.GetValue(room)!;
            int target = Convert.ToInt32(drawTarget.GetValue(particle));
            if ((target & (inWater ? waterTarget : airTarget)) == 0) { continue; }

            Vector2 world = (Vector2)drawPosition.GetValue(particle)! + (roomSub is null ? Vector2.Zero : (Vector2)subDrawPosition.GetValue(roomSub)!);
            Vector2 local = (world - origin) / units;
            float remaining = (float)life.GetValue(particle)!;
            float total = (float)totalLife.GetValue(particle)!;
            CaveWallVfx.ParticleAnchor? cave = CaveWallVfx.Anchor(particle);
            Matrix turn = Matrix.Identity;
            Vector3 centre;
            if (cave is not null)
            {
                float age = MathF.Max(0f, total - remaining);
                centre = new Vector3(local + cave.Offset, cave.Depth + cave.Drift * (age / (1f + age)));
            }
            else
            {
                if (!placements.TryGetValue(particle, out Placement place) || remaining > place.Remaining + 0.001f)
                {
                    place = Place(particle, local, room is not null, player, playerTurn, muzzles);
                }
                // At the muzzle: follow the item as it moves with the view, not where it was when the particle spawned.
                if (place.Muzzle is { } gun && muzzles is not null && muzzles.TryGetValue(gun, out MuzzleFrame frame))
                {
                    place = place with { Turn = frame.Map };
                }
                nextPlacements[particle] = place with { Remaining = remaining };
                if (place.Attached) { attached++; }
                if (place.Fired is not null) { atMuzzle++; }
                turn = place.Turn;
                centre = Vector3.Transform(new Vector3(local, place.Z), turn);
            }
            float distance = Vector3.Distance(eye, centre);
            if (distance > DrawDistance) { skipped++; continue; }

            object sprite = list[Math.Clamp((int)spriteIndex.GetValue(particle)!, 0, list.Count - 1)]!;
            if (spriteTexture.GetValue(sprite) is not Texture2D texture || texture.IsDisposed) { continue; }
            Rectangle source = (Rectangle)spriteSource.GetValue(sprite)!;
            if (sheetType is not null && sheetType.IsInstanceOfType(sprite) && sheetRects?.GetValue(sprite) is Rectangle[] frames && frames.Length > 0)
            {
                source = frames[Math.Clamp((int)animFrame.GetValue(particle)!, 0, frames.Length - 1)];
            }
            if (source.Width <= 0 || source.Height <= 0) { continue; }
            Vector2 pivot = (Vector2)spriteOrigin.GetValue(sprite)!;

            Vector2 scale = (Vector2)size.GetValue(particle)!;
            float grow = (float)growTime.GetValue(entry)!;
            if (grow > 0f && total - remaining < grow) { scale *= MathHelper.SmoothStep(0f, 1f, (total - remaining) / grow); }
            Vector4 tint = ((Color)colour.GetValue(particle)!).ToVector4() * (Vector4)multiplier.GetValue(particle)!;
            // Fade a billboard out as the eye gets inside it, so a large puff or shockwave at the camera does not
            // cover the whole view.
            float radius = MathF.Max(source.Width * scale.X, source.Height * scale.Y) / units * 0.5f;
            tint.W *= Math.Clamp((distance - NearFade) / MathF.Max(0.3f, radius), 0f, 1f);
            if (tint.W <= 0.004f) { continue; }
            // Glowing particles (fire, sparks, flashes) are emissive. The rest take the ship's light inside, and the
            // dim exterior outside.
            if (glow && cave is null && nextPlacements.TryGetValue(particle, out Placement fired) && fired.Fired is { } firedFrom)
            {
                float weight = MathF.Max(tint.X, MathF.Max(tint.Y, tint.Z)) * tint.W * Math.Clamp(radius / 0.2f, 0.2f, 1f);
                if (weight > 0.001f)
                {
                    var sum = flashes.GetValueOrDefault(firedFrom);
                    flashes[firedFrom] = (sum.Position + centre * weight, sum.Colour + new Vector3(tint.X, tint.Y, tint.Z) * tint.W * weight,
                        sum.Weight + weight);
                }
            }
            Vector3 shade = glow ? Vector3.One
                : room is not null && lighting is not null ? Vector3.Min(lighting.Shade(local), new Vector3(2f)) : new Vector3(0.45f);
            if (cave is not null) { shade = cave.Tint * 0.70f; }
            // As the stock draw: the textures are not premultiplied, the vertex colour is the particle colour scaled
            // by its alpha (all four channels), and the batch blends by source alpha (NonPremultiplied, or Additive).
            var vertex = new Vector4(new Vector3(tint.X, tint.Y, tint.Z) * shade, tint.W) * tint.W;

            // The stock sprite: screen Y points down, rotation is clockwise on screen.
            float angle = -(float)rotation.GetValue(particle)!;
            Vector2 along2 = new(MathF.Cos(angle), MathF.Sin(angle));
            float width = source.Width * scale.X, height = source.Height * scale.Y;
            Vector3 axisX, axisY;
            if (width > height * StretchedAspect)
            {
                // Tracers and sparks: the long side follows the particle's direction in 3D, turned to face the eye.
                axisX = SafeNormal(Vector3.TransformNormal(new Vector3(along2, 0f), turn), inverse.Right);
                axisY = SafeNormal(Vector3.Cross(eye - centre, axisX), inverse.Up);
            }
            else
            {
                axisX = inverse.Right * along2.X + inverse.Up * along2.Y;
                axisY = -inverse.Right * along2.Y + inverse.Up * along2.X;
            }
            Vector3 Corner(float px, float py) =>
                centre + axisX * ((px - pivot.X) * scale.X / units) - axisY * ((py - pivot.Y) * scale.Y / units);
            float w = source.Width, h = source.Height;
            string label = name.GetValue(entry) as string ?? "?";
            names[label] = names.GetValueOrDefault(label) + 1;
            quads.Add(new Quad(texture, glow, distance, Corner(0, h), Corner(w, h), Corner(w, 0), Corner(0, 0),
                new Vector2((float)source.Left / texture.Width, (float)source.Top / texture.Height),
                new Vector2((float)source.Right / texture.Width, (float)source.Bottom / texture.Height),
                new Color(Vector4.Clamp(vertex, Vector4.Zero, Vector4.One))));
        }
        (placements, nextPlacements) = (nextPlacements, placements);
        PickFlash(eye);
        if (quads.Count == 0) { return; }
        quads.Sort((a, b) => b.Distance.CompareTo(a.Distance));
        Submit(graphics, view, projection, fog);
    }

    private (bool Wet, bool Glow) Kind(object entry)
    {
        if (!kinds.TryGetValue(entry, out var kind))
        {
            string id = (name.GetValue(entry) as string ?? "").ToLowerInvariant();
            kind = (WaterNames.Any(id.Contains), blend.GetValue(entry)?.ToString() == "Additive");
            kinds.Add(entry, kind);
        }
        return kind;
    }

    /// <summary>The strongest muzzle glow, nearer ones first, as <see cref="Flash"/>.</summary>
    private void PickFlash(Vector3 eye)
    {
        float best = 0f;
        foreach ((Vector3 position, Vector3 colour, float weight) in flashes.Values)
        {
            Vector3 at = position / weight;
            float score = weight / (1f + Vector3.Distance(at, eye));
            if (score <= best) { continue; }
            best = score;
            Vector3 light = colour / weight * MathF.Min(weight, 4f) * FlashGain;
            float peak = MathF.Max(light.X, MathF.Max(light.Y, light.Z));
            if (peak > FlashMax) { light *= FlashMax / peak; }
            Flash = (at, light, FlashRange);
        }
    }

    private Placement Place(object particle, Vector2 local, bool inside, PlayerViewState? player, Matrix playerTurn,
        IReadOnlyDictionary<object, MuzzleFrame>? muzzles)
    {
        // Emitted by an item lying loose (a lit flare on the floor): at that item's depth, not spread across the room.
        if (inside && ItemParticleSource.FromLooseItem(particle))
        {
            return new Placement(0f, ItemParticleSource.LooseDepth, Matrix.Identity, false);
        }
        // Fired from a held item: along its 3D barrel, at the same distance from the muzzle as in the plane.
        if (muzzles is { Count: > 0 })
        {
            object? gun = null;
            MuzzleFrame chosen = default;
            float nearest = float.MaxValue;
            foreach ((object item, MuzzleFrame frame) in muzzles)
            {
                Vector2 offset = local - frame.Barrel;
                float ahead = Vector2.Dot(offset, frame.Along), aside = MathF.Abs(Vector2.Dot(offset, frame.Across));
                if (ahead < -MuzzleBehind || ahead > MuzzleReach || aside > MuzzleWidth + MathF.Max(0f, ahead) * 0.4f) { continue; }
                float distance = offset.Length();
                if (distance >= nearest) { continue; }
                (gun, chosen, nearest) = (item, frame, distance);
            }
            if (gun is not null)
            {
                return new Placement(0f, 0f, chosen.Map, true, nearest < MuzzleFollow ? gun : null, gun);
            }
        }
        if (player is { } body && Vector2.Distance(local, new Vector2(body.Head.X, body.Head.Y)) < AttachRadius)
        {
            return new Placement(0f, body.Head.Z, playerTurn, true);
        }
        // A stable value per pool slot, in [-1, 1].
        uint hash = (uint)RuntimeHelpers.GetHashCode(particle) * 2654435761u;
        float spread = (hash >> 8) / (float)(1 << 24) * 2f - 1f;
        float z = inside ? spread * MathF.Max(0.2f, ShipInterior.HalfDepth - 0.3f) : spread * ExteriorJitter;
        return new Placement(0f, z, Matrix.Identity, false);
    }

    private void Submit(GraphicsDevice graphics, Matrix view, Matrix projection, (bool On, Vector3 Colour, float Start, float End) fog)
    {
        for (int q = 0; q < quads.Count; q++)
        {
            Quad quad = quads[q];
            int v = q * 4;
            staging[v] = new(quad.A, quad.Colour, new Vector2(quad.UvMin.X, quad.UvMax.Y));
            staging[v + 1] = new(quad.B, quad.Colour, new Vector2(quad.UvMax.X, quad.UvMax.Y));
            staging[v + 2] = new(quad.C, quad.Colour, new Vector2(quad.UvMax.X, quad.UvMin.Y));
            staging[v + 3] = new(quad.D, quad.Colour, new Vector2(quad.UvMin.X, quad.UvMin.Y));
        }
        // Private buffers: the game's immediate-mode draws share and resize their own.
        vertices ??= new DynamicVertexBuffer(graphics, typeof(VertexPositionColorTexture), MaxQuads * 4, BufferUsage.WriteOnly);
        if (indices is null)
        {
            var pattern = new short[MaxQuads * 6];
            for (int q = 0; q < MaxQuads; q++)
            {
                short b = (short)(q * 4);
                int i = q * 6;
                (pattern[i], pattern[i + 1], pattern[i + 2], pattern[i + 3], pattern[i + 4], pattern[i + 5]) =
                    (b, (short)(b + 1), (short)(b + 2), b, (short)(b + 2), (short)(b + 3));
            }
            indices = new IndexBuffer(graphics, IndexElementSize.SixteenBits, pattern.Length, BufferUsage.WriteOnly);
            indices.SetData(pattern);
        }
        vertices.SetData(staging, 0, quads.Count * 4, SetDataOptions.Discard);
        effect ??= new BasicEffect(graphics) { TextureEnabled = true, VertexColorEnabled = true, LightingEnabled = false };
        effect.World = Matrix.Identity;
        effect.View = view;
        effect.Projection = projection;
        effect.FogEnabled = fog.On;
        effect.FogStart = fog.Start;
        effect.FogEnd = fog.End;
        graphics.DepthStencilState = DepthStencilState.DepthRead;
        graphics.RasterizerState = RasterizerState.CullNone;
        graphics.SamplerStates[0] = SamplerState.LinearClamp;
        graphics.SetVertexBuffer(vertices);
        graphics.Indices = indices;
        // Consecutive quads with the same texture and blend draw together; the order stays back to front.
        int start = 0;
        for (int q = 1; q <= quads.Count; q++)
        {
            if (q < quads.Count && ReferenceEquals(quads[q].Texture, quads[start].Texture) && quads[q].Glow == quads[start].Glow) { continue; }
            Quad first = quads[start];
            graphics.BlendState = first.Glow ? BlendState.Additive : BlendState.NonPremultiplied;
            // Fog fades glowing particles to nothing, and the others towards the fog colour.
            effect.FogColor = first.Glow ? Vector3.Zero : fog.Colour;
            effect.Texture = first.Texture;
            foreach (EffectPass pass in effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                graphics.DrawIndexedPrimitives(PrimitiveType.TriangleList, start * 4, 0, (q - start) * 2);
            }
            drawn += q - start;
            start = q;
        }
        graphics.BlendState = BlendState.Opaque;
        graphics.DepthStencilState = DepthStencilState.Default;
    }

    internal string Describe() => Enabled
        ? $"3D particles: {drawn} drawn last frame ({attached} attached, {atMuzzle} fired from a held item, {skipped} beyond {DrawDistance:F0} m)." +
          (Flash is { } flash ? FormattableString.Invariant($" Muzzle glow light at ({flash.Position.X:F2}, {flash.Position.Y:F2}, {flash.Position.Z:F2}).") : "")
        : "3D particles off.";

    /// <summary>The particle kinds drawn last frame, most numerous first.</summary>
    internal string List() => names.Count == 0 ? "No particles drawn last frame." :
        "Drawn last frame: " + string.Join(", ", names.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Key} ×{pair.Value}")) + ".";

    private static Vector3 SafeNormal(Vector3 value, Vector3 fallback) =>
        value.LengthSquared() > 1e-8f ? Vector3.Normalize(value) : fallback;

    private static FieldInfo Field(Type type, string fieldName) =>
        AccessTools.Field(type, fieldName) ?? throw new MissingMemberException(type.FullName, fieldName);

    private static PropertyInfo Property(Type type, string propertyName) =>
        AccessTools.Property(type, propertyName) ?? throw new MissingMemberException(type.FullName, propertyName);

    public void Dispose()
    {
        vertices?.Dispose();
        indices?.Dispose();
        effect?.Dispose();
    }
}
