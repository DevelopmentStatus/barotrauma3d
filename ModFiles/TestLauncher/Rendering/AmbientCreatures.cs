using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using static Barotrauma3D.Rendering.AmbientCreatureCatalog;

namespace Barotrauma3D.Rendering;

/// <summary>
/// The level's stock background creatures, swimming in the open water beside the swim lane instead of on a 2D parallax
/// layer. Schools spawn out of sight around the eye, school with simple boids steering, wander in depth inside the
/// stock depth band, steer clear of the 3D rock, and are drawn as camera-facing subdivided quads whose tails or bells
/// are animated on the vertices. Glow sprites are added on top; lightning flashes like vanilla. Client-only and
/// cosmetic: no physics, AI or networking.
/// </summary>
internal sealed class AmbientCreatures : IDisposable
{
    private const int MaxFish = 400;
    private const int Columns = 8, Rows = 2;
    private const int GridVertices = (Columns + 1) * (Rows + 1);
    private const int GridIndices = Columns * Rows * 6;
    private const float SpawnNear = 34f, SpawnFar = 55f, DespawnRadius = 78f, TeleportDistance = 60f;
    private const float SpawnInterval = 0.5f, FadeTime = 2.5f;
    private readonly Catalog catalog;
    private readonly List<School> schools = [];
    private readonly List<Fish> fish = [];
    private readonly Random random = new(4721);
    private readonly VertexPositionColorTexture[] vertices = new VertexPositionColorTexture[MaxFish * 2 * GridVertices];
    private readonly List<(float Distance, Fish Fish)> order = [];
    private readonly List<Run> bodyRuns = [], glowRuns = [];
    private readonly BasicEffect effect;
    private readonly DynamicVertexBuffer buffer;
    private readonly IndexBuffer indices;
    private Vector3? lastEye;
    private bool populated;
    private float? lastTime;
    private float spawnTimer;
    private int drawn, spawnRejects;

    internal AmbientCreatures(GraphicsDevice graphics, Catalog catalog)
    {
        this.catalog = catalog;
        effect = new BasicEffect(graphics)
        {
            TextureEnabled = true, VertexColorEnabled = true, LightingEnabled = false, World = Matrix.Identity,
            FogEnabled = true, FogColor = UnderwaterLook.Haze.ToVector3(),
        };
        buffer = new DynamicVertexBuffer(graphics, typeof(VertexPositionColorTexture), vertices.Length, BufferUsage.WriteOnly);
        var data = new ushort[MaxFish * 2 * GridIndices];
        for (int quad = 0, i = 0; quad < MaxFish * 2; quad++)
        {
            int start = quad * GridVertices;
            for (int y = 0; y < Rows; y++)
            for (int x = 0; x < Columns; x++)
            {
                int a = start + y * (Columns + 1) + x, b = a + 1, c = a + Columns + 1, d = c + 1;
                data[i++] = (ushort)a; data[i++] = (ushort)b; data[i++] = (ushort)c;
                data[i++] = (ushort)b; data[i++] = (ushort)d; data[i++] = (ushort)c;
            }
        }
        indices = new IndexBuffer(graphics, IndexElementSize.SixteenBits, data.Length, BufferUsage.WriteOnly);
        indices.SetData(data);
    }

    internal string Describe() => FormattableString.Invariant(
        $"Ambient creatures: {catalog.Note}. {schools.Count} schools, {fish.Count} creatures alive, {drawn} drawn last frame, {spawnRejects} spawn spots rejected by rock. Species: {string.Join(", ", catalog.Species.Select(s => $"{s.Name} ({s.Motion}, {s.Width:F1} m)"))}.");

