using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private bool chatTestBusy;
    private DesktopChatAdapter.DesktopSignals? lastTestSnapshot;
    private DateTimeOffset? lastTestObservation;
    private CancellationTokenSource? chatAutoRun;
    private Action<DesktopChatAdapter.DesktopSignals>? updateTestOptions;
    private sealed record ChatTestStep(string Label, Func<(bool Ready, string Result)>? Run);

    private void ShowChatGptTest()
    {
        var navigation = new WrapPanel { Margin = new Thickness(0, 14, 0, 10) };
        var content = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var detailedTest = BuildChatTestWizard(true);
        var (liveStatus, manualControls, diagnostics) = BuildChatTestTools();
        (string Title, UIElement View)[] tabs =
        [
            ("Detailed test", detailedTest),
            ("Live status", liveStatus),
            ("Manual controls", manualControls),
            ("Control detector", Stack(diagnostics, BuildChatTestWizard(false)))
        ];
        foreach (var (title, view) in tabs)
        {
            var button = new Button { Content = title, Margin = new Thickness(0, 0, 8, 5) };
            button.Click += (_, _) => Select(view);
            navigation.Children.Add(button);
        }
        void Select(UIElement view)
        {
            if (ReferenceEquals(content.Content, view)) return;
            chatAutoRun?.Cancel();
            content.Content = view;
            PageScroll.ScrollToTop();
            for (var i = 0; i < tabs.Length; i++)
                ((Button)navigation.Children[i]).Background = ColorBrush(tabs[i].View == view ? "#193754" : "#242424");
        }
        Page.Children.Add(navigation);
        Page.Children.Add(content);
        Select(detailedTest);
        RefreshLiveStatus();
    }

    private (UIElement LiveStatus, UIElement ManualControls, UIElement Diagnostics) BuildChatTestTools()
    {
        var tiles = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var signals = new (string Label, string Icon, Func<DesktopChatAdapter.DesktopSignals, string> Read)[]
        {
            ("Conversation", "\uE8BD", snapshot => snapshot.Conversation is { IsNew: true }
                ? "New chat" : snapshot.Conversation?.Title ?? "Not detected"),
            ("Search", "\uE721", snapshot => snapshot.Search?.Open is null ? "Unknown" :
                snapshot.Search.Open.Value ? $"Open · {snapshot.Search.Items.Length} items" : "Closed"),
            ("Last message", "\uE724", snapshot => snapshot.Conversation?.LastMessage is not null ? "Detected" : snapshot.Conversation?.IsNew == true ? "None yet" : "Not detected"),
            ("Last response", "\uE8F2", snapshot => snapshot.Conversation?.LastResponse is not null ? "Detected" : snapshot.Conversation?.IsNew == true ? "None yet" : "Not detected"),
            ("Window", "\uE770", snapshot => snapshot.Window),
            ("Workspace switcher", "\uE8AB", snapshot => snapshot.Controls.GetValueOrDefault("Workspace switcher", "Unavailable")),
            ("Workspace", "\uE8AB", snapshot => snapshot.Workspace),
            ("Mode", "\uE713", snapshot => snapshot.Mode),
            ("Composer", "\uE8A5", snapshot => snapshot.Controls.GetValueOrDefault("Composer", "Unavailable")),
            ("Voice", "\uE720", snapshot => snapshot.Controls.GetValueOrDefault("Voice", "Unavailable")),
            ("Send", "\uE724", snapshot => snapshot.Controls.GetValueOrDefault("Send arrow", "Unavailable")),
            ("Stop", "\uE73B", snapshot => snapshot.Controls.GetValueOrDefault("Stop", "Unavailable")),
            ("Attachments", "\uE723", snapshot => snapshot.Controls.GetValueOrDefault("Attachments", "Unavailable")),
        };
        var updates = new List<Action<DesktopChatAdapter.DesktopSignals>>();
        foreach (var (label, glyph, read) in signals)
        {
            var icon = Glyph(glyph, 16);
            icon.Foreground = Muted;
            icon.Margin = new Thickness(0, 0, 6, 0);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var value = Text("Checking…", 11, Muted);
            value.MaxWidth = 190;
            row.Children.Add(icon);
            row.Children.Add(Stack(Text(label, 11, Ink, true), value));
            var tile = Card(row, 7);
            tile.Background = ColorBrush("#1C1C1C");
            tile.MinWidth = 98;
            tile.Margin = new Thickness(0, 0, 6, 6);
            if (label == "Mode") tile.Visibility = Visibility.Collapsed;
            tiles.Children.Add(tile);
            updates.Add(snapshot =>
            {
                if (label == "Mode")
                    tile.Visibility = snapshot.Workspace == "ChatGPT" ? Visibility.Visible : Visibility.Collapsed;
                var status = read(snapshot);
                value.Text = status == "Hidden while Send is visible" ? "Hidden" : status;
                var tone = status switch
                {
                    "Visible" or "Detected" or "New chat" or "ChatGPT" or "Codex" or "Chat" or "Work" => "#62D8A6",
                    "Unknown" or "Disabled" or "Multiple matches" or "Unavailable" => "#FFBE7A",
                    _ => "#C6C6C6"
                };
                icon.Foreground = value.Foreground = ColorBrush(tone);
                tile.ToolTip = $"{label}: {status}";
                System.Windows.Automation.AutomationProperties.SetName(tile, $"{label}: {status}");
            });
        }
        var searchDetails = Text("Search panel: waiting for detector.", 11, Muted);
        searchDetails.TextWrapping = TextWrapping.Wrap;
        updateTestStatus = snapshot =>
        {
            lastTestSnapshot = snapshot;
            lastTestObservation = DateTimeOffset.UtcNow;
            foreach (var update in updates) update(snapshot);
            var search = snapshot.Search;
            var searchState = search?.Open switch { true => "open", false => "closed", null => "unknown" };
            searchDetails.Text = search?.Open == true
                ? $"Search query: {search.Query ?? "(empty or unavailable)"}\n" +
                  (search.Items.Length == 0 ? "No result items detected." : string.Join("\n", search.Items.Select((item, index) => $"{index + 1}. {item}")))
                : $"Search panel: {searchState}";
        };
        var live = Card(Stack(ChatTestCaption("\uE770", "ChatGPT Desktop"), tiles, searchDetails), 14);
        live.Margin = new Thickness(0, 0, 0, 9);
        var diagnostics = new StackPanel();
        var diagnosticStatus = Text("Scan to see the controls Windows exposes.", 13, Muted);
        var scanActions = new WrapPanel { Margin = new Thickness(0, 8, 0, 6) };
        var report = "";
        var copy = Action("Copy diagnostics", () => Copy(report, "ChatGPT diagnostics copied."));
        copy.IsEnabled = false;
        scanActions.Children.Add(Action("Scan controls", async () =>
        {
            await RunChatTestAction(scanActions, diagnosticStatus, async () =>
            {
                var results = await Task.Run(() => DesktopChatAdapter.TestControls.Select(control =>
                    (control.Label, Check: DesktopChatAdapter.InspectTestControl(control.Label))).ToArray());
                diagnostics.Children.Clear();
                foreach (var (label, check) in results)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                    var icon = Glyph(check.Supported ? "\uE73E" : "\uE946", 14);
                    icon.Foreground = ColorBrush(check.Supported ? "#62D8A6" : "#FFBE7A");
                    icon.Margin = new Thickness(0, 0, 8, 0);
                    row.Children.Add(icon);
                    row.Children.Add(Stack(Text(label, 13, Ink, true), Text(check.Detail, 12, Muted)));
                    diagnostics.Children.Add(row);
                }
                report = string.Join(Environment.NewLine, results.Select(item => $"{item.Label}: {item.Check.Detail}"));
                copy.IsEnabled = true;
                return $"{results.Count(item => item.Check.Supported)} of {results.Length} controls detected.";
            });
        }));
        copy.Margin = new Thickness(6, 0, 0, 0);
        scanActions.Children.Add(copy);
        var options = BuildChatOptions(out var update);
        updateTestOptions = update;
        var controlsCard = Card(Stack(ChatTestCaption("\uE713", "Controls"), options, BuildChatTestControls()), 14);
        controlsCard.Margin = new Thickness(0, 0, 0, 9);
        var diagnosticsCard = Card(Stack(ChatTestCaption("\uE9D9", "Control scan"),
            scanActions, diagnosticStatus, diagnostics), 14);
        diagnosticsCard.Margin = new Thickness(0, 0, 0, 9);
        return (live, controlsCard, diagnosticsCard);
    }

    private UIElement BuildChatTestControls()
    {
        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 12) };
        var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var draftActions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var results = Text("Use a fresh conversation to test the composer.", 13, Muted);
        var prompt = NewChatTestPrompt();
        var promptInput = Input(prompt, "Generated test prompt");
        promptInput.IsReadOnly = true;
        void Add(WrapPanel group, string icon, string label, Func<string> action)
        {
            var button = Action(label, async () => await RunChatTestAction(panel, results, action));
            button.Content = ChatTestCaption(icon, label, 13);
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            button.Margin = new Thickness(0, 0, 6, 6);
            group.Children.Add(button);
        }

        Add(actions, "\uE710", "New chat", DesktopChatAdapter.OpenNewChat);
        Add(actions, "\uE712", "Chat menu", DesktopChatAdapter.OpenCurrentChatMenu);
        foreach (var (command, glyph, archive) in new[] { ("Archive", "\uE7B8", true), ("Delete", "\uE74D", false) })
        {
            var label = $"{command} chat";
            var button = Action(label, async () => await RunChatTestAction(panel, results, async () =>
            {
                var chat = await Task.Run(DesktopChatAdapter.ReadCurrentConversation);
                if (chat is null || chat.IsNew || string.IsNullOrWhiteSpace(chat.Title))
                    return "Open a saved chat with a detectable title first.";
                if (MessageBox.Show(this, $"{command} “{chat.Title}” in ChatGPT?", label,
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return $"{command} canceled.";
                return await Task.Run(() => DesktopChatAdapter.RunCurrentChatCommand(chat, archive));
            }));
            button.Content = ChatTestCaption(glyph, label, 13);
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            button.Margin = new Thickness(0, 0, 6, 6);
            actions.Children.Add(button);
        }

        Add(actions, "\uE73B", "Stop", () => DesktopChatAdapter.InvokeTestControl("Stop").Detail);
        Add(draftActions, "\uE70F", "Post draft", () => DesktopChatAdapter.EditDraft(prompt, false).Detail);
        Add(draftActions, "\uE74D", "Clear draft", () => DesktopChatAdapter.EditDraft(prompt, true).Detail);
        Add(draftActions, "\uE724", "Send test", () => DesktopChatAdapter.SendDraft(prompt).Detail);
        var composerReadback = Input("", "Composer readback");
        composerReadback.IsReadOnly = true;
        var readComposer = Action("Read composer", async () => await RunChatTestAction(panel, results, async () =>
        {
            var read = await Task.Run(DesktopChatAdapter.ReadCurrentComposer);
            composerReadback.Text = read.Supported ? read.Detail : "";
            return !read.Supported ? read.Detail : read.Detail.Length == 0 ? "Composer is empty." : "Composer text read.";
        }));
        readComposer.Content = ChatTestCaption("\uE8A5", "Read composer", 13);
        System.Windows.Automation.AutomationProperties.SetName(readComposer, "Read composer");
        draftActions.Children.Add(readComposer);
        async Task CopyConversationText(bool response)
        {
            if (chatTestBusy || openingChat) return;
            panel.IsEnabled = false;
            chatTestBusy = true;
            openingChat = true;
            try
            {
                var conversation = await Task.Run(DesktopChatAdapter.ReadCurrentConversation);
                var text = response ? conversation?.LastResponse : conversation?.LastMessage;
                var name = response ? "response" : "submitted message";
                if (string.IsNullOrWhiteSpace(text)) results.Text = $"No {name} could be read from this chat.";
                else Copy(text, $"Last {name} copied.");
            }
            finally
            {
                panel.IsEnabled = true;
                chatTestBusy = false;
                openingChat = false;
            }
        }
        var copyActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var (label, response) in new[] { ("Copy last submitted message", false), ("Copy last response", true) })
        {
            var button = Action(label, async () => await CopyConversationText(response));
            button.Content = ChatTestCaption("\uE8C8", label, 13);
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            button.Margin = new Thickness(0, 0, 6, 5);
            copyActions.Children.Add(button);
        }
        panel.Children.Add(ChatTestCaption("\uE8BD", "Conversation"));
        panel.Children.Add(actions);
        panel.Children.Add(copyActions);
        panel.Children.Add(ChatTestCaption("\uE8A5", "Test composer"));
        panel.Children.Add(promptInput);
        panel.Children.Add(draftActions);
        panel.Children.Add(Text("Composer readback", 12, Muted));
        panel.Children.Add(composerReadback);
        panel.Children.Add(results);
        return panel;
    }

    private static StackPanel ChatTestCaption(string glyph, string label, int size = 15)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = Glyph(glyph, size);
        icon.Foreground = ColorBrush("#61D8FF");
        icon.Margin = new Thickness(0, 0, 7, 0);
        row.Children.Add(icon);
        row.Children.Add(Text(label, size, Ink, true));
        return row;
    }

    private UIElement BuildChatTestWizard(bool detailed)
    {
        var panel = new StackPanel { Margin = new Thickness(12) };
        var buttons = new WrapPanel();
        var status = Text("Start with a fresh ChatGPT chat.", 13, Muted);
        var report = Text("", 13, Ink);
        var entries = new List<string>();
        var run = new DesktopChatLifecycle();
        var progress = new ProgressBar { Height = 5, Foreground = ColorBrush("#61D8FF"), Background = ColorBrush("#26334C"), Margin = new Thickness(0, 9, 0, 0) };
        var stepList = new StackPanel();
        var evidence = Text("", 13, Muted);
        var currentRules = new StackPanel();
        currentRules.Margin = new Thickness(0, 8, 0, 0);
        var index = 0;
        var steps = detailed ? new ChatTestStep[]
        {
            new("Select and verify Codex workspace", () => run.SelectCodexWorkspace()),
            new("Create a new chat", () => run.Create()),
            new("Detect an empty new composer", () => run.CheckNewChat()),
            new("Post the unique test prompt", () => run.Post()),
            new("Read back the composer text", () => run.CheckDraft()),
            new("Send the test prompt", () => run.Send()),
            new("Verify the last submitted message", () => run.CheckMessage()),
            new("Check status and verify the last response", () => run.CheckReply()),
            new("Verify the test chat title", () => run.CheckTitle()),
            new("Search and reopen the exact chat", () => run.Search()),
            new("Confirm title and both messages after reopening", () => run.CheckReopened()),
            new("Send a second test message", () => run.SendSecond()),
            new("Verify the second message and reply", () => run.CheckSecondReply()),
            new("Delete or archive the test chat in ChatGPT", null),
        } : DesktopChatAdapter.TestControls.Select(item =>
            new ChatTestStep(item.Label, () => DesktopChatAdapter.InspectTestControl(item.Label))).ToArray();

        var outcomes = new (string Label, string? Detail)[steps.Length];
        var next = new Button { MinHeight = 29, Background = ColorBrush("#193754") };
        var skip = new Button { Content = "Record as unavailable", Margin = new Thickness(8, 0, 0, 0) };
        var auto = new Button { Content = "Auto-run", Margin = new Thickness(8, 0, 0, 0) };
        var autoStatus = Text("", 12, Muted);
        DateTimeOffset? startedAt = null;
        var copy = Action("Copy report", () =>
        {
            RefreshReport();
            Copy(report.Text, "ChatGPT test report copied.");
        });
        void Reset()
        {
            index = 0;
            run = new DesktopChatLifecycle();
            entries.Clear();
            startedAt = null;
            autoStatus.Text = "";
            Array.Clear(outcomes);
            Update();
        }

        var promptText = Text("", 12, Muted);
        var openDeletionMenu = new Button { Content = "Clean up test chat" };
        var archive = new Button { Content = "I archived the test chat", Margin = new Thickness(8, 0, 0, 0) };
        var reset = Action("Reset", Reset);

        string Rules(int stepIndex)
        {
            var (detection, validation, confirmation) = run.StepEvidence(stepIndex);
            return $"Detection: {detection}\nValidation: {validation}\nConfirmation: {confirmation}";
        }

        void AddRuleRows(StackPanel target, int stepIndex)
        {
            var (detection, validation, confirmation) = run.StepEvidence(stepIndex);
            target.Children.Add(TestDetailRow("\uE721", "Detection", detection, "#61D8FF"));
            target.Children.Add(TestDetailRow("\uE9D9", "Validation", validation, "#B5A2FF"));
            target.Children.Add(TestDetailRow("\uE73E", "Confirmation", confirmation, "#62D8A6"));
        }

        void RecordAttempt(string detail)
        {
            var timestamp = DateTimeOffset.UtcNow;
            startedAt ??= timestamp;
            entries.Add($"[{timestamp:yyyy-MM-dd HH:mm:ss 'UTC'}] {detail}");
        }

        void RefreshReport()
        {
            var attempts = entries.Count == 0 ? "No checks recorded." : string.Join(Environment.NewLine, entries);
            if (!detailed)
            {
                report.Text = attempts;
                return;
            }

            var done = index == steps.Length;
            var summary = new List<string>
            {
                "AgentSync Desktop | Detailed ChatGPT test",
                $"Report generated: {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss 'UTC'}",
                $"Run started: {(startedAt is { } start ? start.ToString("yyyy-MM-dd HH:mm:ss 'UTC'") : "Not started")}",
                $"Current step: {(done ? "Complete" : $"{index + 1}/{steps.Length} · {steps[index].Label}")}",
                $"Current outcome: {(done ? "Completed" : outcomes[index].Label ?? "Pending")}",
                $"Auto-run: {(string.IsNullOrWhiteSpace(autoStatus.Text) ? "Idle" : autoStatus.Text)}",
                $"Expected title: {run.Title}",
                $"Expected reply: {run.Reply}",
                $"Test prompt: {run.Prompt}",
            };
            if (lastTestSnapshot is { } snapshot && lastTestObservation is { } observedAt)
            {
                summary.Add("");
                summary.Add($"Latest live observation: {observedAt:yyyy-MM-dd HH:mm:ss 'UTC'}");
                summary.Add($"Window: {snapshot.Window} | Workspace: {snapshot.Workspace} | Mode: {snapshot.Mode}");
                summary.Add($"Chat view: {snapshot.Conversation?.NewChatEvidence ?? "Unknown"}");
                summary.Add($"Title matches test: {(snapshot.Conversation?.Title == run.Title ? "Yes" : "No or unavailable")}");
                summary.Add($"Last submitted message: {(snapshot.Conversation?.LastMessage is not null ? "Detected" : "None detected")}");
                summary.Add($"Last response: {(snapshot.Conversation?.LastResponse is not null ? "Detected" : "None detected")}");
                foreach (var (label, value) in snapshot.Controls)
                    summary.Add($"{label}: {value}");
            }
            else summary.Add("Latest live observation: Unavailable");

            summary.Add("");
            summary.Add("Steps and evidence");
            foreach (var (step, number) in steps.Select((item, number) => (item, number)))
            {
                summary.Add("");
                summary.Add($"{number + 1:00} {step.Label} · {outcomes[number].Label ?? "Pending"}");
                summary.Add(Rules(number));
                summary.Add($"Observed: {outcomes[number].Detail ?? "Waiting to run."}");
            }
            summary.Add("");
            summary.Add("Timestamped attempts");
            summary.Add(attempts);
            report.Text = string.Join(Environment.NewLine, summary);
        }

        openDeletionMenu.Click += async (_, _) =>
        {
            if (index >= steps.Length || steps[index].Run is not null) return;
            await RunChatTestAction(buttons, status, async () =>
            {
                if (MessageBox.Show(this, $"Delete “{run.Title}” if Delete is available, or archive it otherwise?",
                    "Confirm test chat cleanup", MessageBoxButton.YesNo, MessageBoxImage.Question,
                    MessageBoxResult.No) != MessageBoxResult.Yes)
                    return "Cleanup canceled.";
                var result = await Task.Run(() => run.CleanUpTestChat());
                RecordAttempt($"{index + 1}. {result}");
                outcomes[index] = (result.Contains(" requested for “", StringComparison.Ordinal)
                    ? "Awaiting confirmation" : "Retry", result);
                return result;
            });
            Update();
        };
        openDeletionMenu.Margin = new Thickness(8, 0, 0, 0);

        void Update()
        {
            var done = index == steps.Length;
            next.IsEnabled = !done;
            openDeletionMenu.Visibility = detailed && !done && steps[index].Run is null
                ? Visibility.Visible : Visibility.Collapsed;
            archive.Visibility = openDeletionMenu.Visibility;
            next.Content = done ? "Complete" : steps[index].Run is null ? "I deleted the test chat" :
                outcomes[index].Label == "Retry" ? "Retry check" : index == 0 ? "Start" : "Run next check";
            skip.IsEnabled = !detailed && !done && outcomes[index].Label == "Retry";
            copy.IsEnabled = detailed || entries.Count > 0;
            auto.IsEnabled = !done;
            progress.Maximum = steps.Length;
            progress.Value = index;
            var unavailable = outcomes.Count(outcome => outcome.Label == "Unavailable");
            status.Text = done ? $"{index} of {steps.Length} recorded · {unavailable} unavailable" :
                $"Step {index + 1} of {steps.Length} · {steps[index].Label}";
            evidence.Text = done ? "Review the report for the result of each check." : outcomes[index].Detail ??
                (steps[index].Run is null ? "Select Clean up test chat. AgentSync chooses Delete if available, otherwise Archive. Confirm the result in ChatGPT and record the matching action here." :
                detailed ? "Waiting to run this check." : "This check reads the current ChatGPT window.");
            currentRules.Children.Clear();
            if (detailed && !done) AddRuleRows(currentRules, index);
            promptText.Text = $"Title: {run.Title}\nExpected reply: {run.Reply}\n\n{run.Prompt}";
            RefreshReport();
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
                var badge = new StackPanel { Orientation = Orientation.Horizontal, Width = 99 };
                var stateIcon = Glyph(state switch
                {
                    "Passed" or "Confirmed" => "\uE73E",
                    "Retry" or "Unavailable" => "\uE946",
                    "Current" => "\uE768",
                    _ => "\uE739"
                }, 12);
                stateIcon.Foreground = tone;
                stateIcon.Margin = new Thickness(0, 0, 5, 0);
                badge.Children.Add(stateIcon);
                badge.Children.Add(Text(state, 12, tone, true));
                DockPanel.SetDock(badge, Dock.Right);
                row.Children.Add(badge);
                row.Children.Add(Text($"{i + 1:00}  {steps[i].Label}", 13, i == index ? Ink : Muted, i == index));
                if (detailed)
                {
                    var description = new StackPanel();
                    AddRuleRows(description, i);
                    if (outcomes[i].Detail is { } observation)
                        description.Children.Add(TestDetailRow("\uE8A5", "Observed result", observation, "#E8E8E8"));
                    description.Margin = new Thickness(8, 4, 0, 7);
                    stepList.Children.Add(new Expander { Header = row, Content = description, Foreground = Ink });
                }
                else stepList.Children.Add(row);
            }
        }

        var stopAuto = new Button { Content = "Stop auto-run", Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };


        async Task<bool> RunStep(CancellationToken cancellationToken, bool waitForResult)
        {
            startedAt ??= DateTimeOffset.UtcNow;
            var stepIndex = index;
            var step = steps[stepIndex];
            var started = Stopwatch.StartNew();
            var budget = !waitForResult ? TimeSpan.Zero : stepIndex switch
            {
                2 or 6 => TimeSpan.FromSeconds(10),
                7 or 12 => TimeSpan.FromSeconds(45),
                _ => TimeSpan.Zero
            };
            var observed = await DesktopChatService.Check(step.Run ?? run.CheckAutomaticCleanup, budget, TimeSpan.FromMilliseconds(500),
                detail => autoStatus.Text = $"Waiting on step {stepIndex + 1} · {detail}", cancellationToken);
            if (observed is not { } result) return false;
            RecordAttempt($"{stepIndex + 1}. {step.Label} · {result.Result} ({started.ElapsedMilliseconds} ms)");
            outcomes[stepIndex] = (result.Ready ? "Passed" : "Retry", result.Result);
            if (result.Ready) index++;
            Update();
            return result.Ready;
        }

        stopAuto.Click += (_, _) =>
        {
            chatAutoRun?.Cancel();
            stopAuto.IsEnabled = false;
            autoStatus.Text = "Stopping after the current check…";
        };
        var cleanupTitle = Text("", 13, Ink, true);
        var cleanupButtons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var cleanupApproval = Card(Stack(
            ChatTestCaption("\uE7BA", "Run with automatic cleanup", 16),
            Text("Auto-run will clean up this temporary chat when the test finishes.", 13, Muted),
            cleanupTitle,
            Text("Delete is permanent. If Delete is unavailable, Auto-run will use Archive.", 12, Muted),
            cleanupButtons), 14);
        cleanupApproval.Background = ColorBrush("#172235");
        cleanupApproval.BorderBrush = ColorBrush("#426484");
        cleanupApproval.Margin = new Thickness(0, 12, 0, 0);
        cleanupApproval.Visibility = Visibility.Collapsed;
        var approve = Action("Start Auto-run", async () =>
        {
            cleanupApproval.Visibility = Visibility.Collapsed;
            buttons.IsEnabled = true;
            await StartAutoRun();
        }, true);
        var cancelApproval = Action("Cancel", () =>
        {
            cleanupApproval.Visibility = Visibility.Collapsed;
            buttons.IsEnabled = true;
            auto.Focus();
        });
        cancelApproval.Margin = new Thickness(8, 0, 0, 0);
        cleanupButtons.Children.Add(approve);
        cleanupButtons.Children.Add(cancelApproval);
        auto.Click += (_, _) =>
        {
            if (chatTestBusy || openingChat || index >= steps.Length) return;
            cleanupTitle.Text = run.Title;
            cleanupApproval.Visibility = Visibility.Visible;
            buttons.IsEnabled = false;
            cancelApproval.Focus();
            cleanupApproval.BringIntoView();
        };

        async Task StartAutoRun()
        {
            if (chatTestBusy || openingChat || index >= steps.Length) return;
            using var cancellation = new CancellationTokenSource();
            chatAutoRun = cancellation;
            stopAuto.IsEnabled = true;
            stopAuto.Visibility = Visibility.Visible;
            autoStatus.Text = "Auto-run started.";
            try
            {
                await RunChatTestAction(buttons, status, async () =>
                {
                    await DesktopChatService.Advance(
                        () => index < steps.Length,
                        token =>
                        {
                            autoStatus.Text = $"Auto-running step {index + 1} of {steps.Length}…";
                            return RunStep(token, waitForResult: true);
                        }, cancellation.Token);
                    autoStatus.Text = cancellation.IsCancellationRequested ? "Auto-run stopped." :
                        index == steps.Length ? "Auto-run completed." : steps[index].Run is null
                            ? "Auto-run paused while verifying cleanup. Review the current check."
                            : "Auto-run paused. Review the current check before continuing.";
                    return autoStatus.Text;
                });
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                autoStatus.Text = "Auto-run stopped.";
            }
            finally
            {
                chatAutoRun = null;
                stopAuto.Visibility = Visibility.Collapsed;
                Update();
            }
        }

        archive.Click += (_, _) =>
        {
            if (chatTestBusy || openingChat || index >= steps.Length || steps[index].Run is not null) return;
            if (MessageBox.Show(this, $"Did you archive only “{run.Title}” using its Chat actions menu?",
                "Confirm test chat archive", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            RecordAttempt($"{index + 1}. Archive confirmed by operator.");
            outcomes[index++] = ("Confirmed", "Archive confirmed by operator.");
            autoStatus.Text = "Cleanup completed with Archive.";
            Update();
        };
        next.Click += async (_, _) =>
        {
            if (chatTestBusy || openingChat || index >= steps.Length) return;
            var step = steps[index];
            if (step.Run is null)
            {
                await RunChatTestAction(buttons, status, async () =>
                {
                    var deletion = await Task.Run(run.CanConfirmDeletion);
                    if (!deletion.Ready)
                    {
                        outcomes[index] = ("Retry", deletion.Result);
                        RecordAttempt($"{index + 1}. {deletion.Result}");
                        return deletion.Result;
                    }
                    if (MessageBox.Show(this, $"Did you delete only “{run.Title}” using its Chat actions menu?",
                        "Confirm test chat deletion",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                        return "Deletion confirmation is pending.";
                    RecordAttempt($"{index + 1}. {step.Label} · Confirmed by operator");
                    outcomes[index] = ("Confirmed", deletion.Result);
                    index++;
                    return deletion.Result;
                });
            }
            else
            {
                await RunChatTestAction(buttons, status, async () =>
                {
                    await RunStep(CancellationToken.None, waitForResult: false);
                    return evidence.Text;
                });
            }
            Update();
        };
        skip.Click += (_, _) =>
        {
            if (index >= steps.Length || outcomes[index].Label != "Retry") return;
            RecordAttempt($"{index + 1}. {steps[index].Label} · Recorded as unavailable");
            outcomes[index].Label = "Unavailable";
            index++;
            Update();
        };
        buttons.Children.Add(next);
        if (detailed)
        {
            buttons.Children.Add(openDeletionMenu);
            buttons.Children.Add(archive);
            buttons.Children.Add(auto);
            buttons.Children.Add(Action("Check current empty chat", async () =>
                await RunChatTestAction(buttons, status, () =>
                {
                    var check = DesktopChatService.CheckNewView();
                    return (check.Ready ? "Ready. " : "Paused. ") + check.Result;
                })));
        }
        else buttons.Children.Add(skip);
        reset.Margin = new Thickness(8, 0, 0, 0);
        copy.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(reset);
        buttons.Children.Add(copy);
        if (detailed)
        {
            var copyTitle = Action("Copy test title", () => Copy(run.Title, "Test chat title copied."));
            copyTitle.Margin = new Thickness(8, 0, 0, 0);
            buttons.Children.Add(copyTitle);
        }
        buttons.Margin = new Thickness(0, 12, 0, 0);

        var title = Text(detailed ? "ChatGPT walkthrough" : "Control detector walkthrough", 21, Ink, true);
        var intro = Text(detailed ? "Create, verify, find, and clean up one temporary chat." :
            "Check the controls exposed by the active ChatGPT window.", 13, Muted);
        var header = Card(Stack(title, intro, progress), 14);
        var currentStep = Card(detailed ? Stack(status, evidence, currentRules, buttons, cleanupApproval, stopAuto, autoStatus) :
            Stack(status, evidence, buttons), 14);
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

    private static UIElement TestDetailRow(string glyph, string label, string detail, string color)
    {
        var tone = ColorBrush(color);
        var icon = Glyph(glyph, 14);
        icon.Foreground = tone;
        icon.Margin = new Thickness(0, 2, 9, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(Stack(Text(label, 12, tone, true), Text(detail, 12, Muted)));
        return row;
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
