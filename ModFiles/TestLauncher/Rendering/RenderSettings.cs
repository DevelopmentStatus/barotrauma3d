#if WORKSHOP
using Barotrauma3D.Workshop;
#endif

namespace Barotrauma3D.Rendering;

/// <summary>
/// Rendering options from the mod's settings (Settings → Mod Settings → Barotrauma 3D).
/// The test launcher has no settings service; its <c>lighting set</c> debug command fills <see cref="Overrides"/> instead.
/// Values are read every frame, so changes apply without reloading the ship.
/// </summary>
internal static class RenderSettings
{
    internal const string Real3DLightsName = "Real3DLights", Real3DLightBrightnessName = "Real3DLightBrightness",
        Real3DLightRangeName = "Real3DLightRange", Real3DLightCountName = "Real3DLightCount",
        Real3DLightDistanceName = "Real3DLightDistance",
        GlowLayerBrightnessName = "GlowLayerBrightness", GlowLayerSpreadName = "GlowLayerSpread",
        CarriedLights3DName = "CarriedLights3D",
        LightShadowsName = "LightShadows", LightShadowSoftnessName = "LightShadowSoftness",
        ShadowLightCountName = "ShadowLightCount", ShadowDistanceName = "ShadowDistance",
        FirstPersonFovName = "FirstPersonFov", ThirdPersonFovName = "ThirdPersonFov", SwimmingFovName = "SwimmingFov",
        FirstPersonIkName = "FirstPersonIK", FirstPersonLookClampName = "FirstPersonLookClamp",
        PeriscopeTerrainGapName = "PeriscopeTerrainGap", CrosshairName = "Crosshair", AllowMultiplayerName = "AllowMultiplayer";

    internal const string UnderwaterBrightnessName = "UnderwaterBrightness", WaterFogDensityName = "WaterFogDensity",
        UnderwaterDistortionName = "UnderwaterDistortion";
    internal const float DefaultUnderwaterBrightness = 0.4f, MinUnderwaterBrightness = 0.05f, MaxUnderwaterBrightness = 1f;
    internal const float DefaultWaterFogDensity = 1f, MinWaterFogDensity = 1f, MaxWaterFogDensity = 3f;
    internal const float DefaultUnderwaterDistortion = 1f, MinUnderwaterDistortion = 0f, MaxUnderwaterDistortion = 2f;

    internal const string UnlitSurfaceLightName = "UnlitSurfaceLight", UnlitWaterLightName = "UnlitWaterLight",
        WaterLampScatterName = "WaterLampScatter",
        WaterLayerBrightnessName = "WaterLayerBrightness";
    internal const float DefaultUnlitSurfaceLight = 0.3f, MinUnlitSurfaceLight = 0f, MaxUnlitSurfaceLight = 1.5f;
    internal const float DefaultUnlitWaterLight = 0.25f, MinUnlitWaterLight = 0f, MaxUnlitWaterLight = 1.5f;

    /// <summary>
    /// Brightness of the water where no lamp shines: the biome's haze and fog colour and its drifting particle
    /// layers. Stock's light map leaves open water near black, so the default is low; lamps light the murk up to
    /// full brightness regardless. 1 is each biome's tuned haze at full strength.
    /// </summary>
    internal static float UnlitWaterLight => Float(UnlitWaterLightName,
        DefaultUnlitWaterLight, MinUnlitWaterLight, MaxUnlitWaterLight);
    internal const float DefaultWaterLampScatter = 1f, MinWaterLampScatter = 0f, MaxWaterLampScatter = 3f;
    internal const float DefaultWaterLayerBrightness = 1f, MinWaterLayerBrightness = 0f, MaxWaterLayerBrightness = 3f;

    /// <summary>
    /// How much of the biome's ambient light (from the surface above and the depths below, and caustics) reaches
    /// rock and background scenery outside the submarine. The water itself (haze, fog, particle layers) keeps its
    /// brightness, so unlit surfaces read as dark shapes against it until a lamp lights them. Lamps, glowing plants
    /// and lava are unaffected. 1 is each biome's tuned look at full strength.
    /// </summary>
    internal static float UnlitSurfaceLight => Float(UnlitSurfaceLightName,
        DefaultUnlitSurfaceLight, MinUnlitSurfaceLight, MaxUnlitSurfaceLight);

