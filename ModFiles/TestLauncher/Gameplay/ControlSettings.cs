using Microsoft.Xna.Framework.Input;
#if WORKSHOP
using Barotrauma;
using Barotrauma3D.Workshop;
#endif

namespace Barotrauma3D.Gameplay;

internal enum Control
{
    Forward, Backward, StrafeLeft, StrafeRight, Ascend, Descend, Sprint,
    Crouch, Ragdoll, Toggle3D, ToggleView, ToggleMouse, ToggleMouseAlternate,
    ZoomIn, ZoomOut
}

internal static class ControlSettings
{
    internal const float DefaultMouseSensitivity = 0.06f;

    private static Keys DefaultKey(Control control) => control switch
    {
        Control.Forward => Keys.W,
        Control.Backward => Keys.S,
        Control.StrafeLeft => Keys.A,
        Control.StrafeRight => Keys.D,
        Control.Ascend => Keys.Space,
        Control.Descend => Keys.LeftControl,
        Control.Sprint => Keys.LeftShift,
        Control.Crouch => Keys.C,
        Control.Ragdoll => Keys.V,
        Control.Toggle3D => Keys.F8,
        Control.ToggleView => Keys.F7,
        Control.ToggleMouse => Keys.F9,
        Control.ToggleMouseAlternate => Keys.OemTilde,
        _ => Keys.None
    };

#if WORKSHOP
    private static readonly Control[] controls = Enum.GetValues<Control>();
#endif

    internal static float MouseSensitivity
    {
        get
        {
#if WORKSHOP
            if (WorkshopSettings.FloatValue("MouseSensitivity")?.Value is float value && float.IsFinite(value) && value is >= 0.001f and <= 1f)
            {
                return value;
            }
#endif
            return DefaultMouseSensitivity;
        }
    }

    internal static bool HasSprintBinding
    {
        get
        {
#if WORKSHOP
            return WorkshopSettings.Binding(Control.Sprint) is not null;
#else
            return false;
#endif
        }
    }

    // Not inlined, so input tools that patch this method always take effect.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    internal static bool Down(Control control, KeyboardState keys)
    {
        Keys key = DefaultKey(control);
#if WORKSHOP
        if (WorkshopSettings.Binding(control) is { } setting)
        {
            KeyOrMouse binding = setting.Binding;
            // Not binding.IsDown(): that is patched to hide claimed bindings from the stock game, so it would hide them here too.
            if (binding.MouseButton != MouseButton.None) { return MouseDown(binding.MouseButton); }
            key = binding.Key;
        }
#endif
        return key != Keys.None && (keys.IsKeyDown(key) ||
            control == Control.Descend && key == Keys.LeftControl && keys.IsKeyDown(Keys.RightControl) ||
            control == Control.Sprint && key == Keys.LeftShift && keys.IsKeyDown(Keys.RightShift));
    }

#if WORKSHOP
    private static bool MouseDown(MouseButton button) => button switch
    {
        MouseButton.PrimaryMouse => PlayerInput.PrimaryMouseButtonHeld(),
        MouseButton.SecondaryMouse => PlayerInput.SecondaryMouseButtonHeld(),
        MouseButton.MiddleMouse => PlayerInput.MidButtonHeld(),
        MouseButton.MouseButton4 => PlayerInput.Mouse4ButtonHeld(),
        MouseButton.MouseButton5 => PlayerInput.Mouse5ButtonHeld(),
        MouseButton.MouseWheelUp => PlayerInput.MouseWheelUpClicked(),
        MouseButton.MouseWheelDown => PlayerInput.MouseWheelDownClicked(),
        _ => false
    };
#endif

    internal static bool ClaimsStockBinding(object binding, Keys key)
    {
#if WORKSHOP
        if (binding is KeyOrMouse stock)
        {
            foreach (Control control in controls)
            {
                if (WorkshopSettings.Binding(control)?.Binding is { } current && current.Equals(stock) &&
                    (control is Control.Crouch or Control.Ragdoll or Control.ToggleMouseAlternate ||
                    (current.MouseButton != MouseButton.None || current.Key != DefaultKey(control)) &&
                    control is not (Control.ZoomIn or Control.ZoomOut)))
                {
                    return true;
                }
            }
            return false;
        }
#endif
        return key is Keys.C or Keys.V or Keys.OemTilde;
    }

    internal struct ZoomInput
    {
        private bool primed, inHeld, outHeld;
        private int lastScroll;

        internal float Read(int scroll)
        {
            float wheel = primed ? (scroll - lastScroll) / 120f : 0f;
            lastScroll = scroll;
            float closer = Steps(Control.ZoomIn, wheel, ref inHeld);
            float farther = Steps(Control.ZoomOut, wheel, ref outHeld);
            float steps = primed ? closer - farther : 0f;
            primed = true;
            return steps;
        }

        private static float Steps(Control control, float wheel, ref bool held)
        {
#if WORKSHOP
            if (WorkshopSettings.Binding(control)?.Binding is { } binding)
            {
                if (binding.MouseButton == MouseButton.MouseWheelUp) { return MathF.Max(0f, wheel); }
                if (binding.MouseButton == MouseButton.MouseWheelDown) { return MathF.Max(0f, -wheel); }
                bool down = Down(control, Keyboard.GetState());
                bool pressed = down && !held;
                held = down;
                return pressed ? 1f : 0f;
            }
#endif
            return MathF.Max(0f, control == Control.ZoomIn ? wheel : -wheel);
        }
    }
}
