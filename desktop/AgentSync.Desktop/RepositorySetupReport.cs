using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private static readonly (string Title, string Detection, string Validation, string Confirmation)[] RepositorySetupSteps =
    [
        ("Find the queued A0 run", "Read the Desktop queue from the local server.",
            "Match the run ID, A0 slot, and exact chat name.", "Find the pending entry or recover a previously confirmed registration."),
        ("Prepare the chat", "Read the active window, Stop indicator, and composer.",
            "Verify a fresh chat with an empty composer or recover this run's exact prompt.",
            "Identify the chat that can safely receive initialization."),
        ("Submit initialization", "Find the composer and Send control.",
            "Read back the exact initialization draft and record send intent.",
            "Detect Send activation or recover the submitted prompt from the transcript."),
        ("Verify and register A0", "Read the latest prompt, reply, and conversation title.",
            "Match the initialization turn and AGENTSYNC READY A0 after generation finishes.",
            "Confirm the exact title and record initialization on the server."),
        ("Deliver test instructions", "Check that the registered chat remains active and idle.",
            "Verify the draft and record send intent.",
            "Read the exact instructions as the latest submitted turn."),
    ];

    private sealed class RepositorySetupReport(string run, string title, Uri endpoint)
    {
        internal string Run { get; } = run;
        internal string Title { get; } = title;
        internal Uri Endpoint { get; } = endpoint;
        internal DateTimeOffset Started { get; } = DateTimeOffset.Now;
        internal int CurrentStep { get; private set; }
        internal (string Status, string Detail)[] Outcomes { get; } =
            Enumerable.Repeat(("Pending", "Waiting to run."), RepositorySetupSteps.Length).ToArray();
        internal List<(DateTimeOffset At, int Step, string Status, string Detail)> Events { get; } = [];

        internal bool Record(int step, string status, string detail)
        {
            CurrentStep = step;
            if (Outcomes[step] == (status, detail)) return false;
            Outcomes[step] = (status, detail);
            if (Events.Count >= 100) Events.RemoveAt(0);
            Events.Add((DateTimeOffset.Now, step, status, detail));
            return true;
        }
    }

    private RepositorySetupReport? repositorySetupReport;
    private ContentControl? repositorySetupReportView;

    private RepositorySetupReport StartRepositorySetupReport(string run, string title, Uri endpoint)
    {
        var report = new RepositorySetupReport(run, title, endpoint);
        report.Record(0, "Running", "Starting A0 setup.");
        repositorySetupReport = report;
        RenderRepositorySetupReport();
        repositorySetupReportView?.BringIntoView();
        return report;
    }

    private void RenderRepositorySetupReport()
    {
        if ((!repositoryTestVisible && current != "Chat queue") || repositorySetupReportView is not { } view ||
            repositorySetupReport is not { } report) return;

        var confirmed = report.Outcomes.Count(item => item.Status == "Confirmed");
        var progress = new ProgressBar
        {
            Maximum = RepositorySetupSteps.Length, Value = confirmed, Height = 6,
            Foreground = ColorBrush("#61D8FF"), Background = ColorBrush("#26334C"),
            Margin = new Thickness(0, 8, 0, 8)
        };
        var stage = report.Outcomes[report.CurrentStep];
        var heading = Stack(Text("A0 setup progress", 17, Ink, true),
            Text($"{confirmed} of {RepositorySetupSteps.Length} steps confirmed · {stage.Status}", 13, Muted),
            progress, Text(stage.Detail, 13, Ink));
        var copy = Action("Copy report", () => Copy(FormatRepositorySetupReport(report), "A0 setup report copied."));
        copy.Margin = new Thickness(0, 8, 0, 8);
        heading.Children.Add(copy);

        for (var index = 0; index < RepositorySetupSteps.Length; index++)
        {
            var step = RepositorySetupSteps[index];
            var outcome = report.Outcomes[index];
            var icon = outcome.Status switch
            {
                "Confirmed" => "\uE73E",
                "Running" => "\uE916",
                "Paused" => "\uE7BA",
                _ => "\uECCA"
            };
            heading.Children.Add(new Expander
            {
                Foreground = Ink,
                Margin = new Thickness(0, 3, 0, 3),
                IsExpanded = index == report.CurrentStep && confirmed < RepositorySetupSteps.Length,
                Header = ChatTestCaption(icon, $"{index + 1}. {step.Title} · {outcome.Status}", 14),
                Content = Stack(
                    Text($"Detection · {step.Detection}", 12, Muted),
                    Text($"Validation · {step.Validation}", 12, Muted),
                    Text($"Confirmation · {step.Confirmation}", 12, Muted),
                    Text($"Observed · {outcome.Detail}", 12, Ink))
            });
        }

        view.Content = Card(heading, 14);
    }

    private static string FormatRepositorySetupReport(RepositorySetupReport report)
    {
        var completed = report.Outcomes.Count(outcome => outcome.Status == "Confirmed");
        var text = new StringBuilder()
            .AppendLine("AgentSync Desktop | Repository test A0 setup")
            .AppendLine($"Report generated: {DateTimeOffset.Now:O}")
            .AppendLine($"Attempt started: {report.Started:O}")
            .AppendLine($"Run ID: {report.Run}")
            .AppendLine($"A0 chat: {report.Title}")
            .AppendLine($"Endpoint: {report.Endpoint}")
            .AppendLine($"Progress: {completed} of {RepositorySetupSteps.Length} steps confirmed")
            .AppendLine($"Current step: {report.CurrentStep + 1} · {RepositorySetupSteps[report.CurrentStep].Title}")
            .AppendLine().AppendLine("Steps and evidence");
        for (var index = 0; index < RepositorySetupSteps.Length; index++)
        {
            var step = RepositorySetupSteps[index];
            var outcome = report.Outcomes[index];
            text.AppendLine($"{index + 1}. {step.Title} · {outcome.Status}")
                .AppendLine($"Detection: {step.Detection}")
                .AppendLine($"Validation: {step.Validation}")
                .AppendLine($"Confirmation: {step.Confirmation}")
                .AppendLine($"Observed: {outcome.Detail}").AppendLine();
        }
        text.AppendLine("Timestamped events");
        foreach (var entry in report.Events)
            text.AppendLine($"[{entry.At:O}] Step {entry.Step + 1} · {entry.Status} · {entry.Detail}");
        return text.ToString();
    }
}
