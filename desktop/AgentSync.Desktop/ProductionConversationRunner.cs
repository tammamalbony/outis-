using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentSync.Desktop;

internal enum ProductionRunnerDecision
{
    CreateOwnedChat, PrepareDraft, SubmitOnce, WaitForResponse, CaptureResponse, Reconcile, Paused
}

// Kept separate from the temporary-chat wizard. This runner uses the same guarded UIA
// observations and text/send primitives, but every action is correlated to a v2 owner/prompt.
internal sealed class ProductionConversationRunner
{
    private readonly WorkflowV2Client client;
    private readonly WorkflowV2Protocol protocol;
    private readonly Func<string, Task> report;
    private readonly CancellationToken cancellationToken;

    internal ProductionConversationRunner(WorkflowV2Client client, Func<string, Task> report,
        CancellationToken cancellationToken)
    {
        this.client = client;
        protocol = new WorkflowV2Protocol(client);
        this.report = report;
        this.cancellationToken = cancellationToken;
    }

    internal static ProductionRunnerDecision Decide(DesktopPromptCheckpoint checkpoint,
        ProductionChatObservation observation, ProductionChatObservation? prior = null)
    {
        var seen = DesktopPromptRecovery.Inspect(checkpoint, observation, prior);
        return seen switch
        {
            DesktopPromptObservation.ReadyForNewChat => ProductionRunnerDecision.CreateOwnedChat,
            DesktopPromptObservation.ReadyForDraft => ProductionRunnerDecision.PrepareDraft,
            DesktopPromptObservation.DraftPresent => ProductionRunnerDecision.SubmitOnce,
            DesktopPromptObservation.Generating or DesktopPromptObservation.WaitingForStableResponse => ProductionRunnerDecision.WaitForResponse,
            DesktopPromptObservation.Captured => ProductionRunnerDecision.CaptureResponse,
            _ => ProductionRunnerDecision.Reconcile
        };
    }

    internal static bool SupportsExecutionContinuation(JsonElement command)
    {
        if (!command.TryGetProperty("kind", out var kind) || kind.GetString() != "EXECUTION_DECISION" ||
            !command.TryGetProperty("dispatchAllowed", out var dispatch) || dispatch.ValueKind != JsonValueKind.True ||
            !command.TryGetProperty("payload", out var payload) ||
            !payload.TryGetProperty("scope", out var scope) || scope.GetString() != "EXECUTION" ||
            !payload.TryGetProperty("continuationStage", out var stage) || stage.GetString() is not ("C_WORK" or "D_FOLLOW_UP") ||
            !payload.TryGetProperty("blockerMessageId", out var blocker) || string.IsNullOrWhiteSpace(blocker.GetString()) ||
            !payload.TryGetProperty("selectedOptionId", out var option) || string.IsNullOrWhiteSpace(option.GetString()) ||
            !payload.TryGetProperty("decision", out var decision) || string.IsNullOrWhiteSpace(decision.GetString()) ||
            !payload.TryGetProperty("correlation", out var correlation) ||
            !correlation.TryGetProperty("agentId", out var agent) || string.IsNullOrWhiteSpace(agent.GetString()) ||
            !correlation.TryGetProperty("conversationId", out var conversation) || string.IsNullOrWhiteSpace(conversation.GetString()) ||
            !correlation.TryGetProperty("ownershipEpoch", out var epoch) || !epoch.TryGetInt64(out var epochValue) || epochValue < 1 ||
            !correlation.TryGetProperty("taskId", out var task) || string.IsNullOrWhiteSpace(task.GetString()))
            return false;
        var hasRound = correlation.TryGetProperty("roundId", out var roundId);
        var hasExecution = correlation.TryGetProperty("executionId", out var executionId);
        var isInitial = stage.GetString() == "C_WORK" && !hasRound && !hasExecution;
        var isRoundReview = stage.GetString() == "D_FOLLOW_UP" && hasRound && hasExecution &&
            roundId.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(roundId.GetString()) &&
            executionId.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(executionId.GetString());
        if (!isInitial && !isRoundReview) return false;
        if (!payload.TryGetProperty("blocker", out var blockerBody) || blockerBody.ValueKind != JsonValueKind.Object ||
            WorkflowPlanning.ParseBlocker(JsonSerializer.Serialize(new { type = "BLOCKER", payload = blockerBody })) is null)
            return false;
        return blockerBody.GetProperty("options").EnumerateArray().Any(item => item.ValueKind == JsonValueKind.Object &&
            item.TryGetProperty("optionId", out var itemOption) && itemOption.GetString() == option.GetString());
    }

    internal async Task RunCommandAsync(JsonElement command)
    {
        if (!command.TryGetProperty("dispatchAllowed", out var allowed) || allowed.ValueKind != JsonValueKind.True)
            throw new IOException("Server did not authorize this command. Refresh; do not act from stale metadata.");
        var kind = WorkflowV2Client.RequiredString(command, "kind");
        if (kind == "DESKTOP_A0_PLAN")
        {
            var planningWorkflowId = WorkflowV2Client.RequiredString(command, "workflowId");
            var active = await client.ActiveTaskAsync(planningWorkflowId, cancellationToken);
            if (!active.TryGetProperty("task", out var task) || task.ValueKind != JsonValueKind.Object ||
                WorkflowV2Client.RequiredString(task, "taskId") != WorkflowV2Client.RequiredString(command.GetProperty("payload"), "taskId"))
                throw new IOException("Server planning command no longer matches the active task.");
            await RunA0ActiveTaskPlanAsync(planningWorkflowId);
            await Acknowledge(command);
            return;
        }
        if (kind == "DESKTOP_A0_REVIEW")
        {
            var reviewWorkflowId = WorkflowV2Client.RequiredString(command, "workflowId");
            var payload = command.GetProperty("payload");
            var reviewTaskId = WorkflowV2Client.RequiredString(payload, "taskId");
            var summary = await client.SummaryAsync(reviewWorkflowId, cancellationToken);
            var round = RequireReviewRound(summary, reviewTaskId);
            if (WorkflowV2Client.RequiredString(round, "roundId") != WorkflowV2Client.RequiredString(payload, "roundId"))
                throw new IOException("Server review command no longer matches the current round.");
            await RunA0RoundReviewAsync(reviewWorkflowId);
            await Acknowledge(command);
            return;
        }
        if (kind == "DESKTOP_A0_CLOSEOUT")
        {
            var closeoutWorkflowId = WorkflowV2Client.RequiredString(command, "workflowId");
            await RunA0RepositoryCloseoutAsync(closeoutWorkflowId);
            await Acknowledge(command);
            return;
        }
        if (kind == "CLEANUP_CONVERSATION")
        {
            await RunArchiveAsync(command);
            return;
        }
        if (kind == "COORDINATOR_A0_REPORT")
        {
            await RunCoordinatorA0ReportAsync(command);
            return;
        }
        if (kind == "COORDINATOR_REPOSITORY_SETUP")
        {
            await RunCoordinatorRepositorySetupAsync(command);
            return;
        }
        if (kind == "PLANNING_DECISION")
        {
            await RunPlanningDecisionAsync(command);
            return;
        }
        if (kind == "USER_DECISION_REQUIRED")
        {
            await report("A decision is needed. Open the server's Workflows page to choose an option.");
            return;
        }
        if (kind == "EXECUTION_DECISION")
        {
            if (!SupportsExecutionContinuation(command))
                throw new IOException("Execution decision is not an exact, dispatchable A0 continuation.");
            await RunExecutionDecisionAsync(command);
            return;
        }
        if (kind is not ("PREPARE_TASK_LIST" or "INITIALIZE_A0"))
            throw new IOException("This Desktop runner does not own that command type.");
        var owned = OwnedDesktopConversation.FromCommand(command);
        var workflowId = owned.WorkflowId;
        var title = CommandTitle(command, owned);
        await EnsureNoUnresolvedPromptAsync(owned, kind == "PREPARE_TASK_LIST");

        PlanningInput? planning = kind == "PREPARE_TASK_LIST" ? PlanningInput.FromCommand(command) : null;
        var instructions = ReadinessPrompt(command);
        var identity = IdentityPrompt(command);
        var status = await StatusAsync(workflowId);
        var conversation = status.GetProperty("ownedConversations").EnumerateArray().Single(item =>
            WorkflowV2Client.RequiredString(item, "conversationId") == owned.ConversationId);
        var recordedIdentity = conversation.GetProperty("prompts").EnumerateArray().FirstOrDefault(item =>
            ReadRecoveryText(item, "stage") == "A_INITIALIZE");
        if (recordedIdentity.ValueKind == JsonValueKind.Object)
            identity.Body = await ReadWholeRecordAsync(workflowId, "PROMPT",
                WorkflowV2Client.RequiredString(recordedIdentity, "promptId"));
        var recordedInstructions = conversation.GetProperty("prompts").EnumerateArray().FirstOrDefault(item =>
            ReadRecoveryText(item, "stage") == "B_INSTRUCTIONS");
        if (recordedInstructions.ValueKind == JsonValueKind.Object)
            instructions.Body = await ReadWholeRecordAsync(workflowId, "PROMPT",
                WorkflowV2Client.RequiredString(recordedInstructions, "promptId"));
        var identityRun = await RunPromptWithOwnershipAsync(command, owned, title, DesktopPromptStage.A_INITIALIZE,
            identity.Body, identity.Expected, null, null, createChat: true);
        owned = identityRun.Owned;
        var identityCheckpoint = identityRun.Checkpoint;
        await protocol.AcknowledgeInitializationAsync(identityCheckpoint, owned, CurrentVersion(await StatusAsync(workflowId)), cancellationToken);

        var instructionRun = await RunPromptWithOwnershipAsync(command, owned, title, DesktopPromptStage.B_INSTRUCTIONS,
            instructions.Body, instructions.Expected, identity.Body, identityCheckpoint.Response, createChat: false);
        owned = instructionRun.Owned;
        var instructionCheckpoint = instructionRun.Checkpoint;
        await protocol.AcknowledgeInstructionsAsync(instructionCheckpoint, owned, instructions.Version,
            CurrentVersion(await StatusAsync(workflowId)), cancellationToken);

        if (planning is null)
        {
            await Acknowledge(command);
            await report("A0 identity and bounded instructions are confirmed. Repository preflight is paused: Desktop has no trusted repository verifier, so it will not report checks as passing.");
            return;
        }

        await FinishPlanningAsync(command, owned, planning, instructions.Body, instructionCheckpoint.Response!, null);
    }

    private async Task RunCoordinatorA0ReportAsync(JsonElement command)
    {
        var owned = OwnedDesktopConversation.FromCommand(command);
        var payload = command.GetProperty("payload");
        var commandId = WorkflowV2Client.RequiredString(command, "commandId");
        var taskId = WorkflowV2Client.RequiredString(payload, "taskId");
        var ready = await client.CallAsync("coordinator_review", new
        {
            workflowId = owned.WorkflowId, commandId,
            idempotencyKey = commandId + ":ready:" + Guid.NewGuid().ToString("N")
        }, cancellationToken);
        var status = await StatusAsync(owned.WorkflowId);
        var conversation = status.GetProperty("ownedConversations").EnumerateArray().Single(row =>
            WorkflowV2Client.RequiredString(row, "conversationId") == owned.ConversationId);
        var previousPrompt = await ReadWholeRecordAsync(owned.WorkflowId, "PROMPT", WorkflowV2Client.RequiredString(ready, "priorPromptId"));
        var previousResponse = await ReadWholeRecordAsync(owned.WorkflowId, "RESPONSE", WorkflowV2Client.RequiredString(ready, "priorResponseRef"));
        var prompt = await protocol.SavedPromptAsync(commandId, DesktopPromptStage.C_WORK, cancellationToken)
            ?? WorkflowV2Client.RequiredString(ready, "reviewPrompt");
        var checkpoint = await RunPromptAsync(command, owned, RegisteredTitle(conversation), DesktopPromptStage.C_WORK,
            prompt, null, previousPrompt, previousResponse, createChat: false, taskId: taskId);
        await client.CallAsync("coordinator_review", new
        {
            workflowId = owned.WorkflowId, commandId, responseRef = checkpoint.ResponseRef,
            idempotencyKey = commandId + ":reply"
        }, cancellationToken);
        await report("Coordinator reply is available in the Chrome workflow.");
    }

