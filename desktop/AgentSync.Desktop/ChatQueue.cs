using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private void ShowChatQueue()
    {
        var pending = new StackPanel();
        var status = Text("Reading pending chats…", 14, Muted);
        Button refresh = null!;
        refresh = Action("Refresh", async () => await LoadQueue());

        async Task LoadQueue()
        {
            refresh.IsEnabled = false;
            status.Text = "Reading pending chats…";
            pending.Children.Clear();
            try
            {
                var endpoint = ServerEndpoint();
                var nonce = Guid.NewGuid().ToString("N");
                var identity = await serverConnection.Status(endpoint, nonce);
                if (ReadText(identity, "name") != ServerConnection.Name || ReadText(identity, "nonce") != nonce)
                    throw new IOException("Could not verify the AgentSync server identity.");

                var result = await serverConnection.PendingDesktopChats(endpoint);
                var commands = result.GetProperty("commands");
                status.Text = commands.GetArrayLength() == 0
                    ? "No pending Desktop chats. Upload a batch for Desktop from the Chrome extension."
                    : "Search for the exact name before creating the chat. Reuse an existing match to avoid duplicates.";
                foreach (var command in commands.EnumerateArray())
                {
                    var batch = ReadText(command, "batch_id");
                    var agent = ReadText(command, "agent_id");
                    var name = ReadText(command, "name");
                    if (string.IsNullOrWhiteSpace(batch) || string.IsNullOrWhiteSpace(agent) || string.IsNullOrWhiteSpace(name))
                        throw new IOException("The server returned an incomplete Desktop chat registration.");
                    pending.Children.Add(ChatQueueCard(endpoint, batch, agent, name, LoadQueue));
                }
            }
            catch (Exception error) when (IsConnectionError(error) || error is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                pending.Children.Clear();
                status.Text = "Could not load Desktop chats. " + error.Message;
            }
            finally { refresh.IsEnabled = true; }
        }

        repositorySetupReportView = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        RenderRepositorySetupReport();
        Page.Children.Add(repositorySetupReportView);
        Section("Pending initialization", Stack(status, pending), refresh);
        _ = LoadQueue();
    }

    private Border ChatQueueCard(Uri endpoint, string batch, string agent, string name, Func<Task> reload)
    {
        var prompt = $"Your registered chat name is {name}. Your AgentSync agent ID is {agent}. " +
            $"Confirm initialization by replying AGENTSYNC READY {agent}, then wait for instructions.";
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        void Add(Button button)
        {
            button.Margin = new Thickness(0, 0, 6, 5);
            actions.Children.Add(button);
        }

        var result = Text("", 12, Muted);
        var controls = new StackPanel();
        Add(Action("Search exact name", async () =>
        {
            if (openingChat) return;
            openingChat = true;
            try { Feedback.Text = await Task.Run(() => DesktopChatAdapter.Search(name)); }
            catch (System.ComponentModel.Win32Exception error) { Feedback.Text = error.Message; }
            finally { openingChat = false; }
        }));
        Add(Action("Create ChatGPT chat", OpenNewChat));
        Add(Action("Copy exact name", () => Copy(name, "Registered chat name copied.")));
        Add(Action("Copy initialization prompt", () => Copy(prompt, "Initialization prompt copied.")));

        if (batch.Length == 32 && agent == "A0" && name == $"AgentSyncTest {batch} A0")
        {
            var runPrompt = $"This chat is registered as {name}. Use AgentSync MCP get_a0_task with chat_name " +
                $"'{name}'. Verify access to tammamalbony/AgentSyncTest and its main branch. Then call " +
                $"confirm_a0_repository_ready with chat_name '{name}' and a factual confirmation. " +
                "Call get_a0_task again and perform only the returned task. Report the pushed commit SHA.";
            Add(Action("Auto-run A0 setup", async () =>
            {
                if (openingChat || workflowBusy) return;
                openingChat = true;
                controls.IsEnabled = false;
                var report = StartRepositorySetupReport(batch, name, endpoint);
                try
                {
                    await RunRepositoryTestSetup(endpoint, batch, name, runPrompt, (step, confirmed, message) =>
                    {
                        if (!report.Record(step, confirmed ? "Confirmed" : "Running", message)) return;
                        RenderRepositorySetupReport();
                        result.Text = message;
                        Feedback.Text = message;
                    });
                    await reload();
                }
                catch (OperationCanceledException) when (workflowShutdown.IsCancellationRequested)
                {
                    report.Record(report.CurrentStep, "Paused", "Desktop closed during A0 setup.");
                }
                catch (Exception error) when (IsConnectionError(error) || error is InvalidOperationException or JsonException or KeyNotFoundException)
                {
                    report.Record(report.CurrentStep, "Paused", error.Message);
                    RenderRepositorySetupReport();
                    result.Text = "A0 setup paused. " + error.Message;
                    Feedback.Text = result.Text;
                }
                finally
                {
                    controls.IsEnabled = true;
                    openingChat = false;
                }
            }, true));
            Add(Action("Copy A0 test instructions", () => Copy(runPrompt, "A0 test instructions copied. Send after recording initialization.")));
        }

        var confirmation = new CheckBox
        {
            Content = $"I verified the exact title and the reply AGENTSYNC READY {agent}.",
            Foreground = Ink,
            Margin = new Thickness(0, 8, 0, 6)
        };
        var confirm = Action("Record initialization", async () =>
        {
            controls.IsEnabled = false;
            try
            {
                if (endpoint != ServerEndpoint())
                    throw new IOException("The server address changed. Refresh the queue before confirming.");
                var response = await serverConnection.ConfirmDesktopChat(endpoint, batch, agent, name);
                if (!response.TryGetProperty("recorded", out var recorded) || recorded.ValueKind != JsonValueKind.True)
                    throw new IOException("The server did not confirm the registration.");

                Feedback.Text = $"Initialization recorded for {agent}.";
                await reload();
            }
            catch (Exception error) when (IsConnectionError(error))
            {
                result.Text = "Could not record initialization. " + error.Message;
            }
            finally { controls.IsEnabled = true; }
        });
        confirm.IsEnabled = false;
        confirmation.Checked += (_, _) => confirm.IsEnabled = true;
        confirmation.Unchecked += (_, _) => confirm.IsEnabled = false;

        controls.Children.Add(actions);
        controls.Children.Add(confirmation);
        controls.Children.Add(confirm);
        controls.Children.Add(result);
        var card = Card(Stack(Text($"{agent} · {name}", 15, Ink, true),
            Text("In ChatGPT, set the exact title, send the initialization prompt, and check the reply.", 13, Muted),
            controls), 12);
        card.Margin = new Thickness(0, 8, 0, 0);
        return card;
    }
}
