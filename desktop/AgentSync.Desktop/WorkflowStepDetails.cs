using System.Text.Json;

namespace AgentSync.Desktop;

internal static class WorkflowStepDetails
{
    private static string Text(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String
            ? item.GetString() ?? "Unknown" : "Unknown";

    internal static string Describe(JsonElement snapshot, JsonElement commands, DesktopChatAdapter.DesktopSignals observed, bool runnerActive)
    {
        var state = Text(snapshot, "state");
        var workflow = Text(snapshot, "workflowId");
        var rows = commands.ValueKind == JsonValueKind.Array ? commands.EnumerateArray().Where(c => Text(c, "workflowId") == workflow).ToArray() : [];
        var command = rows.Length == 1 ? rows[0] : default;
        var coordinator = snapshot.TryGetProperty("agentTracking", out var agents) && agents.ValueKind == JsonValueKind.Array
            ? agents.EnumerateArray().FirstOrDefault(a => Text(a, "slot") == "PLANNING") : default;
        var prompt = Text(coordinator, "promptState");
        var registered = coordinator.ValueKind == JsonValueKind.Object && coordinator.TryGetProperty("chat", out var chat) && chat.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(chat.GetString());
        var expired = coordinator.ValueKind == JsonValueKind.Object && coordinator.TryGetProperty("leaseExpired", out var lease)
            ? lease.ValueKind == JsonValueKind.True ? "Expired" : lease.ValueKind == JsonValueKind.False ? "Valid" : "Unknown" : "Unknown";
        var dispatch = command.ValueKind == JsonValueKind.Object && command.TryGetProperty("dispatchAllowed", out var allowed)
            ? allowed.ValueKind == JsonValueKind.True ? "Allowed" : allowed.ValueKind == JsonValueKind.False ? "Not allowed" : "Unknown" : "Unknown";
        var stop = observed.Controls.GetValueOrDefault("Stop") ?? "Unknown";
        var composer = observed.Controls.GetValueOrDefault("Composer") ?? "Unknown";
        var stage = state == "PREPARING_TASK_LIST" ? prompt switch
        {
            "SUBMITTED" => "Coordinator prompt submitted; waiting for response capture and chat registration",
            "RECONCILING" => "Coordinator prompt requires reconciliation",
            "RESPONSE_CAPTURED" => "Coordinator response captured; awaiting the next planning action",
            "PREPARED" or "SUBMISSION_PENDING" => "Coordinator prompt preparation or submission",
            _ => "Preparing the coordinator and task list"
        } : $"Workflow state: {state}";
        var lines = new List<string>
        {
            $"Current step: {stage}",
            $"Runner: {(runnerActive ? "Desktop chat operation active" : "No Desktop chat operation observed")}",
            $"Server: {state} · coordinator prompt: {prompt}",
            $"Command: {(rows.Length == 1 ? Text(command, "kind") : rows.Length == 0 ? "None returned" : "Multiple; inspect queue")} · dispatch: {dispatch}",
            $"Coordinator chat registered: {(registered ? "Yes" : "No or not supplied")} · ownership lease: {expired}",
            $"Desktop indicators: window {observed.Window} · workspace {observed.Workspace} · composer {composer} · Stop {stop}",
            state == "PREPARING_TASK_LIST" ? "Detection: server prompt and ownership state, registered chat identity, and Windows accessibility observations." : "Detection: server workflow state and available Windows accessibility observations.",
            state == "PREPARING_TASK_LIST" ? "Validation: exact coordinator title and submitted prompt must match; response must be stable and generation stopped." : "Validation: detailed rules for this workflow stage are not yet available in this view.",
            state == "PREPARING_TASK_LIST" ? "Confirmation: the server must record the verified chat and response before the next stage can proceed." : "Confirmation: inspect the server workflow status and stage-specific evidence."
        };
        if (prompt == "SUBMITTED" && expired == "Expired")
            lines.Add("Attention: the submitted prompt has an expired lease. Ownership reconciliation is required; do not resend it.");
        else if (prompt == "PREPARED" && !runnerActive)
            lines.Add("Attention: initialization is prepared but not recorded as sent. Preserve existing drafts, open a fresh empty Codex chat, and select Run queued action. Do not send the prompt manually.");
        else if (prompt == "RECONCILING")
            lines.Add("Attention: the prompt outcome remains uncertain. Reconciliation is required before proceeding.");
        else if (stop == "Visible") lines.Add("ChatGPT reports a Stop control; wait for generation to finish.");
        lines.Add("Unknown or missing indicators are not confirmations. The latest status is a snapshot, not proof of completed work.");
        return string.Join(Environment.NewLine, lines);
    }
}