    private async Task RunCoordinatorRepositorySetupAsync(JsonElement command)
    {
        var owned = OwnedDesktopConversation.FromCommand(command);
        var payload = command.GetProperty("payload");
        var status = await StatusAsync(owned.WorkflowId);
        var conversation = status.GetProperty("ownedConversations").EnumerateArray().Single(row =>
            WorkflowV2Client.RequiredString(row, "conversationId") == owned.ConversationId);
        var previousPrompt = await ReadWholeRecordAsync(owned.WorkflowId, "PROMPT", WorkflowV2Client.RequiredString(payload, "priorPromptId"));
        var previousResponse = await ReadWholeRecordAsync(owned.WorkflowId, "RESPONSE", WorkflowV2Client.RequiredString(payload, "priorResponseRef"));
        var commandId = WorkflowV2Client.RequiredString(command, "commandId");
        var prompt = await protocol.SavedPromptAsync(commandId, DesktopPromptStage.C_WORK, cancellationToken)
            ?? WorkflowV2Client.RequiredString(payload, "setupPrompt");
        await report("Coordinator is preparing the repository and pull request.");
        var checkpoint = await RunPromptAsync(command, owned, RegisteredTitle(conversation), DesktopPromptStage.C_WORK,
            prompt, null, previousPrompt, previousResponse, createChat: false);
        await client.CallAsync("coordinator_repository_setup", new
        {
            workflowId = owned.WorkflowId, promptId = checkpoint.Command.PromptId,
            idempotencyKey = commandId + ":verify-setup-server-decision"
        }, cancellationToken);
        await Acknowledge(command);
        await report("Repository and pull request verified. The first task is queued for Chrome A0.");
    }

    internal static bool AllowsArchiveAttempt(JsonElement receipt, string operationId, string conversationId, long epoch) =>
        receipt.TryGetProperty("dispatchAllowed", out var allowed) && allowed.ValueKind == JsonValueKind.True &&
        (!receipt.TryGetProperty("replayed", out var replayed) || replayed.ValueKind == JsonValueKind.False) &&
        WorkflowV2Client.RequiredString(receipt, "operation") == "ARCHIVE" &&
        WorkflowV2Client.RequiredString(receipt, "cleanupOperationId") == operationId &&
        WorkflowV2Client.RequiredString(receipt, "conversationId") == conversationId &&
        receipt.GetProperty("ownershipEpoch").GetInt64() == epoch;

    private async Task RunArchiveAsync(JsonElement command)
    {
        var workflowId = WorkflowV2Client.RequiredString(command, "workflowId");
        var payload = command.GetProperty("payload");
        var operationId = WorkflowV2Client.RequiredString(payload, "cleanupOperationId");
        var conversationId = WorkflowV2Client.RequiredString(payload, "conversationId");
        var agentId = WorkflowV2Client.RequiredString(payload, "agentId");
        var epoch = payload.GetProperty("ownershipEpoch").GetInt64();
        var status = await StatusAsync(workflowId);
        if (WorkflowV2Client.RequiredString(status, "state") != "CLEANUP_PENDING" ||
            WorkflowV2Client.RequiredString(payload, "operation") != "ARCHIVE" ||
            WorkflowV2Client.RequiredString(payload, "workflowId") != workflowId || epoch < 1)
            throw new IOException("The workflow has no matching archive command.");

        var agent = status.GetProperty("agents").EnumerateArray().Single(item =>
            WorkflowV2Client.RequiredString(item, "agentId") == agentId);
        var owned = new OwnedDesktopConversation(workflowId, agentId, conversationId, epoch,
            WorkflowV2Client.RequiredString(agent, "slot"));
        var correlation = owned.Correlation();
        var conversation = status.GetProperty("ownedConversations").EnumerateArray().Single(item =>
            WorkflowV2Client.RequiredString(item, "conversationId") == conversationId &&
            WorkflowV2Client.RequiredString(item, "agentId") == agentId &&
            item.GetProperty("ownershipEpoch").GetInt64() == epoch &&
            (payload.TryGetProperty("taskId", out _) || item.GetProperty("leaseExpired").ValueKind == JsonValueKind.False));
        var title = RegisteredTitle(conversation);
        var last = conversation.GetProperty("prompts").EnumerateArray().First();
        if (WorkflowV2Client.RequiredString(last, "state") != "RESPONSE_CAPTURED")
            throw new IOException("The most recent Desktop turn has no captured response.");
        var prompt = await ReadWholeRecordAsync(workflowId, "PROMPT", WorkflowV2Client.RequiredString(last, "promptId"));
        var response = await ReadWholeRecordAsync(workflowId, "RESPONSE", WorkflowV2Client.RequiredString(last, "responseRef"));
        var target = await Task.Run(() => ProductionConversation.ObserveArchiveTarget(title, prompt, response, owned.Slot != "PLANNING"), cancellationToken);
        if (target is null)
            throw new IOException("The owned chat could not be uniquely verified as idle with an empty composer. Open it safely and retry.");

        var observed = await protocol.RecordEvidenceAsync(operationId + ":archive-target", workflowId,
            $"Exact Desktop title and latest durable turn matched with an idle empty composer. Conversation: {conversationId}. Epoch: {epoch}.",
            CurrentVersion(await StatusAsync(workflowId)), cancellationToken);
        // Use the server response directly. A cached first receipt could otherwise authorize a second invocation.
        var receipt = await client.CallAsync("cleanup_intent", new
        {
            workflowId, cleanupOperationId = operationId, agentId, conversationId, ownershipEpoch = epoch,
            evidenceRef = observed.Reference, expectedVersion = observed.Version, idempotencyKey = operationId + ":desktop-archive"
        }, cancellationToken);
        if (!AllowsArchiveAttempt(receipt, operationId, conversationId, epoch))
            throw new IOException("No fresh one-use archive authorization. Reconcile the operation with the provider.");

        var request = await Task.Run(
            () => DesktopChatAdapter.RunCurrentChatCommand(target, archive: true, guardedArchive: true, requireKnownWorkspace: owned.Slot != "PLANNING"), cancellationToken);
        var archived = request.StartsWith("Archive requested", StringComparison.Ordinal) &&
            await DesktopChatService.Check(
                () => (DesktopChatAdapter.CheckArchiveNotice(title), "Waiting for ChatGPT to confirm the archive."),
                TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(200), null, cancellationToken) is { Ready: true };
        cancellationToken.ThrowIfCancellationRequested();
        var outcome = archived ? "ARCHIVED" : "UNCERTAIN";
        var evidence = await protocol.RecordEvidenceAsync(operationId + ":archive-outcome", workflowId,
            archived ? "The verified Desktop chat left the active view and ChatGPT showed an archive notice."
                     : "Archive intent was recorded, but Desktop could not verify the result. Operator reconciliation is required.",
            CurrentVersion(await StatusAsync(workflowId)), cancellationToken);
        await protocol.MessageAsync(operationId + ":archive-result", workflowId, "CLEANUP_RESULT",
            new { cleanupOperationId = operationId, conversationId, agentId, result = outcome, evidenceRef = evidence.Reference },
            correlation, evidence.Version, cancellationToken);
        await Acknowledge(command);
        await report(archived ? "Desktop archive confirmed and recorded." :
            "Desktop archive outcome is uncertain. Check ChatGPT and reconcile the existing operation before proceeding.");
    }

    internal async Task RunA0ActiveTaskPlanAsync(string workflowId)
    {
        var status = await client.StatusAsync(workflowId, cancellationToken);
        var state = WorkflowV2Client.RequiredString(status, "state");
        if (state != "EXECUTING_TASKS")
            throw new IOException("A0 task planning is gated until the server reports EXECUTING_TASKS after trusted preflight verification.");
        var active = await client.ActiveTaskAsync(workflowId, cancellationToken);
        if (!active.TryGetProperty("task", out var task) || task.ValueKind != JsonValueKind.Object)
            throw new IOException("Server has no active task to plan.");
        var taskId = WorkflowV2Client.RequiredString(task, "taskId");
        var summary = await client.SummaryAsync(workflowId, cancellationToken);
        if (summary.TryGetProperty("round", out var round) && round.ValueKind == JsonValueKind.Object)
            throw new IOException("A round already exists. Wait for extension workers and use summary review; this safe runner only starts a task's first round.");
        if (!status.TryGetProperty("agents", out var agents) || agents.ValueKind != JsonValueKind.Array ||
            !status.TryGetProperty("ownedConversations", out var conversations) || conversations.ValueKind != JsonValueKind.Array)
            throw new IOException("A0 ownership snapshot is unavailable.");
        var agent = agents.EnumerateArray().FirstOrDefault(a => a.TryGetProperty("slot", out var slot) && slot.GetString() == "A0");
        if (agent.ValueKind != JsonValueKind.Object || WorkflowV2Client.RequiredString(agent, "state") != "READY" ||
            !agent.TryGetProperty("leaseExpired", out var expired) || expired.ValueKind != JsonValueKind.False)
            throw new IOException("A0 must be ready with a live lease before planning this task.");
        var owned = new OwnedDesktopConversation(workflowId, WorkflowV2Client.RequiredString(agent, "agentId"),
            WorkflowV2Client.RequiredString(agent, "conversationId"), agent.GetProperty("ownershipEpoch").GetInt64(), "A0");
        var conversation = conversations.EnumerateArray().FirstOrDefault(c =>
            c.TryGetProperty("conversationId", out var id) && id.GetString() == owned.ConversationId);
        if (conversation.ValueKind != JsonValueKind.Object || !conversation.TryGetProperty("prompts", out var prompts) || prompts.ValueKind != JsonValueKind.Array)
            throw new IOException("A0 prompt history is unavailable.");
        var title = RegisteredTitle(conversation);
        var previous = prompts.EnumerateArray().FirstOrDefault(p =>
            p.TryGetProperty("stage", out var stage) && stage.GetString() == "B_INSTRUCTIONS" &&
            p.TryGetProperty("state", out var promptState) && promptState.GetString() == "RESPONSE_CAPTURED" &&
            p.TryGetProperty("responseRef", out var responseRef) && responseRef.ValueKind == JsonValueKind.String);
        if (previous.ValueKind != JsonValueKind.Object)
            throw new IOException("A0 instructions acknowledgment is not durably captured.");
        var previousPrompt = await ReadWholeRecordAsync(workflowId, "PROMPT", WorkflowV2Client.RequiredString(previous, "promptId"));
        var previousResponse = await ReadWholeRecordAsync(workflowId, "RESPONSE", WorkflowV2Client.RequiredString(previous, "responseRef"));
        var commandId = "a0-first-round-" + taskId;
        var syntheticCommand = JsonSerializer.SerializeToElement(new { commandId, workflowId });
        var body = await DesktopA0PlanPromptAsync(workflowId, taskId, commandId, null);
        await report("A0 is reviewing the server active task and summary. No repository claims are inferred from these records.");
        var checkpoint = await RunPromptAsync(syntheticCommand, owned, title, DesktopPromptStage.C_WORK,
            body, null, previousPrompt, previousResponse, createChat: false, taskId: taskId);
        await ProcessA0PlanResponseAsync(checkpoint, owned);
    }

    internal async Task RunA0RoundReviewAsync(string workflowId)
    {
        var status = await client.StatusAsync(workflowId, cancellationToken);
        if (WorkflowV2Client.RequiredString(status, "state") != "EXECUTING_TASKS")
            throw new IOException("A0 round review requires EXECUTING_TASKS.");
        var active = await client.ActiveTaskAsync(workflowId, cancellationToken);
        if (!active.TryGetProperty("task", out var task) || task.ValueKind != JsonValueKind.Object)
            throw new IOException("A0 round review requires the current active task.");
        var taskId = WorkflowV2Client.RequiredString(task, "taskId");
        var summary = await client.SummaryAsync(workflowId, cancellationToken);
        var round = RequireReviewRound(summary, taskId);
        var roundId = WorkflowV2Client.RequiredString(round, "roundId");
        var roundPosition = round.GetProperty("position").GetInt32();
        if (roundPosition < 1 || roundPosition > 10)
            throw new IOException("A0 round position is outside the server's configured bound.");
        if (summary.TryGetProperty("truncated", out var summaryTruncated) && summaryTruncated.ValueKind == JsonValueKind.True)
            throw new IOException("Server summary is truncated; A0 cannot verify exact worker evidence.");
        await client.CallAsync("desktop_a0_review_workers", new { workflowId, taskId, roundId }, cancellationToken);
        var reviewDecision = await client.CallAsync("desktop_a0_review_stage", new { workflowId, taskId, roundId }, cancellationToken);
        var stage = WorkflowV2Client.RequiredString(reviewDecision, "stage") switch
        {
            "E_FINISH" => DesktopPromptStage.E_FINISH,
            "D_FOLLOW_UP" => DesktopPromptStage.D_FOLLOW_UP,
            _ => throw new IOException("Server returned an unsupported A0 review stage.")
        };

        var (owned, conversation) = RequireA0Owner(status, workflowId);
        var prompts = conversation.GetProperty("prompts");
        var prior = prompts.EnumerateArray().FirstOrDefault(item =>
            item.TryGetProperty("taskId", out var priorTask) && priorTask.ValueKind == JsonValueKind.String && priorTask.GetString() == taskId &&
            item.TryGetProperty("stage", out var stage) && stage.GetString() is "C_WORK" or "D_FOLLOW_UP" &&
            item.TryGetProperty("state", out var promptState) && promptState.GetString() == "RESPONSE_CAPTURED" &&
            item.TryGetProperty("responseRef", out var responseRef) && responseRef.ValueKind == JsonValueKind.String);
        if (prior.ValueKind != JsonValueKind.Object)
            throw new IOException("A0 has no captured task response to continue from.");
        var previousPrompt = await ReadWholeRecordAsync(workflowId, "PROMPT", WorkflowV2Client.RequiredString(prior, "promptId"));
        var previousResponse = await ReadWholeRecordAsync(workflowId, "RESPONSE", WorkflowV2Client.RequiredString(prior, "responseRef"));
        if (previousResponse.Length == 0) throw new IOException("A0 previous response record is empty.");
        var supervisorExecutionId = WorkflowV2Client.RequiredString(round, "supervisorExecutionId");
        var commandId = $"a0-round-review-{taskId}-{roundId}";
        var body = await DesktopA0ReviewPromptAsync(workflowId, taskId, roundId, commandId, stage, null);
        await report(stage == DesktopPromptStage.E_FINISH
            ? "All participating workers have durable successful finishes. A0 is preparing its evidence-bound task review."
            : "The round is reviewed with incomplete worker outcomes. A0 is preparing a bounded follow-up plan.");
        var syntheticCommand = JsonSerializer.SerializeToElement(new { commandId, workflowId });
        var checkpoint = await RunPromptAsync(syntheticCommand, owned, RegisteredTitle(conversation), stage, body, null,
            previousPrompt, previousResponse, createChat: false, taskId: taskId, roundId: roundId,
            executionId: supervisorExecutionId);
        if (checkpoint.Phase != DesktopPromptPhase.Reported || string.IsNullOrWhiteSpace(checkpoint.ResponseRef))
            throw new IOException("A0 review response was not durably captured.");
        if (stage == DesktopPromptStage.E_FINISH)
            await SubmitA0ReviewResponseAsync(checkpoint, owned);
        else
            await SubmitA0FollowUpResponseAsync(checkpoint, owned);
    }

