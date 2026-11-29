using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private const string WorkflowScenario = "test_orchestrator.FoundationTests.test_paired_first_task_waits_for_verified_coordinator_repository_setup";
    private bool workflowTestRunning;
    private string workflowTestStatus = "Ready";
    private string workflowTestLog = "";
    private TextBlock? workflowTestStatusView;
    private TextBox? workflowTestDetails;
    private Button? workflowTestButton;

    private void ShowWorkflowTest(Panel target)
    {
        workflowTestStatusView = Text(workflowTestStatus, 13, Ink, true);
        workflowTestDetails = Input(workflowTestLog, "Workflow test results", true);
        workflowTestDetails.IsReadOnly = true;
        workflowTestDetails.MaxHeight = 265;
        workflowTestButton = DashboardAction("Run workflow test", "\uE9D9", async () => await RunWorkflowTestAsync(), true);
        workflowTestButton.IsEnabled = !workflowTestRunning;
        DashboardSection(target, "\uE9D9", "One-click workflow test",
            Stack(workflowTestStatusView,
                Text("Checks paired intake, PR verification, A0, replies, Finish, next task, and coordinator archive with test data.", 12, Muted),
                DashboardExpander("Test results", workflowTestDetails)),
            workflowTestButton,
            DashboardAction("Copy results", "\uE8C8", () => Copy(workflowTestLog, "Workflow test results copied.")));
    }

    private void SetWorkflowTestResult(string status, string log)
    {
        workflowTestStatus = status;
        workflowTestLog = log;
        if (workflowTestStatusView is not null) workflowTestStatusView.Text = status;
        if (workflowTestDetails is not null) workflowTestDetails.Text = log;
    }

    private async Task RunWorkflowTestAsync()
    {
        if (workflowTestRunning || workflowShutdown.IsCancellationRequested) return;
        workflowTestRunning = true;
        if (workflowTestButton is not null) workflowTestButton.IsEnabled = false;
        SetWorkflowTestResult("Running the two-task workflow test…", "");
        try
        {
            var directory = Path.Combine(AppContext.BaseDirectory, "Server");
            if (!File.Exists(Path.Combine(directory, "test_orchestrator.py")))
                throw new IOException("The bundled workflow test is missing.");
            var start = new ProcessStartInfo("py")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var argument in new[] { "-3", "-m", "unittest", "-v", WorkflowScenario })
                start.ArgumentList.Add(argument);
            start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
            using var process = Process.Start(start) ?? throw new IOException("Could not start the workflow test.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(workflowShutdown.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(75));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                var log = ((await output) + (await errors)).Trim();
                SetWorkflowTestResult(process.ExitCode == 0 && log.Length > 0 ? "Passed · simulated two-task workflow" :
                    "Failed · see test results", log);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                if (!workflowShutdown.IsCancellationRequested)
                    SetWorkflowTestResult("Timed out", "The workflow test exceeded 75 seconds.");
            }
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            if (!workflowShutdown.IsCancellationRequested)
                SetWorkflowTestResult("Could not run workflow test", error.Message);
        }
        finally
        {
            workflowTestRunning = false;
            if (workflowTestButton is not null) workflowTestButton.IsEnabled = true;
        }
    }
}
