using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgentSync.Desktop;

// Wire binding to Agent 1's preparation implementation at 98150f862c59052236520c8a3d071ae38a3b6ed2.
// This adapter does not grant ownership or authorize external UI operations.
internal sealed record OwnedDesktopConversation(string WorkflowId, string AgentId, string ConversationId,
    long OwnershipEpoch, string Slot)
{
    internal object Correlation(string? promptId = null, string? taskId = null,
        string? roundId = null, string? executionId = null, string? blockerMessageId = null)
    {
        if (OwnershipEpoch < 1 || Slot is not ("PLANNING" or "A0") ||
            new[] { WorkflowId, AgentId, ConversationId }.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException("Invalid Desktop conversation assignment.");
        var value = new Dictionary<string, object>
        {
            ["agentId"] = AgentId, ["conversationId"] = ConversationId, ["ownershipEpoch"] = OwnershipEpoch
        };
        if (promptId is not null) value["promptId"] = promptId;
        if (taskId is not null) value["taskId"] = taskId;
        if (roundId is not null) value["roundId"] = roundId;
        if (executionId is not null) value["executionId"] = executionId;
        if (blockerMessageId is not null) value["blockerMessageId"] = blockerMessageId;
        return value;
    }

    internal static OwnedDesktopConversation FromCommand(JsonElement command)
    {
        var slot = WorkflowV2Client.RequiredString(command, "kind") switch
        {
            "PREPARE_TASK_LIST" or "COORDINATOR_REPOSITORY_SETUP" or "COORDINATOR_A0_REPORT" => "PLANNING",
            "INITIALIZE_A0" => "A0",
            _ => throw new IOException("Unsupported Desktop preparation command.")
        };
        if (!command.TryGetProperty("dispatchAllowed", out var dispatch) || dispatch.ValueKind != JsonValueKind.True)
            throw new IOException("Server did not allow new dispatch.");
        var workflow = WorkflowV2Client.RequiredString(command, "workflowId");
        var payload = command.GetProperty("payload");
        if (WorkflowV2Client.RequiredString(payload, "workflowId") != workflow ||
            !payload.GetProperty("ownershipEpoch").TryGetInt64(out var epoch) || epoch < 1)
            throw new IOException("Invalid Desktop command ownership.");
        return new(workflow, WorkflowV2Client.RequiredString(payload, "agentId"),
            WorkflowV2Client.RequiredString(payload, "conversationId"), epoch, slot);
    }
}

internal sealed record DesktopRecordReceipt(string Reference, string Fingerprint, long Version);

// The server owns durable request receipts. This adapter keeps no workflow request, prompt or
// result journal on Desktop; after interruption it reconciles by the same scoped server key.
internal sealed class WorkflowServerReceipts
{
    private readonly WorkflowV2Client client;
    private readonly SemaphoreSlim gate = new(1, 1);

    internal WorkflowServerReceipts(WorkflowV2Client client) => this.client = client;

    internal async Task<JsonElement> InvokeAsync(string scope, string operation, object intent,
        Func<string, object> requestFactory, CancellationToken ct)
    {
        var key = DesktopPromptJournal.Fingerprint(client.ClientId + "\n" + scope);
        var intentFingerprint = DesktopPromptJournal.Fingerprint(JsonSerializer.Serialize(intent));
        await gate.WaitAsync(ct);
        try
        {
            var prior = await client.CallAsync("mutation_receipt", new { operation, idempotencyKey = key }, ct);
            if (prior.TryGetProperty("found", out var found) && found.ValueKind == JsonValueKind.True)
            {
                if (prior.TryGetProperty("intentFingerprint", out var priorFingerprint) &&
                    priorFingerprint.ValueKind == JsonValueKind.String && priorFingerprint.GetString() != intentFingerprint)
                    throw new IOException("Server recorded a different mutation intent; reconcile before proceeding.");
                if (!prior.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
                    throw new IOException("Server mutation receipt has no result; reconcile before proceeding.");
                return result.Clone();
            }

            var generated = JsonSerializer.SerializeToElement(requestFactory(key));
            if (generated.ValueKind != JsonValueKind.Object)
                throw new IOException("Mutation request factory did not return an object.");
            var request = generated.EnumerateObject().ToDictionary(item => item.Name, item => item.Value.Clone());
            request["_clientIntentFingerprint"] = JsonSerializer.SerializeToElement(intentFingerprint);
            return await client.CallAsync(operation, request, ct);
        }
        finally { gate.Release(); }
    }

    internal async Task<string?> SavedPromptAsync(string scope, CancellationToken ct)
    {
        var key = DesktopPromptJournal.Fingerprint(client.ClientId + "\n" + scope + ":prompt");
        var receipt = await client.CallAsync("mutation_receipt", new { operation = "record", idempotencyKey = key }, ct);
        if (!receipt.TryGetProperty("found", out var found) || found.ValueKind != JsonValueKind.True ||
            !receipt.TryGetProperty("request", out var request) || request.ValueKind != JsonValueKind.Object)
            return null;
        if (!request.TryGetProperty("kind", out var kind) || kind.GetString() != "PROMPT")
            throw new IOException("Server receipt is not a saved prompt.");
        return WorkflowV2Client.RequiredString(request, "content");
    }
}

internal sealed class WorkflowV2Protocol
{
    private const string ChatActionPolicyVersion = "pending-turn-capture-v1";
    private readonly WorkflowV2Client client;
    private readonly WorkflowServerReceipts journal;

    internal WorkflowV2Protocol(WorkflowV2Client client)
    {
        this.client = client;
        journal = new WorkflowServerReceipts(client);
    }

    internal Task<string?> SavedPromptAsync(string commandId, DesktopPromptStage stage, CancellationToken ct) =>
        journal.SavedPromptAsync(commandId + ":" + stage, ct);

    internal static long Version(JsonElement reply)
    {
        if (!reply.TryGetProperty("version", out var field) || !field.TryGetInt64(out var version) || version < 0)
            throw new IOException("Missing server workflow version.");
        return version;
    }

    private static DesktopRecordReceipt RecordReceipt(JsonElement result, string body)
    {
        var fingerprint = WorkflowV2Client.RequiredString(result, "fingerprint");
        // The server fingerprints the exact UTF-8 record bytes. Desktop prompt
        // fingerprints normalize CRLF to LF so prompt identity is portable across
        // Windows and Unix. Accept either representation when validating a receipt;
        // keep the server's exact fingerprint for the AGENT_RESPONSE message.
        var exactFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
        if (fingerprint != exactFingerprint && fingerprint != DesktopPromptJournal.Fingerprint(body))
            throw new IOException("Server record fingerprint does not match exact content.");
        return new(WorkflowV2Client.RequiredString(result, "ref"), fingerprint, Version(result));
    }

    internal async Task<DesktopRecordReceipt> RecordEvidenceAsync(string scope, string workflowId, string content,
        long expectedVersion, CancellationToken ct)
    {
        var result = await journal.InvokeAsync(scope + ":evidence", "record", new { workflowId, content },
            key => new { workflowId, kind = "EVIDENCE", content, expectedVersion, idempotencyKey = key }, ct);
        return RecordReceipt(result, content);
    }

    internal async Task<DesktopRecordReceipt> RecordPromptAsync(string scope, OwnedDesktopConversation owned,
        DesktopPromptStage stage, string content, string? taskId, long expectedVersion, CancellationToken ct,
        string? roundId = null, string? executionId = null, string? blockerMessageId = null)
    {
        if (string.IsNullOrWhiteSpace(content) || !Enum.IsDefined(stage))
            throw new ArgumentException("Invalid prompt.");
        var correlation = owned.Correlation(taskId: taskId, roundId: roundId, executionId: executionId,
            blockerMessageId: blockerMessageId);
        var result = await journal.InvokeAsync(scope + ":prompt", "record",
            new { owned.WorkflowId, correlation, stage, content },
            key => new { workflowId = owned.WorkflowId, kind = "PROMPT", content, correlation,
                stage = stage.ToString(), expectedVersion, idempotencyKey = key }, ct);
        return RecordReceipt(result, content);
    }

    internal async Task<JsonElement> MessageAsync(string scope, string workflowId, string type,
        object payload, object? correlation, long expectedVersion, CancellationToken ct)
    {
        if (type is not ("PROMPT_SUBMISSION" or "AGENT_RESPONSE" or "INITIALIZATION_ACK" or "INSTRUCTIONS_ACK" or
            "TASK_LIST_SUBMITTED" or "BLOCKER" or "USER_DECISION" or "REPOSITORY_READY" or "RECOVERY_REPORT" or
            "EXECUTION_PLAN" or "FOLLOW_UP_PLAN" or "FINISH_ACK" or "TASK_COMPLETE"))
            throw new InvalidOperationException("Message not supported by the Desktop preparation adapter.");
        var reserved = await journal.InvokeAsync(scope + ":reserve", "reserve", new { workflowId, type, payload, correlation },
            key => new { workflowId, kind = "MESSAGE", expectedVersion, idempotencyKey = key }, ct);
        var messageId = WorkflowV2Client.RequiredString(reserved, "id");
        return await journal.InvokeAsync(scope + ":message", "message", new { workflowId, type, payload, correlation, messageId },
            key =>
            {
                var message = new Dictionary<string, object>
                {
                    ["schemaVersion"] = "2.0", ["messageId"] = messageId, ["type"] = type,
                    ["workflowId"] = workflowId, ["actor"] = new { kind = "DESKTOP", clientId = client.ClientId },
                    ["sentAt"] = DateTimeOffset.UtcNow.ToString("O"), ["idempotencyKey"] = key, ["payload"] = payload
                };
                if (correlation is not null) message["correlation"] = correlation;
                return new { expectedVersion = Version(reserved), idempotencyKey = key, message };
            }, ct);
    }

    internal Task<JsonElement> ReserveRoundAsync(string scope, string workflowId, string taskId,
        long expectedVersion, CancellationToken ct) =>
        journal.InvokeAsync(scope + ":round-reservation", "reserve", new { workflowId, taskId },
            key => new { workflowId, kind = "ROUND", taskId, expectedVersion, idempotencyKey = key }, ct);

    internal Task<JsonElement> RecordSubmissionAsync(DesktopPromptCheckpoint checkpoint, OwnedDesktopConversation owned,
        string submissionState, long expectedVersion, CancellationToken ct)
    {
        Match(checkpoint, owned);
        if (submissionState is not ("INTENDED" or "CONFIRMED" or "UNCERTAIN" or "REJECTED"))
            throw new InvalidOperationException("Invalid submission state.");
        if (submissionState == "INTENDED" && checkpoint.Phase != DesktopPromptPhase.SendIntended ||
            submissionState == "CONFIRMED" && checkpoint.Phase != DesktopPromptPhase.Submitted)
            throw new InvalidOperationException("Submission state does not match durable local intent/evidence.");
        var command = checkpoint.Command;
        return MessageAsync(command.PromptId + ":submission:" + expectedVersion + ":" + submissionState, command.WorkflowId, "PROMPT_SUBMISSION",
            new { promptId = command.PromptId, agentId = command.AgentId, conversationId = command.ConversationId,
                stage = command.Stage.ToString(), promptFingerprint = command.Fingerprint, submissionState },
            owned.Correlation(command.PromptId, command.TaskId, command.RoundId, command.ExecutionId,
                command.BlockerMessageId), expectedVersion, ct);
    }

    internal async Task<JsonElement> RegisterVerifiedConversationAsync(DesktopPromptCheckpoint checkpoint,
        OwnedDesktopConversation owned, ProductionChatObservation observation, long expectedVersion, CancellationToken ct)
    {
        Match(checkpoint, owned);
        if (!observation.Readable || !observation.ExactUniqueTitle || !observation.Idle || observation.Generating ||
            observation.Draft != "" || !DesktopPromptRecovery.SameVisiblePrompt(observation.LastPrompt, checkpoint.Command.Body) ||
            !DesktopPromptRecovery.Same(observation.LastResponse, checkpoint.Response))
            throw new IOException("Exact verified idle chat and captured turn required.");
        var verifiedProviderReference = "desktop-title:" + checkpoint.Command.ExactTitle;
        var evidenceBody = JsonSerializer.Serialize(new { verifiedProviderReference,
            promptFingerprint = checkpoint.Command.Fingerprint, responseFingerprint = checkpoint.ResponseFingerprint });
        var evidence = await RecordEvidenceAsync(checkpoint.Command.PromptId + ":identity", owned.WorkflowId,
            evidenceBody, expectedVersion, ct);
        return await journal.InvokeAsync(checkpoint.Command.PromptId + ":conversation", "conversation",
            new { owned, verifiedProviderReference, evidenceRef = evidence.Reference },
            key => new { workflowId = owned.WorkflowId, agentId = owned.AgentId, conversationId = owned.ConversationId,
                ownershipEpoch = owned.OwnershipEpoch, verifiedProviderReference, evidenceRef = evidence.Reference,
                expectedVersion = evidence.Version, idempotencyKey = key }, ct);
    }

    internal async Task<string> AuthorizeChatActionAsync(DesktopPromptCheckpoint checkpoint, OwnedDesktopConversation owned,
        object observation, CancellationToken ct)
    {
        Match(checkpoint, owned);
        var status = await client.CallAsync("status", new { workflowId = owned.WorkflowId }, ct);
        if (!status.GetProperty("version").TryGetInt64(out var expectedVersion))
            throw new IOException("Server workflow version is unavailable for chat action authorization.");
        var requestKey = checkpoint.Command.PromptId + ":chat-action:" + ChatActionPolicyVersion + ":" + expectedVersion + ":" +
            DesktopPromptJournal.Fingerprint(JsonSerializer.Serialize(observation));
        var result = await client.CallAsync("chat_action", new
        {
            workflowId = owned.WorkflowId, agentId = owned.AgentId, conversationId = owned.ConversationId,
            ownershipEpoch = owned.OwnershipEpoch, promptId = checkpoint.Command.PromptId, observation,
            expectedVersion, idempotencyKey = requestKey
        }, ct);
        if (WorkflowV2Client.RequiredString(result, "promptFingerprint") != checkpoint.Command.Fingerprint)
            throw new IOException("Server chat action did not match the exact prompt.");
        return WorkflowV2Client.RequiredString(result, "nextAction");
    }

    internal async Task<JsonElement> RetryInitializationAsync(DesktopPromptCheckpoint checkpoint,
        OwnedDesktopConversation owned, ProductionChatObservation observation, CancellationToken ct)
    {
        Match(checkpoint, owned);
        if (checkpoint.Command.Role != "PLANNING" || checkpoint.Command.Stage != DesktopPromptStage.A_INITIALIZE ||
            checkpoint.Phase is not (DesktopPromptPhase.ResponseCaptured or DesktopPromptPhase.Reported) ||
            checkpoint.ResponseFingerprint is null ||
            !observation.Readable || !observation.ExactUniqueTitle || !observation.Idle || observation.Generating ||
            observation.Draft != "" || !DesktopPromptRecovery.SameVisiblePrompt(observation.LastPrompt, checkpoint.Command.Body) ||
            !DesktopPromptRecovery.Same(observation.LastResponse, checkpoint.Response))
            throw new IOException("A verified stable Planning initialization response is required before retrying.");
        var status = await client.CallAsync("status", new { workflowId = owned.WorkflowId }, ct);
        if (!status.GetProperty("version").TryGetInt64(out var expectedVersion))
            throw new IOException("Server workflow version is unavailable for initialization retry authorization.");
        var result = await client.CallAsync("retry_initialization", new
        {
            workflowId = owned.WorkflowId, agentId = owned.AgentId, conversationId = owned.ConversationId,
            ownershipEpoch = owned.OwnershipEpoch, promptId = checkpoint.Command.PromptId,
            observation = new
            {
                identityMatched = observation.ExactUniqueTitle,
                idle = observation.Idle && !observation.Generating,
                lastPromptFingerprint = checkpoint.Command.Fingerprint,
                responseFingerprint = checkpoint.ResponseFingerprint
            },
            expectedVersion,
            idempotencyKey = checkpoint.Command.PromptId + ":initialization-retry:" + expectedVersion + ":" + checkpoint.ResponseFingerprint
        }, ct);
        if (!result.TryGetProperty("retryAllowed", out var allowed) || allowed.ValueKind != JsonValueKind.True ||
            WorkflowV2Client.RequiredString(result, "promptId") != checkpoint.Command.PromptId ||
            WorkflowV2Client.RequiredString(result, "promptFingerprint") != checkpoint.Command.Fingerprint)
            throw new IOException("Server did not authorize retrying the exact initialization prompt.");
        return result;
    }

    internal async Task<JsonElement> PersistCapturedResponseAsync(DesktopPromptCheckpoint checkpoint,
        OwnedDesktopConversation owned, long expectedVersion, CancellationToken ct)
    {
        Match(checkpoint, owned);
        if (checkpoint.Phase != DesktopPromptPhase.ResponseCaptured || checkpoint.Response is not { } response ||
            checkpoint.CapturedAt is not { } capturedAt || checkpoint.ResponseFingerprint != DesktopPromptJournal.Fingerprint(response))
            throw new IOException("Complete durable local response required.");
        var command = checkpoint.Command;
        var correlation = owned.Correlation(command.PromptId, command.TaskId, command.RoundId, command.ExecutionId,
            command.BlockerMessageId);
        var result = await journal.InvokeAsync(command.PromptId + ":response-record:" + expectedVersion + ":" + checkpoint.ResponseFingerprint, "record",
            new { correlation, response }, key => new { workflowId = owned.WorkflowId, kind = "RESPONSE",
                content = response, correlation, expectedVersion, idempotencyKey = key }, ct);
        var receipt = RecordReceipt(result, response);
        return await MessageAsync(command.PromptId + ":response:" + expectedVersion + ":" + checkpoint.ResponseFingerprint, owned.WorkflowId, "AGENT_RESPONSE",
            new { promptId = command.PromptId, agentId = owned.AgentId, conversationId = owned.ConversationId,
                responseRef = receipt.Reference, responseFingerprint = receipt.Fingerprint,
                complete = true, capturedAt = capturedAt.ToString("O") }, correlation, expectedVersion, ct);
    }

    internal Task<JsonElement> AcknowledgeInitializationAsync(DesktopPromptCheckpoint checkpoint,
        OwnedDesktopConversation owned, long expectedVersion, CancellationToken ct)
    {
        Match(checkpoint, owned);
        RequireAcknowledgment(checkpoint, DesktopPromptStage.A_INITIALIZE);
        return MessageAsync(checkpoint.Command.PromptId + ":initialized", owned.WorkflowId, "INITIALIZATION_ACK",
            new { agentId = owned.AgentId, conversationId = owned.ConversationId,
                acknowledgedIdentity = true, waitConfirmed = true },
            owned.Correlation(checkpoint.Command.PromptId), expectedVersion, ct);
    }

    internal Task<JsonElement> AcknowledgeInstructionsAsync(DesktopPromptCheckpoint checkpoint,
        OwnedDesktopConversation owned, string instructionVersion, long expectedVersion, CancellationToken ct)
    {
        Match(checkpoint, owned);
        RequireAcknowledgment(checkpoint, DesktopPromptStage.B_INSTRUCTIONS);
        if (string.IsNullOrWhiteSpace(instructionVersion) || instructionVersion.Length > 100)
            throw new ArgumentException("Invalid instruction version.");
        return MessageAsync(checkpoint.Command.PromptId + ":instructed", owned.WorkflowId, "INSTRUCTIONS_ACK",
            new { agentId = owned.AgentId, conversationId = owned.ConversationId, instructionVersion, ready = true },
            owned.Correlation(checkpoint.Command.PromptId), expectedVersion, ct);
    }

    internal Task<JsonElement> SubmitPlanningPacketAsync(DesktopPromptCheckpoint checkpoint, OwnedDesktopConversation owned,
        PlanningInput input, long expectedVersion, CancellationToken ct)
    {
        Match(checkpoint, owned);
        if (owned.Slot != "PLANNING" || checkpoint.Command.Stage != DesktopPromptStage.C_WORK ||
            checkpoint.Phase != DesktopPromptPhase.Reported || string.IsNullOrWhiteSpace(checkpoint.ResponseRef) ||
            input.WorkflowId != owned.WorkflowId || checkpoint.Response is null)
            throw new IOException("Verified captured planning response and durable reference required.");
        return journal.InvokeAsync(checkpoint.Command.PromptId + ":server-planning-packet", "accept_planning_response",
            new { owned.WorkflowId, checkpoint.Command.PromptId, checkpoint.ResponseRef },
            key => new { workflowId = owned.WorkflowId, promptId = checkpoint.Command.PromptId,
                responseRef = checkpoint.ResponseRef, expectedVersion, idempotencyKey = key }, ct);
    }

    internal Task<JsonElement> SubmitA0PlanResponseAsync(DesktopPromptCheckpoint checkpoint, OwnedDesktopConversation owned,
        long expectedVersion, CancellationToken ct)
    {
        Match(checkpoint, owned);
        if (owned.Slot != "A0" || checkpoint.Command.Stage != DesktopPromptStage.C_WORK ||
            checkpoint.Phase != DesktopPromptPhase.Reported || string.IsNullOrWhiteSpace(checkpoint.ResponseRef) ||
            string.IsNullOrWhiteSpace(checkpoint.Command.TaskId))
            throw new IOException("Verified captured A0 task planning response required.");
        return journal.InvokeAsync(checkpoint.Command.PromptId + ":server-a0-plan", "accept_desktop_a0_plan_response",
            new { owned.WorkflowId, checkpoint.Command.PromptId, checkpoint.ResponseRef },
            key => new { workflowId = owned.WorkflowId, promptId = checkpoint.Command.PromptId,
                responseRef = checkpoint.ResponseRef, expectedVersion, idempotencyKey = key }, ct);
    }

    internal Task<JsonElement> SubmitA0FollowUpResponseAsync(DesktopPromptCheckpoint checkpoint, OwnedDesktopConversation owned,
        long expectedVersion, CancellationToken ct)
    {
        Match(checkpoint, owned);
        if (owned.Slot != "A0" || checkpoint.Command.Stage != DesktopPromptStage.D_FOLLOW_UP ||
            checkpoint.Phase != DesktopPromptPhase.Reported || string.IsNullOrWhiteSpace(checkpoint.ResponseRef) ||
            string.IsNullOrWhiteSpace(checkpoint.Command.TaskId))
            throw new IOException("Verified captured A0 follow-up response required.");
        return journal.InvokeAsync(checkpoint.Command.PromptId + ":server-a0-followup", "accept_desktop_a0_followup_response",
            new { owned.WorkflowId, checkpoint.Command.PromptId, checkpoint.ResponseRef },
            key => new { workflowId = owned.WorkflowId, promptId = checkpoint.Command.PromptId,
                responseRef = checkpoint.ResponseRef, expectedVersion, idempotencyKey = key }, ct);
    }

    internal Task<JsonElement> SubmitA0ReviewResponseAsync(DesktopPromptCheckpoint checkpoint, OwnedDesktopConversation owned,
        long expectedVersion, CancellationToken ct)
    {
        Match(checkpoint, owned);
        if (owned.Slot != "A0" || checkpoint.Command.Stage != DesktopPromptStage.E_FINISH ||
            checkpoint.Phase != DesktopPromptPhase.Reported || string.IsNullOrWhiteSpace(checkpoint.ResponseRef) ||
            string.IsNullOrWhiteSpace(checkpoint.Command.TaskId))
            throw new IOException("Verified captured A0 finish review required.");
        return journal.InvokeAsync(checkpoint.Command.PromptId + ":server-a0-review", "accept_desktop_a0_review_response",
            new { owned.WorkflowId, checkpoint.Command.PromptId, checkpoint.ResponseRef },
            key => new { workflowId = owned.WorkflowId, promptId = checkpoint.Command.PromptId,
                responseRef = checkpoint.ResponseRef, expectedVersion, idempotencyKey = key }, ct);
    }

    internal Task<JsonElement> SubmitA0CloseoutResponseAsync(OwnedDesktopConversation owned, string promptId,
        string responseRef, long expectedVersion, CancellationToken ct)
    {
        if (owned.Slot != "A0" || string.IsNullOrWhiteSpace(promptId) || string.IsNullOrWhiteSpace(responseRef))
            throw new IOException("Captured A0 closeout response required.");
        return journal.InvokeAsync(promptId + ":server-a0-closeout", "accept_desktop_a0_closeout_response",
            new { owned.WorkflowId, promptId, responseRef },
            key => new { workflowId = owned.WorkflowId, promptId, responseRef, expectedVersion, idempotencyKey = key }, ct);
    }

    internal Task<JsonElement> AcknowledgeCommandAsync(string commandId, string workflowId, CancellationToken ct)
        => journal.InvokeAsync(commandId + ":delivery-ack", "ack", new { commandId, workflowId },
            key => new { commandId, idempotencyKey = key }, ct);

    // Lease reconciliation is not equivalent to retry permission. Callers must provide evidence
    // for an expired lease and must reconcile uncertain prompt state before any external action.
    internal Task<JsonElement> LeaseAsync(string scope, OwnedDesktopConversation owned, string action,
        string? evidenceRef, long expectedVersion, CancellationToken ct)
    {
        if (action is not ("RENEW" or "RECONCILE") ||
            action == "RECONCILE" && string.IsNullOrWhiteSpace(evidenceRef) ||
            action == "RENEW" && evidenceRef is not null)
            throw new ArgumentException("Invalid lease operation.");
        return journal.InvokeAsync(scope + ":lease", "lease", new { owned, action, evidenceRef }, key =>
        {
            var request = new Dictionary<string, object>
            {
                ["workflowId"] = owned.WorkflowId, ["agentId"] = owned.AgentId, ["conversationId"] = owned.ConversationId,
                ["ownershipEpoch"] = owned.OwnershipEpoch, ["action"] = action,
                ["expectedVersion"] = expectedVersion, ["idempotencyKey"] = key
            };
            if (evidenceRef is not null) request["evidenceRef"] = evidenceRef;
            return request;
        }, ct);
    }

    private void Match(DesktopPromptCheckpoint checkpoint, OwnedDesktopConversation owned)
    {
        var command = checkpoint.Command;
        if (command.ClientId != client.ClientId || command.WorkflowId != owned.WorkflowId ||
            command.AgentId != owned.AgentId || command.ConversationId != owned.ConversationId ||
            command.OwnershipEpoch != owned.OwnershipEpoch || command.Role != owned.Slot)
            throw new IOException("Desktop checkpoint ownership or epoch mismatch.");
    }

    private static void RequireAcknowledgment(DesktopPromptCheckpoint checkpoint, DesktopPromptStage stage)
    {
        if (checkpoint.Command.Stage != stage || checkpoint.Phase != DesktopPromptPhase.Reported ||
            string.IsNullOrWhiteSpace(checkpoint.ResponseRef) || checkpoint.Command.ExpectedAcknowledgment is not { } expected ||
            !DesktopPromptRecovery.Same(checkpoint.Response, expected))
            throw new IOException("Exact acknowledged response not durably reported.");
    }
}
