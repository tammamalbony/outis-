namespace AgentSync.Desktop;

internal sealed class DesktopChatLifecycle
{
    private readonly string marker = Guid.NewGuid().ToString("N");
    private bool sendAttempted;
    private bool searchConfirmed;
    private string? requestedCleanup;

    internal string Title => $"AgentSync test {marker}";
    internal string Reply => $"AGENTSYNC-{marker}";
    internal string Prompt => $"This is a temporary AgentSync Desktop control test. " +
        $"Name this conversation exactly: {Title}. Reply with only this code: {Reply}";

    internal (string Detection, string Validation, string Confirmation) StepEvidence(int index) => index switch
    {
        0 => ("Check the workspace and find its main New Chat control.",
            "If Codex is active, switch to ChatGPT and verify the switch before opening a chat.",
            "Windows accepts the request. Step 2 confirms the new view."),
        1 => ("Read the chat toolbar, welcome screen, composer, Voice, and conversation markers.",
            "Require a new-chat view, no submitted messages or replies, and an empty composer. Placeholder text does not count.",
            "Report which new-chat evidence was found and whether the empty composer was verified."),
        2 => ("Recheck the new chat and locate its unique composer.",
            "Require an empty composer before entering the unique prompt.", "Read the composer and compare it with the full prompt."),
        3 => ("Read the composer through Windows accessibility.",
            "Compare the entire readback with the generated prompt, allowing editor padding and line wrapping.", "Advance only when every word and the test code match."),
        4 => ("Find the enabled Send button next to the composer.",
            "Require the same exact draft and avoid repeating an uncertain Send.", "Confirm the composer emptied, then verify delivery in Step 6."),
        5 => ("Read the latest submitted message from the chat.",
            "Compare it with the unique prompt, allowing line wrapping.", "Advance only when the submitted message matches."),
        6 => ("Read the latest reply and the Stop control.",
            "Require a finished reply that contains only this run's exact code.", "Confirm the reply belongs to the verified test prompt."),
        7 => ("Read the title from ChatGPT’s chat toolbar.",
            $"Require “{Title}”. Use Chat actions → Rename if needed.",
            "Confirm the title and both test messages in the same chat."),
        8 => ("Find the exact test title in ChatGPT search.",
            "Require an exact search result.", "Open the result and verify the displayed title."),
        9 => ("Read the reopened conversation title, last message, and last response.",
            "Match all three to the current run.", "Confirm the search opened the same temporary chat."),
        10 => ("Check whether the verified test chat is still open.",
            "Use Delete, or Archive if Delete is unavailable, on the verified temporary chat.", "Verify cleanup in ChatGPT or pause for operator confirmation."),
        _ => throw new ArgumentOutOfRangeException(nameof(index)),
    };

    internal (bool Ready, string Result) Create()
    {
        var switched = "";
        if (DesktopChat.Observe().Workspace == "Codex")
        {
            switched = DesktopChat.SwitchWorkspace("ChatGPT");
            if (DesktopChat.Observe().Workspace != "ChatGPT")
                return (false, switched + " Select ChatGPT in the workspace menu and retry.");
            switched += " ";
        }

        var result = DesktopChat.OpenNewChat();
        return (result.StartsWith("New Chat requested", StringComparison.Ordinal), switched + result);
    }

    internal (bool Ready, string Result) CheckNewChat() =>
        DesktopChat.CheckNewView(requireKnownWorkspace: false);

    internal static bool IsFreshConversation(DesktopChat.ConversationSnapshot? chat) =>
        chat is { IsNew: true, HasTurnMarkers: false, LastMessage: null, LastResponse: null };

    internal static (bool Ready, string Result) CheckNewChat(
        DesktopChat.ConversationSnapshot? snapshot, (bool Supported, string Detail) composer)
    {
        if (snapshot is null) return (false, "ChatGPT Desktop could not be read.");
        var messages = $"Last message: {(snapshot.LastMessage is null ? "none" : "present")}; " +
            $"last response: {(snapshot.LastResponse is null ? "none" : "present")}.";
        var details = $"View: {snapshot.NewChatEvidence}. {messages} Composer: {composer.Detail}";
        return (IsFreshConversation(snapshot) && composer.Supported, details);
    }

    internal (bool Ready, string Result) Post()
    {
        // Posting a draft can change the toolbar before UI Automation has
        // finished updating. On retry, verify the unique existing draft first.
        if (CheckDraft().Ready)
            return (true, "This run's draft is already present and verified. No text was entered again.");
        var fresh = CheckNewChat();
        return fresh.Ready ? DesktopChat.TestDraft(Prompt, false) : fresh;
    }

    internal (bool Ready, string Result) CheckDraft()
    {
        var draft = DesktopChat.ReadCurrentComposer();
        return draft.Supported && DesktopChat.DraftMatches(draft.Detail, Prompt)
            ? (true, "Composer readback matched the complete test prompt, allowing editor padding and line wrapping.")
            : (false, "The composer did not return the test prompt. " +
                DesktopChat.DraftReadbackDetails(draft.Supported ? draft.Detail : null, Prompt));
    }

