using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AgentSync.Desktop;

internal static class Program
{
    private const string FixturePlaceholder = "An unfamiliar fixture placeholder";
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--fixture"])
        {
            RunFixture();
            return 0;
        }

        var previousDataRoot = Environment.GetEnvironmentVariable("AGENTSYNC_DATA_ROOT");
        try
        {
            var isolated = Path.Combine(Path.GetTempPath(), "agentsync-isolation-fixture");
            Environment.SetEnvironmentVariable("AGENTSYNC_DATA_ROOT", isolated);
            Require(WorkflowV2Client.DataRoot == Path.GetFullPath(isolated), "Workflow data must use the isolated root.");
            Environment.SetEnvironmentVariable("AGENTSYNC_DATA_ROOT", null);
            Require(WorkflowV2Client.DataRoot == Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Workflow data must default to the normal local application data directory.");
        }
        finally { Environment.SetEnvironmentVariable("AGENTSYNC_DATA_ROOT", previousDataRoot); }
        Require(DesktopChatAdapter.CanTypeDraftSafely("single line"), "Single-line keyboard input should remain available.");
        Require(!DesktopChatAdapter.CanTypeDraftSafely("first\nsecond") && !DesktopChatAdapter.CanTypeDraftSafely("first\rsecond"),
            "Multiline keyboard fallback must be blocked to avoid provider-specific submit behavior.");

        Require(DesktopChatAdapter.NewChatEvidence(null, false, false, false, true) is not null,
            "A fresh composer must be detected without a welcome phrase or chat toolbar.");
        Require(DesktopChatAdapter.NewChatEvidence(null, false, true, false, true) is null,
            "A conversation with a message marker cannot be treated as new.");
        Require(DesktopChatAdapter.NewChatEvidence("Existing chat", true, false, false, true) is null,
            "An existing title must block new-chat detection even when no messages are exposed.");
        Require(DesktopChatAdapter.NewChatEvidence(null, false, false, false, false) is null,
            "Missing UI evidence cannot be treated as a fresh composer.");
        Require(DesktopChatAdapter.NewChatEvidence(null, true, false, false, true) is not null,
            "An empty toolbar without saved-chat actions must not block a new chat.");
        Require(DesktopChatAdapter.NewChatEvidence("New task", true, false, false, true) is not null,
            "The Codex new-task heading must be accepted.");
        Require(DesktopChatAdapter.NewChatEvidence("New task", true, false, false, true, true) is null,
            "A saved conversation with a generic title cannot be treated as new.");
        CheckProductionRunnerDecisions();
        CheckCoordinatorJournalRebind();
        using (var testStatus = JsonDocument.Parse("{\"workflowId\":\"w\",\"name\":\"test.md\",\"state\":\"PREPARING_TASK_LIST\",\"taskCount\":0,\"completedTaskCount\":0,\"agentTracking\":[{\"slot\":\"PLANNING\",\"state\":\"INITIALIZED\",\"promptState\":\"RECONCILING\"}]}"))
        {
            var progress = ServerTestProgress.Describe(testStatus.RootElement);
            Require(progress.Contains("PREPARING_TASK_LIST", StringComparison.Ordinal) && progress.Contains("RECONCILING", StringComparison.Ordinal) &&
                progress.Contains("0/0 completed", StringComparison.Ordinal), "Test progress must report observed state rather than a pass.");
        }
        CheckInstructionRecoveryJournal();
        CheckA0PlanValidation();
        CheckA0ExecutionContinuation();
        CheckA0RoundReviewPackets();
        CheckA0RepositoryCloseoutPacket();
        CheckDesktopArchiveGuards();
        var blank = new DesktopChatAdapter.ConversationSnapshot(null, true, null, null, false, "Blank toolbar");
        var detailed = DesktopChatService.CheckBlankComposer(blank, (true, "Empty: no draft text."));
        Require(detailed.Ready && detailed.Result.Contains("Blank toolbar", StringComparison.Ordinal),
            "The shared Detailed test check should report why it accepted the blank view.");
        Require(!DesktopChatService.CheckBlankComposer(blank, (false, "Draft text present")).Ready,
            "The shared check must reject a nonempty composer.");
        var hiddenSwitcher = new DesktopChatAdapter.DesktopSignals("Detected", new() { ["Stop"] = "Not detected" }, "Chat", "Unknown", blank);
        var common = DesktopChatObservation.FromSignals(hiddenSwitcher with { Controls = new() { ["Stop"] = "Visible", ["Send arrow"] = "Visible", ["Voice"] = "Not detected" } }, (true, "draft"));
        Require(common.activity == "UNKNOWN" && common.prompt == "READY" && common.composer == "NOT_EMPTY" && common.detectors.stop == true,
            "Common chat observation must keep generation, prompt, composer and detectors independent.");
        var unknownCommon = DesktopChatObservation.FromSignals(hiddenSwitcher with { Window = "Unavailable" }, (false, ""));
        Require(unknownCommon.activity == "UNKNOWN" && unknownCommon.composer == "UNKNOWN" && unknownCommon.detectors.stop is null,
            "Unreadable Desktop controls must not be interpreted as idle or empty.");
        var idleCommon = DesktopChatObservation.FromSignals(hiddenSwitcher with { Controls = new() { ["Stop"] = "Not detected", ["Voice"] = "Visible" } }, (true, ""));
        Require(idleCommon.activity == "IDLE", "An empty composer with enabled voice and no stop should be idle.");
        var generatingCommon = DesktopChatObservation.FromSignals(hiddenSwitcher with { Controls = new() { ["Stop"] = "Visible" } }, (true, ""));
        Require(generatingCommon.activity == "WORKING", "Stop with an empty composer should be working.");
        var sentCommon = DesktopChatObservation.FromSignals(hiddenSwitcher with { Conversation = blank with { IsNew = false, LastMessage = "sent text" } }, (true, ""), "sent text");
        Require(sentCommon.prompt == "SUBMITTED", "An empty composer and exact attempted message should be submitted.");
        var knownExisting = DesktopChatObservation.FromSignals(hiddenSwitcher with { Controls = new() { ["Stop"] = "Not detected", ["Voice"] = "Visible" }, Conversation = blank with { IsNew = false, Title = "fixture chat", LastMessage = "sent text" } }, (true, ""));
        var missingTurn = DesktopChatObservation.FromSignals(hiddenSwitcher with { Controls = new() { ["Stop"] = "Not detected", ["Voice"] = "Visible" }, Conversation = blank with { IsNew = false, Title = "fixture chat" } }, (true, ""));
        Require(knownExisting.activity == "IDLE" && missingTurn.activity == "UNKNOWN", "A saved idle chat must have its name and a readable last user turn.");
        var differentCommon = DesktopChatObservation.FromSignals(hiddenSwitcher with { Conversation = blank with { IsNew = false, LastMessage = "different" } }, (true, ""), "sent text");
        Require(differentCommon.prompt == "UNKNOWN", "A different last message must not confirm submission.");
        using (var stateDoc = JsonDocument.Parse("{\"workflowId\":\"w\",\"state\":\"PREPARING_TASK_LIST\",\"agentTracking\":[{\"slot\":\"PLANNING\",\"promptState\":\"SUBMITTED\",\"chat\":null,\"leaseExpired\":true}]}"))
        using (var commandsDoc = JsonDocument.Parse("[{\"workflowId\":\"w\",\"kind\":\"PREPARE_TASK_LIST\",\"dispatchAllowed\":false}]"))
        {
            var detail = WorkflowStepDetails.Describe(stateDoc.RootElement, commandsDoc.RootElement, hiddenSwitcher, false);
            Require(detail.Contains("expired lease", StringComparison.OrdinalIgnoreCase) && detail.Contains("do not resend", StringComparison.OrdinalIgnoreCase) &&
                detail.Contains("dispatch: Not allowed", StringComparison.Ordinal) && detail.Contains("chat registered: No", StringComparison.Ordinal),
                "A submitted prompt with expired ownership must be reported as requiring reconciliation, not completion.");
        }
        using (var preparedDoc = JsonDocument.Parse("{\"workflowId\":\"w\",\"state\":\"PREPARING_TASK_LIST\",\"agentTracking\":[{\"slot\":\"PLANNING\",\"promptState\":\"PREPARED\",\"chat\":null,\"leaseExpired\":true}]}"))
        using (var commandsDoc = JsonDocument.Parse("[{\"workflowId\":\"w\",\"kind\":\"PREPARE_TASK_LIST\",\"dispatchAllowed\":false,\"reclaimable\":true}]"))
        {
            var detail = WorkflowStepDetails.Describe(preparedDoc.RootElement, commandsDoc.RootElement, hiddenSwitcher, false);
            Require(detail.Contains("fresh empty Codex chat", StringComparison.Ordinal) && detail.Contains("Run queued action", StringComparison.Ordinal) &&
                detail.Contains("Do not send the prompt manually", StringComparison.Ordinal),
                "A prepared coordinator should show safe recovery steps without suggesting a duplicate send.");
        }
        Require(DesktopChatService.IsCodexWorkspace(hiddenSwitcher with { Workspace = "Codex" }),
            "Coordinator creation requires an explicitly detected Codex workspace.");
        Require(!DesktopChatService.IsCodexWorkspace(hiddenSwitcher) &&
            !DesktopChatService.IsCodexWorkspace(hiddenSwitcher with { Workspace = "ChatGPT" }) &&
            !DesktopChatService.IsCodexWorkspace(hiddenSwitcher with { Window = "Multiple windows", Workspace = "Codex" }),
            "Unknown, ChatGPT, and ambiguous windows must not pass the coordinator workspace guard.");
        Require(DesktopChatService.EvaluateNewView(hiddenSwitcher, detailed).Ready,
            "An explicitly selected Chat mode should identify ChatGPT when its workspace switcher is hidden.");
        Require(!DesktopChatService.EvaluateNewView(hiddenSwitcher with { Mode = "Unknown" }, detailed).Ready,
            "An unidentified workspace and mode must block workflow initialization.");
        Require(DesktopChatService.EvaluateNewView(hiddenSwitcher with { Mode = "Unknown" }, detailed,
            requireKnownWorkspace: false).Ready, "Detailed Test should accept a verified blank composer without the workspace and mode labels.");
        Require(DesktopChatService.EvaluateNewView(hiddenSwitcher with { Workspace = "Codex" }, detailed,
            requireKnownWorkspace: false).Ready, "Detailed Test should accept a verified blank composer in Codex.");
        Require(!DesktopChatService.EvaluateNewView(hiddenSwitcher with { Workspace = "Codex" }, detailed).Ready,
            "A known Codex workspace must block workflow initialization.");
        Require(!DesktopChatService.EvaluateNewView(hiddenSwitcher with { Controls = new() { ["Stop"] = "Visible" } }, detailed).Ready,
            "A visible Stop control must block workflow initialization.");
        Console.WriteLine("PASS Shared Detailed test blank composer and production workspace/idle checks.");
        Require(DesktopChatAdapter.IsMatchingComposerHint("Custom new-chat hint\u200B", "", "Custom new-chat hint"),
            "An exposed composer description can identify an unfamiliar placeholder.");
        Require(!DesktopChatAdapter.IsMatchingComposerHint("Actual draft text", "", "Custom new-chat hint"),
            "Draft text that differs from the composer hint must remain visible.");
        Console.WriteLine("PASS New chat detection: recognizes a blank view without requiring a welcome phrase.");
        Require(DesktopChatAdapter.DraftMatches("AgentSync\r\ncomposer test\u200B", "AgentSync composer test"),
            "A wrapped draft with editor padding should pass readback verification.");
        Require(!DesktopChatAdapter.DraftMatches("Other text AgentSync composer test", "AgentSync composer test"),
            "A matching suffix must not be accepted as the complete test draft.");
        Require(DesktopChatAdapter.IsTurnTimestamp("Saturday, November 28, 2026 at 5:38:36 PM EST"),
            "The Windows timestamp description must be recognized.");
        Require(!DesktopChatAdapter.IsTurnTimestamp("Send the four tasks"),
            "Normal message text must not be interpreted as a timestamp.");
        var turns = DesktopChatAdapter.ParseTurns([
            ("user", ""), ("text", "Old message"), ("end", ""),
            ("assistant", ""), ("text", "Old response"), ("end", ""),
            ("user", ""), ("text", "Test prompt"), ("end", ""), ("text", "5:37 PM"),
            ("assistant", ""), ("text", "AGENTSYNC-TEST"), ("end", ""), ("text", "Work with Codex")
        ]);
        Require(turns is { Message: "Test prompt", Response: "AGENTSYNC-TEST", HasTurnMarkers: true },
            "Conversation UI labels after a turn must not become part of the message.");
        var pending = DesktopChatAdapter.ParseTurns([("user", ""), ("text", "Test prompt"), ("end", ""), ("assistant", "")]);
        Require(pending.Response is null, "A pending response cannot match the test reply.");
        Console.WriteLine("PASS Transcript parsing: respects message boundaries and excludes surrounding controls.");
        const string expectedTitle = "AgentSync test 123";
        Require(DesktopChatAdapter.HasExactSearchTitle("Preview and shortcut", expectedTitle, expectedTitle),
            "A nested exact title should match even when Windows adds a preview to the row.");
        Require(!DesktopChatAdapter.HasExactSearchTitle(expectedTitle + "4", expectedTitle + "4", expectedTitle),
            "A title prefix must never match a different chat.");
        const string observedRow = "AgentSync test 123 Alt+1 …xactly: AgentSync test 123. Reply with only this code.";
        Require(DesktopChatAdapter.HasExactSearchTitle(observedRow, null, expectedTitle, inChatsGroup: true),
            "Match the observed Windows combined title, shortcut, and excerpt label.");
        Require(!DesktopChatAdapter.HasExactSearchTitle(observedRow, null, expectedTitle),
            "Only apply the combined label format inside Chats.");
        Require(!DesktopChatAdapter.HasExactSearchTitle("Other title Alt+1 AgentSync test 123", null, expectedTitle, inChatsGroup: true),
            "An exact title inside the message preview cannot match another chat.");
        Require(!DesktopChatAdapter.HasExactSearchTitle("AgentSync test 1234 Alt+1 Other preview", null, expectedTitle, inChatsGroup: true),
            "The combined label cannot match a title prefix.");
        Require(DesktopChatAdapter.IsInsideSearchResults(new Rect(100, 30, 450, 40), new Rect(110, 80, 400, 55)),
            "An option below the search field should be in the result area.");
        Require(!DesktopChatAdapter.IsInsideSearchResults(new Rect(100, 30, 450, 40), new Rect(1, 80, 80, 55)),
            "A chat in the sidebar must not be treated as a search result.");
        Console.WriteLine("PASS Search result matching: nested exact titles, prefix rejection, and result area.");
        CheckAutoRun().GetAwaiter().GetResult();

        const string placeholder = "Work with Codex\r\n\u200B";
        Require(DesktopChatAdapter.NormalizeComposerText(placeholder, out var recognized) == "" &&
            recognized, "A confirmed composer placeholder must read as empty.");
        Require(DesktopChatAdapter.NormalizeComposerText("Work with Codex tomorrow", out recognized) == "Work with Codex tomorrow" &&
            !recognized, "A draft that contains a placeholder phrase must be preserved.");
        Require(DesktopChatAdapter.NormalizeComposerText(" \r\n\u200B", out _) == "",
            "Invisible editor markers must read as empty.");
        Console.WriteLine("PASS Empty composer: recognized placeholder and invisible markers.");
        using var fixture = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            ArgumentList = { "--fixture" }, UseShellExecute = false
        }) ?? throw new InvalidOperationException("Failed to start the fixture.");
        try
        {
            IntPtr handle = IntPtr.Zero;
            for (var attempt = 0; attempt < 100 && handle == IntPtr.Zero; attempt++)
            {
                Thread.Sleep(100);
                fixture.Refresh();
                handle = fixture.MainWindowHandle;
            }
            if (handle == IntPtr.Zero) throw new InvalidOperationException("Fixture window not found.");

            var window = AutomationElement.FromHandle(handle);
            var fields = DesktopChatAdapter.FindComposerControls(window);
            for (var attempt = 0; attempt < 15 && fields.Count == 0; attempt++)
            {
                Thread.Sleep(100);
                fields = DesktopChatAdapter.FindComposerControls(window);
            }
            Require(fields.Count == 1, $"Expected one composer, found {fields.Count}.");
            var composer = fields.Single();
            const string draft = "AgentSync composer test";
            Require(DesktopChatAdapter.ReadComposer(composer) == FixturePlaceholder, "Expected the exposed fixture placeholder.");
            Require(DesktopChatAdapter.HasComposerVoice(composer, window), "Expected Voice alongside the ambiguous text.");
            Require(DesktopChatAdapter.ReadComposerForCheck(composer, window, out var appendOnly) == FixturePlaceholder && !appendOnly,
                "Voice must not override unfamiliar text actually present in the editable document.");
            Require(DesktopChatAdapter.IsEmptyEditableComposer("\r\n\u200B") &&
                !DesktopChatAdapter.IsEmptyEditableComposer(FixturePlaceholder),
                "An independent editable-text read must distinguish padding from real content.");
            ((ValuePattern)composer.GetCurrentPattern(ValuePattern.Pattern)).SetValue("");
            Require(DesktopChatAdapter.ReadComposer(composer) == "", "Expected empty initial draft.");
            Require(DesktopChatAdapter.HasComposerVoice(composer, window), "Expected Voice for an empty composer.");

            Check(DesktopChatAdapter.ChangeDraft(composer, window, draft, false), "Post");
            Require(DesktopChatAdapter.ReadComposer(composer) == draft, "Readback differs from posted text.");
            Check(DesktopChatAdapter.ChangeDraft(composer, window, draft, false), "Retry Post without duplicating");
            Require(DesktopChatAdapter.ReadComposer(composer) == draft, "Retry appended duplicate text.");
            Require(!DesktopChatAdapter.HasComposerVoice(composer, window), "Voice must not count when Send is visible.");
            Require(DesktopChatAdapter.ReadComposerForCheck(composer, window, out _) == draft,
                "A visible Send button must keep the real draft readable.");
            Console.WriteLine("PASS Read composer: exact posted text returned.");
            var other = DesktopChatAdapter.ChangeDraft(composer, window, "Other draft", true);
            Require(!other.Supported && DesktopChatAdapter.ReadComposer(composer) == draft, "Clear changed a draft owned by another run.");
            Check(DesktopChatAdapter.ChangeDraft(composer, window, draft, true), "Clear");
            composer.SetFocus();
            const string multiline = "First line\nSecond line";
            Check(DesktopChatAdapter.PasteMultilineDraft(composer, window, multiline), "Paste multiline");
            Require(DesktopChatAdapter.DraftMatches(DesktopChatAdapter.ReadComposer(composer), multiline),
                "Multiline paste must preserve the full draft without submitting it.");
            Check(DesktopChatAdapter.ChangeDraft(composer, window, multiline, true), "Clear multiline");
            Check(DesktopChatAdapter.ChangeDraft(composer, window, draft, false), "Post again");
            Check(DesktopChatAdapter.SubmitDraft(composer, window, draft), "Send");

            var submitted = window.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "fixture-submitted"));
            Require(DesktopChatAdapter.ReadComposer(submitted) == draft, "The fixture did not receive the exact draft.");
            Require(DesktopChatAdapter.ReadComposer(composer) == "", "The composer was not cleared after send.");
            Console.WriteLine("PASS Send verification: the fixture received the exact draft once.");
            return 0;
        }
        finally
        {
            if (!fixture.HasExited)
            {
                fixture.CloseMainWindow();
                if (!fixture.WaitForExit(3000)) fixture.Kill();
            }
        }
    }

    private static async Task CheckAutoRun()
    {
        var step = 0;
        await DesktopChatService.Advance(() => step < 3 && step != 1, _ =>
        {
            step++;
            return Task.FromResult(true);
        }, CancellationToken.None);
        Require(step == 1, "Auto-run passed the manual checkpoint.");
        step++; // Simulate the operator confirming the manual step.
        await DesktopChatService.Advance(() => step < 3, _ =>
        {
            step++;
            return Task.FromResult(true);
        }, CancellationToken.None);
        Require(step == 3, "Auto-run did not resume after confirmation.");

        var attempts = 0;
        var delayed = await DesktopChatService.Check(
            () => (++attempts >= 2, "Read-only check"), TimeSpan.FromSeconds(1),
            TimeSpan.FromMilliseconds(10), _ => { }, CancellationToken.None);
        Require(delayed is { Ready: true } && attempts == 2, "Auto-run did not retry a pending observation.");

        attempts = 0;
        var action = await DesktopChatService.Check(
            () => { attempts++; return (false, "Send not verified"); }, TimeSpan.Zero,
            TimeSpan.Zero, _ => { }, CancellationToken.None);
        Require(action is { Ready: false } && attempts == 1, "An unverified action must not be retried automatically.");
        var failedSteps = 0;
        await DesktopChatService.Advance(() => failedSteps < 3, _ =>
        {
            failedSteps++;
            return Task.FromResult(false);
        }, CancellationToken.None);
        Require(failedSteps == 1, "Auto-run continued after a failed step.");

        using var stop = new CancellationTokenSource();
        var interrupted = await DesktopChatService.Check(() => (false, "Waiting for reply"),
            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50), _ => stop.Cancel(), stop.Token);
        Require(interrupted is { Ready: false, Result: "Waiting for reply" },
            "Stopping during a wait lost the last observation.");
        Console.WriteLine("PASS Auto-run: pauses, resumes, retries observations, stops after failures, and preserves evidence on cancel.");
    }

    private static void CheckInstructionRecoveryJournal()
    {
        var oldRoot = Environment.GetEnvironmentVariable("AGENTSYNC_DATA_ROOT");
        try
        {
            Environment.SetEnvironmentVariable("AGENTSYNC_DATA_ROOT", Path.Combine(Path.GetTempPath(), "agentsync-instruction-" + Guid.NewGuid().ToString("N")));
            var journal = new DesktopPromptJournal("http://127.0.0.1:8765", "fixture-client");
            const string text = "fixture instructions";
            var command = new DesktopPromptCommand("cmd", "fixture-client", "workflow", "agent", "PLANNING", "conversation",
                1, 1, "prompt", DesktopPromptStage.B_INSTRUCTIONS, "fixture title", text, DesktopPromptJournal.Fingerprint(text),
                "previous", "previous reply", "ready", null, null, null);
            var checkpoint = journal.Open(command);
            checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.DraftIntended);
            checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.SendIntended);
            using var lease = JsonDocument.Parse("{\"conversationId\":\"conversation\",\"ownershipEpoch\":2,\"retryAllowed\":false}");
            using var receipt = JsonDocument.Parse("{\"promptState\":\"SUBMITTED\",\"retryAllowed\":false,\"promptId\":\"prompt\",\"conversationId\":\"conversation\",\"ownershipEpoch\":2}");
            using var foreignReceipt = JsonDocument.Parse("{\"promptState\":\"SUBMITTED\",\"retryAllowed\":false,\"promptId\":\"other\",\"conversationId\":\"conversation\",\"ownershipEpoch\":2}");
            var observed = new ProductionChatObservation(true, true, false, false, true, "", text, "ready");
            RequireThrows(() => journal.RecoverInstruction(checkpoint, lease.RootElement, foreignReceipt.RootElement, observed, observed),
                "A receipt for another prompt must not recover this submission.");
            RequireThrows(() => journal.RecoverInstruction(checkpoint, lease.RootElement, receipt.RootElement, observed,
                observed with { Generating = true, Idle = false }), "Generating chats must not recover a submission.");
            RequireThrows(() => journal.RecoverInstruction(checkpoint, lease.RootElement, receipt.RootElement, observed,
                observed with { LastPrompt = "other" }), "A different submitted message must not recover a submission.");
            var recovered = journal.RecoverInstruction(checkpoint, lease.RootElement, receipt.RootElement, observed, observed);
            Require(recovered.Phase == DesktopPromptPhase.ResponseCaptured && recovered.Command.OwnershipEpoch == 2 && recovered.Response == "ready",
                "Recovery must capture the existing response under the fenced epoch without returning to a send phase.");
            RequireThrows(() => journal.Transition(recovered, DesktopPromptPhase.SendIntended), "A recovered response must never authorize another send.");
            Console.WriteLine("PASS Uncertain instruction journal recovery requires matching idle turns and server receipts.");
        }
        finally { Environment.SetEnvironmentVariable("AGENTSYNC_DATA_ROOT", oldRoot); }
    }

    private static void CheckCoordinatorJournalRebind()
    {
        var oldRoot = Environment.GetEnvironmentVariable("AGENTSYNC_DATA_ROOT");
        try
        {
            Environment.SetEnvironmentVariable("AGENTSYNC_DATA_ROOT", Path.Combine(Path.GetTempPath(), "agentsync-journal-" + Guid.NewGuid().ToString("N")));
            var journal = new DesktopPromptJournal("http://127.0.0.1:8765", "fixture-client");
            const string text = "fixture initialization";
            var command = new DesktopPromptCommand("cmd", "fixture-client", "workflow", "agent", "PLANNING", "conversation",
                1, 1, "prompt", DesktopPromptStage.A_INITIALIZE, "fixture title", text, DesktopPromptJournal.Fingerprint(text),
                null, null, "ack", null, null, null);
            var checkpoint = journal.Open(command);
            using var invalid = JsonDocument.Parse("{\"conversationId\":\"conversation\",\"ownershipEpoch\":2,\"retryAllowed\":false}");
            RequireThrows(() => journal.RebindSubmittedInitialization(checkpoint, invalid.RootElement), "An unsent checkpoint must not migrate.");
            checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.CreationIntended);
            checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.DraftIntended);
            checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.SendIntended);
            checkpoint = journal.Transition(checkpoint, DesktopPromptPhase.Submitted);
            using var wrong = JsonDocument.Parse("{\"conversationId\":\"other\",\"ownershipEpoch\":2,\"retryAllowed\":false}");
            RequireThrows(() => journal.RebindSubmittedInitialization(checkpoint, wrong.RootElement), "An unrelated lease must not migrate the checkpoint.");
            var migrated = journal.RebindSubmittedInitialization(checkpoint, invalid.RootElement);
            Require(migrated.Phase == DesktopPromptPhase.Submitted && migrated.Command.OwnershipEpoch == 2,
                "Recovery must preserve the submitted phase and fence the old epoch.");
            Require(journal.Open(migrated.Command) == migrated, "The migrated checkpoint must survive reopening.");
            Require(journal.RebindSubmittedInitialization(checkpoint, invalid.RootElement) == migrated,
                "Replaying the same lease receipt must recover the committed migration without another transition.");
            RequireThrows(() => journal.Open(command), "The old ownership epoch must be rejected after migration.");
            Console.WriteLine("PASS Coordinator journal migration preserves submission and fences the old epoch.");
        }
        finally { Environment.SetEnvironmentVariable("AGENTSYNC_DATA_ROOT", oldRoot); }
    }

    private static void CheckProductionRunnerDecisions()
    {
        const string prompt = "current prompt";
        const string previousPrompt = "previous prompt";
        const string previousResponse = "previous response";
        const string stableResponse = "stable response";
        var command = new DesktopPromptCommand("command", "client", "workflow", "agent", "PLANNING",
            "conversation", 1, 1, "prompt", DesktopPromptStage.C_WORK, "AgentSync2-title", prompt,
            DesktopPromptJournal.Fingerprint(prompt), previousPrompt, previousResponse, null, null, null, null);
        var checkpoint = new DesktopPromptCheckpoint(command, DesktopPromptPhase.DraftIntended, null, null, null, null);
        var ownedReady = new ProductionChatObservation(true, true, false, false, true, "", previousPrompt, previousResponse);
        var observedReply = ownedReady with { LastPrompt = prompt, LastResponse = stableResponse };
        Require(ProductionConversationRunner.MatchesRecoveredTurn(command, observedReply, observedReply),
            "Two matching idle observations should confirm the existing turn.");
        Require(!ProductionConversationRunner.MatchesRecoveredTurn(command, observedReply, observedReply with { Generating = true, Idle = false }) &&
            !ProductionConversationRunner.MatchesRecoveredTurn(command, observedReply, observedReply with { LastPrompt = "other" }) &&
            !ProductionConversationRunner.MatchesRecoveredTurn(command, observedReply, observedReply with { LastResponse = "changed" }),
            "Generating, wrong-prompt and unstable-response samples must not confirm recovery.");
        Require(ProductionConversationRunner.Decide(checkpoint, ownedReady) == ProductionRunnerDecision.PrepareDraft,
            "A verified idle chat with the previous turn should permit preparing a new draft.");
        var ownedDraft = ownedReady with { Draft = prompt };
        Require(ProductionConversationRunner.Decide(checkpoint, ownedDraft) == ProductionRunnerDecision.SubmitOnce,
            "An exact durable draft should permit one submit attempt.");
        var sending = checkpoint with { Phase = DesktopPromptPhase.SendIntended };
        Require(ProductionConversationRunner.Decide(sending,
            ownedReady with { LastPrompt = prompt, Draft = "", Generating = true, Idle = false }) == ProductionRunnerDecision.WaitForResponse,
            "A generating response must wait without retrying Send.");
        var submitted = checkpoint with { Phase = DesktopPromptPhase.Submitted };
        var stable = ownedReady with { LastPrompt = prompt, LastResponse = stableResponse, Draft = "" };
        Require(ProductionConversationRunner.Decide(submitted, stable, stable) == ProductionRunnerDecision.CaptureResponse,
            "Two identical idle samples must allow response capture.");
        Require(ProductionConversationRunner.Decide(submitted, stable with { ExactUniqueTitle = false }, stable) == ProductionRunnerDecision.Reconcile,
            "A title mismatch must require reconciliation and never authorize a resend.");
        const string confirmation = "AGENTSYNC2-INITIALIZED/workflow/agent";
        ProductionConversationRunner.RequireExpectedAcknowledgment(confirmation, confirmation);
        ProductionConversationRunner.RequireExpectedAcknowledgment(null, "ordinary response");
        RequireThrows(() => ProductionConversationRunner.RequireExpectedAcknowledgment(confirmation, "I cannot rename this chat."),
            "A rename blocker must not pass the initialization gate, including on recovery.");
        RequireThrows(() => ProductionConversationRunner.RequireExpectedAcknowledgment(confirmation, null),
            "A missing confirmation must not pass the initialization gate.");
        Console.WriteLine("PASS Production runner transitions: draft, single-send, wait, stable capture, and ambiguous-title pause.");
    }

    private static void CheckA0PlanValidation()
    {
        using var taskDocument = JsonDocument.Parse("{\"taskId\":\"task-1\"}");
        var assignments = new object[]
        {
            new { agentSlot = "A1", status = "ASSIGNED", role = "Implement", scope = "Scoped files", workPrompt = "Do assigned work",
                allowedFiles = new[] { "src/feature.cs" }, branch = "agents/a1", acceptanceCriteria = new[] { "Build passes" }, deliverables = new[] { "Change" } },
            new { agentSlot = "A2", status = "NOT_REQUIRED" }, new { agentSlot = "A3", status = "NOT_REQUIRED" },
            new { agentSlot = "A4", status = "NOT_REQUIRED" }, new { agentSlot = "A5", status = "NOT_REQUIRED" }
        };
        var raw = JsonSerializer.Serialize(new { type = "EXECUTION_PLAN", payload = new
        { taskId = "task-1", roundId = "SERVER_ALLOCATED_ROUND_ID", strategy = "One bounded worker", assignments } });
        Require(A0ExecutionPlan.Parse(raw, taskDocument.RootElement, "main") is not null,
            "A valid first-round plan should pass local schema and scope validation.");
        var wrongTask = raw.Replace("task-1", "task-other", StringComparison.Ordinal);
        RequireThrows(() => A0ExecutionPlan.Parse(wrongTask, taskDocument.RootElement, "main"),
            "A plan for another task must be rejected before reservation.");
        var badBranch = raw.Replace("agents/a1", "main", StringComparison.Ordinal);
        RequireThrows(() => A0ExecutionPlan.Parse(badBranch, taskDocument.RootElement, "main"),
            "A file-writing worker cannot target the base branch.");
        Console.WriteLine("PASS A0 plan validation: active task correlation and isolated branch requirement.");
    }

    private static void CheckA0ExecutionContinuation()
    {
        const string command = """
            {"kind":"EXECUTION_DECISION","dispatchAllowed":true,"payload":{"scope":"EXECUTION","continuationStage":"C_WORK",
            "blockerMessageId":"blocker-1","selectedOptionId":"option-a","decision":"Use option A",
            "blocker":{"question":"Need a choice","why":"Two supported approaches","options":[
            {"optionId":"option-a","label":"A","consequence":"Use A"},{"optionId":"option-b","label":"B","consequence":"Use B"}],
            "recommendedOptionId":"option-a","blockedScope":["planning"],"partialWork":"MUST_PAUSE"},
            "correlation":{"agentId":"a0","conversationId":"conversation-1","ownershipEpoch":2,"taskId":"task-1"}}}
            """;
        using var document = JsonDocument.Parse(command);
        Require(ProductionConversationRunner.SupportsExecutionContinuation(document.RootElement),
            "A dispatchable exact A0 C_WORK decision continuation should be accepted.");
        using var wrongStage = JsonDocument.Parse(command.Replace("C_WORK", "D_FOLLOW_UP", StringComparison.Ordinal));
        Require(!ProductionConversationRunner.SupportsExecutionContinuation(wrongStage.RootElement),
            "Worker-round continuation stages must remain gated.");
        using var wrongOption = JsonDocument.Parse(command.Replace("\"selectedOptionId\":\"option-a\"", "\"selectedOptionId\":\"not-listed\"", StringComparison.Ordinal));
        Require(!ProductionConversationRunner.SupportsExecutionContinuation(wrongOption.RootElement),
            "A decision option absent from the exact blocker must be rejected.");
        using var noDispatch = JsonDocument.Parse(command.Replace("\"dispatchAllowed\":true", "\"dispatchAllowed\":false", StringComparison.Ordinal));
        Require(!ProductionConversationRunner.SupportsExecutionContinuation(noDispatch.RootElement),
            "A server command without dispatch authorization must be rejected.");
        Console.WriteLine("PASS A0 continuation: exact blocker option, live dispatch, task correlation, and C_WORK-only gate.");
    }

    private static void CheckA0RoundReviewPackets()
    {
        Require(ProductionConversationRunner.SelectRoundReviewStage([
            ("WORK_COMPLETE", "finish-1", true), ("NOT_REQUIRED", null, false)]) == DesktopPromptStage.E_FINISH,
            "A fully finished worker set should select the A0 E_FINISH path.");
        Require(ProductionConversationRunner.SelectRoundReviewStage([
            ("BLOCKED", null, false), ("NOT_REQUIRED", null, false)]) == DesktopPromptStage.D_FOLLOW_UP,
            "An incomplete worker outcome should select bounded D_FOLLOW_UP.");
        RequireThrows(() => ProductionConversationRunner.SelectRoundReviewStage([
            ("WORK_COMPLETE", null, false)]), "A successful worker without its finish ID must stop review.");
        Require(!ProductionConversationRunner.HasExactTaskFinishSet(1, false) &&
            !ProductionConversationRunner.HasExactTaskFinishSet(2, false) &&
            ProductionConversationRunner.HasExactTaskFinishSet(1, true) &&
            ProductionConversationRunner.HasExactTaskFinishSet(2, true),
            "Task completion in every round requires an exact task-wide latest-worker finish summary.");
        Require(ProductionConversationRunner.SelectRoundReviewStage([
            ("WORK_COMPLETE", "finish-round-1", true), ("WORK_COMPLETE", "finish-round-2", true)]) == DesktopPromptStage.E_FINISH,
            "Workers completed across different rounds should permit E_FINISH when the task-wide summary supplies their latest finishes.");

        using var taskDocument = JsonDocument.Parse("{\"taskId\":\"task-1\",\"acceptanceCriteria\":[\"Build passes\"]}");
        var assignment = new object[]
        {
            new { agentSlot = "A1", status = "ASSIGNED", role = "Implement", scope = "Scoped files", workPrompt = "Continue assigned work",
                allowedFiles = new[] { "src/feature.cs" }, branch = "agents/a1-next", acceptanceCriteria = new[] { "Build passes" }, deliverables = new[] { "Change" } },
            new { agentSlot = "A2", status = "NOT_REQUIRED" }, new { agentSlot = "A3", status = "NOT_REQUIRED" },
            new { agentSlot = "A4", status = "NOT_REQUIRED" }, new { agentSlot = "A5", status = "NOT_REQUIRED" }
        };
        var followUp = JsonSerializer.Serialize(new { type = "FOLLOW_UP_PLAN", payload = new
        { taskId = "task-1", previousRoundId = "round-1", nextRoundId = "SERVER_ALLOCATED_ROUND_ID",
            plan = new { taskId = "task-1", roundId = "SERVER_ALLOCATED_ROUND_ID", strategy = "Bounded follow-up", assignments = assignment } } });
        Require(A0FollowUpPlan.Parse(followUp, taskDocument.RootElement, "round-1", "main") is not null,
            "A valid follow-up plan should preserve current task and prior round identity.");
        RequireThrows(() => A0FollowUpPlan.Parse(followUp, taskDocument.RootElement, "round-other", "main"),
            "A follow-up plan for another prior round must be rejected.");

        var completion = JsonSerializer.Serialize(new { type = "A0_TASK_REVIEW", payload = new
        {
            taskId = "task-1",
            finishAck = new { scopeComplete = true, completed = new[] { "Build passes" }, remaining = Array.Empty<string>(),
                limitations = Array.Empty<string>(), blockers = Array.Empty<string>(),
                checks = new[] { new { name = "Build evidence", result = "PASS", evidenceRef = "evidence-1" } } },
            acceptanceResults = new[] { new { criterion = "Build passes", passed = true, evidenceRef = "evidence-1" } },
            evidenceRefs = new[] { "evidence-1" }
        } });
        var parsed = A0TaskCompletionPacket.Parse(completion, taskDocument.RootElement,
            new HashSet<string>(["evidence-1"], StringComparer.Ordinal));
        Require(parsed.AcceptanceResults.GetArrayLength() == 1, "Valid A0 task acceptance should parse.");
        RequireThrows(() => A0TaskCompletionPacket.Parse(completion.Replace("evidence-1", "unknown", StringComparison.Ordinal),
            taskDocument.RootElement, new HashSet<string>(["evidence-1"], StringComparer.Ordinal)),
            "A0 must not cite evidence references absent from the durable worker evidence.");
        var failure = """
            {"type":"TASK_FAILED","payload":{"taskId":"task-1","reason":"Required check failed","remaining":["Build"],"blockers":[],"evidenceRefs":["evidence-1"]}}
            """;
        var knownEvidence = new HashSet<string>(["evidence-1"], StringComparer.Ordinal);
        Require(A0TaskFailurePacket.Parse(failure, "task-1", knownEvidence) is not null,
            "A correlated A0 failure packet with known evidence should parse.");
        Require(A0TaskFailurePacket.Parse(followUp, "task-1", knownEvidence) is null,
            "A follow-up plan should continue through its own handler.");
        RequireThrows(() => A0TaskFailurePacket.Parse(failure, "task-2", knownEvidence),
            "A failure for a different task must be rejected.");
        RequireThrows(() => A0TaskFailurePacket.Parse(failure, "task-1", new HashSet<string>()),
            "A failure cannot reference evidence outside the round review.");
        RequireThrows(() => A0TaskFailurePacket.Parse(failure.Replace("Required check failed", "", StringComparison.Ordinal),
            "task-1", knownEvidence), "A failure must include a reason.");
        Console.WriteLine("PASS A0 round review: follow-up, completion, and task failure packet gates.");
    }

    private static void CheckA0RepositoryCloseoutPacket()
    {
        var raw = """
            {"type":"REPOSITORY_CLOSEOUT","payload":{"repository":"owner/repo","baseBranch":"main","headBranch":"integration","headCommit":"0123456789012345678901234567890123456789","pullRequest":null,"merge":"NOT_AUTHORIZED","checks":[{"name":"Build","result":"PASS","observation":"Build command exited zero."}],"blockers":[]}}
            """;
        Require(A0RepositoryCloseoutPacket.Parse(raw, "owner/repo", "main").GetProperty("checks").GetArrayLength() == 1,
            "A passing, scoped closeout report should parse.");
        RequireThrows(() => A0RepositoryCloseoutPacket.Parse(raw, "owner/other", "main"),
            "Reject a closeout report for another repository.");
        RequireThrows(() => A0RepositoryCloseoutPacket.Parse(raw.Replace("\"PASS\"", "\"NOT_RUN\"", StringComparison.Ordinal), "owner/repo", "main"),
            "A check without passing observations cannot enter the gate.");
        RequireThrows(() => A0RepositoryCloseoutPacket.Parse(raw.Replace("NOT_AUTHORIZED", "MERGED", StringComparison.Ordinal), "owner/repo", "main"),
            "Reject a claimed merge.");
        RequireThrows(() => A0RepositoryCloseoutPacket.Parse(raw.Replace("0123456789012345678901234567890123456789", "abc", StringComparison.Ordinal), "owner/repo", "main"),
            "Closeout requires a full commit ID.");
        Console.WriteLine("PASS A0 repository closeout: scoped report, observed checks, commit ID, and merge gate.");
    }

    private static void CheckDesktopArchiveGuards()
    {
        var chat = new DesktopChatAdapter.ConversationSnapshot("exact-title", false, "exact prompt", "exact reply", true, "");
        Require(ProductionConversation.MatchesArchiveTarget(chat, "exact-title", "exact prompt", "exact reply"),
            "The archive target must match the complete latest durable turn.");
        Require(!ProductionConversation.MatchesArchiveTarget(chat with { LastResponse = "other reply" },
            "exact-title", "exact prompt", "exact reply"), "A matching title and prompt are insufficient.");
        Require(!ProductionConversation.MatchesArchiveTarget(chat with { Title = "another-title" },
            "exact-title", "exact prompt", "exact reply"), "The registered title must match.");
        using var receipt = JsonDocument.Parse("""
            {"dispatchAllowed":true,"operation":"ARCHIVE","cleanupOperationId":"op","conversationId":"chat","ownershipEpoch":2}
            """);
        Require(ProductionConversationRunner.AllowsArchiveAttempt(receipt.RootElement, "op", "chat", 2),
            "An exact fresh archive receipt permits one attempt.");
        Require(!ProductionConversationRunner.AllowsArchiveAttempt(receipt.RootElement, "op", "chat", 1),
            "A different ownership epoch cannot authorize archive.");
        using var replay = JsonDocument.Parse("""
            {"dispatchAllowed":true,"replayed":true,"operation":"ARCHIVE","cleanupOperationId":"op","conversationId":"chat","ownershipEpoch":2}
            """);
        Require(!ProductionConversationRunner.AllowsArchiveAttempt(replay.RootElement, "op", "chat", 2),
            "Even a replay carrying an affirmative flag cannot authorize archive.");
        Console.WriteLine("PASS Desktop archive: exact title and latest turn, fenced receipt, and replay rejection.");
    }

    private static void RequireThrows(Action action, string message)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidOperationException or System.IO.IOException or JsonException) { return; }
        throw new InvalidOperationException(message);
    }

    private static void RunFixture()
    {
        var app = new Application();
        var layout = new StackPanel { Margin = new Thickness(12) };
        var unrelated = new Button { Content = "Send" };
        unrelated.Click += (_, _) => throw new InvalidOperationException("Unrelated Send was clicked.");
        var submitted = new TextBox { IsReadOnly = true };
        AutomationProperties.SetAutomationId(submitted, "fixture-submitted");
        var group = new StackPanel();
        var draft = new TextBox { Text = FixturePlaceholder, AcceptsReturn = true };
        var send = new Button { Content = "Send", Visibility = Visibility.Collapsed };
        // Keep Voice visible after typing to verify that the coexisting Send wins.
        var voice = new Button { Content = "Start voice chat" };
        draft.TextChanged += (_, _) => send.Visibility =
            draft.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        send.Click += (_, _) =>
        {
            if (submitted.Text.Length > 0) throw new InvalidOperationException("Duplicate send.");
            submitted.Text = draft.Text;
            draft.Clear();
        };
        group.Children.Add(new Button { Content = "Composer options" });
        group.Children.Add(draft);
        group.Children.Add(voice);
        group.Children.Add(send);
        layout.Children.Add(unrelated);
        layout.Children.Add(submitted);
        layout.Children.Add(new GroupBox { Header = "Fixture composer area", Content = group });
        app.Run(new Window { Title = "AgentSync Composer Test Fixture", Width = 440, Height = 250, Content = layout });
    }

    private static void Check((bool Supported, string Detail) result, string name)
    {
        Require(result.Supported, $"{name}: {result.Detail}");
        Console.WriteLine($"PASS {name}: {result.Detail}");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
