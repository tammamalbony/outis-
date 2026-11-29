using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private void ShowWorkflowHelp()
    {
        Page.Children.Add(Text("AgentSync 2 · Architecture and workflow", 25, Ink, true));
        var tabs = new WrapPanel { Margin = new Thickness(0, 8, 0, 12) };
        var content = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var sections = new (string Label, string Icon, Action<Panel> Render)[]
        {
            ("Architecture", "\uE943", ShowWorkflowArchitecture),
            ("Lifecycle", "\uE8AB", ShowWorkflowLifecycle),
            ("Handoffs", "\uE8A7", ShowWorkflowHandoffs),
            ("Recovery", "\uE777", ShowWorkflowRecovery)
        };
        var buttons = new List<Button>();
        void Select(int index)
        {
            var target = new StackPanel();
            sections[index].Render(target);
            content.Content = target;
            for (var i = 0; i < buttons.Count; i++)
                buttons[i].BorderBrush = i == index ? DashboardAccent : DashboardBorder;
            PageScroll.ScrollToTop();
        }
        for (var i = 0; i < sections.Length; i++)
        {
            var index = i;
            var section = sections[index];
            var button = DashboardAction(section.Label, section.Icon, () => Select(index));
            buttons.Add(button);
            tabs.Children.Add(button);
        }
        Page.Children.Add(tabs);
        Page.Children.Add(content);
        Select(0);
    }

    private void ShowWorkflowLifecycle(Panel target)
    {
        var flow = new StackPanel { MaxWidth = 650 };
        var chrome = ColorBrush("#60DCC5");
        var desktop = ColorBrush("#BBA6FF");
        var server = ColorBrush("#7FB7FF");
        var review = ColorBrush("#F8CE80");
        var complete = ColorBrush("#91DDA4");
        flow.Children.Add(WorkflowHelpNode("\uE898", chrome, "Chrome extension", "Submit a TODO",
            "Pair Chrome with the local server and upload one TODO per workflow. The server assigns a workflow ID."));
        flow.Children.Add(WorkflowHelpArrow("Waiting for available Desktop or repository capacity"));
        flow.Children.Add(WorkflowHelpNode("\uE823", server, "Queued", "Wait for assignment",
            "When capacity is already available, the server can assign the workflow immediately."));
        flow.Children.Add(WorkflowHelpArrow("Desktop accepts the assignment"));
        flow.Children.Add(WorkflowHelpNode("\uE8A7", desktop, "Planning", "Register the coordinator and build the task list",
            "Desktop initializes the coordinator, checks its exact chat identity and acknowledgment, then sends its instructions. The coordinator converts the TODO into an ordered task list with dependencies."));
        flow.Children.Add(WorkflowHelpArrow("Task list accepted"));
        flow.Children.Add(WorkflowHelpNode("\uE8F1", desktop, "Repository setup", "Prepare and verify the pull request",
            "The coordinator prepares the workflow branch and opens or finds the PR. The server verifies the repository, base, head branch, and commit. The first task is released only after verification."));
        flow.Children.Add(WorkflowHelpArrow("Verified PR, active task, and assigned A0 ID"));
        flow.Children.Add(WorkflowHelpNode("\uE77B", chrome, "Executing · active task", "Initialize A0 and run worker passes",
            "Chrome starts A0 with its identity and supervisor instructions. A0 gathers decisions, scopes assignments, and follows dependencies. Accepted plans drive worker dispatch. Unassigned workers are shown as skipped for the pass."));
        flow.Children.Add(WorkflowHelpArrow("Worker results and runtime blockers ↔ coordinator replies", "\uE8AB"));
        flow.Children.Add(WorkflowHelpNode("\uE72C", review, "Executing · review loop", "Review the pass and decide what’s next",
            "A0 can request another pass, ask the user for a decision, or send a report to the Desktop coordinator. Chrome delivers the captured coordinator reply to the registered A0 chat. Follow-up work returns to the same task."));
        flow.Children.Add(WorkflowHelpArrow("Finish approved and delivered to A0"));
        flow.Children.Add(WorkflowHelpNode("\uE73E", server, "Task finish", "Apply the selected conversation policy",
            "Delete policy: wait for verified removal of the exact task chats. Retain or archive policy: keep task conversations, retire their role slots, and advance without deleting. An uncertain deletion remains pending."));
        var outcomes = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        flow.Children.Add(WorkflowHelpArrow("Task policy gate passed"));
        var branches = new Grid { Height = 11 };
        var split = new Border { BorderBrush = DashboardBorder, BorderThickness = new Thickness(2, 2, 2, 0) };
        // Align the split with the centers of the two outcome columns.
        for (var column = 0; column < 4; column++) branches.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(split, 1);
        Grid.SetColumnSpan(split, 2);
        branches.Children.Add(split);
        flow.Children.Add(branches);
        var more = Stack(WorkflowHelpArrow("Tasks remain"), WorkflowHelpNode("\uE72C", chrome, "Next task",
            "Loop back to Executing", "A fresh A0 receives the next task and the previous summary. The same coordinator stays linked."));
        var done = Stack(WorkflowHelpArrow("Final task"), WorkflowHelpNode("\uE946", review, "Waiting for approval",
            "Verify final repository evidence", "The local operator checks task evidence and confirms closeout; the server rechecks the open PR. See the pending tests guide for the CLI command."),
            WorkflowHelpArrow("Closeout approved"), WorkflowHelpNode("\uE7B8", complete, "Workflow complete",
            "Apply final conversation policy", "Retain keeps every chat. Archive queues all registered chats. Delete policy archives the Desktop coordinator after task chats were deleted. Completion waits for confirmed required cleanup."));
        more.Margin = new Thickness(0, 0, 5, 0);
        done.Margin = new Thickness(5, 0, 0, 0);
        outcomes.Children.Add(more);
        outcomes.Children.Add(done);
        flow.Children.Add(outcomes);
        DashboardSection(target, "\uE8AB", "Workflow lifecycle", flow);
    }

    private void ShowWorkflowRecovery(Panel target)
    {
        var review = ColorBrush("#F8CE80");

        var interruptions = new StackPanel { MaxWidth = 650 };
        foreach (var (icon, state, reason, transition) in new[]
        {
            ("\uE946", "Waiting for user", "A decision blocks the current stage.",
                "Record the decision to continue that stage."),
            ("\uE769", "Paused", "A workflow was paused before the next dispatch.",
                "Resume returns it to its previous stage. Pause all controls dispatch across workflows."),
            ("\uE777", "Recovering", "A prompt, chat, or ownership claim needs reconciliation.",
                "Verify what happened before resuming. Keep the saved evidence if delivery is uncertain."),
            ("\uE71A", "Cancelled or failed", "The workflow was stopped or ended unsuccessfully.",
                "Inspect the recorded state and errors in Dashboard.")
        })
        {
            var node = WorkflowHelpNode(icon, review, state, reason, transition);
            node.Margin = new Thickness(0, 0, 0, 8);
            interruptions.Children.Add(node);
        }
        DashboardSection(target, "\uE946", "When a workflow stops progressing", interruptions);

        var tips = Stack(
            WorkflowHelpTip("Track progress", "Open Dashboard to see the workflow, task list, percentage, agent states, and cleanup status."),
            WorkflowHelpTip("Pause or recover", "Use Pause all to stop new dispatch. Running replies can finish. Use recovery controls to inspect an uncertain send or open a draft with saved context."),
            WorkflowHelpTip("Check a stalled handoff", "Check the server and Chrome pairing, ChatGPT site access, and the registered chat title. If Desktop asks for an exact title, use the title shown in the status message."));
        DashboardSection(target, "\uE897", "Tracking and recovery", tips, DashboardAction("Open Dashboard", "\uE80F", () => Show("Dashboard")));
    }

    private static Border WorkflowHelpNode(string icon, Brush tone, string owner, string title, string details)
    {
        var glyph = DashboardIcon(icon, tone, 19);
        glyph.Margin = new Thickness(0);
        var badge = DashboardCard(glyph, DashboardSurface, 8);
        badge.BorderBrush = tone;
        badge.VerticalAlignment = VerticalAlignment.Top;
        badge.Margin = new Thickness(0, 0, 11, 0);
        var heading = Text(title, 16, Ink, true);
        heading.Margin = new Thickness(0, 3, 0, 5);
        var body = Text(details, 13, Muted);
        body.LineHeight = 20;
        var layout = new DockPanel();
        layout.Children.Add(badge);
        layout.Children.Add(Stack(Text(owner, 12, tone, true), heading, body));
        var node = DashboardCard(layout, DashboardTile, 13);
        node.BorderBrush = tone;
        node.BorderThickness = new Thickness(3, 1, 1, 1);
        return node;
    }

    private static StackPanel WorkflowHelpArrow(string label, string icon = "\uE74B")
    {
        var line = new Border { Width = 2, Height = 10, Background = DashboardBorder, HorizontalAlignment = HorizontalAlignment.Center };
        var caption = Text(label, 12, DashboardAccent, true);
        caption.TextAlignment = TextAlignment.Center;
        caption.Margin = new Thickness(4, 3, 4, 1);
        var arrow = DashboardIcon(icon, DashboardAccent, 13);
        arrow.Margin = new Thickness(0, 0, 0, 3);
        arrow.HorizontalAlignment = HorizontalAlignment.Center;
        return Stack(line, caption, arrow);
    }

    private static StackPanel WorkflowHelpTip(string title, string details)
    {
        var tip = Stack(Text(title, 13, Ink, true), Text(details, 13, Muted));
        tip.Margin = new Thickness(0, 0, 0, 10);
        return tip;
    }
}