    /// <summary>How strongly lamps light up the suspended murk and particle layers, and the visible beam of a searchlight.</summary>
    internal static float WaterLampScatter => Float(WaterLampScatterName,
        DefaultWaterLampScatter, MinWaterLampScatter, MaxWaterLampScatter);

    /// <summary>Multiplier on the biome's water particle layers (the Hydrothermal Wastes' light shafts, for example).</summary>
    internal static float WaterLayerBrightness => Float(WaterLayerBrightnessName,
        DefaultWaterLayerBrightness, MinWaterLayerBrightness, MaxWaterLayerBrightness);

    internal static string DescribeWater() => FormattableString.Invariant(
        $"Unlit surface light {UnlitSurfaceLight:F2}, unlit water light {UnlitWaterLight:F2}, lamp scatter {WaterLampScatter:F2}, particle layers {WaterLayerBrightness:F2}, fog density {WaterFogDensity:F2}, underwater brightness {UnderwaterBrightness:P0}.");

    internal static float UnderwaterBrightness => Float(UnderwaterBrightnessName,
        DefaultUnderwaterBrightness, MinUnderwaterBrightness, MaxUnderwaterBrightness);
    internal static float WaterFogDensity => Float(WaterFogDensityName, DefaultWaterFogDensity, MinWaterFogDensity, MaxWaterFogDensity);
    internal static float UnderwaterDistortion => Float(UnderwaterDistortionName,
        DefaultUnderwaterDistortion, MinUnderwaterDistortion, MaxUnderwaterDistortion);

    /// <summary>Vertical field of view (degrees) of the first-person camera.</summary>
    internal static float FirstPersonFov => Float(FirstPersonFovName, 65f, 40f, 110f);

    /// <summary>Vertical field of view (degrees) of the third-person camera.</summary>
    internal static float ThirdPersonFov => Float(ThirdPersonFovName, 65f, 30f, 100f);

    /// <summary>First-person field of view (degrees) while swimming at full speed; third person widens by the same amount.</summary>
    internal static float SwimmingFov => Float(SwimmingFovName, 72f, 40f, 120f);

    /// <summary>
    /// Periscope view: how far the camera keeps from rock in front of the hull, as a fraction of how far out the stock
    /// zoom wants it. It is also the radius of the sphere swept to find that rock, so a larger gap reacts earlier.
    /// </summary>
    internal static float PeriscopeTerrainGap => Float(PeriscopeTerrainGapName, 0.1f, 0f, 0.5f);

    /// <summary>Use custom held-item poses and arm IK for the local player in both camera views.</summary>
    internal static bool FirstPersonIk => Bool(FirstPersonIkName, true);

    internal static bool FirstPersonLookClamp => Bool(FirstPersonLookClampName, true);

    /// <summary>Draw the centre crosshair while the mouse is captured.</summary>
    internal static bool Crosshair => Bool(CrosshairName, true);

    /// <summary>
    /// Allow the 3D view and controls while connected to a server (also when hosting from the menu, which joins a
    /// local dedicated server). Off keeps multiplayer rounds in stock 2D.
    /// </summary>
    internal static bool AllowMultiplayer => Bool(AllowMultiplayerName, true);

    internal const string CharacterRenderDistanceName = "CharacterRenderDistance", ItemRenderDistanceName = "ItemRenderDistance",
        ParticleRenderDistanceName = "ParticleRenderDistance";
    internal const float DefaultCharacterRenderDistance = 150f, MinCharacterRenderDistance = 20f, MaxCharacterRenderDistance = 400f;
    internal const float DefaultItemRenderDistance = 40f, MinItemRenderDistance = 20f, MaxItemRenderDistance = 150f;
    internal const float DefaultParticleRenderDistance = 90f, MinParticleRenderDistance = 20f, MaxParticleRenderDistance = 300f;

    /// <summary>
    /// How far (metres) crew and creatures stay drawn. Inside the submarine there is no fog to hide them, so this used
    /// to be the 55 m terrain fog distance, which made people pop out at the far end of long subs.
    /// </summary>
    internal static float CharacterRenderDistance => Float(CharacterRenderDistanceName,
        DefaultCharacterRenderDistance, MinCharacterRenderDistance, MaxCharacterRenderDistance);

