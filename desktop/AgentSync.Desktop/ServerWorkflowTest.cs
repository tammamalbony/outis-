using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private sealed record ServerTestInstallation(string Id, string Label);
    private bool startingServerTest;
    private bool refreshingServerTest;
    private TextBlock? serverTestProgress;
    private string? serverTestWorkflowId;
    private string? serverTestOrigin;

    private void ShowServerWorkflowTest()
    {
        var installations = new ComboBox { MinHeight = 32, DisplayMemberPath = "Label" };
        var profile = new TextBox { MinHeight = 30 };
        var repository = new TextBox { MinHeight = 30 };
        var branch = new TextBox { MinHeight = 30, Text = "main" };
        var path = new TextBox { MinHeight = 30, IsReadOnly = true };
        var status = Text("Choose a paired Chrome installation and a TODO file.", 13, Muted);
        var choose = Action("Choose TODO", () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Markdown files (*.md)|*.md|Text files (*.txt)|*.txt" };
            if (dialog.ShowDialog() == true) path.Text = dialog.FileName;
        });
        var start = Action("Start workflow test", async () =>
        {
            if (startingServerTest) return;
            startingServerTest = true;
            try
            {
                if (installations.SelectedItem is not ServerTestInstallation selected ||
                    string.IsNullOrWhiteSpace(profile.Text) || string.IsNullOrWhiteSpace(repository.Text) ||
                    string.IsNullOrWhiteSpace(branch.Text) || string.IsNullOrWhiteSpace(path.Text))
                    throw new IOException("Choose an installation and TODO, and enter the profile, repository and base branch.");
                var file = new FileInfo(path.Text);
                if (!file.Exists || file.Length == 0 || file.Length > 250 * 1024)
                    throw new IOException("Choose a nonempty TODO file no larger than 250 KiB.");
                var content = await File.ReadAllTextAsync(file.FullName, workflowShutdown.Token);
                var client = GetWorkflowClient();
                await client.EnsureRegisteredAsync(workflowShutdown.Token);
                await client.HeartbeatAsync(workflowShutdown.Token);
                var result = await client.StartServerTestAsync(selected.Id, file.Name, content, repository.Text.Trim(),
                    branch.Text.Trim(), profile.Text.Trim(), workflowShutdown.Token);
                selectedWorkflowId = WorkflowV2Client.RequiredString(result, "workflowId");
                serverTestWorkflowId = selectedWorkflowId;
                status.Text = "Workflow started or queued. Follow its status below.";
                await RefreshServerTestStatusAsync();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                status.Text = "Could not confirm the start: " + error.Message + " If a request is pending, use Retry pending start.";
            }
            finally { startingServerTest = false; }
        }, true);
        var retry = Action("Retry pending start", async () =>
        {
            if (startingServerTest) return;
            startingServerTest = true;
            try
            {
                var client = GetWorkflowClient();
                await client.EnsureRegisteredAsync(workflowShutdown.Token);
                await client.HeartbeatAsync(workflowShutdown.Token);
                var result = await client.RetryServerTestAsync(workflowShutdown.Token);
                selectedWorkflowId = WorkflowV2Client.RequiredString(result, "workflowId");
                serverTestWorkflowId = selectedWorkflowId;
                status.Text = "Pending request confirmed. Follow its status below.";
                await RefreshServerTestStatusAsync();
            }
            catch (Exception error) when (error is not OutOfMemoryException) { status.Text = "Retry did not complete: " + error.Message; }
            finally { startingServerTest = false; }
        });
        var refresh = Action("Refresh paired installations", async () =>
        {
            try
            {
                var client = GetWorkflowClient();
                await client.EnsureRegisteredAsync(workflowShutdown.Token);
                await client.HeartbeatAsync(workflowShutdown.Token);
                var result = await client.CallAsync("server_test_installations", new { }, workflowShutdown.Token);
                var choices = result.GetProperty("installations").EnumerateArray().Select(row =>
                {
                    var id = WorkflowV2Client.RequiredString(row, "installationId");
                    var last = ReadText(row, "lastSeen") ?? "unknown";
                    return new ServerTestInstallation(id, $"{id} · last seen {last}");
                }).ToList();
                installations.ItemsSource = choices;
                if (choices.Count == 1) installations.SelectedIndex = 0;
                status.Text = choices.Count == 0 ? "No paired workflow installation found. Pair Chrome and open its workflow panel." :
                    "Select the intended installation. Conversations are retained and merging is disabled.";
            }
            catch (Exception error) when (error is not OutOfMemoryException) { status.Text = "Could not list installations: " + error.Message; }
        });
        Section("Start a full workflow test", Stack(
            Text("The server starts the selected TODO for the paired Chrome installation. The workflow below shows actual progress; it can stop at an unresolved step. Cleanup is RETAIN and merge is NEVER.", 14, Muted),
            Text("Paired Chrome installation", 13, Ink), installations,
            Text("Chrome profile name", 13, Ink), profile,
            Text("Repository (owner/name)", 13, Ink), repository,
            Text("Base branch", 13, Ink), branch,
            Text("TODO file", 13, Ink), path, status), choose, refresh, start, retry);
        serverTestProgress = Text("No server test selected.", 13, Ink);
        Section("Test progress", serverTestProgress,
            Action("Refresh test status", async () => await RefreshServerTestStatusAsync()),
            Action("Open workflow dashboard", () => Show("Dashboard")));
        _ = RefreshServerTestStatusAsync();
    }

    private async Task RefreshServerTestStatusAsync()
    {
        if (current != "Server" || serverTab != "Workflow test" || serverTestProgress is not { } target || refreshingServerTest) return;
        refreshingServerTest = true;
        try
        {
            var client = GetWorkflowClient();
            await client.EnsureRegisteredAsync(workflowShutdown.Token);
            if (serverTestOrigin != client.ServerOrigin)
            {
                serverTestWorkflowId = null;
                serverTestOrigin = client.ServerOrigin;
            }
            serverTestWorkflowId ??= client.ReadLastServerTest();
            if (string.IsNullOrWhiteSpace(serverTestWorkflowId)) { target.Text = "No server test started yet."; return; }
            var result = await client.StatusAsync(serverTestWorkflowId, workflowShutdown.Token);
            if (current != "Server" || serverTab != "Workflow test" || !ReferenceEquals(target, serverTestProgress)) return;
            target.Text = ServerTestProgress.Describe(result);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (ReferenceEquals(target, serverTestProgress)) target.Text = "Test status unavailable. Refresh after checking the server. " + error.Message;
        }
        finally { refreshingServerTest = false; }
    }
}
