using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace AgentSync.Desktop;

internal static partial class DesktopChat
{
    internal static bool IsChatWorkspace(DesktopChat.DesktopSignals snapshot) =>
        snapshot.Window == "Detected" &&
        (snapshot.Workspace == "ChatGPT" || snapshot.Workspace == "Unknown" && snapshot.Mode is ("Chat" or "Work"));

    internal static (bool Ready, string Result) CheckNewView(bool requireKnownWorkspace = true)
    {
        var snapshot = DesktopChat.Observe();
        var check = DesktopChatLifecycle.CheckNewChat(snapshot.Conversation, DesktopChat.ReadComposerStatus());
        return EvaluateNewView(snapshot, check, requireKnownWorkspace);
    }

    internal static (bool Ready, string Result) EvaluateNewView(
        DesktopChat.DesktopSignals snapshot, (bool Ready, string Result) detailedCheck, bool requireKnownWorkspace = true)
    {
        var stop = snapshot.Controls.GetValueOrDefault("Stop") ?? "Unknown";
        var workspaceReady = IsChatWorkspace(snapshot) ||
            (!requireKnownWorkspace && snapshot.Window == "Detected" && snapshot.Workspace == "Unknown");
        var ready = detailedCheck.Ready && workspaceReady && stop == "Not detected";
        var nextAction = snapshot.Workspace == "Codex"
            ? " Select the ChatGPT workspace. If this test already opened a Codex chat, reset the test and start again."
            : "";
        return (ready, $"{detailedCheck.Result} Window: {snapshot.Window}. Workspace: {snapshot.Workspace}. Mode: {snapshot.Mode}. Stop: {stop}.{nextAction}");
    }

    internal sealed record ConversationSnapshot(string? Title, bool IsNew, string? LastMessage, string? LastResponse,
        bool HasTurnMarkers, string NewChatEvidence);

    internal static ConversationSnapshot? ReadCurrentConversation()
    {
        try
        {
            var windows = FindWindows();
            return windows.Count == 1 ? ReadConversation(AutomationElement.FromHandle(windows[0])) : null;
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException
            or COMException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    internal static (bool Ready, string Result) OpenVerifiedTestChatMenu(Func<ConversationSnapshot, bool> isTestChat)
    {
        try
        {
            var windows = FindWindows();
            if (windows.Count != 1) return (false, "Open exactly one ChatGPT window.");
            var handle = windows[0];
            var window = AutomationElement.FromHandle(handle);
            if (!isTestChat(ReadConversation(window)))
                return (false, "The open chat does not match this run. Return to the verified test chat first.");
            var toolbar = SearchControl(window, ControlType.ToolBar, "Chat toolbar");
            var menu = toolbar is null ? null : SearchControl(toolbar, ControlType.Button, "Chat actions") ??
                SearchControl(toolbar, ControlType.Button, "Conversation options");
            if (menu is null) return (false, "Chat actions was not detected. Use the three dots in the verified chat header.");
            SetForegroundWindow(handle);
            if (!isTestChat(ReadConversation(window)))
                return (false, "The active chat changed before opening Chat actions.");
            return OpenChatActions(menu, handle)
                ? (true, "Chat actions requested. Choose Delete, or Archive if Delete is unavailable. Return and record the action.")
                : (false, "Could not open Chat actions. Use the three dots in the verified chat header.");
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException
            or COMException or System.ComponentModel.Win32Exception)
        {
            return (false, "Chat actions became unavailable. Use the three dots in the verified chat header.");
        }
    }

    private static bool OpenChatActions(AutomationElement menu, IntPtr handle)
    {
        if (menu.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var pattern))
        {
            var expand = (ExpandCollapsePattern)pattern;
            if (expand.Current.ExpandCollapseState == ExpandCollapseState.Collapsed) expand.Expand();
            return true;
        }
        return SelectWorkspaceControl(menu, handle);
    }

    internal static string OpenCurrentChatMenu()
    {
        var result = OpenVerifiedTestChatMenu(chat => !chat.IsNew && !string.IsNullOrWhiteSpace(chat.Title));
        return result.Ready ? "Chat actions requested in ChatGPT." : result.Result;
    }

    internal static bool CanArchiveObservedChat(ConversationSnapshot expected)
    {
        var snapshot = Observe();
        var composer = ReadCurrentComposer();
        return snapshot.Window == "Detected" && snapshot.Workspace == "ChatGPT" &&
            snapshot.Conversation == expected && ReadCurrentConversation() == expected &&
            snapshot.Controls.GetValueOrDefault("Stop") == "Not detected" &&
            composer.Supported && composer.Detail == "";
    }

    internal static string RunCurrentChatCommand(ConversationSnapshot expected, bool archive, bool allowArchiveFallback = false,
        bool confirmTestDeletion = false, bool guardedArchive = false)
    {
        if (guardedArchive && (!archive || !CanArchiveObservedChat(expected)))
            return "Archive target is no longer verified and idle.";
        var command = archive ? "Archive" : "Delete";
        bool MatchesChat(ConversationSnapshot chat) => !chat.IsNew && chat.Title == expected.Title &&
            chat.LastMessage == expected.LastMessage && (!guardedArchive || chat == expected);
        var opened = OpenVerifiedTestChatMenu(MatchesChat);
        if (!opened.Ready) return opened.Result;

        try
        {
            var windows = FindWindows();
            if (windows.Count != 1) return $"ChatGPT window changed before {command}.";
            var handle = windows[0];
            var window = AutomationElement.FromHandle(handle);
            AutomationElement[] FindCommands(string label)
            {
                var available = new AndCondition(
                new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)),
                new OrCondition(new PropertyCondition(AutomationElement.NameProperty, label),
                    new PropertyCondition(AutomationElement.NameProperty, label + " chat")),
                new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false));
                return window.FindAll(TreeScope.Descendants, available).Cast<AutomationElement>()
                    .Where(item => item.Current.ControlType == ControlType.MenuItem || IsInChatActionMenu(item))
                    .ToArray();
            }

