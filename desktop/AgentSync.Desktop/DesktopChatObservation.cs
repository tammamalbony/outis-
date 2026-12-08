namespace AgentSync.Desktop;

// Matches schemas/chat-observation.schema.json. Null and UNKNOWN mean not verified.
internal sealed record CommonChatDetectors(bool? voice, bool? arrow, bool? stop);
internal sealed record CommonChatObservation(string chat, string activity, string prompt, string composer,
    CommonChatDetectors detectors, string? lastMessage, string? lastResponse, string? link, string? name,
    string chatType, string promptType, string workspace,
    Dictionary<string, bool?> controls, Dictionary<string, bool?> diagnostics,
    object search);

internal static class DesktopChatObservation
{
    internal static CommonChatObservation FromSignals(DesktopChatAdapter.DesktopSignals signals, (bool Supported, string Detail) composer, string? attemptedPrompt = null)
    {
        bool? Detection(string key)
        {
            if (signals.Window != "Detected") return null;
            return signals.Controls.GetValueOrDefault(key) switch
            {
                "Visible" or "Disabled" => true,
                "Not detected" => false,
                _ => null
            };
        }
        var stop = Detection("Stop");
        var voice = Detection("Voice");
        var arrow = Detection("Send arrow");
        var composerState = !composer.Supported || signals.Window != "Detected" ? "UNKNOWN" :
            composer.Detail == "" ? "EMPTY" : "NOT_EMPTY";
        bool? Visible(string key) => signals.Window != "Detected" ? null : signals.Controls.GetValueOrDefault(key) switch
        {
            "Visible" or "Disabled" => true,
            "Not detected" => false,
            _ => null
        };
        bool? Enabled(string key) => signals.Window != "Detected" ? null : signals.Controls.GetValueOrDefault(key) switch
        {
            "Visible" => true,
            "Disabled" or "Not detected" => false,
            _ => null
        };
        var conversation = signals.Conversation;
        var knownChat = conversation?.IsNew == true ||
            (!string.IsNullOrWhiteSpace(conversation?.Title) && !string.IsNullOrWhiteSpace(conversation?.LastMessage));
        var activity = composerState == "EMPTY" && stop == true ? "WORKING" :
            // ChatGPT can hide the voice control in Codex or compact composer layouts.
            // An empty composer and a positively absent Stop control are enough to call a
            // readable conversation idle; requiring Voice visibility leaves fresh chats
            // permanently UNKNOWN and prevents the server-authorized prompt from starting.
            composerState == "EMPTY" && stop == false && knownChat ? "IDLE" : "UNKNOWN";
        var submitted = composerState == "EMPTY" && !string.IsNullOrEmpty(attemptedPrompt) &&
            DesktopPromptRecovery.Same(conversation?.LastMessage, attemptedPrompt);
        var prompt = submitted ? "SUBMITTED" : composerState == "NOT_EMPTY" && arrow == true && signals.Controls.GetValueOrDefault("Send arrow") == "Visible"
            ? "READY" : "UNKNOWN";
        var chatType = signals.Window != "Detected" ? "UNKNOWN" : signals.Workspace == "Codex" ? "CODEX_DESKTOP" : "CHATGPT_DESKTOP";
        var promptType = signals.Mode is "Chat" or "Work" ? signals.Mode.ToUpperInvariant() : "UNKNOWN";
        var workspace = signals.Workspace switch { "ChatGPT" => "CHATGPT", "Codex" => "CODEX", _ => "UNKNOWN" };
        var controls = new Dictionary<string, bool?>
        {
            ["composerVisible"] = Visible("Composer"), ["voiceVisible"] = Visible("Voice"),
            ["sendVisible"] = Visible("Send arrow"), ["sendEnabled"] = Enabled("Send arrow"),
            ["stopVisible"] = Visible("Stop"), ["newChatVisible"] = Visible("New chat"),
            ["chatMenuVisible"] = Visible("Chat menu"), ["attachmentsVisible"] = Visible("Attachments"),
            ["archiveVisible"] = null, ["deleteVisible"] = null, ["chatModeVisible"] = Visible("Chat mode"),
            ["workModeVisible"] = Visible("Work mode"), ["effortVisible"] = Visible("Effort"),
            ["copyReplyVisible"] = Visible("Copy reply"), ["searchVisible"] = signals.Search?.Open
        };
        var diagnostics = new Dictionary<string, bool?>
        {
            ["windowDetected"] = signals.Window == "Unavailable" ? null : signals.Window == "Detected",
            ["workspaceDetected"] = signals.Window != "Detected" ? null : workspace != "UNKNOWN",
            ["composerDetected"] = Visible("Composer"),
            ["conversationDetected"] = conversation is null ? null : conversation.IsNew || !string.IsNullOrWhiteSpace(conversation.Title),
            ["lastMessageDetected"] = conversation is null ? null : conversation.LastMessage is not null,
            ["lastResponseDetected"] = conversation is null ? null : conversation.LastResponse is not null,
            ["searchDetected"] = signals.Search?.Open
        };
        return new(conversation?.IsNew == true ? "NEW" : "UNKNOWN", activity, prompt, composerState,
            new(voice, arrow, stop), conversation?.LastMessage, conversation?.LastResponse, null, conversation?.Title,
            chatType, promptType, workspace, controls, diagnostics,
            new { open = signals.Search?.Open, query = signals.Search?.Query, items = signals.Search?.Items ?? [] });
    }
}