    /// <summary>
    /// Half-width (metres) of the box around the camera in which items and their sprites are drawn and animated;
    /// the box's half-height is half this. Static items are still frustum and room culled inside it.
    /// Not used by the periscope, which sizes its box from the view.
    /// </summary>
    internal static float ItemRenderDistance => Float(ItemRenderDistanceName,
        DefaultItemRenderDistance, MinItemRenderDistance, MaxItemRenderDistance);

    /// <summary>How far (metres) from the eye 3D particles (sparks, bubbles, smoke puffs, muzzle flashes) are drawn.</summary>
    internal static float ParticleRenderDistance => Float(ParticleRenderDistanceName,
        DefaultParticleRenderDistance, MinParticleRenderDistance, MaxParticleRenderDistance);

    internal static string DescribeDistances() => FormattableString.Invariant(
        $"Render distances: characters {CharacterRenderDistance:F0} m, items {ItemRenderDistance:F0} m, particles {ParticleRenderDistance:F0} m.");

    /// <summary>Test launcher values by setting name; the Workshop settings win when they are loaded.</summary>
    internal static readonly Dictionary<string, float> Overrides = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Off (the default): screen and lamp glows light the walls through a blurred glow layer.
    /// On: the nearest glows are real 3D lights instead (see <see cref="ItemLights.SurfaceLightsEnabled"/>).
    /// </summary>
    internal static bool Real3DLights => Bool(Real3DLightsName, false);

    /// <summary>Multiplier on the real 3D glow lights' brightness.</summary>
    internal static float Real3DLightBrightness => Float(Real3DLightBrightnessName, 1f, 0f, 3f);

    /// <summary>Multiplier on how far each real 3D glow light reaches.</summary>
    internal static float Real3DLightRange => Float(Real3DLightRangeName, 1f, 0.25f, 2f);

    /// <summary>
    /// How many glows become real 3D lights, those on screen and nearest first. Each four is one more lighting pass
    /// over the surfaces they reach.
    /// </summary>
    internal static int Real3DLightCount => (int)MathF.Round(Float(Real3DLightCountName, 64f, 4f, 128f));

    /// <summary>How far from the viewer (metres) a glow can be and still become a real 3D light.</summary>
    internal static float Real3DLightDistance => Float(Real3DLightDistanceName, DefaultReal3DLightDistance, 5f, MaxReal3DLightDistance);
    internal const float DefaultReal3DLightDistance = 80f, MaxReal3DLightDistance = 300f;

    /// <summary>Multiplier on the glow layer's light on the walls.</summary>
    internal static float GlowLayerBrightness => Float(GlowLayerBrightnessName, 1f, 0f, 3f);

    /// <summary>How far the glow layer spreads a glow, in metres (the blur's sigma).</summary>
    internal static float GlowLayerSpread => Float(GlowLayerSpreadName, 2.2f, 0.6f, 4f);

    /// <summary>Flashlights, suit lamps and other carried lights shine in 3D (off: they go back into the flat lightmap).</summary>
    internal static bool CarriedLights3D => Bool(CarriedLights3DName, true);

    /// <summary>Shadows from flashlights and lamps; they need <see cref="Real3DLights"/> on.</summary>
    internal static bool LightShadows => Real3DLights && Bool(LightShadowsName, false);

    /// <summary>
    /// Soft shadow edges: 0 is hard edges (one shadow-map sample), 1 the default softness. Soft edges stay sharp where
    /// an object touches a surface and widen with the gap behind it, as from a light of real size.
    /// </summary>
    internal static float LightShadowSoftness => Float(LightShadowSoftnessName, 1f, 0f, 3f);

    /// <summary>
    /// How many lights cast shadows at once, carried lights first, then lamps on screen and nearest. Each is one row of
    /// six cube faces in the shadow atlas; past 16 the faces shrink so the atlas stays within 4096 px.
    /// </summary>
    internal static int ShadowLightCount => (int)MathF.Round(Float(ShadowLightCountName, DefaultShadowLightCount,
        ItemShadowAtlas.MinRows, ItemShadowAtlas.MaxRows));
    internal const float DefaultShadowLightCount = 16f;

    /// <summary>How far from the viewer (metres) a light can be and still cast shadows; past it, it lights without them.</summary>
    internal static float ShadowDistance => Float(ShadowDistanceName, DefaultShadowDistance, 5f, MaxShadowDistance);
    internal const float DefaultShadowDistance = 60f, MaxShadowDistance = 300f;

