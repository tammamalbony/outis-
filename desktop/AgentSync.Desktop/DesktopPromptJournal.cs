using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace AgentSync.Desktop;

internal enum DesktopPromptPhase { Prepared, CreationIntended, DraftIntended, SendIntended, Submitted, ResponseCaptured, Reported }
internal enum DesktopPromptStage { A_INITIALIZE, B_INSTRUCTIONS, C_WORK, D_FOLLOW_UP, E_FINISH }
internal enum DesktopPromptObservation { ReadyForNewChat, ReadyForDraft, DraftPresent, Generating, WaitingForStableResponse, Captured, Reconcile }

internal sealed record DesktopPromptCommand(
    string CommandId, string ClientId, string WorkflowId, string AgentId, string Role,
    string ConversationId, long OwnershipEpoch, long ExpectedVersion, string PromptId,
    DesktopPromptStage Stage, string ExactTitle, string Body, string Fingerprint,
    string? PreviousPrompt, string? PreviousResponse, string? ExpectedAcknowledgment,
    string? TaskId, string? RoundId, string? ExecutionId, string? BlockerMessageId = null);

internal sealed record DesktopPromptCheckpoint(DesktopPromptCommand Command, DesktopPromptPhase Phase,
    string? Response, string? ResponseFingerprint, DateTimeOffset? CapturedAt, string? ResponseRef);

// This in-memory checkpoint helps one running process resume its observations. The server owns
// the durable submission barrier; a process restart loses this cache and requires reconciliation.
internal sealed class DesktopPromptJournal
{
    private static readonly ConcurrentDictionary<string, DesktopPromptCheckpoint> checkpoints = new();
    private readonly string scope;
    private readonly object gate = new();
    internal DesktopPromptJournal(string serverOrigin, string clientId)
    {
        scope = Fingerprint(serverOrigin + "\n" + clientId);
    }

