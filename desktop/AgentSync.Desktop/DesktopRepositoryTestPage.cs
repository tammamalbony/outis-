using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private bool repositoryTestVisible;
    private Uri? desktopRepositoryEndpoint;
    private string? desktopRepositoryRun;
    private JsonElement desktopRepositoryStatus;
    private string? desktopRepositoryError;
    private string? desktopRepositoryActivity;
    private bool desktopRepositoryBusy;
    private bool desktopRepositorySetupNeedsResume;
    private TextBlock? desktopRepositoryStatusView;
    private Button? desktopRepositoryStart;
    private Button? desktopRepositoryCheck;

    private void ShowDesktopRepositoryTest(Panel target)
    {
        desktopRepositoryStatusView = Text("", 13, Muted);
        desktopRepositoryStart = Action("Start repository test", async () => await StartDesktopRepositoryTest(), true);
        desktopRepositoryCheck = Action("Check now", async () => await RefreshDesktopRepositoryTest());
        repositorySetupReportView = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        Section(target, "Repository smoke test", Stack(
            Text("Run the AgentSyncTest TODO through Desktop and MCP, then verify the pushed test branch.", 13, Muted),
            desktopRepositoryStatusView), desktopRepositoryStart, desktopRepositoryCheck,
            Action("Copy status", CopyDesktopRepositoryStatus));
        target.Children.Add(repositorySetupReportView);
        RenderDesktopRepositoryStatus();
        RenderRepositorySetupReport();
    }

    private async Task StartDesktopRepositoryTest()
    {
        if (desktopRepositoryBusy || openingChat || workflowBusy) return;
        desktopRepositoryBusy = true;
        openingChat = true;
        desktopRepositoryError = null;
        desktopRepositoryActivity = "Checking the local server and preparing the repository TODO.";
        RenderDesktopRepositoryStatus();
        try
        {
            var endpoint = ServerEndpoint();
            var nonce = Guid.NewGuid().ToString("N");
            var health = await serverConnection.Status(endpoint, nonce);
            if (ReadText(health, "name") != ServerConnection.Name || ReadText(health, "nonce") != nonce)
                throw new IOException("The endpoint did not identify itself as AgentSync Desktop MCP.");
            await serverConnection.DesktopHeartbeat(endpoint);
            if (desktopRepositoryRun is null || endpoint != desktopRepositoryEndpoint ||
                ReadText(desktopRepositoryStatus, "state") == "verified")
            {
                desktopRepositoryRun = Guid.NewGuid().ToString("N");
                desktopRepositoryEndpoint = endpoint;
                desktopRepositoryStatus = default;
                desktopRepositorySetupNeedsResume = false;
            }

            var run = desktopRepositoryRun;
            AcceptDesktopRepositoryStatus(await serverConnection.RepositoryTest(endpoint, "start", run), run);
            if (ReadText(desktopRepositoryStatus, "state") == "awaiting_desktop_initialization" ||
                desktopRepositorySetupNeedsResume && ReadText(desktopRepositoryStatus, "state") == "awaiting_repository_confirmation")
            {
                var title = $"AgentSyncTest {run} A0";
                if (ReadText(desktopRepositoryStatus, "title") != title)
                    throw new IOException("The server returned a different A0 chat title.");
                var report = StartRepositorySetupReport(run, title, endpoint);
                desktopRepositorySetupNeedsResume = true;
                try
                {
                    await RunRepositoryTestSetup(endpoint, run, title, RepositoryTestInstructions(title), (step, confirmed, detail) =>
                    {
                        if (report.Record(step, confirmed ? "Confirmed" : "Running", detail))
                            RenderRepositorySetupReport();
                    });
                }
                catch (Exception error) when (IsDesktopRepositoryError(error))
                {
                    report.Record(report.CurrentStep, "Paused", error.Message);
                    RenderRepositorySetupReport();
                    throw;
                }
                desktopRepositorySetupNeedsResume = false;
                AcceptDesktopRepositoryStatus(await serverConnection.RepositoryTest(endpoint, "status", run), run);
            }
        }
        catch (OperationCanceledException) when (workflowShutdown.IsCancellationRequested) { }
        catch (Exception error) when (IsDesktopRepositoryError(error)) { desktopRepositoryError = error.Message; }
        finally
        {
            openingChat = false;
            desktopRepositoryBusy = false;
            desktopRepositoryActivity = null;
            RenderDesktopRepositoryStatus();
        }
    }

    private async Task RefreshDesktopRepositoryTest()
    {
        if (desktopRepositoryBusy || desktopRepositoryEndpoint is not { } endpoint ||
            desktopRepositoryRun is not { } run || workflowShutdown.IsCancellationRequested ||
            desktopRepositoryStatus.ValueKind != JsonValueKind.Object ||
            ReadText(desktopRepositoryStatus, "state") == "verified") return;
        desktopRepositoryBusy = true;
        try
        {
            if (endpoint != ServerEndpoint()) return;
            var action = ReadText(desktopRepositoryStatus, "state") == "task_available" ? "verify" : "status";
            AcceptDesktopRepositoryStatus(await serverConnection.RepositoryTest(endpoint, action, run), run);
            if (!desktopRepositorySetupNeedsResume || ReadText(desktopRepositoryStatus, "state") is "task_available" or "verified")
            {
                desktopRepositorySetupNeedsResume = false;
                desktopRepositoryError = null;
            }
        }
        catch (Exception error) when (IsDesktopRepositoryError(error))
        {
            desktopRepositoryError ??= error.Message;
        }
        finally
        {
            desktopRepositoryBusy = false;
            RenderDesktopRepositoryStatus();
        }
    }

    private void AcceptDesktopRepositoryStatus(JsonElement result, string run)
    {
        if (ReadText(result, "batch_id") != run) throw new IOException("The server returned a different repository test.");
        desktopRepositoryStatus = result;
    }

    private static bool IsDesktopRepositoryError(Exception error) =>
        IsConnectionError(error) || error is JsonException or InvalidOperationException or KeyNotFoundException;

    private string DesktopRepositorySummary()
    {
        var state = ReadText(desktopRepositoryStatus, "state");
        var detail = desktopRepositoryActivity ?? desktopRepositoryError ?? ReadText(desktopRepositoryStatus, "detail") ?? state switch
        {
            "awaiting_desktop_initialization" => "The A0 chat is queued. Select Resume setup to continue.",
            "awaiting_repository_confirmation" => "Waiting for A0 to confirm repository access through MCP.",
            "task_available" => "Waiting for the exact test branch on GitHub.",
            "verified" => "The pushed test commit passed verification.",
            _ => "Start a test to generate the TODO from AgentSyncTest main."
        };
        return desktopRepositoryRun is null ? detail : string.Join(Environment.NewLine, new[]
        {
            detail,
            $"Run {desktopRepositoryRun}",
            ReadText(desktopRepositoryStatus, "branch") is { } branch ? $"Branch {branch}" : null,
            ReadText(desktopRepositoryStatus, "commit") is { } commit ? $"Verified commit {commit}" : null
        }.OfType<string>());
    }

    private void RenderDesktopRepositoryStatus()
    {
        if (!repositoryTestVisible || desktopRepositoryStatusView is null ||
            desktopRepositoryStart is null || desktopRepositoryCheck is null) return;
        var state = ReadText(desktopRepositoryStatus, "state");
        desktopRepositoryStatusView.Text = DesktopRepositorySummary();
        var mayResume = desktopRepositorySetupNeedsResume && state == "awaiting_repository_confirmation";
        desktopRepositoryStart.Content = mayResume ? "Resume setup" : state switch
        {
            "verified" => "Start new test",
            "awaiting_desktop_initialization" => "Resume setup",
            _ => desktopRepositoryRun is null ? "Start repository test" : "Retry start"
        };
        desktopRepositoryStart.IsEnabled = !desktopRepositoryBusy && (mayResume || state is not ("awaiting_repository_confirmation" or "task_available"));
        desktopRepositoryCheck.IsEnabled = !desktopRepositoryBusy && state is not (null or "verified");
    }

    private void CopyDesktopRepositoryStatus()
    {
        var parts = new List<string> { "AgentSync Desktop | Repository smoke test", DesktopRepositorySummary() };
        if (ReadText(desktopRepositoryStatus, "markdown") is { } todo) parts.Add("Generated TODO" + Environment.NewLine + todo);
        if (repositorySetupReport is { } report && report.Run == desktopRepositoryRun)
            parts.Add(FormatRepositorySetupReport(report));
        Copy(string.Join(Environment.NewLine + Environment.NewLine, parts), "Repository test status copied.");
    }

    private static string RepositoryTestInstructions(string name) =>
        $"This chat is registered as {name}. Use AgentSync MCP get_a0_task with chat_name " +
        $"'{name}'. Verify access to tammamalbony/AgentSyncTest and its main branch. Then call " +
        $"confirm_a0_repository_ready with chat_name '{name}' and a factual confirmation. " +
        "Call get_a0_task again and perform only the returned task. Report the pushed commit SHA.";
}
