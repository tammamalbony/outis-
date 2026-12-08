using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace AgentSync.Desktop;

internal static partial class DesktopChatAdapter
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
    internal static bool HasSingleWindow() => FindWindows().Count == 1;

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
            foreach (var key in new[] { "Composer", "Voice", "Send arrow", "Stop", "Attachments", "New chat",
                         "Chat mode", "Work mode", "Effort", "Chat menu", "Copy reply" })
            {
                var matches = FindTestControls(window, key);
                controls[key] = matches.Count == 0 ? "Not detected" :
                    matches.Count > 1 ? "Multiple matches" :
                    matches[0].Current.IsEnabled ? "Visible" : "Disabled";
            }
            if (controls["Send arrow"] is "Visible" or "Disabled" or "Multiple matches")
                controls["Voice"] = "Hidden while Send is visible";
            var workspaceState = FindWorkspaceSwitcher(window);
            controls["Workspace switcher"] = workspaceState.Button is null ? "Not detected" : "Visible";
            var workspace = workspaceState.Workspace;
            var conversation = ReadConversation(window);
            SearchSnapshot? search;
            try { search = ObserveSearch(window); }
            catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException)
            { search = new(null, null, []); }
            return new("Detected", controls, workspace == "Codex" ? "Unknown" : DetectChatMode(window),
                workspace, conversation, search);
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException or
            System.ComponentModel.Win32Exception)
        {
            return new("Unavailable", [], "Unknown", "Unknown");
        }
    }

    internal sealed record SearchSnapshot(bool? Open, string? Query, string[] Items);
    internal sealed record DesktopSignals(string Window, Dictionary<string, string> Controls, string Mode, string Workspace,
        ConversationSnapshot? Conversation = null, SearchSnapshot? Search = null);

    private static SearchSnapshot ObserveSearch(AutomationElement window)
    {
        AutomationElement? field = null;
        foreach (var name in new[] { "Search chats", "Search ChatGPT", "Search", "Command menu" })
        {
            var combo = window.FindAll(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ComboBox),
                new PropertyCondition(AutomationElement.NameProperty, name),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            var edits = window.FindAll(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new PropertyCondition(AutomationElement.NameProperty, name),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            var count = combo.Count + edits.Count;
            if (count > 1) return new(null, null, []);
            if (count == 1) { field = combo.Count == 1 ? combo[0] : edits[0]; break; }
        }
        if (field is null) return new(false, null, []);
        string? query = null;
        if (field.TryGetCurrentPattern(ValuePattern.Pattern, out var valuePattern))
            query = ((ValuePattern)valuePattern).Current.Value;
        else if (field.TryGetCurrentPattern(TextPattern.Pattern, out var textPattern))
            query = ((TextPattern)textPattern).DocumentRange.GetText(500).TrimEnd('\r', '\n');
        var items = new List<string>();
        var bounds = field.Current.BoundingRectangle;
        var scope = TreeWalker.ControlViewWalker.GetParent(field);
        var containers = new List<AutomationElement>();
        for (var depth = 0; depth < 8 && scope is not null && !scope.Equals(window); depth++)
        {
            if (scope.Current.ControlType == ControlType.Document) break;
            containers.Add(scope);
            if (scope.Current.ControlType == ControlType.Window) break;
            scope = TreeWalker.ControlViewWalker.GetParent(scope);
        }
        var resultTypes = new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Custom),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group));
        var observedRows = new List<AutomationElement>();
        foreach (var container in containers)
        {
            var rows = container.FindAll(TreeScope.Descendants, new AndCondition(resultTypes,
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            foreach (var row in rows.Cast<AutomationElement>().OrderBy(item => item.Current.BoundingRectangle.Top))
            {
                var state = row.Current;
                if (!IsInsideSearchResults(bounds, state.BoundingRectangle) || !IsSearchResultRow(row, container)) continue;
                if (observedRows.Any(previous => IsWithin(row, previous) || IsWithin(previous, row))) continue;
                observedRows.Add(row);
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(state.Name)) parts.Add(state.Name.Trim());
                foreach (AutomationElement child in row.FindAll(TreeScope.Descendants,
                             new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)))
                {
                    var childName = child.Current.Name?.Trim();
                    if (!string.IsNullOrWhiteSpace(childName) && !parts.Contains(childName, StringComparer.Ordinal)) parts.Add(childName);
                }
                var item = string.Join(" · ", parts).Trim();
                if (item.Length > 400) item = item[..400];
                if (item.Length > 0 && !items.Contains(item, StringComparer.Ordinal)) items.Add(item);
                if (items.Count >= 12)
                {
                    if (query is { Length: > 500 }) query = query[..500];
                    return new(true, query, items.ToArray());
                }
            }
            if (items.Count > 0) break;
        }
        if (query is { Length: > 500 }) query = query[..500];
        return new(true, query, items.ToArray());
    }

    public static string OpenNewChat() => OpenNewChat(false);

    internal static string OpenNewChat(bool requireCodexWorkspace)
    {
        var windows = FindWindows();
        if (windows.Count == 0)
            return "Open ChatGPT Desktop, then try New Chat again.";
        if (windows.Count > 1)
            return "Keep one ChatGPT Desktop window open, then try New Chat again.";

        try
        {
            var window = AutomationElement.FromHandle(windows[0]);
            if (requireCodexWorkspace && FindWorkspaceSwitcher(window).Workspace != "Codex")
                return "Codex workspace is not verified. Select Codex before creating a test chat.";
            var match = new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new OrCondition(
                    new PropertyCondition(AutomationElement.NameProperty, "New chat", PropertyConditionFlags.IgnoreCase),
                    new PropertyCondition(AutomationElement.NameProperty, "New conversation", PropertyConditionFlags.IgnoreCase)),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
                new PropertyCondition(AutomationElement.IsEnabledProperty, true));
            var candidates = window.FindAll(TreeScope.Descendants, match).Cast<AutomationElement>().ToArray();
            var switcher = FindWorkspaceSwitcher(window).Button;
            if (candidates.Length > 1 && switcher is not null)
            {
                // Use the main New Chat action next to the workspace switcher
                // when the sidebar also exposes new-chat actions for other lists.
                var container = TreeWalker.ControlViewWalker.GetParent(switcher);
                if (container is not null)
                    candidates = candidates.Where(button => IsWithin(button, container)).ToArray();
            }
            if (candidates.Length != 1)
                return "Open the ChatGPT Desktop sidebar so the main New Chat action can be identified.";
            if (requireCodexWorkspace && FindWorkspaceSwitcher(window).Workspace != "Codex")
                return "Codex workspace is no longer verified. Select Codex before creating a test chat.";
            if (!SelectWorkspaceControl(candidates[0], windows[0]))
                return "ChatGPT Desktop does not expose an accessible New Chat action.";

            return "New Chat requested in ChatGPT Desktop. Check the desktop window.";
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or
            System.Runtime.InteropServices.COMException)
        {
            return "The ChatGPT Desktop control became unavailable. Reopen its sidebar and retry.";
        }
    }

    public static string Search(string query) => Search(query, verifyAbsence: false);

    internal static string Search(string query, bool verifyAbsence, bool requireUnique = false)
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
            AutomationElement? button = null;
            if (field is null)
            {
                var attempts = verifyAbsence ? 36 : 1;
                for (var i = 0; i < attempts && field is null; i++)
                {
                    button = SearchControl(window, ControlType.Button, "Search") ??
                        SearchControl(window, ControlType.Button, "Search chats");
                    if (button is not null || i == attempts - 1) break;
                    Thread.Sleep(150);
                    window = AutomationElement.FromHandle(handle);
                    field = FindChatSearchField(window);
                }
            }
            if (field is null)
            {
                if (button is null)
                    return verifyAbsence
                        ? "Search did not become available after cleanup. Show the ChatGPT sidebar and retry Step 12."
                        : "Open the Search panel in ChatGPT Desktop and try again.";

                SetForegroundWindow(handle);
                if (button.TryGetCurrentPattern(InvokePattern.Pattern, out var action))
                    ((InvokePattern)action).Invoke();
                else
                {
                    if (GetForegroundWindow() != handle)
                        return "Bring ChatGPT Desktop forward and open Search, then try again.";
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

                for (var i = 0; i < (verifyAbsence ? 30 : 15) && field is null; i++)
                {
                    Thread.Sleep(100);
                    field = FindChatSearchField(window);
                }
            }

            if (field is null)
                return "The ChatGPT search box could not be verified. Open Search and try again.";

            if (SearchFieldMatches(field, query))
                return OpenExactSearchResult(window, field, handle, query, verifyAbsence, requireUnique);

            if (field.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern))
            {
                var value = (ValuePattern)pattern;
                if (value.Current.IsReadOnly)
                    return "The ChatGPT search box is read-only.";
                try { value.SetValue(query); }
                catch (InvalidOperationException) { }
                field = FindChatSearchField(window) ?? field;
                if (SearchFieldMatches(field, query))
                    return OpenExactSearchResult(window, field, handle, query, verifyAbsence, requireUnique);
            }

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
                var currentField = FindChatSearchField(window);
                if (currentField is not null && SearchFieldMatches(currentField, query))
                    return OpenExactSearchResult(window, currentField, handle, query, verifyAbsence, requireUnique);
                Thread.Sleep(100);
            }
            return "Check the search field in ChatGPT Desktop.";

        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            return $"ChatGPT Desktop search changed while being read ({error.GetType().Name}). Retry with the search open.";
        }
    }

    private static string OpenExactSearchResult(AutomationElement window, AutomationElement field, IntPtr handle, string query, bool verifyAbsence, bool requireUnique)
    {
        var scope = TreeWalker.ControlViewWalker.GetParent(field);
        var results = new List<AutomationElement>();
        var resultTypes = new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Custom),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group));
        // Limit discovery to the search field's local result container, not the window's chat sidebar.
        var containers = new List<AutomationElement>();
        for (var depth = 0; depth < 8 && scope is not null && !scope.Equals(window); depth++)
        {
            if (scope.Current.ControlType == ControlType.Document) break;
            containers.Add(scope);
            if (scope.Current.ControlType == ControlType.Window) break;
            scope = TreeWalker.ControlViewWalker.GetParent(scope);
        }
        var searchBounds = field.Current.BoundingRectangle;
        var scanned = 0;
        var lastSearchState = "Waiting for completed search results.";
        string? stableEmptyStatus = null;
        var stableChecks = 0;
        Thread.Sleep(450);
        for (var attempt = 0; attempt < (verifyAbsence ? 30 : 15); attempt++)
        {
            foreach (var container in containers)
            {
                var rows = container.FindAll(TreeScope.Descendants, new AndCondition(resultTypes,
                    new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
                    new PropertyCondition(AutomationElement.IsEnabledProperty, true)));
                foreach (AutomationElement row in rows)
                {
                    var rowState = row.Current;
                    if (!IsInsideSearchResults(searchBounds, rowState.BoundingRectangle)) continue;
                    if (!IsSearchResultRow(row, container)) continue;
                    scanned++;
                    var title = row.FindFirst(TreeScope.Descendants, new AndCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
                        new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
                    if (!HasExactSearchTitle(rowState.Name, title?.Current.Name, query, IsInChatsGroup(row))) continue;
                    if (results.Any(result => IsWithin(row, result) || IsWithin(result, row))) continue;
                    results.Add(row);
                }
                if (results.Count > 0) break;
            }
            if (results.Count > 0) break;
            if (verifyAbsence)
            {
                var empty = ReadSearchAbsence(window, containers, query, out lastSearchState);
                stableChecks = empty is not null && empty == stableEmptyStatus ? stableChecks + 1 : 1;
                stableEmptyStatus = empty;
                if (empty is not null && stableChecks >= 4)
                    return $"Search confirmed no results for the exact title. Observed: {empty}.";
            }
            Thread.Sleep(150);
        }
        if (results.Count == 0)
        {
            if (verifyAbsence)
                return $"Deletion could not be verified by search. {lastSearchState}";
            return scanned > 0
                ? "Search returned rows, but none exposed the exact title."
                : "No selectable chat rows were exposed by Windows search.";
        }
        if (verifyAbsence) return "The test title still appears in search. Check whether the chat was deleted.";
        if (requireUnique && results.Count != 1)
            return "Multiple exact chat title matches. Production recovery requires one verified conversation.";

        // The command menu can return the target plus unrelated chats whose previews
        // mention the query. Only exact-title/prefix matches were collected above; use
        // the first matching row in visual order, as the menu's Alt+N shortcut is ranked.
        var firstMatch = results.OrderBy(row => row.Current.BoundingRectangle.Top).First();
        var shortcut = IsInChatsGroup(firstMatch) ? SearchResultShortcut(firstMatch.Current.Name, query) : null;
        if (!ActivateSearchResult(firstMatch, window, handle, query, shortcut))
            return "The exact search result was detected, but Windows would not focus, invoke, or click the verified row.";
        for (var attempt = 0; attempt < 40; attempt++)
        {
            Thread.Sleep(100);
            if (FindChatSearchField(window) is null && ReadConversation(window).Title == query)
                return results.Count == 1 ? "Opened the exact chat title match." :
                    "Opened the first exact-title match.";
        }

        // Some ChatGPT builds expose a result shortcut or Invoke pattern that only
        // highlights the row. If Search is still open with the same query, click the
        // already verified first matching row and verify the resulting title again.
        var currentField = FindChatSearchField(window);
        if (currentField is not null && SearchFieldMatches(currentField, query) &&
            !firstMatch.Current.IsOffscreen && firstMatch.Current.IsEnabled)
        {
            SetForegroundWindow(handle);
            if (ClickVisibleControl(firstMatch, handle))
            {
                for (var attempt = 0; attempt < 40; attempt++)
                {
                    Thread.Sleep(100);
                    if (FindChatSearchField(window) is null && ReadConversation(window).Title == query)
                        return results.Count == 1 ? "Opened the exact chat title match." :
                            "Opened the first exact-title match.";
                }
            }
        }
        return "The matching result was activated, but neither its shortcut nor click opened a chat with the exact requested title.";
    }

    private static string? ReadSearchAbsence(AutomationElement window, List<AutomationElement> containers,
        string query, out string detail)
    {
        if (FindChatSearchField(window) is not { } field ||
            !field.TryGetCurrentPattern(ValuePattern.Pattern, out var value) ||
            ((ValuePattern)value).Current.Value != query)
        {
            detail = "The search field did not expose the exact test title.";
            return null;
        }

        var panel = containers.LastOrDefault();
        if (panel is null)
        {
            detail = "The search results panel was not exposed.";
            return null;
        }
        var labels = panel.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.StatusBar),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))))
            .Cast<AutomationElement>().Select(item => item.Current.Name.Trim()).ToArray();

        if (labels.Any(label => label.StartsWith("Couldn't search ChatGPT chats", StringComparison.OrdinalIgnoreCase) ||
            label.StartsWith("Could not search ChatGPT chats", StringComparison.OrdinalIgnoreCase)))
        {
            detail = "Chat search reported an error. No exact title was observed in the visible results.";
            return null;
        }

        if (labels.Any(label => label.StartsWith("Searching", StringComparison.OrdinalIgnoreCase)))
        {
            detail = "Chat search was still searching.";
            return null;
        }

        var message = labels.FirstOrDefault(label => label.TrimEnd('.', '…') is
            "No results" or "No results found" or "No conversations found" or
            "No matching chats" or "No chats found" or "No matching conversations");
        detail = message is null ? "The exact title was absent from visible rows, but search did not report an empty result." :
            $"Search reported “{message}” for the exact title.";
        return message;
    }

    internal static bool HasExactSearchTitle(string? rowName, string? title, string expected, bool inChatsGroup = false)
    {
        if (string.Equals(rowName?.Trim(), expected, StringComparison.Ordinal) ||
            string.Equals(title?.Trim(), expected, StringComparison.Ordinal))
            return true;
        // ChatGPT's search row can append a separator and preview immediately after
        // the exact title (for example, "<title>\\ Alt+1 ...prompt preview...").
        // Treat that as the title result only inside the Chats group. The opened
        // conversation is still checked against the exact title before success.
        return inChatsGroup && HasSearchTitlePrefix(rowName, expected);
    }

    internal static int? SearchResultShortcut(string? rowName, string expected)
    {
        var label = rowName?.TrimStart();
        if (label is null || !HasSearchTitlePrefix(label, expected)) return null;

        var suffix = label[expected.Length..];
        // The accessible row may put a slash/backslash separator directly after the
        // title, then expose the row's Alt+N accelerator before its message preview.
        var match = System.Text.RegularExpressions.Regex.Match(suffix,
            @"^[^\r\n]{0,140}?\bAlt\s*\+\s*([1-9])(?=\s|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value[0] - '0' : null;
    }

    private static bool HasSearchTitlePrefix(string? label, string expected)
    {
        label = label?.TrimStart();
        if (string.IsNullOrEmpty(expected) || label is null ||
            !label.StartsWith(expected, StringComparison.Ordinal)) return false;

        if (label.Length == expected.Length) return true;
        var boundary = label[expected.Length];
        return !char.IsLetterOrDigit(boundary) && boundary != '_';
    }

    private static bool IsInChatsGroup(AutomationElement row)
    {
        for (var parent = TreeWalker.ControlViewWalker.GetParent(row); parent is not null;
             parent = TreeWalker.ControlViewWalker.GetParent(parent))
        {
            var state = parent.Current;
            if (state.ControlType == ControlType.Group &&
                string.Equals(state.Name, "Chats", StringComparison.OrdinalIgnoreCase))
                return true;
            if (state.ControlType == ControlType.Window || state.ControlType == ControlType.Document) break;
        }
        return false;
    }

    private static bool ActivateSearchResult(AutomationElement row, AutomationElement window,
        IntPtr handle, string query, int? shortcut)
    {
        var field = FindChatSearchField(window);
        if (field is null || !field.TryGetCurrentPattern(ValuePattern.Pattern, out var value) ||
            ((ValuePattern)value).Current.Value != query || row.Current.IsOffscreen || !row.Current.IsEnabled)
            return false;

        if (shortcut is int digit && SearchResultShortcut(row.Current.Name, query) == digit && IsInChatsGroup(row))
        {
            SetForegroundWindow(handle);
            try { field.SetFocus(); }
            catch (Exception error) when (error is InvalidOperationException or COMException)
            {
                // Some providers will invoke or click the verified option without focusing the field.
            }
            Thread.Sleep(100);
            var focused = AutomationElement.FocusedElement;
            var searchHasFocus = field.Current.HasKeyboardFocus ||
                (focused is not null && (focused.Equals(field) || IsWithin(focused, field)));
            if (GetForegroundWindow() == handle && searchHasFocus && ((ValuePattern)value).Current.Value == query &&
                !row.Current.IsOffscreen && row.Current.IsEnabled && SearchResultShortcut(row.Current.Name, query) == digit)
            {
                var key = (byte)(0x30 + digit);
                KeyEvent(0x12, 0, 0, UIntPtr.Zero);
                try
                {
                    KeyEvent(key, 0, 0, UIntPtr.Zero);
                    KeyEvent(key, 0, 2, UIntPtr.Zero);
                }
                finally { KeyEvent(0x12, 0, 2, UIntPtr.Zero); }
                return true;
            }
        }

        if (((ValuePattern)value).Current.Value != query || row.Current.IsOffscreen || !row.Current.IsEnabled)
            return false;

        if (row.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
        {
            ((InvokePattern)invoke).Invoke();
            return true;
        }

        // SelectionItem.Select may only highlight a command-palette option.
        // Click the verified result itself to commit the selection.
        SetForegroundWindow(handle);
        return ClickVisibleControl(row, handle);
    }

    internal static bool IsInsideSearchResults(System.Windows.Rect search, System.Windows.Rect row)
    {
        if (search.IsEmpty || row.IsEmpty) return false;
        var center = row.Left + row.Width / 2;
        return row.Top >= search.Bottom - 2 && center >= search.Left && center <= search.Right;
    }

    private static bool IsSearchResultRow(AutomationElement row, AutomationElement container)
    {
        var state = row.Current;
        var type = state.ControlType;
        if (type == ControlType.ListItem || type == ControlType.DataItem || type == ControlType.MenuItem)
            return true;
        if (state.LocalizedControlType.Equals("option", StringComparison.OrdinalIgnoreCase) ||
            row.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _))
            return true;
        if (type == ControlType.Group || type == ControlType.Custom)
        {
            if (row.TryGetCurrentPattern(InvokePattern.Pattern, out _)) return true;
            var shortcut = row.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
            // A rendered command can be a generic container with a keyboard
            // accelerator rather than an accessibility Invoke action.
            var key = state.AcceleratorKey;
            if (!string.IsNullOrEmpty(key) && key.StartsWith("Alt+", StringComparison.OrdinalIgnoreCase))
                return true;
            if (shortcut is null) return false;
            return row.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text))
                .Cast<AutomationElement>().Any(element => System.Text.RegularExpressions.Regex.IsMatch(
                    element.Current.Name, @"^Alt\+\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        }
        for (var parent = TreeWalker.ControlViewWalker.GetParent(row); parent is not null;
             parent = TreeWalker.ControlViewWalker.GetParent(parent))
        {
            var parentType = parent.Current.ControlType;
            if (parentType == ControlType.List || parentType == ControlType.ListItem ||
                parentType == ControlType.DataItem) return true;
            if (parent.Equals(container)) break;
        }
        return row.TryGetCurrentPattern(InvokePattern.Pattern, out _);
    }

    private static bool IsWithin(AutomationElement element, AutomationElement ancestor)
    {
        for (var parent = TreeWalker.ControlViewWalker.GetParent(element); parent is not null;
             parent = TreeWalker.ControlViewWalker.GetParent(parent))
            if (parent.Equals(ancestor)) return true;
        return false;
    }

    private static bool SearchFieldMatches(AutomationElement field, string query)
    {
        if (field.TryGetCurrentPattern(ValuePattern.Pattern, out var value) &&
            string.Equals(((ValuePattern)value).Current.Value, query, StringComparison.Ordinal))
            return true;

        return field.TryGetCurrentPattern(TextPattern.Pattern, out var text) &&
            string.Equals(((TextPattern)text).DocumentRange.GetText(-1).TrimEnd('\r', '\n'), query,
                StringComparison.Ordinal);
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