    private string KeyFor(string commandId, string promptId) => scope + ":" + Fingerprint(commandId + "\n" + promptId);
    // UI Automation exposes Windows line breaks as CRLF even when the server's stored
    // prompt is LF. Normalize them before hashing so the exact same submitted prompt
    // has one fingerprint across transports and operating systems.
    internal static string Fingerprint(string body) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(body.Replace("\r\n", "\n")))).ToLowerInvariant();

    internal static string ServerRecordFingerprint(string body) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

    internal DesktopPromptCheckpoint Open(DesktopPromptCommand command)
    {
        Validate(command);
        lock (gate)
        {
            var key = KeyFor(command.CommandId, command.PromptId);
            if (checkpoints.TryGetValue(key, out var previous))
            {
                // ExpectedVersion is a live server concurrency token. It naturally
                // advances while a prompt is pending (for example, when the same
                // owner reclaims its expired command); it is not part of the durable
                // prompt identity. Keep every other command field pinned.
                var priorIdentity = previous.Command with { ExpectedVersion = command.ExpectedVersion };
                if (priorIdentity != command)
                    throw new InvalidOperationException("Command changed after journaling; reconcile ownership and payload.");
                if (previous.Command.ExpectedVersion != command.ExpectedVersion)
                {
                    previous = previous with { Command = command };
                    checkpoints[key] = previous;
                }
                return previous;
            }
            var checkpoint = new DesktopPromptCheckpoint(command, DesktopPromptPhase.Prepared, null, null, null, null);
            checkpoints[key] = checkpoint;
            return checkpoint;
        }
    }

    private static DesktopPromptCheckpoint Read(string key) => checkpoints.TryGetValue(key, out var checkpoint)
        ? checkpoint : throw new IOException("Server command checkpoint is unavailable. Reconcile before proceeding.");

    // Called only after the server reconciles an expired owner and confirms the existing
    // submission. The observed turn must be the exact, idle registered conversation.
    // This transition never grants permission to create a chat or send a prompt.
    internal DesktopPromptCheckpoint RecoverInstruction(DesktopPromptCheckpoint current, JsonElement leaseReceipt,
        JsonElement submissionReceipt, ProductionChatObservation observed, ProductionChatObservation stable)
    {
        lock (gate)
        {
            var command = current.Command;
            if (command.Role != "PLANNING" || command.Stage != DesktopPromptStage.B_INSTRUCTIONS ||
                current.Phase != DesktopPromptPhase.SendIntended || command.ExpectedAcknowledgment is null ||
                !leaseReceipt.TryGetProperty("conversationId", out var conversation) || conversation.GetString() != command.ConversationId ||
                !leaseReceipt.TryGetProperty("ownershipEpoch", out var epoch) || !epoch.TryGetInt64(out var newEpoch) || newEpoch != command.OwnershipEpoch + 1 ||
                !leaseReceipt.TryGetProperty("retryAllowed", out var leaseRetry) || leaseRetry.ValueKind != JsonValueKind.False ||
                !submissionReceipt.TryGetProperty("promptState", out var state) || state.GetString() != "SUBMITTED" ||
                !submissionReceipt.TryGetProperty("promptId", out var promptId) || promptId.GetString() != command.PromptId ||
                !submissionReceipt.TryGetProperty("conversationId", out var receiptConversation) || receiptConversation.GetString() != command.ConversationId ||
                !submissionReceipt.TryGetProperty("ownershipEpoch", out var receiptEpoch) || !receiptEpoch.TryGetInt64(out var reconciledEpoch) || reconciledEpoch != newEpoch ||
                !submissionReceipt.TryGetProperty("retryAllowed", out var retry) || retry.ValueKind != JsonValueKind.False ||
                !observed.Readable || !observed.ExactUniqueTitle || !observed.Idle || observed.Generating || observed.Draft != "" ||
                !stable.Readable || !stable.ExactUniqueTitle || !stable.Idle || stable.Generating || stable.Draft != "" ||
                !DesktopPromptRecovery.SameVisiblePrompt(observed.LastPrompt, command.Body) || !DesktopPromptRecovery.SameVisiblePrompt(stable.LastPrompt, command.Body) ||
                !DesktopPromptRecovery.Same(observed.LastResponse, command.ExpectedAcknowledgment) ||
                !DesktopPromptRecovery.Same(stable.LastResponse, command.ExpectedAcknowledgment))
                throw new InvalidOperationException("Matching server receipts and two verified idle observations are required for instruction recovery.");
            var key = KeyFor(command.CommandId, command.PromptId);
            var stored = Read(key);
            if (stored != current) throw new InvalidOperationException("Checkpoint changed; reconcile before continuing.");
            var recovered = current with { Command = command with { OwnershipEpoch = newEpoch },
                Phase = DesktopPromptPhase.ResponseCaptured, Response = stable.LastResponse,
                ResponseFingerprint = Fingerprint(stable.LastResponse!), CapturedAt = DateTimeOffset.UtcNow };
            checkpoints[key] = recovered;
            return recovered;
        }
    }

    // Rebind only a durably submitted initialization after the server fenced its old owner.
    // This transition never authorizes chat creation or another send.
    internal DesktopPromptCheckpoint RebindSubmittedInitialization(DesktopPromptCheckpoint current, JsonElement leaseReceipt)
    {
        lock (gate)
        {
            var key = KeyFor(current.Command.CommandId, current.Command.PromptId);
            if (current.Phase != DesktopPromptPhase.Submitted || current.Command.Role != "PLANNING" ||
                current.Command.Stage != DesktopPromptStage.A_INITIALIZE ||
                !leaseReceipt.TryGetProperty("conversationId", out var conversation) || conversation.GetString() != current.Command.ConversationId ||
                !leaseReceipt.TryGetProperty("ownershipEpoch", out var epoch) || !epoch.TryGetInt64(out var newEpoch) ||
                newEpoch != current.Command.OwnershipEpoch + 1 ||
                !leaseReceipt.TryGetProperty("retryAllowed", out var retry) || retry.ValueKind != JsonValueKind.False)
                throw new InvalidOperationException("A matching fenced lease and submitted coordinator checkpoint are required.");
            var rebound = current with { Command = current.Command with { OwnershipEpoch = newEpoch } };
            var stored = Read(key);
            if (stored == rebound) return stored;
            if (stored != current) throw new InvalidOperationException("Checkpoint changed; reconcile before continuing.");
            checkpoints[key] = rebound;
            return rebound;
        }
    }

    // The server's SUBMITTED state is written only after Desktop observed the exact
    // submitted prompt in the assigned conversation. If the process restarted and lost
    // its in-memory checkpoint, adopt that server-confirmed barrier without authorizing
    // another send.
    internal DesktopPromptCheckpoint AdoptServerConfirmedSubmission(DesktopPromptCheckpoint current)
    {
        lock (gate)
        {
            if (current.Phase != DesktopPromptPhase.Prepared || current.Command.Role != "PLANNING" ||
                current.Command.Stage is not (DesktopPromptStage.A_INITIALIZE or DesktopPromptStage.B_INSTRUCTIONS))
                throw new InvalidOperationException("Only a server-confirmed Planning prompt can be recovered without its local checkpoint.");
            var key = KeyFor(current.Command.CommandId, current.Command.PromptId);
            var stored = Read(key);
            if (stored != current) throw new InvalidOperationException("Checkpoint changed; reconcile before continuing.");
            var adopted = current with { Phase = DesktopPromptPhase.Submitted };
            checkpoints[key] = adopted;
            return adopted;
        }
    }

    internal DesktopPromptCheckpoint AdoptServerCapturedResponse(DesktopPromptCheckpoint current,
        string response, string responseRef)
    {
        lock (gate)
        {
            if (current.Phase != DesktopPromptPhase.Prepared || current.Command.Role != "PLANNING" ||
                current.Command.Stage is not (DesktopPromptStage.A_INITIALIZE or DesktopPromptStage.B_INSTRUCTIONS or DesktopPromptStage.C_WORK) ||
                string.IsNullOrWhiteSpace(response) || string.IsNullOrWhiteSpace(responseRef))
                throw new InvalidOperationException("Only a server-captured Planning response can be resumed without its local checkpoint.");
            var key = KeyFor(current.Command.CommandId, current.Command.PromptId);
            var stored = Read(key);
            if (stored != current) throw new InvalidOperationException("Checkpoint changed; reconcile before continuing.");
            var adopted = current with { Phase = DesktopPromptPhase.Reported, Response = response,
                ResponseFingerprint = Fingerprint(response), CapturedAt = DateTimeOffset.UtcNow, ResponseRef = responseRef };
            checkpoints[key] = adopted;
            return adopted;
        }
    }

    internal DesktopPromptCheckpoint Transition(DesktopPromptCheckpoint current, DesktopPromptPhase next,
        string? response = null, string? responseRef = null)
    {
        lock (gate)
        {
            var key = KeyFor(current.Command.CommandId, current.Command.PromptId);
            if (Read(key) != current)
                throw new InvalidOperationException("Checkpoint changed; reconcile before continuing.");
            var legal = (current.Phase, next) switch
            {
                (DesktopPromptPhase.Prepared, DesktopPromptPhase.CreationIntended) =>
                    current.Command.Stage == DesktopPromptStage.A_INITIALIZE,
                (DesktopPromptPhase.Prepared, DesktopPromptPhase.DraftIntended) =>
                    current.Command.Stage != DesktopPromptStage.A_INITIALIZE,
                (DesktopPromptPhase.CreationIntended, DesktopPromptPhase.DraftIntended) => true,
                (DesktopPromptPhase.DraftIntended, DesktopPromptPhase.SendIntended) => true,
                (DesktopPromptPhase.SendIntended, DesktopPromptPhase.Submitted) => true,
                (DesktopPromptPhase.Submitted, DesktopPromptPhase.ResponseCaptured) => !string.IsNullOrWhiteSpace(response),
                (DesktopPromptPhase.ResponseCaptured, DesktopPromptPhase.Reported) => !string.IsNullOrWhiteSpace(responseRef),
                _ => false
            };
            if (!legal) throw new InvalidOperationException("Invalid local prompt checkpoint transition.");
            var updated = current with { Phase = next };
            if (next == DesktopPromptPhase.ResponseCaptured)
                updated = updated with { Response = response, ResponseFingerprint = Fingerprint(response!), CapturedAt = DateTimeOffset.UtcNow };
            if (next == DesktopPromptPhase.Reported) updated = updated with { ResponseRef = responseRef };
            checkpoints[key] = updated;
            return updated;
        }
    }

    internal DesktopPromptCheckpoint AuthorizeInitializationRetry(DesktopPromptCheckpoint current,
        JsonElement receipt, long expectedVersion)
    {
        lock (gate)
        {
            if (current.Command.Role != "PLANNING" || current.Command.Stage != DesktopPromptStage.A_INITIALIZE ||
                current.Phase is not (DesktopPromptPhase.ResponseCaptured or DesktopPromptPhase.Reported) || current.Response is null ||
                !receipt.TryGetProperty("retryAllowed", out var allowed) || allowed.ValueKind != JsonValueKind.True ||
                !receipt.TryGetProperty("promptId", out var promptId) || promptId.GetString() != current.Command.PromptId ||
                !receipt.TryGetProperty("promptFingerprint", out var fingerprint) || fingerprint.GetString() != current.Command.Fingerprint ||
                !receipt.TryGetProperty("attempt", out var attempt) || !attempt.TryGetInt32(out var attemptNumber) || attemptNumber is < 1 or > 2)
                throw new InvalidOperationException("The server did not authorize this exact initialization retry.");
            var key = KeyFor(current.Command.CommandId, current.Command.PromptId);
            var stored = Read(key);
            if (stored != current) throw new InvalidOperationException("Checkpoint changed; reconcile before retrying.");
            var command = current.Command with
            {
                ExpectedVersion = expectedVersion,
                PreviousPrompt = current.Command.Body,
                PreviousResponse = current.Response
            };
            var retry = current with
            {
                Command = command,
                Phase = DesktopPromptPhase.DraftIntended,
                Response = null,
                ResponseFingerprint = null,
                CapturedAt = null,
                ResponseRef = null
            };
            checkpoints[key] = retry;
            return retry;
        }
    }

    private static void Validate(DesktopPromptCommand command)
    {
        if (command.Role is not ("PLANNING" or "A0") || command.OwnershipEpoch < 1 ||
            command.ExpectedVersion < 0 || !Enum.IsDefined(command.Stage) ||
            new[] { command.CommandId, command.ClientId, command.WorkflowId, command.AgentId, command.ConversationId,
                command.PromptId, command.ExactTitle, command.Body }.Any(string.IsNullOrWhiteSpace) ||
            command.ExactTitle.Any(char.IsControl) || Encoding.UTF8.GetByteCount(command.Body) > 300 * 1024 ||
            Fingerprint(command.Body) != command.Fingerprint)
            throw new InvalidOperationException("Invalid Desktop-owned prompt command.");
        if (command.Stage != DesktopPromptStage.A_INITIALIZE &&
            (string.IsNullOrWhiteSpace(command.PreviousPrompt) || string.IsNullOrWhiteSpace(command.PreviousResponse)))
            throw new InvalidOperationException("No verified previous turn for this persistent chat.");
        if (command.Stage is DesktopPromptStage.A_INITIALIZE or DesktopPromptStage.B_INSTRUCTIONS &&
            string.IsNullOrWhiteSpace(command.ExpectedAcknowledgment))
            throw new InvalidOperationException("Initialization/instructions require an explicit acknowledgment.");
        // C_WORK also represents repository preflight before an active task exists.
        // Server-authoritative active task checks remain mandatory for actual task work.
        if (command.Role == "A0" && command.Stage == DesktopPromptStage.D_FOLLOW_UP &&
            string.IsNullOrWhiteSpace(command.TaskId))
            throw new InvalidOperationException("A0 work requires the active task ID.");
    }
}

