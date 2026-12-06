namespace AgentSync.Desktop;

// Matches schemas/chat-observation.schema.json. Null and UNKNOWN mean not verified.
internal sealed record CommonChatDetectors(bool? voice, bool? arrow, bool? stop);
internal sealed record CommonChatObservation(string chat, string activity, string prompt, string composer,
    CommonChatDetectors detectors, string? lastMessage, string? lastResponse, string? link, string? name);

internal static class DesktopChatObservation
{
    internal static CommonChatObservation FromSignals(DesktopChatAdapter.DesktopSignals signals, (bool Supported, string Detail) composer)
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
        var activity = stop == true ? "WORKING" : stop == false && composer.Supported ? "IDLE" : "UNKNOWN";
        var prompt = composerState == "NOT_EMPTY" && arrow == true && signals.Controls.GetValueOrDefault("Send arrow") == "Visible"
            ? "READY" : "UNKNOWN";
        var conversation = signals.Conversation;
        return new(conversation?.IsNew == true ? "NEW" : "UNKNOWN", activity, prompt, composerState,
            new(voice, arrow, stop), conversation?.LastMessage, conversation?.LastResponse, null, conversation?.Title);
    }
}
