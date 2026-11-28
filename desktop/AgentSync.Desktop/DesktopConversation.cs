using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace AgentSync.Desktop;

internal static partial class DesktopChat
{
    internal sealed record ConversationSnapshot(string? Title, bool IsNew, string? LastMessage, string? LastResponse);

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
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ToolBar)));
        var title = toolbar?.FindFirst(TreeScope.Children,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text))?.Current.Name;
        var region = window.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, "Conversation"),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group)));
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
        // Avoid treating a missing or inaccessible conversation as a new chat.
        var explicitNew = string.Equals(title, "New chat", StringComparison.OrdinalIgnoreCase);
        var welcome = new[] { "What can I help with?", "How can I help you today?", "What’s on your mind?", "What should we work on?", "What are we working on today?" };
        var hasWelcome = toolbar is null && region is null && window.FindFirst(TreeScope.Descendants,
            new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
                new OrCondition(welcome.Select(text => (Condition)new PropertyCondition(AutomationElement.NameProperty, text)).ToArray()))) is not null;
        return new(title, explicitNew || hasWelcome, message, response);
    }
}