internal sealed record ProductionChatObservation(bool Readable, bool ExactUniqueTitle, bool NewEmptyChat,
    bool Generating, bool Idle, string? Draft, string? LastPrompt, string? LastResponse);

// Read-only reconciliation: a Stop indicator alone never proves the prompt belongs to the workflow.
// No observation authorizes a send; a separate live server lease/version and durable intent are mandatory.
internal static class DesktopPromptRecovery
{
    // Planning initialization requires the exact reply to the server-issued rename prompt.
    internal static bool RequiresExpectedAcknowledgment(DesktopPromptCommand command) => true;

    internal static DesktopPromptObservation Inspect(DesktopPromptCheckpoint journal, ProductionChatObservation now,
        ProductionChatObservation? previousStableSample = null)
    {
        var command = journal.Command;
        if (journal.Phase is DesktopPromptPhase.ResponseCaptured or DesktopPromptPhase.Reported)
            return DesktopPromptObservation.Captured;
        if (!now.Readable || now.Draft is null || (now.Idle && now.Generating))
            return DesktopPromptObservation.Reconcile;
        if (journal.Phase == DesktopPromptPhase.Prepared && command.Stage == DesktopPromptStage.A_INITIALIZE)
            return now.Idle && now.Draft.Length == 0 ? DesktopPromptObservation.ReadyForNewChat : DesktopPromptObservation.Reconcile;

        if (journal.Phase == DesktopPromptPhase.CreationIntended)
            // A crash during creation leaves an ambiguous new chat; the caller must prove this new
            // view was created during its current, continuously observed operation, not just reopen any blank chat.
            return DesktopPromptObservation.Reconcile;

        var retryingPlanningRename = command.Role == "PLANNING" && command.Stage == DesktopPromptStage.A_INITIALIZE &&
            command.PreviousPrompt == command.Body && command.PreviousResponse is not null;
        var submitted = SameVisiblePrompt(now.LastPrompt, command.Body);
        if (journal.Phase is DesktopPromptPhase.SendIntended or DesktopPromptPhase.Submitted)
        {
            var planningRename = command.Role == "PLANNING" && command.Stage == DesktopPromptStage.A_INITIALIZE;
            if ((!now.ExactUniqueTitle && !planningRename) || !submitted || now.Draft.Length != 0)
                return DesktopPromptObservation.Reconcile;
            if (now.Generating) return DesktopPromptObservation.Generating;
            if (!now.Idle || string.IsNullOrWhiteSpace(now.LastResponse) ||
                (!retryingPlanningRename && Same(now.LastResponse, command.PreviousResponse)))
                return DesktopPromptObservation.WaitingForStableResponse;
            // A stable response is not enough for initialization: it must match the
            // server-issued expected acknowledgment exactly.
            if (!planningRename && RequiresExpectedAcknowledgment(command) && command.ExpectedAcknowledgment is not null &&
                !Same(now.LastResponse, command.ExpectedAcknowledgment))
                return DesktopPromptObservation.Reconcile;
            if (previousStableSample is null || !previousStableSample.Readable || !previousStableSample.Idle ||
                previousStableSample.Generating || (!previousStableSample.ExactUniqueTitle && !planningRename) ||
                previousStableSample.Draft != "" || !SameVisiblePrompt(previousStableSample.LastPrompt, command.Body) ||
                !Same(previousStableSample.LastResponse, now.LastResponse))
                return DesktopPromptObservation.WaitingForStableResponse;
            return DesktopPromptObservation.Captured;
        }
        var verifiedTarget = command.Stage == DesktopPromptStage.A_INITIALIZE && !retryingPlanningRename
            ? now.NewEmptyChat && now.LastPrompt is null && now.LastResponse is null
            : (now.ExactUniqueTitle || retryingPlanningRename) &&
                SameVisiblePrompt(now.LastPrompt, command.PreviousPrompt) && Same(now.LastResponse, command.PreviousResponse);
        if (!verifiedTarget || !now.Idle || (submitted && !retryingPlanningRename)) return DesktopPromptObservation.Reconcile;
        if (now.Draft.Length == 0) return DesktopPromptObservation.ReadyForDraft;
        return journal.Phase == DesktopPromptPhase.DraftIntended && SameDraft(now.Draft, command.Body)
            ? DesktopPromptObservation.DraftPresent : DesktopPromptObservation.Reconcile;
    }

