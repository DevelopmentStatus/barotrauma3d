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
        CarriedLights3DName = "CarriedLights3D", Force2DCharactersName = "Force2DCharacters",
        Fallback2DForUnsupportedGearName = "Fallback2DForUnsupportedGear",
        Characters2DFaceTravelName = "Characters2DFaceTravel", Characters2DSolidName = "Characters2DSolid",
        Characters2DThicknessName = "Characters2DThickness",
        FirstPerson3DBodyName = "FirstPerson3DBody", FirstPerson3DItemsName = "FirstPerson3DItems",
        HeldItemThicknessName = "HeldItemThickness", FirstPersonHideBodyName = "FirstPersonHideBody",
        FirstPersonHideArmsName = "FirstPersonHideArms",
        LightShadowsName = "LightShadows", LightShadowSoftnessName = "LightShadowSoftness",
        ShadowLightCountName = "ShadowLightCount", ShadowDistanceName = "ShadowDistance",
        FirstPersonFovName = "FirstPersonFov", ThirdPersonFovName = "ThirdPersonFov", SwimmingFovName = "SwimmingFov",
        SwimFreeLookName = "SwimFreeLook", SwimBodyDriftName = "SwimBodyDrift",
        SurveillanceFovName = "SurveillanceFov",
        FirstPersonIkName = "FirstPersonIK", FirstPersonLookClampName = "FirstPersonLookClamp", HeadFollowsLookName = "HeadFollowsLook",
        HeadFollowsLookThirdPersonName = "HeadFollowsLookThirdPerson",
        StartIn3DName = "StartIn3D",
        PeriscopeTerrainGapName = "PeriscopeTerrainGap", Periscopes2DName = "Periscopes2D", CrosshairName = "Crosshair", AllowMultiplayerName = "AllowMultiplayer",
        LadderAutoGrabName = "LadderAutoGrab", Classic2DControlsName = "Classic2DControls", CrouchHoldName = "CrouchHold",
        StairsByLookName = "StairsByLook", StairsDownByLookName = "StairsDownByLook",
        AimMarkerName = "AimMarker", AimMarkerSizeName = "AimMarkerSize", AimMarkerHueName = "AimMarkerHue",
        AimMarkerSaturationName = "AimMarkerSaturation", AimMarkerOpacityName = "AimMarkerOpacity", AimMarkerGlowName = "AimMarkerGlow",
        AimMarkerTargetColoursName = "AimMarkerTargetColours", AimMarkerItemHueName = "AimMarkerItemHue",
        AimMarkerLadderHueName = "AimMarkerLadderHue", AimMarkerCharacterHueName = "AimMarkerCharacterHue",
        AimMarkerDeniedHueName = "AimMarkerDeniedHue";

    internal const string UnderwaterBrightnessName = "UnderwaterBrightness", WaterFogDensityName = "WaterFogDensity",
        UnderwaterDistortionName = "UnderwaterDistortion";
    internal const float DefaultUnderwaterBrightness = 0.5f, MinUnderwaterBrightness = 0.05f, MaxUnderwaterBrightness = 1f;
    internal const float DefaultWaterFogDensity = 1f, MinWaterFogDensity = 1f, MaxWaterFogDensity = 3f;
    internal const float DefaultUnderwaterDistortion = 1f, MinUnderwaterDistortion = 0f, MaxUnderwaterDistortion = 2f;

    internal const string UnlitSurfaceLightName = "UnlitSurfaceLight", UnlitWaterLightName = "UnlitWaterLight",
        WaterLampScatterName = "WaterLampScatter",
        WaterLayerBrightnessName = "WaterLayerBrightness";
    internal const float DefaultUnlitSurfaceLight = 0.3f, MinUnlitSurfaceLight = 0f, MaxUnlitSurfaceLight = 1.5f;
    internal const float DefaultUnlitWaterLight = 0.55f, MinUnlitWaterLight = 0f, MaxUnlitWaterLight = 1.5f;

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

    internal static bool SwimFreeLook => Bool(SwimFreeLookName, false);
    internal static bool SwimBodyDrift => Bool(SwimBodyDriftName, true);

    /// <summary>Vertical field of view (degrees) when looking through a surveillance camera from a surveillance center.</summary>
    internal static float SurveillanceFov => Float(SurveillanceFovName, DefaultSurveillanceFov, MinSurveillanceFov, MaxSurveillanceFov);
    internal const float DefaultSurveillanceFov = 80f, MinSurveillanceFov = 30f, MaxSurveillanceFov = 120f;

    /// <summary>
    /// Periscope view: how far the camera keeps from rock in front of the hull, as a fraction of how far out the stock
    /// zoom wants it. It is also the radius of the sphere swept to find that rock, so a larger gap reacts earlier.
    /// </summary>
    internal static float PeriscopeTerrainGap => Float(PeriscopeTerrainGapName, 0.1f, 0f, 0.5f);

    /// <summary>
    /// Looking through a periscope at a ship gun switches to the stock 2D view and controls until the player leaves
    /// it; the 3D view comes back on its own. Off (the default) keeps the 3D periscope view.
    /// </summary>
    internal static bool Periscopes2D => Bool(Periscopes2DName, false);

    /// <summary>
    /// Each round (and each return to the game screen) opens in the last-used 3D view instead of stock 2D. The 3D
    /// toggle key still switches back to 2D for the rest of the round. Off (the default) starts every round in 2D.
    /// </summary>
    internal static bool StartIn3D => Bool(StartIn3DName, false);

    /// <summary>Use custom held-item poses and arm IK for the local player in both camera views.</summary>
    internal static bool FirstPersonIk => Bool(FirstPersonIkName, true);

    internal static bool FirstPersonLookClamp => Bool(FirstPersonLookClampName, true);

    /// <summary>
    /// The character's head turns to where the camera looks, so a diving suit's helmet lamp shines there: side to side
    /// up to the first-person look clamp (the body turns past it), up and down within vanilla's neck joint limits.
    /// Other 3D players see it through the optional server relay. See <see cref="HeadLook"/>.
    /// </summary>
    internal static bool HeadFollowsLook => Bool(HeadFollowsLookName, true);

    /// <summary>
    /// <see cref="HeadFollowsLook"/> also in the third-person camera. Off by default: in third person the head keeps
    /// vanilla's angle. Only matters while <see cref="HeadFollowsLook"/> is on.
    /// </summary>
    internal static bool HeadFollowsLookThirdPerson => Bool(HeadFollowsLookThirdPersonName, false);

    /// <summary>Draw the centre crosshair while the mouse is captured.</summary>
    internal static bool Crosshair => Bool(CrosshairName, true);

    /// <summary>
    /// W/S at a ladder under the crosshair grabs it (off: only Space/Ctrl grab). On a ladder W follows the camera's
    /// pitch (it climbs down while looking down) and S always climbs down.
    /// </summary>
    internal static bool LadderAutoGrab => Bool(LadderAutoGrabName, false);

    /// <summary>
    /// Vanilla's key roles: the climb-up key (Space) ragdolls, the climb-down key (Ctrl) crouches, and the crouch key
    /// (C) climbs down, swims down and drops through stairs and platforms. Ladders are taken with W/S as with
    /// <see cref="LadderAutoGrab"/>, and swimming goes where the camera looks. The gamepad layout is unchanged.
    /// </summary>
    internal static bool Classic2DControls => Bool(Classic2DControlsName, false);

    /// <summary>Crouch only while the crouch key is held, instead of toggling.</summary>
    internal static bool CrouchHold => Bool(CrouchHoldName, false);

    /// <summary>
    /// Walking forward while looking up (about 12° or more) takes stairs from their foot; otherwise the player walks
    /// past underneath. Off: only the climb-up key takes them.
    /// </summary>
    internal static bool StairsByLook => Bool(StairsByLookName, false);

    /// <summary>
    /// Walking forward while looking down (about 12° or more) does what the climb-down key does on foot: drops
    /// through stairs and platforms. Off: only the climb-down key does.
    /// </summary>
    internal static bool StairsDownByLook => Bool(StairsDownByLookName, false);

    /// <summary>Marks where the interaction ray stops (see <see cref="AimMarker"/>); only this player sees it.</summary>
    internal static bool AimMarker => Bool(AimMarkerName, false);
    /// <summary>Aim marker diameter in centimetres.</summary>
    internal static float AimMarkerSize => Float(AimMarkerSizeName, 4f, 1f, 20f);
    /// <summary>Aim marker colour hue in degrees (0 red, 120 green, 240 blue).</summary>
    internal static float AimMarkerHue => Float(AimMarkerHueName, 180f, 0f, 360f);
    /// <summary>Aim marker colour saturation: 0 white, 1 the full hue.</summary>
    internal static float AimMarkerSaturation => Float(AimMarkerSaturationName, 0.6f, 0f, 1f);
    internal static float AimMarkerOpacity => Float(AimMarkerOpacityName, 0.8f, 0.05f, 1f);
    /// <summary>On: a soft glowing dot drawn over everything. Off: a sphere in the scene, hidden by what is in front of it.</summary>
    internal static bool AimMarkerGlow => Bool(AimMarkerGlowName, false);
    /// <summary>
    /// The marker takes a colour per kind of target (full saturation): an item you can use, a ladder you can grab, a
    /// character you can heal or grab, and something out of reach or not usable. Plain surfaces keep the hue above.
    /// </summary>
    internal static bool AimMarkerTargetColours => Bool(AimMarkerTargetColoursName, true);
    internal static float AimMarkerItemHue => Float(AimMarkerItemHueName, 120f, 0f, 360f);
    internal static float AimMarkerLadderHue => Float(AimMarkerLadderHueName, 50f, 0f, 360f);
    internal static float AimMarkerCharacterHue => Float(AimMarkerCharacterHueName, 215f, 0f, 360f);
    internal static float AimMarkerDeniedHue => Float(AimMarkerDeniedHueName, 0f, 0f, 360f);

    /// <summary>
    /// Allow the 3D view and controls while connected to a server (also when hosting from the menu, which joins a
    /// local dedicated server). Off keeps multiplayer rounds in stock 2D.
    /// </summary>
    internal static bool AllowMultiplayer => Bool(AllowMultiplayerName, true);

    /// <summary>A character holding or wearing gear without a 3D version is drawn in 2D, like <see cref="Force2DCharacters"/> for them alone.</summary>
    internal static bool Fallback2DForUnsupportedGear => Bool(Fallback2DForUnsupportedGearName, false);
    /// <summary>Every character is drawn in 2D, whatever <see cref="Fallback2DForUnsupportedGear"/> says.</summary>
    internal static bool Force2DCharacters => Bool(Force2DCharactersName, false);
    /// <summary>In first person the player's own body and hands stay 3D when they would otherwise be drawn in 2D.</summary>
    internal static bool FirstPerson3DBody => Bool(FirstPerson3DBodyName, true);
    /// <summary>What those 3D hands hold is 3D too; off: a flat sprite in the hands.</summary>
    internal static bool FirstPerson3DItems => Bool(FirstPerson3DItemsName, true);
    /// <summary>In first person the player's 3D arms and hands are not drawn; what they hold still is.</summary>
    internal static bool FirstPersonHideArms => FirstPerson3DBody && Bool(FirstPersonHideArmsName, false);
    /// <summary>In first person the player's 3D torso and legs are not drawn.</summary>
    internal static bool FirstPersonHideBody => FirstPerson3DBody && Bool(FirstPersonHideBodyName, false);
    /// <summary>Multiplier on the thickness of held and slung items extruded from their sprite; items with their own 3D model keep theirs.</summary>
    internal static float HeldItemThickness => Float(HeldItemThicknessName,
        DefaultHeldItemThickness, MinHeldItemThickness, MaxHeldItemThickness);
    internal const float DefaultHeldItemThickness = 1f, MinHeldItemThickness = 0.01f, MaxHeldItemThickness = 2f;
    /// <summary>2D characters stand in the plane they move in (left/right, or towards their ladder) instead of turning to the camera.</summary>
    internal static bool Characters2DFaceTravel => Bool(Characters2DFaceTravelName, false);
    /// <summary>2D characters' sprites are extruded into solids, like held tools.</summary>
    internal static bool Characters2DSolid => Bool(Characters2DSolidName, false);
    /// <summary>Thickness of each extruded sprite of a 2D character, in centimetres.</summary>
    internal static float Characters2DThickness => Float(Characters2DThicknessName,
        DefaultCharacters2DThickness, MinCharacters2DThickness, MaxCharacters2DThickness);
    internal const float DefaultCharacters2DThickness = 5f, MinCharacters2DThickness = 1f, MaxCharacters2DThickness = 20f;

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
    internal static float VolumetricBeamStrength => Float(VolumetricBeamStrengthName, 0.25f, 0f, 1f);

    /// <summary>March steps per beam pixel, in passes of five (Low 5, Medium 10, High 15, Ultra 20).</summary>
    internal static int VolumetricBeamSteps => (int)MathF.Round(Float(VolumetricBeamStepsName, 10f, 5f, 20f));

    /// <summary>Scattering density of air in the hull (clean air 0.02, dusty 0.1, smoky 0.4).</summary>
    internal static float VolumetricAirDensity => Float(VolumetricAirDensityName, 0.06f, 0f, 0.25f);

    /// <summary>
    /// Scattering density of water around lights that sit in it (the open sea, flooded rooms). Higher than the spec's
    /// physical values: vanilla's 2D view lights the whole water background inside every light's texture.
    /// </summary>
    internal static float VolumetricWaterDensity => Float(VolumetricWaterDensityName, 0.25f, 0f, 1f);

    /// <summary>How much the drifting noise varies the medium's density, 0 (even) to 1.</summary>
    internal static float VolumetricBeamNoise => Float(VolumetricBeamNoiseName, 0.5f, 0f, 1f);

    internal static string DescribeBeams() => FormattableString.Invariant(
        $"Volumetric beams {(VolumetricBeams ? "on" : "off")}, beam shadows {(VolumetricShadows ? "on" : "off")}: strength {VolumetricBeamStrength:F2}, {VolumetricBeamSteps} steps, air density {VolumetricAirDensity:F2}, water density {VolumetricWaterDensity:F2}, noise {VolumetricBeamNoise:F2}.");


    // A mod's <Setting> (ModelSources) replaces the built-in default: it applies while the player's own setting is
    // still at that default, so a value the player picks always wins. The test launcher's overrides win over both.

    private static bool Bool(string name, bool fallback)
    {
#if WORKSHOP
        if (WorkshopSettings.BoolValue(name) is { } setting)
        {
            return setting.Value == fallback && ModelSources.Setting(name) is { } mod ? mod != 0f : setting.Value;
        }
#endif
        if (Overrides.TryGetValue(name, out float value)) { return value != 0f; }
        return ModelSources.Setting(name) is { } fromMod ? fromMod != 0f : fallback;
    }

    private static float Float(string name, float fallback, float min, float max)
    {
        float value = fallback;
#if WORKSHOP
        if (WorkshopSettings.FloatValue(name) is { } setting)
        {
            value = setting.Value;
            if (value == fallback && ModelSources.Setting(name) is { } mod) { value = mod; }
        }
        else
#endif
        if (Overrides.TryGetValue(name, out float overridden)) { value = overridden; }
        else if (ModelSources.Setting(name) is { } fromMod) { value = fromMod; }
        return float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
    }

    internal static string Describe() => FormattableString.Invariant(
        $"Real 3D lights {(Real3DLights ? "on" : "off")} (brightness {Real3DLightBrightness:F2}, range {Real3DLightRange:F2}, count {Real3DLightCount}, distance {Real3DLightDistance:F0} m); ") +
        FormattableString.Invariant($"shadow lights {ShadowLightCount}, shadow distance {ShadowDistance:F0} m; ") +
        FormattableString.Invariant($"glow layer brightness {GlowLayerBrightness:F2}, spread {GlowLayerSpread:F1} m; carried lights in 3D {(CarriedLights3D ? "on" : "off")}; 3D light shadows {(LightShadows ? "on" : "off")}, softness {LightShadowSoftness:F2}{(LightShadowSoftness <= 0f ? " (hard edges)" : "")}.");
}
