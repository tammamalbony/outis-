using System.IO;
using System.Windows;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private async Task ClearAgentSyncDataAsync()
    {
        if (workflowBusy || openingChat || desktopRepositoryBusy || serverBusy)
        {
            Feedback.Text = "Wait for the current Desktop action before clearing data.";
            return;
        }
        if (MessageBox.Show(this,
            "Clear saved Desktop and server workflows, tasks, messages and history, and reset connected Chrome profiles on their next sync? Pairing and exported files are kept. This cannot be undone.",
            "Clear all AgentSync data", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) != MessageBoxResult.Yes) return;

        workflowBusy = true;
        try
        {
            var endpoint = ServerEndpoint();
            var nonce = Guid.NewGuid().ToString("N");
            var status = await serverConnection.Status(endpoint, nonce);
            if (ReadText(status, "name") != ServerConnection.Name || ReadText(status, "nonce") != nonce)
                throw new IOException("The endpoint did not identify itself as the AgentSync server.");
            if (!IsTrue(await serverConnection.ResetAllData(endpoint), "cleared"))
                throw new IOException("The server did not confirm the reset.");

            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentSync");
            foreach (var name in new[] { "repository-test", "v2" })
            {
                var folder = Path.Combine(directory, name);
                if (!Directory.Exists(folder)) continue;
                foreach (var file in Directory.EnumerateFiles(folder, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint
                }))
                {
                    if (Path.GetFileName(file) != "identity.dpapi") File.Delete(file);
                }
            }

            selectedWorkflowId = null;
            selectedWorkflowVersion = null;
            selectedWorkflowState = null;
            pendingWorkflowControl = false;
            automaticPlanningAttempts.Clear();
            chatGptLaunchAttempts.Clear();
            expandedWorkflowStatus.Clear();
            desktopRepositoryRun = null;
            desktopRepositoryStatus = default;
            desktopRepositoryError = null;
            desktopRepositorySetupNeedsResume = false;
            repositorySetupReport = null;
            serverReport.Clear();
            SetWorkflowTestResult("Ready", "");
            lastTestSnapshot = null;
            lastTestObservation = null;
            Feedback.Text = "Desktop and server cleared. Chrome profiles will clear on their next sync.";
        }
        catch (Exception error) when (IsConnectionError(error) || error is UnauthorizedAccessException)
        {
            Feedback.Text = $"Reset could not finish. {error.Message}";
        }
        finally { workflowBusy = false; }
    }
}
