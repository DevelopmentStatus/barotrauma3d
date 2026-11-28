using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace Barotrauma3D.Gameplay;

/// <summary>
/// Reads the first connected game controller once per game logic step and presses stock Barotrauma actions with it.
/// Buttons feed the character's input keys (<c>Key.SetState</c>) and the global action checks
/// (<c>PlayerInput.KeyHit/KeyDown(InputType)</c>), so every stock check sees them as if the bound key was used.
/// The 3D movement adapter and camera read the sticks directly.
/// </summary>
internal static class GamepadInput
{
    private const float TriggerThreshold = 0.5f;
    private const float StickThreshold = 0.5f;
    internal const float DefaultLookDegreesPerSecond = 200f;
    /// <summary>Pitch turns slower than yaw at the same deflection.</summary>
    internal const float PitchScale = 0.7f;
    /// <summary>Look speed multiplier while the stock Aim action is held.</summary>
    internal const float AimLookScale = 0.5f;

    // Pad bindings for stock actions. Movement, crouch and ragdoll are rewritten by the 3D adapter while it is active.
    private static readonly (string Action, Buttons Button)[] Layout =
    [
        ("Select", Buttons.X),
        ("Use", Buttons.Y),
        ("Deselect", Buttons.B),
        ("Shoot", Buttons.RightTrigger),
        ("Aim", Buttons.LeftTrigger),
        ("Up", Buttons.A),
        ("Down", Buttons.DPadDown),
        ("Ragdoll", Buttons.DPadRight),
        ("Health", Buttons.DPadUp),
        ("ToggleRun", Buttons.LeftStick),
        ("SelectPreviousCharacter", Buttons.LeftShoulder),
        ("SelectNextCharacter", Buttons.RightShoulder),
        ("InfoTab", Buttons.Back),
    ];

    private static Func<bool>? blocked;
    private static FieldInfo? keyType, keyHit, keyHeld, keyHitQueue, keyHeldQueue;
    private static PropertyInfo? mouseOn;
    private static int shootIndex = -1, attackIndex = -1, upIndex = -1, downIndex = -1, leftIndex = -1, rightIndex = -1;
    private static Buttons[] actionButtons = [];
    private static bool[] held = [];
    private static bool[] hit = [];
    private static bool any;
    private static GamePadState state;
    private static GamePadState previous;
    private static int index = -1;
    private static string name = "";
    private static bool failed;

    internal static bool Connected => index >= 0;
    internal static float LookDegreesPerSecond { get; private set; } = DefaultLookDegreesPerSecond;
    internal static bool InvertY { get; private set; }
    /// <summary>Left stick, after the circular dead zone. +Y is forward.</summary>
    internal static Vector2 Move => Live ? state.ThumbSticks.Left : Vector2.Zero;
    /// <summary>Right stick, after the circular dead zone. +Y is up.</summary>
    internal static Vector2 Look => Live ? state.ThumbSticks.Right : Vector2.Zero;
    private static bool Live => index >= 0 && !failed && state.IsConnected;

    internal static bool Down(Buttons button) => Live && IsDown(state, button);
    internal static bool Pressed(Buttons button) => Live && IsDown(state, button) && !IsDown(previous, button);

    internal static void Install(Assembly assembly, Func<bool> inputBlocked)
    {
        try
        {
            blocked = inputBlocked;
            Type Get(string typeName) => assembly.GetType($"Barotrauma.{typeName}", throwOnError: true)!;
            Type key = Get("Key"), input = Get("InputType"), playerInput = Get("PlayerInput"), gui = Get("GUI");
            keyType = Required(AccessTools.Field(key, "inputType"), "Key.inputType");
            keyHit = Required(AccessTools.Field(key, "hit"), "Key.hit");
            keyHeld = Required(AccessTools.Field(key, "held"), "Key.held");
            keyHitQueue = Required(AccessTools.Field(key, "hitQueue"), "Key.hitQueue");
            keyHeldQueue = Required(AccessTools.Field(key, "heldQueue"), "Key.heldQueue");
            mouseOn = AccessTools.Property(gui, "MouseOn");

            int count = Enum.GetValues(input).Length;
            actionButtons = new Buttons[count];
            held = new bool[count];
            hit = new bool[count];
            foreach ((string action, Buttons button) in Layout)
            {
                actionButtons[Index(action)] = button;
            }
            int Index(string action) => Convert.ToInt32(Enum.Parse(input, action), CultureInfo.InvariantCulture);
            shootIndex = Index("Shoot");
            attackIndex = Index("Attack");
            upIndex = Index("Up");
            downIndex = Index("Down");
            leftIndex = Index("Left");
            rightIndex = Index("Right");

            var harmony = new Harmony("barotrauma3d.gamepad");
            harmony.Patch(RequiredMethod(playerInput, "Update", typeof(double)), postfix: Patch(nameof(AfterInputUpdate)));
            harmony.Patch(RequiredMethod(key, "SetState", Type.EmptyTypes), postfix: Patch(nameof(AfterKeyState)));
            harmony.Patch(RequiredMethod(playerInput, "KeyHit", input), postfix: Patch(nameof(ActionHit)));
            harmony.Patch(RequiredMethod(playerInput, "KeyDown", input), postfix: Patch(nameof(ActionDown)));
            harmony.Patch(RequiredMethod(playerInput, "KeyHit", typeof(Keys)), postfix: Patch(nameof(EscapeHit)));
            TestLog.Write("Gamepad input ready.");
        }
        catch (Exception error)
        {
            failed = true;
            TestLog.Write($"Gamepad input unavailable. {error}");
        }
    }

