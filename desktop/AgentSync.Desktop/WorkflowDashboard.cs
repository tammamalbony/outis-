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
    private readonly DispatcherTimer detectorTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool detectorReportBusy;
    private readonly CancellationTokenSource workflowShutdown = new();
    private bool workflowBusy;
    private readonly HashSet<string> automaticPlanningAttempts = [];
    private readonly HashSet<string> chatGptLaunchAttempts = [];
    private bool WorkflowDashboardVisible => current == "Dashboard";
    private string? selectedWorkflowId;
    private long? selectedWorkflowVersion;
    private string? selectedWorkflowState;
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
    private bool updatingWorkflowSelector;

    private void InitializeWorkflowDashboard()
    {
        workflowTimer.Tick += async (_, _) =>
        {
            await Task.WhenAll(RefreshWorkflowsAsync(false), RefreshWorkflowOverviewAsync(), RefreshDesktopRepositoryTest());
        };
        detectorTimer.Tick += async (_, _) => await ReportDesktopDetectorsAsync();
        Loaded += async (_, _) =>
        {
            workflowTimer.Start();
            await RefreshWorkflowsAsync(false);
            detectorTimer.Start();
            await ReportDesktopDetectorsAsync();
        };
        Closed += (_, _) =>
        {
            workflowTimer.Stop();
            detectorTimer.Stop();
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
        workflowState = Text("Connecting to the server…", 13, Ink, true);
        var connection = new WrapPanel { Margin = new Thickness(0, 10, 0, 6) };
        connection.Children.Add(DashboardStatus("\uE968", "Server", workflowState));
        connection.Children.Add(Text("Workflow decisions and recovery are managed from the server dashboard.", 12, Muted));
        DashboardSection(target, "\uE80F", "Workflow dashboard", connection,
            DashboardAction("Refresh", "\uE72C", async () => await RefreshWorkflowsAsync(true)));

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
            await RefreshWorkflowsAsync(true);
        };
        workflowDetail = Input("", "Server workflow status", true);
        workflowDetail.IsReadOnly = true;
        workflowDetail.MaxHeight = 400;
        workflowTracking = Text("", 13, Ink);
        workflowTracking.LineHeight = 23;
        workflowTracking.Margin = new Thickness(0, 10, 0, 0);
        workflowStepDetails = new StackPanel();
        workflowStepDetails.Children.Add(Text("Waiting for a workflow snapshot…", 13, Muted));
        workflowRunnerStatus = Text("Runner update: none yet.", 13, Muted);
        var details = new WrapPanel();
        details.Children.Add(DashboardAction("Copy server status", "\uE8C8", () => Copy(workflowDetail.Text, "Copied current server snapshot.")));
        DashboardSection(target, "\uE8A9", "Selected workflow",
            Stack(workflowSelector, workflowTracking, DashboardExpander("Current step details", Stack(workflowRunnerStatus, workflowStepDetails)),
                DashboardExpander("Server details", Stack(details, workflowDetail))));

        workflowCommands = Input("", "Pending command metadata", true);
        workflowCommands.IsReadOnly = true;
        workflowCommands.MaxHeight = 200;
        DashboardSection(target, "\uE8EF", "Command queue",
            DashboardExpander("Show pending commands", workflowCommands));
        _ = RefreshWorkflowsAsync(true);
    }

    private sealed record WorkflowChoice(string Id, string Label);

    private async Task<bool> RunWorkflowActionAsync(Func<WorkflowV2Client, Task> action, bool quiet = false)
    {
        if (workflowBusy || openingChat || workflowShutdown.IsCancellationRequested) return false;
        workflowBusy = true;
        if (workflowSelector is not null) workflowSelector.IsEnabled = false;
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
        }
    }

    private async Task RefreshWorkflowsAsync(bool visibleRefresh)
    {
        if (workflowBusy || workflowShutdown.IsCancellationRequested) return;
        selectedWorkflowVersion = null;
        selectedWorkflowState = null;
        if (WorkflowDashboardVisible && workflowState is not null) workflowState.Text = "Refreshing server state…";
        var refreshed = await RunWorkflowActionAsync(async client =>
        {
            await client.EnsureRegisteredAsync(workflowShutdown.Token);
            await client.HeartbeatAsync(workflowShutdown.Token);
            var pending = await client.CommandsAsync(workflowShutdown.Token);
            if (!pending.TryGetProperty("commands", out var commands) || commands.ValueKind != JsonValueKind.Array)
                throw new IOException("Command list contract unavailable.");
            _ = RefreshWorkflowOverviewAsync();
            if (await TryStartCoordinatorAsync(client, commands))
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
                workflowTracking!.Text = FormatWorkflowTracking(idSelected, snapshot);
                var signals = await Task.Run(DesktopChatAdapter.Observe, workflowShutdown.Token);
                if (!WorkflowDashboardVisible || selectedWorkflowId != idSelected) return;
                if (workflowStepDetails is not null) ShowStepDetails(WorkflowStepDetails.Describe(snapshot, commands, signals, openingChat), DateTimeOffset.Now);
                workflowDetail.Text = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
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
        }
    }

    private async Task ReportDesktopDetectorsAsync()
    {
        if (detectorReportBusy || workflowShutdown.IsCancellationRequested || workflowClient is not { Registered: true } client) return;
        detectorReportBusy = true;
        try
        {
            var observation = await Task.Run(() => DesktopChatObservation.FromSignals(DesktopChatAdapter.Observe(), DesktopChatAdapter.ReadCurrentComposer()), workflowShutdown.Token);
            await client.ReportDetectorsAsync(observation, workflowShutdown.Token);
        }
        catch (Exception error) when (error is IOException or HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException)
        {
            // Detector telemetry is optional; the server dashboard marks old reports stale.
        }
        finally { detectorReportBusy = false; }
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




}