    internal const string VolumetricBeamsName = "VolumetricBeams", VolumetricBeamStrengthName = "VolumetricBeamStrength",
        VolumetricBeamStepsName = "VolumetricBeamSteps", VolumetricAirDensityName = "VolumetricAirDensity",
        VolumetricWaterDensityName = "VolumetricWaterDensity", VolumetricBeamNoiseName = "VolumetricBeamNoise",
        VolumetricShadowsName = "VolumetricShadows";

    /// <summary>Spot lights show a ray-marched beam in the water or air they cross (see <see cref="VolumetricBeams"/>).</summary>
    internal static bool VolumetricBeams => Bool(VolumetricBeamsName, true);

    /// <summary>
    /// Beams are shadowed: searchlights, the periscope lamp and carried cone lights get a shadow map, so rock, the hull,
    /// props and characters cut shafts out of the beam. Independent of <see cref="LightShadows"/>, which shadows surfaces.
    /// </summary>
    internal static bool VolumetricShadows => VolumetricBeams && Bool(VolumetricShadowsName, true);

    /// <summary>Multiplier on how bright the beams' scattered light is.</summary>
    internal static float VolumetricBeamStrength => Float(VolumetricBeamStrengthName, 1f, 0f, 4f);

    /// <summary>March steps per beam pixel, in passes of five (Low 5, Medium 10, High 15, Ultra 20).</summary>
    internal static int VolumetricBeamSteps => (int)MathF.Round(Float(VolumetricBeamStepsName, 10f, 5f, 30f));

    /// <summary>Scattering density of air in the hull (clean air 0.02, dusty 0.1, smoky 0.4).</summary>
    internal static float VolumetricAirDensity => Float(VolumetricAirDensityName, 0.06f, 0f, 1f);

    /// <summary>
    /// Scattering density of water around lights that sit in it (the open sea, flooded rooms). Higher than the spec's
    /// physical values: vanilla's 2D view lights the whole water background inside every light's texture.
    /// </summary>
    internal static float VolumetricWaterDensity => Float(VolumetricWaterDensityName, 0.6f, 0f, 2f);

    /// <summary>How much the drifting noise varies the medium's density, 0 (even) to 1.</summary>
    internal static float VolumetricBeamNoise => Float(VolumetricBeamNoiseName, 0.5f, 0f, 1f);

    internal static string DescribeBeams() => FormattableString.Invariant(
        $"Volumetric beams {(VolumetricBeams ? "on" : "off")}, beam shadows {(VolumetricShadows ? "on" : "off")}: strength {VolumetricBeamStrength:F2}, {VolumetricBeamSteps} steps, air density {VolumetricAirDensity:F2}, water density {VolumetricWaterDensity:F2}, noise {VolumetricBeamNoise:F2}.");


    private static bool Bool(string name, bool fallback)
    {
#if WORKSHOP
        if (WorkshopSettings.BoolValue(name) is { } setting) { return setting.Value; }
#endif
        return Overrides.TryGetValue(name, out float value) ? value != 0f : fallback;
    }

    private static float Float(string name, float fallback, float min, float max)
    {
        float value = fallback;
#if WORKSHOP
        if (WorkshopSettings.FloatValue(name) is { } setting) { value = setting.Value; }
        else
#endif
        if (Overrides.TryGetValue(name, out float overridden)) { value = overridden; }
        return float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
    }

    internal static string Describe() => FormattableString.Invariant(
        $"Real 3D lights {(Real3DLights ? "on" : "off")} (brightness {Real3DLightBrightness:F2}, range {Real3DLightRange:F2}, count {Real3DLightCount}, distance {Real3DLightDistance:F0} m); ") +
        FormattableString.Invariant($"shadow lights {ShadowLightCount}, shadow distance {ShadowDistance:F0} m; ") +
        FormattableString.Invariant($"glow layer brightness {GlowLayerBrightness:F2}, spread {GlowLayerSpread:F1} m; carried lights in 3D {(CarriedLights3D ? "on" : "off")}; 3D light shadows {(LightShadows ? "on" : "off")}, softness {LightShadowSoftness:F2}{(LightShadowSoftness <= 0f ? " (hard edges)" : "")}.");
}
