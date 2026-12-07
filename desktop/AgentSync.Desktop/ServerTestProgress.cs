using System.Text.Json;

namespace AgentSync.Desktop;

internal static class ServerTestProgress
{
    private static string Text(JsonElement item, string key) => item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "Unknown" : "Unknown";

    internal static string Describe(JsonElement snapshot)
    {
        if (snapshot.ValueKind != JsonValueKind.Object) return "Test status unavailable.";
        if (snapshot.TryGetProperty("workflow", out var nested) && nested.ValueKind == JsonValueKind.Object) snapshot = nested;
        var lines = new List<string> {
            $"Workflow: {Text(snapshot, "name")}", $"Status: {Text(snapshot, "state")}",
            $"Repository: {Text(snapshot, "repository")} · branch: {Text(snapshot, "baseBranch")}",
            $"Chrome profile: {Text(snapshot, "chromeProfile")}", $"Workflow ID: {Text(snapshot, "workflowId")}" };
        if (snapshot.TryGetProperty("taskCount", out var count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var total) &&
            snapshot.TryGetProperty("completedTaskCount", out var completed) && completed.ValueKind == JsonValueKind.Number && completed.TryGetInt32(out var done))
            lines.Add($"Tasks: {done}/{total} completed");
        if (snapshot.TryGetProperty("agentTracking", out var agents) && agents.ValueKind == JsonValueKind.Array)
            foreach (var agent in agents.EnumerateArray())
                lines.Add($"{Text(agent, "slot")}: {Text(agent, "state")} · prompt: {Text(agent, "promptState")}");
        lines.Add("These are server observations; an incomplete or blocked stage is not a passed test.");
        return string.Join(Environment.NewLine, lines);
    }
}