            for (var attempt = 0; attempt < 15; attempt++)
            {
                var matches = FindCommands(command);
                if (allowArchiveFallback && !archive && attempt == 14 && matches.Length == 0)
                {
                    command = "Archive";
                    matches = FindCommands(command);
                }
                if (matches.Length > 1) return $"Multiple {command} commands were found. Use Chat actions directly.";
                if (matches.Length == 1)
                {
                    if (!MatchesChat(ReadConversation(window)))
                        return "The confirmed chat could not be verified with its menu open.";
                    if (confirmTestDeletion && command == "Delete" && FindDeleteDialogs(window).Length != 0)
                        return "A Delete dialog was already open. Close it before retrying test cleanup.";
                    if (guardedArchive)
                    {
                        if (!IsInChatActionMenu(matches[0]) || HasArchiveNotice(window) || !CanArchiveObservedChat(expected) ||
                            !matches[0].TryGetCurrentPattern(InvokePattern.Pattern, out var archiveAction))
                            return "A unique, verifiable Archive action is unavailable.";
                        ((InvokePattern)archiveAction).Invoke();
                    }
                    else if (!SelectWorkspaceControl(matches[0], handle)) return $"{command} could not be selected.";
                    if (confirmTestDeletion && command == "Delete")
                    {
                        var confirmation = ConfirmNewTestDeleteDialog(window, handle, expected);
                        return $"Delete requested for “{expected.Title}”. {confirmation}";
                    }
                    return $"{command}{(allowArchiveFallback && command == "Archive" ? " (Delete unavailable)" : "")} requested for “{expected.Title}”. Check ChatGPT for the result or a confirmation dialog.";
                }
                Thread.Sleep(100);
            }
            return $"{command} was not found in Chat actions." +
                (archive ? "" : " Use Archive if Delete is unavailable.");
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException
            or COMException or System.ComponentModel.Win32Exception)
        {
            return $"The {command} command became unavailable. Check the chat menu before retrying.";
        }
    }

    private static AutomationElement[] FindDeleteDialogs(AutomationElement window)
    {
        var exactTitle = new PropertyCondition(AutomationElement.NameProperty, "Delete chat?");
        return window.FindAll(TreeScope.Descendants, new AndCondition(exactTitle,
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false)))
            .Cast<AutomationElement>()
            .Where(element =>
            {
                var state = element.Current;
                return state.ControlType == ControlType.Window ||
                    state.LocalizedControlType is "dialog" or "alert dialog";
            }).ToArray();
    }

    private static string ConfirmNewTestDeleteDialog(AutomationElement window, IntPtr handle,
        ConversationSnapshot expected)
    {
        // The caller verified this chat, ruled out preexisting dialogs, and just
        // invoked its Delete command. Never confirm a dialog on a later retry.
        try
        {
            for (var attempt = 0; attempt < 15; attempt++)
            {
                var dialogs = FindDeleteDialogs(window);
                if (dialogs.Length > 1) return "Multiple Delete dialogs detected. Confirm manually.";
                if (dialogs.Length == 1)
                {
                    var dialog = dialogs[0];
                    var current = ReadConversation(window);
                    if (!string.IsNullOrWhiteSpace(current.Title) && current.Title != expected.Title)
                        return "The active chat changed. Automatic confirmation was withheld.";
                    if (current.LastMessage is not null && current.LastMessage != expected.LastMessage)
                        return "The active message changed. Automatic confirmation was withheld.";
                    var confirm = SearchControl(dialog, ControlType.Button, "Delete");
                    var cancel = SearchControl(dialog, ControlType.Button, "Cancel");
                    if (confirm is not null && cancel is not null && SelectWorkspaceControl(confirm, handle))
                        return "Confirmed the new Delete chat dialog.";
                }
                Thread.Sleep(100);
            }
            return "No confirmable Delete chat dialog was detected. Check ChatGPT before resuming.";
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException
            or COMException or System.ComponentModel.Win32Exception)
        {
            return "The Delete dialog changed during confirmation. Check ChatGPT before resuming.";
        }
    }

    internal static bool CheckArchiveNotice(string title)
    {
        try
        {
            var windows = FindWindows();
            if (windows.Count != 1) return false;
            var window = AutomationElement.FromHandle(windows[0]);
            if (ReadConversation(window).Title == title) return false;
            return HasArchiveNotice(window);
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            return false;
        }
    }

    private static bool HasArchiveNotice(AutomationElement window) =>
        window.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
            new OrCondition(new PropertyCondition(AutomationElement.NameProperty, "Chat archived"),
                new PropertyCondition(AutomationElement.NameProperty, "Conversation archived")))) is not null;

    private static bool IsInChatActionMenu(AutomationElement item)
    {
        for (var parent = TreeWalker.ControlViewWalker.GetParent(item); parent is not null;
             parent = TreeWalker.ControlViewWalker.GetParent(parent))
        {
            if (parent.Current.ControlType == ControlType.Menu) return true;
            if (parent.Current.ControlType == ControlType.Window) break;
        }
        return false;
    }

    private static ConversationSnapshot ReadConversation(AutomationElement window)
    {
        var toolbar = window.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, "Chat toolbar"),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ToolBar),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
        var title = toolbar?.FindFirst(TreeScope.Children,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text))?.Current.Name;
        var persistedChatActions = toolbar?.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new OrCondition(new PropertyCondition(AutomationElement.NameProperty, "Chat actions"),
                new PropertyCondition(AutomationElement.NameProperty, "Conversation options"),
                new PropertyCondition(AutomationElement.NameProperty, "Share")))) is not null;
        var region = window.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, "Conversation"),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
        var (message, response, hasTurnMarkers) = ReadTurns(region);
        var welcome = new[] { "What can I help with?", "How can I help you today?", "What’s on your mind?",
            "What should we work on?", "What are we working on today?" };
        var visibleWelcome = !hasTurnMarkers && window.FindFirst(TreeScope.Descendants,
            new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
                new OrCondition(welcome.Select(text => (Condition)new PropertyCondition(
                    AutomationElement.NameProperty, text)).ToArray()))) is not null;
        var composerPresent = !hasTurnMarkers && FindComposerControls(window).Count == 1;
        var evidence = NewChatEvidence(title, toolbar is not null, hasTurnMarkers, visibleWelcome, composerPresent, persistedChatActions);
        return new(title, evidence is not null, message, response, hasTurnMarkers,
            evidence ?? (persistedChatActions ? "Saved chat actions are visible" :
                toolbar is null ? "No new-chat view confirmed" : "Toolbar visible with an unrecognized chat title"));
    }

    private static (string? Message, string? Response, bool HasTurnMarkers) ReadTurns(AutomationElement? region)
    {
        if (region is null) return (null, null, false);
        var controls = region.FindAll(TreeScope.Descendants, new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink)));
        var parts = new List<(string Kind, string Text)>();
        AutomationElement? metadata = null;
        foreach (AutomationElement element in controls)
        {
            if (metadata is not null && IsWithin(element, metadata)) continue;
            metadata = null;
            var state = element.Current;
            var name = state.Name;
            if (state.ControlType == ControlType.Group)
            {
                if (IsTurnTimestamp(state.HelpText) ||
                    state.LocalizedControlType.Equals("time", StringComparison.OrdinalIgnoreCase) ||
                    HasOnlyTimestampChild(element))
                    metadata = element;
                continue;
            }
            if (state.ControlType == ControlType.Button)
            {
                if (name is "Copy message" or "Copy response" or "Copy reply" or "Edit message" or "Read aloud" or
                    "Add files and more" or "Composer options")
                    parts.Add(("end", ""));
                continue;
            }
            if (state.ControlType == ControlType.Text && name is ("You said:" or "ChatGPT said:"))
                parts.Add((name == "You said:" ? "user" : "assistant", ""));
            else if (state.ControlType == ControlType.Text && name == "Latest response")
                parts.Add(("end", ""));
            else if ((state.ControlType == ControlType.Text || state.ControlType == ControlType.Hyperlink) &&
                !string.IsNullOrWhiteSpace(name))
                parts.Add(("text", name));
        }
        return ParseTurns(parts);
    }

    private static bool HasOnlyTimestampChild(AutomationElement group)
    {
        var children = group.FindAll(TreeScope.Children, Condition.TrueCondition);
        return children.Count == 1 && children[0].Current.ControlType == ControlType.Text &&
            IsTurnTimestamp(children[0].Current.Name);
    }

    internal static bool IsTurnTimestamp(string label)
    {
        if (string.IsNullOrWhiteSpace(label)) return false;
        if (label.Equals("Just now", StringComparison.OrdinalIgnoreCase)) return true;
        if (!System.Text.RegularExpressions.Regex.IsMatch(label, @"\b\d{1,2}:\d{2}\b")) return false;
        var time = System.Text.RegularExpressions.Regex.Replace(label.Replace(" at ", " "),
            @"(?<=\s)(?!AM$|PM$)[A-Z]{2,5}$", "").Trim();
        return DateTimeOffset.TryParse(time, out _);
    }

    internal static (string? Message, string? Response, bool HasTurnMarkers) ParseTurns(
        IEnumerable<(string Kind, string Text)> parts)
    {
        string? message = null, response = null, role = null;
        var hasTurnMarkers = false;
        var lines = new List<string>();

        void Save()
        {
            if (lines.Count == 0) return;
            var text = string.Join(Environment.NewLine, lines);
            if (role == "user") message = text;
            if (role == "assistant") response = text;
            lines.Clear();
        }

        foreach (var (kind, text) in parts)
        {
            switch (kind)
            {
                case "user":
                case "assistant":
                    Save();
                    hasTurnMarkers = true;
                    role = kind;
                    if (role == "user") message = null;
                    break;
                case "end":
                    Save();
                    role = null;
                    break;
                case "text" when role is not null && !string.IsNullOrWhiteSpace(text):
                    lines.Add(text);
                    break;
            }
        }
        Save();
        return (message, response, hasTurnMarkers);
    }

    internal static string? NewChatEvidence(string? title, bool hasToolbar, bool hasTurnMarkers,
        bool hasWelcome, bool hasComposer, bool hasSavedChatActions = false)
    {
        if (hasTurnMarkers || !hasComposer || hasSavedChatActions) return null;
        var cleanTitle = title?.Trim();
        var newTitles = new[] { "New chat", "New conversation", "New thread", "New task", "Untitled chat", "Untitled task" };
        if (newTitles.Contains(cleanTitle, StringComparer.OrdinalIgnoreCase))
            return $"New-chat toolbar title ({cleanTitle})";
        if (hasWelcome) return "New-chat welcome screen without saved chat actions";
        if (!string.IsNullOrWhiteSpace(cleanTitle)) return null;
        return hasToolbar ? "Blank chat toolbar without saved chat actions or messages" :
            "Composer visible without a conversation toolbar or any message markers";
    }
}
