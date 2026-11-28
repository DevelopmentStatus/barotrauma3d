using Barotrauma;

namespace BarotraumaAutoPlay;

/// <summary>
/// Answers outpost event conversations and dismisses info pop-ups while Auto-Play runs, the way a player would:
/// by clicking the dialog's own buttons, so events advance through their normal code paths.
/// </summary>
internal sealed class EventResponder
{
    private const double ReadDelay = 1.5;
    private readonly Dictionary<GUIButton, double> seenAt = [];
    private readonly Dictionary<GUIMessageBox, double> answeredAt = [];

    private Character? player;

    internal void Update(Character? asPlayer)
    {
        player = asPlayer;
        foreach (var box in GUIMessageBox.MessageBoxes.OfType<GUIMessageBox>().ToList())
        {
            // The round summary drives the campaign transition itself.
            if (box.Closed || box.UserData is RoundSummary) { continue; }
            bool conversation = box.UserData as string == "ConversationAction" ||
                box.UserData is Pair<string, ushort> { First: "ConversationAction" };
            if (conversation) { AnswerConversation(box); }
            else { DismissInfo(box); }
        }
        foreach (var stale in seenAt.Keys.Where(b => b.Parent is null).ToList()) { seenAt.Remove(stale); }
        foreach (var stale in answeredAt.Keys.Where(b => b.Closed).ToList()) { answeredAt.Remove(stale); }
    }

