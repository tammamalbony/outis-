using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace AgentSync.Desktop;

internal static partial class DesktopChatAdapter
{
    internal static readonly (string Label, ControlType Type, string[] Names)[] TestControls =
    [
        ("Workspace", ControlType.Button, ["ChatGPT", "Codex"]),
        ("New chat", ControlType.Button, ["New chat", "New conversation"]),
        ("Composer", ControlType.Edit, ["Message ChatGPT", "Ask anything", "Prompt", "Work with Codex", "Ask ChatGPT", "Message", "Type a message"]),
        ("Voice", ControlType.Button, ["Voice", "Start voice", "Start voice mode", "Start voice chat", "Use voice mode", "Voice mode", "Open voice mode", "Enter voice mode", "Start advanced voice", "Voice conversation", "Start voice conversation", "Talk to ChatGPT", "Voice chat", "Start a voice conversation", "Start a voice chat"]),
        ("Send arrow", ControlType.Button, ["Send", "Send message", "Send prompt"]),
        ("Stop", ControlType.Button, ["Stop", "Stop generating", "Stop streaming", "Stop response"]),
        ("Attachments", ControlType.Button, ["Add files and more", "Add files", "Attach files", "Upload files"]),
        ("Chat mode", ControlType.Button, ["Chat"]),
        ("Work mode", ControlType.Button, ["Work"]),
        ("Effort", ControlType.Slider, ["Effort", "Reasoning effort"]),
        ("Chat menu", ControlType.Button, ["Chat actions", "Conversation options", "Chat options", "More options"]),
        ("Copy reply", ControlType.Button, ["Copy response", "Copy message", "Copy reply"]),
    ];

    private static IReadOnlyList<AutomationElement> FindTestControls(AutomationElement window, string label)
    {
        if (label == "Composer") return FindComposerControls(window);
        var selector = TestControls.Single(item => item.Label == label);
        var names = selector.Names.Select(name => (Condition)new PropertyCondition(
            AutomationElement.NameProperty, name, PropertyConditionFlags.IgnoreCase)).ToArray();
        Condition matchName = names.Length == 1 ? names[0] : new OrCondition(names);
        if (label == "Voice")
        {
            var help = selector.Names.Select(name => (Condition)new PropertyCondition(
                AutomationElement.HelpTextProperty, name, PropertyConditionFlags.IgnoreCase));
            var ids = new[] { "voice-button", "voice-mode-button", "start-voice-button", "composer-voice-button" }
                .Select(id => (Condition)new PropertyCondition(AutomationElement.AutomationIdProperty, id,
                    PropertyConditionFlags.IgnoreCase));
            matchName = new OrCondition(names.Concat(help).Concat(ids).ToArray());
        }
        Condition matchType = new PropertyCondition(AutomationElement.ControlTypeProperty, selector.Type);
        if (label is "Chat mode" or "Work mode")
            matchType = new OrCondition(matchType,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.RadioButton),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
        return window.FindAll(TreeScope.Descendants, new AndCondition(
            matchType,
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            matchName)).Cast<AutomationElement>().ToArray();
    }

