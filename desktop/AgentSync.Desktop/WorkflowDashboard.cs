using System.IO;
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
    private bool pendingWorkflowControl;
    private Button? reconcileWorkflowControl;
    private TextBlock? workflowState;
    private ComboBox? workflowSelector;
    private TextBox? workflowDetail;
    private TextBlock? workflowTracking;
    private Panel? workflowOverview;
    private bool workflowOverviewBusy;
    private readonly HashSet<string> expandedWorkflowStatus = [];
    private TextBox? workflowCommands;
    private Button? runWorkflowCommand;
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
        workflowState = Text("Loading v2 workflow state…", 14, Muted);
        dispatchPauseStatus = Text("Checking dispatch status…", 13, Muted);
        Section(target, "Workflow connection", Stack(workflowState, dispatchPauseStatus),
            Action("Refresh", async () => await RefreshWorkflowsAsync(true)),
            Action("Pause all workflows", async () => await SetGlobalDispatchPauseAsync(true)),
            Action("Resume all workflows", async () => await SetGlobalDispatchPauseAsync(false)));

        workflowOverview = new StackPanel();
        Section(target, "All workflow and agent status", workflowOverview);

        workflowSelector = new ComboBox { MinHeight = 32, DisplayMemberPath = "Label" };
        workflowSelector.SelectionChanged += async (_, _) =>
        {
            if (updatingWorkflowSelector) return;
            selectedWorkflowId = (workflowSelector.SelectedItem as WorkflowChoice)?.Id;
            selectedWorkflowVersion = null;
            SetWorkflowActions(false);
            await RefreshWorkflowsAsync(true);
        };
        var buttons = new WrapPanel();
        foreach (var (label, operation) in new[] { ("Pause", "PAUSE"), ("Resume", "RESUME"),
            ("Stop", "STOP"), ("Recover", "RECOVER") })
        {
            var button = Action(label, async () => await ControlSelectedWorkflowAsync(operation));
            button.Margin = new Thickness(0, 4, 6, 0);
            button.Tag = operation;
            if (operation == "RECOVER") button.ToolTip = "Move this workflow into recovery. Reconcile uncertain prompts before resuming.";
            workflowActions.Add(button);
            buttons.Children.Add(button);
        }
        runA0ActiveTask = Action("Plan active task (A0)", async () => await RunSelectedA0ActiveTaskAsync());
        runA0ActiveTask.Margin = new Thickness(0, 4, 6, 0);
        buttons.Children.Add(runA0ActiveTask);
        reviewA0Round = Action("Review round (A0)", async () => await ReviewSelectedA0RoundAsync());
        reviewA0Round.Margin = new Thickness(0, 4, 6, 0);
        buttons.Children.Add(reviewA0Round);
        runA0Closeout = Action("Collect repository closeout (A0)", async () => await RunSelectedA0CloseoutAsync());
        runA0Closeout.Margin = new Thickness(0, 4, 6, 0);
        buttons.Children.Add(runA0Closeout);
        reconcileWorkflowControl = Action("Reconcile pending control", async () => await RetrySelectedControlAsync());
        buttons.Children.Add(reconcileWorkflowControl);
        workflowDetail = Input("", "Server workflow status", true);
        workflowDetail.IsReadOnly = true;
        workflowDetail.MaxHeight = 400;
        workflowTracking = Text("", 13, Ink);
        var serverDetails = new Expander { Header = "Server details", Content = workflowDetail, Foreground = Ink };
        Section(target, "Workflows", Stack(workflowSelector, workflowTracking, buttons, serverDetails),
            Action("Copy status", () => Copy(workflowDetail.Text, "Copied current server snapshot.")),
            Action("Copy coordinator recovery", async () => await RecoverCoordinatorAsync(false)),
            Action("Open coordinator recovery draft", async () => await RecoverCoordinatorAsync(true)));
        workflowCommands = Input("", "Pending command metadata", true);
        workflowCommands.IsReadOnly = true;
        workflowCommands.MaxHeight = 260;
        runWorkflowCommand = Action("Run queued action", async () => await RunSelectedProductionCommandAsync());
        Section(target, "Owned command queue", Stack(Text("Planning and A0 use a bounded production runner with exact-title checks and durable prompt journals. Worker assignments remain extension-owned; uncertain or unsupported operations pause without retry.", 12, Muted), workflowCommands, runWorkflowCommand));
        SetWorkflowActions(false);
        _ = RefreshWorkflowsAsync(true);
    }

    private sealed record WorkflowChoice(string Id, string Label);

    private void SetWorkflowActions(bool enabled)
    {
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
            var choices = new List<WorkflowChoice>();
            foreach (var row in rows.EnumerateArray())
            {
                var id = WorkflowV2Client.RequiredString(row, "workflowId");
                var state = row.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : "Unknown";
                var title = ReadText(row, "name") ?? id;
                choices.Add(new(id, $"{title} · {state}"));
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
                var check = await DesktopChatService.Check(() => DesktopChatService.CheckNewView(),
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
            var rows = result.GetProperty("workflows").EnumerateArray();
            overview.Children.Clear();
            foreach (var row in rows)
            {
                var id = WorkflowV2Client.RequiredString(row, "workflowId");
                var title = ReadText(row, "name") ?? id;
                var state = ReadText(row, "state");
                var progress = row.GetProperty("progressPercent").GetInt32();
                var expand = new Expander { Header = $"{title} | {state} | {progress}%", Foreground = Ink,
                    Content = Text($"{id}{Environment.NewLine}{FormatAgentTracking(row)}", 13, Ink),
                    IsExpanded = expandedWorkflowStatus.Contains(id) };
                expand.Expanded += (_, _) => expandedWorkflowStatus.Add(id);
                expand.Collapsed += (_, _) => expandedWorkflowStatus.Remove(id);
                overview.Children.Add(expand);
            }
            if (overview.Children.Count == 0) overview.Children.Add(Text("No workflows registered.", 13, Muted));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (WorkflowDashboardVisible && workflowOverview == overview && !workflowShutdown.IsCancellationRequested)
            {
                overview.Children.Clear();
                overview.Children.Add(Text("Workflow status unavailable.", 13, Muted));
            }
        }
        finally { workflowOverviewBusy = false; }
    }

    private static string FormatAgentTracking(JsonElement workflow)
    {
        if (!workflow.TryGetProperty("agentTracking", out var agents) || agents.ValueKind != JsonValueKind.Array)
            return "Agent status unavailable";
        var lines = new List<string>();
        foreach (var agent in agents.EnumerateArray())
        {
            var slot = ReadText(agent, "slot");
            var label = slot == "PLANNING" ? "Coordinator" : slot;
            var state = ReadText(agent, "state");
            var detail = ReadText(agent, "assignment") == "NOT_REQUIRED" ? "Skipped this pass" :
                ReadText(agent, "outcome") ?? ReadText(agent, "promptState") ?? state;
            var contact = state == "NOT_INITIALIZED" ? "" : IsTrue(agent, "connected") ? " | Connected" : " | Offline";
            lines.Add($"{label}  {detail}{contact}");
        }
        return string.Join(Environment.NewLine, lines);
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
        if (snapshot.TryGetProperty("a0Inbox", out var inbox) && inbox.ValueKind == JsonValueKind.Array)
            foreach (var message in inbox.EnumerateArray())
                lines.Add($"A0 inbox  {ReadText(message, "type")} | {ReadText(message, "summary")}");
        if (snapshot.TryGetProperty("tasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
        {
            var position = 0;
            foreach (var task in tasks.EnumerateArray())
            {
                var current = ReadText(task, "taskId") == active ? " (current)" : "";
                lines.Add($"{++position}. {ReadText(task, "title")} | {ReadText(task, "state")}{current}");
            }
            if (position == 0) lines.Add("Awaiting task list");
        }
        lines.Add(FormatAgentTracking(snapshot));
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
                kind.GetString() is not ("PREPARE_TASK_LIST" or "COORDINATOR_REPOSITORY_SETUP" or "COORDINATOR_A0_REPORT" or "PLANNING_DECISION" or "USER_DECISION_REQUIRED" or "EXECUTION_DECISION" or "INITIALIZE_A0" or "CLEANUP_CONVERSATION"))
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
            ReadText(item, "kind") is ("PREPARE_TASK_LIST" or "COORDINATOR_REPOSITORY_SETUP" or "COORDINATOR_A0_REPORT") &&
            ReadText(item, "commandId") is { } id && !automaticPlanningAttempts.Contains(id) &&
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

        automaticPlanningAttempts.Add(commandId);
        await RunProductionCommandAsync(client, command);
        return true;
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
