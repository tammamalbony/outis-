using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentSync.Desktop;

internal sealed record PlanningInput(string CommandId, string WorkflowId, string OriginalInputRef,
    string TodoName, string Todo, string Repository, string BaseBranch, string Instructions, JsonElement Policy)
{
    internal static PlanningInput FromCommand(JsonElement command)
    {
        if (WorkflowV2Client.RequiredString(command, "kind") != "PREPARE_TASK_LIST")
            throw new IOException("Not a planning command.");
        var payload = command.GetProperty("payload");
        var workflow = WorkflowV2Client.RequiredString(command, "workflowId");
        if (WorkflowV2Client.RequiredString(payload, "workflowId") != workflow)
            throw new IOException("Planning command workflow mismatch.");
        var todo = payload.GetProperty("todo");
        return new(WorkflowV2Client.RequiredString(command, "commandId"), workflow,
            WorkflowV2Client.RequiredString(payload, "originalInputRef"),
            WorkflowV2Client.RequiredString(todo, "name"), WorkflowV2Client.RequiredString(todo, "content"),
            WorkflowV2Client.RequiredString(payload, "repository"), WorkflowV2Client.RequiredString(payload, "baseBranch"),
            payload.GetProperty("instructions").GetString() ?? "", payload.GetProperty("policy").Clone());
    }

}

// Blocker parsing remains for execution paths that have not yet moved to the server.
internal static class WorkflowPlanning
{
    private static readonly Regex Id = new("^[A-Za-z0-9][A-Za-z0-9._:-]{0,199}$", RegexOptions.CultureInvariant);
    internal static JsonElement? ParseBlocker(string raw)
    {
        if (Encoding.UTF8.GetByteCount(raw) > 300 * 1024) throw new IOException("Blocker response too large.");
        using var doc = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 32 });
        var root = doc.RootElement;
        RejectDuplicateFields(root);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var kind) ||
            kind.ValueKind != JsonValueKind.String || kind.GetString() != "BLOCKER") return null;
        Fields(root, ["type", "payload"]);
        var payload = root.GetProperty("payload");
        ValidateBlocker(payload);
        return payload.Clone();
    }

    private static void ValidateBlocker(JsonElement payload)
    {
        Fields(payload, ["question", "why", "options", "recommendedOptionId", "blockedScope", "partialWork"]);
        String(payload.GetProperty("question"), 20000);
        String(payload.GetProperty("why"), 20000);
        var options = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in Array(payload.GetProperty("options"), 2, 10))
        {
            Fields(option, ["optionId", "label", "consequence"]);
            if (!options.Add(Identifier(option.GetProperty("optionId")))) throw new IOException("Duplicate blocker option.");
            String(option.GetProperty("label"), 300);
            String(option.GetProperty("consequence"), 20000);
        }
        if (!options.Contains(Identifier(payload.GetProperty("recommendedOptionId"))))
            throw new IOException("Recommended blocker option is missing.");
        ValidateList(payload.GetProperty("blockedScope"), 1, 100, 20000, false);
        if (String(payload.GetProperty("partialWork"), 30) is not ("CAN_CONTINUE" or "MUST_PAUSE"))
            throw new IOException("Invalid partial-work state.");
    }

    private static void RejectDuplicateFields(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!seen.Add(property.Name)) throw new IOException("Duplicate JSON property.");
                RejectDuplicateFields(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) RejectDuplicateFields(item);
    }

    private static void Fields(JsonElement value, string[] required, string[]? optional = null)
    {
        if (value.ValueKind != JsonValueKind.Object || required.Any(key => !value.TryGetProperty(key, out _)) ||
            value.EnumerateObject().Any(p => !required.Contains(p.Name) && !(optional?.Contains(p.Name) ?? false)))
            throw new IOException("Missing or unexpected planning packet fields.");
    }

    private static JsonElement.ArrayEnumerator Array(JsonElement value, int minimum, int maximum)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() < minimum || value.GetArrayLength() > maximum)
            throw new IOException("Invalid planning list length.");
        return value.EnumerateArray();
    }

    private static string String(JsonElement value, int maximum)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } text ||
            string.IsNullOrWhiteSpace(text) || text.Length > maximum)
            throw new IOException("Invalid planning string.");
        return text;
    }

    private static string Identifier(JsonElement value)
    {
        var text = String(value, 200);
        if (!Id.IsMatch(text)) throw new IOException("Invalid planning identifier.");
        return text;
    }

    private static void ValidateList(JsonElement value, int minimum, int maximum, int textLimit, bool unique)
    {
        var strings = Array(value, minimum, maximum).Select(item => String(item, textLimit)).ToArray();
        if (unique && strings.Distinct(StringComparer.Ordinal).Count() != strings.Length)
            throw new IOException("Duplicate planning list value.");
    }

}