    internal static string Command(string[] words)
    {
        if (words is ["pad", "speed", var text])
        {
            if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ||
                !float.IsFinite(value) || value is < 20f or > 720f)
            {
                return "Use :3d pad speed <20 to 720 degrees per second>.";
            }
            LookDegreesPerSecond = value;
        }
        else if (words is ["pad", "invert", "on" or "off"])
        {
            InvertY = words[2] == "on";
        }
        else if (words is not ["pad"])
        {
            return "Use :3d pad, pad speed <degrees per second>, or pad invert on|off.";
        }
        if (failed) { return "Gamepad input is unavailable on this build. See barotrauma3d-test.log."; }
        string device = Connected ? $"{name} (player {index + 1})" : "none connected";
        return FormattableString.Invariant(
            $"Gamepad: {device}. Look speed: {LookDegreesPerSecond:0.#}°/s. Invert Y: {InvertY}. Input blocked: {blocked?.Invoke() ?? false}. Move ({Move.X:F2}, {Move.Y:F2}). Look ({Look.X:F2}, {Look.Y:F2}).");
    }

    private static void Poll()
    {
        int found = -1;
        GamePadState current = default;
        int slots = Math.Min(GamePad.MaximumGamePadCount, 4);
        for (int i = 0; i < slots; i++)
        {
            current = GamePad.GetState(i, GamePadDeadZone.Circular, GamePadDeadZone.Circular);
            if (current.IsConnected) { found = i; break; }
        }
        if (found != index)
        {
            name = found >= 0 ? GamePad.GetCapabilities(found).DisplayName ?? "Gamepad" : "";
            TestLog.Write(found >= 0 ? $"Gamepad connected: {name} (player {found + 1})." : "Gamepad disconnected.");
            index = found;
            previous = default;
        }
        else { previous = state; }

        // Unfocused window or a focused text field: report a neutral pad so nothing leaks through.
        // Menus stay reachable so Start can close them; the stock code already ignores actions under blocking menus.
        state = found >= 0 && blocked?.Invoke() != true ? current : default;

        any = false;
        Vector2 stick = Move;
        for (int i = 0; i < actionButtons.Length; i++)
        {
            Buttons buttons = actionButtons[i];
            bool down = buttons != 0 && IsDown(state, buttons);
            bool before = buttons != 0 && IsDown(previous, buttons);
            // The left stick also drives the stock movement actions, which the vanilla view uses.
            if (i == upIndex) { down |= stick.Y > StickThreshold; before |= previous.ThumbSticks.Left.Y > StickThreshold; }
            else if (i == downIndex) { down |= stick.Y < -StickThreshold; before |= previous.ThumbSticks.Left.Y < -StickThreshold; }
            else if (i == leftIndex) { down |= stick.X < -StickThreshold; before |= previous.ThumbSticks.Left.X < -StickThreshold; }
            else if (i == rightIndex) { down |= stick.X > StickThreshold; before |= previous.ThumbSticks.Left.X > StickThreshold; }
            held[i] = down;
            hit[i] = down && !before;
            any |= down;
        }
    }

    private static bool IsDown(GamePadState pad, Buttons button) => pad.IsConnected && button switch
    {
        Buttons.LeftTrigger => pad.Triggers.Left > TriggerThreshold,
        Buttons.RightTrigger => pad.Triggers.Right > TriggerThreshold,
        _ => pad.IsButtonDown(button),
    };

    /// <summary>Stock <c>Key.SetState</c> rejects Shoot and Attack while the pointer is over a GUI element.</summary>
    private static bool Allowed(int action) =>
        action != shootIndex && action != attackIndex || mouseOn?.GetValue(null) is null;

    private static void AfterInputUpdate()
    {
        if (failed) { return; }
        try { Poll(); }
        catch (Exception error) { Fail(error); }
    }

    private static void AfterKeyState(object __instance)
    {
        if (!any || failed) { return; }
        try
        {
            int action = Convert.ToInt32(keyType!.GetValue(__instance), CultureInfo.InvariantCulture);
            if ((uint)action >= (uint)held.Length || !held[action] || !Allowed(action)) { return; }
            keyHeld!.SetValue(__instance, true);
            keyHeldQueue!.SetValue(__instance, true);
            if (hit[action])
            {
                keyHit!.SetValue(__instance, true);
                keyHitQueue!.SetValue(__instance, true);
            }
        }
        catch (Exception error) { Fail(error); }
    }

    private static void ActionHit(object[] __args, ref bool __result)
    {
        if (__result || !any) { return; }
        int action = Convert.ToInt32(__args[0], CultureInfo.InvariantCulture);
        __result = (uint)action < (uint)hit.Length && hit[action];
    }

    private static void ActionDown(object[] __args, ref bool __result)
    {
        if (__result || !any) { return; }
        int action = Convert.ToInt32(__args[0], CultureInfo.InvariantCulture);
        __result = (uint)action < (uint)held.Length && held[action];
    }

    /// <summary>Start acts as Escape: it closes the open interface or toggles the pause menu.</summary>
    private static void EscapeHit(Keys __0, ref bool __result)
    {
        if (!__result && __0 == Keys.Escape && Pressed(Buttons.Start)) { __result = true; }
    }

    private static void Fail(Exception error)
    {
        failed = true;
        any = false;
        TestLog.Write($"Gamepad input disabled. {error}");
    }

    private static HarmonyMethod Patch(string method) => new(AccessTools.DeclaredMethod(typeof(GamepadInput), method));

    private static T Required<T>(T? member, string description) where T : class =>
        member ?? throw new MissingMemberException(description);

    private static MethodInfo RequiredMethod(Type type, string method, params Type[] args) =>
        AccessTools.DeclaredMethod(type, method, args) ?? throw new MissingMethodException(type.FullName, method);
}
