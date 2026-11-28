using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace AgentSync.Desktop;

internal static partial class DesktopChat
{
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
            if (GetForegroundWindow() != handle || !isTestChat(ReadConversation(window)))
                return (false, "Could not verify the foreground test chat. Open its menu manually.");
            return SelectWorkspaceControl(menu, handle)
                ? (true, "Chat actions requested. Choose Delete, or Archive if Delete is unavailable. Return and record the action.")
                : (false, "Could not open Chat actions. Use the three dots in the verified chat header.");
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException
            or COMException or System.ComponentModel.Win32Exception)
        {
            return (false, "Chat actions became unavailable. Use the three dots in the verified chat header.");
        }
    }

    internal static string ArchiveCurrentChat(ConversationSnapshot expected)
    {
        var opened = OpenVerifiedTestChatMenu(chat => chat.Title == expected.Title &&
            chat.LastMessage == expected.LastMessage && chat.LastResponse == expected.LastResponse);
        if (!opened.Ready) return opened.Result.Replace("test chat", "chat");

        try
        {
            var windows = FindWindows();
            if (windows.Count != 1) return "ChatGPT window changed before Archive.";
            var handle = windows[0];
            var window = AutomationElement.FromHandle(handle);
            for (var attempt = 0; attempt < 15; attempt++)
            {
                var matches = window.FindAll(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                    new OrCondition(new PropertyCondition(AutomationElement.NameProperty, "Archive"),
                        new PropertyCondition(AutomationElement.NameProperty, "Archive chat")),
                    new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                    new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
                if (matches.Count > 1) return "Multiple Archive commands were found. Use the chat menu directly.";
                if (matches.Count == 1)
                {
                    var current = ReadConversation(window);
                    if (GetForegroundWindow() != handle || current.Title != expected.Title ||
                        current.LastMessage != expected.LastMessage || current.LastResponse != expected.LastResponse)
                        return "Could not verify the confirmed chat with its menu open.";
                    if (!SelectWorkspaceControl(matches[0], handle)) return "Archive could not be selected.";
                    return $"Archive requested for “{expected.Title}”. Check ChatGPT for confirmation.";
                }
                Thread.Sleep(100);
            }
            return "Archive was not found in the open chat menu.";
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException
            or COMException or System.ComponentModel.Win32Exception)
        {
            return "The Archive command became unavailable. Check the chat menu before retrying.";
        }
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
