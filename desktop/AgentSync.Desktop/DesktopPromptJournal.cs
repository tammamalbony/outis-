using System.IO;
using System.Security.Cryptography;
using System.Text;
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

// No authoritative workflow state here. The command is immutable; changing an epoch or payload
// requires explicit server reconciliation. The encrypted journal is scoped to server + client.
internal sealed class DesktopPromptJournal
{
    private readonly string directory;
    private readonly object gate = new();
    internal DesktopPromptJournal(string serverOrigin, string clientId)
    {
        directory = Path.Combine(WorkflowV2Client.DataRoot,
            "AgentSync", "v2", "journals", Fingerprint(serverOrigin + "\n" + clientId));
        Directory.CreateDirectory(directory);
    }

    private string FileFor(string commandId, string promptId) => Path.Combine(directory, Fingerprint(commandId + "\n" + promptId) + ".dpapi");
    internal static string Fingerprint(string body) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

    internal DesktopPromptCheckpoint Open(DesktopPromptCommand command)
    {
        Validate(command);
        lock (gate)
        {
            var path = FileFor(command.CommandId, command.PromptId);
            if (File.Exists(path))
            {
                var previous = Read(path);
                if (previous.Command != command)
                    throw new InvalidOperationException("Command changed after journaling; reconcile ownership and payload.");
                return previous;
            }
            var checkpoint = new DesktopPromptCheckpoint(command, DesktopPromptPhase.Prepared, null, null, null, null);
            DesktopSecretFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(checkpoint), replace: false);
            return checkpoint;
        }
    }

    private static DesktopPromptCheckpoint Read(string path) =>
        JsonSerializer.Deserialize<DesktopPromptCheckpoint>(DesktopSecretFile.Read(path))
        ?? throw new IOException("Unreadable command checkpoint. No action is safe.");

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
                !DesktopPromptRecovery.Same(observed.LastPrompt, command.Body) || !DesktopPromptRecovery.Same(stable.LastPrompt, command.Body) ||
                !DesktopPromptRecovery.Same(observed.LastResponse, command.ExpectedAcknowledgment) ||
                !DesktopPromptRecovery.Same(stable.LastResponse, command.ExpectedAcknowledgment))
                throw new InvalidOperationException("Matching server receipts and two verified idle observations are required for instruction recovery.");
            var path = FileFor(command.CommandId, command.PromptId);
            var stored = Read(path);
            if (stored != current) throw new InvalidOperationException("Checkpoint changed; reconcile before continuing.");
            var recovered = current with { Command = command with { OwnershipEpoch = newEpoch },
                Phase = DesktopPromptPhase.ResponseCaptured, Response = stable.LastResponse,
                ResponseFingerprint = Fingerprint(stable.LastResponse!), CapturedAt = DateTimeOffset.UtcNow };
            DesktopSecretFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(recovered));
            return recovered;
        }
    }

    // Rebind only a durably submitted initialization after the server fenced its old owner.
    // This transition never authorizes chat creation or another send.
    internal DesktopPromptCheckpoint RebindSubmittedInitialization(DesktopPromptCheckpoint current, JsonElement leaseReceipt)
    {
        lock (gate)
        {
            var path = FileFor(current.Command.CommandId, current.Command.PromptId);
            if (current.Phase != DesktopPromptPhase.Submitted || current.Command.Role != "PLANNING" ||
                current.Command.Stage != DesktopPromptStage.A_INITIALIZE ||
                !leaseReceipt.TryGetProperty("conversationId", out var conversation) || conversation.GetString() != current.Command.ConversationId ||
                !leaseReceipt.TryGetProperty("ownershipEpoch", out var epoch) || !epoch.TryGetInt64(out var newEpoch) ||
                newEpoch != current.Command.OwnershipEpoch + 1 ||
                !leaseReceipt.TryGetProperty("retryAllowed", out var retry) || retry.ValueKind != JsonValueKind.False)
                throw new InvalidOperationException("A matching fenced lease and submitted coordinator checkpoint are required.");
            var rebound = current with { Command = current.Command with { OwnershipEpoch = newEpoch } };
            var stored = Read(path);
            if (stored == rebound) return stored;
            if (stored != current) throw new InvalidOperationException("Checkpoint changed; reconcile before continuing.");
            DesktopSecretFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(rebound));
            return rebound;
        }
    }

    internal DesktopPromptCheckpoint Transition(DesktopPromptCheckpoint current, DesktopPromptPhase next,
        string? response = null, string? responseRef = null)
    {
        lock (gate)
        {
            var path = FileFor(current.Command.CommandId, current.Command.PromptId);
            if (Read(path) != current)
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
            DesktopSecretFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(updated));
            return updated;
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

        var submitted = Same(now.LastPrompt, command.Body);
        if (journal.Phase is DesktopPromptPhase.SendIntended or DesktopPromptPhase.Submitted)
        {
            if (!now.ExactUniqueTitle || !submitted || now.Draft.Length != 0)
                return DesktopPromptObservation.Reconcile;
            if (now.Generating) return DesktopPromptObservation.Generating;
            if (!now.Idle || string.IsNullOrWhiteSpace(now.LastResponse) ||
                Same(now.LastResponse, command.PreviousResponse))
                return DesktopPromptObservation.WaitingForStableResponse;
            if (command.ExpectedAcknowledgment is not null && !Same(now.LastResponse, command.ExpectedAcknowledgment))
                return DesktopPromptObservation.Reconcile;
            if (previousStableSample is null || !previousStableSample.Readable || !previousStableSample.Idle ||
                previousStableSample.Generating || !previousStableSample.ExactUniqueTitle ||
                previousStableSample.Draft != "" || !Same(previousStableSample.LastPrompt, command.Body) ||
                !Same(previousStableSample.LastResponse, now.LastResponse))
                return DesktopPromptObservation.WaitingForStableResponse;
            return DesktopPromptObservation.Captured;
        }
        var verifiedTarget = command.Stage == DesktopPromptStage.A_INITIALIZE
            ? now.NewEmptyChat && now.LastPrompt is null && now.LastResponse is null
            : now.ExactUniqueTitle && Same(now.LastPrompt, command.PreviousPrompt) && Same(now.LastResponse, command.PreviousResponse);
        if (!verifiedTarget || !now.Idle || submitted) return DesktopPromptObservation.Reconcile;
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
}
