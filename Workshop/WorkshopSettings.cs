using System.Globalization;
using Barotrauma;
using Barotrauma.Plugins;
using Barotrauma3D.Gameplay;
using Barotrauma3D.Rendering;
using BarotraumaModShared;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.Workshop;

/// <summary>
/// The mod's settings (Settings → Mod Settings → Barotrauma 3D), registered with the game's plugin settings service.
/// Labels and tooltips come from Texts/English.xml (barotrauma3d.[name].DisplayName / .Tooltip).
/// </summary>
internal static class WorkshopSettings
{
    private static readonly Dictionary<string, KeyBindSetting> bindings = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, FloatSetting> floats = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, BooleanSetting> bools = new(StringComparer.Ordinal);

    internal static void Register(ISettingsService service)
    {
        Heading(service, "Movement");
        foreach ((Control control, string value) in new[]
        {
            (Control.Forward, "W"), (Control.Backward, "S"), (Control.StrafeLeft, "A"), (Control.StrafeRight, "D"),
            (Control.Ascend, "Space"), (Control.Descend, "LeftControl"), (Control.Sprint, "LeftShift"),
            (Control.Crouch, "C"), (Control.Ragdoll, "V")
        })
        {
            Bind(service, control, value);
        }

        Heading(service, "Camera");
        foreach ((Control control, string value) in new[]
        {
            (Control.Toggle3D, "F8"), (Control.ToggleView, "F7"), (Control.ToggleMouse, "F9"),
            (Control.ToggleMouseAlternate, "OemTilde"), (Control.ZoomIn, "MouseWheelUp"), (Control.ZoomOut, "MouseWheelDown")
        })
        {
            Bind(service, control, value);
        }
        Float(service, "MouseSensitivity", ControlSettings.DefaultMouseSensitivity, 0.001f, 1f, 0.001f, "F3");
        Float(service, RenderSettings.FirstPersonFovName, 65f, 40f, 110f, 1f, "F0");
        Float(service, RenderSettings.ThirdPersonFovName, 65f, 30f, 100f, 1f, "F0");
        Float(service, RenderSettings.SwimmingFovName, 72f, 40f, 120f, 1f, "F0");
        Float(service, RenderSettings.PeriscopeTerrainGapName, 0.1f, 0f, 0.5f, 0.01f, "F2");
        Bool(service, RenderSettings.FirstPersonIkName, true);
        Bool(service, RenderSettings.FirstPersonLookClampName, true);
        Bool(service, RenderSettings.CrosshairName, true);
        Bool(service, RenderSettings.AllowMultiplayerName, true);

        Heading(service, "Graphics");
        Float(service, RenderSettings.Real3DLightBrightnessName, 1f, 0f, 3f, 0.05f, "F2");
        Float(service, RenderSettings.Real3DLightRangeName, 1f, 0.25f, 2f, 0.05f, "F2");
        Float(service, RenderSettings.Real3DLightCountName, 64f, 4f, 128f, 4f, "F0");
        Float(service, RenderSettings.Real3DLightDistanceName, RenderSettings.DefaultReal3DLightDistance, 5f,
            RenderSettings.MaxReal3DLightDistance, 5f, "F0");
        Float(service, RenderSettings.GlowLayerBrightnessName, 1f, 0f, 3f, 0.05f, "F2");
        Float(service, RenderSettings.GlowLayerSpreadName, 2.2f, 0.6f, 4f, 0.1f, "F1");
        Bool(service, RenderSettings.CarriedLights3DName, true);
        BooleanSetting real3D = Bool(service, RenderSettings.Real3DLightsName, false);
        Bool(service, RenderSettings.LightShadowsName, false, requires: real3D);
        Float(service, RenderSettings.LightShadowSoftnessName, 1f, 0f, 3f, 0.25f, "F2");
        Float(service, RenderSettings.ShadowLightCountName, RenderSettings.DefaultShadowLightCount, ItemShadowAtlas.MinRows,
            ItemShadowAtlas.MaxRows, 1f, "F0");
        Float(service, RenderSettings.ShadowDistanceName, RenderSettings.DefaultShadowDistance, 5f,
            RenderSettings.MaxShadowDistance, 5f, "F0");

        Heading(service, "RenderDistance");
        Float(service, RenderSettings.CharacterRenderDistanceName, RenderSettings.DefaultCharacterRenderDistance,
            RenderSettings.MinCharacterRenderDistance, RenderSettings.MaxCharacterRenderDistance, 10f, "F0");
        Float(service, RenderSettings.ItemRenderDistanceName, RenderSettings.DefaultItemRenderDistance,
            RenderSettings.MinItemRenderDistance, RenderSettings.MaxItemRenderDistance, 5f, "F0");
        Float(service, RenderSettings.ParticleRenderDistanceName, RenderSettings.DefaultParticleRenderDistance,
            RenderSettings.MinParticleRenderDistance, RenderSettings.MaxParticleRenderDistance, 10f, "F0");

        Heading(service, "Volumetric");
        BooleanSetting beams = Bool(service, RenderSettings.VolumetricBeamsName, true);
        Bool(service, RenderSettings.VolumetricShadowsName, true, requires: beams);
        Float(service, RenderSettings.VolumetricBeamStrengthName, 1f, 0f, 4f, 0.05f, "F2");
        Float(service, RenderSettings.VolumetricBeamStepsName, 10f, 5f, 30f, 5f, "F0");
        Float(service, RenderSettings.VolumetricWaterDensityName, 0.6f, 0f, 2f, 0.05f, "F2");
        Float(service, RenderSettings.VolumetricAirDensityName, 0.06f, 0f, 1f, 0.01f, "F2");
        Float(service, RenderSettings.VolumetricBeamNoiseName, 0.5f, 0f, 1f, 0.05f, "F2");

        Heading(service, "Water");
        Float(service, RenderSettings.UnderwaterBrightnessName, RenderSettings.DefaultUnderwaterBrightness,
            RenderSettings.MinUnderwaterBrightness, RenderSettings.MaxUnderwaterBrightness, 0.05f, "P0");
        Float(service, RenderSettings.WaterFogDensityName, RenderSettings.DefaultWaterFogDensity,
            RenderSettings.MinWaterFogDensity, RenderSettings.MaxWaterFogDensity, 0.05f, "F2");
        Float(service, RenderSettings.UnderwaterDistortionName, RenderSettings.DefaultUnderwaterDistortion,
            RenderSettings.MinUnderwaterDistortion, RenderSettings.MaxUnderwaterDistortion, 0.05f, "P0");
        Float(service, RenderSettings.UnlitWaterLightName, RenderSettings.DefaultUnlitWaterLight,
            RenderSettings.MinUnlitWaterLight, RenderSettings.MaxUnlitWaterLight, 0.05f, "F2");
        Float(service, RenderSettings.UnlitSurfaceLightName, RenderSettings.DefaultUnlitSurfaceLight,
            RenderSettings.MinUnlitSurfaceLight, RenderSettings.MaxUnlitSurfaceLight, 0.05f, "F2");
        Float(service, RenderSettings.WaterLampScatterName, RenderSettings.DefaultWaterLampScatter,
            RenderSettings.MinWaterLampScatter, RenderSettings.MaxWaterLampScatter, 0.05f, "F2");
        Float(service, RenderSettings.WaterLayerBrightnessName, RenderSettings.DefaultWaterLayerBrightness,
            RenderSettings.MinWaterLayerBrightness, RenderSettings.MaxWaterLayerBrightness, 0.05f, "F2");
    }