    private void AnswerConversation(GUIMessageBox box)
    {
        var buttons = box.GetAllChildren<GUIButton>().Where(b => b.Enabled && b.Visible && b.CanBeFocused).ToList();
        var options = buttons.Where(b => b.UserData is int).ToList();
        if (options.Count == 0)
        {
            if (buttons.FirstOrDefault(b => b.UserData as string == "ContinueButton") is { } next)
            {
                if (Ready(next))
                {
                    Log.Write($"Auto-Play continued an event conversation: \"{Summary(box)}\".");
                    Click(next);
                }
                return;
            }
            // Answered with an option that keeps the box up: once no follow-up line arrives, close it like the player would.
            if (!answeredAt.TryGetValue(box, out double since)) { answeredAt[box] = since = Timing.TotalTime; }
            if (Timing.TotalTime - since >= ReadDelay * 1.5)
            {
                Log.Write($"Auto-Play closed a finished event conversation: \"{Summary(box)}\".");
                box.Close();
                answeredAt.Remove(box);
            }
            return;
        }
        answeredAt.Remove(box);
        if (!options.All(Ready)) { return; }

        // Only the newest set of options is live; older ones are disabled by the game.
        var action = ConversationAction.lastActiveAction;
        var choice = options.OrderByDescending(b => action is null ? 0 : Score(action, (int)b.UserData))
            .ThenBy(b => (int)b.UserData).First();
        int index = (int)choice.UserData;
        string text = choice.Text?.Value ?? $"option {index}";
        Log.Write($"Auto-Play answered an event conversation with \"{text}\" " +
            $"(scores {string.Join(", ", options.Select(b => $"{b.Text?.Value}: {(action is null ? 0 : Score(action, (int)b.UserData)):0.#}"))}).");
        Click(choice);
    }

    private static readonly string[] Destructive =
        ["quit", "exit", "main menu", "abandon", "leave behind", "left behind", "delete", "discard", "fire ", "dismiss crew", "give up", "retire", "lose",
         "overwrite", "reset", "kick", "ban ", "surrender", "permanently", "unsaved", "without saving", "sell all", "scrap"];
    private static readonly string[] GoAhead = ["ok", "continue", "accept", "confirm", "yes", "close", "proceed", "got it", "next", "done"];
    private static readonly string[] Decline = ["no", "cancel", "back", "stay", "decline", "not now"];

    /// <summary>
    /// Auto-Play makes every choice itself. Notices are acknowledged; questions get the go-ahead answer,
    /// unless the question or the button itself is about something destructive, where it declines.
    /// </summary>
    private void DismissInfo(GUIMessageBox box)
    {
        var buttons = box.Buttons.Where(b => b.Enabled && b.Visible).ToList();
        if (buttons.Count == 0 || !buttons.All(Ready)) { return; }

        static string Label(GUIButton b) => (b.Text?.Value ?? "").Trim().ToLowerInvariant();
        // Button labels match whole words ("no" must not match "notice"); the question text matches phrases.
        static bool Has(string label, string[] words)
        {
            var parts = label.Split([' ', ',', '.', '!', '?'], StringSplitOptions.RemoveEmptyEntries);
            return words.Any(w => label == w || (w.Contains(' ') ? label.Contains(w) : parts.Contains(w)));
        }
        string question = Summary(box).ToLowerInvariant() + " " + (box.Header?.Text?.SanitizedValue ?? "").ToLowerInvariant();
        bool risky = Destructive.Any(question.Contains);

        GUIButton choice =
            (risky ? buttons.FirstOrDefault(b => Has(Label(b), Decline)) : null) ??
            buttons.Where(b => !Has(Label(b), Destructive)).FirstOrDefault(b => Has(Label(b), GoAhead)) ??
            // A question Auto-Play doesn't recognise gets the neutral answer (cancel, back) rather than a guess.
            (buttons.Count > 1 ? buttons.FirstOrDefault(b => Has(Label(b), Decline)) : null) ??
            buttons.FirstOrDefault(b => !Has(Label(b), Destructive)) ??
            buttons.First();
        string verb = buttons.Count == 1 ? "dismissed a notice" : $"answered a prompt with \"{Label(choice)}\"";
        Log.Write($"Auto-Play {verb}: \"{Summary(box)}\" (options: {string.Join(" / ", buttons.Select(Label))}).");
        Click(choice);
        if (buttons.Count == 1 && !box.Closed) { box.Close(); }
    }

    // Options can make "the player" say their line, so click as the Auto-Play character (backing field: no camera reset).
    /// <summary>
    /// The end-of-round summary (crew, reputation, missions) is a frame among the message boxes, not a GUIMessageBox.
    /// Its Close button only shows once the next level has loaded; Auto-Play presses it after a short read.
    /// </summary>
    internal void CloseRoundSummary()
    {
        foreach (var frame in GUIMessageBox.MessageBoxes.Where(b => b.UserData is RoundSummary).ToList())
        {
            if (((RoundSummary)frame.UserData).ContinueButton is { Visible: true, Enabled: true } close && close.Parent is not null &&
                Ready(close))
            {
                close.OnClicked?.Invoke(close, close.UserData);
                Log.Write("Auto-Play closed the round summary.");
            }
        }
    }

    private void Click(GUIButton button)
    {
        bool stand = player is not null && Character.controlled is null;
        if (stand) { Character.controlled = player; }
        try { button.OnClicked?.Invoke(button, button.UserData); }
        finally { if (stand) { Character.controlled = null; } }
    }

    // Give the text a moment on screen before answering, so the 3D view and logs show what happened.
    private bool Ready(GUIButton button)
    {
        if (!seenAt.TryGetValue(button, out double first)) { seenAt[button] = first = Timing.TotalTime; }
        return Timing.TotalTime - first >= ReadDelay;
    }

    private static string Summary(GUIMessageBox box)
    {
        string text = box.GetAllChildren<GUITextBlock>().Select(t => t.Text?.SanitizedValue).LastOrDefault(t => !string.IsNullOrWhiteSpace(t)) ??
            box.Header?.Text?.SanitizedValue ?? "";
        text = text.Replace('\n', ' ');
        return text.Length > 90 ? text[..90] + "…" : text;
    }

    /// <summary>What picking this option is worth to the crew: money, reputation and experience count for,
    /// fights, injuries, lost items and hostile NPCs count against.</summary>
    private static float Score(ConversationAction action, int option)
    {
        if (option < 0 || option >= action.Options.Count) { return 0; }
        return action.Options[option].Actions.Sum(a => Score(a, depth: 0));
    }

    private static float Score(EventAction action, int depth)
    {
        if (depth > 5) { return 0; }
        float own = action switch
        {
            MoneyAction money => money.Amount / 100f,
            ReputationAction reputation => reputation.Increase * 2f,
            CombatAction => -100f,
            NPCChangeTeamAction team when team.TeamID != CharacterTeamType.FriendlyNPC && !team.AddToCrew => -60f,
            NPCChangeTeamAction { AddToCrew: true } => 8f,
            AfflictionAction affliction => -Math.Abs(affliction.Strength) / 4f,
            RemoveItemAction => -6f,
            SpawnAction spawn when !spawn.SpeciesName.IsEmpty && spawn.SpeciesName != CharacterPrefab.HumanSpeciesName => -25f,
            GiveExpAction or GiveSkillExpAction => 3f,
            // An event's mission offer is weighed by its other outcomes only: the captain can't vet its difficulty here.
            MissionAction => 0f,
            _ => 0f
        };
        // Branches (skill checks, RNG, follow-up conversations) are weighed a little less than direct outcomes.
        float nested = action.GetSubActions().Sum(sub => Score(sub, depth + 1)) * 0.6f;
        return own + nested;
    }
}
