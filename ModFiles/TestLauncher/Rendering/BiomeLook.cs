using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>Shape of the 3D rock relief around the stock level outline.</summary>
internal enum TerrainRelief
{
    /// <summary>Warped buttresses, ridged crags and fine roughness: the original recipe, used for modded biomes.</summary>
    Classic,
    /// <summary>Smooth ice-carved masses with vertical fluting and scalloped hollows.</summary>
    Glacial,
    /// <summary>Sharp ridge crests crowded with lumpy reef mounds.</summary>
    Reef,
    /// <summary>Stacked flat-topped shelves and mesas.</summary>
    Terraced,
    /// <summary>Huge smooth swells broken by sparse needle spikes.</summary>
    Abyssal,
    /// <summary>Pillow-lava lobes and vertical chimney pillars.</summary>
    Volcanic,
    /// <summary>Strongly warped, folded organic forms.</summary>
    Alien,
}

/// <summary>Relative chance of each plant type in <see cref="ExteriorTerrain"/>'s flora (1 = the original mix).</summary>
internal readonly record struct FloraMix(float Grass, float Kelp, float Coral, float Sponge, float Bulb, float Mushroom = 0f,
    float Tubeworm = 0f);

/// <summary>
/// Per-biome open-water look for the exterior: water haze, light from above and below, caustics, rock and silt
/// albedo, how fast red fades with distance, the tint of stock background cards, glowing rock veins, and which plants grow in which colours.
/// Vanilla biomes are tuned by hand from their stock textures and level colours; other biomes take their hue
/// from the level's <c>BackgroundTextureColor</c> and <c>AmbientLightColor</c>.
/// </summary>
internal sealed record BiomeLook(
    string Id,
    Color Haze,
    Vector3 AmbientTop,
    Vector3 AmbientBottom,
    float Caustics,
    Vector3 Stone,
    Vector3 Sediment,
    Color CardTint,
    float Veins,
    Vector3 VeinColour,
    FloraMix Flora,
    (Vector3 Low, Vector3 High) Grass,
    Vector3[] Coral,
    (Vector3 A, Vector3 B) Sponge,
    Vector3[] Glow,
    float RedAbsorption = 0.9f,
    TerrainRelief Relief = TerrainRelief.Classic,
    float Frost = 0f,
    float WallGlow = 0f,
    float WallDetail = 0.8f,
    float ParticleStrength = 1f)
{
    /// <summary>The level's stock water particle texture (<c>GenerationParams.WaterParticles</c>): the biome's atmosphere.</summary>
    internal Texture2D? Particles { get; init; }

    /// <summary>Stock <c>WaterParticleScale</c>: texture scale, 1 = one texel per display unit.</summary>
    internal float ParticleScale { get; init; } = 1f;

    /// <summary>Stock <c>WaterParticleColor</c>, alpha folded into the colour.</summary>
    internal Color ParticleColor { get; init; } = Color.White;

    /// <summary>The level's stock wall texture (<c>GenerationParams.WallSprite</c>), drawn on the rock like the 2D walls.</summary>
    internal Texture2D? Wall { get; init; }

    /// <summary>Average colour of <see cref="Wall"/>, so the shader can use it as detail around 1.</summary>
    internal Vector3 WallAverage { get; init; } = new(0.05f);

    /// <summary>
    /// Cold Caverns: closest to Europa's ice shell. Icy blue water with sunlit caustics, frosted rock, pale silt,
    /// sparse growth and colonies of feathered tubeworms on the walls.
    /// </summary>
    internal static readonly BiomeLook ColdCaverns = new("coldcaverns",
        new Color(3, 11, 17), new(0.29f, 0.43f, 0.50f), new(0.020f, 0.040f, 0.055f), 0.55f,
        new(0.52f, 0.58f, 0.62f), new(0.46f, 0.48f, 0.48f), new Color(82, 104, 108), 0f, Vector3.Zero,
        new FloraMix(0.2f, 0.1f, 0.25f, 0.4f, 0.5f, 0f, 2.2f),
        (new(0.22f, 0.32f, 0.30f), new(0.34f, 0.42f, 0.40f)),
        [new(0.60f, 0.70f, 0.74f), new(0.48f, 0.60f, 0.68f), new(0.70f, 0.74f, 0.76f)],
        (new(0.55f, 0.60f, 0.62f), new(0.42f, 0.50f, 0.56f)),
        [new(0.35f, 0.95f, 0.95f), new(0.30f, 0.65f, 1.00f)],
        Relief: TerrainRelief.Glacial, Frost: 0.8f);

    /// <summary>
    /// Europan Ridge: rocky pack ice dotted with flora. Green water, frost-patched ridges and fractured ice slabs,
    /// with reef growth, kelp, orange-red coral and a few tubeworms.
    /// </summary>
    internal static readonly BiomeLook EuropanRidge = new("europanridge",
        new Color(3, 13, 10), new(0.27f, 0.46f, 0.36f), new(0.018f, 0.045f, 0.032f), 0.45f,
        new(0.44f, 0.48f, 0.40f), new(0.40f, 0.40f, 0.30f), new Color(78, 106, 84), 0f, Vector3.Zero,
        new FloraMix(1.2f, 1.3f, 1.3f, 0.8f, 0.6f, 0.15f, 0.5f),
        (new(0.24f, 0.34f, 0.15f), new(0.36f, 0.38f, 0.17f)),
        [new(0.70f, 0.30f, 0.16f), new(0.74f, 0.46f, 0.16f), new(0.62f, 0.22f, 0.18f), new(0.40f, 0.55f, 0.30f)],
        (new(0.62f, 0.52f, 0.20f), new(0.55f, 0.36f, 0.22f)),
        [new(0.55f, 1.00f, 0.40f), new(0.35f, 0.95f, 0.85f)],
        Relief: TerrainRelief.Reef, Frost: 0.35f);

    /// <summary>Aphotic Plateau: dim olive water, faint caustics, ochre rock with sponges and mushroom-like growth.</summary>
    internal static readonly BiomeLook AphoticPlateau = new("theaphoticplateau",
        new Color(8, 8, 4), new(0.25f, 0.25f, 0.15f), new(0.030f, 0.026f, 0.012f), 0.12f,
        new(0.50f, 0.45f, 0.36f), new(0.46f, 0.40f, 0.28f), new Color(100, 92, 64), 0f, Vector3.Zero,
        // The developers describe the plateau by its mushroom gardens.
        new FloraMix(0.6f, 0.15f, 0.5f, 1.4f, 0.8f, 2.2f),
        (new(0.30f, 0.30f, 0.12f), new(0.42f, 0.38f, 0.16f)),
        [new(0.62f, 0.48f, 0.22f), new(0.55f, 0.36f, 0.20f), new(0.72f, 0.62f, 0.42f), new(0.48f, 0.40f, 0.30f)],
        (new(0.66f, 0.54f, 0.22f), new(0.58f, 0.40f, 0.22f)),
        [new(0.85f, 0.90f, 0.35f), new(0.95f, 0.70f, 0.30f)],
        Relief: TerrainRelief.Terraced);

    /// <summary>The Great Sea: dark steel-blue open water, almost no surface light, spiky grey rock and cold glows.</summary>
    internal static readonly BiomeLook GreatSea = new("thegreatsea",
        new Color(4, 7, 10), new(0.20f, 0.26f, 0.31f), new(0.014f, 0.020f, 0.028f), 0.08f,
        new(0.40f, 0.42f, 0.45f), new(0.36f, 0.37f, 0.38f), new Color(84, 92, 104), 0f, Vector3.Zero,
        new FloraMix(0.15f, 0.1f, 0.5f, 0.4f, 1.4f),
        (new(0.22f, 0.26f, 0.28f), new(0.32f, 0.36f, 0.38f)),
        [new(0.30f, 0.32f, 0.36f), new(0.46f, 0.48f, 0.54f), new(0.56f, 0.52f, 0.62f)],
        (new(0.42f, 0.44f, 0.48f), new(0.34f, 0.36f, 0.42f)),
        [new(0.75f, 0.85f, 1.00f), new(0.40f, 0.60f, 1.00f), new(0.70f, 0.45f, 1.00f)],
        Relief: TerrainRelief.Abyssal, Frost: 0.1f);

    /// <summary>Hydrothermal Wastes: murky orange water lit from below, black ashy rock with glowing lava veins.</summary>
    internal static readonly BiomeLook HydrothermalWastes = new("hydrothermalwastes",
        new Color(26, 11, 4), new(0.40f, 0.22f, 0.11f), new(0.16f, 0.06f, 0.02f), 0f,
        new(0.42f, 0.34f, 0.30f), new(0.36f, 0.28f, 0.22f), new Color(150, 92, 58), 0f, new(1.00f, 0.38f, 0.08f),
        new FloraMix(0.05f, 0f, 0.6f, 0.3f, 0.5f),
        (new(0.30f, 0.18f, 0.10f), new(0.42f, 0.26f, 0.14f)),
        [new(0.50f, 0.24f, 0.16f), new(0.66f, 0.56f, 0.44f), new(0.40f, 0.20f, 0.18f)],
        (new(0.55f, 0.32f, 0.20f), new(0.40f, 0.22f, 0.16f)),
        [new(1.00f, 0.45f, 0.15f), new(1.00f, 0.25f, 0.10f)],
        // Warm water: distance shouldn't strip the red out of lava glow and turn it green.
        // Its particle texture is the rising light shafts and murk the 2D view is known for.
        RedAbsorption: 0.1f, Relief: TerrainRelief.Volcanic, WallGlow: 2.2f, WallDetail: 1f, ParticleStrength: 1.6f);

    /// <summary>The end zone: violet gloom over the wastes' rock, with faint violet veins and few living things.</summary>
    internal static readonly BiomeLook EndZone = new("endzone",
        new Color(7, 4, 13), new(0.21f, 0.15f, 0.30f), new(0.030f, 0.015f, 0.050f), 0f,
        new(0.32f, 0.28f, 0.34f), new(0.28f, 0.24f, 0.30f), new Color(88, 72, 112), 0f, new(0.70f, 0.25f, 1.00f),
        new FloraMix(0f, 0f, 0.3f, 0.2f, 1.5f, 0.4f),
        (new(0.24f, 0.20f, 0.30f), new(0.34f, 0.28f, 0.40f)),
        [new(0.40f, 0.30f, 0.50f), new(0.30f, 0.24f, 0.36f)],
        (new(0.36f, 0.30f, 0.42f), new(0.28f, 0.24f, 0.34f)),
        [new(0.70f, 0.45f, 1.00f), new(1.00f, 0.40f, 0.80f)],
        RedAbsorption: 0.3f, Relief: TerrainRelief.Alien, WallGlow: 1.2f);

    /// <summary>The look in use. Set when an exterior level loads; Cold Caverns until then.</summary>
    internal static BiomeLook Current { get; set; } = ColdCaverns;

    private static readonly Dictionary<string, BiomeLook> Vanilla = new[]
        { ColdCaverns, EuropanRidge, AphoticPlateau, GreatSea, HydrothermalWastes, EndZone }
        .ToDictionary(look => look.Id, StringComparer.OrdinalIgnoreCase);

    /// <summary>The look for a loaded <c>Barotrauma.Level</c>: its biome's tuned look, or one derived from its colours.</summary>
    internal static BiomeLook For(object level)
    {
        string? biome = BiomeId(level);
        object? parameters = Member(level, "GenerationParams");
        BiomeLook look = biome is not null && Vanilla.TryGetValue(biome, out BiomeLook? tuned) ? tuned
            : parameters is not null && Member(parameters, "BackgroundTextureColor") is Color background
                ? Derived(biome ?? "unknown", background, Member(parameters, "AmbientLightColor") as Color? ?? background)
                : ColdCaverns with { Id = biome ?? "unknown" };
        if (parameters is null) { return look; }
        // Reading Sprite.Texture loads it; this runs on the main thread when the exterior level is read.
        if (Member(parameters, "WallSprite") is { } sprite && Member(sprite, "Texture") is Texture2D { IsDisposed: false } wall)
        {
            look = look with { Wall = wall, WallAverage = Average(wall) };
        }
        if (Member(parameters, "WaterParticles") is { } particles &&
            Member(particles, "Texture") is Texture2D { IsDisposed: false } speckle)
        {
            Color tint = Member(parameters, "WaterParticleColor") as Color? ?? Color.White;
            look = look with
            {
                Particles = speckle,
                ParticleScale = Member(parameters, "WaterParticleScale") as float? ?? 1f,
                ParticleColor = new Color(tint.ToVector3() * (tint.A / 255f)),
            };
        }
        return look;
    }

    private static readonly Dictionary<Texture2D, Vector3> Averages = new(ReferenceEqualityComparer.Instance);

    /// <summary>Mean colour of opaque texels, sampled on a sparse grid. Falls back to dark grey if unreadable.</summary>
    private static Vector3 Average(Texture2D texture)
    {
        if (Averages.TryGetValue(texture, out Vector3 known)) { return known; }
        Vector3 result = new(0.05f);
        if (texture.Format == SurfaceFormat.Color)
        {
            try
            {
                var texels = new Color[texture.Width * texture.Height];
                texture.GetData(texels);
                Vector3 sum = Vector3.Zero;
                int count = 0;
                for (int i = 0; i < texels.Length; i += 7)
                {
                    if (texels[i].A < 128) { continue; }
                    sum += texels[i].ToVector3();
                    count++;
                }
                if (count > 0) { result = sum / count; }
            }
            catch (Exception error) { TestLog.Write($"Wall texture average unavailable: {error.Message}"); }
        }
        Averages[texture] = result;
        return result;
    }

    private static string? BiomeId(object level)
    {
        object? data = Member(level, "LevelData");
        object? biome = data is null ? null : Member(data, "Biome");
        return biome is null ? null : Member(biome, "Identifier")?.ToString();
    }

    /// <summary>Recolours the Cold Caverns look toward a modded biome's level colours, keeping its brightness.</summary>
    private static BiomeLook Derived(string id, Color background, Color ambient)
    {
        Vector3 hue = background.ToVector3(), light = ambient.ToVector3();
        BiomeLook basis = ColdCaverns;
        return basis with
        {
            Id = id,
            Relief = TerrainRelief.Classic,
            Haze = new Color(Recolour(basis.Haze.ToVector3(), hue, 0.8f)),
            AmbientTop = Recolour(basis.AmbientTop, light, 0.6f),
            AmbientBottom = Recolour(basis.AmbientBottom, light, 0.6f),
            Stone = Recolour(basis.Stone, hue, 0.35f),
            Sediment = Recolour(basis.Sediment, hue, 0.3f),
            CardTint = new Color(Recolour(basis.CardTint.ToVector3(), hue, 0.6f)),
        };
    }

    private static float Luma(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

    /// <summary>Moves <paramref name="colour"/> toward the hue of <paramref name="source"/> at the same luma.</summary>
    private static Vector3 Recolour(Vector3 colour, Vector3 source, float amount)
    {
        float from = Luma(source);
        if (from < 1e-4f) { return colour; }
        Vector3 target = Vector3.Clamp(source * (Luma(colour) / from), Vector3.Zero, Vector3.One);
        return Vector3.Lerp(colour, target, amount);
    }

    private static object? Member(object target, string name)
    {
        Type type = target.GetType();
        return AccessTools.Property(type, name)?.GetValue(target) ?? AccessTools.Field(type, name)?.GetValue(target);
    }

    public override string ToString() => $"{Id} ({Relief}{(Wall is null ? ", no wall texture" : $", wall {Wall.Width}px")})";
}
