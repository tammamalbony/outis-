namespace AgentSync.Desktop;

// Read-only production observation, separate from the temporary test wizard. A matching title
// alone does not authorize mutation, and the search result is not a fabricated provider URL.
internal static class ProductionConversation
{
    internal static bool MatchesArchiveTarget(DesktopChat.ConversationSnapshot? chat, string title,
        string prompt, string response) =>
        chat is { IsNew: false, HasTurnMarkers: true } && chat.Title == title &&
        !string.IsNullOrWhiteSpace(prompt) && !string.IsNullOrWhiteSpace(response) &&
        DesktopPromptRecovery.Same(chat.LastMessage, prompt) && DesktopPromptRecovery.Same(chat.LastResponse, response);

    internal static DesktopChat.ConversationSnapshot? ObserveArchiveTarget(string title, string prompt, string response)
    {
        var original = DesktopChat.Observe();
        var composer = DesktopChat.ReadCurrentComposer();
        if (!composer.Supported || composer.Detail != "" || original.Workspace != "ChatGPT" ||
            original.Controls.GetValueOrDefault("Stop") != "Not detected")
            return null;
        var opened = DesktopChat.Search(title, verifyAbsence: false, requireUnique: true);
        if (!opened.StartsWith("Opened the exact chat title match.", StringComparison.Ordinal))
            return null;
        var active = DesktopChat.Observe();
        return MatchesArchiveTarget(active.Conversation, title, prompt, response) &&
            DesktopChat.CanArchiveObservedChat(active.Conversation!) ? active.Conversation : null;
    }

    internal static ProductionChatObservation ObserveVerified(DesktopPromptCommand command)
    {
        // Navigating away from a draft could lose it. Require a readable, empty composer
        // before automatic search; any existing draft needs deliberate operator reconciliation.
        var initialComposer = DesktopChat.ReadCurrentComposer();
        if (!initialComposer.Supported || initialComposer.Detail != "")
            return new(false, false, false, false, false, null, null, null);
        var search = DesktopChat.Search(command.ExactTitle, verifyAbsence: false, requireUnique: true);
        if (!search.StartsWith("Opened the exact chat title match.", StringComparison.Ordinal))
            return new(false, false, false, false, false, null, null, null);
        var snapshot = DesktopChat.Observe();
        var chat = snapshot.Conversation;
        var composer = DesktopChat.ReadCurrentComposer();
        var recheck = DesktopChat.ReadCurrentConversation();
        if (chat != recheck || snapshot.Window != "Detected" || snapshot.Workspace != "ChatGPT" || chat is null ||
            chat.Title != command.ExactTitle || chat.IsNew || !composer.Supported)
            return new(false, false, false, false, false, null, null, null);
        var stop = snapshot.Controls.GetValueOrDefault("Stop");
        var idle = stop == "Not detected";
        var generating = stop == "Visible";
        // The title is necessary, but we also correlate with either the previous accepted turn
        // or the exact current prompt. Ambiguous readback is not interpreted as absence.
        var verified = DesktopPromptRecovery.Same(chat.LastMessage, command.Body) ||
            DesktopPromptRecovery.Same(chat.LastMessage, command.PreviousPrompt) &&
            DesktopPromptRecovery.Same(chat.LastResponse, command.PreviousResponse);
        return new(verified, verified, false, generating, idle, composer.Detail, chat.LastMessage, chat.LastResponse);
    }

    internal static ProductionChatObservation ObserveNewView()
    {
        var snapshot = DesktopChat.Observe();
        var chat = snapshot.Conversation;
        var composer = DesktopChat.ReadCurrentComposer();
        var idle = snapshot.Controls.GetValueOrDefault("Stop") == "Not detected";
        var blank = snapshot.Window == "Detected" && snapshot.Workspace == "ChatGPT" &&
            chat is { IsNew: true, HasTurnMarkers: false, LastMessage: null, LastResponse: null } &&
            composer.Supported && composer.Detail == "";
        // Blank does not mean owned. Only a continuously observed, authorized creation may use it.
        return new(blank && idle, false, blank, false, idle, composer.Supported ? composer.Detail : null,
            chat?.LastMessage, chat?.LastResponse);
    }

    internal static ProductionChatObservation ObserveNewDraft(string expectedDraft)
    {
        var snapshot = DesktopChat.Observe();
        var chat = snapshot.Conversation;
        var composer = DesktopChat.ReadCurrentComposer();
        var newView = snapshot.Window == "Detected" && snapshot.Workspace == "ChatGPT" &&
            chat is { IsNew: true, HasTurnMarkers: false, LastMessage: null, LastResponse: null };
        var idle = snapshot.Controls.GetValueOrDefault("Stop") == "Not detected";
        return new(newView && composer.Supported, false, newView, false, idle,
            composer.Supported ? composer.Detail : null, chat?.LastMessage, chat?.LastResponse);
    }
}