    /// <param name="shipOrigin">The submarine's level position; creatures live in level space.</param>
    /// <param name="clearance">Open-water clearance in metres at a level point, or null while terrain is unavailable.</param>
    /// <param name="current">The level's water current in metres per second.</param>
    internal void Draw(GraphicsDevice graphics, Matrix view, Matrix projection, Vector2 shipOrigin, float time,
        IReadOnlyList<ItemLights.Light> lamps, Func<Vector3, float?> clearance, Vector2 current, float fogStart, float fogEnd)
    {
        drawn = 0;
        Matrix inverse = Matrix.Invert(view);
        Vector3 eye = inverse.Translation;
        Vector3 anchor = new(shipOrigin, 0f);
        Vector3 eyeLevel = eye + anchor;
        float step = lastTime is float previous ? Math.Clamp(time - previous, 0f, 0.1f) : 0f;
        lastTime = time;
        Simulate(step, time, eyeLevel, clearance, new Vector3(current, 0f));
        if (fish.Count == 0) { return; }

        var frustum = new BoundingFrustum(view * projection);
        order.Clear();
        foreach (Fish f in fish)
        {
            Vector3 local = f.Position - anchor;
            float distance = Vector3.Distance(local, eye);
            if (distance > fogEnd + 5f || f.Visibility <= 0.01f) { continue; }
            float radius = MathF.Max(f.Species.Body.Source.Width, f.Species.Body.Source.Height) * f.Species.MetresPerPixel;
            if (frustum.Contains(new BoundingSphere(local, radius)) == ContainmentType.Disjoint) { continue; }
            order.Add((distance, f));
        }
        if (order.Count == 0) { return; }
        // Back to front for alpha blending.
        order.Sort((a, b) => b.Distance.CompareTo(a.Distance));

        int quad = 0;
        bodyRuns.Clear();
        glowRuns.Clear();
        foreach ((float distance, Fish f) in order)
        {
            Frame(f, f.Position - anchor, eye, inverse, out Vector3 axisX, out Vector3 axisY);
            float light = Lamplight(f.Position - anchor, lamps);
            Vector3 tint = new Vector3(0.34f, 0.42f, 0.44f) + new Vector3(0.9f, 0.95f, 0.9f) * light;
            float alpha = f.Visibility * f.Flash;
            if (alpha <= 0.01f) { continue; }
            Color colour = new(Vector3.Min(tint, Vector3.One)) { A = (byte)(Math.Clamp(alpha, 0f, 1f) * 255f) };
            Emit(quad, f, f.Species.Body, f.Species.BodyOrigin, f.Position - anchor, axisX, axisY, colour);
            Append(bodyRuns, f.Species.Body.Texture, quad++);
            drawn++;
        }
        foreach ((float distance, Fish f) in order)
        {
            if (f.Species.Glow is not RoomSprite glow) { continue; }
            float strength = f.Visibility * f.Flash * MathF.Exp(-distance * 0.022f) *
                (f.Species.FlashInterval > 0f ? 1f : 0.75f + 0.25f * MathF.Sin(time * 1.3f + f.Seed));
            if (strength <= 0.01f) { continue; }
            Frame(f, f.Position - anchor, eye, inverse, out Vector3 axisX, out Vector3 axisY);
            Emit(quad, f, glow, f.Species.GlowOrigin, f.Position - anchor, axisX, axisY, new Color(new Vector3(Math.Min(strength, 1f))));
            Append(glowRuns, glow.Texture, quad++);
        }
        if (quad == 0) { return; }

        // A private buffer: the game's immediate-mode draws reuse the shared user buffers.
        buffer.SetData(vertices, 0, quad * GridVertices, SetDataOptions.Discard);
        SamplerState sampler = graphics.SamplerStates[0];
        graphics.SamplerStates[0] = SamplerState.LinearClamp;
        graphics.DepthStencilState = DepthStencilState.DepthRead;
        graphics.SetVertexBuffer(buffer);
        graphics.Indices = indices;
        effect.View = view;
        effect.Projection = projection;
        effect.FogColor = UnderwaterLook.Veil ??UnderwaterLook.Haze.ToVector3();
        effect.FogStart = fogStart;
        effect.FogEnd = fogEnd;
        try
        {
            // Stock textures are not premultiplied (vanilla draws them with NonPremultiplied).
            graphics.BlendState = BlendState.NonPremultiplied;
            effect.FogEnabled = true;
            DrawRuns(bodyRuns);
            // Glow sprites go into vanilla's light map; additive is the closest 3D equivalent.
            graphics.BlendState = BlendState.Additive;
            effect.FogEnabled = false;
            DrawRuns(glowRuns);
        }
        finally
        {
            graphics.SetVertexBuffer(null);
            graphics.SamplerStates[0] = sampler;
            graphics.BlendState = BlendState.Opaque;
            graphics.DepthStencilState = DepthStencilState.Default;
        }

        void DrawRuns(List<Run> runs)
        {
            foreach (Run run in runs)
            {
                if (run.Texture.IsDisposed) { continue; }
                effect.Texture = run.Texture;
                foreach (EffectPass pass in effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    graphics.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, run.First * GridIndices, run.Count * GridIndices / 3);
                }
            }
        }
    }

    private static void Append(List<Run> runs, Texture2D texture, int quad)
    {
        if (runs.Count > 0 && runs[^1].Texture == texture && runs[^1].First + runs[^1].Count == quad)
        {
            runs[^1] = runs[^1] with { Count = runs[^1].Count + 1 };
            return;
        }
        runs.Add(new Run(texture, quad, 1));
    }

    /// <summary>Upright, camera-facing axes (cylindrical billboard), turned toward the on-screen swimming direction.</summary>
    private static void Frame(Fish f, Vector3 local, Vector3 eye, Matrix camera, out Vector3 axisX, out Vector3 axisY)
    {
        Vector3 toEye = eye - local;
        toEye = toEye.LengthSquared() > 1e-6f ? Vector3.Normalize(toEye) : camera.Backward;
        Vector3 right = Vector3.Cross(Vector3.Up, toEye);
        right = right.LengthSquared() > 1e-4f ? Vector3.Normalize(right) : camera.Right;
        Vector3 up = Vector3.Cross(toEye, right);
        float vx = Vector3.Dot(f.Velocity, right), vy = Vector3.Dot(f.Velocity, up);
        // Only flip with some sideways speed, so creatures swimming up or down do not flicker.
        if (MathF.Abs(vx) > f.Species.Speed * 0.1f) { f.Flipped = f.Species.Flip && vx < 0f; }
        float rotation = 0f;
        if (f.Species.Rotate && vx * vx + vy * vy > 1e-6f)
        {
            float target = MathF.Atan2(vy, vx);
            if (f.Flipped) { target -= MathF.PI; }
            // Keep the turn smooth and the sprite from rolling upside down.
            target = MathHelper.WrapAngle(target);
            target = Math.Clamp(target, -1.1f, 1.1f);
            f.Rotation = target;
            rotation = target;
        }
        float cos = MathF.Cos(rotation), sin = MathF.Sin(rotation);
        axisX = right * cos + up * sin;
        axisY = -right * sin + up * cos;
    }

    private void Emit(int quad, Fish f, RoomSprite sprite, Vector2 origin, Vector3 centre, Vector3 axisX, Vector3 axisY, Color colour)
    {
        Rectangle source = sprite.Source;
        Texture2D texture = sprite.Texture;
        float width = source.Width * f.Species.MetresPerPixel, height = source.Height * f.Species.MetresPerPixel;
        float ox = origin.X / source.Width, oy = origin.Y / source.Height;
        float phase = f.Phase;
        int v = quad * GridVertices;
        for (int j = 0; j <= Rows; j++)
        for (int i = 0; i <= Columns; i++)
        {
            float u = i / (float)Columns, w = j / (float)Rows;
            float x = (u - ox) * width, y = (oy - w) * height;
            switch (f.Species.Motion)
            {
                case Motion.Swim:
                    // The sprites face right: the head stays put and the wave grows toward the tail.
                    float tail = (1f - u) * (1f - u);
                    y += MathF.Sin(phase - u * 4.5f) * 0.11f * height * tail;
                    x *= 1f - 0.03f * tail * MathF.Cos(phase - u * 4.5f);
                    break;
                case Motion.Pulse:
                    // Vanilla's inflate deformation: the bell or body breathes, more at the top.
                    float breathe = MathF.Sin(phase);
                    x *= 1f + 0.08f * breathe * (1f - w * 0.6f);
                    y *= 1f - 0.035f * breathe;
                    break;
                case Motion.Drift:
                    x += MathF.Sin(phase + w * 3f) * 0.012f * width;
                    y += MathF.Cos(phase * 0.8f + u * 3f) * 0.012f * height;
                    break;
            }
            if (f.Flipped) { x = -x; }
            vertices[v++] = new VertexPositionColorTexture(centre + axisX * x + axisY * y, colour,
                new Vector2((source.X + u * source.Width) / texture.Width, (source.Y + w * source.Height) / texture.Height));
        }
    }

    private static float Lamplight(Vector3 local, IReadOnlyList<ItemLights.Light> lamps)
    {
        float glow = 0f;
        foreach (ItemLights.Light lamp in lamps.Each())
        {
            Vector3 toLight = lamp.Position - local;
            float d = toLight.Length();
            float falloff = ItemLights.Falloff(lamp, d);
            if (falloff <= 0f) { continue; }
            float cone = 1f;
            if (lamp.Spot)
            {
                float facing = d > 1e-4f ? Vector3.Dot(-toLight / d, lamp.Direction) : 1f;
                cone = ItemLights.Cone(lamp, facing);
            }
            glow += falloff * cone * (lamp.Colour.X + lamp.Colour.Y + lamp.Colour.Z) / 3f;
        }
        return MathF.Min(glow, 1.5f);
    }

    private void Simulate(float dt, float time, Vector3 eye, Func<Vector3, float?> clearance, Vector3 current)
    {
        if (catalog.Species.Length == 0 || catalog.Schools == 0) { return; }
        bool teleported = lastEye is Vector3 last && Vector2.Distance(Flat(last), Flat(eye)) > TeleportDistance;
        // Prepopulate on the first frames (once the rock can be queried) and after a camera teleport.
        bool prepopulate = !populated || teleported;
        lastEye = eye;
        if (teleported)
        {
            schools.Clear();
            fish.Clear();
        }

        // Retire schools left far behind; they fade out first so nothing pops.
        foreach (School school in schools)
        {
            school.Leaving |= Vector2.Distance(Flat(school.Centre), Flat(eye)) > DespawnRadius;
        }
        fish.RemoveAll(f => f.School.Leaving && f.Visibility <= 0f);
        schools.RemoveAll(s => s.Leaving && s.Members.All(m => m.Visibility <= 0f));

        spawnTimer -= dt;
        if (prepopulate || spawnTimer <= 0f)
        {
            spawnTimer = SpawnInterval;
            int attempts = prepopulate ? catalog.Schools * 6 : 4;
            for (int i = 0; i < attempts && schools.Count(s => !s.Leaving) < catalog.Schools && fish.Count < MaxFish; i++)
            {
                if (TrySpawn(eye, prepopulate, clearance) && !prepopulate) { break; }
            }
            populated |= schools.Count > 0;
        }
        if (dt <= 0f) { return; }

        foreach (School school in schools)
        {
            Vector3 centre = Vector3.Zero, velocity = Vector3.Zero;
            foreach (Fish member in school.Members)
            {
                centre += member.Position;
                velocity += member.Velocity;
            }
            school.Centre = centre / school.Members.Count;
            school.Velocity = velocity / school.Members.Count;
        }
        foreach (Fish f in fish) { Steer(f, dt, time, clearance, current); }
    }

    private bool TrySpawn(Vector3 eye, bool anywhere, Func<Vector3, float?> clearance)
    {
        Species? species = PickSpecies();
        if (species is null) { return false; }
        float angle = random.NextSingle() * MathHelper.TwoPi;
        float near = anywhere ? 8f : SpawnNear;
        float reach = near + random.NextSingle() * (SpawnFar - near);
        float side = random.Next(2) == 0 ? -1f : 1f;
        float offset = Lerp(species.MinOffset, species.MaxOffset, random.NextSingle());
        Vector3 centre = new(eye.X + MathF.Cos(angle) * reach, eye.Y + MathF.Sin(angle) * reach, side * offset);
        float need = species.Motion == Motion.Drift ? 2f : MathF.Max(2f, species.Width);
        if (clearance(centre) is not float room || room < need)
        {
            spawnRejects++;
            return false;
        }

        int count = random.Next(species.SwarmMin, species.SwarmMax + 1);
        count = Math.Min(count, MaxFish - fish.Count);
        if (count <= 0) { return false; }
        var school = new School(species, side) { Centre = centre };
        float heading = random.NextSingle() * MathHelper.TwoPi;
        Vector3 cruise = new Vector3(MathF.Cos(heading), MathF.Sin(heading) * 0.35f, 0f) * species.Speed;
        for (int n = 0; n < count; n++)
        {
            Vector3 position = centre;
            if (n > 0)
            {
                Vector3 scatter = RandomInSphere() * species.SwarmRadius;
                scatter.Z *= 0.5f;
                Vector3 candidate = centre + scatter;
                if (clearance(candidate) is > 1f) { position = candidate; }
            }
            var f = new Fish(species, school, position, random.NextSingle() * 1000f)
            {
                Velocity = cruise + RandomInSphere() * species.Speed * 0.3f,
                Phase = random.NextSingle() * MathHelper.TwoPi,
                WanderZPhase = random.NextSingle() * MathHelper.TwoPi,
                CheckTimer = random.NextSingle() * 0.3f,
                FlashTimer = random.NextSingle() * species.FlashInterval,
                // Prepopulated creatures start visible; new arrivals fade in out of the fog.
                Visibility = anywhere ? 1f : 0f,
            };
            school.Members.Add(f);
            fish.Add(f);
        }
        schools.Add(school);
        return true;
    }

    private Species? PickSpecies()
    {
        float total = 0f;
        foreach (Species s in catalog.Species) { if (Available(s)) { total += s.Commonness; } }
        if (total <= 0f) { return null; }
        float pick = random.NextSingle() * total;
        foreach (Species s in catalog.Species)
        {
            if (!Available(s)) { continue; }
            pick -= s.Commonness;
            if (pick <= 0f) { return s; }
        }
        return null;

        bool Available(Species s) => fish.Count(f => f.Species == s) < s.MaxCount;
    }

    private void Steer(Fish f, float dt, float time, Func<Vector3, float?> clearance, Vector3 current)
    {
        Species s = f.Species;
        School school = f.School;
        float speed = MathF.Max(s.Speed, 0.05f);

        // Wander: the heading drifts on smooth noise, scaled by the stock wander amount.
        Vector2 flat = new(f.Velocity.X, f.Velocity.Y);
        if (flat.LengthSquared() < 1e-6f) { flat = new Vector2(speed, 0f); }
        float turn = (MathF.Sin(time * 0.37f + f.Seed) + MathF.Sin(time * 0.71f + f.Seed * 1.7f) * 0.5f) *
            Math.Clamp(s.Wander * 2f, 0f, 1.2f);
        float c = MathF.Cos(turn * dt), si = MathF.Sin(turn * dt);
        flat = new Vector2(flat.X * c - flat.Y * si, flat.X * si + flat.Y * c);
        Vector3 desired = new(Vector2.Normalize(flat) * speed, 0f);

        if (school.Members.Count > 1)
        {
            // Cohesion past the swarm radius, alignment by the stock cohesion, separation by body width.
            Vector3 toCentre = school.Centre - f.Position;
            float distance = toCentre.Length();
            float radius = MathF.Max(s.SwarmRadius, s.Width);
            if (distance > radius) { desired += toCentre / distance * MathF.Min(distance / radius - 1f, 1.5f) * speed; }
            desired += (school.Velocity - f.Velocity) * s.Cohesion;
            float spacing = MathF.Max(s.Width * 0.8f, 0.3f);
            foreach (Fish other in school.Members)
            {
                if (other == f) { continue; }
                Vector3 away = f.Position - other.Position;
                float d = away.Length();
                if (d > 1e-4f && d < spacing) { desired += away / d * (1f - d / spacing) * speed * 1.5f; }
            }
        }

        // Depth wander like vanilla's WanderZAmount, held inside the species' depth band on its side of the lane.
        f.WanderZPhase += (random.NextSingle() * 2f - 1f) * s.WanderZ * dt * 60f;
        desired.Z = MathF.Sin(f.WanderZPhase) * speed * 0.4f;
        float depth = f.Position.Z * school.Side;
        if (depth < s.MinOffset) { desired.Z += school.Side * (s.MinOffset - depth) * 0.5f; }
        else if (depth > s.MaxOffset) { desired.Z -= school.Side * (depth - s.MaxOffset) * 0.5f; }

        // Obstacle avoidance against the 3D rock, a few times a second per creature.
        f.CheckTimer -= dt;
        if (f.CheckTimer <= 0f)
        {
            f.CheckTimer = 0.3f;
            f.Avoid = Vector3.Zero;
            Vector3 heading = f.Velocity.LengthSquared() > 1e-6f ? Vector3.Normalize(f.Velocity) : Vector3.UnitX;
            float margin = MathF.Max(2.5f, s.Motion == Motion.Drift ? 2.5f : s.Width);
            Vector3 probe = f.Position + heading * (2f + speed * 1.5f);
            float? ahead = clearance(probe), here = clearance(f.Position);
            float worst = MathF.Min(ahead ?? margin, here ?? margin);
            if (worst < margin)
            {
                Vector3 point = (here ?? margin) < (ahead ?? margin) ? f.Position : probe;
                Vector3 gradient = new(
                    (clearance(point + Vector3.UnitX) ?? 0f) - (clearance(point - Vector3.UnitX) ?? 0f),
                    (clearance(point + Vector3.UnitY) ?? 0f) - (clearance(point - Vector3.UnitY) ?? 0f),
                    (clearance(point + Vector3.UnitZ) ?? 0f) - (clearance(point - Vector3.UnitZ) ?? 0f));
                if (gradient.LengthSquared() > 1e-6f)
                {
                    f.Avoid = Vector3.Normalize(gradient) * speed * 3f * Math.Clamp(1f - worst / margin, 0.2f, 1f);
                }
            }
        }
        desired += f.Avoid;

        // Exponential smoothing for gradual turns, then a speed clamp.
        f.Velocity = Vector3.Lerp(f.Velocity, desired, 1f - MathF.Exp(-dt * 1.2f));
        float length = f.Velocity.Length();
        float max = speed * 1.6f, min = speed * 0.25f;
        if (length > max) { f.Velocity *= max / length; }
        else if (length < min && length > 1e-6f) { f.Velocity *= min / length; }
        f.Position += (f.Velocity + current * 0.5f) * dt;

        float rate = s.Motion switch
        {
            Motion.Swim => 3.5f + 5f * Math.Clamp(length / speed, 0f, 2f),
            Motion.Pulse => 2.6f,
            _ => 0.5f,
        };
        f.Phase += rate * dt;

        if (s.FlashInterval > 0f)
        {
            f.FlashTimer -= dt;
            if (f.FlashTimer > 0f) { f.Flash = 0f; }
            else
            {
                // Vanilla: a half-sine over the flash duration with a flicker on top.
                float flicker = 0.55f + 0.45f * MathF.Sin(time * 31f + f.Seed) * MathF.Sin(time * 13f);
                f.Flash = Math.Clamp(MathF.Sin(-f.FlashTimer / s.FlashDuration * MathF.PI) * flicker, 0f, 1f);
                if (f.FlashTimer < -s.FlashDuration) { f.FlashTimer = s.FlashInterval; }
            }
        }

        float fadeTarget = school.Leaving ? 0f : 1f;
        f.Visibility = Math.Clamp(f.Visibility + MathF.Sign(fadeTarget - f.Visibility) * dt / FadeTime, 0f, 1f);
    }

    private Vector3 RandomInSphere()
    {
        while (true)
        {
            Vector3 p = new(random.NextSingle() * 2f - 1f, random.NextSingle() * 2f - 1f, random.NextSingle() * 2f - 1f);
            if (p.LengthSquared() <= 1f) { return p; }
        }
    }

    private static Vector2 Flat(Vector3 p) => new(p.X, p.Y);
    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    public void Dispose()
    {
        buffer.Dispose();
        indices.Dispose();
        effect.Dispose();
    }

    private readonly record struct Run(Texture2D Texture, int First, int Count);

    private sealed class School(Species species, float side)
    {
        internal Species Species { get; } = species;
        /// <summary>Which side of the swim lane the school lives on: -1 behind the level plane, +1 in front.</summary>
        internal float Side { get; } = side;
        internal List<Fish> Members { get; } = [];
        internal Vector3 Centre { get; set; }
        internal Vector3 Velocity { get; set; }
        internal bool Leaving { get; set; }
    }

    private sealed class Fish(Species species, School school, Vector3 position, float seed)
    {
        internal Species Species { get; } = species;
        internal School School { get; } = school;
        internal float Seed { get; } = seed;
        internal Vector3 Position { get; set; } = position;
        internal Vector3 Velocity { get; set; }
        internal Vector3 Avoid { get; set; }
        internal float Phase { get; set; }
        internal float WanderZPhase { get; set; }
        internal float CheckTimer { get; set; }
        internal float FlashTimer { get; set; }
        internal float Flash { get; set; } = 1f;
        internal float Visibility { get; set; }
        internal float Rotation { get; set; }
        internal bool Flipped { get; set; }
    }
}