    internal static KeyBindSetting? Binding(Control control) => bindings.GetValueOrDefault(control.ToString());
    internal static FloatSetting? FloatValue(string name) => floats.GetValueOrDefault(name);
    internal static BooleanSetting? BoolValue(string name) => bools.GetValueOrDefault(name);

    internal static void Reset()
    {
        bindings.Clear();
        floats.Clear();
        bools.Clear();
    }

    private static LocalizedString Label(string name) => SettingText.Get($"barotrauma3d.{name}.DisplayName", name);
    private static LocalizedString? Tip(string name) => SettingText.Optional($"barotrauma3d.{name}.Tooltip");

    private static void Heading(ISettingsService service, string category) =>
        service.RegisterSetting(new HeadingSetting(category, SettingText.Get($"barotrauma3d.category.{category}", category)));

    private static void Bind(ISettingsService service, Control control, string value)
    {
        string name = control.ToString();
        var setting = new KeyBindSetting(name, value, Label(name), Tip(name));
        service.RegisterSetting(setting);
        bindings[name] = setting;
    }

    private static void Float(ISettingsService service, string name, float value, float min, float max, float step, string format)
    {
        var setting = new FloatSetting(name.ToIdentifier(), value, Label(name))
        {
            ToolTip = Tip(name),
            Range = new Vector2(min, max),
            StepValue = step,
            UseSlider = true,
            ShowInUI = true,
            LabelFunc = v => v.ToString(format, CultureInfo.CurrentCulture)
        };
        service.RegisterSetting(setting);
        floats[name] = setting;
    }

    private static BooleanSetting Bool(ISettingsService service, string name, bool value, BooleanSetting? requires = null)
    {
        BooleanSetting setting = requires is null
            ? new BooleanSetting(name.ToIdentifier(), value, Label(name))
            : new DependentBooleanSetting(name.ToIdentifier(), value, Label(name), requires);
        setting.ToolTip = Tip(name);
        setting.ShowInUI = true;
        service.RegisterSetting(setting);
        bools[name] = setting;
        return setting;
    }

    /// <summary>A tick box that is greyed out while the setting it depends on is unticked in the menu.</summary>
    private sealed class DependentBooleanSetting(Identifier identifier, bool defaultValue, LocalizedString label, BooleanSetting requires)
        : BooleanSetting(identifier, defaultValue, label)
    {
        public override void CreateUI()
        {
            base.CreateUI();
            if (TickBox is not { } tickBox) { return; }
            var stock = tickBox.OnAddedToGUIUpdateList;
            tickBox.OnAddedToGUIUpdateList = component =>
            {
                stock?.Invoke(component);
                if (!requires.PendingValue) { tickBox.Enabled = false; }
            };
        }
    }
}
