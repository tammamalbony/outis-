using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private static readonly Brush HelpChrome = ColorBrush("#60DCC5");
    private static readonly Brush HelpDesktop = ColorBrush("#BBA6FF");
    private static readonly Brush HelpServer = ColorBrush("#7FB7FF");
    private static readonly Brush HelpGitHub = ColorBrush("#F8CE80");

    private static void ShowWorkflowArchitecture(Panel target)
    {
        var clients = new UniformGrid { Columns = 2 };
        clients.Children.Add(WorkflowHelpNode("", HelpChrome, "WXT · React · TypeScript", "Chrome extension",
            "Submits each TODO and runs task-specific A0 and assigned A1–A5 chats."));
        clients.Children.Add(WorkflowHelpNode("", HelpDesktop, "C# · WPF", "AgentSync Desktop",
            "Runs the persistent coordinator chat, shows workflow state, and provides operator controls."));
        ((FrameworkElement)clients.Children[0]).Margin = new Thickness(0, 0, 5, 0);
        ((FrameworkElement)clients.Children[1]).Margin = new Thickness(5, 0, 0, 0);
        var links = new UniformGrid { Columns = 2 };
        links.Children.Add(WorkflowHelpArrow("TODOs, commands and reports ↕"));
        links.Children.Add(WorkflowHelpArrow("Planning, summaries and approvals ↕"));
        var server = WorkflowHelpNode("", HelpServer, "Python · SQLite", "Local workflow server",
            "Owns workflow IDs, task order, conversation identities, command delivery, and completion. It stores the state both clients display.");
        var dependencies = new UniformGrid { Columns = 2 };
        dependencies.Children.Add(WorkflowHelpNode("", HelpServer, "MCP", "Tool connection",
            "Gives supported chats access to local server tools."));
        dependencies.Children.Add(WorkflowHelpNode("", HelpGitHub, "GitHub", "Repository and PR",
            "Holds source code and deliverables. The server checks the PR against the workflow repository and branches."));
        ((FrameworkElement)dependencies.Children[0]).Margin = new Thickness(0, 0, 5, 0);
        ((FrameworkElement)dependencies.Children[1]).Margin = new Thickness(5, 0, 0, 0);
        DashboardSection(target, "", "System architecture",
            Stack(clients, links, server, WorkflowHelpArrow("Tool access and repository verification"), dependencies));
        DashboardSection(target, "", "Who owns the work", Stack(
            WorkflowHelpTip("Coordinator · one chat per workflow", "Plans tasks, prepares the repository, reviews reports, and carries context forward."),
            WorkflowHelpTip("A0 · one supervisor per task", "Handles user questions, coordinates workers, and decides when to request Finish."),
            WorkflowHelpTip("A1–A5 · assigned workers", "Execute scoped work in dependency order and return status and evidence.")));
    }

    private static void ShowWorkflowHandoffs(Panel target)
    {
        DashboardSection(target, "", "TODO to first task", WorkflowSequence(
            ("Chrome", "Server", "Register the TODO and repository settings"),
            ("Server", "Desktop", "Assign or queue the workflow"),
            ("Desktop", "Coordinator", "Confirm identity and send planning instructions"),
            ("Coordinator", "Server", "Submit the ordered task list"),
            ("Coordinator", "GitHub", "Prepare the workflow branch and PR"),
            ("Server", "Chrome A0", "Release the task after PR verification")));
        DashboardSection(target, "", "Worker pass and coordinator review", WorkflowSequence(
            ("A0", "A1–A5", "Dispatch scoped work when dependencies are ready"),
            ("A1–A5", "A0", "Return results, evidence, or blockers"),
            ("Chrome", "Server", "Record A0’s report or Finish request"),
            ("Desktop", "Coordinator", "Post it into the registered coordinator chat"),
            ("Server", "Chrome A0", "Queue and deliver the coordinator’s reply"),
            ("Chrome", "Server", "Confirm approved Finish; apply task-level deletion only if selected"),
            ("Server", "Chrome A0", "Start the next task with the saved summary when tasks remain"),
            ("Operator", "Server", "Verify final task evidence and approve closeout; server rechecks the PR"),
            ("Server", "Chrome or Desktop", "Apply final retention or archive policy and confirm completion")));
        DashboardSection(target, "", "Agent prompt stages", Stack(
            WorkflowHelpTip("A · Initialize", "Confirm the workflow, agent, and conversation identity."),
            WorkflowHelpTip("B · Instructions", "Acknowledge the role and wait for assigned work."),
            WorkflowHelpTip("C · Work", "Run the assigned scope and return a structured result."),
            WorkflowHelpTip("D · Follow up", "Continue the task after feedback or a resolved dependency."),
            WorkflowHelpTip("E · Finish", "Acknowledge the scoped result and save the evidence.")));
    }

    private static StackPanel WorkflowSequence(params (string From, string To, string Message)[] messages)
    {
        var sequence = new StackPanel();
        foreach (var (from, to, message) in messages)
        {
            var roles = new Grid();
            roles.ColumnDefinitions.Add(new ColumnDefinition());
            roles.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            roles.ColumnDefinitions.Add(new ColumnDefinition());
            var sender = Text(from, 12, HelpChrome, true);
            var arrow = Text("→", 14, HelpServer, true);
            arrow.Margin = new Thickness(8, 0, 8, 0);
            var recipient = Text(to, 12, HelpDesktop, true);
            recipient.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(arrow, 1);
            Grid.SetColumn(recipient, 2);
            roles.Children.Add(sender);
            roles.Children.Add(arrow);
            roles.Children.Add(recipient);
            var body = Text(message, 13, Ink);
            body.Margin = new Thickness(0, 4, 0, 0);
            var step = DashboardCard(Stack(roles, body), DashboardTile, 9);
            step.Margin = new Thickness(0, 0, 0, 6);
            sequence.Children.Add(step);
        }
        return sequence;
    }
}
