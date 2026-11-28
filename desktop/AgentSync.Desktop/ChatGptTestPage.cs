using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private bool chatTestBusy;

    private void ShowChatGptTest()
    {
        var tabs = new TabControl { Margin = new Thickness(0, 14, 0, 0) };
        tabs.Items.Add(new TabItem { Header = "Test", Content = BuildQuickChatTest() });
        tabs.Items.Add(new TabItem { Header = "Detailed test", Content = BuildDetailedChatTest() });
        Page.Children.Add(tabs);
    }

    private UIElement BuildQuickChatTest()
    {
        var panel = new StackPanel { Margin = new Thickness(12) };
        var buttons = new WrapPanel();
        var results = Text("Open ChatGPT Desktop and run a check.", 13, Muted);
        var prompt = NewChatTestPrompt();
        void Add(string title, Func<string> action)
        {
            var button = Action(title, async () => await RunChatTestAction(buttons, results, action));
            button.Margin = new Thickness(0, 0, 6, 6);
            buttons.Children.Add(button);
        }

        Add("Detect controls", () => string.Join(Environment.NewLine, DesktopChat.TestControls.Select(item =>
            $"{item.Label}: {DesktopChat.InspectTestControl(item.Label).Detail}")));
        Add("Open new chat", DesktopChat.OpenNewChat);
        foreach (var label in new[] { "Chat mode", "Work mode", "Chat menu", "Copy reply", "Stop" })
            Add(label, () => DesktopChat.InvokeTestControl(label).Detail);
        foreach (var (label, index) in new[] { ("Low", 0), ("Medium", 1), ("High", 2) })
            Add($"Effort: {label}", () => DesktopChat.TestEffort(index).Detail);
        Add("Post test draft", () => DesktopChat.TestDraft(prompt, false).Detail);
        Add("Clear test draft", () => DesktopChat.TestDraft(prompt, true).Detail);
        Add("Submit test prompt", () => DesktopChat.SendTestDraft(prompt).Detail);
        panel.Children.Add(Text("Control checks target the open ChatGPT window. Use a fresh chat for draft and submit checks.", 13, Muted));
        panel.Children.Add(buttons);
        panel.Children.Add(results);
        return panel;
    }

    private UIElement BuildDetailedChatTest()
    {
        var panel = new StackPanel { Margin = new Thickness(12) };
        var buttons = new WrapPanel();
        var status = Text("Start with a fresh ChatGPT chat.", 13, Muted);
        var report = Text("", 13, Ink);
        var entries = new List<string>();
        var prompt = NewChatTestPrompt();
        var index = 0;
        var steps = new (string Label, Func<(bool Ready, string Result)>? Run)[]
        {
            ("Request a new chat", () => DesktopChat.InvokeTestControl("New chat")),
            ("Confirm that the new chat is open and its composer is empty", null),
            ("Detect the composer", () => DesktopChat.InspectTestControl("Composer")),
            ("Detect the voice button", () => DesktopChat.InspectTestControl("Voice")),
            ("Enter the unique test prompt", () => DesktopChat.TestDraft(prompt, false)),
            ("Detect the Send arrow", () => DesktopChat.InspectTestControl("Send arrow")),
            ("Submit the exact test prompt", () => DesktopChat.SendTestDraft(prompt)),
            ("Confirm the message was sent and the reply matches the code in the prompt", null),
            ("Inspect chat menu, archive, and delete on the temporary chat if needed", null),
        };

        var next = new Button { MinHeight = 29 };
        void Update()
        {
            next.IsEnabled = index < steps.Length;
            next.Content = index == steps.Length ? "Report complete" :
                steps[index].Run is null ? "Record manual confirmation" : $"Run step {index + 1}";
            status.Text = index == steps.Length ? "Detailed report complete." :
                $"{index + 1} of {steps.Length} · {steps[index].Label}";
            report.Text = string.Join(Environment.NewLine, entries);
        }

        next.Click += async (_, _) =>
        {
            if (chatTestBusy || openingChat || index >= steps.Length) return;
            var step = steps[index];
            if (step.Run is null)
            {
                if (MessageBox.Show(this, step.Label + ". Record this as checked?", "Confirm test step",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                entries.Add($"{index + 1}. {step.Label} · Confirmed by operator");
                index++;
            }
            else
            {
                await RunChatTestAction(buttons, status, async () =>
                {
                    var started = Stopwatch.StartNew();
                    var result = await Task.Run(step.Run);
                    entries.Add($"{index + 1}. {step.Label} · {result.Result} ({started.ElapsedMilliseconds} ms)");
                    if (result.Ready) index++;
                    return result.Result;
                });
            }
            Update();
        };
        buttons.Children.Add(next);
        var copy = Action("Copy report", () => Copy(report.Text, "ChatGPT test report copied."));
        copy.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(copy);
        panel.Children.Add(status);
        panel.Children.Add(Text(prompt, 12, Muted));
        panel.Children.Add(buttons);
        panel.Children.Add(report);
        Update();
        return panel;
    }

    private static string NewChatTestPrompt() =>
        $"AgentSync Desktop test. Reply exactly AGENTSYNC-{Guid.NewGuid():N}";

    private Task RunChatTestAction(UIElement controls, TextBlock result, Func<string> action) =>
        RunChatTestAction(controls, result, () => Task.Run(action));

    private async Task RunChatTestAction(UIElement controls, TextBlock result, Func<Task<string>> action)
    {
        if (chatTestBusy || openingChat) return;
        chatTestBusy = true;
        openingChat = true;
        controls.IsEnabled = false;
        result.Text = "Checking ChatGPT Desktop…";
        try { result.Text = await action(); }
        catch (System.ComponentModel.Win32Exception error) { result.Text = error.Message; }
        finally
        {
            controls.IsEnabled = true;
            openingChat = false;
            chatTestBusy = false;
        }
    }
}
