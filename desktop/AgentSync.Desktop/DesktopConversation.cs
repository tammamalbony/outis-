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
        string? message = null, response = null, role = null;
        var lines = new List<string>();
        void Save()
        {
            if (lines.Count == 0) return;
            var text = string.Join(Environment.NewLine, lines);
            if (role == "You said:") message = text;
            if (role == "ChatGPT said:") response = text;
            lines.Clear();
        }

        if (region is not null)
        {
            var elements = region.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
            foreach (AutomationElement element in elements)
            {
                var name = element.Current.Name;
                if (name is "You said:" or "ChatGPT said:")
                {
                    Save();
                    role = name;
                }
                else if (role is not null && !string.IsNullOrWhiteSpace(name)) lines.Add(name);
            }
            Save();
        }
        var welcome = new[] { "What can I help with?", "How can I help you today?", "What’s on your mind?",
            "What should we work on?", "What are we working on today?" };
        var visibleWelcome = role is null && window.FindFirst(TreeScope.Descendants,
            new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
                new OrCondition(welcome.Select(text => (Condition)new PropertyCondition(
                    AutomationElement.NameProperty, text)).ToArray()))) is not null;
        var composerPresent = role is null && FindComposerControls(window).Count == 1;
        var evidence = NewChatEvidence(title, toolbar is not null, role is not null, visibleWelcome, composerPresent, persistedChatActions);
        return new(title, evidence is not null, message, response, role is not null,
            evidence ?? (persistedChatActions ? "Saved chat actions are visible" :
                toolbar is null ? "No new-chat view confirmed" : "Toolbar visible with an unrecognized chat title"));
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