    internal async Task RunA0RepositoryCloseoutAsync(string workflowId)
    {
        var status = await StatusAsync(workflowId);
        if (WorkflowV2Client.RequiredString(status, "state") != "REPOSITORY_CLOSEOUT")
            throw new IOException("Repository closeout requires all tasks to be verified by the server.");
        var (owned, conversation) = RequireA0Owner(status, workflowId);
        var prior = conversation.GetProperty("prompts").EnumerateArray().FirstOrDefault(item =>
            WorkflowV2Client.RequiredString(item, "state") == "RESPONSE_CAPTURED");
        if (prior.ValueKind != JsonValueKind.Object)
            throw new IOException("A0 closeout requires a captured conversation checkpoint.");
        var priorId = WorkflowV2Client.RequiredString(prior, "promptId");
        var priorRef = WorkflowV2Client.RequiredString(prior, "responseRef");
        var priorPrompt = await ReadWholeRecordAsync(workflowId, "PROMPT", priorId);
        var priorResponse = await ReadWholeRecordAsync(workflowId, "RESPONSE", priorRef);
        if (string.IsNullOrWhiteSpace(priorResponse))
            throw new IOException("The preceding A0 response is unavailable.");

        var priorStatus = await client.CallAsync("desktop_a0_closeout_response_status",
            new { workflowId, promptId = priorId, responseRef = priorRef }, cancellationToken);
        if (priorStatus.GetProperty("isCloseout").GetBoolean())
        {
            if (priorStatus.GetProperty("valid").GetBoolean())
            {
                await SubmitA0RepositoryCloseoutAsync(owned, priorId, priorRef);
                return;
            }
            await report("The previous closeout response was incomplete or invalid. Requesting an updated review in the same A0 conversation.");
        }

        var commandId = $"a0-closeout-{workflowId}-{priorId}";
        var body = await protocol.SavedPromptAsync(commandId, DesktopPromptStage.C_WORK, cancellationToken);
        if (body is null)
        {
            var prompt = await client.CallAsync("desktop_a0_closeout_prompt", new { workflowId }, cancellationToken);
            body = WorkflowV2Client.RequiredString(prompt, "prompt");
        }
        var command = JsonSerializer.SerializeToElement(new { commandId, workflowId });
        var checkpoint = await RunPromptAsync(command, owned, RegisteredTitle(conversation), DesktopPromptStage.C_WORK,
            body, null, priorPrompt, priorResponse, createChat: false);
        if (checkpoint.Phase != DesktopPromptPhase.Reported || string.IsNullOrWhiteSpace(checkpoint.ResponseRef))
            throw new IOException("A0 closeout response was not durably captured.");
        await SubmitA0RepositoryCloseoutAsync(owned, checkpoint.Command.PromptId, checkpoint.ResponseRef);
    }

    private async Task SubmitA0RepositoryCloseoutAsync(OwnedDesktopConversation owned, string promptId, string responseRef)
    {
        var workflowId = owned.WorkflowId;
        var result = await protocol.SubmitA0CloseoutResponseAsync(owned, promptId, responseRef,
            CurrentVersion(await StatusAsync(workflowId)), cancellationToken);
        if ((!result.TryGetProperty("alreadyAccepted", out var replay) || !replay.GetBoolean()) &&
            WorkflowV2Client.RequiredString(result, "state") != "WAITING_FOR_APPROVAL")
            throw new IOException("Server did not confirm the closeout approval gate.");
        await report($"A0 closeout report {WorkflowV2Client.RequiredString(result, "messageId")} was recorded for independent operator approval.");
    }

    private async Task RunExecutionDecisionAsync(JsonElement command)
    {
        var workflowId = WorkflowV2Client.RequiredString(command, "workflowId");
        var payload = command.GetProperty("payload");
        var stageName = WorkflowV2Client.RequiredString(payload, "continuationStage");
        if (WorkflowV2Client.RequiredString(payload, "scope") != "EXECUTION" ||
            stageName is not ("C_WORK" or "D_FOLLOW_UP"))
            throw new IOException("This Desktop continuation supports only server-authorized A0 C_WORK or D_FOLLOW_UP decisions.");
        var stage = stageName == "C_WORK" ? DesktopPromptStage.C_WORK : DesktopPromptStage.D_FOLLOW_UP;
        var blockerId = WorkflowV2Client.RequiredString(payload, "blockerMessageId");
        var correlation = payload.GetProperty("correlation");
        var agentId = WorkflowV2Client.RequiredString(correlation, "agentId");
        var conversationId = WorkflowV2Client.RequiredString(correlation, "conversationId");
        if (!correlation.GetProperty("ownershipEpoch").TryGetInt64(out var epoch) || epoch < 1 ||
            !correlation.TryGetProperty("taskId", out var correlatedTask) || correlatedTask.ValueKind != JsonValueKind.String)
            throw new IOException("Execution decision lacks exact A0 conversation/task correlation.");
        var taskId = correlatedTask.GetString()!;
        var roundId = stage == DesktopPromptStage.D_FOLLOW_UP
            ? WorkflowV2Client.RequiredString(correlation, "roundId") : null;
        var executionId = stage == DesktopPromptStage.D_FOLLOW_UP
            ? WorkflowV2Client.RequiredString(correlation, "executionId") : null;
        var status = await client.StatusAsync(workflowId, cancellationToken);
        if (WorkflowV2Client.RequiredString(status, "state") != "EXECUTING_TASKS")
            throw new IOException("A0 continuation requires the workflow to remain in EXECUTING_TASKS.");
        var active = await client.ActiveTaskAsync(workflowId, cancellationToken);
        if (!active.TryGetProperty("task", out var task) || task.ValueKind != JsonValueKind.Object ||
            WorkflowV2Client.RequiredString(task, "taskId") != taskId)
            throw new IOException("The blocker task is no longer the active task; continuation is paused.");
        var summary = await client.SummaryAsync(workflowId, cancellationToken);
        JsonElement? round = null;
        if (summary.TryGetProperty("round", out var roundValue) && roundValue.ValueKind == JsonValueKind.Object)
            round = roundValue;
        if (stage == DesktopPromptStage.C_WORK && round is not null)
            throw new IOException("A round now exists; this C_WORK continuation is no longer safe to run.");
        if (stage == DesktopPromptStage.D_FOLLOW_UP &&
            (round is null || WorkflowV2Client.RequiredString(round.Value, "state") != "REVIEW" ||
             WorkflowV2Client.RequiredString(round.Value, "roundId") != roundId ||
             WorkflowV2Client.RequiredString(round.Value, "supervisorExecutionId") != executionId))
            throw new IOException("A0 D_FOLLOW_UP continuation no longer matches the exact review round/execution.");
        if (!status.TryGetProperty("agents", out var agents) || agents.ValueKind != JsonValueKind.Array ||
            !status.TryGetProperty("ownedConversations", out var conversations) || conversations.ValueKind != JsonValueKind.Array)
            throw new IOException("A0 ownership snapshot is unavailable.");
        var agent = agents.EnumerateArray().FirstOrDefault(item =>
            item.TryGetProperty("agentId", out var id) && id.GetString() == agentId &&
            item.TryGetProperty("slot", out var slot) && slot.GetString() == "A0");
        if (agent.ValueKind != JsonValueKind.Object || WorkflowV2Client.RequiredString(agent, "state") != "READY" ||
            WorkflowV2Client.RequiredString(agent, "conversationId") != conversationId ||
            agent.GetProperty("ownershipEpoch").GetInt64() != epoch ||
            !agent.TryGetProperty("leaseExpired", out var expired) || expired.ValueKind != JsonValueKind.False)
            throw new IOException("The exact A0 owner/epoch is not live and ready; reconcile before continuing.");
        var owned = new OwnedDesktopConversation(workflowId, agentId, conversationId, epoch, "A0");
        var conversation = conversations.EnumerateArray().FirstOrDefault(item =>
            item.TryGetProperty("conversationId", out var id) && id.GetString() == conversationId);
        if (conversation.ValueKind != JsonValueKind.Object || !conversation.TryGetProperty("prompts", out var prompts) || prompts.ValueKind != JsonValueKind.Array)
            throw new IOException("A0 prompt history is unavailable.");
        var prior = prompts.EnumerateArray().FirstOrDefault(item =>
            item.TryGetProperty("taskId", out var priorTask) && priorTask.ValueKind == JsonValueKind.String && priorTask.GetString() == taskId &&
            item.TryGetProperty("stage", out var priorStage) && priorStage.GetString() == stageName &&
            (stage == DesktopPromptStage.C_WORK ||
                item.TryGetProperty("roundId", out var priorRound) && priorRound.GetString() == roundId &&
                item.TryGetProperty("executionId", out var priorExecution) && priorExecution.GetString() == executionId) &&
            item.TryGetProperty("state", out var promptState) && promptState.GetString() == "RESPONSE_CAPTURED" &&
            item.TryGetProperty("responseRef", out var responseRef) && responseRef.ValueKind == JsonValueKind.String);
        if (prior.ValueKind != JsonValueKind.Object)
            throw new IOException("No captured A0 C_WORK response exists for this task blocker.");
        var previousPrompt = await ReadWholeRecordAsync(workflowId, "PROMPT", WorkflowV2Client.RequiredString(prior, "promptId"));
        var previousResponse = await ReadWholeRecordAsync(workflowId, "RESPONSE", WorkflowV2Client.RequiredString(prior, "responseRef"));
        if (!payload.TryGetProperty("blocker", out var blocker) || blocker.ValueKind != JsonValueKind.Object)
            throw new IOException("Server decision lacks its blocker body.");
        DesktopPromptCheckpoint checkpoint;
        if (stage == DesktopPromptStage.C_WORK)
        {
            var body = await DesktopA0PlanPromptAsync(workflowId, taskId, WorkflowV2Client.RequiredString(command, "commandId"),
                WorkflowV2Client.RequiredString(command, "commandId"));
            checkpoint = await RunPromptAsync(command, owned, RegisteredTitle(conversation), stage, body, null,
                previousPrompt, previousResponse, createChat: false, taskId: taskId, blockerMessageId: blockerId);
            await ProcessA0PlanResponseAsync(checkpoint, owned);
        }
        else
        {
            var commandId = WorkflowV2Client.RequiredString(command, "commandId");
            var body = await DesktopA0ReviewPromptAsync(workflowId, taskId, roundId!, commandId, stage, commandId);
            checkpoint = await RunPromptAsync(command, owned, RegisteredTitle(conversation), stage, body, null,
                previousPrompt, previousResponse, createChat: false, taskId: taskId, roundId: roundId,
                executionId: executionId, blockerMessageId: blockerId);
            await SubmitA0FollowUpResponseAsync(checkpoint, owned);
        }
        await Acknowledge(command);
    }

    private async Task ProcessA0PlanResponseAsync(DesktopPromptCheckpoint checkpoint, OwnedDesktopConversation owned)
    {
        var result = await protocol.SubmitA0PlanResponseAsync(checkpoint, owned,
            CurrentVersion(await StatusAsync(owned.WorkflowId)), cancellationToken);
        if (WorkflowV2Client.RequiredString(result, "type") == "BLOCKER")
            await report("A0 blocker was recorded by the server. Wait for the user decision.");
        else
            await report($"Server accepted the A0 plan and started round {WorkflowV2Client.RequiredString(result, "roundId")}.");
    }

