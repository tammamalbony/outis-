using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private UIElement BuildChatOptions(out Action<DesktopChatAdapter.DesktopSignals> update)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 8) };
        var state = Text("Checking ChatGPT…", 12, Muted);
        var result = Text("", 12, Muted);
        var workspace = ChatChoice("Workspace", "ChatGPT", "Codex");
        var mode = ChatChoice("ChatGPT mode", "Chat", "Work");
        var effort = new Slider
        {
            Minimum = 0, Maximum = 2, TickFrequency = 1, IsSnapToTickEnabled = true, Value = 1
        };
        AutomationProperties.SetName(effort, "Chat effort");
        var effortLabel = Text("Effort · Medium", 12, Ink, true);
        var levels = new[] { "Low", "Medium", "High" };
        effort.ValueChanged += (_, _) => effortLabel.Text = $"Effort · {levels[(int)effort.Value]}";

        async Task Apply(Func<string> action)
        {
            await RunChatTestAction(panel, result, action);
            await RefreshDesktopSignals();
        }

        var workspaceApply = Action("Switch workspace", async () =>
        {
            if (workspace.SelectedItem is string target)
                await Apply(() => DesktopChatAdapter.SwitchWorkspace(target));
        });
        workspaceApply.IsEnabled = false;
        var activeWorkspace = "Unknown";
        void RefreshWorkspaceAction() =>
            workspaceApply.IsEnabled = workspace.SelectedItem is string selected && selected != activeWorkspace;
        workspace.SelectionChanged += (_, _) => RefreshWorkspaceAction();
        var modeApply = Action("Apply mode", async () =>
        {
            if (mode.SelectedItem is string target)
                await Apply(() => DesktopChatAdapter.InvokeTestControl(target + " mode").Detail);
        });
        modeApply.IsEnabled = false;
        mode.SelectionChanged += (_, _) => modeApply.IsEnabled = mode.SelectedIndex >= 0;
        var modeGroup = Stack(Text("ChatGPT mode", 12, Ink, true), mode, modeApply);
        var effortGroup = Stack(effortLabel, effort, Action("Apply effort", async () =>
        {
            var level = (int)effort.Value;
            await Apply(() => DesktopChatAdapter.TestEffort(level).Detail);
        }));
        modeGroup.Visibility = effortGroup.Visibility = Visibility.Collapsed;

        var query = Input("", "Chat title or keyword");
        query.MaxLength = 500;
        async Task Search()
        {
            var value = query.Text.Trim();
            if (value.Length == 0)
            {
                result.Text = "Enter a chat title or keyword.";
                query.Focus();
                return;
            }
            await Apply(() => DesktopChatAdapter.Search(value));
        }
        query.KeyDown += async (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            await Search();
        };
        var search = Stack(Text("Chat title or keyword", 12, Ink, true), query,
            Action("Search chats", async () => await Search()));
        foreach (var group in new[] { Stack(Text("Workspace", 12, Ink, true), workspace, workspaceApply),
            modeGroup, effortGroup, search })
        {
            group.Margin = new Thickness(0, 7, 0, 0);
            panel.Children.Add(group);
        }
        panel.Children.Insert(0, state);
        panel.Children.Add(result);

        update = snapshot =>
        {
            state.Text = snapshot.Window == "Detected"
                ? $"Active workspace · {snapshot.Workspace}" + (snapshot.Workspace == "ChatGPT" ? $" · Mode {snapshot.Mode}" : "")
                : snapshot.Window;
            if (activeWorkspace != snapshot.Workspace || workspace.SelectedIndex < 0)
                workspace.SelectedItem = snapshot.Workspace;
            activeWorkspace = snapshot.Workspace;
            RefreshWorkspaceAction();
            modeGroup.Visibility = snapshot.Workspace == "ChatGPT" && snapshot.Conversation?.IsNew == true
                ? Visibility.Visible : Visibility.Collapsed;
            effortGroup.Visibility = snapshot.Workspace == "ChatGPT" && snapshot.Mode == "Chat" ? Visibility.Visible : Visibility.Collapsed;
        };
        return panel;
    }

    private static ComboBox ChatChoice(string label, params string[] options)
    {
        var choice = new ComboBox { ItemsSource = options, MinHeight = 28, Margin = new Thickness(0, 3, 0, 4) };
        AutomationProperties.SetName(choice, label);
        return choice;
    }
}
