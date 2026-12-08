namespace AgentSync.Desktop;

// Read-only production observation, separate from the temporary test wizard. A matching title
// alone does not authorize mutation, and the search result is not a fabricated provider URL.
internal static class ProductionConversation
{
    internal static bool MatchesArchiveTarget(DesktopChatAdapter.ConversationSnapshot? chat, string title,
        string prompt, string response) =>
        chat is { IsNew: false, HasTurnMarkers: true } && chat.Title == title &&
        !string.IsNullOrWhiteSpace(prompt) && !string.IsNullOrWhiteSpace(response) &&
        DesktopPromptRecovery.Same(chat.LastMessage, prompt) && DesktopPromptRecovery.Same(chat.LastResponse, response);

    internal static DesktopChatAdapter.ConversationSnapshot? ObserveArchiveTarget(string title, string prompt, string response, bool requireKnownWorkspace = true)
    {
        var original = DesktopChatAdapter.Observe();
        var composer = DesktopChatAdapter.ReadCurrentComposer();
        if (!composer.Supported || composer.Detail != "" || !DesktopChatService.IsUsableWindow(original, requireKnownWorkspace) ||
            original.Controls.GetValueOrDefault("Stop") != "Not detected")
            return null;
        var opened = DesktopChatAdapter.Search(title, verifyAbsence: false, requireUnique: true);
        if (!opened.StartsWith("Opened the exact chat title match.", StringComparison.Ordinal))
            return null;
        var active = DesktopChatAdapter.Observe();
        return MatchesArchiveTarget(active.Conversation, title, prompt, response) &&
            DesktopChatAdapter.CanArchiveObservedChat(active.Conversation!, requireKnownWorkspace) ? active.Conversation : null;
    }

    internal static ProductionChatObservation ObserveVerified(DesktopPromptCommand command, bool reopen = true)
    {
        // Navigating away from a draft could lose it. Require a readable, empty composer
        // before automatic search; any existing draft needs deliberate operator reconciliation.
        var initialComposer = DesktopChatAdapter.ReadCurrentComposer();
        if (!initialComposer.Supported || initialComposer.Detail != "")
            return new(false, false, false, false, false, null, null, null);
        if (reopen)
        {
            // Exact-title results are ranked by activity when duplicate titles exist.
            // Other visible search results do not make this target ambiguous; verify
            // the selected conversation against the server-issued prompt below.
            var search = DesktopChatAdapter.Search(command.ExactTitle, verifyAbsence: false, requireUnique: false);
            if (!IsOpenedExactTitleResult(search))
                return new(false, false, false, false, false, null, null, null);
        }
        var snapshot = DesktopChatAdapter.Observe();
        var chat = snapshot.Conversation;
        var composer = DesktopChatAdapter.ReadCurrentComposer();
        var recheck = DesktopChatAdapter.ReadCurrentConversation();
        var planningRename = command.Role == "PLANNING" && command.Stage == DesktopPromptStage.A_INITIALIZE;
        if (chat != recheck || !DesktopChatService.IsUsableWindow(snapshot, command.Role != "PLANNING") || chat is null ||
            (!planningRename && !DesktopChatAdapter.HasSearchTitlePrefix(chat.Title, command.ExactTitle)) || chat.IsNew || !composer.Supported)
            return new(false, false, false, false, false, null, null, null);
        var common = DesktopChatObservation.FromSignals(snapshot, composer, command.Body);
        var idle = common.activity == "IDLE";
        var generating = common.activity == "WORKING";
        // The title is necessary, but we also correlate with either the previous accepted turn
        // or the exact current prompt. Ambiguous readback is not interpreted as absence.
        var verified = DesktopPromptRecovery.SameVisiblePrompt(chat.LastMessage, command.Body) ||
            DesktopPromptRecovery.SameVisiblePrompt(chat.LastMessage, command.PreviousPrompt) &&
            DesktopPromptRecovery.Same(chat.LastResponse, command.PreviousResponse);
        return new(verified, verified && DesktopChatAdapter.HasSearchTitlePrefix(chat.Title, command.ExactTitle), false, generating, idle, composer.Detail,
            chat.LastMessage, chat.LastResponse);
    }

    private static bool IsOpenedExactTitleResult(string result) =>
        result.StartsWith("Opened the exact chat title match.", StringComparison.Ordinal) ||
        result.StartsWith("Opened the latest exact title match.", StringComparison.Ordinal) ||
        result.StartsWith("Opened the first exact-title match.", StringComparison.Ordinal) ||
        result.StartsWith("Opened the top exact match.", StringComparison.Ordinal);

    internal static ProductionChatObservation ObserveNewDraft(bool requireKnownWorkspace)
    {
        var snapshot = DesktopChatAdapter.Observe();
        var chat = snapshot.Conversation;
        var composer = DesktopChatAdapter.ReadCurrentComposer();
        var newView = DesktopChatService.IsUsableWindow(snapshot, requireKnownWorkspace) && DesktopChatService.IsFreshConversation(chat);
        var idle = DesktopChatObservation.FromSignals(snapshot, composer).activity == "IDLE";
        return new(newView && composer.Supported, false, newView, false, idle, composer.Supported ? composer.Detail : null,
                   chat?.LastMessage, chat?.LastResponse);
    }
}