    private JsonElement RequireReviewRound(JsonElement summary, string taskId)
    {
        if (!summary.TryGetProperty("task", out var summaryTask) || summaryTask.ValueKind != JsonValueKind.Object ||
            WorkflowV2Client.RequiredString(summaryTask, "taskId") != taskId ||
            !summary.TryGetProperty("round", out var round) || round.ValueKind != JsonValueKind.Object ||
            WorkflowV2Client.RequiredString(round, "state") != "REVIEW" ||
            WorkflowV2Client.RequiredString(round, "roundId").Length == 0)
            throw new IOException("Server summary does not report this active task's round as REVIEW.");
        return round;
    }

    private (OwnedDesktopConversation Owned, JsonElement Conversation) RequireA0Owner(JsonElement status, string workflowId)
    {
        if (!status.TryGetProperty("agents", out var agents) || agents.ValueKind != JsonValueKind.Array ||
            !status.TryGetProperty("ownedConversations", out var conversations) || conversations.ValueKind != JsonValueKind.Array)
            throw new IOException("A0 ownership snapshot is unavailable.");
        var agent = agents.EnumerateArray().FirstOrDefault(item => item.TryGetProperty("slot", out var slot) && slot.GetString() == "A0");
        if (agent.ValueKind != JsonValueKind.Object || WorkflowV2Client.RequiredString(agent, "state") != "READY" ||
            !agent.TryGetProperty("leaseExpired", out var expired) || expired.ValueKind != JsonValueKind.False)
            throw new IOException("A0 must be ready with a live lease before reviewing this round.");
        var owned = new OwnedDesktopConversation(workflowId, WorkflowV2Client.RequiredString(agent, "agentId"),
            WorkflowV2Client.RequiredString(agent, "conversationId"), agent.GetProperty("ownershipEpoch").GetInt64(), "A0");
        var conversation = conversations.EnumerateArray().FirstOrDefault(item =>
            item.TryGetProperty("conversationId", out var id) && id.GetString() == owned.ConversationId);
        if (conversation.ValueKind != JsonValueKind.Object ||
            !conversation.TryGetProperty("prompts", out var prompts) || prompts.ValueKind != JsonValueKind.Array)
            throw new IOException("A0's durable prompt history is unavailable.");
        return (owned, conversation);
    }

    private async Task SubmitA0FollowUpResponseAsync(DesktopPromptCheckpoint checkpoint, OwnedDesktopConversation owned)
    {
        var result = await protocol.SubmitA0FollowUpResponseAsync(checkpoint, owned,
            CurrentVersion(await StatusAsync(owned.WorkflowId)), cancellationToken);
        var type = WorkflowV2Client.RequiredString(result, "type");
        if (type == "BLOCKER")
            await report("A0 follow-up blocker was recorded by the server. Wait for the user decision.");
        else if (type == "TASK_FAILED")
            await report("A0 task failure was recorded by the server; the task cursor has not advanced.");
        else if (type == "FOLLOW_UP_PLAN")
            await report($"Server accepted the A0 follow-up plan and started round {WorkflowV2Client.RequiredString(result, "roundId")}.");
        else throw new IOException("Server returned an unsupported follow-up result.");
    }

    private async Task SubmitA0ReviewResponseAsync(DesktopPromptCheckpoint checkpoint, OwnedDesktopConversation owned)
    {
        var result = await protocol.SubmitA0ReviewResponseAsync(checkpoint, owned,
            CurrentVersion(await StatusAsync(owned.WorkflowId)), cancellationToken);
        var type = WorkflowV2Client.RequiredString(result, "type");
        if (type == "TASK_FAILED")
            await report("A0 task failure was recorded by the server; the task cursor has not advanced.");
        else if (type == "A0_TASK_REVIEW")
            await report("A0 task completion awaits independent operator verification; the task cursor has not advanced.");
        else throw new IOException("Server returned an unsupported review result.");
    }

    private async Task RunPlanningDecisionAsync(JsonElement command)
    {
        var workflowId = WorkflowV2Client.RequiredString(command, "workflowId");
        var status = await client.StatusAsync(workflowId, cancellationToken);
        if (!status.TryGetProperty("agents", out var agents) || agents.ValueKind != JsonValueKind.Array ||
            !status.TryGetProperty("ownedConversations", out var conversations) || conversations.ValueKind != JsonValueKind.Array)
            throw new IOException("Server did not return the assigned planning conversation; decision remains pending.");
        var agent = agents.EnumerateArray().FirstOrDefault(a => a.TryGetProperty("slot", out var slot) && slot.GetString() == "PLANNING");
        if (agent.ValueKind != JsonValueKind.Object ||
            !agent.TryGetProperty("leaseExpired", out var expired) || expired.ValueKind != JsonValueKind.False)
            throw new IOException("Planning owner lease is stale or unavailable. Reconcile before proceeding.");
        var owned = new OwnedDesktopConversation(workflowId,
            WorkflowV2Client.RequiredString(agent, "agentId"), WorkflowV2Client.RequiredString(agent, "conversationId"),
            agent.GetProperty("ownershipEpoch").GetInt64(), "PLANNING");
        var conversation = conversations.EnumerateArray().FirstOrDefault(c =>
            c.TryGetProperty("conversationId", out var id) && id.GetString() == owned.ConversationId);
        if (conversation.ValueKind != JsonValueKind.Object || !conversation.TryGetProperty("prompts", out var prompts) || prompts.ValueKind != JsonValueKind.Array)
            throw new IOException("Planning prompt history is unavailable; decision remains pending.");
        var continuation = await PlanningPromptAsync(command, workflowId);
        var continuationFingerprint = DesktopPromptJournal.Fingerprint(continuation);
        var previous = prompts.EnumerateArray().FirstOrDefault(p =>
            p.TryGetProperty("stage", out var stage) && stage.GetString() == "C_WORK" &&
            p.TryGetProperty("state", out var state) && state.GetString() == "RESPONSE_CAPTURED" &&
            p.TryGetProperty("responseRef", out var responseRef) && responseRef.ValueKind == JsonValueKind.String &&
            (!p.TryGetProperty("fingerprint", out var fingerprint) || fingerprint.GetString() != continuationFingerprint));
        if (previous.ValueKind != JsonValueKind.Object)
            throw new IOException("No captured planning blocker response was found.");
        var priorPromptId = WorkflowV2Client.RequiredString(previous, "promptId");
        var priorResponseRef = WorkflowV2Client.RequiredString(previous, "responseRef");
        var priorPrompt = await ReadWholeRecordAsync(workflowId, "PROMPT", priorPromptId);
        var priorResponse = await ReadWholeRecordAsync(workflowId, "RESPONSE", priorResponseRef);
        var history = await client.CommandsAsync(cancellationToken, includeAcknowledged: true);
        var original = history.GetProperty("commands").EnumerateArray().LastOrDefault(c =>
            c.TryGetProperty("workflowId", out var id) && id.GetString() == workflowId &&
            c.TryGetProperty("kind", out var kind) && kind.GetString() == "PREPARE_TASK_LIST");
        if (original.ValueKind != JsonValueKind.Object)
            throw new IOException("Original planning input is unavailable in command history.");
        var planning = PlanningInput.FromCommand(original);
        var title = RegisteredTitle(conversation);
        var checkpoint = await RunPromptAsync(command, owned, title, DesktopPromptStage.C_WORK,
            continuation, null, priorPrompt, priorResponse, createChat: false);
        await FinishPlanningAsync(command, owned, planning, priorPrompt, priorResponse, checkpoint);
    }

    private async Task FinishPlanningAsync(JsonElement command, OwnedDesktopConversation owned, PlanningInput planning,
        string previousPrompt, string previousResponse, DesktopPromptCheckpoint? existingCheckpoint)
    {
        var workflowId = owned.WorkflowId;
        var title = CommandTitle(command, owned);
        var plannerCheckpoint = existingCheckpoint ?? await RunPromptAsync(command, owned, title, DesktopPromptStage.C_WORK,
            await PlanningPromptAsync(command, workflowId), null, previousPrompt, previousResponse, createChat: false);
        if (Encoding.UTF8.GetByteCount(plannerCheckpoint.Command.Body) > 300 * 1024)
            throw new IOException("Planning prompt exceeds the server record limit.");
        var planCheckpoint = plannerCheckpoint;
        if (planCheckpoint.Phase != DesktopPromptPhase.Reported || string.IsNullOrWhiteSpace(planCheckpoint.ResponseRef))
            throw new IOException("Planning response was not durably reported; workflow remains paused.");
        var result = await protocol.SubmitPlanningPacketAsync(planCheckpoint, owned, planning,
            CurrentVersion(await StatusAsync(workflowId)), cancellationToken);
        if (WorkflowV2Client.RequiredString(result, "type") == "BLOCKER")
        {
            await report("Planning blocker was accepted. The server queued a separate user-decision command with its exact options.");
        }
        await Acknowledge(command);
        await report("Planning packet was accepted by the v2 server. Refresh the workflow for its new A0 command.");
    }

    internal async Task<string> InspectCoordinatorRecoveryAsync(string workflowId)
    {
        var commands = await client.CommandsAsync(cancellationToken);
        var matches = commands.GetProperty("commands").EnumerateArray().Where(item =>
            ReadRecoveryText(item, "workflowId") == workflowId && ReadRecoveryText(item, "kind") == "PREPARE_TASK_LIST").ToArray();
        if (matches.Length != 1) throw new IOException("A unique pending coordinator command is required.");
        var command = matches[0];
        var payload = command.GetProperty("payload");
        var owned = new OwnedDesktopConversation(workflowId, WorkflowV2Client.RequiredString(payload, "agentId"),
            WorkflowV2Client.RequiredString(payload, "conversationId"), payload.GetProperty("ownershipEpoch").GetInt64(), "PLANNING");
        var title = CommandTitle(command, owned);
        var status = await StatusAsync(workflowId);
        var conversation = status.GetProperty("ownedConversations").EnumerateArray().Single(item =>
            WorkflowV2Client.RequiredString(item, "conversationId") == owned.ConversationId);
        var prompts = conversation.GetProperty("prompts").EnumerateArray().Where(item =>
            ReadRecoveryText(item, "stage") is ("A_INITIALIZE" or "B_INSTRUCTIONS") &&
            ReadRecoveryText(item, "state") is ("SUBMITTED" or "RECONCILING")).ToArray();
        if (prompts.Length != 1) throw new IOException("Exactly one submitted or uncertain coordinator initialization or instructions prompt is required.");
        var prompt = await ReadWholeRecordAsync(workflowId, "PROMPT", WorkflowV2Client.RequiredString(prompts[0], "promptId"));
        var before = await Task.Run(DesktopChatAdapter.ReadCurrentComposer, cancellationToken);
        if (!before.Supported || before.Detail != "") throw new IOException("The current composer is not verified empty. Its draft was preserved.");
        var search = await Task.Run(() => DesktopChatAdapter.Search(title, verifyAbsence: false, requireUnique: true), cancellationToken);
        if (!search.StartsWith("Opened the exact chat title match.", StringComparison.Ordinal))
            throw new IOException("Could not reopen the unique coordinator chat: " + search);
        var idle = await DesktopChatService.Check(() =>
        {
            var snapshot = DesktopChatAdapter.Observe();
            var ready = DesktopChatService.IsCodexWorkspace(snapshot) &&
                snapshot.Conversation is { IsNew: false } chat && DesktopChatAdapter.ContainsSearchTitle(chat.Title, title) &&
                snapshot.Controls.GetValueOrDefault("Stop") == "Not detected";
            return (ready, "Waiting for the exact coordinator chat to become idle; no prompt will be resent.");
        }, TimeSpan.FromMinutes(6), TimeSpan.FromMilliseconds(1500), null, cancellationToken);
        if (idle is not { Ready: true })
            throw new IOException("The exact coordinator chat did not become verifiably idle. No recovery was performed or prompt resent.");
        var first = await Task.Run(DesktopChatAdapter.Observe, cancellationToken);
        await Task.Delay(1500, cancellationToken);
        var second = await Task.Run(DesktopChatAdapter.Observe, cancellationToken);
        var stage = WorkflowV2Client.RequiredString(prompts[0], "stage");
        var expected = stage == "A_INITIALIZE" ? IdentityPrompt(command).Expected :
            ReadinessPrompt(command).Expected;
        bool Valid(DesktopChatAdapter.DesktopSignals snapshot) => DesktopChatService.IsCodexWorkspace(snapshot) &&
            snapshot.Controls.GetValueOrDefault("Stop") == "Not detected" && snapshot.Conversation is { IsNew: false } chat &&
            DesktopChatAdapter.ContainsSearchTitle(chat.Title, title) && DesktopPromptRecovery.Same(chat.LastMessage, prompt) && DesktopPromptRecovery.Same(chat.LastResponse, expected);
        if (!Valid(first) || !Valid(second) || first.Conversation != second.Conversation)
            throw new IOException("The exact coordinator title, submitted prompt and stable expected reply could not all be verified. No recovery was performed and nothing was resent.");
        return $"Coordinator recovery inspection | Workflow {workflowId}\nChat: {title}\nStage: {stage}\nServer prompt state: {ReadRecoveryText(prompts[0], "state")}\n" +
            $"The exact last message and stable expected reply match. Server ownership and prompt state still require reconciliation. No prompt was sent.\n\n" +
            $"Last submitted message:\n{second.Conversation!.LastMessage}\n\nLast response:\n{second.Conversation.LastResponse}";
    }

