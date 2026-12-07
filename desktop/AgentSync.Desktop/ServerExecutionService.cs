using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private WorkflowV2Client? workflowClient;
    private string? workflowClientOrigin;
    private readonly DispatcherTimer workflowTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer detectorTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool detectorReportBusy;
    private readonly CancellationTokenSource workflowShutdown = new();
    private bool workflowBusy;
    private readonly HashSet<string> chatGptLaunchAttempts = [];

    private void InitializeServerExecutor()
    {
        workflowTimer.Tick += async (_, _) => await RefreshServerCommandsAsync();
        detectorTimer.Tick += async (_, _) => await ReportDesktopDetectorsAsync();
        Loaded += async (_, _) =>
        {
            workflowTimer.Start();
            await RefreshServerCommandsAsync();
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
        workflowClient = new WorkflowV2Client(uri);
        workflowClientOrigin = uri.AbsoluteUri;
        return workflowClient;
    }

    private async Task RefreshServerCommandsAsync()
    {
        if (workflowBusy || workflowShutdown.IsCancellationRequested) return;
        workflowBusy = true;
        try
        {
            var client = GetWorkflowClient();
            await client.EnsureRegisteredAsync(workflowShutdown.Token);
            await client.HeartbeatAsync(workflowShutdown.Token);
            var pending = await client.CommandsAsync(workflowShutdown.Token);
            if (!pending.TryGetProperty("commands", out var commands) || commands.ValueKind != JsonValueKind.Array)
                throw new IOException("Server command list contract unavailable.");
            await TryStartServerCommandAsync(client, commands);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!workflowShutdown.IsCancellationRequested)
                Feedback.Text = $"Server executor unavailable ({error.GetType().Name}); it will reconnect automatically.";
        }
        finally { workflowBusy = false; }
    }

    private async Task ReportDesktopDetectorsAsync()
    {
        if (detectorReportBusy || workflowShutdown.IsCancellationRequested || workflowClient is not { Registered: true } client) return;
        detectorReportBusy = true;
        try
        {
            var observation = await Task.Run(() => DesktopChatObservation.FromSignals(
                DesktopChatAdapter.Observe(), DesktopChatAdapter.ReadCurrentComposer()), workflowShutdown.Token);
            await client.ReportDetectorsAsync(observation, workflowShutdown.Token);
        }
        catch (Exception error) when (error is IOException or HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException)
        {
            // Detector telemetry is optional; the server marks old reports stale.
        }
        finally { detectorReportBusy = false; }
    }

    private async Task<bool> TryStartServerCommandAsync(WorkflowV2Client client, JsonElement commands)
    {
        var command = commands.EnumerateArray().FirstOrDefault(item =>
            ReadText(item, "commandId") is not null &&
            ReadText(item, "kind") != "USER_DECISION_REQUIRED" &&
            (IsTrue(item, "dispatchAllowed") || IsTrue(item, "reclaimable")));
        if (command.ValueKind != JsonValueKind.Object || openingChat || workflowShutdown.IsCancellationRequested)
            return false;

        var commandId = WorkflowV2Client.RequiredString(command, "commandId");
        if (!await Task.Run(DesktopChatAdapter.HasSingleWindow, workflowShutdown.Token))
        {
            if (!openingChat && chatGptLaunchAttempts.Add(commandId) && await Task.Run(DesktopChatAdapter.LaunchIfClosed))
                Feedback.Text = "Opening ChatGPT Desktop for a server command.";
            return false;
        }
        if (openingChat || workflowShutdown.IsCancellationRequested) return false;

        await RunServerCommandAsync(client, command);
        return true;
    }

    private static bool IsTrue(JsonElement value, string property) =>
        value.TryGetProperty(property, out var flag) && flag.ValueKind == JsonValueKind.True;

    private async Task RunServerCommandAsync(WorkflowV2Client client, JsonElement command)
    {
        openingChat = true;
        try
        {
            if (IsTrue(command, "reclaimable"))
            {
                var workflowId = WorkflowV2Client.RequiredString(command, "workflowId");
                var commandId = WorkflowV2Client.RequiredString(command, "commandId");
                var status = await client.StatusAsync(workflowId, workflowShutdown.Token);
                var expectedVersion = status.GetProperty("version").GetInt64();
                await client.CallAsync("claim_initialization", new
                {
                    workflowId, commandId, expectedVersion,
                    idempotencyKey = commandId + ":claim-initialization:" + expectedVersion
                }, workflowShutdown.Token);
                var refreshed = await client.CommandsAsync(workflowShutdown.Token);
                command = refreshed.GetProperty("commands").EnumerateArray().FirstOrDefault(item =>
                    WorkflowV2Client.RequiredString(item, "commandId") == commandId);
                if (command.ValueKind != JsonValueKind.Object)
                    throw new IOException("The reclaimed server command is no longer queued.");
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
                Feedback.Text = $"Server command needs reconciliation: {error.Message}";
        }
        finally { openingChat = false; }
    }
}
