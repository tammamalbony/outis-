namespace AgentSync.Desktop;

internal sealed class DesktopChatLifecycle
{
    private readonly string marker = Guid.NewGuid().ToString("N");
    private bool sendAttempted;
    private bool searchConfirmed;

    internal string Title => $"AgentSync test {marker}";
    internal string Reply => $"AGENTSYNC-{marker}";
    internal string Prompt => $"This is a temporary AgentSync Desktop control test. " +
        $"Name this conversation exactly: {Title}. Reply with only this code: {Reply}";

    internal string Instructions(int index) => index switch
    {
        0 => "Start creates one temporary chat in the active workspace.",
        1 => "Requires a fresh conversation and empty composer readback. Voice can confirm the empty state.",
        2 => "The wizard writes a unique prompt into the confirmed new chat.",
        3 => "The composer must contain the exact prompt before Send can run.",
        4 => "Send uses the enabled control beside this composer. The wizard will not resend an uncertain request.",
        5 => "The latest submitted message must match this run's prompt.",
        6 => "Wait for Stop to disappear and the latest response to match the unique reply code.",
        7 => $"If needed, use Chat actions → Rename in ChatGPT. Set this exact title: {Title}",
        8 => "Search by the exact title. AgentSync attempts to open the matching result.",
        9 => "AgentSync checks the reopened title, submitted prompt, and reply code together.",
        11 => "AgentSync checks the Windows search results for an explicit no-results state.",
        _ => "Use Chat actions → Delete on the verified temporary chat, then record your confirmation."
    };

    internal (bool Ready, string Result) Create()
    {
        var result = DesktopChat.OpenNewChat();
        return (result.StartsWith("New Chat requested", StringComparison.Ordinal), result);
    }

    internal (bool Ready, string Result) CheckNewChat()
    {
        var snapshot = DesktopChat.ReadCurrentConversation();
        if (snapshot is not { IsNew: true, LastMessage: null, LastResponse: null })
            return (false, "A fresh chat could not be verified. Make sure the new conversation is open.");
        var composer = DesktopChat.ReadCurrentComposer();
        return composer is { Supported: true, Detail: "" }
            ? (true, "New chat detected and empty composer verified.")
            : (false, "The new chat must have a confirmed empty composer.");
    }

    internal (bool Ready, string Result) Post()
    {
        var fresh = CheckNewChat();
        return fresh.Ready ? DesktopChat.TestDraft(Prompt, false) : fresh;
    }

    internal (bool Ready, string Result) CheckDraft()
    {
        var draft = DesktopChat.ReadCurrentComposer();
        return draft.Supported && draft.Detail == Prompt
            ? (true, "Composer readback matched the complete test prompt.")
            : (false, "The composer did not return the exact test prompt.");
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

    internal (bool Ready, string Result) CheckMessage() =>
        MatchesMessage(DesktopChat.ReadCurrentConversation())
            ? (true, "Last submitted message matched the unique test prompt.")
            : (false, "The last submitted message has not been confirmed yet.");

    internal (bool Ready, string Result) CheckReply()
    {
        var snapshot = DesktopChat.Observe();
        if (snapshot.Window != "Detected" || snapshot.Controls.GetValueOrDefault("Stop") != "Not detected")
            return (false, "Wait for ChatGPT to finish responding and check again.");
        return MatchesMessage(snapshot.Conversation) && MatchesReply(snapshot.Conversation)
            ? (true, "Stop is absent and the latest response matches the exact reply code.")
            : (false, "Expected the latest response to contain only the test reply code.");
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

    internal (bool Ready, string Result) CanConfirmDeletion()
    {
        var snapshot = DesktopChat.ReadCurrentConversation();
        if (!searchConfirmed || snapshot is null)
            return (false, "First verify the reopened chat and keep ChatGPT Desktop available.");
        if (snapshot.Title == Title || MatchesMessage(snapshot) || MatchesReply(snapshot))
            return (false, $"The test chat is still open. Delete only “{Title}” from ChatGPT's Chat actions menu.");
        return (true, "The verified test chat is no longer open.");
    }

    internal (bool Ready, string Result) CheckDeleted()
    {
        var result = DesktopChat.Search(Title, verifyAbsence: true);
        return (result == "Search confirmed no results for the exact title.", result);
    }

    internal static string Normalize(string text) =>
        string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private bool MatchesMessage(DesktopChat.ConversationSnapshot? snapshot) =>
        snapshot?.LastMessage is { } message && Normalize(message) == Normalize(Prompt);

    private bool MatchesReply(DesktopChat.ConversationSnapshot? snapshot) =>
        snapshot?.LastResponse?.Trim() == Reply;
}