    internal async Task<string> BuildCoordinatorRecoveryAsync(string workflowId)
    {
        var status = await StatusAsync(workflowId);
        var conversation = WorkflowV2Client.RequiredString(status, "coordinatorConversationId");
        var state = await client.CallAsync("chat_recovery",
            new { workflowId, conversationId = conversation }, cancellationToken);
        var sections = new List<string>
        {
            $"AgentSync coordinator recovery | Workflow {workflowId} | Conversation {conversation}",
            $"Current task: {ReadRecoveryText(state, "activeTaskId")}. Previous chat: {ReadRecoveryText(state, "providerReference")}.",
            "Continue from the saved workflow state. Treat the previous command as historical until its outcome is verified."
        };
        foreach (var record in state.GetProperty("records").EnumerateArray())
        {
            var stage = WorkflowV2Client.RequiredString(record, "stage");
            var prompt = await ReadWholeRecordAsync(workflowId, "PROMPT", WorkflowV2Client.RequiredString(record, "promptId"));
            sections.Add($"## {stage}\n{prompt}");
            if (record.TryGetProperty("responseRef", out var response) && response.ValueKind == JsonValueKind.String)
                sections.Add("Saved response:\n" + await ReadWholeRecordAsync(workflowId, "RESPONSE", response.GetString()!));
        }
        if (sections.Count == 3) throw new IOException("No submitted coordinator messages are available.");
        return string.Join("\n\n", sections);
    }

    private static string ReadRecoveryText(JsonElement record, string field) =>
        record.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "none recorded";

    private async Task<string> ReadWholeRecordAsync(string workflowId, string kind, string reference)
    {
        var builder = new StringBuilder();
        var offset = 0;
        string? fingerprint = null;
        while (true)
        {
            var page = await client.ReadRecordAsync(workflowId, kind, reference, offset, cancellationToken);
            var content = WorkflowV2Client.RequiredString(page, "content");
            fingerprint ??= WorkflowV2Client.RequiredString(page, "fingerprint");
            if (!string.Equals(fingerprint, WorkflowV2Client.RequiredString(page, "fingerprint"), StringComparison.Ordinal))
                throw new IOException("Record changed while paginating; reconcile before continuing.");
            builder.Append(content);
            if (!page.TryGetProperty("nextOffset", out var next) || next.ValueKind == JsonValueKind.Null) break;
            if (!next.TryGetInt32(out var nextOffset) || nextOffset <= offset || nextOffset > 300000)
                throw new IOException("Invalid record pagination response.");
            offset = nextOffset;
        }
        if (DesktopPromptJournal.ServerRecordFingerprint(builder.ToString()) != fingerprint)
            throw new IOException("Downloaded record fingerprint mismatch.");
        return builder.ToString();
    }

    private async Task<DesktopPromptCheckpoint> RunPromptAsync(JsonElement command, OwnedDesktopConversation owned,
        string title, DesktopPromptStage stage, string body, string? expected, string? previousPrompt,
        string? previousResponse, bool createChat, string? taskId = null, string? roundId = null,
        string? executionId = null, string? blockerMessageId = null)
    {
        var result = await RunPromptWithOwnershipAsync(command, owned, title, stage, body, expected,
            previousPrompt, previousResponse, createChat, taskId, roundId, executionId, blockerMessageId);
        return result.Checkpoint;
    }

    private async Task<(DesktopPromptCheckpoint Checkpoint, OwnedDesktopConversation Owned)> RunPromptWithOwnershipAsync(JsonElement command, OwnedDesktopConversation owned,
        string title, DesktopPromptStage stage, string body, string? expected, string? previousPrompt,
        string? previousResponse, bool createChat, string? taskId = null, string? roundId = null,
        string? executionId = null, string? blockerMessageId = null)
    {
        var startingStatus = await StatusAsync(owned.WorkflowId);
        var ownedState = startingStatus.GetProperty("ownedConversations").EnumerateArray().Single(item =>
            WorkflowV2Client.RequiredString(item, "conversationId") == owned.ConversationId);
        var existingPrompt = stage is DesktopPromptStage.A_INITIALIZE or DesktopPromptStage.B_INSTRUCTIONS or DesktopPromptStage.C_WORK
            ? ownedState.GetProperty("prompts").EnumerateArray().FirstOrDefault(item =>
                ReadRecoveryText(item, "stage") == stage.ToString() &&
                (stage != DesktopPromptStage.C_WORK ||
                    ReadRecoveryText(item, "fingerprint") == DesktopPromptJournal.Fingerprint(body)))
            : default;
        DesktopRecordReceipt prompt;
        if (existingPrompt.ValueKind == JsonValueKind.Object)
        {
            if (ReadRecoveryText(existingPrompt, "fingerprint") != DesktopPromptJournal.Fingerprint(body))
                throw new IOException("Server has a different prompt recorded for this stage; preserve it for reconciliation.");
            prompt = new(WorkflowV2Client.RequiredString(existingPrompt, "promptId"),
                DesktopPromptJournal.Fingerprint(body), CurrentVersion(startingStatus));
        }
        else
            prompt = await protocol.RecordPromptAsync(WorkflowV2Client.RequiredString(command, "commandId") + ":" + stage, owned, stage, body,
                taskId, CurrentVersion(startingStatus), cancellationToken, roundId, executionId, blockerMessageId);
        var desktopCommand = new DesktopPromptCommand(WorkflowV2Client.RequiredString(command, "commandId"),
            client.ClientId!, owned.WorkflowId, owned.AgentId, owned.Slot, owned.ConversationId,
            owned.OwnershipEpoch, prompt.Version, prompt.Reference, stage, title, body,
            DesktopPromptJournal.Fingerprint(body), previousPrompt, previousResponse, expected, taskId, roundId, executionId,
            blockerMessageId);
        var journal = Journal(owned);
        var checkpoint = journal.Open(desktopCommand);

        var serverPromptState = await PromptStateAsync(owned.WorkflowId, prompt.Reference);
        if (serverPromptState == "RESPONSE_CAPTURED" && checkpoint.Phase == DesktopPromptPhase.Prepared &&
            owned.Slot == "PLANNING" && stage is (DesktopPromptStage.A_INITIALIZE or DesktopPromptStage.B_INSTRUCTIONS) &&
            existingPrompt.ValueKind == JsonValueKind.Object &&
            !string.IsNullOrWhiteSpace(ReadRecoveryText(existingPrompt, "responseRef")))
        {
            var responseRef = ReadRecoveryText(existingPrompt, "responseRef")!;
            var response = await ReadWholeRecordAsync(owned.WorkflowId, "RESPONSE", responseRef);
            checkpoint = journal.AdoptServerCapturedResponse(checkpoint, response, responseRef);
            createChat = false;
            await report("Resuming from the response already captured by the server; no chat is created or prompt sent again.");
        }
        if (checkpoint.Phase == DesktopPromptPhase.Reported && owned.Slot == "PLANNING" &&
            stage == DesktopPromptStage.A_INITIALIZE)
        {
            var retryObservation = await Task.Run(() => ObserveOwned(owned, checkpoint), cancellationToken);
            var replyMatched = DesktopPromptRecovery.Same(checkpoint.Response, checkpoint.Command.ExpectedAcknowledgment);
            if (!replyMatched || !retryObservation.ExactUniqueTitle)
            {
                var retryReceipt = await protocol.RetryInitializationAsync(checkpoint, owned, retryObservation, cancellationToken);
                var retryVersion = CurrentVersion(await StatusAsync(owned.WorkflowId));
                checkpoint = Journal(owned).AuthorizeInitializationRetry(checkpoint, retryReceipt, retryVersion);
                await report($"The captured reply or visible title did not match. The server authorized rename retry {retryReceipt.GetProperty("attempt").GetInt32()} with the same prompt.");
                return await RunPromptWithOwnershipAsync(command, owned, title, stage, body, expected,
                    body, checkpoint.Command.PreviousResponse, createChat: false, taskId: taskId,
                    roundId: roundId, executionId: executionId, blockerMessageId: blockerMessageId);
            }
        }
        if (serverPromptState == "RESPONSE_CAPTURED" && checkpoint.Phase == DesktopPromptPhase.Prepared &&
            owned.Slot == "PLANNING" && stage == DesktopPromptStage.C_WORK &&
            existingPrompt.ValueKind == JsonValueKind.Object &&
            !string.IsNullOrWhiteSpace(ReadRecoveryText(existingPrompt, "responseRef")))
        {
            var responseRef = ReadRecoveryText(existingPrompt, "responseRef")!;
            var response = await ReadWholeRecordAsync(owned.WorkflowId, "RESPONSE", responseRef);
            checkpoint = journal.AdoptServerCapturedResponse(checkpoint, response, responseRef);
            createChat = false;
            await report("Resuming from the Planning response already captured by the server; no chat is opened and no prompt is sent again.");
        }
        if (serverPromptState == "SUBMITTED" && checkpoint.Phase == DesktopPromptPhase.Prepared &&
            owned.Slot == "PLANNING" && stage is DesktopPromptStage.A_INITIALIZE or DesktopPromptStage.B_INSTRUCTIONS)
        {
            // A restarted executor can lose its in-memory checkpoint after the server
            // already confirmed submission. Adopt only that server-owned barrier; this
            // path can inspect/capture the response but can never create or send again.
            checkpoint = journal.AdoptServerConfirmedSubmission(checkpoint);
            createChat = false;
            await report("The server confirms this prompt was already submitted. Finding the existing chat and resuming response capture without resending.");
        }
        var recoveringPlanningIdentity = serverPromptState == "RECONCILING" &&
            owned.Slot == "PLANNING" && stage == DesktopPromptStage.A_INITIALIZE;
        if (recoveringPlanningIdentity)
        {
            createChat = false;
            if (checkpoint.Phase == DesktopPromptPhase.Prepared)
                checkpoint = journal.AdoptServerConfirmedSubmission(checkpoint);
        }
        if (!createChat && checkpoint.Phase == DesktopPromptPhase.Prepared)
        {
            var action = await protocol.AuthorizeChatActionAsync(checkpoint, owned, new { }, cancellationToken);
            if (action != "FIND_CHAT" &&
                !(action == "RECONCILE_SUBMISSION" && serverPromptState == "SUBMISSION_PENDING"))
                throw new IOException("Server did not authorize finding or reconciling the registered conversation.");
        }
        if (serverPromptState == "RECONCILING")
        {
            if (createChat || checkpoint.Phase is not (DesktopPromptPhase.SendIntended or DesktopPromptPhase.Submitted))
                throw new IOException("Uncertain submission does not match a durable existing-chat send intent. No resend is allowed.");
            var recovered = await WaitForExistingTurnAsync(checkpoint, owned);
            if (recovered is null)
                throw new IOException("The exact submitted prompt and stable response could not be confirmed. Submission remains uncertain.");
            if (recoveringPlanningIdentity)
            {
                var action = await protocol.AuthorizeChatActionAsync(checkpoint, owned, new
                {
                    identityMatched = true, idle = true, composerEmpty = true, responseStable = true,
                    lastPromptFingerprint = checkpoint.Command.Fingerprint,
                    responseFingerprint = DesktopPromptJournal.Fingerprint(recovered.LastResponse!)
                }, cancellationToken);
                if (action != "CAPTURE_RESPONSE")
                    throw new IOException("The server did not authorize recovery from the observed Planning turn.");
            }
            var evidence = await protocol.RecordEvidenceAsync(prompt.Reference + ":submission-reconciliation", owned.WorkflowId,
                $"Observed the exact registered chat idle twice with an empty composer, the intended prompt fingerprint {checkpoint.Command.Fingerprint}, and the same new response. No prompt was sent during reconciliation.",
                CurrentVersion(await StatusAsync(owned.WorkflowId)), cancellationToken);
            var receipt = await protocol.MessageAsync(prompt.Reference + ":submission-reconciliation", owned.WorkflowId, "RECOVERY_REPORT",
                new { scope = "PROMPT", action = "SUBMISSION_CONFIRMED", outcome = "RECONCILED", evidenceRefs = new[] { evidence.Reference }, retryAllowed = false },
                owned.Correlation(prompt.Reference, taskId, roundId, executionId, blockerMessageId),
                CurrentVersion(await StatusAsync(owned.WorkflowId)), cancellationToken);
            if (WorkflowV2Client.RequiredString(receipt, "promptState") != "SUBMITTED" ||
                !receipt.TryGetProperty("retryAllowed", out var retryAllowed) || retryAllowed.ValueKind != JsonValueKind.False)
                throw new IOException("Server did not confirm the no-resend reconciliation.");
            if (checkpoint.Phase == DesktopPromptPhase.SendIntended)
                checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.Submitted);
        }

