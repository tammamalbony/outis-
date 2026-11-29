using System.Windows;
using System.Windows.Controls;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private void ShowWorkflowHelp()
    {
        var flow = new StackPanel();
        flow.Children.Add(WorkflowHelpNode("\uE898", "Chrome extension", "Submit a TODO",
            "Pair Chrome with the local server, then upload the file from AgentSync 2 workflows. Each file gets its own workflow ID. The server queues the file if Desktop or the repository is busy."));
        flow.Children.Add(WorkflowHelpArrow("Server assigns the workflow to Desktop"));
        flow.Children.Add(WorkflowHelpNode("\uE8A7", "ChatGPT Desktop · Coordinator", "Plan and prepare the repository",
            "Desktop starts the coordinator chat, verifies its identity and instructions, and records the ordered task list. The coordinator prepares the workflow branch and opens or finds its PR. The server checks the repository, base, head branch, and commit before releasing the first task."));
        flow.Children.Add(WorkflowHelpArrow("Verified PR, task, and assigned A0 ID"));
        flow.Children.Add(WorkflowHelpNode("\uE77B", "Chrome · A0 and A1–A5", "Run the current task",
            "Chrome starts A0 with its identity and supervisor instructions. A0 gathers missing decisions from the user and plans worker assignments. Worker dispatch follows the server's accepted plan and dependencies. Unassigned workers are shown as skipped for the pass."));
        flow.Children.Add(WorkflowHelpArrow("A0 report goes to Desktop · coordinator reply returns to A0", "\uE8AB"));
        flow.Children.Add(WorkflowHelpNode("\uE8F1", "Chrome ↔ Server ↔ Desktop", "Review results and escalate blockers",
            "A0 reports findings or asks the coordinator for help with work it cannot do in Chrome. Desktop opens the registered coordinator chat, records its reply, and Chrome delivers it to the registered A0 chat. Check the dashboard for each agent's state and the current task."));
        flow.Children.Add(WorkflowHelpArrow("A0 sends Finish · coordinator reviews and returns the outcome"));
        flow.Children.Add(WorkflowHelpNode("\uE73E", "Server and Chrome", "Confirm Finish and clean up",
            "With the Delete task chats and archive coordinator policy, the server records task completion after A0 receives the approved Finish reply. Chrome deletes the task's verified, registered chats. The server waits for cleanup confirmation before advancing."));
        var outcomes = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(4, 0, 0, 0) };
        var more = Stack(WorkflowHelpArrow("Tasks remain"), WorkflowHelpNode("\uE72C", "Next task",
            "Start a fresh A0", "The same coordinator stays linked. The next task starts in a fresh A0 chat with the previous summary."));
        var done = Stack(WorkflowHelpArrow("Final task"), WorkflowHelpNode("\uE7B8", "Workflow complete",
            "Archive the coordinator", "Desktop archives the exact coordinator chat. The server then marks the workflow complete."));
        more.Margin = new Thickness(0, 0, 5, 0);
        done.Margin = new Thickness(5, 0, 0, 0);
        outcomes.Children.Add(more);
        outcomes.Children.Add(done);
        flow.Children.Add(outcomes);
        DashboardSection(Page, "\uE8AB", "How workflows run", flow);

        var tips = Stack(
            WorkflowHelpTip("Track progress", "Open Dashboard to see the workflow, task list, percentage, agent states, and cleanup status."),
            WorkflowHelpTip("Pause or recover", "Use Pause all to stop new dispatch. Running replies can finish. Use recovery controls to inspect an uncertain send or open a draft with saved context."),
            WorkflowHelpTip("Check a stalled handoff", "Check the server and Chrome pairing, ChatGPT site access, and the registered chat title. If Desktop asks for an exact title, use the title shown in the status message."));
        DashboardSection(Page, "\uE897", "Tracking and recovery", tips, DashboardAction("Open Dashboard", "\uE80F", () => Show("Dashboard")));
    }

    private static Border WorkflowHelpNode(string icon, string owner, string title, string details)
    {
        var caption = DashboardCaption(icon, owner, DashboardAccent, 12);
        var heading = Text(title, 16, Ink, true);
        heading.Margin = new Thickness(0, 6, 0, 4);
        var body = Text(details, 13, Muted);
        body.LineHeight = 20;
        return DashboardCard(Stack(caption, heading, body), DashboardTile, 12);
    }

    private static DockPanel WorkflowHelpArrow(string label, string icon = "\uE74B")
    {
        var arrow = new DockPanel { Margin = new Thickness(10, 8, 0, 8) };
        arrow.Children.Add(DashboardIcon(icon, DashboardAccent, 12));
        arrow.Children.Add(Text(label, 12, DashboardAccent, true));
        return arrow;
    }

    private static StackPanel WorkflowHelpTip(string title, string details)
    {
        var tip = Stack(Text(title, 13, Ink, true), Text(details, 13, Muted));
        tip.Margin = new Thickness(0, 0, 0, 10);
        return tip;
    }
}