    // A TextPattern document can expose a synthetic final paragraph break.
    // For single-line prompts, preserve every other character.
    internal static bool SameDraft(string? actual, string expected) =>
        Same(actual, expected) || actual is not null && !expected.Contains('\n') &&
        (Same(actual, expected + "\n") || string.Equals(actual, expected + "\r", StringComparison.Ordinal));

    // Deliberately stricter than the test wizard's whitespace-collapsing comparison. Ambiguous
    // accessibility readback blocks automation; it cannot silently change code or JSON in a prompt.
    internal static bool Same(string? actual, string? expected) =>
        actual is not null && expected is not null &&
        string.Equals(actual.Replace("\r\n", "\n"), expected.Replace("\r\n", "\n"), StringComparison.Ordinal);

    // ChatGPT Desktop's accessibility tree splits markdown separators, list markers,
    // and punctuation into adjacent text nodes. Reassemble those presentation breaks
    // before comparing a visible submitted turn to the server's immutable prompt.
    // Draft readback and assistant response comparison remain byte-for-byte strict.
    internal static bool SameVisiblePrompt(string? actual, string? expected) =>
        actual is not null && expected is not null &&
        string.Equals(NormalizeVisiblePrompt(actual), NormalizeVisiblePrompt(expected), StringComparison.Ordinal);

