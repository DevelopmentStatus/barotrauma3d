using Barotrauma;
using Barotrauma.Plugins;
using BarotraumaModShared;
using HarmonyLib;
using Microsoft.Xna.Framework.Input;

namespace BarotraumaAutoPlay;

/// <summary>The Auto-Play key binding and the input checks around it.</summary>
internal static class AutoPlayInput
{
    internal const string ToggleSetting = "ToggleAutoPlay";
    private const Keys DefaultToggleKey = Keys.F6;
    private static KeyBindSetting? toggle;

    /// <summary>Adds the binding to Settings → Mod Settings → Barotrauma Auto-Play.</summary>
    internal static void Register(ISettingsService service)
    {
        service.RegisterSetting(new HeadingSetting("AutoPlay", SettingText.Get("barotraumaautoplay.category", "Auto-Play")));
        toggle = new KeyBindSetting(ToggleSetting, DefaultToggleKey.ToString(),
            SettingText.Get("barotraumaautoplay.ToggleAutoPlay.DisplayName", "Toggle Auto-Play"),
            SettingText.Optional("barotraumaautoplay.ToggleAutoPlay.Tooltip"));
        service.RegisterSetting(toggle);
    }

    internal static void Reset() => toggle = null;

    // Not inlined, so input tools that patch this method always take effect.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    internal static bool ToggleDown(KeyboardState keys)
    {
        Keys key = DefaultToggleKey;
        if (toggle?.Binding is { } binding)
        {
            if (binding.MouseButton != MouseButton.None) { return binding.IsDown(); }
            key = binding.Key;
        }
        return key != Keys.None && keys.IsKeyDown(key);
    }

    /// <summary>A movement key is held: the 3D mod's bindings when it is loaded, otherwise the stock ones.</summary>
    internal static bool MoveDown() => ThreeDView.MoveDown() ??
        (PlayerInput.KeyDown(InputType.Up) || PlayerInput.KeyDown(InputType.Down) ||
         PlayerInput.KeyDown(InputType.Left) || PlayerInput.KeyDown(InputType.Right));

    /// <summary>
    /// The Auto-Play keys work while an event conversation is on screen, so the player can hand the conversation
    /// over to Auto-Play instead of being stuck answering it first. Other menus and text fields still block them.
    /// </summary>
    // Not inlined: tools that drive Auto-Play patch this getter, and an inlined copy would ignore the patch.
    internal static bool ShortcutsAvailable
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        get => GameMain.Instance.IsActive && !GUI.InputBlockingMenuOpen && !CrewManager.IsCommandInterfaceOpen &&
            GUI.KeyboardDispatcher.Subscriber is null &&
            (GUIMessageBox.VisibleBox is not { } box || IsConversation(box.UserData));
    }

    private static bool IsConversation(object? userData) => userData is "ConversationAction" ||
        (userData is not null && Traverse.Create(userData).Field("First").GetValue() as string == "ConversationAction") ||
        (userData is not null && Traverse.Create(userData).Property("First").GetValue() as string == "ConversationAction");
}
