using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private static readonly Brush DashboardSurface = ColorBrush("#141C27");
    private static readonly Brush DashboardTile = ColorBrush("#1A2533");
    private static readonly Brush DashboardBorder = ColorBrush("#2D3E52");
    private static readonly Brush DashboardAccent = ColorBrush("#A9CBFF");

    private static Border DashboardCard(UIElement child, Brush surface, double padding) => new()
    {
        Child = child, Background = surface, BorderBrush = DashboardBorder, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12), Padding = new Thickness(padding)
    };

    private static TextBlock DashboardIcon(string glyph, Brush color, double size = 15)
    {
        var icon = Glyph(glyph, size);
        icon.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        icon.Foreground = color;
        icon.Margin = new Thickness(0, 0, 8, 0);
        return icon;
    }

    private static StackPanel DashboardCaption(string glyph, string label, Brush color, double size = 15)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(DashboardIcon(glyph, color, size));
        row.Children.Add(Text(label, size, color, true));
        return row;
    }

    private static Button DashboardAction(string label, string glyph, Action handler, bool primary = false)
    {
        var button = Action(label, handler);
        var color = primary ? ColorBrush("#101926") : Ink;
        button.Content = DashboardCaption(glyph, label, color, 12);
        button.Background = primary ? DashboardAccent : DashboardTile;
        button.BorderBrush = primary ? DashboardAccent : DashboardBorder;
        button.Padding = new Thickness(11, 7, 11, 7);
        button.Margin = new Thickness(0, 6, 7, 0);
        System.Windows.Automation.AutomationProperties.SetName(button, label);
        return button;
    }

    private static Border DashboardStatus(string glyph, string label, TextBlock value)
    {
        value.Margin = new Thickness(0, 5, 0, 0);
        var card = DashboardCard(Stack(DashboardCaption(glyph, label, DashboardAccent, 12), value), DashboardTile, 12);
        card.MinWidth = 150;
        card.Margin = new Thickness(0, 0, 8, 6);
        return card;
    }

    private static Expander DashboardExpander(string label, UIElement content) => new()
    {
        Header = Text(label, 13, DashboardAccent, true), Foreground = Ink,
        Content = content, Margin = new Thickness(0, 8, 0, 0)
    };

    private static void DashboardSection(Panel target, string glyph, string label, UIElement content, params Button[] actions)
    {
        var stack = Stack(DashboardCaption(glyph, label, Ink, 17), content);
        ((FrameworkElement)content).Margin = new Thickness(0, 10, 0, 0);
        if (actions.Length > 0)
        {
            var controls = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var action in actions) controls.Children.Add(action);
            stack.Children.Add(controls);
        }
        var card = DashboardCard(stack, DashboardSurface, 15);
        card.Margin = new Thickness(0, 0, 0, 11);
        target.Children.Add(card);
    }

    private Border BuildWorkflowCard(JsonElement workflow)
    {
        var id = WorkflowV2Client.RequiredString(workflow, "workflowId");
        var title = ReadText(workflow, "name") ?? id;
        var state = ReadText(workflow, "state");
        var progress = workflow.GetProperty("progressPercent").GetInt32();
        var completed = workflow.GetProperty("completedTaskCount").GetInt32();
        var total = workflow.GetProperty("taskCount").GetInt32();
        var profile = ReadText(workflow, "chromeProfile");
        var tone = DashboardStateTone(state);

        var stateBadge = Text(DashboardStateLabel(state), 12, tone, true);
        stateBadge.Margin = new Thickness(0, 5, 0, 2);
        var summary = Stack(Text(title, 15, Ink, true), stateBadge,
            Text(profile is null ? $"{completed}/{total} tasks complete" : $"{completed}/{total} tasks complete · {profile}", 12, Muted));
        var progressLine = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var value = Text($"{progress}%", 12, DashboardAccent, true);
        value.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(value, Dock.Right);
        progressLine.Children.Add(value);
        var bar = new ProgressBar { Maximum = 100, Value = progress, Height = 5,
            Background = DashboardBorder, BorderThickness = new Thickness(0), Foreground = DashboardAccent };
        System.Windows.Automation.AutomationProperties.SetName(bar, "Workflow completion");
        progressLine.Children.Add(bar);

        var agents = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
        if (workflow.TryGetProperty("agentTracking", out var rows) && rows.ValueKind == JsonValueKind.Array)
            foreach (var agent in rows.EnumerateArray()) agents.Children.Add(BuildAgentTile(agent));
        var details = DashboardExpander("Agent status", Stack(Text(id, 11, Muted), agents));
        details.IsExpanded = expandedWorkflowStatus.Contains(id);
        details.Expanded += (_, _) => expandedWorkflowStatus.Add(id);
        details.Collapsed += (_, _) => expandedWorkflowStatus.Remove(id);

        var card = DashboardCard(Stack(summary, progressLine, details), DashboardTile, 12);
        card.Margin = new Thickness(0, 8, 0, 0);
        return card;
    }

    private static Border BuildAgentTile(JsonElement agent)
    {
        var slot = ReadText(agent, "slot");
        var name = slot == "PLANNING" ? "Coordinator" : slot ?? "Agent";
        var state = ReadText(agent, "state");
        var status = ReadText(agent, "assignment") == "NOT_REQUIRED" ? "SKIPPED" :
            ReadText(agent, "outcome") ?? ReadText(agent, "promptState") ?? state;
        var connectivity = state == "NOT_INITIALIZED" ? null : IsTrue(agent, "connected") ? "Connected" : "Offline";
        var content = Stack(DashboardCaption(slot == "PLANNING" ? "\uE8A7" : "\uE77B", name, Ink, 12),
            Text(DashboardStateLabel(status), 12, DashboardStateTone(status), true));
        if (connectivity is not null) content.Children.Add(Text(connectivity, 11, Muted));
        var tile = DashboardCard(content, DashboardSurface, 8);
        tile.Width = 137;
        tile.Margin = new Thickness(0, 0, 6, 6);
        tile.ToolTip = ReadText(agent, "agentId") ?? name;
        return tile;
    }

    private static string DashboardStateLabel(string? state) => state switch
    {
        null => "Unknown",
        "EXECUTING_TASKS" => "Executing",
        "PREPARING_TASK_LIST" => "Planning",
        "REPOSITORY_PREFLIGHT" => "Repository setup",
        "NOT_INITIALIZED" => "Not initialized",
        "RESPONSE_CAPTURED" => "Response saved",
        "SUBMISSION_PENDING" => "Sending",
        _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(state.Replace('_', ' ').ToLowerInvariant())
    };

    private static Brush DashboardStateTone(string? state) => ColorBrush(state switch
    {
        "COMPLETED" or "WORK_COMPLETE" or "READY" or "RESPONSE_CAPTURED" => "#86DDB5",
        "FAILED" or "CANCELLED" or "BLOCKED" => "#FBA8A8",
        "PAUSED" or "RECOVERING" or "RECONCILING" or "WAITING_FOR_APPROVAL" or "WAITING_FOR_USER" => "#F4C57D",
        "EXECUTING_TASKS" or "SUBMITTED" or "PREPARING_TASK_LIST" or "SUBMISSION_PENDING" => "#A9CBFF",
        _ => "#B9C8D8"
    });
}
