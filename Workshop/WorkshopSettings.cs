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
        Bool(service, RenderSettings.LadderAutoGrabName, false);
        Bool(service, RenderSettings.Classic2DControlsName, false);
        Bool(service, RenderSettings.CrouchHoldName, false);
        Bool(service, RenderSettings.StairsByLookName, false);
        Bool(service, RenderSettings.StairsDownByLookName, false);

        Heading(service, "Camera");
        foreach ((Control control, string value) in new[]
        {
            (Control.Toggle3D, "F8"), (Control.ToggleView, "F7"), (Control.ToggleMouse, "F9"),
            (Control.ToggleMouseAlternate, "OemTilde"), (Control.ZoomIn, "MouseWheelUp"), (Control.ZoomOut, "MouseWheelDown")
        })
        {
            Bind(service, control, value);
        }
        Bool(service, RenderSettings.StartIn3DName, false);
        Float(service, "MouseSensitivity", ControlSettings.DefaultMouseSensitivity, 0.001f, 1f, 0.001f, "F3");
        Float(service, RenderSettings.FirstPersonFovName, 65f, 40f, 110f, 1f, "F0");
        Float(service, RenderSettings.ThirdPersonFovName, 65f, 30f, 100f, 1f, "F0");
        Float(service, RenderSettings.SwimmingFovName, 72f, 40f, 120f, 1f, "F0");
        Bool(service, RenderSettings.SwimFreeLookName, false);
        Bool(service, RenderSettings.SwimBodyDriftName, true);
        Float(service, RenderSettings.SurveillanceFovName, RenderSettings.DefaultSurveillanceFov,
            RenderSettings.MinSurveillanceFov, RenderSettings.MaxSurveillanceFov, 1f, "F0");
        Float(service, RenderSettings.PeriscopeTerrainGapName, 0.1f, 0f, 0.5f, 0.01f, "F2");
        Bool(service, RenderSettings.Periscopes2DName, false);
        Bool(service, RenderSettings.FirstPersonIkName, true);
        Bool(service, RenderSettings.FirstPersonLookClampName, true);
        BooleanSetting headFollows = Bool(service, RenderSettings.HeadFollowsLookName, true);
        Bool(service, RenderSettings.HeadFollowsLookThirdPersonName, false, requires: headFollows);
        Bool(service, RenderSettings.CrosshairName, true);
        BooleanSetting marker = Bool(service, RenderSettings.AimMarkerName, false);
        Bool(service, RenderSettings.AimMarkerGlowName, false, requires: marker);
        Float(service, RenderSettings.AimMarkerSizeName, 4f, 1f, 20f, 0.5f, "F1");
        Float(service, RenderSettings.AimMarkerHueName, 180f, 0f, 360f, 5f, "F0");
        Float(service, RenderSettings.AimMarkerSaturationName, 0.6f, 0f, 1f, 0.05f, "F2");
        Float(service, RenderSettings.AimMarkerOpacityName, 0.8f, 0.05f, 1f, 0.05f, "F2");
        Bool(service, RenderSettings.AimMarkerTargetColoursName, true, requires: marker);
        Float(service, RenderSettings.AimMarkerItemHueName, 120f, 0f, 360f, 5f, "F0");
        Float(service, RenderSettings.AimMarkerLadderHueName, 50f, 0f, 360f, 5f, "F0");
        Float(service, RenderSettings.AimMarkerCharacterHueName, 215f, 0f, 360f, 5f, "F0");
        Float(service, RenderSettings.AimMarkerDeniedHueName, 0f, 0f, 360f, 5f, "F0");
        Bool(service, RenderSettings.AllowMultiplayerName, true);

        Heading(service, "Graphics");
        BooleanSetting force2D = Bool(service, RenderSettings.Force2DCharactersName, false);
        BooleanSetting gearFallback = Bool(service, RenderSettings.Fallback2DForUnsupportedGearName, false);
        bool Any2D() => force2D.PendingValue || gearFallback.PendingValue;
        Bool(service, RenderSettings.Characters2DFaceTravelName, false, Any2D);
        BooleanSetting solid2D = Bool(service, RenderSettings.Characters2DSolidName, false, Any2D);
        Float(service, RenderSettings.Characters2DThicknessName, RenderSettings.DefaultCharacters2DThickness,
            RenderSettings.MinCharacters2DThickness, RenderSettings.MaxCharacters2DThickness, 1f, "0 cm",
            () => Any2D() && solid2D.PendingValue);
        BooleanSetting ownBody3D = Bool(service, RenderSettings.FirstPerson3DBodyName, true, Any2D);
        Bool(service, RenderSettings.FirstPerson3DItemsName, true, () => Any2D() && ownBody3D.PendingValue);
        Bool(service, RenderSettings.FirstPersonHideBodyName, false, ownBody3D);
        Bool(service, RenderSettings.FirstPersonHideArmsName, false, ownBody3D);
        Float(service, RenderSettings.HeldItemThicknessName, RenderSettings.DefaultHeldItemThickness,
            RenderSettings.MinHeldItemThickness, RenderSettings.MaxHeldItemThickness, 0.01f, "P0");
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
        Float(service, RenderSettings.VolumetricBeamStrengthName, 0.25f, 0f, 1f, 0.05f, "F2");
        Float(service, RenderSettings.VolumetricBeamStepsName, 10f, 5f, 20f, 5f, "F0");
        Float(service, RenderSettings.VolumetricWaterDensityName, 0.25f, 0f, 1f, 0.05f, "F2");
        Float(service, RenderSettings.VolumetricAirDensityName, 0.06f, 0f, 0.25f, 0.01f, "F2");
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

        service.OverrideUI = content => CreateAccordion(content, service.RegisteredSettings);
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

    private static void CreateAccordion(GUIFrame content, IEnumerable<ISetting> settings)
    {
        var list = content.RectTransform.Parent?.GUIComponent as GUIListBox;
        List<GUIComponent>? sectionRows = null;
        foreach (ISetting setting in settings)
        {
            if (!setting.ShowInUI) { continue; }
            if (setting is HeadingSetting heading)
            {
                var rows = new List<GUIComponent>();
                sectionRows = rows;
                bool expanded = false;
                LocalizedString collapsedLabel = (LocalizedString)"+  " + heading.Label;
                LocalizedString expandedLabel = (LocalizedString)"-  " + heading.Label;
                new GUIButton(new RectTransform((1f, 0.07f), content.RectTransform), "",
                    Alignment.CenterLeft, "GUIButtonSmall")
                {
                    // The style's capitals are applied unevenly; show every heading as written. The text comes after,
                    // since the block skips the change when it thinks the text is the same.
                    ForceUpperCase = ForceUpperCase.No,
                    Text = collapsedLabel,
                    OnClicked = (button, _) =>
                    {
                        foreach (KeyBindSetting binding in bindings.Values) { binding.CancelCapture(); }

                        expanded = !expanded;
                        button.Text = expanded ? expandedLabel : collapsedLabel;
                        foreach (GUIComponent row in rows) { row.Visible = expanded; }

                        if (list is not null)
                        {
                            float offset = Math.Max(0f, list.TotalSize - content.Rect.Height) * list.BarScroll;
                            list.UpdateScrollBarSize();
                            float scrollRange = list.TotalSize - content.Rect.Height;
                            list.BarScroll = scrollRange > 0f ? Math.Clamp(offset / scrollRange, 0f, 1f) : 0f;
                            list.ChildrenNeedRecalculation = true;
                        }
                        return true;
                    }
                };
                continue;
            }

            int firstRow = content.CountChildren;
            setting.AddUI(content);
            if (sectionRows is null) { continue; }
            for (int i = firstRow; i < content.CountChildren; i++)
            {
                GUIComponent row = content.GetChild(i);
                row.Visible = false;
                sectionRows.Add(row);
            }
        }
    }

    private static void Bind(ISettingsService service, Control control, string value)
    {
        string name = control.ToString();
        var setting = new KeyBindSetting(name, value, Label(name), Tip(name));
        service.RegisterSetting(setting);
        bindings[name] = setting;
    }

    private static void Float(ISettingsService service, string name, float value, float min, float max, float step, string format,
        Func<bool>? available = null)
    {
        var setting = new DependentFloatSetting(name.ToIdentifier(), value, Label(name), available)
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

    private static BooleanSetting Bool(ISettingsService service, string name, bool value,
        BooleanSetting? requires = null) =>
        Bool(service, name, value, requires is null ? null : () => requires.PendingValue);

    private static BooleanSetting Bool(ISettingsService service, string name, bool value, Func<bool>? available)
    {
        BooleanSetting setting = available is null
            ? new BooleanSetting(name.ToIdentifier(), value, Label(name))
            : new DependentBooleanSetting(name.ToIdentifier(), value, Label(name), available);
        setting.ToolTip = Tip(name);
        setting.ShowInUI = true;
        service.RegisterSetting(setting);
        bools[name] = setting;
        return setting;
    }

    /// <summary>A tick box that is greyed out while the settings it depends on don't allow it.</summary>
    private sealed class DependentBooleanSetting(Identifier identifier, bool defaultValue, LocalizedString label,
        Func<bool> available)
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
                tickBox.Enabled = tickBox.Enabled && available();
            };
        }
    }

    /// <summary>A slider that is greyed out while the settings it depends on don't allow it.</summary>
    private sealed class DependentFloatSetting(Identifier identifier, float defaultValue, LocalizedString label,
        Func<bool>? available)
        : FloatSetting(identifier, defaultValue, label)
    {
        public override void CreateUI()
        {
            base.CreateUI();
            if (available is null || ScrollBar is not { } slider) { return; }
            var stock = slider.OnAddedToGUIUpdateList;
            slider.OnAddedToGUIUpdateList = component =>
            {
                stock?.Invoke(component);
                slider.Enabled = slider.Enabled && available();
            };
        }
    }
}
