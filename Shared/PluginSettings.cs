using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

// Compiled into both Barotrauma 3D and Barotrauma Auto-Play. The vanilla settings service has no key binding type,
// so these add one (laid out like the game's Controls tab) and a section heading.
namespace BarotraumaModShared;

/// <summary>A key or mouse binding, stored by name ("W", "F8", "MouseWheelUp").</summary>
internal sealed class KeyBindSetting : BaseSetting<string>
{
    private GUIButton? button;
    private bool listening, startedThisFrame;

    internal KeyBindSetting(string name, string defaultValue, LocalizedString label, LocalizedString? toolTip = null)
        : base(name.ToIdentifier(), defaultValue)
    {
        Label = label;
        ToolTip = toolTip;
        ShowInUI = true;
    }

    internal LocalizedString Label { get; }
    internal LocalizedString? ToolTip { get; }

    /// <summary>The applied binding; an unreadable saved value falls back to the default.</summary>
    internal KeyOrMouse Binding => Parse(Value) ?? Parse(DefaultValue) ?? new KeyOrMouse(Keys.None);

    internal bool IsDown() => Binding.IsDown();

    internal void CancelCapture() => listening = false;

    internal static KeyOrMouse? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) { return null; }
        if (Enum.TryParse(text, ignoreCase: true, out MouseButton mouse) && mouse != MouseButton.None) { return new KeyOrMouse(mouse); }
        if (Enum.TryParse(text, ignoreCase: true, out Keys key)) { return new KeyOrMouse(key); }
        return null;
    }

    private static string Format(KeyOrMouse binding) =>
        binding.MouseButton != MouseButton.None ? binding.MouseButton.ToString() : binding.Key.ToString();

    public override void Load(XElement element) => Value = Parse(element.GetAttributeString("value", DefaultValue)) is { } binding ? Format(binding) : DefaultValue;
    public override void Save(XElement element) => element.SetAttributeValue("value", Value);
    public override void WriteMessage(IWriteMessage message) => message.WriteString(Value);
    public override void ReadMessage(IReadMessage message) => Value = message.ReadString();

    public override void Revert()
    {
        base.Revert();
        CancelCapture();
    }

    public override void CreateUI()
    {
        MainUI = new GUIFrame(new RectTransform((1f, 0.06f), null), style: null);
        var row = new GUILayoutGroup(new RectTransform(Vector2.One, MainUI.RectTransform), isHorizontal: true) { Stretch = true };
        var label = new GUITextBlock(new RectTransform((0.6f, 1f), row.RectTransform), Label, font: GUIStyle.SmallFont);
        if (ToolTip is not null) { label.ToolTip = ToolTip; }
        button = new GUIButton(new RectTransform((0.4f, 1f), row.RectTransform), NameOf(PendingValue), style: "GUITextBoxNoIcon")
        {
            OnClicked = (_, _) =>
            {
                listening = !listening;
                startedThisFrame = listening;
                return true;
            },
            OnAddedToGUIUpdateList = component =>
            {
                component.Enabled = CanClientEdit;
                ((GUIButton)component).Selected = listening;
                ((GUIButton)component).Text = listening ? "..." : NameOf(PendingValue);
            }
        };
        if (ToolTip is not null) { button.ToolTip = ToolTip; }
        new GUICustomComponent(new RectTransform(Vector2.Zero, MainUI.RectTransform), onUpdate: (_, _) => Listen());
    }

    private static LocalizedString NameOf(string value) => Parse(value)?.Name ?? value;

    private void Listen()
    {
        if (!listening) { return; }
        if (startedThisFrame)
        {
            // The click that opened the binding is still being reported this frame.
            startedThisFrame = false;
            return;
        }
        KeyOrMouse? pressed = null;
        Keys[] keys = PlayerInput.GetKeyboardState.GetPressedKeys();
        if (keys.Length > 0)
        {
            if (keys.Contains(Keys.Escape)) { listening = false; return; }
            pressed = keys[0];
        }
        else if (PlayerInput.PrimaryMouseButtonClicked()) { pressed = MouseButton.PrimaryMouse; }
        else if (PlayerInput.SecondaryMouseButtonClicked()) { pressed = MouseButton.SecondaryMouse; }
        else if (PlayerInput.MidButtonClicked()) { pressed = MouseButton.MiddleMouse; }
        else if (PlayerInput.Mouse4ButtonClicked()) { pressed = MouseButton.MouseButton4; }
        else if (PlayerInput.Mouse5ButtonClicked()) { pressed = MouseButton.MouseButton5; }
        else if (PlayerInput.MouseWheelUpClicked()) { pressed = MouseButton.MouseWheelUp; }
        else if (PlayerInput.MouseWheelDownClicked()) { pressed = MouseButton.MouseWheelDown; }
        if (pressed is null) { return; }
        PendingValue = Format(pressed);
        listening = false;
    }
}

/// <summary>A section title in the mod's settings list. It has no value and is never saved.</summary>
internal sealed class HeadingSetting : BaseSetting<bool>
{
    internal LocalizedString Label { get; }

    internal HeadingSetting(string name, LocalizedString text) : base(("heading." + name).ToIdentifier(), false)
    {
        Label = text;
        ShowInUI = true;
    }

    public override void Load(XElement element) { }
    public override void Save(XElement element) { }
    public override void WriteMessage(IWriteMessage message) { }
    public override void ReadMessage(IReadMessage message) { }

    public override void CreateUI()
    {
        MainUI = new GUIFrame(new RectTransform((1f, 0.07f), null), style: null);
        new GUITextBlock(new RectTransform(Vector2.One, MainUI.RectTransform), Label, font: GUIStyle.SubHeadingFont,
            textAlignment: Alignment.BottomLeft);
    }
}

internal static class SettingText
{
    /// <summary>The text for <paramref name="key"/>, or <paramref name="fallback"/> when the package's texts lack it.</summary>
    internal static LocalizedString Get(string key, string fallback) =>
        TextManager.ContainsTag(key) ? TextManager.Get(key) : (LocalizedString)fallback;

    internal static LocalizedString? Optional(string key) => TextManager.ContainsTag(key) ? TextManager.Get(key) : null;
}
