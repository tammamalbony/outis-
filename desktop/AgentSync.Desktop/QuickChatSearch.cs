using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private string[] quickSearchTitles = [];

    private void InitializeQuickSearch()
    {
        var icon = DashboardIcon("\uE721", DashboardAccent);
        icon.Margin = new Thickness(0);
        QuickSearchButton.Content = icon;
        System.Windows.Automation.AutomationProperties.SetName(QuickSearchButton, "Search ChatGPT");
        QuickSearchButton.Click += async (_, _) => await SearchFromHeaderAsync(QuickSearch.Text.Trim());
        QuickSearch.TextChanged += (_, _) => UpdateQuickSearchResults();
        QuickSearch.GotKeyboardFocus += (_, _) => UpdateQuickSearchResults();
        QuickSearch.PreviewKeyDown += async (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                QuickSearchPopup.IsOpen = false;
                args.Handled = true;
            }
            else if (args.Key == Key.Enter)
            {
                args.Handled = true;
                await SearchFromHeaderAsync(QuickSearch.Text.Trim());
            }
            else if (args.Key == Key.Down && QuickSearchPopup.IsOpen &&
                     QuickSearchResults.Children.OfType<Button>().FirstOrDefault() is { } first)
            {
                args.Handled = true;
                first.Focus();
            }
        };
    }

    private void SetQuickSearchWorkflowTitles(JsonElement.ArrayEnumerator workflows)
    {
        const string prefix = "desktop-title:";
        quickSearchTitles = workflows.Select(row => ReadText(row, "coordinatorChat"))
            .OfType<string>().Where(reference => reference.StartsWith(prefix, StringComparison.Ordinal))
            .Select(reference => reference[prefix.Length..]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (QuickSearch.IsKeyboardFocusWithin) UpdateQuickSearchResults();
    }

    private void UpdateQuickSearchResults()
    {
        QuickSearchHint.Visibility = QuickSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var query = QuickSearch.Text.Trim();
        QuickSearchResults.Children.Clear();
        if (query.Length == 0 || !QuickSearch.IsKeyboardFocusWithin)
        {
            QuickSearchPopup.IsOpen = false;
            return;
        }
        foreach (var title in quickSearchTitles.Where(title => title.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(5))
        {
            var item = Action(title, async () => await SearchFromHeaderAsync(title));
            var label = Text(title, 12, Ink);
            item.Content = label;
            item.ToolTip = title;
            item.HorizontalContentAlignment = HorizontalAlignment.Left;
            item.Padding = new Thickness(8, 5, 8, 5);
            System.Windows.Automation.AutomationProperties.SetName(item, title);
            QuickSearchResults.Children.Add(item);
        }
        QuickSearchPopup.IsOpen = QuickSearchResults.Children.Count > 0;
    }

    private async Task SearchFromHeaderAsync(string criteria)
    {
        if (criteria.Length == 0)
        {
            QuickSearch.Focus();
            return;
        }
        if (openingChat || workflowBusy) return;
        QuickSearchPopup.IsOpen = false;
        openingChat = true;
        Feedback.Text = "Opening ChatGPT Desktop search…";
        try { Feedback.Text = await Task.Run(() => DesktopChatAdapter.Search(criteria)); }
        catch (System.ComponentModel.Win32Exception) { Feedback.Text = "Unable to inspect ChatGPT Desktop."; }
        finally { openingChat = false; }
    }
}
