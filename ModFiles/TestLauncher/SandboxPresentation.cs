using System.Collections;
using System.Reflection;
using HarmonyLib;

internal sealed class SandboxPresentation
{
    private readonly object session;
    private readonly object crewManager;
    private readonly MethodInfo getCrew;
    private readonly PropertyInfo controlledCharacter;
    private readonly PropertyInfo consoleOpen;
    private readonly PropertyInfo roundDuration;
    private readonly FieldInfo messageBoxes;

    internal SandboxPresentation(Assembly game, object session)
    {
        this.session = session;
        Type character = game.GetType("Barotrauma.Character", throwOnError: true)!;
        Type console = game.GetType("Barotrauma.DebugConsole", throwOnError: true)!;
        Type box = game.GetType("Barotrauma.GUIMessageBox", throwOnError: true)!;
        controlledCharacter = AccessTools.Property(character, "Controlled");
        consoleOpen = AccessTools.Property(console, "IsOpen");
        roundDuration = AccessTools.Property(session.GetType(), "RoundDuration");
        messageBoxes = AccessTools.Field(box, "MessageBoxes");
        crewManager = AccessTools.Field(session.GetType(), "CrewManager").GetValue(session)
            ?? throw new InvalidOperationException("The sandbox has no crew manager.");
        getCrew = AccessTools.Method(crewManager.GetType(), "GetCharacters", Type.EmptyTypes);
    }

    internal void Prepare(Assembly game)
    {
        object? player = controlledCharacter.GetValue(null);
        if (player is null || !Crew().Contains(player))
        {
            throw new InvalidOperationException("The sandbox has no playable crew member.");
        }

        AccessTools.Property(crewManager.GetType(), "IsCrewMenuOpen").SetValue(crewManager, true);

        Type steam = game.GetType("Barotrauma.Steam.SteamManager", throwOnError: true)!;
        Type textManager = game.GetType("Barotrauma.TextManager", throwOnError: true)!;
        var errors = ((IEnumerable)AccessTools.Property(steam, "InitializationErrors").GetValue(null)!).Cast<object>().ToArray();
        if (errors.Length == 0) { return; }

        Type box = messageBoxes.DeclaringType!;
        PropertyInfo boxText = AccessTools.Property(box, "Text");
        PropertyInfo textBlockText = AccessTools.Property(boxText.PropertyType, "Text");
        MethodInfo closeBox = AccessTools.Method(box, "Close", Type.EmptyTypes);
        MethodInfo localize = AccessTools.Method(textManager, "Get", [errors[0].GetType()]);
        var warnings = errors.ToDictionary(error => localize.Invoke(null, [error])!.ToString()!, error => error.ToString(),
            StringComparer.Ordinal);

        foreach (object modal in Boxes().ToArray())
        {
            if (!box.IsInstanceOfType(modal) || boxText.GetValue(modal) is not object block ||
                textBlockText.GetValue(block)?.ToString() is not string text || !warnings.TryGetValue(text, out string? key))
            {
                continue;
            }

            closeBox.Invoke(modal, null);
            TestLog.Write($"Dismissed offline Steam startup warning ({key}). Steam initialization diagnostics remain in the game console.");
        }

        consoleOpen.SetValue(null, false);
    }

    internal string Status()
    {
        object? player = controlledCharacter.GetValue(null);
        // Names, so console commands that take a character name (severlimb, control, ...) can target the bots.
        string names = string.Join(", ", Crew().Select(c => HarmonyLib.Traverse.Create(c).Property("Name").GetValue()?.ToString()));
        return $"Crew: {Crew().Count()} ({names}). Player controlled: {player is not null}. " +
            $"Round time: {(float)roundDuration.GetValue(session)!:F1}s. " +
            $"Open message boxes: {Boxes().Count()}. Debug console open: {consoleOpen.GetValue(null)}.";
    }

    private IEnumerable<object> Crew() => ((IEnumerable)getCrew.Invoke(crewManager, null)!).Cast<object>();

    private IEnumerable<object> Boxes() => ((IEnumerable)messageBoxes.GetValue(null)!).Cast<object>();
}
