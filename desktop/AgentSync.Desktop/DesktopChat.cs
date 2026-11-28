using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace AgentSync.Desktop;

internal static partial class DesktopChat
{
    private static List<IntPtr> FindWindows()
    {
        var windows = new List<IntPtr>();
        foreach (var process in Process.GetProcessesByName("ChatGPT"))
        {
            using (process)
            {
                if (process.MainWindowHandle != IntPtr.Zero &&
                    string.Equals(process.MainWindowTitle, "ChatGPT", StringComparison.OrdinalIgnoreCase))
                    windows.Add(process.MainWindowHandle);
            }
        }

        return windows;
    }

    internal static bool HasWindow() => FindWindows().Count > 0;

    internal static bool LaunchIfClosed()
    {
        if (HasWindow()) return false;

        // Windows Start registration for the ChatGPT desktop app.
        using var launcher = Process.Start(new ProcessStartInfo("explorer.exe",
            "shell:AppsFolder\\OpenAI.Codex_2p2nqsd0c76g0!App"));
        return true;
    }

    private static bool HasCodexWindow()
    {
        var processes = Process.GetProcessesByName("Codex");
        try
        {
            return processes.Any(process => process.MainWindowHandle != IntPtr.Zero);
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    internal static DesktopSignals Observe()
    {
        try
        {
            var windows = FindWindows();
            if (windows.Count != 1)
                return new(windows.Count == 0 ? (HasCodexWindow() ? "Codex detected · open ChatGPT" : "Not found") :
                    "Multiple windows", [], "Unknown", "Unknown");

            var window = AutomationElement.FromHandle(windows[0]);
            var controls = new Dictionary<string, string>();
            foreach (var key in new[] { "Composer", "Voice", "Send arrow", "Stop", "Attachments" })
            {
                var matches = FindTestControls(window, key);
                controls[key] = matches.Count == 0 ? "Not detected" :
                    matches.Count > 1 ? "Multiple matches" :
                    matches[0].Current.IsEnabled ? "Visible" : "Disabled";
            }
            if (controls["Send arrow"] is "Visible" or "Disabled" or "Multiple matches")
                controls["Voice"] = "Hidden while Send is visible";
            var workspace = FindWorkspaceSwitcher(window).Workspace;
            var conversation = ReadConversation(window);
            return new("Detected", controls, workspace == "ChatGPT" ? DetectChatMode(window) : "Unknown",
                workspace, conversation);
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException or
            System.ComponentModel.Win32Exception)
        {
            return new("Unavailable", [], "Unknown", "Unknown");
        }
    }

    internal sealed record DesktopSignals(string Window, Dictionary<string, string> Controls, string Mode, string Workspace, ConversationSnapshot? Conversation = null);

    public static string OpenNewChat()
    {
        var windows = FindWindows();
        if (windows.Count == 0)
            return "Open ChatGPT Desktop, then try New Chat again.";
        if (windows.Count > 1)
            return "Keep one ChatGPT Desktop window open, then try New Chat again.";

        try
        {
            var window = AutomationElement.FromHandle(windows[0]);
            var match = new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new OrCondition(
                    new PropertyCondition(AutomationElement.NameProperty, "New chat", PropertyConditionFlags.IgnoreCase),
                    new PropertyCondition(AutomationElement.NameProperty, "New conversation", PropertyConditionFlags.IgnoreCase)),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
                new PropertyCondition(AutomationElement.IsEnabledProperty, true));
            var candidates = window.FindAll(TreeScope.Descendants, match);
            if (candidates.Count != 1)
                return "Open the ChatGPT Desktop sidebar so one New Chat button is visible, then retry.";
            if (!candidates[0].TryGetCurrentPattern(InvokePattern.Pattern, out var pattern))
                return "ChatGPT Desktop does not expose an accessible New Chat action.";

            ((InvokePattern)pattern).Invoke();
            return "New Chat requested in ChatGPT Desktop. Check the desktop window.";
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or
            System.Runtime.InteropServices.COMException)
        {
            return "The ChatGPT Desktop control became unavailable. Reopen its sidebar and retry.";
        }
    }

    public static string Search(string query)
    {
        if (query.Any(char.IsControl))
            return "Enter the search criteria on one line.";
        var windows = FindWindows();
        if (windows.Count != 1)
            return "Open one ChatGPT Desktop window, then try Search again.";

        var handle = windows[0];
        try
        {
            var window = AutomationElement.FromHandle(handle);
            var field = FindChatSearchField(window);
            if (field is null)
            {
                var button = SearchControl(window, ControlType.Button, "Search") ?? SearchControl(window, ControlType.Button, "Search chats");
                if (button is null)
                    return "Open the Search panel in ChatGPT Desktop and try again.";

                SetForegroundWindow(handle);
                if (GetForegroundWindow() != handle)
                    return "Bring ChatGPT Desktop forward and open Search, then try again.";

                if (button.TryGetCurrentPattern(InvokePattern.Pattern, out var action))
                    ((InvokePattern)action).Invoke();
                else
                {
                    button.SetFocus();
                    Thread.Sleep(125);
                    if (GetForegroundWindow() != handle)
                        return "Open Search in ChatGPT Desktop and try again.";
                    if (button.Current.HasKeyboardFocus)
                    {
                        KeyEvent(0x0D, 0, 0, UIntPtr.Zero);
                        KeyEvent(0x0D, 0, 2, UIntPtr.Zero);
                    }
                    else if (!ClickVisibleControl(button, handle))
                        return "Open Search in ChatGPT Desktop and try again.";
                }

                for (var i = 0; i < 15 && field is null; i++)
                {
                    Thread.Sleep(100);
                    field = FindChatSearchField(window);
                }
            }

            if (field is null ||
                !field.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern))
                return "The ChatGPT search box could not be verified. Open Search and try again.";

            var value = (ValuePattern)pattern;
            if (value.Current.IsReadOnly)
                return "The ChatGPT search box is read-only.";
            try
            {
                value.SetValue(query);
                if (string.Equals(value.Current.Value, query, StringComparison.Ordinal))
                    return "Search text entered. Choose a result in ChatGPT Desktop.";
            }
            catch (InvalidOperationException) { }
            SetForegroundWindow(handle);
            field.SetFocus();
            Thread.Sleep(125);
            if (GetForegroundWindow() != handle || !field.Current.HasKeyboardFocus)
                return "Focus ChatGPT Desktop Search and try again.";
            KeyEvent(0x11, 0, 0, UIntPtr.Zero);
            KeyEvent(0x41, 0, 0, UIntPtr.Zero);
            KeyEvent(0x41, 0, 2, UIntPtr.Zero);
            KeyEvent(0x11, 0, 2, UIntPtr.Zero);
            var input = query.SelectMany(character => new[]
            {
                new KeyboardInput(character, 4), new KeyboardInput(character, 6)
            }).ToArray();
            if (SendInput((uint)input.Length, input, Marshal.SizeOf<KeyboardInput>()) != input.Length)
                return "Windows did not deliver the search text. Try again.";
            for (var i = 0; i < 10; i++)
            {
                if (string.Equals(value.Current.Value, query, StringComparison.Ordinal))
                    return "Search text entered. Choose a result in ChatGPT Desktop.";
                Thread.Sleep(100);
            }
            return "Check the search field in ChatGPT Desktop.";

        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            return "ChatGPT Desktop Search became unavailable. Reopen Search and try again.";
        }
    }

