using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace AgentSync.Desktop;

internal static partial class DesktopChat
{
    internal static readonly (string Label, ControlType Type, string[] Names)[] TestControls =
    [
        ("New chat", ControlType.Button, ["New chat", "New conversation"]),
        ("Composer", ControlType.Edit, ["Message ChatGPT", "Ask anything", "Prompt", "Work with Codex"]),
        ("Voice", ControlType.Button, ["Voice", "Start voice", "Start voice mode", "Use voice mode", "Voice mode", "Start dictation"]),
        ("Send arrow", ControlType.Button, ["Send", "Send message", "Send prompt"]),
        ("Stop", ControlType.Button, ["Stop", "Stop generating", "Stop streaming", "Stop response"]),
        ("Attachments", ControlType.Button, ["Add files and more", "Add files", "Attach files", "Upload files"]),
        ("Chat mode", ControlType.Button, ["Chat"]),
        ("Work mode", ControlType.Button, ["Work"]),
        ("Effort", ControlType.Slider, ["Effort", "Reasoning effort"]),
        ("Chat menu", ControlType.Button, ["Conversation options", "Chat options", "More options"]),
        ("Copy reply", ControlType.Button, ["Copy response", "Copy message", "Copy reply"]),
    ];

    private static AutomationElementCollection FindTestControls(AutomationElement window, string label)
    {
        var selector = TestControls.Single(item => item.Label == label);
        var names = selector.Names.Select(name => (Condition)new PropertyCondition(
            AutomationElement.NameProperty, name, PropertyConditionFlags.IgnoreCase)).ToArray();
        var matchName = names.Length == 1 ? names[0] : new OrCondition(names);
        return window.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, selector.Type),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            matchName));
    }

    internal static (bool Supported, string Detail) InspectTestControl(string label) =>
        UseTestControl(label, (control, _) =>
        {
            var enabled = control.Current.IsEnabled;
            var detail = enabled ? "Visible and enabled" : "Visible and disabled";
            if (label == "Composer" && control.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
                detail += string.IsNullOrEmpty(((ValuePattern)value).Current.Value) ? " · empty" : " · draft present";
            if (label == "Effort" && control.TryGetCurrentPattern(RangeValuePattern.Pattern, out var range))
                detail += $" · value {((RangeValuePattern)range).Current.Value}";
            if (control.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle))
                detail += $" · {((TogglePattern)toggle).Current.ToggleState}";
            return (true, detail);
        });

    internal static (bool Supported, string Detail) InvokeTestControl(string label) =>
        UseTestControl(label, (control, _) =>
        {
            if (!control.Current.IsEnabled)
                return (false, $"{label} is disabled.");
            if (!control.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
                return (false, $"{label} does not expose an accessible button action.");
            ((InvokePattern)invoke).Invoke();
            return (true, $"{label} action requested. Check ChatGPT for the result.");
        });

    internal static (bool Supported, string Detail) TestDraft(string prompt, bool clear) =>
        UseTestControl("Composer", (control, _) =>
        {
            if (!control.Current.IsEnabled || !control.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern))
                return (false, "The composer does not expose editable text.");
            var field = (ValuePattern)pattern;
            var expected = clear ? prompt : "";
            var replacement = clear ? "" : prompt;
            if (field.Current.IsReadOnly || field.Current.Value != expected)
                return (false, clear ? "Only this test's exact draft can be cleared." : "The composer must be empty.");
            field.SetValue(replacement);
            return field.Current.Value == replacement
                ? (true, clear ? "Test draft cleared and verified." : "Test draft entered and verified.")
                : (false, "The composer did not confirm the change.");
        });

    internal static (bool Supported, string Detail) SendTestDraft(string prompt) =>
        UseTestControl("Send arrow", (button, window) =>
        {
            var fields = FindTestControls(window, "Composer");
            if (fields.Count != 1 ||
                !fields[0].TryGetCurrentPattern(ValuePattern.Pattern, out var value) ||
                ((ValuePattern)value).Current.Value != prompt)
                return (false, "The composer does not contain this run's exact test draft.");
            if (!button.Current.IsEnabled || !button.TryGetCurrentPattern(InvokePattern.Pattern, out var action))
                return (false, "An enabled Send action could not be verified.");
            ((InvokePattern)action).Invoke();
            return (true, "Send requested. Confirm the message and reply in ChatGPT.");
        });

    internal static (bool Supported, string Detail) TestEffort(int index) =>
        UseTestControl("Effort", (control, _) =>
        {
            if (!control.Current.IsEnabled || !control.TryGetCurrentPattern(RangeValuePattern.Pattern, out var pattern))
                return (false, "An editable effort slider was not exposed.");
            var slider = (RangeValuePattern)pattern;
            var state = slider.Current;
            if (state.IsReadOnly || state.Maximum - state.Minimum != 2 || state.SmallChange != 1)
                return (false, "The effort slider does not expose three verified positions.");
            var value = state.Minimum + index;
            slider.SetValue(value);
            return slider.Current.Value == value ? (true, "Effort value verified.") : (false, "Effort change was not confirmed.");
        });

    private static (bool Supported, string Detail) UseTestControl(string label,
        Func<AutomationElement, AutomationElement, (bool Supported, string Detail)> action)
    {
        try
        {
            var windows = FindWindows();
            if (windows.Count != 1) return (false, "Open exactly one ChatGPT Desktop window.");
            var window = AutomationElement.FromHandle(windows[0]);
            var matches = FindTestControls(window, label);
            return matches.Count switch
            {
                0 => (false, $"{label} not detected in this view."),
                1 => action(matches[0], window),
                _ => (false, $"Multiple {label} controls were found.")
            };
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException
            or COMException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            return (false, $"{label} could not be inspected or controlled: {error.Message}");
        }
    }
}
