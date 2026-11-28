using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AgentSync.Desktop;

internal static class Program
{
    private const string FixturePlaceholder = "An unfamiliar fixture placeholder";
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--fixture"])
        {
            RunFixture();
            return 0;
        }

        const string placeholder = "Work with Codex\r\n\u200B";
        Require(DesktopChat.NormalizeComposerText(placeholder, out var recognized) == "" &&
            recognized, "A confirmed composer placeholder must read as empty.");
        Require(DesktopChat.NormalizeComposerText("Work with Codex tomorrow", out recognized) == "Work with Codex tomorrow" &&
            !recognized, "A draft that contains a placeholder phrase must be preserved.");
        Require(DesktopChat.NormalizeComposerText(" \r\n\u200B", out _) == "",
            "Invisible editor markers must read as empty.");
        Console.WriteLine("PASS Empty composer: recognized placeholder and invisible markers.");
        using var fixture = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            ArgumentList = { "--fixture" }, UseShellExecute = false
        }) ?? throw new InvalidOperationException("Failed to start the fixture.");
        try
        {
            IntPtr handle = IntPtr.Zero;
            for (var attempt = 0; attempt < 100 && handle == IntPtr.Zero; attempt++)
            {
                Thread.Sleep(100);
                fixture.Refresh();
                handle = fixture.MainWindowHandle;
            }
            if (handle == IntPtr.Zero) throw new InvalidOperationException("Fixture window not found.");

            var window = AutomationElement.FromHandle(handle);
            var fields = DesktopChat.FindComposerControls(window);
            for (var attempt = 0; attempt < 15 && fields.Count == 0; attempt++)
            {
                Thread.Sleep(100);
                fields = DesktopChat.FindComposerControls(window);
            }
            Require(fields.Count == 1, $"Expected one composer, found {fields.Count}.");
            var composer = fields.Single();
            const string draft = "AgentSync composer test";
            Require(DesktopChat.ReadComposer(composer) == FixturePlaceholder, "Expected the exposed fixture placeholder.");
            Require(DesktopChat.ReadComposerForCheck(composer, window, out var appendOnly) == "" && appendOnly,
                "Voice should make an unknown placeholder read as empty and require append-only input.");
            ((ValuePattern)composer.GetCurrentPattern(ValuePattern.Pattern)).SetValue("");
            Require(DesktopChat.ReadComposer(composer) == "", "Expected empty initial draft.");
            Require(DesktopChat.HasComposerVoice(composer, window), "Expected Voice for an empty composer.");

            Check(DesktopChat.ChangeTestDraft(composer, window, draft, false), "Post");
            Require(DesktopChat.ReadComposer(composer) == draft, "Readback differs from posted text.");
            Require(!DesktopChat.HasComposerVoice(composer, window), "Voice must not count when Send is visible.");
            Require(DesktopChat.ReadComposerForCheck(composer, window, out _) == draft,
                "A visible Send button must keep the real draft readable.");
            Console.WriteLine("PASS Read composer: exact posted text returned.");
            var other = DesktopChat.ChangeTestDraft(composer, window, "Other draft", true);
            Require(!other.Supported && DesktopChat.ReadComposer(composer) == draft, "Clear changed a draft owned by another run.");
            Check(DesktopChat.ChangeTestDraft(composer, window, draft, true), "Clear");
            Check(DesktopChat.ChangeTestDraft(composer, window, draft, false), "Post again");
            Check(DesktopChat.SubmitTestDraft(composer, window, draft), "Send");

            var submitted = window.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "fixture-submitted"));
            Require(DesktopChat.ReadComposer(submitted) == draft, "The fixture did not receive the exact draft.");
            Require(DesktopChat.ReadComposer(composer) == "", "The composer was not cleared after send.");
            Console.WriteLine("PASS Send verification: the fixture received the exact draft once.");
            return 0;
        }
        finally
        {
            if (!fixture.HasExited)
            {
                fixture.CloseMainWindow();
                if (!fixture.WaitForExit(3000)) fixture.Kill();
            }
        }
    }

    private static void RunFixture()
    {
        var app = new Application();
        var layout = new StackPanel { Margin = new Thickness(12) };
        var unrelated = new Button { Content = "Send" };
        unrelated.Click += (_, _) => throw new InvalidOperationException("Unrelated Send was clicked.");
        var submitted = new TextBox { IsReadOnly = true };
        AutomationProperties.SetAutomationId(submitted, "fixture-submitted");
        var group = new StackPanel();
        var draft = new TextBox { Text = FixturePlaceholder };
        var send = new Button { Content = "Send", Visibility = Visibility.Collapsed };
        // Keep Voice visible after typing to verify that the coexisting Send wins.
        var voice = new Button { Content = "Start voice mode" };
        draft.TextChanged += (_, _) => send.Visibility =
            draft.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        send.Click += (_, _) =>
        {
            if (submitted.Text.Length > 0) throw new InvalidOperationException("Duplicate send.");
            submitted.Text = draft.Text;
            draft.Clear();
        };
        group.Children.Add(new Button { Content = "Composer options" });
        group.Children.Add(draft);
        group.Children.Add(voice);
        group.Children.Add(send);
        layout.Children.Add(unrelated);
        layout.Children.Add(submitted);
        layout.Children.Add(new GroupBox { Header = "Fixture composer area", Content = group });
        app.Run(new Window { Title = "AgentSync Composer Test Fixture", Width = 440, Height = 250, Content = layout });
    }

    private static void Check((bool Supported, string Detail) result, string name)
    {
        Require(result.Supported, $"{name}: {result.Detail}");
        Console.WriteLine($"PASS {name}: {result.Detail}");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