    private static AutomationElement? FindChatSearchField(AutomationElement window)
    {
        foreach (var name in new[] { "Search chats", "Search ChatGPT", "Search", "Command menu" })
        {
            var field = SearchControl(window, ControlType.ComboBox, name) ??
                SearchControl(window, ControlType.Edit, name);
            if (field is not null) return field;
        }
        return null;
    }

    private static AutomationElement? SearchControl(AutomationElement window, ControlType type, string name)
    {
        var condition = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, type),
            new PropertyCondition(AutomationElement.NameProperty, name),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new PropertyCondition(AutomationElement.IsEnabledProperty, true));
        var controls = window.FindAll(TreeScope.Descendants, condition);
        return controls.Count == 1 ? controls[0] : null;
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static bool ClickVisibleControl(AutomationElement control, IntPtr window)
    {
        var bounds = control.Current.BoundingRectangle;
        if (bounds.IsEmpty) return false;
        var x = (int)(bounds.Left + bounds.Width / 2);
        var y = (int)(bounds.Top + bounds.Height / 2);
        var hit = AutomationElement.FromPoint(new System.Windows.Point(x, y));
        for (var level = 0; level < 4 && hit is not null; level++)
        {
            if (hit.Equals(control))
            {
                if (GetForegroundWindow() != window || !SetCursorPos(x, y)) return false;
                MouseEvent(2, 0, 0, 0, UIntPtr.Zero);
                MouseEvent(4, 0, 0, 0, UIntPtr.Zero);
                return true;
            }
            hit = TreeWalker.ControlViewWalker.GetParent(hit);
        }
        return false;
    }

    [DllImport("user32.dll", EntryPoint = "mouse_event")]
    private static extern void MouseEvent(uint flags, uint x, uint y, uint data, UIntPtr extraInfo);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct KeyboardInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;

        public KeyboardInput(char scan, uint flags)
        {
            Type = 1;
            Scan = scan;
            Flags = flags;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, [In] KeyboardInput[] input, int size);

    [DllImport("user32.dll", EntryPoint = "keybd_event")]
    private static extern void KeyEvent(byte key, byte scan, uint flags, UIntPtr extraInfo);
}
