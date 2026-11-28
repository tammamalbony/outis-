using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private bool chatTestBusy;
    private readonly List<Button> chatEffortButtons = [];
    private readonly List<Button> chatModeButtons = [];
    private sealed record ChatTestStep(string Label, Func<(bool Ready, string Result)>? Run);

    private void ShowChatGptTest()
    {
        var navigation = new WrapPanel { Margin = new Thickness(0, 14, 0, 10) };
        var content = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var live = BuildChatTestLiveStatus();
        var detector = BuildChatTestWizard(false);
        var walkthrough = BuildChatTestWizard(true);
        var tabs = new[] { ("Live status", live), ("Control detector", detector), ("Detailed test", walkthrough) };
        foreach (var (title, view) in tabs)
        {
            var button = new Button { Content = title, Margin = new Thickness(0, 0, 8, 5) };
            button.Click += (_, _) => Select(view);
            navigation.Children.Add(button);
        }
        void Select(UIElement view)
        {
            content.Content = view;
            for (var i = 0; i < tabs.Length; i++)
                ((Button)navigation.Children[i]).Background = ColorBrush(tabs[i].Item2 == view ? "#193754" : "#242424");
        }
        Page.Children.Add(navigation);
        Page.Children.Add(content);
        Select(live);
        RefreshLiveStatus();
    }

    private UIElement BuildChatTestLiveStatus()
    {
        chatTestLiveStatus = Text("Checking the ChatGPT window…", 13, Muted);
        var live = Card(Stack(Text("ChatGPT Desktop", 17, Ink, true), chatTestLiveStatus), 14);
        live.Margin = new Thickness(0, 0, 0, 9);
        var diagnostics = Text("Run a scan to see which controls Windows exposes.", 13, Muted);
        var scan = new WrapPanel { Margin = new Thickness(0, 8, 0, 6) };
        scan.Children.Add(Action("Scan controls", async () => await RunChatTestAction(scan, diagnostics,
            () => string.Join(Environment.NewLine, DesktopChat.TestControls.Select(control =>
                $"{control.Label}: {DesktopChat.InspectTestControl(control.Label).Detail}")))));
        scan.Children.Add(Action("Copy diagnostics", () => Copy(diagnostics.Text, "ChatGPT diagnostics copied.")));
        var details = new Expander
        {
            Header = "Controls and diagnostics",
            Foreground = Ink,
            Content = Stack(BuildChatTestControls(), scan, diagnostics)
        };
        return Stack(live, Card(details, 14));
    }

    private UIElement BuildChatTestControls()
    {
        var panel = new StackPanel { Margin = new Thickness(12) };
        var buttons = new WrapPanel();
        var results = Text("Open ChatGPT Desktop and run a check.", 13, Muted);
        var prompt = NewChatTestPrompt();
        Button Add(string title, Func<string> action)
        {
            var button = Action(title, async () => await RunChatTestAction(buttons, results, action));
            button.Margin = new Thickness(0, 0, 6, 6);
            buttons.Children.Add(button);
            return button;
        }

        Add("Switch to ChatGPT", () => DesktopChat.SwitchWorkspace("ChatGPT"));
        Add("Switch to Codex", () => DesktopChat.SwitchWorkspace("Codex"));
        Add("Open new chat", DesktopChat.OpenNewChat);
        foreach (var label in new[] { "Chat mode", "Work mode" })
        {
            var mode = Add(label, () => DesktopChat.InvokeTestControl(label).Detail);
            mode.Visibility = Visibility.Collapsed;
            chatModeButtons.Add(mode);
        }
        foreach (var label in new[] { "Chat menu", "Copy reply", "Stop" })
            Add(label, () => DesktopChat.InvokeTestControl(label).Detail);
        foreach (var (label, index) in new[] { ("Low", 0), ("Medium", 1), ("High", 2) })
        {
            var effort = Add($"Effort: {label}", () => DesktopChat.TestEffort(index).Detail);
            effort.Visibility = Visibility.Collapsed;
            chatEffortButtons.Add(effort);
        }
        Add("Post test draft", () => DesktopChat.TestDraft(prompt, false).Detail);
        Add("Clear test draft", () => DesktopChat.TestDraft(prompt, true).Detail);
        Add("Submit test prompt", () => DesktopChat.SendTestDraft(prompt).Detail);
        panel.Children.Add(Text("Control checks target the open ChatGPT window. Use a fresh chat for draft and submit checks.", 13, Muted));
        panel.Children.Add(buttons);
        panel.Children.Add(results);
        return panel;
    }

    private UIElement BuildChatTestWizard(bool detailed)
    {
        var panel = new StackPanel { Margin = new Thickness(12) };
        var buttons = new WrapPanel();
        var status = Text("Start with a fresh ChatGPT chat.", 13, Muted);
        var report = Text("", 13, Ink);
        var entries = new List<string>();
        var prompt = NewChatTestPrompt();
        var progress = new ProgressBar { Height = 5, Foreground = ColorBrush("#61D8FF"), Background = ColorBrush("#26334C"), Margin = new Thickness(0, 9, 0, 0) };
        var stepList = new StackPanel();
        var evidence = Text("", 13, Muted);
        var index = 0;
        var steps = detailed ? new ChatTestStep[]
        {
            new("Request a new chat", () => DesktopChat.InvokeTestControl("New chat")),
            new("Confirm that the new chat is open and its composer is empty", null),
            new("Detect the composer", () => DesktopChat.InspectTestControl("Composer")),
            new("Detect the voice button", () => DesktopChat.InspectTestControl("Voice")),
            new("Enter the unique test prompt", () => DesktopChat.TestDraft(prompt, false)),
            new("Detect the Send arrow", () => DesktopChat.InspectTestControl("Send arrow")),
            new("Submit the exact test prompt", () => DesktopChat.SendTestDraft(prompt)),
            new("Confirm the message was sent and the reply matches the code in the prompt", null),
            new("Inspect chat menu, archive, and delete on the temporary chat if needed", null),
        } : DesktopChat.TestControls.Select(item =>
            new ChatTestStep(item.Label, () => DesktopChat.InspectTestControl(item.Label))).ToArray();

        var outcomes = new (string Label, string? Detail)[steps.Length];
        var next = new Button { MinHeight = 29, Background = ColorBrush("#193754") };
        var skip = new Button { Content = "Record as unavailable", Margin = new Thickness(8, 0, 0, 0) };
        var copy = Action("Copy report", () => Copy(report.Text, "ChatGPT test report copied."));
        void Reset()
        {
            index = 0;
            prompt = NewChatTestPrompt();
            entries.Clear();
            Array.Clear(outcomes);
            Update();
        }

        var promptText = Text("", 12, Muted);
        var reset = Action("Reset", Reset);

        void Update()
        {
            var done = index == steps.Length;
            next.IsEnabled = !done;
            next.Content = done ? "Complete" : steps[index].Run is null ? "Record confirmation" :
                outcomes[index].Label == "Retry" ? "Retry check" : index == 0 ? "Start" : "Run next check";
            skip.IsEnabled = !done && outcomes[index].Label == "Retry";
            copy.IsEnabled = entries.Count > 0;
            progress.Maximum = steps.Length;
            progress.Value = index;
            var unavailable = outcomes.Count(outcome => outcome.Label == "Unavailable");
            status.Text = done ? $"{index} of {steps.Length} recorded · {unavailable} unavailable" :
                $"Step {index + 1} of {steps.Length} · {steps[index].Label}";
            evidence.Text = done ? "Review the report for the result of each check." : outcomes[index].Detail ??
                (steps[index].Run is null ? "Check the result in ChatGPT, then record what you saw." :
                detailed ? "Run this check against the open Windows app." : "This check reads the current ChatGPT window.");
            promptText.Text = prompt;
            report.Text = string.Join(Environment.NewLine, entries);
            stepList.Children.Clear();
            for (var i = 0; i < steps.Length; i++)
            {
                var state = outcomes[i].Label ?? (i == index ? "Current" : "Pending");
                var tone = state switch
                {
                    "Passed" or "Confirmed" => ColorBrush("#62D8A6"),
                    "Retry" or "Unavailable" => ColorBrush("#FFBE7A"),
                    "Current" => ColorBrush("#61D8FF"),
                    _ => Muted
                };
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var badge = Text(state, 12, tone, true);
                badge.Width = 88;
                DockPanel.SetDock(badge, Dock.Right);
                row.Children.Add(badge);
                row.Children.Add(Text($"{i + 1:00}  {steps[i].Label}", 13, i == index ? Ink : Muted, i == index));
                stepList.Children.Add(row);
            }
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
                outcomes[index] = ("Confirmed", "Confirmed by operator");
                index++;
            }
            else
            {
                await RunChatTestAction(buttons, status, async () =>
                {
                    var started = Stopwatch.StartNew();
                    var result = await Task.Run(step.Run);
                    entries.Add($"{index + 1}. {step.Label} · {result.Result} ({started.ElapsedMilliseconds} ms)");
                    outcomes[index] = (result.Ready ? "Passed" : "Retry", result.Result);
                    if (result.Ready) index++;
                    return result.Result;
                });
            }
            Update();
        };
        skip.Click += (_, _) =>
        {
            if (index >= steps.Length || outcomes[index].Label != "Retry") return;
            entries.Add($"{index + 1}. {steps[index].Label} · Recorded as unavailable");
            outcomes[index].Label = "Unavailable";
            index++;
            Update();
        };
        buttons.Children.Add(next);
        buttons.Children.Add(skip);
        reset.Margin = new Thickness(8, 0, 0, 0);
        copy.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(reset);
        buttons.Children.Add(copy);
        buttons.Margin = new Thickness(0, 12, 0, 0);

        var title = Text(detailed ? "ChatGPT walkthrough" : "Control detector walkthrough", 21, Ink, true);
        var intro = Text(detailed ? "Use a temporary conversation to check the prompt and reply flow." :
            "Check the controls exposed by the active ChatGPT window.", 13, Muted);
        var header = Card(Stack(title, intro, progress), 14);
        var currentStep = Card(Stack(status, evidence, buttons), 14);
        var checklist = Card(Stack(Text("Steps", 15, Ink, true), stepList), 14);
        foreach (var card in new[] { header, currentStep, checklist })
        {
            card.Margin = new Thickness(0, 0, 0, 9);
            panel.Children.Add(card);
        }
        if (detailed) panel.Children.Add(new Expander { Header = "Test prompt", Content = promptText, Foreground = Ink });
        panel.Children.Add(new Expander { Header = "Run report", Content = report, Foreground = Ink });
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