        if (checkpoint.Phase == DesktopPromptPhase.Prepared && createChat)
        {
            var action = await protocol.AuthorizeChatActionAsync(checkpoint, owned, new { }, cancellationToken);
            if (action == "FIND_CHAT")
            {
                // A replayed one-use CREATE_CHAT authorization becomes FIND_CHAT on the server.
                // Reconcile the existing view instead of opening another conversation.
                checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.CreationIntended);
                await report("Finding the conversation from the prior server-authorized create; no second chat will be opened.");
            }
            else if (action == "CREATE_CHAT")
            {
                if (owned.Slot == "PLANNING")
                {
                    var before = await Task.Run(DesktopChatAdapter.Observe, cancellationToken);
                    if (!DesktopChatService.IsCodexWorkspace(before))
                    {
                        var draft = await Task.Run(DesktopChatAdapter.ReadCurrentComposer, cancellationToken);
                        if (!draft.Supported || draft.Detail != "")
                            throw new IOException("Cannot switch to Codex: the current composer is unavailable or contains a draft. Inspect it before retrying.");
                        var switched = await Task.Run(() => DesktopChatAdapter.SwitchWorkspace("Codex"), cancellationToken);
                        if (!DesktopChatService.IsCodexWorkspace(await Task.Run(DesktopChatAdapter.Observe, cancellationToken)))
                            throw new IOException("Codex workspace could not be verified before creating the coordinator chat: " + switched);
                    }
                }
                checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.CreationIntended);
                await report("Opening a fresh ChatGPT conversation for the server-owned identity.");
                var result = await Task.Run(() => owned.Slot == "PLANNING"
                    ? DesktopChatAdapter.OpenNewChat(requireCodexWorkspace: true)
                    : DesktopChatAdapter.OpenNewChat(), cancellationToken);
                if (!result.StartsWith("New Chat requested", StringComparison.Ordinal))
                    throw new IOException("New chat creation could not be verified: " + result);
            }
            else throw new IOException("Server did not authorize the next initialization chat action.");
        }
        if (checkpoint.Phase == DesktopPromptPhase.CreationIntended && createChat)
        {
            var check = await DesktopChatService.Check(() => DesktopChatService.CheckNewView(requireKnownWorkspace: owned.Slot != "PLANNING"),
                TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(500), null, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (check is not { Ready: true })
                throw new IOException("The server command is waiting for a verified fresh empty Codex chat. Preserve any existing draft; do not send the prompt manually. " + check?.Result);
            checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.DraftIntended);
        }
        else if (checkpoint.Phase == DesktopPromptPhase.Prepared)
            checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.DraftIntended);

        if (checkpoint.Phase == DesktopPromptPhase.Reported)
        {
            RequireExpectedAcknowledgment(checkpoint.Command.ExpectedAcknowledgment, checkpoint.Response);
            return (checkpoint, owned);
        }
        if (checkpoint.Phase is DesktopPromptPhase.CreationIntended)
            throw new IOException("Chat creation was interrupted. Inspect the active ChatGPT window and reconcile; the runner will not create another chat.");

        if (checkpoint.Phase == DesktopPromptPhase.DraftIntended)
        {
            if (createChat && owned.Slot == "PLANNING" &&
                !DesktopChatService.IsCodexWorkspace(await Task.Run(DesktopChatAdapter.Observe, cancellationToken)))
                throw new IOException("Codex workspace is no longer verified. The coordinator prompt was not sent.");
            ProductionChatObservation target;
            if (createChat)
                target = await Task.Run(() => ProductionConversation.ObserveNewDraft(owned.Slot != "PLANNING"), cancellationToken);
            else
            {
                target = await Task.Run(() => ObserveOwned(owned, checkpoint), cancellationToken);
                if (!target.Readable || target.Draft is null)
                    throw new IOException("ChatGPT observation is ambiguous; reconcile before changing the composer.");
                var retryingPlanningRename = owned.Slot == "PLANNING" && stage == DesktopPromptStage.A_INITIALIZE &&
                    checkpoint.Command.PreviousPrompt == body && checkpoint.Command.PreviousResponse is not null;
                if (!target.ExactUniqueTitle && !retryingPlanningRename)
                {
                    if (target.Draft.Length != 0)
                        throw new IOException("Another chat contains a draft. It was preserved; clear it deliberately before continuing.");
                    target = await ObserveExactAsync(checkpoint, initial: false);
                }
            }
            var currentSignals = await Task.Run(DesktopChatAdapter.Observe, cancellationToken);
            var chatObservation = new Dictionary<string, object>
            {
                ["chatPresent"] = currentSignals.Conversation is not null || target.Readable || target.NewEmptyChat,
                ["identityMatched"] = target.ExactUniqueTitle,
                ["freshChat"] = target.NewEmptyChat,
                ["idle"] = target.Idle && !target.Generating,
                ["composerEmpty"] = target.Draft == ""
            };
            if (owned.Slot == "PLANNING" && stage == DesktopPromptStage.A_INITIALIZE &&
                checkpoint.Command.PreviousPrompt == body && checkpoint.Command.PreviousResponse is not null)
            {
                if (DesktopPromptRecovery.SameVisiblePrompt(target.LastPrompt, body))
                    chatObservation["lastPromptFingerprint"] = checkpoint.Command.Fingerprint;
                if (!string.IsNullOrWhiteSpace(target.LastResponse))
                    chatObservation["responseFingerprint"] = DesktopPromptJournal.Fingerprint(target.LastResponse);
            }
            if (!string.IsNullOrEmpty(target.Draft)) chatObservation["draftFingerprint"] = DesktopPromptJournal.Fingerprint(target.Draft);
            var submittedTurnStable = false;
            var recoveringCoordinatorReview = stage == DesktopPromptStage.C_WORK &&
                owned.Slot == "PLANNING" && ReadRecoveryText(command, "kind") == "COORDINATOR_A0_REPORT";
            if (serverPromptState == "SUBMISSION_PENDING" &&
                (stage == DesktopPromptStage.B_INSTRUCTIONS || recoveringCoordinatorReview) &&
                target.ExactUniqueTitle && target.Idle && !target.Generating && target.Draft == "")
            {
                await Task.Delay(500, cancellationToken);
                var stableTurn = await Task.Run(() => ObserveOwned(owned, checkpoint), cancellationToken);
                if (MatchesRecoveredTurn(checkpoint.Command, target, stableTurn))
                {
                    // A prior Desktop process may have submitted this exact server
                    // prompt before its local journal reached SendIntended. Report the
                    // visible, stable completed turn so the server can capture it; do
                    // not prepare or send another copy.
                    chatObservation["lastPromptFingerprint"] = checkpoint.Command.Fingerprint;
                    chatObservation["responseFingerprint"] = DesktopPromptJournal.Fingerprint(stableTurn.LastResponse!);
                    chatObservation["responseStable"] = true;
                    submittedTurnStable = true;
                }
                else if (stage == DesktopPromptStage.B_INSTRUCTIONS && stableTurn.Readable && stableTurn.ExactUniqueTitle && stableTurn.Idle && !stableTurn.Generating &&
                    stableTurn.Draft == "" && DesktopPromptRecovery.SameVisiblePrompt(stableTurn.LastPrompt, previousPrompt) &&
                    DesktopPromptRecovery.Same(stableTurn.LastResponse, previousResponse))
                {
                    chatObservation["lastPromptFingerprint"] = DesktopPromptJournal.Fingerprint(previousPrompt!);
                    chatObservation["responseFingerprint"] = DesktopPromptJournal.Fingerprint(stableTurn.LastResponse!);
                    chatObservation["responseStable"] = true;
                }
            }
            var serverAction = await protocol.AuthorizeChatActionAsync(checkpoint, owned, chatObservation, cancellationToken);
            if (serverAction == "FIND_CHAT")
            {
                if (!target.Idle || target.Generating || target.Draft is not "")
                    throw new IOException("Server directed exact-chat recovery, but the active chat is busy or has a draft. Keep it intact and retry when it is idle.");
                var searchResult = await Task.Run(() => DesktopChatAdapter.Search(title, verifyAbsence: false, requireUnique: true), cancellationToken);
                if (!searchResult.StartsWith("Opened the exact chat title match.", StringComparison.Ordinal))
                    throw new IOException("Server directed exact-chat recovery, but the title could not be verified in ChatGPT search. " + searchResult);
                target = await Task.Run(() => ObserveOwned(owned, checkpoint), cancellationToken);
                if (!target.Readable || !target.ExactUniqueTitle || !target.Idle || target.Generating || target.Draft is null)
                    throw new IOException("The server-selected chat was found, but its identity or composer is not ready.");
                var foundObservation = new Dictionary<string, object>
                {
                    ["chatPresent"] = true, ["identityMatched"] = true, ["idle"] = true,
                    ["composerEmpty"] = target.Draft == ""
                };
                if (!string.IsNullOrEmpty(target.Draft)) foundObservation["draftFingerprint"] = DesktopPromptJournal.Fingerprint(target.Draft);
                serverAction = await protocol.AuthorizeChatActionAsync(checkpoint, owned, foundObservation, cancellationToken);
            }
            if (serverAction == "CAPTURE_RESPONSE")
            {
                if (!submittedTurnStable || checkpoint.Phase != DesktopPromptPhase.DraftIntended)
                    throw new IOException("The server authorized response capture without a locally verified stable submitted turn.");
                // The exact prompt and its response are already visible in the owned
                // chat. Record the observed submission in the local journal and server
                // before entering the ordinary stable-response capture path.
                checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.SendIntended);
                checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.Submitted);
                await protocol.RecordSubmissionAsync(checkpoint, owned, "CONFIRMED",
                    CurrentVersion(await StatusAsync(owned.WorkflowId)), cancellationToken);
            }
            else
            {
                if (serverAction == "PREPARE_DRAFT")
                {
                    var entered = await Task.Run(() => DesktopChatAdapter.EditDraft(body, clear: false), cancellationToken);
                    if (!await Task.Run(() => ReadExactDraft(body), cancellationToken))
                        throw new IOException($"Prompt draft did not pass exact readback. {entered.Detail} It was not sent.");
                }
                else if (serverAction != "SUBMIT_PROMPT")
                    throw new IOException("The owned ChatGPT conversation is not uniquely verified and ready. Draft was preserved; reconcile in the UI.");
                if (createChat && owned.Slot == "PLANNING" &&
                    !DesktopChatService.IsCodexWorkspace(await Task.Run(DesktopChatAdapter.Observe, cancellationToken)))
                    throw new IOException("Codex workspace changed before Send. The coordinator draft was preserved.");
                var submitAction = await protocol.AuthorizeChatActionAsync(checkpoint, owned, new
                {
                    chatPresent = true, identityMatched = target.ExactUniqueTitle, freshChat = target.NewEmptyChat,
                    idle = target.Idle && !target.Generating,
                    draftFingerprint = DesktopPromptJournal.Fingerprint(body)
                }, cancellationToken);
                if (submitAction != "SUBMIT_PROMPT") throw new IOException("Server did not authorize submission of the exact prompt.");
                checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.SendIntended);
                await protocol.RecordSubmissionAsync(checkpoint, owned, "INTENDED",
                    CurrentVersion(await StatusAsync(owned.WorkflowId)), cancellationToken);
                var sent = await Task.Run(() => DesktopChatAdapter.SendDraft(body), cancellationToken);
                var submission = sent.Supported ? await DesktopChatService.Check(
                    () => (ReadSubmission(body), "Waiting for ChatGPT to show the exact submitted turn and an empty composer."),
                    TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(500), null, cancellationToken) : null;
                cancellationToken.ThrowIfCancellationRequested();
                var recovered = submission is { Ready: true } ||
                    (!createChat && await WaitForExistingTurnAsync(checkpoint, owned) is not null);
                if (!recovered)
                {
                    await protocol.RecordSubmissionAsync(checkpoint, owned, "UNCERTAIN",
                        CurrentVersion(await StatusAsync(owned.WorkflowId)), cancellationToken);
                    throw new IOException("ChatGPT did not expose the exact sent turn. Submission remains uncertain; do not resend.");
                }
                checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.Submitted);
                await protocol.RecordSubmissionAsync(checkpoint, owned, "CONFIRMED",
                    CurrentVersion(await StatusAsync(owned.WorkflowId)), cancellationToken);
            }
        }
        else if (checkpoint.Phase == DesktopPromptPhase.SendIntended)
        {
            var observed = await ObserveExactAsync(checkpoint, createChat);
            var confirmed = observed.Idle && !observed.Generating && observed.Draft == "" &&
                DesktopPromptRecovery.SameVisiblePrompt(observed.LastPrompt, body);
            if (!confirmed && !createChat)
                confirmed = await WaitForExistingTurnAsync(checkpoint, owned) is not null;
            if (!confirmed)
                throw new IOException("Send intent is unresolved. Inspect the exact chat; no automatic retry is allowed.");
            var state = await PromptStateAsync(owned.WorkflowId, prompt.Reference);
            checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.Submitted);
            if (state == "SUBMISSION_PENDING")
                await protocol.RecordSubmissionAsync(checkpoint, owned, "CONFIRMED",
                    CurrentVersion(await StatusAsync(owned.WorkflowId)), cancellationToken);
            else if (state is not ("SUBMITTED" or "RESPONSE_CAPTURED"))
                throw new IOException("Server prompt state does not permit recovery. Preserve uncertainty and contact the operator.");
        }
        var initialCoordinatorPrompt = owned.Slot == "PLANNING" && stage == DesktopPromptStage.A_INITIALIZE;
        if (checkpoint.Phase is DesktopPromptPhase.SendIntended or DesktopPromptPhase.Submitted)
        {
            var captured = await CaptureStableResponseAsync(checkpoint, owned, initialCoordinatorPrompt);
            checkpoint = captured.Checkpoint;
            owned = captured.Owned;
        }
        if (checkpoint.Phase != DesktopPromptPhase.ResponseCaptured)
            throw new IOException("Prompt is not durably captured; no next stage will run.");
        var planningRename = owned.Slot == "PLANNING" && stage == DesktopPromptStage.A_INITIALIZE;
        if (!planningRename) RequireExpectedAcknowledgment(checkpoint.Command.ExpectedAcknowledgment, checkpoint.Response);
        if (planningRename)
        {
            var retryObservation = await Task.Run(() => ObserveOwned(owned, checkpoint), cancellationToken);
            var expectedReplyMatched = DesktopPromptRecovery.Same(checkpoint.Response, checkpoint.Command.ExpectedAcknowledgment);
            if (!expectedReplyMatched || !retryObservation.ExactUniqueTitle)
            {
                await protocol.PersistCapturedResponseAsync(checkpoint, owned,
                    CurrentVersion(await StatusAsync(owned.WorkflowId)), cancellationToken);
                var retryReceipt = await protocol.RetryInitializationAsync(checkpoint, owned, retryObservation, cancellationToken);
                var retryVersion = CurrentVersion(await StatusAsync(owned.WorkflowId));
                checkpoint = journal.AuthorizeInitializationRetry(checkpoint, retryReceipt, retryVersion);
                await report($"The reply or visible title did not match. The server authorized rename retry {retryReceipt.GetProperty("attempt").GetInt32()} with the same prompt.");
                return await RunPromptWithOwnershipAsync(command, owned, title, stage, body, expected,
                    body, checkpoint.Command.PreviousResponse, createChat: false, taskId: taskId,
                    roundId: roundId, executionId: executionId, blockerMessageId: blockerMessageId);
            }
        }
        // CaptureStableResponseAsync has already selected and verified this chat.
        // If a prior attempt registered it, continue from the server receipt without
        // navigating back through Search. Otherwise do a read-only check of the
        // currently selected chat, register it once, and send the captured response.
        var chatState = await client.ChatStateAsync(owned.WorkflowId, owned.ConversationId, cancellationToken);
        var registeredReference = chatState.TryGetProperty("providerReference", out var providerReference) &&
            providerReference.ValueKind == JsonValueKind.String ? providerReference.GetString() : null;
        var expectedReference = "desktop-title:" + checkpoint.Command.ExactTitle;
        if (registeredReference is not null && registeredReference != expectedReference)
            throw new IOException("Server-registered Planning chat title differs from the captured command.");
        if (registeredReference is null)
        {
            var observation = await ObserveExactAsync(checkpoint, initialCoordinatorPrompt, reopen: false);
            await protocol.RegisterVerifiedConversationAsync(checkpoint, owned, observation,
                CurrentVersion(await StatusAsync(owned.WorkflowId)), cancellationToken);
        }
        var saved = await protocol.PersistCapturedResponseAsync(checkpoint, owned,
            CurrentVersion(await StatusAsync(owned.WorkflowId)), cancellationToken);
        return (journal.Transition(checkpoint, DesktopPromptPhase.Reported,
            responseRef: WorkflowV2Client.RequiredString(saved, "responseRef")), owned);
    }

    private async Task<(DesktopPromptCheckpoint Checkpoint, OwnedDesktopConversation Owned)> CaptureStableResponseAsync(DesktopPromptCheckpoint checkpoint,
        OwnedDesktopConversation owned, bool initial)
    {
        ProductionChatObservation? previous = null;
        var exactTitleSearchAttempted = false;
        var waitAuthorized = false;
        var leaseNeedsReconciliation = false;
        if (owned.Slot == "PLANNING" && checkpoint.Command.Stage == DesktopPromptStage.A_INITIALIZE &&
            checkpoint.Phase == DesktopPromptPhase.Submitted)
        {
            var state = await StatusAsync(owned.WorkflowId);
            var conversation = state.GetProperty("ownedConversations").EnumerateArray().Single(item =>
                WorkflowV2Client.RequiredString(item, "conversationId") == owned.ConversationId);
            leaseNeedsReconciliation = conversation.TryGetProperty("leaseExpired", out var expired) && expired.ValueKind == JsonValueKind.True;
        }
        var nextRenewal = DateTimeOffset.UtcNow.AddSeconds(20);
        for (var attempt = 0; attempt < 240; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!leaseNeedsReconciliation && owned.Slot == "PLANNING" && DateTimeOffset.UtcNow >= nextRenewal)
            {
                var state = await StatusAsync(owned.WorkflowId);
                await client.CallAsync("lease", new
                {
                    workflowId = owned.WorkflowId, agentId = owned.AgentId, conversationId = owned.ConversationId,
                    ownershipEpoch = owned.OwnershipEpoch, action = "RENEW",
                    expectedVersion = CurrentVersion(state), idempotencyKey = Guid.NewGuid().ToString("N")
                }, cancellationToken);
                nextRenewal = DateTimeOffset.UtcNow.AddSeconds(20);
            }
            var current = await Task.Run(() => ObserveOwned(owned, checkpoint), cancellationToken);
            if (!current.Readable || current.Draft is null)
            {
                previous = null;
                await report("Waiting for a readable ChatGPT conversation and composer; no prompt will be resent.");
                await Task.Delay(1500, cancellationToken);
                continue;
            }
            var planningRename = owned.Slot == "PLANNING" && checkpoint.Command.Stage == DesktopPromptStage.A_INITIALIZE;
            var retryableRenameTurn = planningRename && current.Idle && !current.Generating && current.Draft == "" &&
                DesktopPromptRecovery.SameVisiblePrompt(current.LastPrompt, checkpoint.Command.Body) &&
                !string.IsNullOrWhiteSpace(current.LastResponse);
            if (!current.ExactUniqueTitle && retryableRenameTurn)
            {
                await report("The submitted rename prompt has a stable reply, but the visible title is still incorrect. Checking the reply so the server can authorize a retry.");
            }
            else if (!current.ExactUniqueTitle)
            {
                if (initial && current.Idle && !current.Generating && current.Draft == "")
                {
                    // The owned chat may no longer be the foreground Codex conversation.
                    // Search by its exact server-issued title at most once per run. If
                    // accessibility cannot verify the result, leave the search UI alone
                    // and wait for the operator to select the chat; repeated searches
                    // can keep reopening the command menu and obscure the conversation.
                    if (exactTitleSearchAttempted)
                    {
                        await report($"The response is preserved. Exact-title search was already attempted; waiting for the Planning chat to become readable: {checkpoint.Command.ExactTitle}; no prompt will be resent.");
                        await Task.Delay(1500, cancellationToken);
                        continue;
                    }
                    exactTitleSearchAttempted = true;
                    current = await ObserveExactAsync(checkpoint, initial, reopen: true);
                    if (!current.Readable || !current.ExactUniqueTitle)
                    {
                        await report($"The response is preserved. Search did not verify the exact server-named conversation: {checkpoint.Command.ExactTitle}; waiting without reopening Search and without resending the prompt.");
                        await Task.Delay(1500, cancellationToken);
                        continue;
                    }
                }
                else if (initial)
                {
                    await report("The response is preserved. The active chat is busy or has a draft, so Desktop will not navigate away; no prompt will be resent.");
                    await Task.Delay(1500, cancellationToken);
                    continue;
                }
                else throw new IOException("Owned title changed or is ambiguous; reconcile without resending.");
            }
            else
            {
                // The foreground conversation already has the exact server-issued title.
                // Verify its current prompt and response without navigating through Search.
                current = await ObserveExactAsync(checkpoint, initial, reopen: false);
            }
            // Search and accessibility may briefly be unavailable while a chat is rendering
            // or another window has focus. Keep the submitted prompt intact and renew the
            // lease while waiting; an unreadable observation is never proof of delivery.
            if (!current.Readable)
            {
                previous = null;
                await report("Waiting to verify the exact coordinator chat and response; no prompt will be resent.");
                await Task.Delay(1500, cancellationToken);
                continue;
            }
            if (!waitAuthorized && !leaseNeedsReconciliation)
            {
                var waitObservation = new Dictionary<string, object> { ["identityMatched"] = current.ExactUniqueTitle };
                if (DesktopPromptRecovery.SameVisiblePrompt(current.LastPrompt, checkpoint.Command.Body))
                    waitObservation["lastPromptFingerprint"] = checkpoint.Command.Fingerprint;
                var waitAction = await protocol.AuthorizeChatActionAsync(checkpoint, owned, waitObservation, cancellationToken);
                if (waitAction is not ("WAIT_RESPONSE" or "CAPTURE_RESPONSE"))
                    throw new IOException("Server requested submission reconciliation before response monitoring.");
                waitAuthorized = true;
            }
            if (current.Generating)
            {
                previous = null;
                await report("ChatGPT is generating; waiting without resending.");
                await Task.Delay(1500, cancellationToken);
                continue;
            }
            var decision = Decide(checkpoint, current, previous);
            if (decision == ProductionRunnerDecision.CaptureResponse)
            {
                if (leaseNeedsReconciliation)
                {
                    if (checkpoint.Phase != DesktopPromptPhase.Submitted || owned.Slot != "PLANNING" ||
                        checkpoint.Command.Stage != DesktopPromptStage.A_INITIALIZE || previous is null ||
                        !MatchesRecoveredTurn(checkpoint.Command, previous, current))
                        throw new IOException("Expired lease can only be reconciled from two matching observations of the already-submitted Planning initialization. No prompt was resent.");
                    var evidence = await protocol.RecordEvidenceAsync(checkpoint.Command.PromptId + ":expired-lease-observation",
                        owned.WorkflowId,
                        $"Desktop observed the exact registered title '{checkpoint.Command.ExactTitle}', the recorded prompt fingerprint {checkpoint.Command.Fingerprint}, an empty composer, and the same idle response twice. This evidence authorizes capture only; no chat was created and no prompt was sent.",
                        CurrentVersion(await StatusAsync(owned.WorkflowId)), cancellationToken);
                    var lease = await protocol.LeaseAsync(checkpoint.Command.PromptId + ":expired-lease-reconcile",
                        owned, "RECONCILE", evidence.Reference, CurrentVersion(await StatusAsync(owned.WorkflowId)), cancellationToken);
                    checkpoint = Journal(owned).RebindSubmittedInitialization(checkpoint, lease);
                    owned = owned with { OwnershipEpoch = lease.GetProperty("ownershipEpoch").GetInt64() };
                    leaseNeedsReconciliation = false;
                    await report("The expired Planning lease was reconciled from two matching observations. The submitted prompt remains unchanged and will not be resent.");
                }
                if (!planningRename && DesktopPromptRecovery.RequiresExpectedAcknowledgment(checkpoint.Command))
                    RequireExpectedAcknowledgment(checkpoint.Command.ExpectedAcknowledgment, current.LastResponse);
                var captureAction = await protocol.AuthorizeChatActionAsync(checkpoint, owned, new
                {
                    identityMatched = current.ExactUniqueTitle, idle = current.Idle && !current.Generating,
                    responseStable = true,
                    lastPromptFingerprint = DesktopPromptRecovery.SameVisiblePrompt(current.LastPrompt, checkpoint.Command.Body)
                        ? checkpoint.Command.Fingerprint
                        : DesktopPromptJournal.Fingerprint(current.LastPrompt ?? ""),
                    responseFingerprint = DesktopPromptJournal.Fingerprint(current.LastResponse ?? "")
                }, cancellationToken);
                if (captureAction != "CAPTURE_RESPONSE") throw new IOException("Server did not authorize capture of the stable response.");
                return (Journal(owned).Transition(checkpoint, DesktopPromptPhase.ResponseCaptured, current.LastResponse), owned);
            }
            if (decision == ProductionRunnerDecision.Reconcile)
                throw new IOException("Current conversation differs from the durable prompt intent. Reconcile; no resend is allowed.");
            if (current.LastResponse is not null && !DesktopPromptRecovery.Same(current.LastResponse, checkpoint.Command.PreviousResponse)) previous = current;
            await report("Waiting for an idle, stable response from the exact owned conversation.");
            await Task.Delay(1500, cancellationToken);
        }
        throw new TimeoutException("Response did not become stable within six minutes. Prompt remains submitted; inspect before resuming.");
    }

    internal static void RequireExpectedAcknowledgment(string? expected, string? response)
    {
        if (expected is not null && !DesktopPromptRecovery.Same(response, expected))
            throw new IOException("Response did not exactly match the server's expected acknowledgment; workflow paused.");
    }

    private async Task<ProductionChatObservation> ObserveExactAsync(DesktopPromptCheckpoint checkpoint, bool initial, bool reopen = true)
    {
        // ObserveVerified refuses to search when the current composer contains a draft and
        // verifies the exact unique title plus prompt after navigating to a match.
        return await Task.Run(() => ProductionConversation.ObserveVerified(checkpoint.Command, reopen), cancellationToken);
    }

    private static ProductionChatObservation ObserveOwned(OwnedDesktopConversation owned, DesktopPromptCheckpoint checkpoint)
    {
        var snapshot = DesktopChatAdapter.Observe();
        var chat = snapshot.Conversation;
        var composer = DesktopChatAdapter.ReadCurrentComposer();
        var exact = chat is not null && DesktopChatAdapter.ContainsSearchTitle(chat.Title, checkpoint.Command.ExactTitle) && !chat.IsNew;
        var common = DesktopChatObservation.FromSignals(snapshot, composer, checkpoint.Command.Body);
        var idle = common.activity == "IDLE";
        return new(DesktopChatService.IsUsableWindow(snapshot, owned.Slot != "PLANNING") && chat is not null && composer.Supported,
            exact, chat is { IsNew: true, HasTurnMarkers: false, LastMessage: null, LastResponse: null },
            common.activity == "WORKING", idle, composer.Supported ? composer.Detail : null, chat?.LastMessage, chat?.LastResponse);
    }

    private async Task<ProductionChatObservation?> WaitForExistingTurnAsync(DesktopPromptCheckpoint checkpoint, OwnedDesktopConversation owned)
    {
        ProductionChatObservation? prior = null;
        var searchAttempted = false;
        var nextRenewal = DateTimeOffset.UtcNow.AddSeconds(20);
        for (var attempt = 0; attempt < 240; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTimeOffset.UtcNow >= nextRenewal)
            {
                var status = await StatusAsync(owned.WorkflowId);
                await client.CallAsync("lease", new { workflowId = owned.WorkflowId, agentId = owned.AgentId,
                    conversationId = owned.ConversationId, ownershipEpoch = owned.OwnershipEpoch, action = "RENEW",
                    expectedVersion = CurrentVersion(status), idempotencyKey = Guid.NewGuid().ToString("N") }, cancellationToken);
                nextRenewal = DateTimeOffset.UtcNow.AddSeconds(20);
            }
            var visibleTitle = await Task.Run(() => DesktopChatAdapter.ReadCurrentConversation()?.Title, cancellationToken);
            var planningRename = checkpoint.Command.Role == "PLANNING" &&
                checkpoint.Command.Stage == DesktopPromptStage.A_INITIALIZE;
            var reopen = !DesktopChatAdapter.ContainsSearchTitle(visibleTitle, checkpoint.Command.ExactTitle) &&
                !searchAttempted;
            if (reopen) searchAttempted = true;
            var current = await Task.Run(() => ProductionConversation.ObserveVerified(checkpoint.Command, reopen), cancellationToken);
            var retryingPlanningRename = planningRename && checkpoint.Command.PreviousPrompt == checkpoint.Command.Body &&
                checkpoint.Command.PreviousResponse is not null;
            var responseMatches = current.LastResponse is not null &&
                (retryingPlanningRename || !DesktopPromptRecovery.Same(current.LastResponse, checkpoint.Command.PreviousResponse)) &&
                (planningRename || !DesktopPromptRecovery.RequiresExpectedAcknowledgment(checkpoint.Command) ||
                 checkpoint.Command.ExpectedAcknowledgment is null ||
                 DesktopPromptRecovery.Same(current.LastResponse, checkpoint.Command.ExpectedAcknowledgment));
            if (current.Readable && current.ExactUniqueTitle && current.Idle && !current.Generating && current.Draft == "" &&
                DesktopPromptRecovery.SameVisiblePrompt(current.LastPrompt, checkpoint.Command.Body) && responseMatches)
            {
                if (prior is not null && MatchesRecoveredTurn(checkpoint.Command, prior, current)) return current;
                prior = current;
            }
            else prior = null;
            await report("Checking the registered chat for the sent prompt and an idle, stable response; no prompt will be resent.");
            await Task.Delay(1500, cancellationToken);
        }
        return null;
    }

    internal static bool MatchesRecoveredTurn(DesktopPromptCommand command, ProductionChatObservation first, ProductionChatObservation second)
    {
        var planningRename = command.Role == "PLANNING" && command.Stage == DesktopPromptStage.A_INITIALIZE;
        var retryingPlanningRename = planningRename && command.PreviousPrompt == command.Body && command.PreviousResponse is not null;
        bool Valid(ProductionChatObservation sample) => sample.Readable && (sample.ExactUniqueTitle || planningRename) && sample.Idle &&
            !sample.Generating && sample.Draft == "" && DesktopPromptRecovery.SameVisiblePrompt(sample.LastPrompt, command.Body) &&
            !string.IsNullOrWhiteSpace(sample.LastResponse) &&
            (retryingPlanningRename || !DesktopPromptRecovery.Same(sample.LastResponse, command.PreviousResponse)) &&
            (planningRename || !DesktopPromptRecovery.RequiresExpectedAcknowledgment(command) || command.ExpectedAcknowledgment is null ||
             DesktopPromptRecovery.Same(sample.LastResponse, command.ExpectedAcknowledgment));
        return Valid(first) && Valid(second) && DesktopPromptRecovery.Same(first.LastResponse, second.LastResponse);
    }

    private static bool ReadExactDraft(string expected)
    {
        var read = DesktopChatAdapter.ReadCurrentComposer();
        return read.Supported && DesktopPromptRecovery.SameDraft(read.Detail, expected);
    }

    private static bool ReadSubmission(string expected)
    {
        var chat = DesktopChatAdapter.ReadCurrentConversation();
        var composer = DesktopChatAdapter.ReadCurrentComposer();
        return chat is not null && DesktopPromptRecovery.SameVisiblePrompt(chat.LastMessage, expected) && composer.Supported && composer.Detail == "";
    }

    private DesktopPromptJournal Journal(OwnedDesktopConversation owned) => new(client.ServerOrigin, client.ClientId!);

    private async Task<JsonElement> StatusAsync(string workflow)
    {
        var response = await client.StatusAsync(workflow, cancellationToken);
        return response.TryGetProperty("workflow", out var nested) ? nested : response;
    }

    private static long CurrentVersion(JsonElement status)
    {
        if (!status.TryGetProperty("version", out var version) || !version.TryGetInt64(out var value) || value < 0)
            throw new IOException("Server workflow version unavailable.");
        return value;
    }

    private async Task EnsureNoUnresolvedPromptAsync(OwnedDesktopConversation owned, bool recoverPlanningIdentity)
    {
        var status = await client.StatusAsync(owned.WorkflowId, cancellationToken);
        if (!status.TryGetProperty("ownedConversations", out var conversations) || conversations.ValueKind != JsonValueKind.Array) return;
        foreach (var conversation in conversations.EnumerateArray())
            if (conversation.TryGetProperty("prompts", out var prompts) && prompts.ValueKind == JsonValueKind.Array &&
                prompts.EnumerateArray().Any(p => ReadRecoveryText(p, "state") == "RECONCILING" &&
                    !(recoverPlanningIdentity && ReadRecoveryText(conversation, "conversationId") == owned.ConversationId &&
                      ReadRecoveryText(p, "stage") == "A_INITIALIZE")))
                throw new IOException("A prompt is in server recovery reconciliation. Resolve it explicitly before running another stage.");
    }

    private async Task<string?> PromptStateAsync(string workflowId, string promptId)
    {
        var status = await client.StatusAsync(workflowId, cancellationToken);
        if (!status.TryGetProperty("ownedConversations", out var conversations) || conversations.ValueKind != JsonValueKind.Array) return null;
        foreach (var conversation in conversations.EnumerateArray())
            if (conversation.TryGetProperty("prompts", out var prompts) && prompts.ValueKind == JsonValueKind.Array)
                foreach (var prompt in prompts.EnumerateArray())
                    if (prompt.TryGetProperty("promptId", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() == promptId &&
                        prompt.TryGetProperty("state", out var state) && state.ValueKind == JsonValueKind.String)
                        return state.GetString();
        return null;
    }

    private async Task Acknowledge(JsonElement command) => await protocol.AcknowledgeCommandAsync(
        WorkflowV2Client.RequiredString(command, "commandId"), WorkflowV2Client.RequiredString(command, "workflowId"), cancellationToken);

    private static string ExactTitle(OwnedDesktopConversation owned) =>
        $"AgentSync2-{owned.WorkflowId}-{owned.Slot}-{owned.AgentId}";

    private static string CommandTitle(JsonElement command, OwnedDesktopConversation owned)
    {
        if (command.TryGetProperty("payload", out var payload) && payload.TryGetProperty("promptProtocol", out var prompt) &&
            prompt.TryGetProperty("conversationTitle", out var title) && title.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(title.GetString()) && !title.GetString()!.Any(char.IsControl))
            return title.GetString()!;
        return ExactTitle(owned);
    }

    private static string RegisteredTitle(JsonElement conversation)
    {
        if (!conversation.TryGetProperty("providerReference", out var reference) || reference.ValueKind != JsonValueKind.String ||
            reference.GetString() is not { } value || !value.StartsWith("desktop-title:", StringComparison.Ordinal) ||
            value.Length <= "desktop-title:".Length)
            throw new IOException("A0 conversation has no verified Desktop title binding.");
        var title = value["desktop-title:".Length..];
        if (title.Any(char.IsControl)) throw new IOException("Registered conversation title is invalid.");
        return title;
    }

    private async Task<string> DesktopA0ReviewPromptAsync(string workflowId, string taskId, string roundId,
        string commandId, DesktopPromptStage stage, string? decisionCommandId)
    {
        var saved = await protocol.SavedPromptAsync(commandId, stage, cancellationToken);
        if (saved is not null) return saved;
        var request = new Dictionary<string, object> { ["workflowId"] = workflowId, ["taskId"] = taskId, ["roundId"] = roundId };
        if (decisionCommandId is not null) request["decisionCommandId"] = decisionCommandId;
        var result = await client.CallAsync("desktop_a0_review_prompt", request, cancellationToken);
        if (WorkflowV2Client.RequiredString(result, "stage") != stage.ToString())
            throw new IOException("Server review stage changed before prompt creation. Refresh the workflow.");
        return WorkflowV2Client.RequiredString(result, "prompt");
    }

    private async Task<string> DesktopA0PlanPromptAsync(string workflowId, string taskId, string commandId, string? decisionCommandId)
    {
        var saved = await protocol.SavedPromptAsync(commandId, DesktopPromptStage.C_WORK, cancellationToken);
        if (saved is not null) return saved;
        var request = new Dictionary<string, object> { ["workflowId"] = workflowId, ["taskId"] = taskId };
        if (decisionCommandId is not null) request["decisionCommandId"] = decisionCommandId;
        var result = await client.CallAsync("desktop_a0_plan_prompt", request, cancellationToken);
        return WorkflowV2Client.RequiredString(result, "prompt");
    }

    private static (string Body, string Expected) IdentityPrompt(JsonElement command)
    {
        var payload = command.GetProperty("payload");
        if (!payload.TryGetProperty("initializationPrompt", out var prompt) || prompt.ValueKind != JsonValueKind.Object)
            throw new IOException("The server did not supply the initialization prompt. Update the server before dispatching.");
        return (WorkflowV2Client.RequiredString(prompt, "body"), WorkflowV2Client.RequiredString(prompt, "expectedResponse"));
    }

    private async Task<string> PlanningPromptAsync(JsonElement command, string workflowId)
    {
        var commandId = WorkflowV2Client.RequiredString(command, "commandId");
        var saved = await protocol.SavedPromptAsync(commandId, DesktopPromptStage.C_WORK, cancellationToken);
        if (saved is not null) return saved;
        var response = await client.CallAsync("planning_prompt", new { workflowId, commandId }, cancellationToken);
        return WorkflowV2Client.RequiredString(response, "prompt");
    }

    private static (string Body, string Expected, string Version) ReadinessPrompt(JsonElement command)
    {
        var payload = command.GetProperty("payload");
        if (!payload.TryGetProperty("readinessPrompt", out var prompt) || prompt.ValueKind != JsonValueKind.Object)
            throw new IOException("The server did not supply the readiness prompt. Update the server before dispatching.");
        return (WorkflowV2Client.RequiredString(prompt, "body"), WorkflowV2Client.RequiredString(prompt, "expectedResponse"),
            WorkflowV2Client.RequiredString(prompt, "instructionVersion"));
    }

}