    internal static IReadOnlyList<AutomationElement> FindComposerControls(AutomationElement window)
    {
        var edits = window.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false)))
            .Cast<AutomationElement>().ToArray();
        var names = TestControls.Single(item => item.Label == "Composer").Names;
        var ids = new[] { "prompt-textarea", "composer-input", "chat-input" };
        var named = edits.Where(edit => ids.Contains(edit.Current.AutomationId, StringComparer.OrdinalIgnoreCase) ||
            names.Contains(edit.Current.Name, StringComparer.OrdinalIgnoreCase) ||
            names.Contains(edit.Current.HelpText, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (named.Length == 1) return named;

        var anchors = window.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new OrCondition(new PropertyCondition(AutomationElement.NameProperty, "Composer options"),
                new PropertyCondition(AutomationElement.NameProperty, "Add files and more"),
                new PropertyCondition(AutomationElement.NameProperty, "Attach files"))));
        var scoped = new List<AutomationElement>();
        foreach (AutomationElement anchor in anchors)
        {
            var container = TreeWalker.ControlViewWalker.GetParent(anchor);
            for (var depth = 0; depth < 3 && container is not null && !container.Equals(window); depth++)
            {
                var local = edits.Where(edit => IsWithin(edit, container)).ToArray();
                if (local.Length == 1 && (named.Length == 0 || named.Contains(local[0])) &&
                    (local[0].TryGetCurrentPattern(ValuePattern.Pattern, out _) ||
                     local[0].TryGetCurrentPattern(TextPattern.Pattern, out _)))
                {
                    if (!scoped.Contains(local[0])) scoped.Add(local[0]);
                    break;
                }
                if (local.Length > 1) break;
                container = TreeWalker.ControlViewWalker.GetParent(container);
            }
        }
        return scoped.Count > 0 ? scoped : named;
    }

    private static (AutomationElement? Button, string Workspace) FindWorkspaceSwitcher(AutomationElement window)
    {
        var buttons = window.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ComboBox),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem))))
            .Cast<AutomationElement>()
            .Select(control => (Control: control, Name: WorkspaceName(control.Current.Name)))
            .Where(item => item.Name is not null).ToArray();
        var explicitSwitcher = buttons.Where(item => item.Control.Current.Name.StartsWith(
            "Switch mode, current mode:", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (explicitSwitcher.Length == 1) return (explicitSwitcher[0].Control, explicitSwitcher[0].Name!);
        var expandable = buttons.Where(item =>
            item.Control.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out _)).ToArray();
        if (expandable.Length == 1) return (expandable[0].Control, expandable[0].Name!);
        return buttons.Length == 1 ? (buttons[0].Control, buttons[0].Name!) : (null, "Unknown");
    }

    private static string? WorkspaceName(string name)
    {
        var normalized = string.Join(" ", name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        foreach (var workspace in new[] { "ChatGPT", "Codex" })
        {
            if (normalized.Equals(workspace, StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals($"Switch workspace: {workspace}", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals($"Current workspace: {workspace}", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals($"Switch mode, current mode: {workspace}", StringComparison.OrdinalIgnoreCase))
                return workspace;
        }
        return null;
    }

    private static bool SelectWorkspaceControl(AutomationElement control, IntPtr handle)
    {
        if (control.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
            ((InvokePattern)invoke).Invoke();
        else if (control.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var select))
            ((SelectionItemPattern)select).Select();
        else
        {
            SetForegroundWindow(handle);
            return ClickVisibleControl(control, handle);
        }
        return true;
    }

    private static bool ClickWorkspaceOption(AutomationElement option, IntPtr handle)
    {
        if (!SetForegroundWindow(handle)) return false;
        Thread.Sleep(100);
        if (GetForegroundWindow() != handle) return false;
        // UIA Invoke/Select can report success while only highlighting a workspace menu item.
        // Click the verified visible option so the app commits the navigation.
        return ClickVisibleControl(option, handle);
    }

    private static string ReadWorkspace(IntPtr handle)
    {
        try { return FindWorkspaceSwitcher(AutomationElement.FromHandle(handle)).Workspace; }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException)
        { return "Unknown"; }
    }

    internal static string SwitchWorkspace(string target)
    {
        if (target is not ("ChatGPT" or "Codex")) return "Unknown workspace.";
        try
        {
            var windows = FindWindows();
            if (windows.Count != 1) return "Open exactly one ChatGPT Windows app window.";
            var handle = windows[0];
            var window = AutomationElement.FromHandle(handle);
            var (switcher, current) = FindWorkspaceSwitcher(window);
            if (current == target) return $"{target} is already active.";
            if (switcher is null) return "The workspace switcher was not found. Show the ChatGPT sidebar.";
            if (!SetForegroundWindow(handle)) return "Bring ChatGPT Desktop forward, then try switching workspace again.";
            Thread.Sleep(100);
            if (GetForegroundWindow() != handle) return "ChatGPT Desktop could not be brought forward; no workspace change was attempted.";
            if (switcher.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expand))
            {
                var dropdown = (ExpandCollapsePattern)expand;
                if (dropdown.Current.ExpandCollapseState == ExpandCollapseState.Collapsed)
                    dropdown.Expand();
            }
            else if (!SelectWorkspaceControl(switcher, handle))
                return "The workspace switcher could not be opened.";

            var description = target == "ChatGPT" ? "Create, learn, and explore" : "Build, debug, and ship";
            var option = new AndCondition(
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
                new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.RadioButton),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Custom)));
            AutomationElement? targetOption = null;
            for (var attempt = 0; attempt < 30; attempt++)
            {
                window = AutomationElement.FromHandle(handle);
                var matches = window.FindAll(TreeScope.Descendants, option).Cast<AutomationElement>()
                    .Where(control =>
                    {
                        var label = string.Join(" ", control.Current.Name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                        return string.Equals(label, target, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(label, $"{target} {description}", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(label, $"{target}, {description}", StringComparison.OrdinalIgnoreCase);
                    }).ToArray();
                if (matches.Length == 1)
                {
                    targetOption = matches[0];
                    if (!ClickWorkspaceOption(targetOption, handle))
                        return $"{target} is visible but could not be selected.";
                    for (var verify = 0; verify < 50; verify++)
                    {
                        if (ReadWorkspace(handle) == target) return $"Switched to {target}; active workspace verified.";
                        Thread.Sleep(100);
                    }
                    return $"Clicked {target}, but the active workspace still reports {ReadWorkspace(handle)}. No further action was taken.";
                }
                Thread.Sleep(200);
            }
            return $"The open menu did not expose a unique {target} option.";
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException
            or System.ComponentModel.Win32Exception)
        {
            return $"Could not switch to {target}: {error.Message}";
        }
    }

    private static string DetectChatMode(AutomationElement window)
    {
        bool Selected(string label)
        {
            var matches = FindTestControls(window, label);
            if (matches.Count != 1) return false;
            var control = matches[0];
            return (control.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection) &&
                    ((SelectionItemPattern)selection).Current.IsSelected) ||
                   (control.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle) &&
                    ((TogglePattern)toggle).Current.ToggleState == ToggleState.On);
        }

        var chat = Selected("Chat mode");
        var work = Selected("Work mode");
        return chat == work ? "Unknown" : chat ? "Chat" : "Work";
    }

    internal static (bool Supported, string Detail) InspectTestControl(string label) =>
        UseTestControl(label, (control, window) =>
        {
            var enabled = control.Current.IsEnabled;
            var detail = enabled ? "Visible and enabled" : "Visible and disabled";
            if (label == "Composer" && ReadComposerForCheck(control, window, out _) is { } draft)
                detail += draft.Length == 0 ? " · empty" : " · draft present";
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
            if ((label is "Chat mode" or "Work mode") &&
                control.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection))
            {
                ((SelectionItemPattern)selection).Select();
                return (true, $"{label} selection requested. Check live mode status.");
            }
            if (!control.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
                return (false, $"{label} does not expose an accessible button action.");
            ((InvokePattern)invoke).Invoke();
            return (true, $"{label} action requested. Check ChatGPT for the result.");
        });

    internal static string? ReadComposer(AutomationElement control) => ReadComposer(control, out _);

    private static string? ReadComposer(AutomationElement control, out bool placeholder)
    {
        string? raw = null;
        if (control.TryGetCurrentPattern(TextPattern.Pattern, out var text))
        {
            var document = ((TextPattern)text).DocumentRange.GetText(-1);
            if (NormalizeComposerText(document, out var hint) is { Length: > 0 } editable &&
                !hint && !IsMatchingComposerHint(editable, control.Current.Name, control.Current.HelpText))
                raw = document;
        }
        if (raw is null && control.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
            raw = ((ValuePattern)value).Current.Value;
        else if (raw is null && text is TextPattern documentPattern)
            raw = documentPattern.DocumentRange.GetText(-1);

        // The ChatGPT accessibility provider can expose only the placeholder
        // in ValuePattern, with no corresponding name, help text, or child.
        var normalized = NormalizeComposerText(raw, out placeholder);
        if (normalized is not null && normalized.Length > 0 &&
            IsMatchingComposerHint(normalized, control.Current.Name, control.Current.HelpText))
        {
            placeholder = true;
            return "";
        }
        return normalized;
    }

    private static bool IsComposerPlaceholder(string label) =>
        TestControls.Single(item => item.Label == "Composer").Names.Contains(label, StringComparer.OrdinalIgnoreCase) ||
        new[] { "Describe a task", "Ask Codex", "Ask Codex anything", "What should we work on?" }
            .Contains(label.TrimEnd('.', '\u2026'), StringComparer.OrdinalIgnoreCase);

    internal static bool IsMatchingComposerHint(string text, string name, string helpText)
    {
        var result = text.Trim(' ', '\r', '\n', '\t', '\u200B', '\uFEFF');
        return !string.IsNullOrEmpty(result) &&
            (result.Equals(name?.Trim(), StringComparison.OrdinalIgnoreCase) ||
             result.Equals(helpText?.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    internal static string? NormalizeComposerText(string? raw, out bool placeholder)
    {
        placeholder = false;
        if (raw is null) return null;
        var start = 0;
        var end = raw.Length;
        static bool IsEditorPadding(char character) =>
            char.IsWhiteSpace(character) || character is '\u200B' or '\uFEFF';
        while (start < end && IsEditorPadding(raw[start])) start++;
        while (end > start && IsEditorPadding(raw[end - 1])) end--;
        if (start == end) return "";
        placeholder = IsComposerPlaceholder(raw[start..end]);
        if (placeholder) return "";
        return raw;
    }

    internal static bool HasComposerVoice(AutomationElement composer, AutomationElement window)
    {
        var voices = FindTestControls(window, "Voice");
        if (voices.Count == 0) return false;
        var send = FindTestControls(window, "Send arrow");
        var stop = FindTestControls(window, "Stop");
        var container = TreeWalker.ControlViewWalker.GetParent(composer);
        for (var depth = 0; depth < 4 && container is not null && !container.Equals(window); depth++)
        {
            var nearby = voices.Where(voice => IsWithin(voice, container)).ToArray();
            if (nearby.Length > 0)
                return nearby.Length == 1 && nearby[0].Current.IsEnabled &&
                    !send.Any(button => IsWithin(button, container)) &&
                    !stop.Any(button => IsWithin(button, container));
            container = TreeWalker.ControlViewWalker.GetParent(container);
        }
        return false;
    }

    internal static string? ReadComposerForCheck(AutomationElement control, AutomationElement window, out bool appendOnly)
    {
        var text = ReadComposer(control, out appendOnly);
        if (text == "" || !HasComposerVoice(control, window)) return text;

        // ValuePattern can expose a rotating hint where TextPattern exposes the
        // editable document. Check both without erasing a draft or changing the clipboard.
        if (!control.TryGetCurrentPattern(TextPattern.Pattern, out var pattern))
            return text;
        var editable = ((TextPattern)pattern).DocumentRange.GetText(-1);
        if (!IsEmptyEditableComposer(editable)) return editable;
        appendOnly = true;
        return "";
    }

    internal static bool IsEmptyEditableComposer(string text)
    {
        return text.All(character => char.IsWhiteSpace(character) ||
            character is '\u200B' or '\uFEFF');
    }

    internal static (bool Supported, string Detail) ReadCurrentComposer() =>
        UseTestControl("Composer", (control, window) => ReadComposerForCheck(control, window, out _) is { } text
            ? (true, text) : (false, "Windows did not expose readable composer text."));

    internal static (bool Supported, string Detail) ReadComposerStatus() =>
        UseTestControl("Composer", (control, window) =>
        {
            var text = ReadComposerForCheck(control, window, out var appendOnly);
            if (text is null) return (false, "Windows did not expose readable composer text.");
            if (text.Length > 0) return (false, $"Draft text present ({text.Length} characters; contents omitted).");
            return (true, appendOnly ? "Empty: only placeholder text or Voice was detected." : "Empty: no draft text.");
        });

    private static string NormalizeDraftText(string text) =>
        string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    internal static bool DraftMatches(string? actual, string expected)
    {
        if (actual is null) return false;
        static string Canonical(string text) => NormalizeDraftText(
            text.Replace("\u200B", "").Replace("\uFEFF", ""));
        return string.Equals(Canonical(actual), Canonical(expected), StringComparison.Ordinal);
    }

    internal static string DraftReadbackDetails(string? actual, string expected)
    {
        if (actual is null) return "Composer text unavailable.";
        var marker = expected.LastIndexOf("AGENTSYNC-", StringComparison.Ordinal);
        var includesMarker = marker >= 0 && actual.Contains(expected[marker..], StringComparison.Ordinal);
        return $"Expected {expected.Length} characters; read {actual.Length}. Test reply code present: {(includesMarker ? "yes" : "no")}.";
    }

    internal static (bool Supported, string Detail) EditDraft(string prompt, bool clear) =>
        UseTestControl("Composer", (control, window) => ChangeDraft(control, window, prompt, clear));

    internal static bool CanTypeDraftSafely(string prompt) => !prompt.Contains('\r') && !prompt.Contains('\n');

    internal static (bool Supported, string Detail) ChangeDraft(
        AutomationElement control, AutomationElement window, string prompt, bool clear)
    {
        var expected = clear ? prompt : "";
        var replacement = clear ? "" : prompt;
        var result = clear ? "Test draft cleared and verified." : "Test draft entered and verified.";
        var current = ReadComposerForCheck(control, window, out var appendOnly);
        if (!control.Current.IsEnabled || current is null)
            return (false, "Windows did not expose readable composer text.");
        if (!clear && DraftMatches(current, prompt))
            return (true, "This run's draft is already present and verified. No text was entered again.");
        if (!DraftMatches(current, expected))
            return (false, clear ? "Only this test's exact draft can be cleared." : "The composer must be empty.");

        // When only the placeholder or Voice indicates an empty composer, type without
        // replacing the field. This preserves any content the provider misclassified.
        if (!appendOnly && control.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) &&
            !((ValuePattern)pattern).Current.IsReadOnly)
        {
            try { ((ValuePattern)pattern).SetValue(replacement); }
            catch (InvalidOperationException) { }
            if (WaitForComposer(window, replacement, out _)) return (true, result);
            if (!DraftMatches(ReadComposer(control), expected))
                return (false, "The composer changed unexpectedly. Check it before retrying.");
        }

        var handle = new IntPtr(window.Current.NativeWindowHandle);
        SetForegroundWindow(handle);
        control.SetFocus();
        Thread.Sleep(100);
        var focused = AutomationElement.FocusedElement;
        if (GetForegroundWindow() != handle || focused is null ||
            (!focused.Equals(control) && !IsWithin(focused, control)) || !DraftMatches(ReadComposerForCheck(control, window, out _), expected))
            return (false, "Could not verify focus and draft text. Bring ChatGPT forward and retry.");
        if (clear)
        {
            KeyEvent(0x11, 0, 0, UIntPtr.Zero);
            KeyEvent(0x41, 0, 0, UIntPtr.Zero);
            KeyEvent(0x41, 0, 2, UIntPtr.Zero);
            KeyEvent(0x11, 0, 2, UIntPtr.Zero);
            KeyEvent(0x08, 0, 0, UIntPtr.Zero);
            KeyEvent(0x08, 0, 2, UIntPtr.Zero);
        }
        else
        {
            if (!CanTypeDraftSafely(prompt)) return PasteMultilineDraft(control, window, prompt);
            if (appendOnly)
            {
                // Collapse any selection so typing cannot overwrite a real draft.
                KeyEvent(0x27, 0, 0, UIntPtr.Zero);
                KeyEvent(0x27, 0, 2, UIntPtr.Zero);
            }
            var input = prompt.SelectMany(character => new[]
                { new KeyboardInput(character, 4), new KeyboardInput(character, 6) }).ToArray();
            if (SendInput((uint)input.Length, input, Marshal.SizeOf<KeyboardInput>()) != input.Length)
                return (false, "Windows did not deliver the entire draft. Inspect the composer.");
        }
        return WaitForComposer(window, replacement, out var observed) ? (true, result) :
            (false, "Could not verify the new draft text. " + DraftReadbackDetails(observed, replacement));
    }

    internal static (bool Supported, string Detail) PasteMultilineDraft(AutomationElement control, AutomationElement window, string prompt)
    {
        (bool Supported, string Detail) result = (false, "Clipboard paste failed; inspect the draft before retrying.");
        var thread = new Thread(() =>
        {
            System.Windows.IDataObject? previous = null;
            var set = false;
            try
            {
                previous = System.Windows.Clipboard.GetDataObject();
                System.Windows.Clipboard.SetText(prompt);
                set = true;
                var handle = new IntPtr(window.Current.NativeWindowHandle);
                var focused = AutomationElement.FocusedElement;
                if (GetForegroundWindow() != handle || focused is null ||
                    (!focused.Equals(control) && !IsWithin(focused, control)) ||
                    !DraftMatches(ReadComposerForCheck(control, window, out _), ""))
                {
                    result = (false, "Composer focus or empty draft could not be verified; no paste was attempted.");
                    return;
                }
                KeyEvent(0x11, 0, 0, UIntPtr.Zero);
                KeyEvent(0x56, 0, 0, UIntPtr.Zero);
                KeyEvent(0x56, 0, 2, UIntPtr.Zero);
                KeyEvent(0x11, 0, 2, UIntPtr.Zero);
                result = WaitForComposer(window, prompt, out var observed)
                    ? (true, "Multiline draft pasted and verified.")
                    : (false, "Multiline draft readback failed. " + DraftReadbackDetails(observed, prompt) + " Inspect before retrying.");
            }
            catch (Exception error) when (error is ExternalException or InvalidOperationException or System.Windows.Automation.ElementNotAvailableException)
            {
                result = (false, "Clipboard or composer unavailable; inspect before retrying.");
            }
            finally
            {
                try
                {
                    if (set && System.Windows.Clipboard.ContainsText() && System.Windows.Clipboard.GetText() == prompt)
                    {
                        if (previous is null) System.Windows.Clipboard.Clear();
                        else System.Windows.Clipboard.SetDataObject(previous, true);
                    }
                }
                catch (Exception error) when (error is ExternalException or InvalidOperationException) { }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    private static bool WaitForComposer(AutomationElement window, string expected, out string? observed)
    {
        observed = null;
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var fields = FindComposerControls(window);
            if (fields.Count == 1)
            {
                observed = ReadComposer(fields[0]);
                if (DraftMatches(observed, expected)) return true;
            }
            Thread.Sleep(100);
        }
        return false;
    }

    internal static (bool Supported, string Detail) SendDraft(string prompt) =>
        UseTestControl("Composer", (control, window) => SubmitDraft(control, window, prompt));

    internal static (bool Supported, string Detail) SubmitDraft(
        AutomationElement composer, AutomationElement window, string prompt)
    {
        if (!DraftMatches(ReadComposer(composer), prompt))
            return (false, "The composer does not contain this run's exact test draft.");

        var available = FindTestControls(window, "Send arrow").Where(button => button.Current.IsEnabled).ToArray();
        var container = TreeWalker.ControlViewWalker.GetParent(composer);
        for (var depth = 0; depth < 4 && container is not null && !container.Equals(window); depth++)
        {
            var nearby = available.Where(button => IsWithin(button, container)).ToArray();
            if (nearby.Length > 1) break;
            if (nearby.Length == 1)
            {
                if (!DraftMatches(ReadComposer(composer), prompt))
                    return (false, "The composer changed before Send. Review the draft and try again.");
                if (!SelectWorkspaceControl(nearby[0], new IntPtr(window.Current.NativeWindowHandle)))
                    return (false, "The enabled Send button could not be activated.");
                return WaitForComposer(window, "", out _)
                    ? (true, "Send activated and composer cleared. Verify the submitted message in ChatGPT.")
                    : (false, "Send was activated, but an empty composer could not be verified. Check the chat before retrying.");
            }
            container = TreeWalker.ControlViewWalker.GetParent(container);
        }
        return (false, "No unique enabled Send button was found near the composer.");
    }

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
            if (label is ("Chat mode" or "Work mode" or "Effort") &&
                FindWorkspaceSwitcher(window).Workspace == "Codex")
                return (false, $"{label} is not available in Codex.");
            if (label == "Effort" && DetectChatMode(window) is var mode && mode != "Chat")
                return (false, mode == "Work" ? "Effort is unavailable in Work mode." : "Select Chat mode to check effort.");
            if (label == "Workspace")
            {
                var (switcher, workspace) = FindWorkspaceSwitcher(window);
                if (switcher is null) return (false, "Workspace switcher not detected. Show the app sidebar.");
                return (true, $"Active workspace: {workspace}.");
            }
            if (label == "Voice" && FindTestControls(window, "Send arrow").Count > 0)
                return (false, "Voice is hidden while Send is visible.");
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