    private static string NormalizeVisiblePrompt(string value)
    {
        var text = value.Replace("\r\n", "\n").Replace('\r', '\n')
            .Replace("\n-\n--\n", "\n---\n")
            .Replace("\n#\n ", "\n# ");
        // Desktop can expose the opening angle bracket of a placeholder as its own span.
        text = Regex.Replace(text, @"\n<\n(?=[a-zA-Z][\w-]*>)", "<");
        text = Regex.Replace(text, @"\n([1-9])\n\.\n ", "\n$1. ");
        text = Regex.Replace(text, @"\n(?=[:,])", "");
        text = Regex.Replace(text, "(?<=[,:])\\n", "");
        text = Regex.Replace(text, "\\n{2,}", "\n");
        text = Regex.Replace(text, "\\n(?=})", "");
        // In the coordinator report UI, UI Automation exposes the rendered JSON
        // evidence array without its opening bracket and includes markdown link
        // brackets/padding around URL spans. Normalize only that known rendering
        // boundary; ordinary prompt text and all evidence values still compare
        // character-for-character.
        if (text.StartsWith("Review this AgentSync A0 report as the coordinator.", StringComparison.Ordinal))
        {
            text = Regex.Replace(text, "[ \\t]*\\n[ \\t]*", " ");
            text = Regex.Replace(text, "[ \\t]{2,}", " ");
            text = Regex.Replace(text, "(\"evidence\"\\s*:)\\s*\\[", "$1");
            text = Regex.Replace(text, "(?<=\")\\[(?=https?://)", "");
            // UI Automation may include the opening Markdown bracket before the
            // URL in a pull-request evidence entry. Preserve the URL and all other
            // evidence characters.
            text = Regex.Replace(text, "(\\b(?:Pull request|Draft PR):\\s*)\\[(?=https?://)", "$1");
            text = Regex.Replace(text, "\\s+(?=\")", "");
            text = Regex.Replace(text, "(?<=\")\\s+(?=https?://)", "");
        }
        return text.Trim();
    }
}
