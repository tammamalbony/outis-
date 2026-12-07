using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private WorkflowV2Client? workflowClient;
    private string? workflowClientOrigin;
    private readonly DispatcherTimer workflowTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly CancellationTokenSource workflowShutdown = new();
    private bool workflowBusy;
    private bool dispatchPauseBusy;
    private TextBlock? dispatchPauseStatus;
    private readonly HashSet<string> automaticPlanningAttempts = [];
    private readonly HashSet<string> chatGptLaunchAttempts = [];
    private bool workflowTestVisible;
    private bool WorkflowDashboardVisible => current == "Dashboard" || workflowTestVisible;
    private string? selectedWorkflowId;
    private long? selectedWorkflowVersion;
    private string? selectedWorkflowState;
    private string? monitoredWorkflow;
    private long? monitoredVersion;
    private DateTimeOffset monitoredSince;
    private bool inactivityInspected;
    private string? inactivityNotice;
    private bool pendingWorkflowControl;
    private Button? reconcileWorkflowControl;
    private TextBlock? workflowState;
    private ComboBox? workflowSelector;
    private TextBox? workflowDetail;
    private TextBlock? workflowTracking;
    private StackPanel? workflowStepDetails;
    private TextBlock? workflowRunnerStatus;
    private Panel? workflowOverview;
    private TextBlock? workflowOverviewCount;
    private bool workflowOverviewBusy;
    private readonly HashSet<string> expandedWorkflowStatus = [];
    private TextBox? workflowCommands;
    private Button? runWorkflowCommand;
    private Button? deleteWorkflow;
    private Button? runA0ActiveTask;
    private Button? reviewA0Round;
    private Button? runA0Closeout;
    private readonly List<Button> workflowActions = new();
    private bool updatingWorkflowSelector;

    private void InitializeWorkflowDashboard()
    {
        workflowTimer.Tick += async (_, _) =>
        {
            await Task.WhenAll(RefreshWorkflowsAsync(false), RefreshWorkflowOverviewAsync(), RefreshDesktopRepositoryTest());
        };
        Loaded += async (_, _) =>
        {
            workflowTimer.Start();
            await RefreshWorkflowsAsync(false);
        };
        Closed += (_, _) =>
        {
            workflowTimer.Stop();
            workflowShutdown.Cancel();
            workflowClient?.Dispose();
        };
    }

    private WorkflowV2Client GetWorkflowClient()
    {
        if (!Uri.TryCreate(serverEndpoint, UriKind.Absolute, out var uri))
            throw new IOException("Invalid local server origin.");
        if (workflowClient is not null && workflowClientOrigin == uri.AbsoluteUri) return workflowClient;
        workflowClient?.Dispose();
        workflowClient = null;
        workflowClientOrigin = null;
        selectedWorkflowId = null;
        selectedWorkflowVersion = null;
        workflowClient = new WorkflowV2Client(uri);
        workflowClientOrigin = uri.AbsoluteUri;
        return workflowClient;
    }

    private void ShowWorkflowDashboard(Panel? target = null)
    {
        target ??= Page;
        workflowActions.Clear();
        workflowState = Text("Connecting to the server…", 13, Ink, true);
        dispatchPauseStatus = Text("Checking dispatch status…", 13, Muted);
        var connection = new WrapPanel { Margin = new Thickness(0, 10, 0, 6) };
        connection.Children.Add(DashboardStatus("\uE968", "Server", workflowState));
        connection.Children.Add(DashboardStatus("\uE768", "Dispatch", dispatchPauseStatus));
        DashboardSection(target, "\uE80F", "Workflow dashboard", connection,
            DashboardAction("Refresh", "\uE72C", async () => await RefreshWorkflowsAsync(true)),
            DashboardAction("Pause all", "\uE769", async () => await SetGlobalDispatchPauseAsync(true)),
            DashboardAction("Resume all", "\uE768", async () => await SetGlobalDispatchPauseAsync(false), true));

        workflowOverview = new StackPanel();
        workflowOverview.Children.Add(Text("Waiting for workflow status…", 13, Muted));
        workflowOverviewCount = Text("", 12, Muted);
        DashboardSection(target, "\uE8A7", "All workflows and agents", Stack(workflowOverviewCount, workflowOverview));

        workflowSelector = new ComboBox { MinHeight = 32, DisplayMemberPath = "Label" };
        workflowSelector.SelectionChanged += async (_, _) =>
        {
            if (updatingWorkflowSelector) return;
            selectedWorkflowId = (workflowSelector.SelectedItem as WorkflowChoice)?.Id;
            selectedWorkflowVersion = null;
            SetWorkflowActions(false);
            await RefreshWorkflowsAsync(true);
        };
        var buttons = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var (label, operation, icon) in new[] { ("Pause", "PAUSE", "\uE769"), ("Resume", "RESUME", "\uE768"),
            ("Stop", "STOP", "\uE71A"), ("Recover", "RECOVER", "\uE777") })
        {
            var button = DashboardAction(label, icon, async () => await ControlSelectedWorkflowAsync(operation));
            button.Margin = new Thickness(0, 4, 6, 0);
            button.Tag = operation;
            if (operation == "RECOVER") button.ToolTip = "Move this workflow into recovery. Reconcile uncertain prompts before resuming.";
            workflowActions.Add(button);
            buttons.Children.Add(button);
        }
        deleteWorkflow = DashboardAction("Delete workflow", "\uE74D", async () => await DeleteSelectedWorkflowAsync());
        deleteWorkflow.ToolTip = "Delete a queued or ended workflow from the server.";
        buttons.Children.Add(deleteWorkflow);
        var advancedActions = new WrapPanel();
        runA0ActiveTask = DashboardAction("Plan active task", "\uE9D5", async () => await RunSelectedA0ActiveTaskAsync());
        reviewA0Round = DashboardAction("Review round", "\uE8F1", async () => await ReviewSelectedA0RoundAsync());
        runA0Closeout = DashboardAction("Repository closeout", "\uE8F4", async () => await RunSelectedA0CloseoutAsync());
        reconcileWorkflowControl = DashboardAction("Reconcile control", "\uE895", async () => await RetrySelectedControlAsync());
        advancedActions.Children.Add(runA0ActiveTask);
        advancedActions.Children.Add(reviewA0Round);
        advancedActions.Children.Add(runA0Closeout);
        advancedActions.Children.Add(reconcileWorkflowControl);
        workflowDetail = Input("", "Server workflow status", true);
        workflowDetail.IsReadOnly = true;
        workflowDetail.MaxHeight = 400;
        workflowTracking = Text("", 13, Ink);
        workflowTracking.LineHeight = 23;
        workflowTracking.Margin = new Thickness(0, 10, 0, 0);
        workflowStepDetails = new StackPanel();
        workflowStepDetails.Children.Add(Text("Waiting for a workflow snapshot…", 13, Muted));
        workflowRunnerStatus = Text("Runner update: none yet.", 13, Muted);
        var recovery = new WrapPanel();
        recovery.Children.Add(DashboardAction("Inspect existing coordinator", "\uE8B6", async () => await InspectExistingCoordinatorAsync()));
        recovery.Children.Add(DashboardAction("Copy recovery", "\uE8C8", async () => await RecoverCoordinatorAsync(false)));
        recovery.Children.Add(DashboardAction("Open recovery draft", "\uE8A7", async () => await RecoverCoordinatorAsync(true)));
        recovery.Children.Add(DashboardAction("Copy server status", "\uE8C8", () => Copy(workflowDetail.Text, "Copied current server snapshot.")));
        DashboardSection(target, "\uE8A9", "Selected workflow",
            Stack(workflowSelector, buttons, workflowTracking, DashboardExpander("Current step details", Stack(workflowRunnerStatus, workflowStepDetails)), DashboardExpander("Advanced controls", advancedActions),
                DashboardExpander("Recovery and server details", Stack(recovery, workflowDetail))));

        workflowCommands = Input("", "Pending command metadata", true);
        workflowCommands.IsReadOnly = true;
        workflowCommands.MaxHeight = 200;
        runWorkflowCommand = DashboardAction("Run queued action", "\uE768", async () => await RunSelectedProductionCommandAsync());
        DashboardSection(target, "\uE8EF", "Command queue",
            DashboardExpander("Show pending commands", workflowCommands), runWorkflowCommand);
        SetWorkflowActions(false);
        _ = RefreshWorkflowsAsync(true);
    }

    private sealed record WorkflowChoice(string Id, string Label);

    private void SetWorkflowActions(bool enabled)
    {
        if (deleteWorkflow is not null)
            deleteWorkflow.IsEnabled = enabled && !workflowBusy && !pendingWorkflowControl &&
                selectedWorkflowState is ("QUEUED" or "COMPLETED" or "FAILED" or "CANCELLED");
        foreach (var button in workflowActions)
            button.IsEnabled = enabled && !workflowBusy && !pendingWorkflowControl && ((string)button.Tag switch
            {
                "PAUSE" => selectedWorkflowState is "PREPARING_TASK_LIST" or "TASK_LIST_READY" or "INITIALIZING_A0" or "REPOSITORY_PREFLIGHT" or "EXECUTING_TASKS",
                "RESUME" => selectedWorkflowState is "PAUSED" or "RECOVERING",
                "STOP" => selectedWorkflowState is not null and not ("COMPLETED" or "CANCELLED" or "FAILED"),
                "RECOVER" => selectedWorkflowState is "PREPARING_TASK_LIST" or "INITIALIZING_A0" or "REPOSITORY_PREFLIGHT" or "EXECUTING_TASKS" or "REPOSITORY_CLOSEOUT",
                _ => false
            });
        if (reconcileWorkflowControl is not null)
            reconcileWorkflowControl.IsEnabled = enabled && !workflowBusy && pendingWorkflowControl;
        if (runA0ActiveTask is not null)
            runA0ActiveTask.IsEnabled = enabled && !workflowBusy && selectedWorkflowState == "EXECUTING_TASKS";
        if (reviewA0Round is not null)
            reviewA0Round.IsEnabled = enabled && !workflowBusy && selectedWorkflowState == "EXECUTING_TASKS";
        if (runA0Closeout is not null)
            runA0Closeout.IsEnabled = enabled && !workflowBusy && !pendingWorkflowControl && selectedWorkflowState == "REPOSITORY_CLOSEOUT";
    }

    private async Task<bool> RunWorkflowActionAsync(Func<WorkflowV2Client, Task> action, bool quiet = false)
    {
        if (workflowBusy || openingChat || workflowShutdown.IsCancellationRequested) return false;
        workflowBusy = true;
        if (workflowSelector is not null) workflowSelector.IsEnabled = false;
        SetWorkflowActions(false);
        try { await action(GetWorkflowClient()); return true; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Known local messages are bounded, never display raw server responses or credential contents.
            if (!quiet && !workflowShutdown.IsCancellationRequested)
                Feedback.Text = $"v2 operation unavailable ({error.GetType().Name}). Refresh and reconcile before retry.";
            return false;
        }
        finally
        {
            workflowBusy = false;
            if (workflowSelector is not null) workflowSelector.IsEnabled = true;
            SetWorkflowActions(false);
        }
    }

    private async Task RefreshWorkflowsAsync(bool visibleRefresh)
    {
        if (workflowBusy || workflowShutdown.IsCancellationRequested) return;
        selectedWorkflowVersion = null;
        selectedWorkflowState = null;
        pendingWorkflowControl = false;
        if (WorkflowDashboardVisible && workflowState is not null) workflowState.Text = "Refreshing server state…";
        var refreshed = await RunWorkflowActionAsync(async client =>
        {
            await client.EnsureRegisteredAsync(workflowShutdown.Token);
            await client.HeartbeatAsync(workflowShutdown.Token);
            try
            {
                var observation = await Task.Run(() => DesktopChatObservation.FromSignals(DesktopChatAdapter.Observe(), DesktopChatAdapter.ReadCurrentComposer()), workflowShutdown.Token);
                await client.ReportDetectorsAsync(observation, workflowShutdown.Token);
            }
            catch (Exception error) when (error is IOException or HttpRequestException or JsonException or InvalidOperationException)
            {
                // Detector telemetry is optional and must not interrupt workflow processing.
            }
            var pending = await client.CommandsAsync(workflowShutdown.Token);
            if (!pending.TryGetProperty("commands", out var commands) || commands.ValueKind != JsonValueKind.Array)
                throw new IOException("Command list contract unavailable.");
            if (WorkflowDashboardVisible && dispatchPauseStatus is not null)
                dispatchPauseStatus.Text = IsTrue(pending, "dispatchPaused") ? "All workflow dispatch paused" : "Workflow dispatch enabled";
            _ = RefreshWorkflowOverviewAsync();
            if (!dispatchPauseBusy && await TryStartCoordinatorAsync(client, commands))
            {
                pending = await client.CommandsAsync(workflowShutdown.Token);
                commands = pending.GetProperty("commands");
            }
            if (!WorkflowDashboardVisible) return;
            if (workflowState is not null) workflowState.Text = "Connected";
            var result = await client.WorkflowsAsync(workflowShutdown.Token);
            if (!WorkflowDashboardVisible) return;
            if (!result.TryGetProperty("workflows", out var rows) || rows.ValueKind != JsonValueKind.Array)
                throw new IOException("Workflow list contract unavailable.");
            SetQuickSearchWorkflowTitles(rows.EnumerateArray());
            var choices = new List<WorkflowChoice>();
            foreach (var row in rows.EnumerateArray())
            {
                var id = WorkflowV2Client.RequiredString(row, "workflowId");
                var state = row.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : "Unknown";
                var title = ReadText(row, "name") ?? id;
                choices.Add(new(id, $"{title} · {DashboardStateLabel(state)}"));
            }
            updatingWorkflowSelector = true;
            try
            {
                workflowSelector!.ItemsSource = choices;
                workflowSelector.SelectedItem = choices.FirstOrDefault(x => x.Id == selectedWorkflowId);
                if (workflowSelector.SelectedItem is null) workflowSelector.SelectedIndex = choices.Count > 0 ? 0 : -1;
                selectedWorkflowId = (workflowSelector.SelectedItem as WorkflowChoice)?.Id;
            }
            finally { updatingWorkflowSelector = false; }
            selectedWorkflowVersion = null;
            workflowDetail!.Text = "No workflow selected.";
            workflowTracking!.Text = "";
            if (workflowStepDetails is not null) ShowStepDetails("Current step: Select a workflow");
            if (selectedWorkflowId is { } idSelected)
            {
                var status = await client.StatusAsync(idSelected, workflowShutdown.Token);
                if (!WorkflowDashboardVisible || selectedWorkflowId != idSelected) return;
                var snapshot = status.TryGetProperty("workflow", out var item) ? item : status;
                if (WorkflowV2Client.RequiredString(snapshot, "workflowId") != idSelected)
                    throw new IOException("Workflow status correlation mismatch.");
                if ((snapshot.TryGetProperty("version", out var v) || snapshot.TryGetProperty("stateVersion", out v)) &&
                    v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var version) && version >= 0)
                    selectedWorkflowVersion = version;
                selectedWorkflowState = WorkflowV2Client.RequiredString(snapshot, "state");
                pendingWorkflowControl = client.ReadPendingControl(idSelected) is not null;
                workflowTracking!.Text = FormatWorkflowTracking(idSelected, snapshot);
                var signals = await Task.Run(DesktopChatAdapter.Observe, workflowShutdown.Token);
                if (!WorkflowDashboardVisible || selectedWorkflowId != idSelected) return;
                if (workflowStepDetails is not null) ShowStepDetails(WorkflowStepDetails.Describe(snapshot, commands, signals, openingChat), DateTimeOffset.Now);
                if (monitoredWorkflow != idSelected || monitoredVersion != selectedWorkflowVersion)
                {
                    monitoredWorkflow = idSelected;
                    monitoredVersion = selectedWorkflowVersion;
                    monitoredSince = DateTimeOffset.UtcNow;
                    inactivityInspected = false;
                    inactivityNotice = null;
                }
                else if (!inactivityInspected && selectedWorkflowVersion.HasValue &&
                    selectedWorkflowState == "PREPARING_TASK_LIST" && !IsTrue(pending, "dispatchPaused") &&
                    !pendingWorkflowControl && DateTimeOffset.UtcNow - monitoredSince >= TimeSpan.FromSeconds(30))
                {
                    inactivityInspected = true;
                    var planning = snapshot.TryGetProperty("agentTracking", out var tracking) && tracking.ValueKind == JsonValueKind.Array
                        ? tracking.EnumerateArray().FirstOrDefault(agent => ReadText(agent, "slot") == "PLANNING") : default;
                    var promptState = ReadText(planning, "promptState");
                    var observed = await Task.Run(DesktopChatAdapter.Observe, workflowShutdown.Token);
                    if (promptState == "PREPARED")
                    {
                        inactivityNotice = "Coordinator initialization is prepared but not recorded as sent. Preserve any existing draft, open a fresh empty Codex chat, then use Run queued action. Do not send the prompt manually.";
                    }
                    else if (observed.Window != "Detected" || observed.Controls.GetValueOrDefault("Stop") != "Not detected")
                    {
                        inactivityNotice = "Inactivity check: ChatGPT is generating or unavailable; waiting without sending.";
                        inactivityInspected = false;
                        monitoredSince = DateTimeOffset.UtcNow;
                    }
                    else
                    {
                        try
                        {
                            var runner = new ProductionConversationRunner(client, _ => Task.CompletedTask, workflowShutdown.Token);
                            await runner.InspectCoordinatorRecoveryAsync(idSelected);
                            inactivityNotice = "Inactivity check: submitted message and reply verified. Ownership reconciliation is required; no prompt was resent.";
                        }
                        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException)
                        {
                            inactivityNotice = "Inactivity check paused: " + error.Message;
                        }
                    }
                }
                if (inactivityNotice is not null) workflowTracking.Text += "\n" + inactivityNotice;
                workflowDetail.Text = (pendingWorkflowControl ? "Unresolved control request. Reconcile before issuing another.\n" : "") + JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
            }
            // Show metadata only; prompt bodies and TODO contents are not displayed in the queue.
            workflowCommands!.Text = JsonSerializer.Serialize(commands.EnumerateArray().Select(command =>
                command.EnumerateObject().Where(field => field.Name is "commandId" or "workflowId" or "kind" or "type" or "state" or "agentId" or "conversationId" or "acknowledged" or "dispatchAllowed" or "reclaimable")
                    .ToDictionary(field => field.Name, field => field.Value)).ToArray(),
                new JsonSerializerOptions { WriteIndented = true });
        }, quiet: !visibleRefresh && !WorkflowDashboardVisible);
        if (WorkflowDashboardVisible)
        {
            if (!refreshed)
            {
                selectedWorkflowVersion = null;
                selectedWorkflowState = null;
                if (workflowState is not null) workflowState.Text = "Unavailable · snapshots may be stale";
                if (workflowStepDetails is not null) ShowStepDetails("Attention: Status unavailable. Refresh before relying on step details.");
            }
            SetWorkflowActions(refreshed && selectedWorkflowVersion.HasValue);
        }
    }

    private async Task SetGlobalDispatchPauseAsync(bool paused)
    {
        if (dispatchPauseBusy || workflowShutdown.IsCancellationRequested) return;
        dispatchPauseBusy = true;
        try
        {
            var client = GetWorkflowClient();
            if (!client.Registered && workflowBusy) return;
            await client.EnsureRegisteredAsync(workflowShutdown.Token);
            await client.CallAsync("dispatch_pause", new { paused }, workflowShutdown.Token);
            if (!paused) automaticPlanningAttempts.Clear();
            if (dispatchPauseStatus is not null)
                dispatchPauseStatus.Text = paused ? "All workflow dispatch paused" : "Workflow dispatch enabled";
            Feedback.Text = paused ? "All new workflow dispatch paused." : "Workflow dispatch resumed.";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!workflowShutdown.IsCancellationRequested)
                Feedback.Text = $"Could not change dispatch status ({error.GetType().Name}).";
        }
        finally { dispatchPauseBusy = false; }
        await RefreshWorkflowsAsync(true);
    }

    private async Task InspectExistingCoordinatorAsync()
    {
        if (selectedWorkflowId is not { } workflowId) return;
        await RunWorkflowActionAsync(async client =>
        {
            if (openingChat) throw new IOException("Another chat operation is active.");
            openingChat = true;
            try
            {
                var runner = new ProductionConversationRunner(client, _ => Task.CompletedTask, workflowShutdown.Token);
                var inspection = await runner.InspectCoordinatorRecoveryAsync(workflowId);
                Copy(inspection, "Coordinator inspection copied. Ownership recovery is still required.");
            }
            finally { openingChat = false; }
        });
    }

    private async Task RecoverCoordinatorAsync(bool draft)
    {
        if (selectedWorkflowId is not { } workflowId) return;
        await RunWorkflowActionAsync(async client =>
        {
            openingChat = draft;
            try
            {
                var runner = new ProductionConversationRunner(client, _ => Task.CompletedTask, workflowShutdown.Token);
                var recovery = await runner.BuildCoordinatorRecoveryAsync(workflowId);
                Copy(recovery, "Coordinator recovery context copied.");
                if (!draft) return;
                var opened = await Task.Run(DesktopChatAdapter.OpenNewChat, workflowShutdown.Token);
                if (!opened.StartsWith("New Chat requested", StringComparison.Ordinal))
                {
                    Feedback.Text = opened + " Recovery context is on the clipboard.";
                    return;
                }
                var check = await DesktopChatService.Check(() => DesktopChatService.CheckNewView(requireKnownWorkspace: false),
                    TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(500), null, workflowShutdown.Token);
                if (check is not { Ready: true })
                {
                    Feedback.Text = "Fresh composer could not be verified. Recovery context is on the clipboard.";
                    return;
                }
                var entered = await Task.Run(() => DesktopChatAdapter.EditDraft(recovery, false), workflowShutdown.Token);
                Feedback.Text = entered.Supported ? "Coordinator recovery draft is ready." : entered.Detail;
            }
            finally { if (draft) openingChat = false; }
        });
    }

    private async Task DeleteSelectedWorkflowAsync()
    {
        if (workflowBusy || selectedWorkflowId is not { } id || selectedWorkflowVersion is not { } version) return;
        var label = (workflowSelector?.SelectedItem as WorkflowChoice)?.Label ?? id;
        if (MessageBox.Show(this, $"Permanently delete “{label}” (workflow {id}) and its server history? ChatGPT conversations and GitHub work are kept.",
            "Delete workflow", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await RunWorkflowActionAsync(async client =>
        {
            var result = await client.CallAsync("delete_workflow", new
            {
                workflowId = id, expectedVersion = version, idempotencyKey = Guid.NewGuid().ToString("N")
            }, workflowShutdown.Token);
            if (!IsTrue(result, "deleted")) throw new IOException("The server did not confirm deletion.");
            selectedWorkflowId = null;
            expandedWorkflowStatus.Remove(id);
            Feedback.Text = "Workflow deleted.";
        });
        await RefreshWorkflowsAsync(true);
    }

    private async Task ControlSelectedWorkflowAsync(string action)
    {
        if (workflowBusy || selectedWorkflowId is not { } id || selectedWorkflowVersion is not { } version) return;
        if (action == "STOP" && MessageBox.Show(this, "Stop only this workflow? In-flight and uncertain work remain recorded.",
            "Stop workflow", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (action == "RECOVER" && MessageBox.Show(this,
            "Move this workflow into RECOVERING? This does not resend prompts or clear uncertainty. Inspect and reconcile every pending prompt, then use Resume only after the server confirms recovery prerequisites.",
            "Recover workflow", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        selectedWorkflowVersion = null;
        await RunWorkflowActionAsync(async client =>
        {
            await client.ControlAsync(id, action, version, workflowShutdown.Token);
            Feedback.Text = $"{action} accepted by server. Refreshing state.";
        });
        await RefreshWorkflowsAsync(true);
    }
    private async Task RetrySelectedControlAsync()
    {
        if (workflowBusy || selectedWorkflowId is not { } id || !pendingWorkflowControl) return;
        selectedWorkflowVersion = null;
        await RunWorkflowActionAsync(async client =>
        {
            await client.RetryControlAsync(id, workflowShutdown.Token);
            Feedback.Text = "Pending control acknowledged by server.";
        });
        await RefreshWorkflowsAsync(true);
    }

    private async Task RefreshWorkflowOverviewAsync()
    {
        if (workflowOverviewBusy || !WorkflowDashboardVisible || workflowOverview is not { } overview ||
            workflowClient is not { Registered: true } client || workflowShutdown.IsCancellationRequested) return;
        workflowOverviewBusy = true;
        try
        {
            var result = await client.WorkflowsAsync(workflowShutdown.Token);
            if (!WorkflowDashboardVisible || workflowOverview != overview || workflowClient != client) return;
            var rows = result.GetProperty("workflows").EnumerateArray().ToArray();
            if (workflowOverviewCount is not null)
            {
                var running = rows.Count(row => ReadText(row, "state") == "EXECUTING_TASKS");
                var completed = rows.Count(row => ReadText(row, "state") == "COMPLETED");
                workflowOverviewCount.Text = $"{rows.Length} total  ·  {running} executing  ·  {completed} complete";
            }
            var fingerprint = result.GetProperty("workflows").GetRawText();
            if (overview.Tag is string previous && previous == fingerprint) return;
            overview.Tag = fingerprint;
            overview.Children.Clear();
            foreach (var row in rows) overview.Children.Add(BuildWorkflowCard(row));
            if (rows.Length == 0) overview.Children.Add(Text("No workflows have been submitted.", 13, Muted));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (WorkflowDashboardVisible && workflowOverview == overview && !workflowShutdown.IsCancellationRequested)
            {
                overview.Tag = null;
                if (workflowOverviewCount is not null) workflowOverviewCount.Text = "";
                overview.Children.Clear();
                overview.Children.Add(Text("Workflow status unavailable.", 13, Muted));
            }
        }
        finally { workflowOverviewBusy = false; }
    }

    private void ShowStepDetails(string details, DateTimeOffset? observedAt = null)
    {
        if (workflowStepDetails is not { } target) return;
        target.Children.Clear();
        var lines = details.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()).ToArray();
        var heading = lines.FirstOrDefault(line => line.StartsWith("Current step:", StringComparison.Ordinal));
        if (heading is not null)
        {
            var title = Text(heading["Current step:".Length..].Trim(), 15, Ink, true);
            title.Margin = new Thickness(0, 3, 0, 8);
            target.Children.Add(Stack(DashboardCaption("\uE768", "CURRENT STEP", DashboardAccent, 12), title));
        }
        if (observedAt is { } time)
        {
            var timestamp = Text($"Last checked: {time:HH:mm:ss}", 11, Muted);
            timestamp.Margin = new Thickness(0, 0, 0, 8);
            target.Children.Add(timestamp);
        }
        foreach (var line in lines.Where(line => line.StartsWith("Attention:", StringComparison.Ordinal)))
            target.Children.Add(StepDetailRow("\uE7BA", "Needs attention", line["Attention:".Length..].Trim(), "#EDBA66"));
        foreach (var line in lines.Where(line => !line.StartsWith("Current step:", StringComparison.Ordinal) &&
            !line.StartsWith("Attention:", StringComparison.Ordinal) && !line.StartsWith("Unknown or missing", StringComparison.Ordinal)))
        {
            var separator = line.IndexOf(':');
            if (separator <= 0) { target.Children.Add(Text(line, 12, Muted)); continue; }
            var label = line[..separator];
            var icon = label switch
            {
                "Runner" => "\uE768", "Server" => "\uE968", "Command" => "\uE8EF",
                "Coordinator chat registered" => "\uE8BD", "Desktop indicators" => "\uE9D9",
                "Detection" => "\uE8B6", "Validation" => "\uE73E", "Confirmation" => "\uE73E",
                _ => "\uE946"
            };
            target.Children.Add(StepDetailRow(icon, label, line[(separator + 1)..].Trim(), "#A9CBFF"));
        }
        target.Children.Add(Text("Unknown means the app cannot confirm that signal yet.", 11, Muted));
    }

    private static UIElement StepDetailRow(string icon, string label, string value, string color)
    {
        var panel = new DockPanel { Margin = new Thickness(0, 0, 0, 6), LastChildFill = true };
        var glyph = DashboardIcon(icon, ColorBrush(color), 16);
        glyph.Width = 26;
        DockPanel.SetDock(glyph, Dock.Left);
        panel.Children.Add(glyph);
        var content = new StackPanel();
        content.Children.Add(Text(label, 12, Ink, true));
        content.Children.Add(Text(value, 12, Muted));
        panel.Children.Add(content);
        return panel;
    }

    private static string FormatWorkflowTracking(string id, JsonElement snapshot)
    {
        var active = ReadText(snapshot, "activeTaskId");
        var title = ReadText(snapshot, "name") ?? id;
        var percent = snapshot.TryGetProperty("progressPercent", out var value) && value.TryGetInt32(out var progress)
            ? $"{progress}% complete" : "Progress unavailable";
        var lines = new List<string>
        {
            $"{title} | {percent}",
            $"Workflow ID  {id}",
            $"Chrome profile  {ReadText(snapshot, "chromeProfile") ?? "Unknown"}",
            $"Extension installation  {ReadText(snapshot, "extensionInstallation") ?? "Unknown"}",
            $"Coordinator  {ReadText(snapshot, "coordinatorChat") ?? "Awaiting chat registration"}"
        };
        if (snapshot.TryGetProperty("repositorySetup", out var setup) && setup.ValueKind == JsonValueKind.Object)
            lines.Add($"Verified pull request  {ReadText(setup, "pullRequestUrl")} | {ReadText(setup, "headBranch")}");
        if (snapshot.TryGetProperty("coordinatorCloseoutPending", out var closeout) && closeout.ValueKind == JsonValueKind.True)
        {
            lines.Add("Final repository approval required. Inspect the repository and all task evidence before using the local operator command.");
            lines.Add($"Final task ID  {ReadText(snapshot, "finalTaskId")}");
            lines.Add($"Workflow version  {snapshot.GetProperty("version").GetInt64()}");
            lines.Add($"Cleanup policy  {ReadText(snapshot, "cleanupPolicy")}");
            lines.Add("See docs/PENDING-TESTS.md for approve-coordinator-closeout.");
        }
        if (snapshot.TryGetProperty("a0Inbox", out var inbox) && inbox.ValueKind == JsonValueKind.Array)
            foreach (var message in inbox.EnumerateArray())
                lines.Add($"A0 inbox  {ReadText(message, "type")} | {ReadText(message, "summary")}");
        if (snapshot.TryGetProperty("cleanup", out var cleanup) && cleanup.ValueKind == JsonValueKind.Array)
            foreach (var item in cleanup.EnumerateArray())
                lines.Add($"Chat cleanup  {DashboardStateLabel(ReadText(item, "operation"))} | {DashboardStateLabel(ReadText(item, "state"))} | {ReadText(item, "conversationId")}");
        if (snapshot.TryGetProperty("tasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
        {
            var position = 0;
            foreach (var task in tasks.EnumerateArray())
            {
                var current = ReadText(task, "taskId") == active ? " (current)" : "";
                lines.Add($"{++position}. {ReadText(task, "title")} | {DashboardStateLabel(ReadText(task, "state"))}{current}");
            }
            if (position == 0) lines.Add("Awaiting task list");
        }
        return string.Join(Environment.NewLine, lines);
    }

    private async Task RunSelectedProductionCommandAsync()
    {
        if (workflowBusy || selectedWorkflowId is not { } selected) return;
        await RunWorkflowActionAsync(async client =>
        {
            var queued = await client.CommandsAsync(workflowShutdown.Token);
            if (!queued.TryGetProperty("commands", out var commands) || commands.ValueKind != JsonValueKind.Array)
                throw new IOException("Command list contract unavailable.");
            var command = commands.EnumerateArray().FirstOrDefault(item =>
                item.TryGetProperty("workflowId", out var workflow) && workflow.ValueKind == JsonValueKind.String && workflow.GetString() == selected &&
                (item.TryGetProperty("dispatchAllowed", out var allowed) && allowed.ValueKind == JsonValueKind.True ||
                 item.TryGetProperty("reclaimable", out var reclaimable) && reclaimable.ValueKind == JsonValueKind.True));
            if (command.ValueKind != JsonValueKind.Object)
            {
                Feedback.Text = "No dispatchable Desktop planning, A0, or archive command is available.";
                return;
            }
            if (command.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String &&
                kind.GetString() is not ("PREPARE_TASK_LIST" or "COORDINATOR_REPOSITORY_SETUP" or "COORDINATOR_A0_REPORT" or "PLANNING_DECISION" or "USER_DECISION_REQUIRED" or "EXECUTION_DECISION" or "INITIALIZE_A0" or "CLEANUP_CONVERSATION" or "DESKTOP_A0_PLAN" or "DESKTOP_A0_REVIEW" or "DESKTOP_A0_CLOSEOUT"))
            {
                Feedback.Text = "This Desktop runner does not own the queued command. It was left unacknowledged.";
                return;
            }
            await RunProductionCommandAsync(client, command);
        });
        await RefreshWorkflowsAsync(true);
    }

    private async Task<bool> TryStartCoordinatorAsync(WorkflowV2Client client, JsonElement commands)
    {
        var command = commands.EnumerateArray().FirstOrDefault(item =>
            IsTrue(item, "automaticDispatch") &&
            ReadText(item, "commandId") is not null && !automaticPlanningAttempts.Contains(AutomaticAttemptKey(item)) &&
            (IsTrue(item, "dispatchAllowed") || IsTrue(item, "reclaimable")));
        if (command.ValueKind != JsonValueKind.Object || openingChat || workflowShutdown.IsCancellationRequested)
            return false;

        var commandId = WorkflowV2Client.RequiredString(command, "commandId");
        if (!await Task.Run(DesktopChatAdapter.HasSingleWindow, workflowShutdown.Token))
        {
            if (!openingChat && chatGptLaunchAttempts.Add(commandId) && await Task.Run(DesktopChatAdapter.LaunchIfClosed))
                Feedback.Text = "Opening ChatGPT Desktop to start the queued TODO.";
            return false;
        }
        if (openingChat || workflowShutdown.IsCancellationRequested) return false;

        automaticPlanningAttempts.Add(AutomaticAttemptKey(command));
        await RunProductionCommandAsync(client, command);
        return true;
    }

    private static string AutomaticAttemptKey(JsonElement command)
    {
        var id = WorkflowV2Client.RequiredString(command, "commandId");
        return command.TryGetProperty("payload", out var payload) && payload.ValueKind == JsonValueKind.Object &&
            payload.TryGetProperty("dispatchAttempt", out var attempt) && attempt.TryGetInt32(out var number)
            ? $"{id}:{number}" : id;
    }

    private static bool IsTrue(JsonElement value, string property) =>
        value.TryGetProperty(property, out var flag) && flag.ValueKind == JsonValueKind.True;

    private async Task RunProductionCommandAsync(WorkflowV2Client client, JsonElement command)
    {
        openingChat = true;
        try
        {
            if (IsTrue(command, "reclaimable"))
            {
                var workflowId = WorkflowV2Client.RequiredString(command, "workflowId");
                var commandId = WorkflowV2Client.RequiredString(command, "commandId");
                var status = await client.StatusAsync(workflowId, workflowShutdown.Token);
                await client.CallAsync("claim_initialization", new
                {
                    workflowId, commandId, expectedVersion = status.GetProperty("version").GetInt64(),
                    idempotencyKey = Guid.NewGuid().ToString()
                }, workflowShutdown.Token);
                var refreshed = await client.CommandsAsync(workflowShutdown.Token);
                command = refreshed.GetProperty("commands").EnumerateArray().FirstOrDefault(item =>
                    WorkflowV2Client.RequiredString(item, "commandId") == commandId);
                if (command.ValueKind != JsonValueKind.Object)
                    throw new IOException("The reclaimed command is no longer queued.");
            }
            var runner = new ProductionConversationRunner(client, status =>
            {
                if (!workflowShutdown.IsCancellationRequested) Feedback.Text = status;
                if (!workflowShutdown.IsCancellationRequested && workflowRunnerStatus is not null &&
                    ReadText(command, "workflowId") == selectedWorkflowId)
                    workflowRunnerStatus.Text = "Runner update: " + status;
                return Task.CompletedTask;
            }, workflowShutdown.Token);
            await runner.RunCommandAsync(command);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!workflowShutdown.IsCancellationRequested)
                Feedback.Text = $"Workflow paused: {error.Message}";
        }
        finally { openingChat = false; }
    }

    private async Task RunSelectedA0ActiveTaskAsync()
    {
        if (workflowBusy || selectedWorkflowId is not { } selected || selectedWorkflowState != "EXECUTING_TASKS") return;
        await RunWorkflowActionAsync(async client =>
        {
            var runner = new ProductionConversationRunner(client, async status =>
            {
                if (!workflowShutdown.IsCancellationRequested) Feedback.Text = status;
                await Task.CompletedTask;
            }, workflowShutdown.Token);
            try { await runner.RunA0ActiveTaskPlanAsync(selected); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Feedback.Text = $"A0 paused safely: {error.Message}";
            }
        });
        await RefreshWorkflowsAsync(true);
    }

    private async Task RunSelectedA0CloseoutAsync()
    {
        if (workflowBusy || pendingWorkflowControl || selectedWorkflowId is not { } selected ||
            selectedWorkflowState != "REPOSITORY_CLOSEOUT") return;
        await RunWorkflowActionAsync(async client =>
        {
            var runner = new ProductionConversationRunner(client, status =>
            {
                if (!workflowShutdown.IsCancellationRequested) Feedback.Text = status;
                return Task.CompletedTask;
            }, workflowShutdown.Token);
            try { await runner.RunA0RepositoryCloseoutAsync(selected); }
            catch (Exception error) when (error is IOException or JsonException)
            {
                Feedback.Text = $"A0 closeout paused: {error.Message}";
            }
        });
        await RefreshWorkflowsAsync(true);
    }

    private async Task ReviewSelectedA0RoundAsync()
    {
        if (workflowBusy || selectedWorkflowId is not { } selected || selectedWorkflowState != "EXECUTING_TASKS") return;
        await RunWorkflowActionAsync(async client =>
        {
            var runner = new ProductionConversationRunner(client, async status =>
            {
                if (!workflowShutdown.IsCancellationRequested) Feedback.Text = status;
                await Task.CompletedTask;
            }, workflowShutdown.Token);
            try { await runner.RunA0RoundReviewAsync(selected); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Feedback.Text = $"A0 review paused safely: {error.Message}";
            }
        });
        await RefreshWorkflowsAsync(true);
    }
}
