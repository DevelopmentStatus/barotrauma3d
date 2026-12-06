using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.VR;

internal enum SwimMode { Stick, Arms, Hybrid }

internal sealed class VrSettings
{
    internal IntSetting Swim { get; }
    internal BooleanSetting ManualLadder { get; }
    internal BooleanSetting SmoothTurn { get; }
    internal BooleanSetting PhysicalCrouch { get; }
    internal BooleanSetting RightWrist { get; }
    internal BooleanSetting HapticAlerts { get; }
    internal BooleanSetting DesktopMirror { get; }
    internal FloatSetting BeltForward { get; }
    internal FloatSetting BeltHeight { get; }
    internal FloatSetting EyeScale { get; }

    internal VrSettings(ISettingsService service)
    {
        Swim = new IntSetting("swimmode".ToIdentifier(), (int)SwimMode.Hybrid, new RawLString("Swimming (0 Stick, 1 Arms, 2 Hybrid)"))
            { Range = new Point(0, 2), ShowInUI = true };
        service.RegisterSetting(Swim);
        ManualLadder = Bool("manualladder", "Climb ladders hand over hand", false);
        SmoothTurn = Bool("smoothturn", "Smooth turning", false);
        PhysicalCrouch = Bool("physicalcrouch", "Physical crouching", true);
        RightWrist = Bool("rightwrist", "Display status on right wrist", false);
        HapticAlerts = Bool("hapticalerts", "Vibrate on critical health, oxygen, or pressure alerts", true);
        DesktopMirror = Bool("desktopmirror", "Show VR view in the desktop window", true);
        BeltForward = Belt("beltforward", "Holster forward adjustment");
        BeltHeight = Belt("beltheight", "Holster height adjustment");
        EyeScale = new FloatSetting("eyescale".ToIdentifier(), 0.85f, new RawLString("Eye render scale (restart VR to apply)"))
            { Range = new Vector2(0.65f, 1f), StepValue = 0.05f, UseSlider = true, ShowInUI = true };
        service.RegisterSetting(EyeScale);

        BooleanSetting Bool(string id, string label, bool value)
        {
            var setting = new BooleanSetting(id.ToIdentifier(), value, new RawLString(label)) { ShowInUI = true };
            service.RegisterSetting(setting);
            return setting;
        }

        FloatSetting Belt(string id, string label)
        {
            var setting = new FloatSetting(id.ToIdentifier(), 0f, new RawLString(label))
                { Range = new Vector2(-0.12f, 0.18f), StepValue = 0.01f, UseSlider = true, ShowInUI = true };
            service.RegisterSetting(setting);
            return setting;
        }
    }
}