    internal (bool Ready, string Result) Send()
    {
        if (CheckMessage().Ready) return (true, "The unique test prompt is already present in the chat.");
        if (sendAttempted)
            return (false, "A Send attempt could not be confirmed. Inspect the chat before starting another run.");
        var draft = CheckDraft();
        if (!draft.Ready) return draft;
        sendAttempted = true;
        var result = DesktopChat.SendTestDraft(Prompt);
        if (!result.Supported && (result.Detail == "No unique enabled Send button was found near the composer." ||
            result.Detail == "The enabled Send button could not be activated."))
            sendAttempted = false;
        return result;
    }

    internal (bool Ready, string Result) CheckMessage()
    {
        var conversation = DesktopChat.ReadCurrentConversation();
        return MatchesMessage(conversation)
            ? (true, "Last submitted message matched the unique test prompt.")
            : (false, "Last submitted message could not be matched. " +
                DesktopChat.DraftReadbackDetails(conversation?.LastMessage, Prompt));
    }

    internal (bool Ready, string Result) CheckReply()
    {
        var snapshot = DesktopChat.Observe();
        if (snapshot.Window != "Detected" || snapshot.Controls.GetValueOrDefault("Stop") != "Not detected")
            return (false, "Wait for ChatGPT to finish responding and check again.");
        return MatchesMessage(snapshot.Conversation) && MatchesReply(snapshot.Conversation)
            ? (true, "Stop is absent and the latest response matches the exact reply code.")
            : (false, "Expected the latest response to contain only the test reply code. " +
                DesktopChat.DraftReadbackDetails(snapshot.Conversation?.LastResponse, Reply));
    }

    internal (bool Ready, string Result) CheckTitle()
    {
        var snapshot = DesktopChat.ReadCurrentConversation();
        if (!MatchesMessage(snapshot) || !MatchesReply(snapshot))
            return (false, "The open chat could not be tied to this test run. Check the prompt and reply.");
        return snapshot?.Title == Title
            ? (true, $"Detected exact chat title: {Title}.")
            : (false, $"Detected title: {snapshot?.Title ?? "unavailable"}. Rename this test chat to “{Title}”, then retry.");
    }

    internal (bool Ready, string Result) Search()
    {
        searchConfirmed = false;
        var result = DesktopChat.Search(Title);
        searchConfirmed = result.StartsWith("Opened ", StringComparison.Ordinal);
        return (searchConfirmed, result);
    }

    internal (bool Ready, string Result) CheckReopened() =>
        searchConfirmed ? CheckTitle() : (false, "The exact title has not been reopened from search.");

    internal string CleanUpTestChat(bool autoConfirm = false)
    {
        if (requestedCleanup is not null) return requestedCleanup;
        var chat = DesktopChat.ReadCurrentConversation();
        if (!searchConfirmed || chat is null || chat.Title != Title || !MatchesMessage(chat) || !MatchesReply(chat))
            return "Reopen the verified test chat from Step 9 before cleanup.";
        var result = DesktopChat.RunCurrentChatCommand(chat, archive: false, allowArchiveFallback: true, confirmTestDeletion: autoConfirm);
        if (result.Contains(" requested for “", StringComparison.Ordinal)) requestedCleanup = result;
        return result;
    }

    internal (bool Ready, string Result) CheckAutomaticCleanup()
    {
        var result = CleanUpTestChat(autoConfirm: true);
        if (requestedCleanup is null) return (false, result);
        for (var attempt = 0; attempt < 12; attempt++)
        {
            if (ArchiveWasRequested && DesktopChat.CheckArchiveNotice(Title))
                return (true, "Archive confirmed by ChatGPT. Delete was unavailable.");
            if (!ArchiveWasRequested && CanConfirmDeletion().Ready)
            {
                return (true, result + " The test chat closed.");
            }
            Thread.Sleep(150);
        }
        return ArchiveWasRequested
            ? (false, "Archive was requested. If ChatGPT archived the chat, use I archived the test chat to confirm.")
            : (false, result + " If the dialog is still open, confirm it in ChatGPT and resume Auto-run.");
    }

    internal bool ArchiveWasRequested => requestedCleanup?.StartsWith("Archive", StringComparison.Ordinal) == true;

    internal (bool Ready, string Result) CanConfirmDeletion()
    {
        var snapshot = DesktopChat.ReadCurrentConversation();
        if (!searchConfirmed || snapshot is null)
            return (false, "First verify the reopened chat and keep ChatGPT Desktop available.");
        if (snapshot.Title == Title || MatchesMessage(snapshot) || MatchesReply(snapshot))
            return (false, $"The test chat is still open. Delete only “{Title}” from ChatGPT's Chat actions menu.");
        return (true, "The verified test chat is no longer open.");
    }

    internal static string Normalize(string text) =>
        string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private bool MatchesMessage(DesktopChat.ConversationSnapshot? snapshot) =>
        snapshot?.LastMessage is { } message && DesktopChat.DraftMatches(message, Prompt);

    private bool MatchesReply(DesktopChat.ConversationSnapshot? snapshot) =>
        DesktopChat.DraftMatches(snapshot?.LastResponse, Reply);
}
